using FastFileLib.GameDefinitions;
using static System.Buffers.Binary.BinaryPrimitives;
using static FastFileLib.WaWGraphicsWorld;

namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool GraphicsWorld()
    {
        if (!Take(0x330, out int world) || !Strings(world, [0, 4]) ||
            !WorldArray(world + 0x14, Word(world + 0x10), 2, out int indices, 2) ||
            !WorldArray(world + 0x2C, Word(world + 0x28), 4, out int sky) ||
            !ImagePointer(world + 0x30, out var skyImage) || !MenuText(ReferenceWord(world + 0x38), out var skyBox))
            return false;

        uint outdoorLight = ReferenceWord(world + 0xE8);
        if (outdoorLight == Inline && (!Array(1, 0x40, out int outdoor, out _) ||
            !WorldLightPointer(outdoor + 0x3C)))
            return false;

        // The header interleaves serialized arrays with runtime-only visibility buffers.
        // Runtime allocations in block 1 use neither packed bytes nor block 4 space.
        if (!WorldReflectionProbes(world, out var probes))
            return false;
        Runtime(world + 0x10C, Word(world + 0x104), 24);
        if (!(WorldArray(world + 0x114, Word(world + 0x110), 0x20) &&
            ModelArray(world + 0x11C, Word(world + 8), 0x14, 4, WaWModelBufferKind.WorldPlanes, out int planes) &&
            WorldArray(world + 0x120, Word(world + 0x0C), 2, out int nodes, 2)))
            return false;
        long cells = Word(world + 0x118);
        Runtime(world + 0x124, cells, 2048);
        List<WaWWorldCell>? cellData = _models == null ? null : [];
        if (!(WorldCells(world + 0x12C, (uint)cells, 0, cellData) &&
            WorldLightmaps(world, out var lightmaps) &&
            WorldLightGrid(world + 0x138, out var lightGrid)))
            return false;
        Runtime(world + 0x170, Word(world + 0x130), 24);
        Runtime(world + 0x174, Word(world + 0x130), 24);
        if (!(WorldArray(world + 0x17C, Word(world + 0x178), 0x38, out int brushes) &&
            WorldMaterials(world + 0x1A0, Word(world + 0x19C), 8, 0) &&
            WorldArray(world + 0x40, Word(world + 0x3C), 0x10, out int positions, 16)))
            return false;

        int layer = Word(world + 0x50) == 0 ? -1 : _file;
        if (!(
            (Word(world + 0x50) == 0 || TakeBuffer(Word(world + 0x4C), 1)) &&
            MaterialPointer(world + 0x1A8) && MaterialPointer(world + 0x1AC) &&
            ImagePointer(world + 0x244)))
            return false;

        long lights = (long)Word(world + 0xFC) - Word(world + 0xF8) - 1;
        Runtime(world + 0x248, cells, ((cells + 31) >> 5) * 4);
        Runtime(world + 0x24C, Word(world + 0x2D8), 6);
        Runtime(world + 0x250, Word(world + 0x2DC), 4);
        Runtime(world + 0x254, lights, 32768);
        Runtime(world + 0x258, lights, Word(world + 0x2D8) * 4L);
        Runtime(world + 0x25C, lights, Word(world + 0x2DC) * 4L);
        Runtime(world + 0x260, Word(world + 0x2D8), 1, 1);
        if (!WorldShadowGeometry(world, out var shadows) || !WorldLightRegions(world, out var regions) ||
            !WorldDrawData(world, out var surfaces, out var models))
            return false;

        int draw = world + 0x26C;
        Runtime(draw + 0x58, Word(draw + 4), 8);
        Runtime(draw + 0x5C, Word(draw + 0x24), 4, 128);
        int dynamicDraw = world + 0x2D0;
        for (int i = 0; i < 2; i++)
            Runtime(dynamicDraw + 0x10 + i * 4, Word(dynamicDraw + i * 4), cells * 4);
        for (int view = 0; view < 3; view++)
            for (int i = 0; i < 2; i++)
                Runtime(dynamicDraw + 0x18 + i * 12 + view * 4, Word(dynamicDraw + i * 4), 32, 16);

        if (!(WorldArray(world + 0x304, Word(world + 0x300), 0x18, out int chains) &&
            WorldArray(world + 0x30C, Word(world + 0x308), 0x0C, out int lods) &&
            WorldArray(world + 0x314, Word(world + 0x310), 4, out int lodSurfaces) &&
            WorldArray(world + 0x320, Word(world + 0x31C) & ~15U, 1) &&
            WorldArray(world + 0x328, Word(world + 0x324) & ~15U, 1) &&
            MaterialPointer(world + 0x32C)))
            return false;

        if (_models != null)
            _models.GraphicsWorld = new WaWGraphicsWorld(positions, positions < 0 ? 0 : (int)Word(world + 0x3C),
                layer, layer < 0 ? 0 : (int)Word(world + 0x4C), indices, indices < 0 ? 0 : (int)Word(world + 0x10),
                surfaces, models, lightmaps, lightGrid)
            {
                ReflectionProbes = System.Array.AsReadOnly(probes),
                Data = new(Planes(planes, Word(world + 8)), Shorts(nodes, Word(world + 12)),
                    Words(sky, Word(world + 0x28)), skyImage, skyBox, cellData!.AsReadOnly(),
                    new(brushes, Word(world + 0x178), 56, static r => new(ReadVector(r), ReadVector(r[12..]),
                        ReadVector(r[24..]), ReadVector(r[36..]), ReadUInt32BigEndian(r[48..]), ReadUInt32BigEndian(r[52..]))),
                    shadows, regions,
                    new(chains, Word(world + 0x300), 24, static r => new(ReadVector(r), ReadSingleBigEndian(r[12..]),
                        ReadUInt32BigEndian(r[16..]), ReadUInt16BigEndian(r[20..]))),
                    new(lods, Word(world + 0x308), 12, static r => new(ReadSingleBigEndian(r), ReadUInt32BigEndian(r[4..]),
                        ReadUInt16BigEndian(r[8..]))), Words(lodSurfaces, Word(world + 0x310)))
            };
        return true;
    }

    private bool WorldCells(int pointerField, uint count, int depth, List<WaWWorldCell>? records)
    {
        if (Word(pointerField) == 0)
            return true;
        if (!Array(count, 0x38, out int cell, out int end))
            return false;
        for (; cell < end; cell += 0x38)
        {
            int trees = -1;
            List<WaWPortal>? portals = records == null ? null : [];
            if (Word(cell + 0x1C) != 0)
            {
                if (!Array(Word(cell + 0x18), 0x28, out int tree, out int treeEnd))
                    return false;
                trees = tree;
                for (; tree < treeEnd; tree += 0x28)
                {
                    if (!PackedOrArray(tree + 0x20, HalfWord(tree + 0x1E), 2, 2))
                        return false;
                    Streams?.Relocation?.Removal?.Indices(tree + 0x1E, tree + 0x20, _file, _block);
                }
            }

            if (Word(cell + 0x24) != 0)
            {
                if (!Array(Word(cell + 0x20), 0x44, out int portal, out int portalEnd))
                    return false;
                for (; portal < portalEnd; portal += 0x44)
                {
                    if ((ReferenceWord(portal + 0x20) == Inline &&
                        (depth >= 64 || !WorldCells(portal + 0x20, 1, depth + 1, records))) ||
                        !WorldArray(portal + 0x24, _zone[portal + 0x28], 0x0C, out int verts))
                        return false;
                    portals?.Add(new(Word(portal + 0x20), ModelVector(portal + 12), Single(portal + 24),
                        ModelVector(portal + 0x2C), ModelVector(portal + 0x38), Vectors(verts, _zone[portal + 0x28])));
                }
            }

            if (!WorldArray(cell + 0x2C, Word(cell + 0x28), 4, out int cull) ||
                !WorldArray(cell + 0x34, _zone[cell + 0x30], 1, out int probe, 1))
                return false;
            records?.Add(new(cell, ModelVector(cell), ModelVector(cell + 12),
                new(trees, Word(cell + 0x18), 40, static r => new(ReadVector(r), ReadVector(r[12..]),
                    ReadUInt16BigEndian(r[24..]), ReadUInt16BigEndian(r[26..]), ReadUInt16BigEndian(r[28..]),
                    ReadUInt16BigEndian(r[30..]), ReadUInt32BigEndian(r[32..]), ReadInt32BigEndian(r[36..]))),
                Word(cell + 0x20), portals!.AsReadOnly(), Words(cull, Word(cell + 0x28)), Bytes(probe, _zone[cell + 0x30])));
        }
        return true;
    }

    private bool WorldLightGrid(int grid, out WaWWorldLightGrid? lightGrid)
    {
        lightGrid = null;
        int rowOffset = -1, firstRow = 0, rows = 0;
        uint rowAxis = Word(grid + 0x14);
        if (Word(grid + 0x1C) != 0)
        {
            if (rowAxis > 2)
                return false;
            int axis = grid + (int)rowAxis * 2;
            firstRow = HalfWord(axis + 8);
            rows = HalfWord(axis + 0x0E) - firstRow + 1;
            if (rows < 0 || !Array((uint)rows, 2, out rowOffset, out _, 2))
                return false;
        }
        uint runSize = Word(grid + 0x20), entryCount = Word(grid + 0x28), colorCount = Word(grid + 0x30);
        if (!WorldArray(grid + 0x24, runSize, 1, out int runOffset, 1) ||
            !WorldArray(grid + 0x2C, entryCount, 4, out int entryOffset) ||
            !WorldArray(grid + 0x34, colorCount, 0xA8, out int colorOffset))
            return false;

        if (rowOffset >= 0 && runOffset >= 0 && entryOffset >= 0 && colorOffset >= 0)
            lightGrid = new WaWWorldLightGrid((int)rowAxis, (int)Word(grid + 0x18), firstRow, rows,
                rowOffset, runOffset, (int)runSize, entryOffset, (int)entryCount, colorOffset, (int)colorCount);
        return true;
    }

    private bool WorldShadowGeometry(int world, out WaWShadowGeometry[] shadows)
    {
        shadows = [];
        if (Word(world + 0x264) == 0)
            return true;
        if (!Array(Word(world + 0xFC), 0x0C, out int light, out int end))
            return false;
        int start = light;
        if (_models != null) shadows = new WaWShadowGeometry[(end - start) / 12];
        for (; light < end; light += 0x0C)
        {
            if (!WorldArray(light + 4, HalfWord(light), 2, out int surfaces, 2) ||
                !WorldArray(light + 8, HalfWord(light + 2), 2, out int models, 2))
                return false;
            Streams?.Relocation?.Removal?.Indices(light + 2, light + 8, _file, _block, shadow: true);
            if (_models != null) shadows[(light - start) / 12] = new(Shorts(surfaces, HalfWord(light)),
                Shorts(models, HalfWord(light + 2)));
        }
        return true;
    }

    private bool WorldLightRegions(int world, out WaWLightRegion[] regions)
    {
        regions = [];
        if (Word(world + 0x268) == 0)
            return true;
        if (!Array(Word(world + 0xFC), 8, out int region, out int end))
            return false;
        int start = region;
        if (_models != null) regions = new WaWLightRegion[(end - start) / 8];
        for (; region < end; region += 8)
        {
            List<WaWLightHull>? hulls = _models == null ? null : [];
            if (hulls != null) regions[(region - start) / 8] = new(Word(region), hulls.AsReadOnly());
            if (Word(region + 4) == 0)
                continue;
            if (!Array(Word(region), 0x50, out int hull, out int hullEnd))
                return false;
            for (; hull < hullEnd; hull += 0x50)
            {
                if (!WorldArray(hull + 0x4C, Word(hull + 0x48), 0x14, out int axes))
                    return false;
                hulls?.Add(new(new(hull, 9, 4, ReadSingleBigEndian), new(hull + 36, 9, 4, ReadSingleBigEndian),
                    new(axes, Word(hull + 0x48), 20, static r => new(ReadVector(r), ReadSingleBigEndian(r[12..]),
                        ReadSingleBigEndian(r[16..])))));
            }
        }
        return true;
    }

    private bool WorldDrawData(int world, out WaWWorldSurface[] surfaces, out WaWWorldModel[] models)
    {
        surfaces = [];
        models = [];
        int draw = world + 0x26C;
        for (int i = 0; i < 6; i++)
            Runtime(draw + 0x28 + i * 4, Word(draw + (i < 3 ? 0x20 : 0x24)), 4, 128);
        Runtime(draw + 0x40, Word(draw + 0x20), 8, 128);
        if (!WorldArray(draw + 0x44, Word(draw + 4), 2, 2) ||
            !WorldArray(draw + 0x48, Word(draw), 0x1C, out int bounds))
            return false;
        Streams?.Relocation?.Removal?.DrawRecords(world, bounds, _block, 0x1C);
        if (!WorldMaterials(draw + 0x4C, Word(world + 0x20), 0x38, 0x18, out surfaces) ||
            !WorldArray(draw + 0x50, Word(world + 0x100), 0x20))
            return false;

        if (Word(draw + 0x54) == 0)
            return true;
        int blockStart = (_block + 3) & ~3;
        if (!Array(Word(draw), 0x3C, out int start, out int end))
            return false;
        Streams?.Relocation?.Removal?.DrawRecords(world, start, _block, 0x3C);
        if (_models != null)
            models = new WaWWorldModel[(end - start) / 0x3C];
        for (int instance = start; instance < end; instance += 0x3C)
        {
            if (!ModelPointer(instance + 0x20, out var model))
                return false;
            if (_models != null)
            {
                int index = (instance - start) / 0x3C;
                models[index] = new WaWWorldModel(instance, model)
                {
                    BoundsOffset = bounds < 0 ? -1 : bounds + index * 0x1C,
                    ReflectionProbeIndex = _zone[instance + 0x2A]
                };
                if (model != null)
                    _models.ModelAliases[WaWModelReadContext.Block4Pointer(blockStart + instance - start + 0x20)] = model;
            }
        }
        return true;
    }

    private bool WorldArray(int pointerField, uint count, int stride, int alignment = 4) =>
        WorldArray(pointerField, count, stride, out _, alignment);

    private bool WorldArray(int pointerField, uint count, int stride, out int offset, int alignment = 4)
    {
        offset = -1;
        return Word(pointerField) == 0 || Array(count, stride, out offset, out _, alignment);
    }

    private bool WorldReflectionProbes(int world, out WaWReflectionProbe[] probes)
    {
        probes = [];
        if (Word(world + 0x108) == 0)
            return true;
        uint count = Word(world + 0x104);
        if (!Array(count, 16, out int start, out int end))
            return false;
        if (_models != null) probes = new WaWReflectionProbe[count];
        for (int record = start; record < end; record += 16)
        {
            if (!ImagePointer(record + 12, out var image))
                return false;
            if (_models != null)
                probes[(record - start) / 16] = new(ModelVector(record), Word(record + 12), image);
        }
        return true;
    }

    private bool WorldLightmaps(int world, out WaWWorldLightmap[] lightmaps)
    {
        lightmaps = [];
        if (Word(world + 0x134) == 0)
            return true;
        uint count = Word(world + 0x130);
        if (!Array(count, 8, out int start, out int end))
            return false;
        if (_models != null)
            lightmaps = new WaWWorldLightmap[count];
        for (int record = start; record < end; record += 8)
        {
            if (!ImagePointer(record, out var primary) || !ImagePointer(record + 4, out var secondary))
                return false;
            if (_models != null)
                lightmaps[(record - start) / 8] = new WaWWorldLightmap(primary, secondary);
        }
        return true;
    }

    private bool WorldMaterials(int pointerField, uint count, int stride, int materialField) =>
        WorldMaterials(pointerField, count, stride, materialField, out _);

    private bool WorldMaterials(int pointerField, uint count, int stride, int materialField, out WaWWorldSurface[] surfaces)
    {
        surfaces = [];
        if (Word(pointerField) == 0)
            return true;
        int blockStart = (_block + 3) & ~3;
        if (!Array(count, stride, out int start, out int end))
            return false;
        if (_models != null && stride == 0x38)
            surfaces = new WaWWorldSurface[count];
        for (int record = start; record < end; record += stride)
        {
            uint pointer = Word(record + materialField);
            if (!MaterialPointer(record + materialField, out var material))
                return false;
            if (_models != null && (material.Name != null || material.ColorImage != null))
                _models.Materials[WaWModelReadContext.Block4Pointer(blockStart + record - start + materialField)] = material;
            if (surfaces.Length != 0)
            {
                surfaces[(record - start) / stride] = new WaWWorldSurface(Word(record), Word(record + 4), Word(record + 8),
                    HalfWord(record + 0x0C), Word(record + 0x10), HalfWord(record + 0x0E),
                    material with { Pointer = pointer })
                {
                    LightmapIndex = _zone[record + 0x1C],
                    ReflectionProbeIndex = _zone[record + 0x1D]
                };
            }
        }
        return true;
    }

    private bool WorldLightPointer(int field)
    {
        using var fixup = AssetPointer(field, CoD5AssetTypePS3.lightdef, out uint pointer);
        return pointer < Insert || ReserveAlias(pointer) && LightDefinition();
    }
}
