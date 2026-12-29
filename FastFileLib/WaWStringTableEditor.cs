using System.Buffers.Binary;
using System.Text;

namespace FastFileLib;

/// <summary>Cell identity survives resizes of assets earlier in the same asset pool.</summary>
public sealed record WaWStringTableEdit(int Pool, int Index, string? Original, string Text);

public static class WaWStringTableEditor
{
    private sealed record Write(int Asset, int Field, int File, int Block, int OldSize, string Text);

    public static void Validate(WaWStringTable table, WaWStringTableEdit edit)
    {
        if ((uint)edit.Index >= table.Cells.Count || table.Name.StartsWith(',') ||
            table.Cells[edit.Index].IsUnresolved || table.Cells[edit.Index].Value != edit.Original)
            throw new InvalidDataException($"The source cell in {table.Name} is unresolved or has changed. Reopen the table.");
        if (table.Cells[edit.Index].UsedOutsideTables && edit.Text != edit.Original)
            throw new InvalidDataException("Another asset uses this cell's text. Editing it would change that asset.");
        if (edit.Text == null || edit.Text.Length >= WaWStringTableReader.MaxStringBytes ||
            edit.Text.Any(c => c is '\0' or > '\u00ff'))
            throw new InvalidDataException($"Enter up to {WaWStringTableReader.MaxStringBytes - 1:N0} Latin-1 characters without NUL.");
    }

    public static byte[] Replace(byte[] zone, IReadOnlyCollection<WaWStringTableEdit> changes) =>
        Replace(zone, changes, Platform.PS3);

    // Localize and StringTable both store inline XStrings in block 4. Splice
    // them together in loader order, after any preceding raw file resizes.
    internal static byte[] Replace(byte[] zone, IReadOnlyCollection<WaWStringTableEdit> changes, Platform platform,
        IReadOnlyDictionary<int, string>? localizedByPool = null)
    {
        WaWStringReferences Read(byte[] bytes, WaWBlock4Relocation? relocation = null) =>
            WaWStringReferences.InspectForResize(bytes, platform, relocation);

        if (changes.Count == 0 && localizedByPool is not { Count: > 0 }) return zone;
        bool pc = platform == Platform.PC;
        var trace = new WaWBlock4Relocation { LittleEndian = pc };
        var before = Read(zone, trace);
        var ranges = before.AssetRanges;
        var tables = Tables(before);
        var edits = new Dictionary<(int Pool, int Index), string?>();
        var owners = new HashSet<int>();
        foreach (var change in changes)
        {
            if (!tables.TryGetValue(change.Pool, out var table))
                throw new InvalidDataException($"Missing string table at pool offset 0x{change.Pool:X}.");
            Validate(table, change);
            if (!edits.TryAdd((change.Pool, change.Index), change.Text))
                throw new InvalidDataException($"Duplicate edit in {table.Name} at cell {change.Index}.");
            var cell = table.Cells[change.Index];
            if (cell.Pointer == uint.MaxValue && cell.Value != change.Text)
                owners.Add(cell.StringOffset!.Value);
        }

        var writes = new List<Write>();
        int localizedCount = 0;
        int delta = 0;
        for (int i = 0; i < ranges.Count; i++)
        {
            var range = ranges[i];
            if (localizedByPool != null && localizedByPool.TryGetValue(range.PoolOffset, out var text))
            {
                int start = range.StartOffset;
                int length = range.EndOffset - start - 8;
                if (range.TypeId != FastFileConstants.GetLocalizeAssetType(GameVersion.WaW, platform == Platform.Xbox360,
                        pc, platform == Platform.Wii) || length < 2 || zone.AsSpan(start, 8).ContainsAnyExcept((byte)0xFF) ||
                    range.BlockEndOffset - range.BlockStartOffset != length)
                    throw new InvalidDataException($"Expected an inline localization record at 0x{start:X}.");
                int oldSize = zone.AsSpan(start + 8, length).IndexOf((byte)0) + 1;
                if (oldSize == 0 || oldSize >= length)
                    throw new InvalidDataException($"Missing localized text terminator at 0x{start:X}.");
                writes.Add(new(i, start, start + 8, range.BlockStartOffset, oldSize, text));
                delta = checked(delta + text.Length + 1 - oldSize);
                localizedCount++;
                continue;
            }
            if (!tables.TryGetValue(range.PoolOffset, out var table)) continue;
            int cursor = table.StringDataOffset;
            int bytes = table.EndOffset - cursor;
            for (int j = 0; j < table.Cells.Count; j++)
            {
                var cell = table.Cells[j];
                int size = cell.Pointer == uint.MaxValue ? cell.Value!.Length + 1 : 0;
                // Detach other cells that would otherwise inherit the new text. A packed
                // user outside a table remains in the trace and prevents the edit.
                bool detach = size == 0 && cell.StringOffset is int offset && owners.Contains(offset);
                string? value = edits.GetValueOrDefault((range.PoolOffset, j), cell.Value);
                if (detach || value != cell.Value)
                {
                    int field = table.CellArrayOffset + j * 4;
                    int block = range.BlockEndOffset - (range.EndOffset - cursor);
                    writes.Add(new(i, field, cursor, block, size, value!));
                    int growth = value!.Length + 1 - size;
                    bytes = checked(bytes + growth);
                    delta = checked(delta + growth);
                }
                cursor += size;
            }
            if (bytes > WaWStringTableReader.MaxTextBytes)
                throw new InvalidDataException($"The edited text in {table.Name} exceeds the 8 MiB table limit.");
        }
        if (localizedCount != (localizedByPool?.Count ?? 0))
            throw new InvalidDataException("A localization record could not be located after resizing.");
        if (writes.Count == 0) return zone;

        byte[] adjusted = trace.ResizeStrings(zone, before,
            writes.Select(w => (w.Asset, w.Field, w.Block, w.OldSize, w.Text.Length + 1)));
        byte[] output = new byte[checked(zone.Length + delta)];
        int source = 0, destination = 0, tableStart = 0, lastAsset = -1;
        foreach (var write in writes)
        {
            var range = ranges[write.Asset];
            if (lastAsset != write.Asset)
            {
                tableStart = range.StartOffset + destination - source;
                lastAsset = write.Asset;
            }
            int length = write.File - source;
            adjusted.AsSpan(source, length).CopyTo(output.AsSpan(destination));
            destination += length;
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(tableStart + write.Field - range.StartOffset), uint.MaxValue);
            destination += Encoding.Latin1.GetBytes(write.Text, output.AsSpan(destination));
            output[destination++] = 0;
            source = write.File + write.OldSize;
        }
        adjusted.AsSpan(source).CopyTo(output.AsSpan(destination));
        FastFileConstants.WriteUInt32(output, 0, checked((uint)(FastFileConstants.ReadUInt32(zone, 0, pc) + (long)delta)), pc);
        FastFileConstants.WriteUInt32(output, FastFileConstants.BlockSizeLargeOffset, (uint)trace.RequiredSize, pc);

        var after = Read(output);
        trace.VerifyLayout(before, after);
        VerifyTables(before, after, tables, edits);
        if (localizedCount > 0)
            foreach (var range in after.AssetRanges)
                if (localizedByPool!.TryGetValue(range.PoolOffset, out var expected))
                {
                    int value = range.StartOffset + 8;
                    if (value + expected.Length >= range.EndOffset || output[value + expected.Length] != 0 ||
                        !output.AsSpan(value, expected.Length).SequenceEqual(Encoding.Latin1.GetBytes(expected)))
                        throw new InvalidDataException($"Unexpected localized text for '{range.Name}' after relocation.");
                }
        return output;
    }

    internal static void VerifyTables(WaWStringReferences before, WaWStringReferences after,
        Dictionary<int, WaWStringTable>? tables = null, Dictionary<(int Pool, int Index), string?>? edits = null)
    {
        var ranges = before.AssetRanges;
        tables ??= Tables(before);
        var saved = Tables(after);
        for (int i = 0; i < ranges.Count; i++)
        {
            var old = ranges[i];
            var current = after.AssetRanges[i];
            if (old.TypeId != current.TypeId || old.PoolOffset != current.PoolOffset || old.Name != current.Name)
                throw new InvalidDataException($"Asset {i} changed identity after relocation.");
            if (!tables.TryGetValue(old.PoolOffset, out var table)) continue;
            if (!saved.TryGetValue(old.PoolOffset, out var reopened) || table.RowCount != reopened.RowCount ||
                table.ColumnCount != reopened.ColumnCount)
                throw new InvalidDataException($"The layout of {table.Name} changed.");
            for (int j = 0; j < table.Cells.Count; j++)
                if (reopened.Cells[j].IsUnresolved ||
                    reopened.Cells[j].Value != (edits?.GetValueOrDefault((old.PoolOffset, j)) ?? table.Cells[j].Value))
                    throw new InvalidDataException($"Unexpected value in {table.Name} at cell {j}.");
        }
    }

    internal static Dictionary<int, WaWStringTable> Tables(WaWStringReferences references) =>
        references.AssetRanges.Where(a => a.StringTable != null).ToDictionary(a => a.PoolOffset,
            a => references.ResolveTables([a.StringTable!])[0]);
}
