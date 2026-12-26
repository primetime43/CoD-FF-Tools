using System.Buffers.Binary;
using System.Numerics;
using static FastFileLib.WaWGraphicsWorld;

namespace FastFileLib;

public readonly record struct WaWModelBounds(Vector3 Min, Vector3 Max)
{
    internal static WaWModelBounds Read(ReadOnlySpan<byte> bytes) => new(ReadVector(bytes), ReadVector(bytes[12..]));
}

public readonly record struct WaWBoneInfo(WaWModelBounds Bounds, Vector3 Offset, float RadiusSquared)
{
    internal static WaWBoneInfo Read(ReadOnlySpan<byte> bytes) =>
        new(WaWModelBounds.Read(bytes), ReadVector(bytes[24..]), BinaryPrimitives.ReadSingleBigEndian(bytes[36..]));
}

public readonly record struct WaWModelCollisionSurface(WaWModelBounds Bounds, int Bone, uint Contents, uint SurfaceFlags);
public readonly record struct WaWRigidGroup(ushort BoneOffset, ushort VertexCount, ushort FirstTriangle,
    ushort TriangleCount, uint TreePointer, WaWSurfaceTree? Tree)
{
    public int? Bone => BoneOffset % WaWModelSkin.BoneStride == 0 ? BoneOffset / WaWModelSkin.BoneStride : null;
}

public readonly record struct WaWSurfaceNode(Vector3 QuantizedMin, Vector3 QuantizedMax, ushort FirstChild, ushort CountWord)
{
    public bool PointsToLeaves => (CountWord & 0x8000) != 0;
    public int ChildCount => CountWord & 0x7FFF;
}

public readonly record struct WaWSurfaceLeaf(ushort Word)
{
    public int FirstTriangle => Word & 0x7FFF;
    public int TriangleCount => (Word & 0x8000) == 0 ? 1 : 2;
}

// Keep offsets into the zone. A model can have large trees shared by several rigid groups.
public sealed record WaWSurfaceTree(int Offset, Vector3 Translation, Vector3 Scale, int NodeOffset,
    int NodeCount, int LeafOffset, int LeafCount)
{
    public WaWSurfaceNode ReadNode(ReadOnlySpan<byte> zone, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, NodeCount);
        var data = zone.Slice(NodeOffset + index * 16, 16);
        return new(Triple(data), Triple(data[6..]), BinaryPrimitives.ReadUInt16BigEndian(data[12..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[14..]));

        static Vector3 Triple(ReadOnlySpan<byte> data) => new(BinaryPrimitives.ReadUInt16BigEndian(data),
            BinaryPrimitives.ReadUInt16BigEndian(data[2..]), BinaryPrimitives.ReadUInt16BigEndian(data[4..]));
    }

    public WaWSurfaceLeaf ReadLeaf(ReadOnlySpan<byte> zone, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, LeafCount);
        return new(BinaryPrimitives.ReadUInt16BigEndian(zone[(LeafOffset + index * 2)..]));
    }
}

public sealed record WaWGeometryList(int Offset, Vector3 CenterOfMass, IReadOnlyList<WaWGeometry> Entries);
public readonly record struct WaWGeometry(uint Type, Vector3 AxisX, Vector3 AxisY, Vector3 AxisZ,
    Vector3 Origin, Vector3 HalfLengths, uint BrushPointer, WaWModelBrush? Brush);
public readonly record struct WaWBrushPlane(Vector3 Normal, float Distance, byte Type, byte SignBits);
public readonly record struct WaWModelBrushSide(uint PlanePointer, WaWBrushPlane? Plane, uint Material,
    short FirstAdjacentSide, byte EdgeCount);
public readonly record struct WaWAxialBrushSide(short Material, short FirstAdjacentSide, byte EdgeCount);
public sealed record WaWModelBrush(int Offset, WaWModelBounds Bounds, uint Contents,
    IReadOnlyList<WaWAxialBrushSide> AxialSides, IReadOnlyList<WaWModelBrushSide> Sides,
    IReadOnlyList<Vector3> Vertices, IReadOnlyList<WaWBrushPlane> Planes, int EdgeOffset, int EdgeCount)
{
    public ReadOnlySpan<byte> ReadEdges(ReadOnlySpan<byte> zone) =>
        EdgeCount == 0 ? [] : zone.Slice(EdgeOffset, EdgeCount);
}
