using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib.Iw4;

/// <summary>Read-only draw metadata without the full world and material dependency graph.</summary>
public sealed class Iw4WorldGeometry
{
    private readonly record struct Batch(int Base, int First, int Count, int Index, int Triangles, string Material, bool Sky);
    private readonly record struct Prop(int? Model, Matrix4x4? Transform, bool Inferred);
    private readonly Batch[] _batches;
    private readonly Prop[] _props;
    private readonly int _vertices, _indices;
    public int VertexCount { get; }
    public int SurfaceCount => _batches.Length;
    public int PlacementCount => _props.Length;
    public IEnumerable<Vector3> PlacementOrigins => _props.Where(p => p.Transform.HasValue)
        .Select(p => p.Transform.GetValueOrDefault().Translation);
    public int Lightmaps { get; }
    public int Probes { get; }
    public IEnumerable<string> Materials => _batches.Select(b => b.Material).Distinct().Order();

    public Iw4WorldGeometry(GfxWorldHeader world)
    {
        _vertices = world.VertexOffset;
        _indices = world.IndexOffset;
        VertexCount = world.VertexCount;
        Lightmaps = world.LightmapCount;
        Probes = world.ReflectionProbeCount;
        var sky = world.Skies.SelectMany(s => s.SurfaceIndices)
            .Where(i => i < world.SurfaceOrder.Length).Select(i => (int)world.SurfaceOrder[i]).ToHashSet();
        _batches = world.Surfaces.Select((s, i) =>
        {
            var material = s.Material.Result ?? (s.InferredMaterialIndex is int slot ? world.Materials[slot].Result : null);
            string name = material?.GetDisplayName ?? "";
            if (string.IsNullOrEmpty(name)) name = $"Material 0x{s.Material.Raw:X8}";
            if (s.InferredMaterialIndex.HasValue) name += " (inferred)";
            return new Batch(s.BaseVertex, s.FirstVertex, s.VertexCount, s.FirstIndex, s.TriangleCount, name, sky.Contains(i));
        }).ToArray();
        _props = world.Placements.Select(p =>
        {
            var model = p.Model.Result ?? (p.InferredModelIndex is int slot ? world.Placements[slot].Model.Result : null);
            return new Prop(model?.Offset, p.Transform, p.InferredModelIndex.HasValue);
        }).ToArray();
    }

    public Iw4WorldMesh ReadMesh(ReadOnlySpan<byte> zone, string? material = null,
        IReadOnlyDictionary<int, Iw4ModelGeometry>? models = null, bool propsOnly = false)
    {
        var positions = new List<Vector3>();
        var indices = new List<int>();
        int surfaces = 0, drawn = 0, inferred = 0;
        if (!propsOnly)
        {
            if (_vertices < 0 || _indices < 0 || _vertices + 16L * VertexCount > zone.Length)
                throw new InvalidDataException("Missing or truncated world geometry.");
            for (int i = 0; i < VertexCount; i++)
            {
                var v = WaWGraphicsWorld.ReadVector(zone[(_vertices + 16 * i)..]);
                if (!float.IsFinite(v.LengthSquared()))
                    throw new InvalidDataException($"Invalid world vertex {i}.");
                positions.Add(v);
            }
            foreach (var batch in _batches)
            {
                if (material == null ? batch.Sky : batch.Material != material) continue;
                int count = batch.Triangles * 3;
                if (indices.Count + count > 12_000_000)
                    throw new InvalidDataException("Too many world triangles. Select an individual material.");
                long start = _indices + 2L * batch.Index;
                if (start + 2L * count > zone.Length)
                    throw new InvalidDataException("Truncated world index data.");
                for (int i = 0; i < count; i++)
                {
                    int at = (int)start + 2 * i;
                    int index = BinaryPrimitives.ReadUInt16BigEndian(zone[at..]);
                    // Indices already include the first vertex within the group.
                    if (index < batch.First || index >= batch.First + batch.Count || batch.Base + index >= VertexCount)
                        throw new InvalidDataException($"World index outside its surface at 0x{at:X}.");
                    indices.Add(batch.Base + index);
                }
                surfaces++;
            }
        }

        if (models != null)
        {
            var cache = new Dictionary<int, Iw4Mesh>();
            foreach (var prop in _props)
            {
                if (prop.Transform is not { } transform || prop.Model is not int offset ||
                    !models.TryGetValue(offset, out var model)) continue;
                if (!cache.TryGetValue(offset, out var mesh))
                {
                    var lod = model.Lods.LastOrDefault(l => l.AvailableSurfaces > 0);
                    if (lod == null) continue;
                    cache.Add(offset, mesh = lod.ReadMesh(zone));
                }
                // Repeated instances can expand a small zone into an impractically large software preview.
                if (positions.Count + (long)mesh.Positions.Length > 4_000_000 ||
                    indices.Count + (long)mesh.Indices.Length > 12_000_000)
                    throw new InvalidDataException("Too many prop triangles for this preview. Select world geometry only.");
                int first = positions.Count;
                foreach (var point in mesh.Positions)
                {
                    var transformed = Vector3.Transform(point, transform);
                    if (!float.IsFinite(transformed.LengthSquared()))
                        throw new InvalidDataException($"Invalid prop transform for model 0x{offset:X}.");
                    positions.Add(transformed);
                }
                foreach (int index in mesh.Indices) indices.Add(first + index);
                drawn++;
                if (prop.Inferred || mesh.InferredSurfaces > 0) inferred++;
            }
        }
        return new(positions.ToArray(), indices.ToArray(), surfaces, drawn, inferred);
    }
}

public sealed record Iw4WorldMesh(Vector3[] Positions, int[] Indices, int Surfaces, int Props, int InferredProps);
