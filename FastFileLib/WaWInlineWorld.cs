using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

// Brush zero is in world space. Other brushes need entity transforms before they can be drawn.
internal sealed record WaWInlineWorld(int First, int Count, WaWWiiDraw?[]? Draws)
{
    internal WaWWorldMesh? Read(WaWGraphicsWorld world, ReadOnlySpan<byte> zone, CancellationToken token)
    {
        var vertices = new List<Vector3>();
        var coordinates = new List<Vector2>();
        var indices = new List<int>();
        var textures = new List<WaWModelImage?>();
        int visible = 0, textured = 0;
        if (Draws == null && (!WaWModel.Contains(zone, world.PositionOffset, world.VertexCount, 44) ||
            !WaWModel.Contains(zone, world.IndexOffset, world.IndexCount, 2))) return null;
        var remap = Draws == null ? new int[world.VertexCount] : [];
        for (int i = First; i < First + Count; i++)
        {
            token.ThrowIfCancellationRequested();
            int start = vertices.Count, before = indices.Count;
            if (Draws != null)
            {
                if (Draws[i] is not { } draw || !draw.TryDecode(zone, out var points, out var faces, out var uv)) continue;
                vertices.AddRange(points);
                coordinates.AddRange(uv);
                foreach (ushort index in faces) indices.Add(start + index);
            }
            else
            {
                var surface = world.Surfaces[i];
                if (surface.TriangleCount == 0) continue;
                if (surface.TriangleCount * 3 > world.IndexCount - indices.Count) return null;
                for (int j = 0; j < surface.TriangleCount * 3; j++)
                {
                    int at = world.IndexOffset + ((int)surface.FirstIndex + j) * 2;
                    int index = BinaryPrimitives.ReadUInt16LittleEndian(zone[at..]);
                    if (index >= surface.VertexCount) return null;
                    index += (int)surface.VertexBase;
                    if (remap[index] != 0)
                    {
                        indices.Add(remap[index] - 1);
                        continue;
                    }
                    var v = zone[(world.PositionOffset + index * 44)..];
                    var point = new Vector3(Float(v), Float(v[4..]), Float(v[8..]));
                    var uv = new Vector2(Float(v[20..]), Float(v[24..]));
                    if (!float.IsFinite(point.LengthSquared()) || !float.IsFinite(uv.LengthSquared())) return null;
                    indices.Add(vertices.Count);
                    vertices.Add(point);
                    coordinates.Add(uv);
                    remap[index] = vertices.Count;
                }
            }
            var image = world.Surfaces[i].Material.ColorImage;
            if (image is { HasPixels: true }) textured++;
            for (int j = before; j < indices.Count; j += 3) textures.Add(image);
            visible++;
        }
        return indices.Count == 0 ? null : new(vertices.ToArray(), indices.ToArray(), coordinates.ToArray(),
            textures.ToArray(), visible, textured);

        static float Float(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadSingleLittleEndian(data);
    }
}
