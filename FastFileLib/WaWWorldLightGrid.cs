using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

internal readonly record struct WaWWorldLightGrid(int RowAxis, int ColumnAxis, int FirstRow, int RowCount,
    int RowOffset, int RunOffset, int RunSize, int EntryOffset, int EntryCount, int ColorOffset, int ColorCount);

internal ref struct WaWLightGridSampler
{
    private const int PaletteStride = 0xA8;
    private readonly WaWWorldLightGrid _grid;
    private readonly ReadOnlySpan<byte> _rows, _runs, _entries, _colors;
    private readonly Dictionary<int, WaWPropLight> _palette;

    public WaWLightGridSampler(ReadOnlySpan<byte> zone, WaWWorldLightGrid grid)
    {
        _grid = grid;
        _palette = new();
        if (grid.RowAxis is < 0 or > 1 || grid.ColumnAxis != 1 - grid.RowAxis ||
            !WaWModel.Contains(zone, grid.RowOffset, grid.RowCount, 2) ||
            !WaWModel.Contains(zone, grid.RunOffset, grid.RunSize, 1) ||
            !WaWModel.Contains(zone, grid.EntryOffset, grid.EntryCount, 4) ||
            !WaWModel.Contains(zone, grid.ColorOffset, grid.ColorCount, PaletteStride))
            return;

        _rows = zone.Slice(grid.RowOffset, grid.RowCount * 2);
        _runs = zone.Slice(grid.RunOffset, grid.RunSize);
        _entries = zone.Slice(grid.EntryOffset, grid.EntryCount * 4);
        _colors = zone.Slice(grid.ColorOffset, grid.ColorCount * PaletteStride);
    }

    public bool IsAvailable => !_rows.IsEmpty && !_runs.IsEmpty && !_entries.IsEmpty && !_colors.IsEmpty;

    public bool TrySample(Vector3 origin, out WaWPropLight light)
    {
        light = default;
        if (!IsAvailable)
            return false;

        Vector3 cell = origin / new Vector3(32, 32, 64);
        if (!(cell.X is >= -4097 and <= 61439 && cell.Y is >= -4097 and <= 61439 && cell.Z is >= -2049 and <= 63487))
            return false;

        Vector3 lower = new(MathF.Floor(cell.X), MathF.Floor(cell.Y), MathF.Floor(cell.Z));
        Vector3 fraction = cell - lower;
        int x = (int)lower.X + 4096, y = (int)lower.Y + 4096, z = (int)lower.Z + 2048;
        float totalWeight = 0;
        for (int corner = 0; corner < 8; corner++)
        {
            int dx = corner & 1, dy = (corner >> 1) & 1, dz = corner >> 2;
            float weight = (dx == 0 ? 1 - fraction.X : fraction.X) *
                (dy == 0 ? 1 - fraction.Y : fraction.Y) * (dz == 0 ? 1 - fraction.Z : fraction.Z);
            if (weight == 0)
                continue;

            int row = _grid.RowAxis == 0 ? x + dx : y + dy;
            int column = _grid.ColumnAxis == 0 ? x + dx : y + dy;
            if (FindColor(row, column, z + dz) is not int index)
                continue;
            if (!_palette.TryGetValue(index, out var sample))
            {
                var rgb = _colors.Slice(index * PaletteStride, PaletteStride);
                // The center of each face of the packed 4 × 4 × 4 lighting cube.
                sample = new WaWPropLight(
                    Face(rgb, 20, 22, 32, 34), Face(rgb, 21, 23, 33, 35),
                    Face(rgb, 17, 18, 29, 30), Face(rgb, 25, 26, 37, 38),
                    Face(rgb, 5, 6, 9, 10), Face(rgb, 45, 46, 49, 50));
                _palette.Add(index, sample);
            }
            light += sample * weight;
            totalWeight += weight;
        }

        if (totalWeight <= 0)
            return false;
        light *= 1 / totalWeight;
        return true;
    }

    private int? FindColor(int row, int column, int z)
    {
        int rowIndex = row - _grid.FirstRow;
        if ((uint)rowIndex >= _grid.RowCount)
            return null;

        int rowOffset = HalfWord(_rows[(rowIndex * 2)..]);
        if (rowOffset == ushort.MaxValue || (rowOffset *= 4) > _runs.Length - 12)
            return null;

        var header = _runs[rowOffset..];
        int columnIndex = column - HalfWord(header);
        int columns = HalfWord(header[2..]);
        int zIndex = z - HalfWord(header[4..]);
        int zCount = HalfWord(header[6..]);
        if ((uint)columnIndex >= columns || (uint)zIndex >= zCount)
            return null;

        long firstEntry = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        bool wide = zCount > byte.MaxValue;
        var spans = header[12..];
        for (int remaining = columns; remaining > 0;)
        {
            if (spans.Length < 2)
                return null;
            int length = spans[0], height = spans[1];
            if (length == 0 || length > remaining)
                return null;
            int size = height == 0 ? 2 : wide ? 4 : 3;
            if (spans.Length < size)
                return null;
            if (columnIndex < length)
            {
                if (height == 0)
                    return null;
                int startZ = wide ? BinaryPrimitives.ReadUInt16LittleEndian(spans[2..]) : spans[2];
                int relativeZ = zIndex - startZ;
                long entry = firstEntry + columnIndex * height + relativeZ;
                if ((uint)relativeZ >= height || entry >= _grid.EntryCount)
                    return null;
                int color = HalfWord(_entries[((int)entry * 4)..]);
                return color < _grid.ColorCount ? color : null;
            }
            firstEntry += length * height;
            columnIndex -= length;
            remaining -= length;
            spans = spans[size..];
        }
        return null;
    }

    private static ushort HalfWord(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt16BigEndian(value);
    private static Vector3 Face(ReadOnlySpan<byte> rgb, int a, int b, int c, int d) =>
        (ReadColor(rgb, a) + ReadColor(rgb, b) + ReadColor(rgb, c) + ReadColor(rgb, d)) * 0.25f;
    private static Vector3 ReadColor(ReadOnlySpan<byte> rgb, int index) =>
        new(rgb[index * 3], rgb[index * 3 + 1], rgb[index * 3 + 2]);
}

internal readonly record struct WaWPropLight(Vector3 NegativeX, Vector3 PositiveX, Vector3 NegativeY,
    Vector3 PositiveY, Vector3 NegativeZ, Vector3 PositiveZ)
{
    public static WaWPropLight operator +(WaWPropLight a, WaWPropLight b) =>
        new(a.NegativeX + b.NegativeX, a.PositiveX + b.PositiveX, a.NegativeY + b.NegativeY,
            a.PositiveY + b.PositiveY, a.NegativeZ + b.NegativeZ, a.PositiveZ + b.PositiveZ);

    public static WaWPropLight operator *(WaWPropLight a, float weight) =>
        new(a.NegativeX * weight, a.PositiveX * weight, a.NegativeY * weight,
            a.PositiveY * weight, a.NegativeZ * weight, a.PositiveZ * weight);

    public int Shade(Vector3 normal)
    {
        float lengthSquared = normal.LengthSquared();
        if (!float.IsFinite(lengthSquared) || lengthSquared <= 0)
            return 0;
        Vector3 color = ((normal.X < 0 ? NegativeX : PositiveX) * (normal.X * normal.X) +
            (normal.Y < 0 ? NegativeY : PositiveY) * (normal.Y * normal.Y) +
            (normal.Z < 0 ? NegativeZ : PositiveZ) * (normal.Z * normal.Z)) / lengthSquared;
        static int Channel(float value) => Math.Clamp((int)MathF.Round(value), 0, 255);
        return unchecked((int)0xFF000000) | Channel(color.X) << 16 | Channel(color.Y) << 8 | Channel(color.Z);
    }
}
