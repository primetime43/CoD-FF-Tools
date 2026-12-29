namespace FastFileLib;

internal sealed partial class InlineAssetReader
{
    internal WaWMapEntities? PreviewEntities { get; private set; }
    internal WaWCollisionMap? PreviewCollision { get; private set; }

    private int CollisionArray(int field, long count, int stride, bool shared = false, int alignment = 4, string? kind = null) =>
        InlineArray(field, count, stride, shared, alignment, kind, collision: wii);

    private string CollisionWorld()
    {
        int h = Temporary(0x14C);
        string name = WorldName(h);
        int planes = InlineArray(h + 12, Word(h + 8), 20, shared: true, kind: "plane");
        if (IsSharedPointer(Word(h + 12)) && _worldPlanes.TryGetValue(Word(h), out var shared) && shared.Count == Word(h + 8))
            planes = shared.Offset;
        int models = CollisionArray(h + 20, Word(h + 16), 80);
        int modelEnd = _cursor;
        var instances = collectPreviews && models >= 0 ? new WaWCollisionInstance[(modelEnd - models) / 80] : [];
        for (int m = models; m >= 0 && m < modelEnd; m += 80)
        {
            if (Pointer(m + 4, "xmodel", asset: true) >= Insert) Model();
            if (!collectPreviews) continue;
            System.Numerics.Vector3 Vector(int field) => WaWCollisionMap.ReadVector(data.AsSpan(m + field), pc);
            instances[(m - models) / 80] = new(Half(m), Word(m + 4), Vector(8), Vector(20), Vector(32),
                Vector(44), Vector(56), Vector(68)) { Offset = m };
        }

        int materials = CollisionArray(h + 0x1C, Word(h + 0x18), 72);
        int sides = CollisionRecords(h + 0x24, Word(h + 0x20), 12, 0, 20);
        CollisionArray(h + 0x2C, Word(h + 0x28), 1, alignment: 1, kind: "brush edge");
        int bsp = CollisionRecords(h + 0x34, Word(h + 0x30), 8, 0, 20);
        CollisionArray(h + 0x3C, Word(h + 0x38), 44);
        // The brush index table precedes the leaf nodes in the stream.
        int leafBrushes = CollisionArray(h + 0x4C, Word(h + 0x48), 2, alignment: 2, kind: "leaf brush");
        int nodes = CollisionArray(h + 0x44, Word(h + 0x40), 20);
        int nodeEnd = _cursor;
        for (int n = nodes; n >= 0 && n < nodeEnd; n += 20)
        {
            int count = (short)Half(n + 2);
            if (count <= 0) continue;
            uint pointer = Word(n + 8);
            // Wii also stores leaf indices in block 7.
            if (wii && (pointer >> 28) == 0xE && (pointer & 0x0FFFFFFF) != 0)
            {
                Block?.ArrayPointer(n + 8, "leaf brush", count, 2);
                continue;
            }
            CollisionArray(n + 8, count, 2, shared: true, alignment: 2, kind: "leaf brush");
        }
        CollisionArray(h + 0x54, Word(h + 0x50), 4);
        int vertices = CollisionArray(h + 0x5C, Word(h + 0x58), 12);
        int brushVertices = CollisionArray(h + 0x64, Word(h + 0x60), 12, kind: "brush vertex");
        CollisionArray(h + 0x6C, Word(h + 0x68), 2, alignment: 2);
        uint triangles = Word(h + 0x70);
        int indices = CollisionArray(h + 0x74, triangles, 6, alignment: 2);
        CollisionArray(h + 0x78, (3L * triangles + 31) / 32, 4, alignment: 1);
        CollisionArray(h + 0x80, Word(h + 0x7C), 28, kind: "border");
        int partitions = CollisionRecords(h + 0x88, Word(h + 0x84), 20, 16, 28);
        int trees = CollisionArray(h + 0x90, Word(h + 0x8C), 32, alignment: 16);
        CollisionArray(h + 0x98, Word(h + 0x94), 72);
        int brushes = CollisionArray(h + 0xA0, Half(h + 0x9C), 80, alignment: 16);
        int brushEnd = _cursor;
        for (int b = brushes; b >= 0 && b < brushEnd; b += 80)
            CollisionBrush(b);
        if (Word(h + 0xAC) != 0)
        {
            ulong size = (ulong)Word(h + 0xA4) * Word(h + 0xA8);
            Require(size <= int.MaxValue);
            CollisionArray(h + 0xAC, (int)size, 1, alignment: 1);
        }
        if (Pointer(h + 0xB4, "map_ents", asset: true) >= Insert) MapEntities();
        Block?.InlineOnly(h + 0xB8);
        if (Word(h + 0xB8) == Inline) CollisionBrush(Take(80, alignment: 16, collision: wii));
        for (int i = 0; i < 2; i++)
        {
            int entities = CollisionArray(h + 0x110 + i * 4, Half(h + 0x106 + i * 2), 84);
            int end = _cursor;
            for (int d = entities; d >= 0 && d < end; d += 84)
            {
                if (Pointer(d + 32, "xmodel", asset: true) >= Insert) Model();
                if (Pointer(d + 40, "fx", asset: true) >= Insert)
                    Effect();
                if (Pointer(d + 44, "modelpieces", asset: true) >= Insert)
                {
                    int pieces = Temporary(12);
                    Name(pieces, allowShared: true);
                    int start = CollisionArray(pieces + 8, Word(pieces + 4), 16);
                    int piecesEnd = _cursor;
                    for (int p = start; p >= 0 && p < piecesEnd; p += 16)
                        if (Pointer(p, "xmodel", asset: true) >= Insert) Model();
                }
                if (Pointer(d + 48, "physpreset", asset: true) >= Insert) PhysicsPreset();
            }
        }
        int constraints = CollisionArray(h + 0x144, Word(h + 0x140), 0x98);
        ConstraintRows(constraints, _cursor);
        PreviewCollision = new WaWCollisionMap(vertices, (int)Word(h + 0x58), indices, (int)triangles,
            brushes, Half(h + 0x9C), Word(h + 16))
        {
            StaticModels = Array.AsReadOnly(instances),
            InlineBrushes = new(nodes, (int)Word(h + 0x40), leafBrushes, (int)Word(h + 0x48),
                brushVertices, (int)Word(h + 0x60), Word(h + 0xB8) == Inline),
            MapEntitiesPointer = Word(h + 0xB4), MapEntities = PreviewEntities,
            LittleEndian = pc, MaterialOffset = materials, MaterialCount = (int)Word(h + 0x18),
            PartitionOffset = partitions, PartitionCount = (int)Word(h + 0x84),
            TreeOffset = trees, TreeCount = (int)Word(h + 0x8C), Checksum = Word(h + 0x148)
        };
        if (collectPreviews && PreviewCollision is { } map)
        {
            var walk = WaWInlineWalk.Read(data, map, h, planes, sides, bsp);
            PreviewCollision = map with { InlineWalk = walk };
        }
        return name;
    }

    private int CollisionRecords(int field, uint count, int stride, int childField, int childSize)
    {
        int records = CollisionArray(field, count, stride, kind: stride == 12 ? "brush side" : null);
        int end = _cursor;
        for (int r = records; r >= 0 && r < end; r += stride)
        {
            string kind = childSize == 20 ? "plane" : "border";
            // A partition with zero borders may point one past the final border.
            int children = childSize == 28 ? data[r + 1] : 1;
            Block?.ArrayPointer(r + childField, kind, children, childSize);
            if (Word(r + childField) == Inline) Take(1, childSize, kind: kind, collision: wii);
        }
        return records;
    }

    private void CollisionBrush(int b)
    {
        uint count = Word(b + 28);
        int sides = Block?.ArrayPointer(b + 32, "brush side", count, 12) ?? -1;
        // An empty adjacency list can alias the side array. Verify the six axial
        // faces and every additional plane before accepting that placeholder.
        if (Block != null && Block.IsArrayStart(b + 48, "brush side") &&
            data.AsSpan(b + 52, 18).IndexOfAnyExcept((byte)0) < 0 && EmptySideEdges())
            Block.Pointer(b + 48, "brush side");
        else
            Block?.ArrayPointer(b + 48, "brush edge", 1, 1);
        Block?.ArrayPointer(b + 76, "brush vertex", Word(b + 72), 12);
        if (Word(b + 32) == Inline)
            CollisionRecords(b + 32, 1, 12, 0, 20);
        if (Word(b + 48) == Inline) Take(1, alignment: 1, kind: "brush edge", collision: wii);
        if (Word(b + 76) == Inline) Take(1, 12, kind: "brush vertex", collision: wii);

        bool EmptySideEdges()
        {
            if (count == 0) return Word(b + 32) == 0;
            if (sides < 0) return false;
            for (int i = 0; i < count; i++)
                if (Half(sides + i * 12 + 8) != 0 || data[sides + i * 12 + 10] != 0) return false;
            return true;
        }
    }

    private string MapEntities()
    {
        int h = Temporary(12);
        string name = WorldName(h);
        // Wii can declare the text length without embedding an entity string.
        uint length = Word(h + 8);
        int text = wii && Word(h + 4) == 0 ? -1 : InlineArray(h + 4, length, 1, alignment: 1);
        if (text >= 0 && text < _cursor) Require(data[_cursor - 1] == 0);
        PreviewEntities = new WaWMapEntities(h, text, text < 0 ? 0 : (int)length) { DeclaredLength = length };
        return name;
    }
}
