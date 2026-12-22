using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace FastFileLib;

/// <summary>File ranges for a verified PS3 WaW model surface.</summary>
public readonly record struct WaWModelSurface(int VertexCount, int TriangleCount, int PositionOffset, int IndexOffset,
    int SecondaryVertexOffset)
{
    public bool TryReadMesh(ReadOnlySpan<byte> zone, out Vector3[] vertices, out ushort[] indices)
    {
        vertices = [];
        indices = [];
        if (VertexCount <= 0 || TriangleCount <= 0 || !WaWModel.Contains(zone, PositionOffset, VertexCount, 16) ||
            !WaWModel.Contains(zone, IndexOffset, TriangleCount, 6))
            return false;

        var positions = new Vector3[VertexCount];
        for (int i = 0; i < positions.Length; i++)
        {
            var vertex = zone[(PositionOffset + 16 * i)..];
            float x = BinaryPrimitives.ReadSingleBigEndian(vertex);
            float y = BinaryPrimitives.ReadSingleBigEndian(vertex[4..]);
            float z = BinaryPrimitives.ReadSingleBigEndian(vertex[8..]);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                return false;
            positions[i] = new Vector3(x, y, z);
        }

        var triangles = new ushort[3 * TriangleCount];
        for (int i = 0; i < triangles.Length; i++)
        {
            ushort index = BinaryPrimitives.ReadUInt16BigEndian(zone[(IndexOffset + 2 * i)..]);
            if (index >= VertexCount)
                return false;
            triangles[i] = index;
        }

        vertices = positions;
        indices = triangles;
        return true;
    }
}

public readonly record struct WaWModelMaterial(uint Pointer, string? Name);
public readonly record struct WaWModelLod(int Index, float Distance, int FirstSurface, int SurfaceCount);
public readonly record struct WaWModelBone(int Index, int? Parent, ushort? ScriptStringId, string? Name, Vector3? Position);

/// <summary>Preview metadata captured while reading a PS3 WaW XModel in asset-pool order.</summary>
public sealed class WaWModel
{
    internal WaWModel(int boneCount, int rootCount, int boneNames, int parents, int bonePose, WaWModelSurface[] surfaces,
        WaWModelMaterial[] materials, List<WaWModelLod> lods)
    {
        BoneCount = boneCount;
        RootCount = rootCount;
        BoneNameOffset = boneNames;
        ParentOffset = parents;
        BonePoseOffset = bonePose;
        Surfaces = Array.AsReadOnly(surfaces);
        Materials = Array.AsReadOnly(materials);
        Lods = lods.AsReadOnly();
    }

    public int BoneCount { get; }
    public int RootCount { get; }
    internal int BoneNameOffset { get; }
    internal int ParentOffset { get; }
    internal int BonePoseOffset { get; }
    public IReadOnlyList<WaWModelSurface> Surfaces { get; }
    public IReadOnlyList<WaWModelMaterial> Materials { get; }
    public IReadOnlyList<WaWModelLod> Lods { get; }

    public WaWModelBone[] ReadBones(byte[] zone)
    {
        WaWZoneAssetList.TryReadScriptStrings(zone, false, out _, out _, out var scriptStrings);
        bool hasNames = Contains(zone, BoneNameOffset, BoneCount, 2);
        bool hasParents = Contains(zone, ParentOffset, BoneCount - RootCount, 1);
        bool hasPose = Contains(zone, BonePoseOffset, BoneCount, 0x20);
        var bones = new WaWModelBone[BoneCount];
        for (int i = 0; i < BoneCount; i++)
        {
            ushort? id = hasNames ? BinaryPrimitives.ReadUInt16BigEndian(zone.AsSpan(BoneNameOffset + 2 * i)) : null;
            string? name = null;
            if (id is ushort slot && slot < scriptStrings.Length && scriptStrings[slot] is { Offset: int offset } text)
                name = Encoding.Latin1.GetString(zone, offset, text.Length);

            int? parent = null;
            if (hasParents && i >= RootCount)
            {
                int distance = zone[ParentOffset + i - RootCount];
                if (distance > 0 && distance <= i)
                    parent = i - distance;
            }
            Vector3? position = null;
            if (hasPose)
            {
                var translation = zone.AsSpan(BonePoseOffset + i * 0x20 + 0x10, 12);
                float x = BinaryPrimitives.ReadSingleBigEndian(translation);
                float y = BinaryPrimitives.ReadSingleBigEndian(translation[4..]);
                float z = BinaryPrimitives.ReadSingleBigEndian(translation[8..]);
                if (float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z))
                    position = new Vector3(x, y, z);
            }
            bones[i] = new WaWModelBone(i, parent, id, name, position);
        }
        return bones;
    }

    internal static bool Contains(ReadOnlySpan<byte> zone, int offset, int count, int stride) =>
        offset >= 0 && offset <= zone.Length && count >= 0 && count <= (zone.Length - offset) / stride;
}

internal enum WaWModelBufferKind { BoneNames, Parents, BonePose, Positions, SecondaryVertices, Indices }

internal sealed class WaWModelReadContext
{
    private readonly Dictionary<(WaWModelBufferKind Kind, uint Pointer), (int Offset, int Count)> _buffers = new();
    public readonly Dictionary<uint, string> Materials = new();
    public WaWModel? Model { get; set; }

    public void Register(WaWModelBufferKind kind, int blockOffset, int fileOffset, int count)
    {
        if (count > 0)
            _buffers[(kind, Block4Pointer(blockOffset))] = (fileOffset, count);
    }

    public int Resolve(WaWModelBufferKind kind, uint pointer, int count) =>
        _buffers.TryGetValue((kind, pointer), out var buffer) && count <= buffer.Count ? buffer.Offset : -1;

    public static uint Block4Pointer(int offset) => 0x80000001u + (uint)offset;
}
