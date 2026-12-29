using FastFileLib.GameDefinitions;

namespace FastFileLib;

public sealed record WaWImportItem(string Type, string Name, bool IsNew)
{
    public bool Selected { get; set; } = true;
    public bool IsScript => Type == "rawfile" && WaWScriptDocument.IsScript(Name);
}

public sealed record WaWBaseScript(string Name, string? ReferencedBy)
{
    public bool Remove { get; set; }
}

/// <summary>Select the changes to apply before the converter writes any output.</summary>
public sealed record WaWImportReview(string? SourceZone, string? TargetZone, int TargetRecords,
    int Identical, IReadOnlyList<WaWImportItem> Changes, IReadOnlyList<string> Excluded)
{
    public IReadOnlyList<WaWBaseScript> BaseOnlyScripts { get; init; } = [];
    public int MatchedMenus { get; init; }
    public IReadOnlyList<WaWMenuSetting> MenuSettings { get; init; } = [];
    public int MatchedWeapons { get; init; }
    public IReadOnlyList<WaWWeaponSetting> WeaponSettings { get; init; } = [];
}

internal static class WaWTargetPatch
{
    private sealed record Asset(string Type, string Name, byte[]? Raw = null, string? Text = null,
        WaWStringTable? Table = null)
    {
        internal string Key => KeyFor(Type, Name);

        internal bool Matches(Asset other)
        {
            if (Raw != null) return other.Raw != null && Raw.AsSpan().SequenceEqual(other.Raw);
            if (Table != null) return other.Table != null && Table.RowCount == other.Table.RowCount &&
                Table.ColumnCount == other.Table.ColumnCount &&
                Table.Cells.Select(c => c.Value).SequenceEqual(other.Table.Cells.Select(c => c.Value));
            return Text == other.Text;
        }
    }

    private static string KeyFor(string type, string name) => type + ":" + name.Replace('\\', '/');

    private static Dictionary<string, Asset> Assets(WaWPatch patch)
    {
        var assets = new Dictionary<string, Asset>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in patch.Raw) Add(new("rawfile", file.Name, Raw: file.Data));
        foreach (var entry in patch.Localized) Add(new("localize", entry.Reference, Text: entry.Value));
        foreach (var table in patch.Tables) Add(new("stringtable", table.Name, Table: table));
        return assets;

        void Add(Asset asset)
        {
            if (!assets.TryAdd(asset.Key, asset))
                throw new InvalidDataException($"Ambiguous {asset.Type} name '{asset.Name}'.");
        }
    }

    private static bool NeedsNewBody(WaWStringTable before, WaWStringTable table) =>
        before.RowCount != table.RowCount || before.ColumnCount != table.ColumnCount ||
        table.Cells.Where((c, i) => c.Value == null && before.Cells[i].Value != null).Any();

    private static string? ProtectedReason(Asset incoming, Asset current, ZoneAssetEntry slot,
        WaWAssetRange range, WaWBlock4Relocation trace, byte[] zone)
    {
        if (incoming.Table is { } table && current.Table is { } before)
        {
            if (NeedsNewBody(before, table))
                return trace.HasExternalUsers(range, range.BlockStartOffset, range.BlockEndOffset)
                    ? "another target record uses this table's data" : null;
            for (int i = 0; i < before.Cells.Count; i++)
                if (before.Cells[i].UsedOutsideTables && before.Cells[i].Value != table.Cells[i].Value)
                    return "a changed cell is shared with another target asset";
        }
        if (current.Text != null && (zone.AsSpan(range.StartOffset, 8).ContainsAnyExcept((byte)0xFF) ||
            slot.Body!.LocalizedText?.IsShared == true || trace.HasExternalUsers(range, range.BlockStartOffset,
                range.BlockStartOffset + current.Text.Length + 1)))
            return "shared target localization";
        if (current.Raw != null && trace.HasExternalUsers(range,
            range.BlockEndOffset - current.Raw.Length - 1, range.BlockEndOffset))
            return "shared target payload";
        return null;
    }

    private static WaWPatch ReadBase(byte[] zone, Platform platform, out ZoneAssetCatalog catalog,
        out WaWStringReferences walk, WaWBlock4Relocation? trace = null)
    {
        walk = WaWStringReferences.InspectForResize(zone, platform, trace, collectMenus: true);
        bool xbox = platform == Platform.Xbox360, pc = platform == Platform.PC, wii = platform == Platform.Wii;
        catalog = platform == Platform.PS3 ? WaWPs3Validator.VerifyStructure(zone).Catalog :
            ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, xbox, pc, wii);
        if (catalog.Entries.Count != walk.VerifiedAssetCount || catalog.Entries.Any(e => !e.Verified))
            throw new InvalidDataException("The target base requires a complete, verified asset pool.");
        return WaWPatch.Read(zone, catalog, pc, wii, xbox, walk, targetBaseMode: true);
    }

    internal static void Convert(WaWPatch source, string input, string basePath, string output, Platform platform,
        string tempZone, Func<WaWImportReview, bool> review, ConversionResult result)
    {
        if (!File.Exists(basePath)) throw new FileNotFoundException("Choose a target base FastFile.", basePath);
        if (new[] { input, output }.Any(path => string.Equals(Path.GetFullPath(path), Path.GetFullPath(basePath),
            StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Use separate files for the source, target base and output.");
        var info = FastFileInfo.FromFile(basePath);
        if (info.GameVersion != GameVersion.WaW || info.Platform.Replace(" ", "") != platform.ToString())
            throw new InvalidDataException($"Choose a World at War {platform} base. Found {info.GameName} on {info.Platform}.");

        FastFileProcessor.Decompress(basePath, tempZone);
        byte[] zone = File.ReadAllBytes(tempZone);
        var trace = new WaWBlock4Relocation { LittleEndian = platform == Platform.PC };
        var original = ReadBase(zone, platform, out var catalog, out var walk, trace);
        var expected = Assets(original);
        var incoming = Assets(source);
        var slots = new Dictionary<string, ZoneAssetEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in catalog.Entries)
        {
            if (entry.TypeName is not ("rawfile" or "localize" or "stringtable") || entry.Body?.Name is not { } name)
                continue;
            string key = KeyFor(entry.TypeName, name.TrimStart(','));
            if (!slots.TryAdd(key, entry))
                throw new InvalidDataException($"Ambiguous target record '{name}'.");
        }

        var changes = new List<WaWImportItem>();
        result.SkippedFiles.AddRange(source.Skipped);
        int identical = 0;
        bool completeScripts = source.AllRawFilesVerified && original.AllRawFilesVerified;
        foreach (var asset in incoming.Values)
        {
            bool exists = expected.TryGetValue(asset.Key, out var previous);
            if (exists && asset.Matches(previous!)) { identical++; continue; }
            slots.TryGetValue(asset.Key, out var slot);
            string? reason = null;
            if (asset.Type == "rawfile" && asset.Name.EndsWith(".bik", StringComparison.OrdinalIgnoreCase))
                reason = "video payload";
            else if (slot != null)
                reason = previous == null ? "protected or unresolved target" :
                    ProtectedReason(asset, previous, slot, walk.AssetRanges[slot.Index], trace, zone);
            if (reason != null)
            {
                if (asset.Raw != null && WaWScriptDocument.IsScript(asset.Name)) completeScripts = false;
                result.SkippedFiles.Add($"{asset.Type} · {reason} · {asset.Name}");
                continue;
            }
            changes.Add(new(asset.Type, asset.Name, !exists));
        }
        var visuals = source.Visuals?.Compare(original.Visuals, trace, result.SkippedFiles, ref identical) ?? [];
        changes.AddRange(visuals.Select(v => v.Item));
        var animations = WaWAnimationImport.Compare(source.Animations, zone, platform, catalog, walk, trace,
            result.SkippedFiles, ref identical);
        changes.AddRange(animations.Select(a => a.Item));
        var settings = WaWImportWeapon.Compare(source.Weapons, original.Weapons, result.SkippedFiles, ref identical, out int matched);
        var menuSettings = WaWImportMenu.Compare(source.Menus, original.Menus, walk, trace,
            result.SkippedFiles, ref identical, out int matchedMenus);
        var removals = new List<ZoneAssetEntry>();
        if (completeScripts && source.Raw.Any(r => WaWScriptDocument.IsScript(r.Name)))
        {
            foreach (var asset in expected.Values.Where(a => a.Raw != null && WaWScriptDocument.IsScript(a.Name) &&
                !incoming.ContainsKey(a.Key)))
            {
                var slot = slots[asset.Key];
                var range = walk.AssetRanges[slot.Index];
                if (trace.HasExternalUsers(range, range.BlockStartOffset, range.BlockEndOffset))
                {
                    result.Warnings.Add($"Cannot remove this script. Another record uses {asset.Name}.");
                    continue;
                }
                removals.Add(slot);
            }
        }
        if (changes.Count == 0 && settings.Count == 0 && menuSettings.Count == 0 && removals.Count == 0)
            throw new InvalidDataException($"No eligible changes. {identical} records match on supported values. {matched} weapons and {matchedMenus} menus matched.");
        var users = FindScriptUsers(source, removals);
        var preview = new WaWImportReview(source.Footer, original.Footer, catalog.Entries.Count, identical,
            changes.AsReadOnly(), result.SkippedFiles.AsReadOnly())
        {
            BaseOnlyScripts = removals.Select(s => new WaWBaseScript(s.Body!.Name!,
                users.GetValueOrDefault(s.Body.Name!))).ToList().AsReadOnly(),
            MatchedWeapons = matched, WeaponSettings = settings, MatchedMenus = matchedMenus, MenuSettings = menuSettings
        };
        if (!review(preview) || (!changes.Any(c => c.Selected) && !settings.Any(s => s.Selected) &&
            !menuSettings.Any(s => s.Selected) && !preview.BaseOnlyScripts.Any(s => s.Remove)))
        {
            result.Cancelled = true;
            result.Message = "No changes applied. The destination was left untouched.";
            return;
        }

        removals = removals.Where((_, i) => preview.BaseOnlyScripts[i].Remove).ToList();
        if (removals.Count > 0 && changes.Any(c => c.IsScript && !c.Selected))
            throw new InvalidDataException("Removing base scripts requires selecting all source script changes.");
        var selected = new List<Asset>();
        foreach (var item in changes)
        {
            if (!item.Selected)
            {
                result.SkippedFiles.Add($"{item.Type} · deselected · {item.Name}");
                continue;
            }
            string key = KeyFor(item.Type, item.Name);
            result.ReplacedFiles.Add(key);
            if (incoming.TryGetValue(key, out var portable)) selected.Add(portable);
        }
        var visualEdits = visuals.Where(t => t.Item.Selected).ToArray();
        foreach (var transfer in visualEdits) transfer.Apply();
        var clips = animations.Where(t => t.Item.Selected).ToArray();
        var edits = settings.Where(s => s.Selected).ToArray();
        foreach (var edit in edits) edit.Apply(zone);
        var menuEdits = menuSettings.Where(s => s.Selected).ToArray();
        zone = WaWImportMenu.Apply(zone, platform, ref walk, trace, menuEdits);
        byte[] merged = Apply(zone, platform, slots, expected, selected, walk);
        foreach (var transfer in clips)
            merged = new WaWZoneRebuilder(merged, platform).ImportAnimation(transfer.Index, transfer.Body);
        foreach (var asset in selected) expected[asset.Key] = asset;
        var saved = ReadBase(merged, platform, out var after, out _);
        WaWImportWeapon.Verify(original.Weapons, saved.Weapons);
        WaWImportMenu.Verify(original.Menus, saved.Menus);
        int expectedCount = catalog.Entries.Count + changes.Count(c => c.Selected && c.IsNew);
        var actual = Assets(saved);
        int retained = catalog.Entries.Count - (original.Footer == null ? 0 : 1);
        if (saved.Footer != original.Footer || actual.Count != expected.Count ||
            after.Entries.Count != expectedCount ||
            !catalog.Entries.Where(e => !e.IsZoneFooter).Select(e => (e.TypeId, e.Body!.Name))
                .SequenceEqual(after.Entries.Take(retained)
                    .Select(e => (e.TypeId, e.Body!.Name))))
            throw new InvalidDataException("The merge changed the target asset order, names or footer.");
        foreach (var asset in expected.Values)
            if (!actual.TryGetValue(asset.Key, out var value) || !asset.Matches(value))
                throw new InvalidDataException($"Could not verify {asset.Key} in the converted zone.");

        if (removals.Count > 0)
        {
            // Remove in descending order, after verifying every import in its original pool slot.
            foreach (var slot in removals.OrderByDescending(s => s.Index))
                merged = new WaWZoneRebuilder(merged, platform).RemoveAtIndex(slot.Index);
            saved = ReadBase(merged, platform, out after, out _);
            foreach (var slot in removals)
            {
                string name = slot.Body!.Name!;
                expected.Remove(KeyFor("rawfile", name));
                if (users.TryGetValue(name, out string? user))
                    result.Warnings.Add($"{user} references removed script {name}. Check for an external provider.");
            }
            var remaining = Assets(saved);
            if (after.Entries.Count != expectedCount - removals.Count ||
                saved.Footer != original.Footer || remaining.Count != expected.Count ||
                expected.Values.Any(a => !remaining.TryGetValue(a.Key, out var copy) || !a.Matches(copy)) ||
                incoming.Values.Any(a => a.Raw != null && WaWScriptDocument.IsScript(a.Name) &&
                    (!remaining.TryGetValue(a.Key, out var copy) || !a.Matches(copy))))
                throw new InvalidDataException("The rebuilt script set or retained assets differ from the reviewed changes.");
            result.RemovedScriptCount = removals.Count;
            result.ReplacedFiles.AddRange(removals.Select(s => $"remove:{s.Body!.Name}"));
        }
        foreach (var transfer in visualEdits)
            if (saved.Visuals == null || !transfer.Verify(saved.Visuals))
                throw new InvalidDataException($"Could not verify {transfer.Item.Type} {transfer.Item.Name} in the converted zone.");
        foreach (var transfer in clips) transfer.Verify(saved.Animations);
        File.WriteAllBytes(tempZone, merged);
        FastFileSaveService.Save(tempZone, output, GameVersion.WaW, platform.ToString(), originalFfPath: basePath);
        result.AnimationCount = clips.Length;
        result.ImageCount = visualEdits.Count(v => v.Item.Type == "image");
        result.ModelCount = visualEdits.Count(v => v.Item.Type == "xmodel");
        result.RawFileCount = selected.Count(a => a.Raw != null);
        result.LocalizedCount = selected.Count(a => a.Text != null);
        result.StringTableCount = selected.Count(a => a.Table != null);
        result.MenuFieldCount = menuEdits.Length;
        result.MenuCount = menuEdits.Select(e => e.Menu).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        result.ReplacedFiles.AddRange(menuEdits.Select(e => $"menu:{e.Menu} · {e.Item} · {e.Field}"));
        result.WeaponFieldCount = edits.Length;
        result.WeaponCount = edits.Select(e => e.Weapon).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        result.ReplacedFiles.AddRange(edits.Select(e => $"weapon:{e.Weapon} · {e.Field.Name} · {e.OriginalValue} → {e.SourceValue}"));
        result.ConvertedSize = new FileInfo(output).Length;
        result.Success = true;
        result.Message = $"Imported {result.ReplacedFiles.Count} {(result.ReplacedFiles.Count == 1 ? "change" : "changes")} into a copy of {Path.GetFileName(basePath)}. " +
            $"Verified {after.Entries.Count} target records. Output is unsigned.";
    }

    // A path may be supplied by another FastFile. Flag explicit calls and includes
    // for review without treating absent provider files as a compile failure.
    private static Dictionary<string, string> FindScriptUsers(WaWPatch source, List<ZoneAssetEntry> removals)
    {
        var users = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (removals.Count == 0) return users;
        var paths = removals.ToLookup(s => WaWScriptDocument.Normalize(s.Body!.Name!),
            s => s.Body!.Name!, StringComparer.OrdinalIgnoreCase);
        foreach (var file in source.Raw.Where(f => WaWScriptDocument.IsScript(f.Name)))
        {
            var doc = new WaWScriptDocument(file.Name, System.Text.Encoding.Latin1.GetString(file.Data));
            foreach (string path in doc.Reader.Includes.Keys.Concat(doc.Reader.Calls.Select(c => c.Path).OfType<string>()))
                foreach (string name in paths[path + Path.GetExtension(doc.Name)])
                    users.TryAdd(name, doc.Name);
        }
        return users;
    }

    private static byte[] Apply(byte[] zone, Platform platform, Dictionary<string, ZoneAssetEntry> slots,
        Dictionary<string, Asset> original, List<Asset> selected, WaWStringReferences walk)
    {
        bool pc = platform == Platform.PC;
        var raw = new Dictionary<int, byte[]>();
        var locations = new List<RawFileLocation>();
        var localized = new Dictionary<int, string>();
        var cells = new List<WaWStringTableEdit>();
        var tables = new List<(int Index, Asset Asset)>();
        var additions = new List<Asset>();
        foreach (var asset in selected)
        {
            if (!slots.TryGetValue(asset.Key, out var slot)) { additions.Add(asset); continue; }
            // A menu string resize can shift the serialized body while keeping its pool slot.
            var range = walk.AssetRanges[slot.Index];
            var body = slot.Body! with { StartOffset = range.StartOffset, EndOffset = range.EndOffset };
            if (asset.Raw != null)
            {
                if (asset.Raw.Length > RawFileScanner.MaxRawFileSize ||
                    RawFileScanner.ReadBody(zone, body, GameVersion.WaW, pc) is not { } location)
                    throw new InvalidDataException($"Cannot resize '{asset.Name}' on {platform}.");
                raw.Add(body.StartOffset, asset.Raw);
                locations.Add(location);
            }
            else if (asset.Text != null)
                localized.Add(slot.PoolOffset, asset.Text);
            else
            {
                var before = original[asset.Key].Table!;
                var table = asset.Table!;
                // Keep shared strings where possible. A changed shape or a new null slot
                // needs a self-contained replacement body and the stronger splice checks.
                if (NeedsNewBody(before, table))
                {
                    tables.Add((slot.Index, asset with { Name = body.Name! }));
                    continue;
                }
                for (int i = 0; i < table.Cells.Count; i++)
                    if (table.Cells[i].Value is { } value && value != before.Cells[i].Value)
                        cells.Add(new(slot.PoolOffset, i, before.Cells[i].Value, value));
            }
        }

        // Only pool slots remain stable across payload changes. Resolve body offsets again
        // for structural edits and insert new records only after finishing replacements.
        if (raw.Count > 0)
            zone = platform == Platform.PS3 ? WaWPs3RawFileEditor.Replace(zone, raw) :
                WaWRawFileResize.ResizeTracked(zone, platform, raw, locations);
        zone = WaWStringTableEditor.Replace(zone, cells, platform, localized);
        foreach (var (index, asset) in tables)
        {
            var builder = new WaWZoneRebuilder(zone, platform);
            zone = builder.ReplaceAtIndex(index, TableBody(asset));
        }
        foreach (var asset in additions)
        {
            var builder = new WaWZoneRebuilder(zone, platform);
            zone = asset.Raw != null ? builder.AddRawFile(asset.Name, asset.Raw) :
                asset.Text != null ? builder.AddLocalized(asset.Name, asset.Text) :
                builder.Add(CoD5AssetTypePS3.stringtable, TableBody(asset));
        }
        return zone;

        byte[] TableBody(Asset asset)
        {
            using var stream = new MemoryStream();
            ZoneBuilder.WriteStringTable(stream, asset.Table! with { Name = asset.Name }, pc);
            return stream.ToArray();
        }
    }
}
