using System.Text;
using FastFileLib.Models;

namespace FastFileLib;

/// <summary>Portable WaW definitions. No platform pointers or platform-specific bodies are copied.</summary>
internal sealed class WaWPatch
{
    internal Platform Platform { get; private init; }
    internal bool AllRawFilesVerified { get; private set; }
    internal WaWVisualAssets? Visuals { get; private set; }
    internal List<WaWAnimationImport> Animations { get; } = [];
    internal List<RawFile> Raw { get; } = [];
    internal List<LocalizedEntry> Localized { get; } = [];
    internal List<WaWStringTable> Tables { get; } = [];
    internal List<WaWImportMenu> Menus { get; } = [];
    internal List<WaWImportWeapon> Weapons { get; } = [];
    internal List<string> Skipped { get; } = [];
    internal HashSet<string> Definitions { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal static string? DefinitionKey(ZoneAssetEntry entry) =>
        !entry.IsZoneFooter && !entry.IsReference && entry.Body is { Verified: true, Name: { Length: > 0 } name }
            ? $"{entry.TypeName}:{name}" : null;
    internal string? Footer { get; private set; }

    internal static WaWPatch Read(byte[] zone, ZoneAssetCatalog catalog, bool pc, bool wii, bool xbox,
        WaWStringReferences? strings = null, bool targetBaseMode = false, int? onlyPool = null)
    {
        if (catalog.Entries.Count == 0 || catalog.Entries.Any(e => !e.TypeId.HasValue))
            throw new InvalidDataException("No raw files could be verified. The asset table is empty or unreadable.");

        var platform = pc ? Platform.PC : wii ? Platform.Wii : xbox ? Platform.Xbox360 : Platform.PS3;
        var patch = new WaWPatch { Platform = platform };
        if (targetBaseMode && strings == null && catalog.Entries.Any(e => e.TypeName is "menu" or "menufile"))
        {
            strings = catalog.MenuReferences;
            if (strings == null && (pc || wii))
                strings = new WaWNativeBlock(zone, pc, null).Read(collectMenus: true);
        }
        WaWStringReferences References() => strings ??= WaWStringReferences.Create(zone, xbox, [], collectAssetRanges: true);
        if (targetBaseMode && catalog.Entries.Any(e => e.TypeName is "image" or "material" or "xmodel" or "weapon" or "fx"))
        {
            var ranges = pc || wii ? ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform) : References().AssetRanges;
            patch.Visuals = new WaWVisualAssets(zone, platform, ranges);
        }
        var otherAssets = new List<string>();
        foreach (var entry in catalog.Entries)
        {
            if (onlyPool.HasValue && entry.PoolOffset != onlyPool) continue;
            if (entry.IsZoneFooter)
            {
                patch.Footer = entry.Body!.Name;
                continue;
            }
            if (DefinitionKey(entry) is string key) patch.Definitions.Add(key);
            bool portable = entry.TypeName is "rawfile" or "localize" or "stringtable";
            string reason = entry.IsReference ? "external reference" : portable ? "unresolved data" : "platform-specific";
            if (entry.Body is not { Verified: true, Name: { Length: > 0 } name } body)
                reason = "unverified";
            else if (targetBaseMode && !entry.IsReference && entry.TypeName is "menu" or "menufile")
            {
                if (strings != null && WaWImportMenu.Read(zone, platform, strings, entry, patch.Menus, patch.Skipped))
                    continue;
                reason = "no verified local menu";
            }
            else if (!entry.IsReference && patch.Visuals?.Includes(entry.TypeName, name) == true)
                continue;
            else if (targetBaseMode && !pc && !wii && !entry.IsReference && entry.TypeName == "xanim")
            {
                if (WaWAnimationImport.Read(zone, References(), entry, patch.Animations, out reason))
                    continue;
            }
            else if (targetBaseMode && entry.TypeName == "weapon" && entry.Editable && WaWWeaponDefinition.IsLocal(name))
            {
                int size = wii ? WaWWeaponDefinition.WiiHeaderSize : WaWWeaponDefinition.HeaderSize;
                if (body.EndOffset - body.StartOffset < size)
                    throw new InvalidDataException($"Incomplete {platform} weapon header for '{name}'.");
                patch.Weapons.Add(new(entry.Index, name, platform, body.StartOffset, zone.AsSpan(body.StartOffset, size).ToArray()));
                continue;
            }
            else if (!entry.IsReference && portable)
            {
                switch (entry.TypeName)
                {
                    case "rawfile" when RawFileScanner.ReadBody(zone, body, GameVersion.WaW, pc) is { } file:
                        patch.Raw.Add(new(file.Name, file.Data));
                        continue;
                    case "localize":
                        if (body.LocalizedText is { } text)
                        {
                            patch.Localized.Add(new(name, Encoding.Latin1.GetString(zone, text.TextOffset, text.TextLength)));
                            continue;
                        }
                        uint pointer = FastFileConstants.ReadUInt32(zone, body.StartOffset, pc);
                        if (pointer == uint.MaxValue)
                        {
                            int start = body.StartOffset + 8;
                            int end = Array.IndexOf(zone, (byte)0, start, body.EndOffset - start);
                            if (end < 0) break;
                            patch.Localized.Add(new(name, Encoding.Latin1.GetString(zone, start, end - start)));
                            continue;
                        }
                        if (!pc && !wii && References().TryResolve(pointer, out _, out var value))
                        {
                            patch.Localized.Add(new(name, Encoding.Latin1.GetString(value.Span)));
                            continue;
                        }
                        break;
                    case "stringtable" when WaWStringTableReader.TryRead(zone, body.StartOffset, pc, out var table)
                        && table.EndOffset == body.EndOffset && table.Name == name:
                        if (catalog.ResolvedTables.TryGetValue(entry.PoolOffset, out var resolved))
                            table = resolved;
                        else if (!pc && !wii && table.Cells.Any(c => c.IsUnresolved))
                            table = References().ResolveTables([table])[0];
                        if (table.Cells.Any(c => c.IsUnresolved)) break;
                        if (table.Cells.Sum(c => c.Value == null ? 0L : c.Value.Length + 1L) > WaWStringTableReader.MaxTextBytes ||
                            table.Cells.Any(c => c.Value?.Length >= WaWStringTableReader.MaxStringBytes))
                        {
                            reason = "expanded text exceeds table limits";
                            break;
                        }
                        patch.Tables.Add(table);
                        continue;
                }
            }
            // Show missing scripts and text before the often much larger list of other assets.
            var omissions = portable ? patch.Skipped : otherAssets;
            omissions.Add($"{entry.TypeName} · {reason} · #{entry.Index + 1} {entry.Body?.Name}".TrimEnd());
        }
        patch.AllRawFilesVerified = catalog.Entries.All(e => e.Verified) &&
            catalog.Entries.Count(e => e.TypeName == "rawfile" && !e.IsZoneFooter) == patch.Raw.Count;
        patch.Skipped.AddRange(otherAssets);
        return patch;
    }

    internal void Verify(byte[] zone, Platform target, string name)
    {
        bool pc = target == Platform.PC, xbox = target == Platform.Xbox360, wii = target == Platform.Wii;
        var validation = target == Platform.PS3 ? WaWPs3Validator.VerifyStructure(zone) : null;
        if (validation?.Issues.FirstOrDefault(i => i.Severity != WaWValidationSeverity.Warning) is { } issue)
            throw new InvalidDataException($"PS3 patch validation failed · {issue.Message}");
        var catalog = validation?.Catalog ?? ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, xbox, pc, wii);
        var saved = Read(zone, catalog, pc, wii, xbox);
        if (saved.Footer != name || saved.Skipped.Count != 0 ||
            saved.Raw.Count != Raw.Count || saved.Localized.Count != Localized.Count || saved.Tables.Count != Tables.Count)
            throw new InvalidDataException("The target reader could not verify the patch asset list and footer.");
        foreach (var (a, b) in Raw.Zip(saved.Raw))
            if (a.Name != b.Name || !a.Data.AsSpan().SequenceEqual(b.Data))
                throw new InvalidDataException($"Raw file changed during conversion · {a.Name}");
        foreach (var (a, b) in Localized.Zip(saved.Localized))
            if (a.Reference != b.Reference || a.Value != b.Value)
                throw new InvalidDataException($"Localized text changed during conversion · {a.Reference}");
        foreach (var (a, b) in Tables.Zip(saved.Tables))
            if (a.Name != b.Name || a.RowCount != b.RowCount || a.ColumnCount != b.ColumnCount ||
                !a.Cells.Select(c => c.Value).SequenceEqual(b.Cells.Select(c => c.Value)))
                throw new InvalidDataException($"String table changed during conversion · {a.Name}");
    }
}
