using System.Text;

namespace FastFileLib;

/// <summary>Value holds the field's 32 raw bits before platform byte ordering, including for floats.</summary>
public readonly record struct WaWFixedWeaponEdit(int Pool, int Header, int Field, int Value);

public readonly record struct WaWFixedLightEdit(int Pool, WaWPrimaryLight Original, WaWPrimaryLight Updated);

public readonly record struct WaWFixedClipEdit(int Pool, WaWPlayerClip Brush, WaWClipState State);

/// <summary>Apply edits at original offsets before resizing raw files or relocating tracked tables.</summary>
public static class WaWFixedLayoutSave
{
    public static bool Supports(ZoneAssetCatalog catalog, Platform platform) =>
        catalog.Total.Total != 0 && catalog.Total.Verified == catalog.Total.Total &&
        platform is Platform.Xbox360 or Platform.PC or Platform.Wii;

    public static string? LocalizedTextError(string key, string text, int capacity, Platform? platform, bool canResize)
    {
        if (capacity < 0 || !canResize && text.Length > capacity)
            return $"'{key}' must fit within its original {Math.Max(0, capacity):N0}-byte text allocation.";
        if (platform == Platform.Xbox360 && text.Length >= WaWStringReferences.MaxStringBytes)
            return $"'{key}' exceeds the Xbox 360 reader limit of {WaWStringReferences.MaxStringBytes - 1:N0} bytes.";
        if (text.Any(c => c is '\0' or > '\u00ff'))
            return $"'{key}' requires Latin-1 text without NUL.";
        return null;
    }

    internal static Dictionary<int, string> ApplyInlineText(byte[] source, byte[] data, Platform platform,
        IReadOnlyDictionary<int, ZoneAssetEntry> byHeader, IReadOnlyDictionary<int, string> textByHeader,
        bool canResize, bool shrinkLocalizedText)
    {
        var resizedText = new Dictionary<int, string>();
        foreach (var (header, value) in textByHeader)
        {
            if (!byHeader.TryGetValue(header, out var entry) || !entry.Editable || entry.TypeName != "localize" ||
                entry.Body is not { Name: { } key } body || body.EndOffset - header < 10 ||
                source.AsSpan(header, 8).ContainsAnyExcept((byte)0xFF))
                throw new InvalidDataException($"No editable inline localized text at 0x{header:X}.");
            int length = source.AsSpan(header + 8, body.EndOffset - header - 8).IndexOf((byte)0);
            if (LocalizedTextError(key, value, length, platform, canResize) is { } error)
                throw new InvalidDataException(error);
            // Keep space padding for existing callers unless they requested exact lengths.
            if (value.Length > length || shrinkLocalizedText && canResize && value.Length < length)
                resizedText.Add(entry.PoolOffset, value);
            else
                Encoding.Latin1.GetBytes(value.PadRight(length), data.AsSpan(header + 8, length));
        }
        return resizedText;
    }

    internal static Dictionary<int, WaWStringTable> InlineTables(IReadOnlyList<ZoneAssetEntry> entries,
        byte[] zone, bool pc)
    {
        var tables = new Dictionary<int, WaWStringTable>();
        // Packed strings can only refer back to already loaded data. A mixed
        // prefix cannot alias a value in a later, entirely inline text suffix.
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (entry.Level != AssetParseLevel.Full || entry.TypeName is not ("rawfile" or "localize" or "stringtable"))
                break;
            var body = entry.Body!;
            if (entry.TypeName == "localize" && (body.EndOffset - body.StartOffset < 8 ||
                zone.AsSpan(body.StartOffset, 8).ContainsAnyExcept((byte)0xFF))) break;
            if (entry.TypeName != "stringtable") continue;
            if (!WaWStringTableReader.TryRead(zone, body.StartOffset, pc, out var table) ||
                table.EndOffset != body.EndOffset || table.Cells.Any(c => c.IsUnresolved)) break;
            if (table.Cells.Any(c => c.Pointer == uint.MaxValue && c.Value?.Length > 0))
                tables.Add(entry.PoolOffset, table);
        }
        return tables;
    }

    public static void ValidateCell(WaWStringTable table, WaWStringTableEdit edit)
    {
        WaWStringTableEditor.Validate(table, edit);
        var cell = table.Cells[edit.Index];
        if (cell.Pointer != uint.MaxValue || cell.StringOffset == null || cell.Value == null)
            throw new InvalidDataException("Only inline string table values can be changed in this layout.");
        if (edit.Text.Length != cell.Value.Length)
            throw new InvalidDataException($"This platform requires exactly {cell.Value.Length} Latin-1 characters in this cell.");
    }

    public static int Save(byte[] source, Platform platform, string zonePath, string? fastFilePath,
        IReadOnlyDictionary<int, byte[]> rawByHeader, IReadOnlyDictionary<int, string> textByHeader,
        IReadOnlyCollection<WaWStringTableEdit> cells, bool signed = false, string? original = null,
        IReadOnlyCollection<WaWFixedWeaponEdit>? weapons = null, IReadOnlyCollection<WaWFixedSoundEdit>? sounds = null,
        IReadOnlyCollection<WaWFixedAnimationEdit>? animations = null,
        IReadOnlyCollection<WaWFixedMaterialEdit>? materials = null,
        IReadOnlyCollection<WaWFixedEntityEdit>? entities = null,
        IReadOnlyCollection<WaWFixedClipEdit>? clips = null,
        IReadOnlyCollection<WaWFixedPlacementEdit>? placements = null,
        IReadOnlyCollection<WaWFixedLightEdit>? lights = null,
        IReadOnlyCollection<WaWFixedNavigationEdit>? navigation = null,
        IReadOnlyCollection<WaWFixedImageEdit>? images = null,
        IReadOnlyCollection<WaWFixedRenderingEdit>? rendering = null,
        IReadOnlyCollection<WaWFixedEmitterEdit>? emitters = null,
        IReadOnlyCollection<WaWFixedCurveEdit>? curves = null,
        IReadOnlyCollection<WaWFixedPhysicsEdit>? physics = null,
        IReadOnlyCollection<WaWFixedDestructibleEdit>? destructibles = null,
        IReadOnlyDictionary<int, int>? rawAllocations = null,
        IReadOnlyCollection<WaWFixedMenuEdit>? menus = null,
        IReadOnlyCollection<WaWFixedMaterialAssignment>? assignments = null,
        IReadOnlyCollection<WaWFixedWeaponTableEdit>? weaponTables = null,
        IReadOnlyCollection<WaWFixedWeaponLinkEdit>? weaponLinks = null, bool shrinkLocalizedText = false)
    {
        if (platform is not (Platform.PC or Platform.Wii or Platform.Xbox360))
            throw new ArgumentOutOfRangeException(nameof(platform));
        bool pc = platform == Platform.PC, xbox = platform == Platform.Xbox360, wii = platform == Platform.Wii;
        List<WaWAssetRange>? previews = assignments is { Count: > 0 } || menus is { Count: > 0 } || materials is { Count: > 0 } || clips is { Count: > 0 } ||
            placements is { Count: > 0 } || lights is { Count: > 0 } || navigation is { Count: > 0 } ||
            images is { Count: > 0 } || rendering is { Count: > 0 } || emitters is { Count: > 0 } ||
            weaponLinks is { Count: > 0 } || weaponTables is { Count: > 0 } ||
            curves is { Count: > 0 } || physics is { Count: > 0 } || destructibles is { Count: > 0 } ? [] : null;
        ZoneAssetCatalog Read(byte[] data)
        {
            int header = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, xbox, pc, wii);
            if (!ZoneAssetPool.TryLocate(data, GameVersion.WaW, xbox, pc, wii, out _, out int pool))
                throw new InvalidDataException($"Invalid {platform} asset table.");
            int count = (int)FastFileConstants.ReadUInt32(data, header - 8, pc);
            WaWStringReferences? walk = null;
            var catalog = xbox ? ZoneAssetCatalog.ReadWaWXbox360(data, pool, count, out walk) :
                ZoneAssetCatalog.FromTable(data, pool, count, GameVersion.WaW, xbox, pc, wii, inlineModels: previews);
            if (!Supports(catalog, platform))
                throw new InvalidDataException($"Cannot verify every {platform} asset range. The original file was left unchanged.");
            int end = catalog.Entries[^1].Body!.EndOffset;
            if (!WaWZoneAssetList.MatchesPayload(data, header, end, pc))
                throw new InvalidDataException($"The {platform} asset stream does not match the declared payload or padding.");
            if (xbox && (walk == null || walk.VerifiedEndBlockOffset !=
                FastFileConstants.ReadUInt32(data, FastFileConstants.BlockSizeLargeOffset, pc)))
                throw new InvalidDataException("The Xbox 360 block 4 allocation does not match the loaded assets.");
            if (walk != null && previews != null) previews.AddRange(walk.AssetRanges);
            return catalog;
        }

        void CheckMaterials(byte[] bytes, ZoneAssetCatalog catalog, bool reopened)
        {
            if (previews == null || materials is not { Count: > 0 } && rendering is not { Count: > 0 }) return;
            if (rendering?.Any(e => e.IsSampler) == true && !WaWFixedRenderingEdit.SupportsSamplers(catalog, platform))
                throw new InvalidDataException("This layout has unsupported or shared texture tables.");
            if (materials is { Count: > 0 } && !WaWFixedMaterialEdit.Supports(catalog, platform))
                throw new InvalidDataException("This layout has unsupported or shared material constants.");
            var definitions = previews.SelectMany(r => (r.MaterialDetails ?? []).Select(m => (r.PoolOffset, Material: m)))
                .ToDictionary(x => (x.PoolOffset, x.Material.Offset), x => x.Material);
            var seen = new HashSet<int>();
            foreach (var edit in rendering ?? [])
            {
                if (!definitions.TryGetValue((edit.Pool, edit.Header), out var material) || !seen.Add(edit.Offset))
                    throw new InvalidDataException($"Missing material or duplicate rendering edit at 0x{edit.Header:X}.");
                edit.Check(bytes, platform, material, reopened);
            }
            foreach (var edit in materials ?? [])
            {
                if (!definitions.TryGetValue((edit.Pool, edit.Header), out var material) || !seen.Add(edit.Expected.ValueOffset))
                    throw new InvalidDataException($"Missing material or duplicate constant at 0x{edit.Header:X}.");
                var expected = reopened ? edit with { Expected = edit.Expected with { Value = edit.Value } } : edit;
                expected.Check(bytes, platform, material);
            }
        }

        void CheckClips(byte[] bytes, ZoneAssetCatalog catalog, byte[]? destination)
        {
            if (clips is not { Count: > 0 } || previews == null) return;
            var maps = previews.Where(r => r.CollisionMap.HasValue).ToDictionary(r => r.PoolOffset);
            var seen = new HashSet<int>();
            foreach (var group in clips.GroupBy(e => e.Pool))
            {
                if (!maps.TryGetValue(group.Key, out var range) || range.CollisionMap is not { } map ||
                    !catalog.Entries.Any(e => e.PoolOffset == group.Key && e.Editable && e.Body?.HasPlayerClips == true))
                    throw new InvalidDataException($"No editable collision map at pool offset 0x{group.Key:X}.");
                var available = WaWPlayerClip.Read(bytes, map).ToDictionary(b => b.Index);
                foreach (var edit in group)
                {
                    if (edit.Brush is not { } brush || !seen.Add(brush.Offset) ||
                        !available.TryGetValue(brush.Index, out var current) ||
                        !current.Matches(brush, destination == null ? edit.State : brush.Original))
                        throw new InvalidDataException($"Stale, missing or duplicate player clip in {range.Name}.");
                    if (destination != null)
                        foreach (var (offset, patch) in current.Patches(bytes, edit.State))
                            patch.CopyTo(destination, offset);
                }
            }
        }

        void CheckLights(ZoneAssetCatalog catalog, byte[]? destination)
        {
            if (lights is not { Count: > 0 }) return;
            if (xbox || previews == null)
                throw new InvalidDataException("No primary light writer for this layout.");
            var seen = new HashSet<int>();
            foreach (var group in lights.GroupBy(e => e.Pool))
            {
                var asset = previews.FirstOrDefault(r => r.PoolOffset == group.Key);
                if (asset.PrimaryLights is not { } records ||
                    !catalog.Entries.Any(e => e.PoolOffset == group.Key && e.Editable && e.TypeName == "com_map"))
                    throw new InvalidDataException($"No editable common world at pool offset 0x{group.Key:X}.");
                foreach (var edit in group)
                {
                    var original = edit.Original;
                    int offset = original.RecordOffset;
                    if (!seen.Add(offset) || (uint)original.Index >= records.Count ||
                        offset < asset.StartOffset || offset > asset.EndOffset - 0x48 || original.LittleEndian != pc)
                        throw new InvalidDataException($"Missing or duplicate primary light at 0x{offset:X}.");
                    var current = records[original.Index];
                    var patch = WaWPrimaryLightEditor.CreatePatch(source, original, edit.Updated);
                    var expected = WaWPrimaryLightEditor.ReadPatch(patch, original);
                    if (current != (destination == null ? expected : original) ||
                        edit.Updated with { Direction = expected.Direction, ExpandedCosine = expected.ExpandedCosine } != expected ||
                        (!edit.Updated.ExpandedCosine.Equals(original.ExpandedCosine) &&
                         !edit.Updated.ExpandedCosine.Equals(expected.ExpandedCosine)) ||
                        original.Type == 3 && edit.Updated.Direction != original.Direction)
                        throw new InvalidDataException($"Stale or unsupported edit to primary light #{original.Index} in {asset.Name}.");
                    if (destination != null) patch.CopyTo(destination, offset);
                }
            }
        }

        void CheckNavigation(ZoneAssetCatalog catalog, byte[] bytes, bool reopened)
        {
            if (navigation is not { Count: > 0 }) return;
            var seen = new HashSet<int>();
            foreach (var edit in navigation)
            {
                if (xbox || previews == null || !seen.Add(edit.Pool) ||
                    !catalog.Entries.Any(e => e.PoolOffset == edit.Pool && e.Editable && e.TypeName is "game_map_sp" or "game_map_mp"))
                    throw new InvalidDataException($"Missing, unsupported or duplicate game world at 0x{edit.Pool:X}.");
                edit.Check(source, bytes, previews, reopened);
            }
        }

        var before = Read(source);
        CheckMaterials(source, before, false);
        var byHeader = before.Entries.ToDictionary(e => e.Body!.StartOffset);
        var data = (byte[])source.Clone();
        WaWFixedMaterialAssignment.Check(before, previews, platform, assignments, data);
        WaWFixedMenuEdit.Check(data, platform, before, previews, menus, false);
        WaWFixedEmitterEdit.Check(data, platform, previews, emitters, false);
        WaWFixedCurveEdit.Check(data, platform, previews, curves, false);
        WaWFixedWeaponTableEdit.Check(data, platform, previews, weaponTables, false);
        WaWFixedWeaponLinkEdit.Check(data, platform, before, previews, weaponLinks, false);
        WaWFixedPhysicsEdit.Check(data, platform, previews, physics, false);
        WaWFixedDestructibleEdit.Check(data, platform, previews, destructibles, false);
        CheckClips(source, before, data);
        CheckLights(before, data);
        CheckNavigation(before, data, false);
        WaWFixedImageEdit.Check(source, data, platform, previews, images);
        var poses = WaWFixedPlacementEdit.Apply(source, data, platform, placements, previews);
        previews?.Clear();
        var resizedFiles = new List<RawFileLocation>();
        var replacements = new Dictionary<int, byte[]>();
        foreach (int header in rawByHeader.Keys.Union(rawAllocations?.Keys ?? []))
        {
            if (!byHeader.TryGetValue(header, out var entry) || !entry.Editable || entry.IsZoneFooter ||
                entry.TypeName != "rawfile" || RawFileScanner.ReadBody(source, entry.Body!, GameVersion.WaW, pc) is not { } raw)
                throw new InvalidDataException($"No editable raw file at 0x{header:X}.");
            int size = rawAllocations?.GetValueOrDefault(header, raw.DataSize) ?? raw.DataSize;
            var content = rawByHeader.GetValueOrDefault(header, raw.Data);
            if (pc && raw.Name.EndsWith(".bik", StringComparison.OrdinalIgnoreCase))
            {
                if (size != raw.DataSize || content.Length != size || !RawFileScanner.IsBinkPayload(content))
                    throw new InvalidDataException($"Replace {raw.Name} with a Bink file of exactly {raw.DataSize:N0} bytes and a matching internal length.");
            }
            else if (size is < 0 or > RawFileScanner.MaxRawFileSize)
                throw new InvalidDataException($"Invalid allocation for {raw.Name}. The maximum is {RawFileScanner.MaxRawFileSize:N0} bytes.");
            if (content.Length > size && (rawByHeader.ContainsKey(header) || content.AsSpan(size).ContainsAnyExcept((byte)0)))
                throw new InvalidDataException($"{raw.Name} cannot fit in {size:N0} bytes. Shrinking can remove only trailing zero padding.");
            if (size != raw.DataSize)
            {
                if (size == 0 && entry.Index == before.Entries.Count - 1 && !Path.HasExtension(raw.Name))
                    throw new InvalidDataException($"Keep at least one byte allocated for {raw.Name}. An empty final record without an extension is a zone footer.");
                if (!entry.Body!.CanResizeRawFile)
                    throw new InvalidDataException(xbox ? $"Cannot resize {raw.Name} without verified Xbox 360 allocations and references." :
                        $"Cannot verify relocation for {raw.Name} on {platform}. Keep it within {raw.DataSize:N0} bytes.");
                resizedFiles.Add(raw);
                Array.Resize(ref content, size);
                replacements.Add(header, content);
            }
            else
            {
                content.CopyTo(data, raw.DataOffset);
                data.AsSpan(raw.DataOffset + content.Length, raw.DataSize - content.Length).Clear();
            }
        }
        var resizedText = ApplyInlineText(source, data, platform, byHeader, textByHeader, before.HasNativeLayout, shrinkLocalizedText);
        if (weapons is { Count: > 0 })
        {
            var seen = new HashSet<(int, int)>();
            foreach (var edit in weapons)
            {
                if (!seen.Add((edit.Header, edit.Field)) || !byHeader.TryGetValue(edit.Header, out var entry) ||
                    entry.PoolOffset != edit.Pool || entry.TypeName != "weapon" || !entry.Editable)
                    throw new InvalidDataException($"Missing, read-only or duplicate weapon edit at 0x{edit.Header:X} + 0x{edit.Field:X}.");
                WaWWeaponDefinition.WriteFixed(data.AsSpan(edit.Header, entry.Body!.EndOffset - edit.Header),
                    edit.Field, edit.Value, platform);
            }
        }
        foreach (var edit in materials ?? []) edit.Write(data, platform);
        foreach (var edit in rendering ?? []) edit.Write(data);
        var moved = new Dictionary<int, byte[]>();
        foreach (var edit in entities ?? [])
        {
            int offset = edit.Body.TextOffset;
            var owner = before.Entries.FirstOrDefault(e => e.PoolOffset == edit.Pool);
            if (owner == null || moved.ContainsKey(offset))
                throw new InvalidDataException($"Missing or duplicate entity text at 0x{offset:X}.");
            byte[] text = edit.Prepare(source, platform, owner);
            moved.Add(offset, text);
            text.CopyTo(data, offset);
        }
        var timings = new HashSet<int>();
        foreach (var edit in animations ?? [])
        {
            if (!byHeader.TryGetValue(edit.Header, out var entry) || !timings.Add(edit.FieldOffset(platform)))
                throw new InvalidDataException($"Missing or duplicate animation at 0x{edit.Header:X}.");
            edit.Apply(data, platform, entry);
        }
        var mixes = new Dictionary<int, WaWSoundMix>();
        foreach (var edit in sounds ?? [])
        {
            if (!byHeader.TryGetValue(edit.Header, out var entry) || mixes.ContainsKey(edit.AliasOffset))
                throw new InvalidDataException($"Missing or duplicate sound variant at 0x{edit.AliasOffset:X}.");
            mixes.Add(edit.AliasOffset, edit.Apply(data, platform, entry));
        }
        if ((xbox || before.HasNativeLayout) && (cells.Count > 0 || resizedText.Count > 0 || resizedFiles.Count > 0))
        {
            var writable = before.Entries.Where(e => e.TypeName == "stringtable" && e.Editable)
                .Select(e => e.PoolOffset).ToHashSet();
            if (cells.Any(c => !writable.Contains(c.Pool)))
                throw new InvalidDataException($"{platform} table edits require verified allocations and resolved cells.");
            // Raw headers have original file offsets. Table edits use stable pool
            // slots and can be applied after the raw file offsets have changed.
            VerifyFixed(data);
            previews?.Clear();
            var resized = resizedFiles.Count == 0 ? data :
                WaWRawFileResize.ResizeTracked(data, platform, replacements, resizedFiles);
            if (cells.Count > 0 || resizedText.Count > 0)
                resized = WaWStringTableEditor.Replace(resized, cells, platform, resizedText);
            return VerifiedZoneSave.Save(GameVersion.WaW, resized, zonePath, fastFilePath, platform, signed, original,
                reopened =>
                {
                    var relocated = Read(reopened);
                    WaWFixedMaterialAssignment.Check(relocated, previews, platform, assignments, relocated: true);
                    WaWFixedWeaponLinkEdit.Check(reopened, platform, relocated, previews, weaponLinks, true);
                    return relocated.Total.Verified;
                });
        }
        if (cells.Count > 0)
        {
            var tables = InlineTables(before.Entries, source, pc);
            if (tables.Count == 0)
                throw new InvalidDataException("The table and subsequent records must contain only fully decoded inline text assets.");
            var seen = new HashSet<(int, int)>();
            foreach (var edit in cells)
            {
                if (!seen.Add((edit.Pool, edit.Index)) || !tables.TryGetValue(edit.Pool, out var table))
                    throw new InvalidDataException($"Missing or duplicate table edit at 0x{edit.Pool:X}, cell {edit.Index}.");
                ValidateCell(table, edit);
                Encoding.Latin1.GetBytes(edit.Text, data.AsSpan(table.Cells[edit.Index].StringOffset!.Value, edit.Text.Length));
            }
        }

        if (resizedFiles.Count > 0)
        {
            VerifyFixed(data);
            previews?.Clear();
            var resized = InlineRawFileResize.ResizeTail(data, replacements, resizedFiles, pc);
            return VerifiedZoneSave.Save(GameVersion.WaW, resized, zonePath, fastFilePath, platform, signed, original,
                reopened => InlineRawFileResize.VerifyTail(before, Read(reopened), data, reopened, replacements, pc, GameVersion.WaW));
        }
        return VerifiedZoneSave.Save(GameVersion.WaW, data, zonePath, fastFilePath, platform, signed, original, VerifyFixed);

        int VerifyFixed(byte[] reopened)
        {
            var after = Read(reopened);
            WaWFixedMaterialAssignment.Check(after, previews, platform, assignments);
            WaWFixedMenuEdit.Check(reopened, platform, after, previews, menus, true);
            CheckMaterials(reopened, after, true);
            WaWFixedEmitterEdit.Check(reopened, platform, previews, emitters, true);
            WaWFixedCurveEdit.Check(reopened, platform, previews, curves, true);
            WaWFixedWeaponTableEdit.Check(reopened, platform, previews, weaponTables, true);
            WaWFixedWeaponLinkEdit.Check(reopened, platform, after, previews, weaponLinks, true);
            WaWFixedPhysicsEdit.Check(reopened, platform, previews, physics, true);
            WaWFixedDestructibleEdit.Check(reopened, platform, previews, destructibles, true);
            CheckClips(reopened, after, null);
            CheckLights(after, null);
            CheckNavigation(after, reopened, true);
            WaWFixedImageEdit.Check(reopened, null, platform, previews, images);
            WaWFixedPlacementEdit.Verify(reopened, poses, previews);
            if (!before.Entries.SequenceEqual(after.Entries))
                throw new InvalidDataException("The edited zone changed asset identities, ranges or coverage.");
            foreach (var (offset, text) in moved)
                if (!reopened.AsSpan(offset, text.Length).SequenceEqual(text))
                    throw new InvalidDataException($"Entity text at 0x{offset:X} did not survive reopening.");
            foreach (int offset in timings)
                if (!data.AsSpan(offset, 8).SequenceEqual(reopened.AsSpan(offset, 8)))
                    throw new InvalidDataException($"Animation timing at 0x{offset:X} did not survive reopening.");
            foreach (var (offset, mix) in mixes)
                if (WaWSoundMix.Read(reopened.AsSpan(offset + WaWSoundMix.Start(platform)), platform) != mix)
                    throw new InvalidDataException($"The mix for sound variant 0x{offset:X} did not survive reopening.");
            return after.Total.Verified;
        }
    }
}
