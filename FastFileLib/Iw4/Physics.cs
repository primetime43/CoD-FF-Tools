namespace FastFileLib.Iw4;

public sealed class PhysPreset : BaseAsset
{
    public PhysPreset() : base(XAssetType.PhysPreset) { }
    public ZonePointer<string>? NamePtr { get; init; }
    public string? Name => NamePtr?.Result;
    public override string? GetDisplayName => Name;
    public int PresetType { get; init; }
    public float Mass { get; init; }
    public float Bounce { get; init; }
    public float Friction { get; init; }
    public float BulletForceScale { get; init; }
    public float ExplosiveForceScale { get; init; }
    public ZonePointer<string>? SoundAliasPrefix { get; init; }
    public float PiecesSpreadFraction { get; init; }
    public float PiecesUpwardVelocity { get; init; }
    public byte TempDefaultToCylinder { get; init; }
    public byte PerSurfaceSoundAlias { get; init; }
    public ushort Tail { get; init; }
}

public sealed class PhysCollmap() : BaseAsset(XAssetType.PhysCollmap)
{
    public override string? GetDisplayName => NamePtr?.Result;
    public ZonePointer<string>? NamePtr { get; init; }
    public int GeometryCount => Geometry.Count;
    public required IReadOnlyList<PhysGeometry> Geometry { get; init; }
    public required Bounds Bounds { get; init; }
    public Vec3 CenterOfMass { get; init; }
    public Vec3 MomentsOfInertia { get; init; }
    public Vec3 ProductsOfInertia { get; init; }
}

public sealed record PhysGeometry(int Offset, ZonePointer<PhysBrush> Brush, int ShapeType,
    Vec3[] Orientation, Bounds Bounds);
public sealed record PhysBrush(Bounds Bounds, ushort SideCount, ushort GlassPieceIndex,
    ZonePointer<PhysSide[]> Sides, ZonePointer<byte[]> AdjacentSides, ushort[] AxialMaterials,
    byte[] AdjacentOffsets, byte[] EdgeCounts, int TotalEdges, ZonePointer<PhysPlane[]> Planes);
public sealed record PhysSide(ZonePointer<PhysPlane> Plane, ushort Material, byte AdjacentOffset, byte EdgeCount);
public sealed record PhysPlane(Vec3 Normal, float Distance, byte Type);

internal static class PhysicsReader
{
    public static ZonePointer<PhysCollmap> ReadPhysCollmapPointer(ref ZoneReadContext context)
    {
        var pointer = context.ReadAssetAlias<PhysCollmap>();
        context.ResolveInlinePointer(pointer, ReadCollmap);
        return pointer;
    }

    public static void ReadCollmap(ref ZoneReadContext c, ZonePointer<PhysCollmap> p) =>
        p.SetResult(ReadCollmap(ref c));

    public static PhysCollmap ReadCollmap(ref ZoneReadContext c)
    {
        int start = c.Position;
        var name = c.ReadPointer<string>();
        int count = c.ReadInt32();
        int ptr = c.ReadInt32();
        var center = XModelReader.ReadVec3(ref c);
        var moments = XModelReader.ReadVec3(ref c);
        var products = XModelReader.ReadVec3(ref c);
        var bounds = XModelReader.ReadBounds(ref c);
        GenericReader.ResolveStringPointerNow(ref c, name);
        if (count < 0 || ptr != (count == 0 ? 0 : -1) || count > (c.Span.Length - c.Position) / 68)
            throw new InvalidDataException($"Unsupported PhysCollmap at 0x{start:X}.");
        var geometry = new PhysGeometry[count];
        c.Blocks?.LargeWalk?.InlineRows(c.Position, 68, geometry);
        for (int i = 0; i < count; i++)
        {
            int offset = c.Position;
            var brush = c.ReadPointer<PhysBrush>();
            if (brush.Raw is not (0 or -1)) throw new InvalidDataException($"Unknown brush pointer at 0x{offset:X}.");
            geometry[i] = new(offset, brush, c.ReadInt32(),
                [XModelReader.ReadVec3(ref c), XModelReader.ReadVec3(ref c), XModelReader.ReadVec3(ref c)],
                XModelReader.ReadBounds(ref c));
        }
        foreach (var element in geometry)
            c.ResolveInlinePointerNow(element.Brush, ReadBrush);
        return new PhysCollmap { Offset = start, NamePtr = name, Geometry = geometry, Bounds = bounds,
            CenterOfMass = center, MomentsOfInertia = moments, ProductsOfInertia = products };
    }

    private static void ReadBrush(ref ZoneReadContext c, ZonePointer<PhysBrush> p)
    {
        int start = c.Position;
        var bounds = XModelReader.ReadBounds(ref c);
        ushort count = c.ReadUInt16(), glass = c.ReadUInt16();
        var sides = c.ReadPointer<PhysSide[]>();
        var adjacent = c.ReadPointer<byte[]>();
        var materials = new ushort[6];
        for (int i = 0; i < materials.Length; i++) materials[i] = c.ReadUInt16();
        byte[] offsets = c.ReadBytes(6), counts = c.ReadBytes(6);
        int edges = c.ReadInt32();
        var planes = c.ReadPointer<PhysPlane[]>();
        if (edges < 0 || (count == 0) != (sides.Kind == PointerKind.Null) ||
            (edges == 0) != (adjacent.Kind == PointerKind.Null))
            throw new InvalidDataException($"Invalid brush counts at 0x{start:X}.");
        c.ResolveInlinePointerNow(sides, (ref ZoneReadContext pc, ZonePointer<PhysSide[]> target) =>
        {
            if (count > (pc.Span.Length - pc.Position) / 8)
                throw new InvalidDataException($"Truncated brush sides at 0x{pc.Position:X}.");
            var entries = new PhysSide[count];
            for (int i = 0; i < count; i++)
                entries[i] = new(pc.ReadPointer<PhysPlane>(), pc.ReadUInt16(), pc.ReadByte(), pc.ReadByte());
            foreach (var entry in entries)
                pc.ResolveInlinePointerNow(entry.Plane, (ref ZoneReadContext v, ZonePointer<PhysPlane> plane) =>
                    plane.SetResult(ReadPlane(ref v)));
            target.SetResult(entries);
        });
        c.ResolveInlinePointerNow(adjacent, (ref ZoneReadContext pc, ZonePointer<byte[]> target) =>
            target.SetResult(pc.ReadBytes(edges)));
        c.ResolveInlinePointerNow(planes, (ref ZoneReadContext pc, ZonePointer<PhysPlane[]> target) =>
        {
            if (count > (pc.Span.Length - pc.Position) / 20)
                throw new InvalidDataException($"Truncated brush planes at 0x{pc.Position:X}.");
            var entries = new PhysPlane[count];
            for (int i = 0; i < count; i++) entries[i] = ReadPlane(ref pc);
            target.SetResult(entries);
        });
        p.SetResult(new(bounds, count, glass, sides, adjacent, materials, offsets, counts, edges, planes));
    }

    private static PhysPlane ReadPlane(ref ZoneReadContext c)
    {
        var plane = new PhysPlane(XModelReader.ReadVec3(ref c), c.ReadFloat(), c.ReadByte());
        c.Skip(3);
        return plane;
    }

    public static PhysPreset ReadPreset(ref ZoneReadContext c)
    {
        var preset = new PhysPreset
        {
            Offset = c.Position, NamePtr = c.ReadPointer<string>(), PresetType = c.ReadInt32(),
            Mass = c.ReadFloat(), Bounce = c.ReadFloat(), Friction = c.ReadFloat(),
            BulletForceScale = c.ReadFloat(), ExplosiveForceScale = c.ReadFloat(),
            SoundAliasPrefix = c.ReadPointer<string>(), PiecesSpreadFraction = c.ReadFloat(),
            PiecesUpwardVelocity = c.ReadFloat(), TempDefaultToCylinder = c.ReadByte(),
            PerSurfaceSoundAlias = c.ReadByte(), Tail = c.ReadUInt16()
        };
        GenericReader.ResolveStringPointerNow(ref c, preset.NamePtr);
        GenericReader.ResolveStringPointerNow(ref c, preset.SoundAliasPrefix);
        return preset;
    }
}
