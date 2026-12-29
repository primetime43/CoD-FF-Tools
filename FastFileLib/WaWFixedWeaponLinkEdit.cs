namespace FastFileLib;

/// <summary>A packed WeaponDef link or a binding in a numbered table slot. Names are resolved against the file's own loader order.</summary>
public readonly record struct WaWFixedWeaponLinkEdit(int Pool, int Field, string Original, string Target, int? BindingIndex = null)
{
    internal static void Check(byte[] data, Platform platform, ZoneAssetCatalog catalog,
        IReadOnlyList<WaWAssetRange>? ranges, IReadOnlyCollection<WaWFixedWeaponLinkEdit>? edits, bool reopened)
    {
        if (edits is not { Count: > 0 }) return;
        if (ranges == null || !catalog.HasNativeLayout)
            throw new InvalidDataException("Weapon links require a complete allocation walk.");
        // All choices must come from the same snapshot, including swaps across owners.
        var writes = new List<(int Offset, byte[] Bytes)>();
        var written = new HashSet<int>();
        foreach (var group in edits.GroupBy(edit => edit.Pool))
        {
            var weapon = ranges.FirstOrDefault(r => r.PoolOffset == group.Key);
            if (weapon.WeaponPlatform != platform || weapon.WeaponPreview is not { } preview ||
                !WaWWeaponDefinition.IsLocal(weapon.Name))
                throw new InvalidDataException($"Missing local weapon at pool 0x{group.Key:X}.");
            var links = preview.Links().Where(link => link.HeaderOffset.HasValue)
                .ToDictionary(link => link.HeaderOffset!.Value);
            WaWWeaponTableEditor? tables = null;
            Dictionary<int, Dictionary<string, uint>>? choices = null;
            foreach (var edit in group)
            {
                int field = edit.Field;
                if (string.IsNullOrEmpty(edit.Target) || string.IsNullOrEmpty(edit.Original))
                    throw new InvalidDataException($"Empty weapon binding at +0x{field:X}.");
                if (edit.BindingIndex is int index)
                {
                    // Resolve the child again by owner and slot, since a raw file resize can move it.
                    tables ??= new WaWWeaponTableEditor(data, weapon, ranges, null, true);
                    var row = tables.Fields.FirstOrDefault(f => f.Parent == field && f.BindingIndex == index);
                    if (row == null || row.Kind is not (WaWWeaponTableKind.ScriptId or WaWWeaponTableKind.Sound) ||
                        row.Locked || !written.Add(row.Offset))
                        throw new InvalidDataException($"Missing, duplicate or locked binding at +0x{field:X} slot {index}.");
                    if (row.Value == edit.Target) continue;
                    if (reopened || row.Value != edit.Original)
                        throw new InvalidDataException($"Unexpected {weapon.Name} binding for {row.Name}.");
                    tables.Set(row.Offset, edit.Target);
                    byte[] binding = new byte[row.Size];
                    tables.WriteBinding(binding, row, edit.Target, platform == Platform.PC);
                    writes.Add((row.WriteOffset, binding));
                    continue;
                }
                if (!links.TryGetValue(field, out var link) || !written.Add(weapon.StartOffset + field) ||
                    !preview.Addresses.TryGetValue(field, out var address) || address.Pointer is 0 or >= uint.MaxValue - 1 ||
                    FastFileConstants.ReadUInt32(data, weapon.StartOffset + field, platform == Platform.PC) != address.Pointer)
                    throw new InvalidDataException($"Missing, duplicate or read-only weapon link at +0x{field:X}.");

                // On Save the editor already holds the new pointer. Reopening must
                // resolve its name again, including after a block 4 relocation.
                if (link.Name == edit.Target) continue;
                if (reopened || link.Name != edit.Original)
                    throw new InvalidDataException($"Unexpected {weapon.Name} binding at +0x{field:X}.");
                choices ??= WaWWeaponLinkEditor.Targets(data, weapon, ranges);
                if (!choices.TryGetValue(field, out var targets) || !targets.TryGetValue(edit.Target, out uint target))
                    throw new InvalidDataException($"No earlier compatible target for {link.Slot}.");
                byte[] pointer = new byte[4];
                FastFileConstants.WriteUInt32(pointer, 0, target, platform == Platform.PC);
                writes.Add((weapon.StartOffset + field, pointer));
            }
        }
        foreach (var (offset, bytes) in writes) bytes.CopyTo(data, offset);
    }

    /// <summary>Apply one weapon dialog atomically and refresh resolved links and dependencies.</summary>
    public static IReadOnlyList<WaWAssetRange> Apply(byte[] data, WaWAssetRange weapon,
        IReadOnlyDictionary<int, string> changes, WaWWeaponTableEditor? tables, out ZoneAssetCatalog updated)
    {
        var platform = weapon.WeaponPlatform;
        IReadOnlyList<WaWAssetRange> Read(out ZoneAssetCatalog catalog, bool dependencies)
        {
            if (platform != Platform.Xbox360)
                return ZoneAssetCatalog.ReadWaWInlinePreviews(data, platform, out catalog, dependencies);
            catalog = ZoneAssetCatalog.ReadVerifiedWaWXbox360(data, out var walk, dependencies);
            return walk.AssetRanges;
        }

        var ranges = Read(out var before, false);
        var current = ranges.FirstOrDefault(r => r.PoolOffset == weapon.PoolOffset);
        if (current.StartOffset != weapon.StartOffset || current.EndOffset != weapon.EndOffset ||
            current.Name != weapon.Name || current.WeaponPreview == null || weapon.WeaponPreview == null)
            throw new InvalidDataException("The weapon changed. Reopen it before editing links.");
        var scalars = new Dictionary<int, string>();
        var links = new List<WaWFixedWeaponLinkEdit>();
        foreach (var (field, value) in changes)
        {
            if (weapon.WeaponPreview.FieldNames.TryGetValue(field, out string? name))
                links.Add(new(weapon.PoolOffset, field, name.TrimStart(','), value));
            else scalars.Add(field, value);
        }
        if (tables != null)
            foreach (var row in tables.Modified.Where(row => !row.Numeric))
            {
                if (row.BindingIndex is not int index ||
                    !WaWWeaponTableEditor.Rows(current).Any(f => f.Offset == row.Offset && f.Parent == row.Parent &&
                        f.BindingIndex == index && f.Value == row.Value))
                    throw new InvalidDataException($"The binding for {row.Name} changed. Reopen the weapon.");
                links.Add(new(weapon.PoolOffset, row.Parent, row.Value, tables.Value(row.Offset), index));
            }
        if (links.Count == 0) throw new InvalidDataException("Select a weapon link to change.");
        byte[] header = WaWWeaponDefinition.Header(data, current).ToArray();
        var previous = tables?.Modified.ToDictionary(f => f.WriteOffset, f => data.AsSpan(f.WriteOffset, f.Size).ToArray());
        try
        {
            Check(data, platform, before, ranges, links, false);
            WaWWeaponDefinition.ApplyFixedNumbers(data, current, scalars, tables, ranges);
            var result = Read(out updated, true);
            Check(data, platform, updated, result, links, true);
            if (!before.Entries.SequenceEqual(updated.Entries))
                throw new InvalidDataException("The weapon edit changed the asset layout.");
            return result;
        }
        catch
        {
            header.CopyTo(data, current.StartOffset);
            if (previous != null)
                foreach (var (offset, bytes) in previous) bytes.CopyTo(data, offset);
            throw;
        }
    }
}
