using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

internal readonly record struct WaWWiiAttribute(int Offset, int Count, int Stride, int Fraction)
{
    internal int SourceField { get; init; }
    public int IndexSize { get; init; }

    public int Index(ReadOnlySpan<byte> bytes, ref int cursor)
    {
        int index = IndexSize == 1 ? bytes[cursor] : BinaryPrimitives.ReadUInt16BigEndian(bytes[cursor..]);
        cursor += IndexSize;
        return index;
    }

    public float Component(ReadOnlySpan<byte> zone, int index, int component)
    {
        var field = zone[(Offset + index * Stride)..];
        return Stride is 12 or 16 ? BinaryPrimitives.ReadSingleBigEndian(field[(component * 4)..])
            : MathF.ScaleB(BinaryPrimitives.ReadInt16BigEndian(field[(component * 2)..]), -Fraction);
    }
}

// The GX display list uses independent indices for positions, normals and UVs.
// Keep only stream offsets until the user selects this surface in the viewer.
internal sealed record WaWWiiDraw(WaWWiiAttribute[] Channels, int TexChannel, int Offset, int Length, int TriangleCount)
{
    internal int ColorChannel { get; init; } = -1;
    internal WaWWiiSkin? Skin { get; init; }
    public WaWWiiAttribute Position => Channels[0];
    private WaWWiiAttribute UV => Channels[TexChannel];
    public bool HasArrays => Channels.All(channel => channel.Offset >= 0 && channel.Count > 0);

    public bool TryDecode(ReadOnlySpan<byte> zone, out Vector3[] vertices, out ushort[] indices, out Vector2[] uv,
        List<int>? sourcePositions = null)
    {
        vertices = [];
        indices = [];
        uv = [];
        if (!HasArrays) return false;
        var channels = Channels;
        int width = 0;
        foreach (var channel in channels)
        {
            if (channel.IndexSize is not (1 or 2) || !WaWModel.Contains(zone, channel.Offset, channel.Count, channel.Stride))
                return false;
            width += channel.IndexSize;
        }
        if ((Skin == null ? Position.Stride is not (6 or 12) : Position.Stride != 16) || UV.Stride != 4 ||
            !WaWModel.Contains(zone, Offset, Length, 1) || TriangleCount <= 0 || TriangleCount > Length / 3)
            return false;
        var commands = zone.Slice(Offset, Length);
        var lookup = new Dictionary<(int, int, int, int), ushort>();
        var positions = new List<Vector3>();
        var coordinates = new List<Vector2>();
        var triangles = new List<ushort>();
        Span<int> attributes = stackalloc int[channels.Length];
        int cursor = 0;
        while (cursor < Length && commands[cursor] != 0)
        {
            byte op = commands[cursor++];
            if (op is not (0x90 or 0x98) || cursor > Length - 2) return false;
            int count = BinaryPrimitives.ReadUInt16BigEndian(commands[cursor..]);
            cursor += 2;
            if (count < 3 || count > (Length - cursor) / width || op == 0x90 && count % 3 != 0) return false;
            ushort a = 0, b = 0;
            for (int i = 0; i < count; i++)
            {
                for (int j = 0; j < channels.Length; j++)
                {
                    attributes[j] = channels[j].Index(commands, ref cursor);
                    if (attributes[j] >= channels[j].Count) return false;
                }
                int p = attributes[0], n = attributes[1], t = attributes[TexChannel];
                var key = (p, n, ColorChannel < 0 ? -1 : attributes[ColorChannel], t);
                if (!lookup.TryGetValue(key, out ushort c))
                {
                    if (positions.Count > ushort.MaxValue) return false;
                    c = (ushort)positions.Count;
                    lookup.Add(key, c);
                    var point = new Vector3(Position.Component(zone, p, 0), Position.Component(zone, p, 1),
                        Position.Component(zone, p, 2));
                    if (!float.IsFinite(point.LengthSquared())) return false;
                    sourcePositions?.Add(p);
                    positions.Add(point);
                    coordinates.Add(new(UV.Component(zone, t, 0), UV.Component(zone, t, 1)));
                }
                // Repeated vertices join strips. They still advance the winding parity.
                if ((op == 0x90 ? i % 3 == 2 : i >= 2) && a != b && b != c && a != c)
                {
                    bool reverse = op == 0x98 && (i & 1) != 0;
                    triangles.Add(reverse ? b : a);
                    triangles.Add(reverse ? a : b);
                    triangles.Add(c);
                }
                a = b;
                b = c;
            }
        }
        // The source count can include degenerate faces eliminated by stripification.
        // The command boundaries and per-attribute indices determine the drawable triangles.
        if (commands[cursor..].ContainsAnyExcept((byte)0) || triangles.Count == 0 || triangles.Count > TriangleCount * 3L)
            return false;
        vertices = positions.ToArray();
        indices = triangles.ToArray();
        uv = coordinates.ToArray();
        return true;
    }
}
