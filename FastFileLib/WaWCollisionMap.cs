using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace FastFileLib;

public readonly record struct WaWCollisionMaterial(string Name, uint SurfaceFlags, uint ContentFlags, int Offset)
{
    public bool IsWater => (ContentFlags & 0x20) != 0;
}

/// <summary>The header and optional entity text of a WaW map_ents body.</summary>
public readonly record struct WaWMapEntities(int HeaderOffset, int TextOffset, int TextLength)
{
    public static bool TryReadProperty(ReadOnlySpan<char> line, out string key, out string value)
    {
        key = value = "";
        if (line.Length < 5 || line[0] != '"' || line[^1] != '"') return false;
        int keyLength = line[1..].IndexOf('"');
        if (keyLength < 1) return false;
        var field = line[(keyLength + 2)..].TrimStart();
        if (field.Length < 2 || field[0] != '"' || field[1..^1].Contains('"')) return false;
        key = line.Slice(1, keyLength).ToString();
        value = field[1..^1].ToString();
        return true;
    }

    public static bool TryReadVector(string? value, out Vector3 vector)
    {
        vector = default;
        if (value == null) return false;
        string[] fields = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 3 || !Coordinate(fields[0], out float x) ||
            !Coordinate(fields[1], out float y) || !Coordinate(fields[2], out float z)) return false;
        vector = new(x, y, z);
        return true;

        static bool Coordinate(string text, out float coordinate) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out coordinate) && float.IsFinite(coordinate);
    }

    /// <summary>Bind inline brush models (*N) to their authored transforms. Model zero is the static world.</summary>
    public static Dictionary<int, Matrix4x4> BrushTransforms(IEnumerable<IReadOnlyDictionary<string, string>> entities)
    {
        var transforms = new Dictionary<int, Matrix4x4>();
        var seen = new HashSet<int>();
        foreach (var fields in entities)
        {
            if (!fields.TryGetValue("model", out var model) || !model.StartsWith('*') ||
                !int.TryParse(model.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index <= 0)
                continue;
            // One set of local vertices cannot represent multiple instances.
            if (!seen.Add(index))
            {
                transforms.Remove(index);
                continue;
            }
            if (!TryReadVector(fields.GetValueOrDefault("origin"), out var origin)) continue;
            Vector3 angles = default;
            if (fields.TryGetValue("angles", out var value) && !TryReadVector(value, out angles)) continue;
            angles *= MathF.PI / 180;
            // WaW uses pitch, yaw, roll with Z up and X forward.
            var transform = Matrix4x4.CreateRotationX(angles.Z) * Matrix4x4.CreateRotationY(angles.X) *
                Matrix4x4.CreateRotationZ(angles.Y);
            transform.Translation = origin;
            transforms.Add(index, transform);
        }
        return transforms;
    }

    internal int? AliasBlockOffset { get; init; }
    public uint DeclaredLength { get; init; }
    public string? ReadText(ReadOnlySpan<byte> zone) => TextOffset >= 0 && TextLength == DeclaredLength &&
        WaWModel.Contains(zone, TextOffset, TextLength, 1)
        ? Encoding.Latin1.GetString(zone.Slice(TextOffset, TextLength).TrimEnd((byte)0)) : null;
}

public readonly record struct WaWCollisionInstance(ushort NextInSector, uint ModelPointer, Vector3 Origin,
    Vector3 InverseAxisX, Vector3 InverseAxisY, Vector3 InverseAxisZ, Vector3 Minimum, Vector3 Maximum)
{
    public int Offset { get; internal init; } = -1;
}

public readonly record struct WaWDynamicEntity(uint Type, Quaternion Rotation, Vector3 Origin, uint ModelPointer,
    ushort BrushModel, ushort PhysicsBrush, uint EffectPointer, uint PiecesPointer, uint PresetPointer,
    uint ConstraintIndices, int Health, Vector3 CenterOfMass, uint Flags, uint Contents, ushort TargetName);

public interface ICollisionMapPreview
{
    int TriangleCount { get; }
    int BrushCount { get; }
    uint StaticModelCount { get; }
    bool TryReadGeometry(ReadOnlySpan<byte> zone, out Vector3[] vertices, out ushort[] indices,
        out (Vector3 Minimum, Vector3 Maximum)[] brushes);
    WaWCollisionMaterial[] ReadMaterials(ReadOnlySpan<byte> zone);
    int[] ReadTriangleMaterialIndices(ReadOnlySpan<byte> zone);
}

/// <summary>Ranges for the previewable data in a verified WaW collision map.</summary>
public readonly record struct WaWCollisionMap(int VertexOffset, int VertexCount, int TriangleOffset,
    int TriangleCount, int BrushOffset, int BrushCount, uint StaticModelCount) : ICollisionMapPreview
{
    internal WaWInlineWalk? InlineWalk { get; init; }
    public bool SupportsWalking => Data != null || InlineWalk != null;
    internal WaWInlineBrushTables? InlineBrushes { get; init; }
    internal bool LittleEndian { get; init; }
    internal ushort Half(ReadOnlySpan<byte> bytes) => LittleEndian
        ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);
    internal uint Word(ReadOnlySpan<byte> bytes) => LittleEndian
        ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);

    internal int MaterialOffset { get; init; }
    internal uint BrushVertexPointer { get; init; }
    internal uint LeafBrushPointer { get; init; }
    internal uint PlanePointer { get; init; }
    internal uint SidePointer { get; init; }
    internal int MaterialCount { get; init; }
    internal int PartitionOffset { get; init; }
    internal int PartitionCount { get; init; }
    internal int TreeOffset { get; init; }
    internal int TreeCount { get; init; }
    public uint MapEntitiesPointer { get; internal init; }
    public WaWMapEntities? MapEntities { get; internal init; }
    public IReadOnlyList<WaWCollisionInstance> StaticModels { get; internal init; } = [];
    public IReadOnlyList<WaWDynamicEntity> DynamicEntities0 { get; internal init; } = [];
    public IReadOnlyList<WaWDynamicEntity> DynamicEntities1 { get; internal init; } = [];
    public WaWCollisionData? Data { get; internal init; }
    public uint Checksum { get; internal init; }

    public WaWCollisionMaterial[] ReadMaterials(ReadOnlySpan<byte> zone)
    {
        const int stride = 0x48;
        if (!InBounds(zone, MaterialOffset, MaterialCount, stride))
            return [];

        var materials = new WaWCollisionMaterial[MaterialCount];
        for (int i = 0; i < materials.Length; i++)
        {
            int offset = MaterialOffset + i * stride;
            ReadOnlySpan<byte> record = zone.Slice(offset, stride);
            ReadOnlySpan<byte> name = record[..64];
            int terminator = name.IndexOf((byte)0);
            materials[i] = new WaWCollisionMaterial(Encoding.Latin1.GetString(terminator < 0 ? name : name[..terminator]),
                Word(record[64..]), Word(record[68..]), offset);
        }
        return materials;
    }

    /// <summary>Returns each triangle's stored collision material index, or -1 when the assignment is unavailable.</summary>
    public int[] ReadTriangleMaterialIndices(ReadOnlySpan<byte> zone) =>
        ReadAssignments(zone, TriangleOffset, TriangleCount, TreeOffset, TreeCount, PartitionOffset,
            PartitionCount, 0x14, MaterialCount, LittleEndian);

    internal static int[] ReadAssignments(ReadOnlySpan<byte> zone, int triangleOffset, int triangleCount,
        int treeOffset, int treeCount, int partitionOffset, int partitionCount, int partitionStride,
        int materialCount, bool littleEndian)
    {
        const int leafStride = 0x20;
        if (!InBounds(zone, triangleOffset, triangleCount, 6) ||
            !InBounds(zone, treeOffset, treeCount, leafStride) || !InBounds(zone, partitionOffset, partitionCount, partitionStride))
            return [];

        ushort Half(ReadOnlySpan<byte> bytes) => littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);
        uint Word(ReadOnlySpan<byte> bytes) => littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);

        var assignments = new int[triangleCount];
        Array.Fill(assignments, -1);
        for (int i = 0; i < treeCount; i++)
        {
            ReadOnlySpan<byte> tree = zone[(treeOffset + i * leafStride)..];
            if (Half(tree[0x0E..]) != 0)
                continue; // Internal nodes hold a child range. Only leaves point to partitions.
            int material = Half(tree[0x0C..]);
            uint partition = Word(tree[0x1C..]);
            if (material >= materialCount || partition >= (uint)partitionCount)
                continue;

            ReadOnlySpan<byte> record = zone[(partitionOffset + (int)partition * partitionStride)..];
            uint first = Word(record[4..]);
            int count = record[0];
            if (first > (uint)assignments.Length || count > assignments.Length - (int)first)
                continue;
            int end = (int)first + count;
            for (int triangle = (int)first; triangle < end; triangle++)
            {
                int existing = assignments[triangle];
                assignments[triangle] = existing == -1 || existing == material ? material : -2;
            }
        }
        for (int i = 0; i < assignments.Length; i++)
            if (assignments[i] == -2)
                assignments[i] = -1;
        return assignments;
    }

    public (Vector3 Min, Vector3 Max)? ReadDryMeshBounds(ReadOnlySpan<byte> zone)
    {
        if (!TryReadGeometry(zone, out var vertices, out var indices, out _))
            return null;
        var materials = ReadMaterials(zone);
        int[] assignments = ReadTriangleMaterialIndices(zone);
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        for (int i = 0; i < indices.Length; i++)
        {
            int material = i / 3 < assignments.Length ? assignments[i / 3] : -1;
            if (((uint)material < (uint)materials.Length && materials[material].IsWater) || indices[i] >= vertices.Length)
                continue;
            Vector3 point = vertices[indices[i]];
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z))
                continue;
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }
        return float.IsFinite(min.X) ? (min, max) : null;
    }

    public bool TryReadGeometry(ReadOnlySpan<byte> zone, out Vector3[] vertices, out ushort[] indices,
        out (Vector3 Minimum, Vector3 Maximum)[] brushes)
    {
        vertices = [];
        indices = [];
        brushes = [];
        if (!InBounds(zone, VertexOffset, VertexCount, 12) || !InBounds(zone, TriangleOffset, TriangleCount, 6) ||
            !InBounds(zone, BrushOffset, BrushCount, 0x50))
            return false;

        vertices = new Vector3[VertexCount];
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = ReadVector(zone[(VertexOffset + i * 12)..]);

        indices = new ushort[TriangleCount * 3];
        for (int i = 0; i < indices.Length; i++)
            indices[i] = Half(zone[(TriangleOffset + i * 2)..]);

        brushes = new (Vector3, Vector3)[BrushCount];
        for (int i = 0; i < brushes.Length; i++)
        {
            int offset = BrushOffset + i * 0x50;
            brushes[i] = (ReadVector(zone[offset..]), ReadVector(zone[(offset + 0x10)..]));
        }
        return true;
    }

    private static bool InBounds(ReadOnlySpan<byte> zone, int offset, int count, int stride) =>
        count == 0 || (count > 0 && offset >= 0 && offset <= zone.Length && count <= (zone.Length - offset) / stride);

    internal WaWPlane ReadPlane(ReadOnlySpan<byte> row) => new(ReadVector(row),
        BitConverter.UInt32BitsToSingle(Word(row[12..])), row[16], row[17]);

    internal WaWBrushSide ReadSide(ReadOnlySpan<byte> row) => new(Word(row), Word(row[4..]),
        (short)Half(row[8..]), row[10]);

    internal Vector3 ReadVector(ReadOnlySpan<byte> record) => ReadVector(record, LittleEndian);
    internal static Vector3 ReadVector(ReadOnlySpan<byte> record, bool littleEndian) => littleEndian ? new(
        BinaryPrimitives.ReadSingleLittleEndian(record), BinaryPrimitives.ReadSingleLittleEndian(record[4..]),
        BinaryPrimitives.ReadSingleLittleEndian(record[8..])) : new(
        BinaryPrimitives.ReadSingleBigEndian(record), BinaryPrimitives.ReadSingleBigEndian(record[4..]),
        BinaryPrimitives.ReadSingleBigEndian(record[8..]));
}
