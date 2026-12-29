using System.Buffers.Binary;
using System.Text;

namespace FastFileLib;

/// <summary>Cell identity survives resizes of assets earlier in the same PS3 pool.</summary>
public sealed record WaWStringTableEdit(int Pool, int Index, string? Original, string Text);

public static class WaWStringTableEditor
{
    private sealed record Write(int Asset, int Field, int File, int Block, int OldSize, string Text);

    public static void Validate(WaWStringTable table, WaWStringTableEdit edit)
    {
        if ((uint)edit.Index >= table.Cells.Count || table.Name.StartsWith(',') ||
            table.Cells[edit.Index].IsUnresolved || table.Cells[edit.Index].Value != edit.Original)
            throw new InvalidDataException($"The source cell in {table.Name} is unresolved or has changed. Reopen the table.");
        if (edit.Text == null || edit.Text.Length >= WaWStringTableReader.MaxStringBytes ||
            edit.Text.Any(c => c is '\0' or > '\u00ff'))
            throw new InvalidDataException($"Enter up to {WaWStringTableReader.MaxStringBytes - 1:N0} Latin-1 characters without NUL.");
    }

    public static byte[] Replace(byte[] zone, IReadOnlyCollection<WaWStringTableEdit> changes)
    {
        if (changes.Count == 0) return zone;
        var trace = new WaWBlock4Relocation();
        var before = WaWPs3Validator.InspectForResize(zone, trace);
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
        int delta = 0;
        for (int i = 0; i < ranges.Count; i++)
        {
            var range = ranges[i];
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
        if (writes.Count == 0) return zone;

        byte[] adjusted = trace.ResizeCells(zone, before,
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
        BinaryPrimitives.WriteUInt32BigEndian(output, checked((uint)(BinaryPrimitives.ReadUInt32BigEndian(zone) + (long)delta)));
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(FastFileConstants.BlockSizeLargeOffset), (uint)trace.RequiredSize);

        var after = trace.VerifyResult(before, output);
        var saved = Tables(after);
        for (int i = 0; i < ranges.Count; i++)
        {
            var old = ranges[i];
            var current = after.AssetRanges[i];
            if (old.TypeId != current.TypeId || old.PoolOffset != current.PoolOffset || old.Name != current.Name)
                throw new InvalidDataException($"Asset {i} changed identity after a table edit.");
            if (!tables.TryGetValue(old.PoolOffset, out var table)) continue;
            if (!saved.TryGetValue(old.PoolOffset, out var reopened) || table.RowCount != reopened.RowCount ||
                table.ColumnCount != reopened.ColumnCount)
                throw new InvalidDataException($"The layout of {table.Name} changed.");
            for (int j = 0; j < table.Cells.Count; j++)
                if (reopened.Cells[j].IsUnresolved ||
                    reopened.Cells[j].Value != edits.GetValueOrDefault((old.PoolOffset, j), table.Cells[j].Value))
                    throw new InvalidDataException($"Unexpected value in {table.Name} at cell {j}.");
        }
        return output;
    }

    private static Dictionary<int, WaWStringTable> Tables(WaWStringReferences references) =>
        references.AssetRanges.Where(a => a.StringTable != null).ToDictionary(a => a.PoolOffset,
            a => references.ResolveTables([a.StringTable!])[0]);
}
