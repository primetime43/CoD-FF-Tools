using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib.Iw4;

/// <summary>Preview metadata for standalone and nested models. Does not retain the material or image graph.</summary>
public sealed record Iw4ModelGeometry(int Offset, string Name, int Bones, int SurfaceCount, Iw4ModelLod[] Lods)
{
    internal static Iw4ModelGeometry FromModel(XModel model)
    {
        var lods = model.LodInfo.Take(model.NumLods).Select(lod =>
        {
            var group = lod.ModelSurfs?.Result;
            return new Iw4ModelLod(group?.Name ?? "", lod.NumSurfs, group?.Surfaces?.Result ?? []);
        }).ToArray();
        return new(model.Offset, model.Name, model.NumBones, model.NumSurfs, lods);
    }

    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name :
        Lods.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.Name))?.Name ?? $"XModel 0x{Offset:X}";
}

public sealed record Iw4ModelLod(string Name, int SurfaceCount, XSurface[] Surfaces)
{
    public int AvailableSurfaces => Surfaces.Count(s => s.HasGeometry);

    public Iw4Mesh ReadMesh(ReadOnlySpan<byte> zone, int surfaceIndex = -1)
    {
        if (surfaceIndex < -1 || surfaceIndex >= Surfaces.Length)
            throw new ArgumentOutOfRangeException(nameof(surfaceIndex));
        var selected = surfaceIndex < 0 ? Surfaces : Surfaces[surfaceIndex..(surfaceIndex + 1)];
        var positions = new List<Vector3>();
        var indices = new List<int>();
        int decoded = 0;
        foreach (var surface in selected)
        {
            if (!surface.HasGeometry) continue;
            int start = positions.Count;
            var vertices = Buffer(zone, surface.VertexOffset, surface.VertexCount * 16);
            var triangles = Buffer(zone, surface.IndexOffset, surface.TriangleCount * 6);
            for (int i = 0; i < vertices.Length; i += 16)
            {
                var v = new Vector3(BinaryPrimitives.ReadSingleBigEndian(vertices[i..]),
                    BinaryPrimitives.ReadSingleBigEndian(vertices[(i + 4)..]),
                    BinaryPrimitives.ReadSingleBigEndian(vertices[(i + 8)..]));
                if (!float.IsFinite(v.LengthSquared()))
                    throw new InvalidDataException($"Invalid model position at 0x{surface.VertexOffset + i:X}.");
                positions.Add(v);
            }
            for (int i = 0; i < triangles.Length; i += 2)
            {
                int index = BinaryPrimitives.ReadUInt16BigEndian(triangles[i..]);
                if (index >= surface.VertexCount)
                    throw new InvalidDataException($"Invalid model index at 0x{surface.IndexOffset + i:X}.");
                indices.Add(start + index);
            }
            decoded++;
        }
        return new(positions.ToArray(), indices.ToArray(), decoded);
    }

    private static ReadOnlySpan<byte> Buffer(ReadOnlySpan<byte> zone, int offset, int length)
    {
        if (offset < 0 || offset > zone.Length - length)
            throw new InvalidDataException($"Model buffer at 0x{offset:X} exceeds the zone.");
        return zone.Slice(offset, length);
    }
}

public sealed record Iw4Mesh(Vector3[] Positions, int[] Indices, int DecodedSurfaces);
