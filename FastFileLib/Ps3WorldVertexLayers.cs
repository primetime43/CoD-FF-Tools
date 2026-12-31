using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

internal static class Ps3WorldVertexLayers
{
    internal static int LightmapIndex(int slot, int count, ReadOnlySpan<Vector2> coordinates)
    {
        if (slot == 0x1F || (uint)slot >= count) return -1;
        foreach (var uv in coordinates)
            if (!(uv.X is >= 0 and <= 1 && uv.Y is >= 0 and <= 1))
                return -1;
        return slot;
    }

    internal static HashSet<(uint VertexBase, uint LayerOffset)> Read(ReadOnlySpan<byte> zone,
        int layerOffset, int layerSize, IEnumerable<(uint VertexBase, uint LayerOffset, ulong End)> surfaces,
        Span<Vector2> coordinates, Span<Vector2> lightmapCoordinates, Span<byte> alpha,
        Dictionary<(uint, uint), (int Stride, int Count)>? strides = null)
    {
        var decoded = new HashSet<(uint, uint)>();
        if (!WaWModel.Contains(zone, layerOffset, layerSize, 1))
            return decoded;

        // Layer strides vary by vertex group. Always use the full surface table, including hidden draws.
        var groups = surfaces.GroupBy(s => (s.VertexBase, s.LayerOffset))
            .OrderBy(group => group.Key.VertexBase).ToArray();
        for (int i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            uint vertexStart = group.Key.VertexBase;
            uint layerStart = group.Key.LayerOffset;
            uint vertexEnd = i + 1 < groups.Length ? groups[i + 1].Key.VertexBase : (uint)coordinates.Length;
            uint layerEnd = i + 1 < groups.Length ? groups[i + 1].Key.LayerOffset : (uint)layerSize;
            if (vertexEnd <= vertexStart || vertexEnd > coordinates.Length || layerEnd <= layerStart || layerEnd > layerSize ||
                vertexEnd - vertexStart != group.Max(s => s.End))
                continue;
            uint count = vertexEnd - vertexStart;
            uint length = layerEnd - layerStart;
            uint stride = length / count;
            if (length % count != 0 || stride < 28 || (stride & 3) != 0)
                continue;

            bool valid = true;
            for (uint j = 0; j < count; j++)
            {
                var data = zone[(layerOffset + (int)(layerStart + stride * j) + 4)..];
                float u = BinaryPrimitives.ReadSingleBigEndian(data);
                float v = BinaryPrimitives.ReadSingleBigEndian(data[4..]);
                if (!float.IsFinite(u) || !float.IsFinite(v))
                {
                    valid = false;
                    break;
                }
                int index = (int)(vertexStart + j);
                if (!alpha.IsEmpty) alpha[index] = zone[layerOffset + (int)(layerStart + stride * j) + 3];
                coordinates[index] = new Vector2(u, v);
                if (!lightmapCoordinates.IsEmpty)
                    lightmapCoordinates[index] = new Vector2(BinaryPrimitives.ReadSingleBigEndian(data[8..]),
                        BinaryPrimitives.ReadSingleBigEndian(data[12..]));
            }
            if (valid)
            {
                decoded.Add(group.Key);
                if (strides != null) strides[group.Key] = ((int)stride, (int)count);
            }
        }
        return decoded;
    }
}
