using System.Numerics;
using static System.Buffers.Binary.BinaryPrimitives;
using static FastFileLib.WaWGraphicsWorld;

namespace FastFileLib;

/// <summary>A fixed-stride map table. Decode individual rows from the original zone without copying large arrays.</summary>
public sealed class WaWMapTable<T>
{
    internal delegate T Decoder(ReadOnlySpan<byte> row);
    private readonly Decoder _decode;
    internal WaWMapTable(int offset, uint count, int stride, Decoder decode)
    {
        Offset = offset;
        DeclaredCount = count;
        Stride = stride;
        _decode = decode;
    }

    public int Offset { get; }
    public int Stride { get; }
    public uint DeclaredCount { get; }
    public int Count => Offset < 0 ? 0 : checked((int)DeclaredCount);
    public bool Complete => Count == DeclaredCount;

    public T Read(ReadOnlySpan<byte> zone, int index)
    {
        if ((uint)index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
        return _decode(zone.Slice(checked(Offset + index * Stride), Stride));
    }
}

public readonly record struct WaWPlane(Vector3 Normal, float Distance, byte Type, byte SignBits);
public readonly record struct WaWBrushSide(uint Plane, uint Material, short FirstAdjacent, byte EdgeCount);
public readonly record struct WaWBspNode(uint Plane, short Front, short Back);
public readonly record struct WaWBspLeaf(ushort FirstTree, ushort TreeCount, uint BrushContents, uint TerrainContents,
    Vector3 Min, Vector3 Max, int BrushNode, short Cluster);
public readonly record struct WaWLeafBrushNode(byte Axis, short BrushCount, uint Contents, uint Brushes,
    float Distance, float Range, ushort FrontOffset, ushort BackOffset);
public readonly record struct WaWCollisionBorder(Vector3 Equation, float BaseZ, float SlopeZ, float Start, float Length);
public readonly record struct WaWCollisionSubmodel(Vector3 Min, Vector3 Max, float Radius, WaWBspLeaf Leaf);

public sealed record WaWCollisionData(WaWMapTable<WaWPlane> Planes, WaWMapTable<WaWBrushSide> Sides,
    WaWMapTable<byte> Edges, WaWMapTable<WaWBspNode> Nodes, WaWMapTable<WaWBspLeaf> Leaves,
    WaWMapTable<WaWLeafBrushNode> BrushNodes, WaWMapTable<ushort> LeafBrushes, WaWMapTable<uint> LeafSurfaces,
    WaWMapTable<Vector3> Normals, WaWMapTable<ushort> Indices, WaWMapTable<byte> Walkable,
    WaWMapTable<WaWCollisionBorder> Borders, WaWMapTable<WaWCollisionSubmodel> Submodels,
    uint ClusterCount, uint ClusterBytes, WaWMapTable<byte> Visibility, IReadOnlyList<WaWPhysicsConstraint> Constraints)
{
    // Keep the old positional property for callers compiled against the original table name.
    public WaWMapTable<Vector3> BrushVertices => Normals;
}

public readonly record struct WaWWorldBrush(Vector3 Min, Vector3 Max, Vector3 BoundsMin, Vector3 BoundsMax,
    uint SurfaceCount, uint FirstSurface);
public readonly record struct WaWWorldLodChain(Vector3 Origin, float LastDistance, uint FirstLod, ushort LodCount);
public readonly record struct WaWWorldLod(float Distance, uint FirstSurface, ushort SurfaceCount);
public readonly record struct WaWPortal(uint CellPointer, Vector3 Normal, float Distance, Vector3 HullAxis0,
    Vector3 HullAxis1, WaWMapTable<Vector3> Vertices);
public readonly record struct WaWCellTree(Vector3 Min, Vector3 Max, ushort Children, ushort SurfaceCount,
    ushort FirstSurface, ushort ModelCount, uint ModelIndices, int ChildrenOffset);
public sealed record WaWWorldCell(int Offset, Vector3 Min, Vector3 Max, WaWMapTable<WaWCellTree> Trees,
    uint PortalCount, IReadOnlyList<WaWPortal> Portals, WaWMapTable<uint> CullGroups, WaWMapTable<byte> ProbeIndices);
public sealed record WaWShadowGeometry(WaWMapTable<ushort> Surfaces, WaWMapTable<ushort> Models);
public readonly record struct WaWLightRegionAxis(Vector3 Direction, float Midpoint, float HalfSize);
public sealed record WaWLightHull(WaWMapTable<float> Midpoints, WaWMapTable<float> HalfSizes, WaWMapTable<WaWLightRegionAxis> Axes);
public sealed record WaWLightRegion(uint HullCount, IReadOnlyList<WaWLightHull> Hulls);
public sealed record WaWWorldData(WaWMapTable<WaWPlane> Planes, WaWMapTable<ushort> Nodes,
    WaWMapTable<uint> SkySurfaces, WaWModelImage? SkyImage, WaWMenuText SkyBoxModel,
    IReadOnlyList<WaWWorldCell> Cells, WaWMapTable<WaWWorldBrush> Brushes,
    IReadOnlyList<WaWShadowGeometry> Shadows, IReadOnlyList<WaWLightRegion> LightRegions,
    WaWMapTable<WaWWorldLodChain> LodChains, WaWMapTable<WaWWorldLod> Lods, WaWMapTable<uint> LodSurfaces);

internal ref partial struct WaWPs3AssetReader
{
    private static WaWMapTable<byte> Bytes(int offset, uint count) => new(offset, count, 1, static r => r[0]);
    private static WaWMapTable<ushort> Shorts(int offset, uint count) => new(offset, count, 2, ReadUInt16BigEndian);
    private static WaWMapTable<uint> Words(int offset, uint count) => new(offset, count, 4, ReadUInt32BigEndian);
    private static WaWMapTable<Vector3> Vectors(int offset, uint count) => new(offset, count, 12, ReadVector);
    private static WaWMapTable<WaWPlane> Planes(int offset, uint count) => new(offset, count, 20,
        static r => new(ReadVector(r), ReadSingleBigEndian(r[12..]), r[16], r[17]));
    private static WaWBspLeaf Leaf(ReadOnlySpan<byte> r) => new(ReadUInt16BigEndian(r), ReadUInt16BigEndian(r[2..]),
        ReadUInt32BigEndian(r[4..]), ReadUInt32BigEndian(r[8..]), ReadVector(r[12..]), ReadVector(r[24..]),
        ReadInt32BigEndian(r[36..]), ReadInt16BigEndian(r[40..]));

    private WaWCollisionData CollisionData(int map, int planes, int sides, int edges, int nodes, int leaves,
        int brushNodes, int leafBrushes, int leafSurfaces, int brushVertices, int indices, int walkable, int borders,
        int models, int visibility, WaWPhysicsConstraint[] constraints) => new(
        Planes(planes, Word(map + 8)),
        new(sides, Word(map + 0x20), 12, static r => new(ReadUInt32BigEndian(r), ReadUInt32BigEndian(r[4..]),
            ReadInt16BigEndian(r[8..]), r[10])),
        Bytes(edges, Word(map + 0x28)),
        new(nodes, Word(map + 0x30), 8, static r => new(ReadUInt32BigEndian(r), ReadInt16BigEndian(r[4..]), ReadInt16BigEndian(r[6..]))),
        new(leaves, Word(map + 0x38), 44, Leaf),
        new(brushNodes, Word(map + 0x40), 20, static r =>
        {
            short count = ReadInt16BigEndian(r[2..]);
            return count > 0 ? new(r[0], count, ReadUInt32BigEndian(r[4..]), ReadUInt32BigEndian(r[8..]), 0, 0, 0, 0)
                : new(r[0], count, ReadUInt32BigEndian(r[4..]), 0, ReadSingleBigEndian(r[8..]), ReadSingleBigEndian(r[12..]),
                    ReadUInt16BigEndian(r[16..]), ReadUInt16BigEndian(r[18..]));
        }),
        Shorts(leafBrushes, Word(map + 0x48)), Words(leafSurfaces, Word(map + 0x50)),
        Vectors(brushVertices, Word(map + 0x60)), Shorts(indices, Word(map + 0x68)),
        Bytes(walkable, WalkableBytes(Word(map + 0x70))),
        new(borders, Word(map + 0x7C), 28, static r => new(ReadVector(r), ReadSingleBigEndian(r[12..]),
            ReadSingleBigEndian(r[16..]), ReadSingleBigEndian(r[20..]), ReadSingleBigEndian(r[24..]))),
        new(models, Word(map + 0x94), 72, static r => new(ReadVector(r), ReadVector(r[12..]),
            ReadSingleBigEndian(r[24..]), Leaf(r[28..]))),
        Word(map + 0xA4), Word(map + 0xA8), Bytes(visibility, Word(map + 0xA4) * Word(map + 0xA8)), constraints);
}
