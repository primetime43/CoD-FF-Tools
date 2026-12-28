using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool CollisionMap()
    {
        if (!Take(0x14C, out int map) || !XString(ReferenceWord(map)) ||
            !ModelArray(map + 0x0C, Word(map + 8), 0x14, 4, WaWModelBufferKind.WorldPlanes, out int planes))
            return false;
        uint planePointer = Word(map + 0x0C);
        if (planes >= 0 && planePointer == uint.MaxValue)
            planePointer = WaWModelReadContext.Block4Pointer(_block - (_file - planes));
        if (!CollisionStaticModels(map, out var instances) ||
            !CollisionArray(map + 0x1C, Word(map + 0x18), 0x48, out int materials) ||
            !CollisionPlaneRecords(map + 0x24, Word(map + 0x20), 0x0C, out int sides))
            return false;
        uint sidePointer = sides < 0 ? 0 : WaWModelReadContext.Block4Pointer(_block - (_file - sides));
        if (!WorldArray(map + 0x2C, Word(map + 0x28), 1, out int edges, 1) ||
            !CollisionPlaneRecords(map + 0x34, Word(map + 0x30), 8, out int nodes) ||
            !WorldArray(map + 0x3C, Word(map + 0x38), 0x2C, out int leaves) ||
            !WorldArray(map + 0x4C, Word(map + 0x48), 2, out int leafBrushes, 2))
            return false;
        uint leafBrushPointer = leafBrushes < 0 ? 0 : WaWModelReadContext.Block4Pointer(_block - (_file - leafBrushes));
        if (!CollisionLeafBrushNodes(map, out int brushNodes) ||
            !WorldArray(map + 0x54, Word(map + 0x50), 4, out int leafSurfaces) ||
            !CollisionMeshArrays(map, out int vertices, out int triangles, out int brushVertices, out uint brushVertexPointer, out int indices, out int walkable) ||
            !WorldArray(map + 0x80, Word(map + 0x7C), 0x1C, out int borders) ||
            !CollisionPartitions(map, out int partitions) ||
            !CollisionArray(map + 0x90, Word(map + 0x8C), 0x20, out int trees, 16) ||
            !WorldArray(map + 0x98, Word(map + 0x94), 0x48, out int submodels) ||
            !CollisionBrushes(map, out int brushes))
            return false;

        int visibility = -1;
        ulong visibilityBytes = (ulong)Word(map + 0xA4) * Word(map + 0xA8);
        if ((Word(map + 0xAC) != 0 &&
            (visibilityBytes > uint.MaxValue || !WorldArray(map + 0xAC, (uint)visibilityBytes, 1, out visibility, 1))) ||
            !MapEntitiesAt(map + 0xB4, out uint entitiesPointer, out var mapEntities) ||
            !CollisionBoxBrush(ReferenceWord(map + 0xB8)) ||
            !CollisionDynamicEntities(map + 0x110, HalfWord(map + 0x106), out var first) ||
            !CollisionDynamicEntities(map + 0x114, HalfWord(map + 0x108), out var second) ||
            !CollisionConstraints(map, out var constraints))
            return false;

        for (int i = 0; i < 2; i++)
            Runtime(map + 0x118 + i * 4, HalfWord(map + 0x106 + i * 2), 32);
        for (int i = 0; i < 4; i++)
            Runtime(map + 0x120 + i * 4, HalfWord(map + 0x106 + i * 2), i < 2 ? 16 : 8);
        for (int i = 0; i < 4; i++)
            Runtime(map + 0x130 + i * 4, HalfWord(map + 0x106 + i * 2), 32);

        _collisionMap = new WaWCollisionMap(vertices, vertices < 0 ? 0 : (int)Word(map + 0x58),
            triangles, triangles < 0 ? 0 : (int)Word(map + 0x70),
            brushes, brushes < 0 ? 0 : HalfWord(map + 0x9C), Word(map + 0x10))
        {
            Data = _models == null ? null : CollisionData(map, planes, sides, edges, nodes, leaves, brushNodes,
                leafBrushes, leafSurfaces, brushVertices, indices, walkable, borders, submodels, visibility, constraints),
            BrushVertexPointer = brushVertexPointer,
            LeafBrushPointer = leafBrushPointer,
            PlanePointer = planePointer,
            SidePointer = sidePointer,
            MaterialOffset = materials,
            StaticModels = System.Array.AsReadOnly(instances), Checksum = Word(map + 0x148),
            DynamicEntities0 = System.Array.AsReadOnly(first), DynamicEntities1 = System.Array.AsReadOnly(second),
            MaterialCount = materials < 0 ? 0 : (int)Word(map + 0x18),
            PartitionOffset = partitions,
            PartitionCount = partitions < 0 ? 0 : (int)Word(map + 0x84),
            TreeOffset = trees,
            TreeCount = trees < 0 ? 0 : (int)Word(map + 0x8C),
            MapEntitiesPointer = entitiesPointer,
            MapEntities = mapEntities
        };
        return true;
    }

    private bool CollisionArray(int pointerField, uint count, int stride, out int start, int alignment = 4)
    {
        start = -1;
        return Word(pointerField) == 0 || Array(count, stride, out start, out _, alignment);
    }

    private bool CollisionStaticModels(int map, out WaWCollisionInstance[] instances)
    {
        instances = [];
        if (Word(map + 0x14) == 0)
            return true;
        const int size = 0x50;
        if (!Array(Word(map + 0x10), size, out int model, out int end))
            return false;
        int start = model;
        Streams?.Relocation?.Removal?.CollisionRecords(map, start, _block - (end - start));
        if (_models != null) instances = new WaWCollisionInstance[Word(map + 0x10)];
        for (; model < end; model += size)
        {
            if (!ModelPointer(model + 4))
                return false;
            if (_models != null)
                instances[(model - start) / size] = new(HalfWord(model), Word(model + 4), ModelVector(model + 8),
                    ModelVector(model + 20), ModelVector(model + 32), ModelVector(model + 44),
                    ModelVector(model + 56), ModelVector(model + 68)) { Offset = model };
        }
        return true;
    }

    private bool CollisionPlaneRecords(int pointerField, uint count, int stride, out int start)
    {
        start = -1;
        if (Word(pointerField) == 0)
            return true;
        if (!Array(count, stride, out int record, out int end))
            return false;
        start = record;
        for (; record < end; record += stride)
            if (!PackedOrArray(record, 1, 0x14, 4))
                return false;
        return true;
    }

    private bool CollisionLeafBrushNodes(int map, out int start)
    {
        start = -1;
        if (Word(map + 0x44) == 0)
            return true;
        const int size = 0x14;
        if (!Array(Word(map + 0x40), size, out int node, out int end))
            return false;
        start = node;
        for (; node < end; node += size)
        {
            int count = (short)HalfWord(node + 2);
            if (count > 0 && !PackedOrArray(node + 8, (uint)count, 2, 2))
                return false;
        }
        return true;
    }

    private static uint WalkableBytes(uint triangles) => (uint)(((3UL * triangles + 31) / 32) * 4);

    private bool CollisionMeshArrays(int map, out int vertices, out int triangles, out int brushVertices,
        out uint brushVertexPointer, out int indices, out int walkable)
    {
        triangles = brushVertices = indices = walkable = -1;
        brushVertexPointer = 0;
        uint triangleCount = Word(map + 0x70);
        uint walkableBytes = WalkableBytes(triangleCount);
        if (!CollisionArray(map + 0x5C, Word(map + 0x58), 0x0C, out vertices) ||
            !WorldArray(map + 0x64, Word(map + 0x60), 0x0C, out brushVertices))
            return false;
        if (brushVertices >= 0) brushVertexPointer = WaWModelReadContext.Block4Pointer(_block - (_file - brushVertices));
        return WorldArray(map + 0x6C, Word(map + 0x68), 2, out indices, 2) &&
            CollisionArray(map + 0x74, triangleCount, 6, out triangles, 2) &&
            WorldArray(map + 0x78, walkableBytes, 1, out walkable, 1);
    }

    private bool CollisionPartitions(int map, out int partitions)
    {
        partitions = -1;
        if (Word(map + 0x88) == 0)
            return true;
        const int size = 0x14;
        if (!Array(Word(map + 0x84), size, out int partition, out int end))
            return false;
        partitions = partition;
        for (; partition < end; partition += size)
            if (!PackedOrArray(partition + 0x10, 1, 0x1C, 4))
                return false;
        return true;
    }

    private bool CollisionBrushes(int map, out int brushes)
    {
        brushes = -1;
        if (Word(map + 0xA0) == 0)
            return true;
        const int size = 0x50;
        if (!Array(HalfWord(map + 0x9C), size, out int brush, out int end, 16))
            return false;
        brushes = brush;
        for (; brush < end; brush += size)
            if (!CollisionBrush(brush))
                return false;
        return true;
    }

    private bool CollisionBrush(int brush) =>
        CollisionBrushSide(ReferenceWord(brush + 0x20)) &&
        PackedOrArray(brush + 0x30, 1, 1, 1) && PackedOrArray(brush + 0x4C, 1, 0x0C, 4);

    private bool CollisionBoxBrush(uint pointer) => pointer < Insert ||
        (pointer == Inline && Array(1, 0x50, out int box, out _, 16) && CollisionBrush(box));

    private bool CollisionBrushSide(uint pointer) => pointer < Insert ||
        (pointer == Inline && Array(1, 0x0C, out int side, out _) && PackedOrArray(side, 1, 0x14, 4));

    private bool MapEntitiesAt(int field, out uint pointer, out WaWMapEntities? entities)
    {
        using var fixup = AssetPointer(field, CoD5AssetTypePS3.map_ents, out pointer);
        return MapEntitiesPointer(pointer, out entities);
    }

    private bool MapEntitiesPointer(uint pointer, out WaWMapEntities? entities)
    {
        entities = null;
        if (pointer < Insert)
            return true;

        int aliasBlockOffset = (_block + 3) & ~3;
        if (!ReserveAlias(pointer) || !ReadMapEntities(out var body))
            return false;
        entities = pointer == Insert ? body with { AliasBlockOffset = aliasBlockOffset } : body;
        return true;
    }

    private bool ReadMapEntities(out WaWMapEntities entities)
    {
        entities = default;
        using var frame = Streams?.PushTemporary();
        if (!Take(0x0C, out int header) || !XString(ReferenceWord(header)))
            return false;

        bool hasText = Word(header + 4) != 0;
        uint count = Word(header + 8);
        int textOffset = _file;
        if (hasText && !Array(count, 1, out _, out _, 1))
            return false;

        entities = new WaWMapEntities(header, hasText ? textOffset : -1, hasText ? (int)count : 0) { DeclaredLength = count };
        return true;
    }

    private bool CollisionDynamicEntities(int pointerField, uint count, out WaWDynamicEntity[] entities)
    {
        entities = [];
        if (Word(pointerField) == 0)
            return true;
        const int size = 0x54;
        if (!Array(count, size, out int entity, out int end))
            return false;
        int start = entity;
        if (_models != null) entities = new WaWDynamicEntity[count];
        for (; entity < end; entity += size)
        {
            if (!ModelPointer(entity + 0x20) || !EffectPointer(entity + 0x28) ||
                !CollisionModelPieces(ReferenceWord(entity + 0x2C)) ||
                !PhysicsPresetPointer(entity + 0x30))
                return false;
            if (_models != null)
                entities[(entity - start) / size] = new(Word(entity), new(ModelVector(entity + 4), Single(entity + 16)),
                    ModelVector(entity + 20), Word(entity + 32), HalfWord(entity + 36), HalfWord(entity + 38),
                    Word(entity + 40), Word(entity + 44), Word(entity + 48), Word(entity + 52), (int)Word(entity + 56),
                    ModelVector(entity + 60), Word(entity + 72), Word(entity + 76), HalfWord(entity + 80));
        }
        return true;
    }

    private bool CollisionModelPieces(uint pointer) => pointer == Inline ? ModelPieces(false) : pointer != Insert;

    private bool CollisionConstraints(int map, out WaWPhysicsConstraint[] constraints)
    {
        constraints = [];
        if (Word(map + 0x144) == 0)
            return true;
        const int size = 0x98;
        if (!Array(Word(map + 0x140), size, out int constraint, out int end))
            return false;
        int count = (end - constraint) / size;
        if (_models != null) constraints = new WaWPhysicsConstraint[count];
        return ReadConstraints(constraint, count, _models == null ? null : constraints);
    }
}
