using System.Buffers.Binary;

namespace FastFileLib.Iw4;

// Only XStrings within a verified trailing run of tables may be rebased. Names
// preceding the first cell array and text in earlier assets keep their addresses.
internal sealed class Iw4TableSuffix
{
    private readonly Dictionary<int, StringTable> _unchanged = [];

    public int Replace(byte[] zone, IReadOnlyList<ZoneAssetEntry> rows, int first, PortableDataAsset replacement,
        ref byte[] encoded, List<(int Start, int End, byte[] Bytes)> edits)
    {
        var walk = new Iw4ZoneReader(zone).Read();
        var slots = walk.AssetList.Assets;
        var original = Read(first);
        int start = original.CellBlockOffset!.Value;
        int oldCursor = start, newCursor = start;
        var targets = new Dictionary<int, int>();
        var byValue = new Dictionary<string, int>(StringComparer.Ordinal);
        var cells = replacement.Rows!;
        newCursor = checked(start + cells.Length * cells[0].Length * 8);
        foreach (var row in cells)
        foreach (var cell in row)
        {
            string value = cell!; // Validated during IW4 encoding.
            byValue.TryAdd(value, newCursor);
            newCursor = checked(newCursor + value.Length + 1);
        }

        // A shared table name has no inline bytes. Keep its original direct pointer.
        if (original.NamePtr!.Kind == PointerKind.Offset)
        {
            encoded = [.. encoded.AsSpan(0, 16), .. encoded.AsSpan(17 + original.Name.Length)];
            BinaryPrimitives.WriteInt32BigEndian(encoded, original.NamePtr.Raw);
        }

        for (int i = first; i < rows.Count && rows[i].TypeName == "stringtable"; i++)
        {
            var table = Read(i);
            var body = rows[i].Body!;
            if (i != first)
            {
                _unchanged.Add(i, table);
                Visit(table.NamePtr!, body.StartOffset);
                oldCursor = checked(oldCursor + 3) & ~3;
                newCursor = checked(newCursor + 3) & ~3;
            }
            if (table.CellBlockOffset != oldCursor)
                throw new InvalidDataException($"Cell allocation mismatch for '{table.Name}'.");
            int length = checked(table.Strings.Length * 8);
            oldCursor = checked(oldCursor + length);
            if (i != first) newCursor = checked(newCursor + length);
            for (int j = 0; j < table.Strings.Length; j++)
            {
                var pointer = table.Strings[j].StringPtr!;
                if (pointer.IsInsert) throw new InvalidDataException("Unsupported inserted table string.");
                if (i != first)
                    Visit(pointer, table.StringsPtr!.SourceOffset + j * 8);
                else if (pointer.Kind == PointerKind.Inline)
                {
                    if (byValue.TryGetValue(pointer.Result!, out int address)) targets.Add(oldCursor, address);
                    oldCursor = checked(oldCursor + pointer.Result!.Length + 1);
                }
            }
        }
        return newCursor - oldCursor;

        StringTable Read(int i)
        {
            if (slots[i].XAssetPtr is not { Raw: -1, Result: StringTable
                { CellBlockOffset: not null, IsComplete: true, NamePtr.IsInsert: false, StringsPtr.Raw: -1 } table } ||
                rows[i].Level != AssetParseLevel.Full)
                throw new InvalidDataException($"Unverified table at slot {i + 1}.");
            return table;
        }

        void Visit(ZonePointer<string> pointer, int field)
        {
            if (pointer.Kind == PointerKind.Inline)
            {
                targets.Add(oldCursor, newCursor);
                oldCursor = checked(oldCursor + pointer.Result!.Length + 1);
                newCursor = checked(newCursor + pointer.Result.Length + 1);
                return;
            }
            if (pointer.Kind != PointerKind.Offset || pointer.StreamBlockIndex != (int)ZoneStreamBlock.Large)
                throw new InvalidDataException($"Unexpected XString at 0x{field:X}.");
            if (pointer.Offset < start) return;
            if (!targets.TryGetValue(pointer.Offset, out int moved) || (uint)moved >= 0x10000000)
                throw new InvalidDataException($"A later table needs shared text at 0x{field:X}. Keep that text in the replacement.");
            if (pointer.Offset == moved) return;
            byte[] bytes = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, checked(0x40000001 + moved));
            edits.Add((field, field + 4, bytes));
        }
    }

    public bool Contains(int index) => _unchanged.ContainsKey(index);

    public void Verify(byte[] result)
    {
        if (_unchanged.Count == 0) return;
        var slots = new Iw4ZoneReader(result).Read().AssetList.Assets;
        foreach (var (index, prior) in _unchanged)
        {
            if (slots[index].XAssetPtr?.Result is not StringTable { IsComplete: true } current ||
                current.Name != prior.Name || current.ColumnCount != prior.ColumnCount || current.RowCount != prior.RowCount ||
                !current.Strings.Select(c => (c.String, c.Hash)).SequenceEqual(prior.Strings.Select(c => (c.String, c.Hash))))
                throw new InvalidDataException($"Rebuilding changed a dependent table at slot {index + 1}.");
        }
    }
}
