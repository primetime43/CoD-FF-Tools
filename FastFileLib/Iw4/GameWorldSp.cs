namespace FastFileLib.Iw4;

public sealed class GameWorldSp : BaseAsset
{
    internal GameWorldSp() : base(XAssetType.GameMapSp) { }
    public required ZonePointer<string> Name { get; init; }
    public override string? GetDisplayName => Name.Result;
    public int NodeCount { get; init; }
    public int VisibilityBytes { get; init; }
    public GameWorldGlass? Glass { get; init; }
    public int SegmentCount { get; init; }
}

// Inferred from 32-bit IW4 PathData and VehicleTrack. No PS3 campaign sample yet.
internal static partial class CollisionMapReader
{
    public static GameWorldSp ReadGameMapSp(ref ZoneReadContext c)
    {
        int start = c.Position;
        var name = c.ReadPointer<string>();
        c.Skip(52);
        var root = c.Span.Slice(start, 56);
        GenericReader.ResolveStringPointerNow(ref c, name);
        int nodes = Word(root, 4), chains = Word(root, 16);
        if (nodes is < 0 or > 65535 || chains < 0 || chains > nodes)
            throw new InvalidDataException($"Invalid path node counts at 0x{start:X}.");

        // Base nodes (+12) are runtime allocations. Serialized pathnodes include the
        // fixed dynamic and transient fields, then each node's link array follows.
        int first = c.Position;
        ReadInlineArray(ref c, Word(root, 8), nodes, 136);
        for (int i = 0; i < nodes; i++)
        {
            var node = c.Span[(first + i * 136)..];
            ReadInlineArray(ref c, Word(node, 60), U16(node, 56), 12);
        }
        foreach (int field in new[] { 20, 24 })
            if (Word(root, field) != 0) ReadInlineArray(ref c, Word(root, field), nodes, 2);
        ReadInlineArray(ref c, Word(root, 32), Word(root, 28), 1);
        int trees = Word(root, 36);
        first = c.Position;
        ReadInlineArray(ref c, Word(root, 40), trees, 16);
        for (int i = 0; i < trees; i++)
            ReadPathTree(ref c, first + i * 16, 0);

        int segments = Word(root, 48);
        first = c.Position;
        ReadInlineArray(ref c, Word(root, 44), segments, 44);
        for (int i = 0; i < segments; i++)
        {
            var segment = c.Span[(first + i * 44)..];
            int target = Word(segment, 0);
            if (target == -1) c.ReadCString();
            else if (target < 0) throw new InvalidDataException("Invalid vehicle track name pointer.");
            int sectors = Word(segment, 8), offset = c.Position;
            ReadInlineArray(ref c, Word(segment, 4), sectors, 60);
            for (int j = 0; j < sectors; j++)
            {
                var sector = c.Span[(offset + j * 60)..];
                ReadInlineArray(ref c, Word(sector, 52), Word(sector, 56), 12);
            }
            foreach (int field in new[] { 12, 20 })
            {
                int count = Word(segment, field + 4), branches = c.Position;
                ReadInlineArray(ref c, Word(segment, field), count, 4);
                for (int j = 0; j < count; j++)
                    if (Word(c.Span, branches + j * 4) < 0)
                        throw new InvalidDataException("Unsupported inline vehicle track branch.");
            }
        }
        var glass = ReadGlass(ref c, Word(root, 52), start);
        return new GameWorldSp { Offset = start, Name = name, NodeCount = nodes,
            VisibilityBytes = Word(root, 28), SegmentCount = segments, Glass = glass };
    }

    private static void ReadPathTree(ref ZoneReadContext c, int offset, int depth)
    {
        int axis = Word(c.Span, offset);
        if (depth >= 64 || axis > 2)
            throw new InvalidDataException($"Invalid path tree at 0x{offset:X}.");
        if (axis < 0)
        {
            ReadInlineArray(ref c, Word(c.Span, offset + 12), Word(c.Span, offset + 8), 2);
            return;
        }
        for (int i = 8; i <= 12; i += 4)
        {
            int pointer = Word(c.Span, offset + i);
            if (pointer >= 0) continue;
            int child = c.Position;
            ReadInlineArray(ref c, pointer, 1, 16);
            ReadPathTree(ref c, child, depth + 1);
        }
    }

    private static void ReadInlineArray(ref ZoneReadContext c, int pointer, int count, int stride)
    {
        if (count < 0 || pointer != (count == 0 ? 0 : -1) || count > (c.Span.Length - c.Position) / stride)
            throw new InvalidDataException($"Invalid or unsupported SP array at 0x{c.Position:X}.");
        c.Skip(count * stride);
    }
}
