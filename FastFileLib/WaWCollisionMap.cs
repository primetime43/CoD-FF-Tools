using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

/// <summary>Ranges for the previewable geometry in a verified PS3 WaW collision map.</summary>
public readonly record struct WaWCollisionMap(int VertexOffset, int VertexCount, int TriangleOffset,
    int TriangleCount, int BrushOffset, int BrushCount, uint StaticModelCount)
{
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
            indices[i] = BinaryPrimitives.ReadUInt16BigEndian(zone[(TriangleOffset + i * 2)..]);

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

    private static Vector3 ReadVector(ReadOnlySpan<byte> record) => new(
        BinaryPrimitives.ReadSingleBigEndian(record), BinaryPrimitives.ReadSingleBigEndian(record[4..]),
        BinaryPrimitives.ReadSingleBigEndian(record[8..]));
}
