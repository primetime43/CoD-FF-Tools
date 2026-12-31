using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib.Iw4;

public readonly record struct WorldPlane(Vector3 Normal, float Distance, byte Type, byte SignBits);
public readonly record struct WorldBspNode(int Word, int Plane, int Front, int Back, int Cell);
public sealed record WorldTreeNode(Vector3 Center, Vector3 HalfSize, ushort Children, ushort SurfaceCount,
    ushort FirstSurface, ushort[] Models, int ChildrenOffset);
public sealed record WorldPortal(ushort Cell, Vector3[] Vertices);
public sealed record WorldCell(Vector3 Center, Vector3 HalfSize, WorldTreeNode[] Tree, WorldPortal[] Portals, byte[] Probes);
public sealed record WorldShadow(ushort[] Surfaces, ushort[] Models);

public sealed record WorldSky(int[] SurfaceIndices, ZonePointer<GfxImage> Image, byte SamplerState);

public sealed class GfxWorld(GfxWorldHeader header) : BaseAsset(XAssetType.GfxMap)
{
    public GfxWorldHeader Header { get; } = header;
    public override string? GetDisplayName => Header.Name.Result ?? Header.BaseName.Result;
}

public sealed record GfxWorldHeader(int Offset, ZonePointer<string> Name, ZonePointer<string> BaseName,
    int PlaneCount, int NodeCount, int SurfaceCount, WorldSky[] Skies, int VertexCount, int IndexCount)
{
    public IReadOnlyList<CollisionEntity> DynamicEntities { get; internal set; } = [];
    internal FxWorld? GlassWorld { get; set; }
    internal int PlaneOffset { get; private set; } = -1;
    public WorldPlane[] Planes { get; private set; } = [];
    public ushort[] BspWords { get; private set; } = [];
    public WorldBspNode[] Bsp { get; private set; } = [];
    public WorldCell[] Cells { get; private set; } = [];
    public WorldShadow[] Shadows { get; private set; } = [];
    public WaWPrimaryLight[] Lights { get; internal set; } = [];
    public int CellCount { get; init; }
    internal WaWWorldLightGrid? LightGrid { get; private set; }
    public int LightGridEntryCount => LightGrid?.EntryCount ?? 0;
    public int LightGridColorCount => LightGrid?.ColorCount ?? 0;
    public ZonePointer<GfxImage>[] ProbeImages { get; private set; } = [];
    public Vector3[] ProbeOrigins { get; private set; } = [];
    public int ReflectionProbeCount { get; init; }
    public ZonePointer<GfxImage>[] LightmapImages { get; private set; } = [];
    public int LightmapCount { get; init; }
    public int VertexOffset { get; private set; } = -1;
    public int LayerOffset { get; private set; } = -1;
    public int IndexOffset { get; private set; } = -1;
    public int LayerBytes { get; init; }
    public int ModelCount { get; init; }
    public ZonePointer<GfxImage>[] AdditionalLightmapImages { get; private set; } = [];
    public ZonePointer<GfxImage>? OutdoorImage { get; private set; }
    public ZonePointer<Material>[] SunMaterials { get; private set; } = [];
    public int[] MaterialMemoryWords { get; private set; } = [];
    public int MaterialCount { get; init; }
    public int PrimaryLightCount { get; init; }
    public int StaticModelCount { get; init; }
    public ZonePointer<Material>[] Materials { get; private set; } = [];
    public ushort[] SurfaceOrder { get; private set; } = [];
    public WorldSurface[] Surfaces { get; private set; } = [];
    public WorldPlacement[] Placements { get; private set; } = [];
    public int? InferredMaterialBlockOffset { get; internal set; }
    public int? InferredPlacementBlockOffset { get; internal set; }
    internal int MaterialOffset { get; private set; } = -1;
    public int SurfaceOffset { get; private set; } = -1;
    internal int InstanceOffset { get; private set; } = -1;
    public int StaticModelOffset { get; private set; } = -1;
    internal const int RootSize = 0x288;

    internal static GfxWorld Read(ref ZoneReadContext context)
    {
        int start = context.Position;
        var name = context.ReadPointer<string>();
        var baseName = context.ReadPointer<string>();
        context.Skip(RootSize - 8);
        var root = context.Span.Slice(start, RootSize);
        int surfaces = Count(root, 0x10);
        // In both Rust and Boneyard the static surface range ends at surfaceCount.
        if (Count(root, 0x1D8) != surfaces)
            throw new InvalidDataException($"Inconsistent GfxWorld surface counts at 0x{start:X}.");
        GenericReader.ResolveStringPointerNow(ref context, name);
        GenericReader.ResolveStringPointerNow(ref context, baseName);
        var skies = ReadSkies(ref context, Count(root, 0x14), BinaryPrimitives.ReadInt32BigEndian(root[0x18..]), surfaces);
        var world = new GfxWorldHeader(start, name, baseName, Count(root, 8), Count(root, 12), surfaces,
            skies, Count(root, 0x78), Count(root, 0x98))
        {
            CellCount = Count(root, 0x34),
            ReflectionProbeCount = Count(root, 0x50),
            LightmapCount = Count(root, 0x60),
            LayerBytes = Count(root, 0x88),
            ModelCount = Count(root, 0xDC),
            MaterialCount = Count(root, 0x100),
            PrimaryLightCount = Count(root, 0x20),
            StaticModelCount = Count(root, 0x1D4)
        };
        world.ReadVisibility(ref context, root);
        world.ReadLighting(ref context, root);
        world.ReadGeometry(ref context, root);
        world.ReadGrid(ref context, root);
        world.ReadMaterials(ref context, root);
        world.ReadShadows(ref context, root);
        world.ReadDrawData(ref context, root);
        if (context.Blocks is { } blocks)
            WorldReferences.Match(world, blocks.Allocations, blocks.LargeSize);
        return new GfxWorld(world) { Offset = start };
    }

    private void ReadVisibility(ref ZoneReadContext c, ReadOnlySpan<byte> root)
    {
        if (Inline(root, 0x38, PlaneCount))
        {
            int start = c.Position;
            PlaneOffset = start;
            c.SkipLarge(checked(PlaneCount * 20));
            Planes = new WorldPlane[PlaneCount];
            for (int i = 0; i < PlaneCount; i++)
            {
                var plane = c.Span[(start + 20 * i)..];
                Planes[i] = new(WaWGraphicsWorld.ReadVector(plane), BinaryPrimitives.ReadSingleBigEndian(plane[12..]),
                    plane[16], plane[17]);
            }
        }
        if (Inline(root, 0x3C, NodeCount)) BspWords = ReadIndices(ref c, NodeCount);
        Bsp = DecodeBsp();
        // Scene entity bits at +0x40 are allocated at runtime.
        if (CellCount == 0) return;
        if (!Inline(root, 0x44, CellCount) || !Inline(root, 0x48, CellCount) || !Inline(root, 0x4C, CellCount))
            throw new InvalidDataException($"Unsupported GfxWorld cell tables at 0x{c.Position:X}.");
        int counts = c.Position;
        c.SkipLarge(checked(CellCount * 8));
        var trees = new WorldTreeNode[CellCount][];
        Cells = new WorldCell[CellCount];
        for (int i = 0; i < CellCount; i++)
        {
            int nodes = Count(c.Span, counts + i * 4);
            if (!Inline(c.Span, counts + (CellCount + i) * 4, nodes)) continue;
            int tree = c.Position;
            c.SkipLarge(checked(nodes * 40), 16);
            trees[i] = new WorldTreeNode[nodes];
            for (int j = 0; j < nodes; j++)
            {
                int node = tree + j * 40;
                int models = BinaryPrimitives.ReadUInt16BigEndian(c.Span[(node + 30)..]);
                var row = c.Span[node..];
                trees[i][j] = new(WaWGraphicsWorld.ReadVector(row), WaWGraphicsWorld.ReadVector(row[12..]),
                    BinaryPrimitives.ReadUInt16BigEndian(row[24..]), BinaryPrimitives.ReadUInt16BigEndian(row[26..]),
                    BinaryPrimitives.ReadUInt16BigEndian(row[28..]),
                    Inline(row, 32, models) ? ReadIndices(ref c, models) : [], BinaryPrimitives.ReadInt32BigEndian(row[36..]));
            }
        }

        int cells = c.Position;
        c.SkipLarge(checked(CellCount * 40), 16);
        for (int i = 0; i < CellCount; i++)
        {
            int cell = cells + i * 40;
            WorldPortal[] links = [];
            int portals = Count(c.Span, cell + 24);
            if (Inline(c.Span, cell + 28, portals))
            {
                int start = c.Position;
                c.SkipLarge(checked(portals * 60));
                links = new WorldPortal[portals];
                for (int j = 0; j < portals; j++)
                {
                    int portal = start + j * 60;
                    int vertices = c.Span[portal + 34];
                    Vector3[] polygon = [];
                    if (Inline(c.Span, portal + 28, vertices))
                    {
                        int first = c.Position;
                        c.SkipLarge(vertices * 12);
                        polygon = new Vector3[vertices];
                        for (int v = 0; v < vertices; v++)
                            polygon[v] = WaWGraphicsWorld.ReadVector(c.Span[(first + 12 * v)..]);
                    }
                    links[j] = new(BinaryPrimitives.ReadUInt16BigEndian(c.Span[(portal + 32)..]), polygon);
                }
            }
            int probes = c.Span[cell + 32];
            byte[] slots = Inline(c.Span, cell + 36, probes) ? c.ReadBytes(probes) : [];
            c.Blocks?.LargeWalk?.ArrayBytes(c.Position - slots.Length, slots.Length, 1);
            for (int j = 0; j < slots.Length; j++)
                if (slots[j] >= ReflectionProbeCount)
                    throw new InvalidDataException($"Invalid reflection probe index at 0x{c.Position - probes + j:X}.");
            Cells[i] = new(WaWGraphicsWorld.ReadVector(c.Span[cell..]), WaWGraphicsWorld.ReadVector(c.Span[(cell + 12)..]),
                trees[i] ?? [], links, slots);
        }
    }

    private void ReadLighting(ref ZoneReadContext parent, ReadOnlySpan<byte> root)
    {
        var c = parent.ChildContext();
        if (Inline(root, 0x54, ReflectionProbeCount))
            ProbeImages = ReadImages(ref c, ReflectionProbeCount);
        if (Inline(root, 0x58, ReflectionProbeCount))
        {
            int start = c.Position;
            c.SkipLarge(checked(ReflectionProbeCount * 12));
            ProbeOrigins = new Vector3[ReflectionProbeCount];
            for (int i = 0; i < ProbeOrigins.Length; i++)
                ProbeOrigins[i] = WaWGraphicsWorld.ReadVector(c.Span[(start + 12 * i)..]);
        }
        if (Inline(root, 0x64, LightmapCount))
            LightmapImages = ReadImages(ref c, checked(LightmapCount * 2));
        AdditionalLightmapImages = [QueueImage(ref c, root, 0x70), QueueImage(ref c, root, 0x74)];
        c.ResolveQueued();
        parent.Position = c.Position;
    }

    private void ReadGeometry(ref ZoneReadContext c, ReadOnlySpan<byte> root)
    {
        if (Inline(root, 0x7C, VertexCount))
        {
            VertexOffset = c.Position;
            c.SkipLarge(checked(VertexCount * 16), 16);
        }
        if (Inline(root, 0x8C, LayerBytes))
        {
            LayerOffset = c.Position;
            c.SkipPhysical(LayerBytes, 128);
            c.Blocks?.LargeWalk?.ArrayBytes(LayerOffset, LayerBytes, 0);
        }
        if (Inline(root, 0x9C, IndexCount))
        {
            IndexOffset = c.Position;
            c.SkipLarge(checked(IndexCount * 2), 2);
        }
    }

    private void ReadGrid(ref ZoneReadContext c, ReadOnlySpan<byte> root)
    {
        int axis = Count(root, 0xB8);
        if (axis > 2) throw new InvalidDataException("Invalid light grid axis.");
        int first = BinaryPrimitives.ReadUInt16BigEndian(root[(0xAC + axis * 2)..]);
        int last = BinaryPrimitives.ReadUInt16BigEndian(root[(0xB2 + axis * 2)..]);
        if (last < first) throw new InvalidDataException("Inverted light grid bounds.");
        int rows = last - first + 1;
        int rowOffset = BinaryPrimitives.ReadInt32BigEndian(root[0xC0..]) is -1 or -2 ? c.Position : -1;
        if (rowOffset >= 0) c.SkipLarge(rows * 2, 2);
        int bytes = Count(root, 0xC4), entries = Count(root, 0xCC), colors = Count(root, 0xD4);
        int runOffset = Inline(root, 0xC8, bytes) ? c.Position : -1;
        if (runOffset >= 0) c.SkipLarge(bytes, 1);
        int entryOffset = Inline(root, 0xD0, entries) ? c.Position : -1;
        if (entryOffset >= 0) c.SkipLarge(checked(entries * 4));
        int colorOffset = Inline(root, 0xD8, colors) ? c.Position : -1;
        if (colorOffset >= 0) c.SkipLarge(checked(colors * 168));
        int column = BinaryPrimitives.ReadInt32BigEndian(root[0xBC..]);
        if (rowOffset >= 0 && runOffset >= 0 && entryOffset >= 0 && colorOffset >= 0 &&
            axis <= 1 && column == 1 - axis)
            LightGrid = new WaWWorldLightGrid(axis, column, first, rows, rowOffset, runOffset,
                bytes, entryOffset, entries, colorOffset, colors);
        if (Inline(root, 0xE0, ModelCount))
        {
            int models = c.Position;
            c.SkipLarge(checked(ModelCount * 56));
            if (BinaryPrimitives.ReadUInt16BigEndian(c.Span[(models + 52)..]) != SurfaceCount)
                throw new InvalidDataException($"Invalid world brush model at 0x{models:X}.");
        }
    }

    private void ReadMaterials(ref ZoneReadContext parent, ReadOnlySpan<byte> root)
    {
        var c = parent.ChildContext();
        if (Inline(root, 0x104, MaterialCount))
        {
            if (MaterialCount > (c.Span.Length - c.Position) / 8)
                throw new InvalidDataException("Truncated GfxWorld material table.");
            MaterialOffset = c.Position;
            c.Blocks?.LargeWalk?.ArrayBytes(MaterialOffset, MaterialCount * 8);
            Materials = new ZonePointer<Material>[MaterialCount];
            MaterialMemoryWords = new int[MaterialCount];
            for (int i = 0; i < MaterialCount; i++)
            {
                Materials[i] = MaterialReader.ReadMaterialPointer(ref c);
                MaterialMemoryWords[i] = c.ReadInt32();
            }
        }
        SunMaterials = [QueueMaterial(ref c, root[0x10C..], Offset + 0x10C),
            QueueMaterial(ref c, root[0x110..], Offset + 0x110)];
        OutdoorImage = QueueImage(ref c, root, 0x1A8);
        c.ResolveQueued();
        parent.Position = c.Position;
    }

    private ZonePointer<GfxImage> QueueImage(ref ZoneReadContext c, ReadOnlySpan<byte> root, int field)
    {
        var image = new ZonePointer<GfxImage>(BinaryPrimitives.ReadInt32BigEndian(root[field..]));
        c.Blocks?.LargeWalk?.Track(Offset + field, image, "World image");
        c.Blocks?.LargeWalk?.Alias(Offset + field, image);
        ImageReader.ResolveImagePointer(ref c, image);
        return image;
    }

    private static ZonePointer<Material> QueueMaterial(ref ZoneReadContext c, ReadOnlySpan<byte> field, int offset)
    {
        var material = new ZonePointer<Material>(BinaryPrimitives.ReadInt32BigEndian(field));
        c.Blocks?.Allocations.BindAlias(material);
        c.Blocks?.LargeWalk?.Track(offset, material, "World material");
        c.Blocks?.LargeWalk?.Alias(offset, material);
        c.ResolveInlinePointer(material, (ref ZoneReadContext pc, ZonePointer<Material> p) => p.SetResult(MaterialReader.Read(ref pc)));
        return material;
    }

    // The serialized tree uses word offsets. A leaf is zero (solid) or a one-based cell.
    // Retain the raw words if a different layout fails to form a complete tree.
    private WorldBspNode[] DecodeBsp()
    {
        if (BspWords.Length == 0 || BspWords.Length > 1_000_000) return [];
        var nodes = new List<WorldBspNode>();
        var pending = new Stack<int>();
        pending.Push(0);
        int next = 0;
        while (pending.TryPop(out int word))
        {
            if (word != next || word >= BspWords.Length) return [];
            int value = BspWords[next++];
            if (value <= CellCount)
            {
                nodes.Add(new(word, -1, -1, -1, value - 1));
                continue;
            }
            int plane = value - CellCount - 1;
            if (plane >= PlaneCount || next >= BspWords.Length) return [];
            int back = word + BspWords[next++];
            if (back <= next || back >= BspWords.Length) return [];
            nodes.Add(new(word, plane, next, back, -1));
            pending.Push(back);
            pending.Push(next);
        }
        return next == BspWords.Length ? nodes.ToArray() : [];
    }

    private static ushort[] ReadIndices(ref ZoneReadContext c, int count)
    {
        int start = c.Position;
        c.SkipLarge(checked(count * 2), 2);
        var values = new ushort[count];
        for (int i = 0; i < count; i++)
            values[i] = BinaryPrimitives.ReadUInt16BigEndian(c.Span[(start + 2 * i)..]);
        return values;
    }

    private void ReadShadows(ref ZoneReadContext c, ReadOnlySpan<byte> root)
    {
        if (Inline(root, 0x1CC, PrimaryLightCount))
        {
            int shadows = c.Position;
            c.SkipLarge(checked(PrimaryLightCount * 12));
            Shadows = new WorldShadow[PrimaryLightCount];
            for (int i = 0; i < PrimaryLightCount; i++)
            {
                int row = shadows + i * 12;
                int surfaces = BinaryPrimitives.ReadUInt16BigEndian(c.Span[row..]);
                int models = BinaryPrimitives.ReadUInt16BigEndian(c.Span[(row + 2)..]);
                Shadows[i] = new(Inline(c.Span, row + 4, surfaces) ? ReadIndices(ref c, surfaces) : [],
                    Inline(c.Span, row + 8, models) ? ReadIndices(ref c, models) : []);
            }
        }
        if (Inline(root, 0x1D0, PrimaryLightCount))
        {
            int regions = c.Position;
            c.SkipLarge(checked(PrimaryLightCount * 8));
            for (int i = 0; i < PrimaryLightCount; i++)
            {
                int region = regions + i * 8;
                int count = Count(c.Span, region);
                if (!Inline(c.Span, region + 4, count)) continue;
                int hulls = c.Position;
                c.SkipLarge(checked(count * 80));
                for (int j = 0; j < count; j++)
                {
                    int field = hulls + j * 80 + 72;
                    int axes = Count(c.Span, field);
                    if (Inline(c.Span, field + 4, axes)) c.SkipLarge(checked(axes * 20));
                }
            }
        }
    }

    private void ReadDrawData(ref ZoneReadContext c, ReadOnlySpan<byte> root)
    {
        if (Inline(root, 0x21C, SurfaceCount))
        {
            int start = c.Position;
            c.SkipLarge(checked(SurfaceCount * 2), 2);
            SurfaceOrder = new ushort[SurfaceCount];
            for (int i = 0; i < SurfaceCount; i++)
            {
                ushort index = BinaryPrimitives.ReadUInt16BigEndian(c.Span[(start + 2 * i)..]);
                if (index >= SurfaceCount)
                    throw new InvalidDataException($"Invalid GfxWorld surface order at 0x{start + 2 * i:X}.");
                SurfaceOrder[i] = index;
            }
        }
        int instances = -1;
        if (Inline(root, 0x220, StaticModelCount))
        {
            InstanceOffset = instances = c.Position;
            c.SkipLarge(checked(StaticModelCount * 36));
        }
        if (Inline(root, 0x224, SurfaceCount))
        {
            SurfaceOffset = c.Position;
            c.SkipLarge(checked(SurfaceCount * 28));
            Surfaces = new WorldSurface[SurfaceCount];
            var children = c.ChildContext();
            for (int i = 0; i < SurfaceCount; i++)
            {
                var surface = c.Span.Slice(SurfaceOffset + i * 28, 28);
                int vertices = BinaryPrimitives.ReadUInt16BigEndian(surface[12..]);
                int triangles = BinaryPrimitives.ReadUInt16BigEndian(surface[14..]);
                int baseVertex = Count(surface, 4), firstVertex = Count(surface, 8), firstIndex = Count(surface, 16);
                if ((long)baseVertex + firstVertex > VertexCount - vertices || firstIndex > IndexCount - triangles * 3)
                    throw new InvalidDataException($"Invalid GfxWorld surface {i} at 0x{SurfaceOffset + i * 28:X}.");
                Surfaces[i] = new(firstVertex, vertices, firstIndex, triangles, QueueMaterial(ref children, surface[20..], SurfaceOffset + i * 28 + 20))
                {
                    BaseVertex = baseVertex,
                    LayerOffset = BinaryPrimitives.ReadUInt32BigEndian(surface),
                    LightmapIndex = surface[24],
                    ReflectionProbeIndex = surface[25]
                };
            }
            children.ResolveQueued();
            c.Position = children.Position;
        }
        if (SurfaceCount > 0 && SurfaceOffset < 0)
            throw new InvalidDataException("Unsupported shared GfxWorld surfaces.");
        if (Inline(root, 0x228, SurfaceCount)) c.SkipLarge(checked(SurfaceCount * 32));
        if (Inline(root, 0x22C, StaticModelCount))
        {
            StaticModelOffset = c.Position;
            c.SkipLarge(checked(StaticModelCount * 44));
            Placements = new WorldPlacement[StaticModelCount];
            for (int i = 0; i < StaticModelCount; i++)
            {
                var row = c.Span.Slice(StaticModelOffset + i * 44, 44);
                var model = new ZonePointer<XModel>(BinaryPrimitives.ReadInt32BigEndian(row[28..]));
                c.Blocks?.Allocations.BindAlias(model);
                c.Blocks?.LargeWalk?.Track(StaticModelOffset + i * 44 + 28, model, "Static model");
                c.Blocks?.LargeWalk?.Alias(StaticModelOffset + i * 44 + 28, model);
                if (model.Kind == PointerKind.Offset) c.Blocks?.LargeWalk?.RecordUse(model, c.Position);
                c.ResolveInlinePointerNow(model, (ref ZoneReadContext pc, ZonePointer<XModel> p) =>
                    p.SetResult(XModelReader.Read(ref pc)));
                var origin = WaWGraphicsWorld.ReadVector(row);
                float scale = BinaryPrimitives.ReadSingleBigEndian(row[24..]);
                Placements[i] = new(origin, scale, model)
                {
                    ReflectionProbeIndex = row[36],
                    Transform = ReadTransform(row, origin, scale),
                    Instance = instances < 0 ? null : ReadInstance(c.Span[(instances + 36 * i)..])
                };
            }
        }
    }

    private static WorldInstance ReadInstance(ReadOnlySpan<byte> row) =>
        new(WaWGraphicsWorld.ReadVector(row), WaWGraphicsWorld.ReadVector(row[12..]),
            WaWGraphicsWorld.ReadVector(row[24..]));

    private static Matrix4x4? ReadTransform(ReadOnlySpan<byte> row, Vector3 origin, float scale)
    {
        if (!float.IsFinite(origin.LengthSquared()) || !float.IsFinite(scale) || scale <= 0) return null;
        var x = WaWGraphicsWorld.ReadPackedDirection(row[12..]);
        var y = WaWGraphicsWorld.ReadPackedDirection(row[16..]);
        var z = WaWGraphicsWorld.ReadPackedDirection(row[20..]);
        if (!Unit(x) || !Unit(y) || !Unit(z) || Vector3.Dot(Vector3.Cross(x, y), z) < 0.98f)
            return null;
        return new Matrix4x4(
            x.X * scale, x.Y * scale, x.Z * scale, 0,
            y.X * scale, y.Y * scale, y.Z * scale, 0,
            z.X * scale, z.Y * scale, z.Z * scale, 0,
            origin.X, origin.Y, origin.Z, 1);

        static bool Unit(Vector3 v) => MathF.Abs(v.LengthSquared() - 1) < 0.01f;
    }

    private static ZonePointer<GfxImage>[] ReadImages(ref ZoneReadContext c, int count)
    {
        if (count > (c.Span.Length - c.Position) / 4)
            throw new InvalidDataException("Truncated GfxWorld image table.");
        var images = new ZonePointer<GfxImage>[count];
        c.Blocks?.LargeWalk?.ArrayBytes(c.Position, count * 4);
        for (int i = 0; i < count; i++) images[i] = ImageReader.ReadImagePointer(ref c);
        c.ResolveQueued();
        return images;
    }

    private static bool Inline(ReadOnlySpan<byte> data, int field, int count)
    {
        int pointer = BinaryPrimitives.ReadInt32BigEndian(data[field..]);
        if (pointer < -2 || (pointer == 0) != (count == 0))
            throw new InvalidDataException($"Inconsistent GfxWorld array at 0x{field:X} (count {count}, pointer {pointer:X}).");
        return pointer is -1 or -2;
    }

    private static WorldSky[] ReadSkies(ref ZoneReadContext parent, int count, int pointer, int surfaces)
    {
        var c = parent.ChildContext();
        if (pointer != (count == 0 ? 0 : -1))
            throw new InvalidDataException($"Unsupported GfxWorld sky table at 0x{c.Position:X}.");
        int start = c.Position;
        c.SkipLarge(checked(count * 16));
        var skies = new WorldSky[count];
        for (int i = 0; i < count; i++)
        {
            var sky = c.Span.Slice(start + 16 * i, 16);
            int n = Count(sky, 0);
            if (n > surfaces || BinaryPrimitives.ReadInt32BigEndian(sky[4..]) != (n == 0 ? 0 : -1) ||
                n > (c.Span.Length - c.Position) / 4)
                throw new InvalidDataException($"Invalid GfxWorld sky surfaces at 0x{c.Position:X}.");
            var indices = new int[n];
            c.Blocks?.LargeWalk?.ArrayBytes(c.Position, n * 4);
            for (int j = 0; j < n; j++)
            {
                indices[j] = c.ReadInt32();
                if ((uint)indices[j] >= surfaces)
                    throw new InvalidDataException($"Invalid sky surface index at 0x{c.Position - 4:X}.");
            }
            var image = new ZonePointer<GfxImage>(BinaryPrimitives.ReadInt32BigEndian(sky[8..]));
            c.Blocks?.LargeWalk?.Track(start + 16 * i + 8, image, "Sky image");
            c.Blocks?.LargeWalk?.Alias(start + 16 * i + 8, image);
            ImageReader.ResolveImagePointer(ref c, image);
            c.ResolveQueued();
            skies[i] = new(indices, image, sky[12]);
        }
        parent.Position = c.Position;
        return skies;
    }

    private static int Count(ReadOnlySpan<byte> root, int field)
    {
        int count = BinaryPrimitives.ReadInt32BigEndian(root[field..]);
        if (count < 0) throw new InvalidDataException($"Negative GfxWorld count at +0x{field:X}.");
        return count;
    }
}
