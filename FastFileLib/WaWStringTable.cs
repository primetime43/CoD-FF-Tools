using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace FastFileLib;

public readonly record struct WaWStringTableCell(uint Pointer, int? StringOffset, string? Value)
{
    public bool UsedOutsideTables { get; internal init; }
    public bool IsUnresolved => Pointer != 0 && StringOffset == null;
    public string DisplayText => IsUnresolved ? $"[unresolved 0x{Pointer:X8}]" : Value ?? "";
}

/// <summary>One WaW StringTable with an inline name and cell array.</summary>
public sealed record WaWStringTable(string Name, int RowCount, int ColumnCount, int HeaderOffset,
    int CellArrayOffset, int StringDataOffset, int EndOffset, IReadOnlyList<WaWStringTableCell> Cells)
{
    public void WriteCsv(TextWriter writer)
    {
        for (int row = 0; row < RowCount; row++)
        {
            for (int col = 0; col < ColumnCount; col++)
            {
                if (col > 0)
                    writer.Write(',');
                string value = Cells[row * ColumnCount + col].DisplayText;
                if (value.AsSpan().IndexOfAny(",\"\r\n") >= 0)
                {
                    writer.Write('"');
                    writer.Write(value.Replace("\"", "\"\""));
                    writer.Write('"');
                }
                else
                {
                    writer.Write(value);
                }
            }
            writer.WriteLine();
        }
    }
}

public static class WaWStringTableReader
{
    private const uint InlinePointer = uint.MaxValue;
    private const int HeaderSize = 0x10;
    internal const int MaxColumns = 1_000;
    internal const int MaxCells = 100_000;
    private const int MaxNameBytes = 1_024;
    internal const int MaxStringBytes = 16_384;
    internal const int MaxTextBytes = 8 * 1024 * 1024;

    public static bool TryRead(ReadOnlySpan<byte> zone, int offset, [NotNullWhen(true)] out WaWStringTable? table) =>
        TryRead(zone, offset, false, out table);

    public static bool TryRead(ReadOnlySpan<byte> zone, int offset, bool pc, [NotNullWhen(true)] out WaWStringTable? table)
    {
        table = null;
        if (offset < 0 || offset > zone.Length - HeaderSize)
            return false;

        if (ReadWord(zone, offset, pc) != InlinePointer || ReadWord(zone, offset + 0x0C, pc) != InlinePointer)
            return false;

        uint columns = ReadWord(zone, offset + 0x04, pc);
        uint rows = ReadWord(zone, offset + 0x08, pc);
        if ((columns == 0) != (rows == 0) || columns > MaxColumns || (ulong)rows * columns > MaxCells)
            return false;

        int nameOffset = offset + HeaderSize;
        int nameLength = zone.Slice(nameOffset, Math.Min(MaxNameBytes, zone.Length - nameOffset)).IndexOf((byte)0);
        if (nameLength < 5)
            return false;

        var nameBytes = zone.Slice(nameOffset, nameLength);
        if (nameBytes.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7E) >= 0)
            return false;
        string name = Encoding.ASCII.GetString(nameBytes);
        if (!name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            return false;

        int cellCount = (int)(rows * columns);
        int arrayOffset = nameOffset + nameLength + 1;
        int arraySize = cellCount * sizeof(uint);
        if (arraySize > zone.Length - arrayOffset)
            return false;

        int stringDataOffset = arrayOffset + arraySize;
        int cursor = stringDataOffset;
        var cells = new WaWStringTableCell[cellCount];
        for (int i = 0; i < cells.Length; i++)
        {
            uint pointer = ReadWord(zone, arrayOffset + i * sizeof(uint), pc);
            if (pointer != InlinePointer)
            {
                cells[i] = new WaWStringTableCell(pointer, null, null);
                continue;
            }

            int maxBytes = Math.Min(MaxStringBytes, MaxTextBytes - (cursor - stringDataOffset));
            int length = zone.Slice(cursor, Math.Min(maxBytes, zone.Length - cursor)).IndexOf((byte)0);
            if (length < 0)
                return false;

            cells[i] = new WaWStringTableCell(pointer, cursor, Encoding.Latin1.GetString(zone.Slice(cursor, length)));
            cursor += length + 1;
        }

        table = new WaWStringTable(name, (int)rows, (int)columns, offset, arrayOffset, stringDataOffset, cursor, cells);
        return true;
    }

    public static WaWStringTable? FindNext(ReadOnlySpan<byte> zone, int startOffset)
    {
        if (startOffset < 0)
            return null;

        ReadOnlySpan<byte> inlineMarker = [0xFF, 0xFF, 0xFF, 0xFF];
        while (startOffset <= zone.Length - HeaderSize)
        {
            int marker = zone[startOffset..].IndexOf(inlineMarker);
            if (marker < 0)
                break;

            int offset = startOffset + marker;
            if (TryRead(zone, offset, out var table))
                return table;
            startOffset = offset + 1;
        }
        return null;
    }

    private static uint ReadWord(ReadOnlySpan<byte> zone, int offset, bool pc) =>
        pc ? BinaryPrimitives.ReadUInt32LittleEndian(zone[offset..]) : BinaryPrimitives.ReadUInt32BigEndian(zone[offset..]);
}
