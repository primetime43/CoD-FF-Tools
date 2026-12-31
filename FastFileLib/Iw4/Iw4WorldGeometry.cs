using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib.Iw4;

/// <summary>Read-only draw metadata without the full world and material dependency graph.</summary>
public sealed class Iw4WorldGeometry
{
    private readonly record struct Batch(int Base, int First, int Count, int Index, int Triangles, string Material,
        bool Sky, uint LayerOffset, byte LightmapIndex, byte Probe, Iw4SurfaceMaterial? Color);
    private readonly record struct Prop(int? Model, Matrix4x4? Transform, bool Inferred, byte Probe);
    private readonly WaWWorldLightGrid? _grid;
    private readonly Batch[] _batches;
    private readonly Prop[] _props, _dynamic, _collision;
    public int NamePointer { get; }
    public string? Name { get; }
    public Iw4StreamTexture? Sky { get; }
    public int CollisionCount => _collision.Length;
    public int DynamicCount => _dynamic.Length;
    private readonly int _vertices, _indices, _layerOffset, _layerSize;
    public bool HasLightGrid => _grid.HasValue;
    public IReadOnlyList<WaWReflectionProbe> ReflectionProbes { get; }
    public IReadOnlyList<WaWWorldLightmap> Atlases { get; }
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
        NamePointer = world.Name.Raw;
        Name = world.BaseName.Result ?? world.Name.Result;
        if (world.Skies is [var skyRecord] && skyRecord.Image.Result?.StreamTexture is { IsCube: true } cube)
            Sky = cube;
        _vertices = world.VertexOffset;
        _indices = world.IndexOffset;
        _layerOffset = world.LayerOffset;
        _layerSize = world.LayerBytes;
        var images = world.LightmapImages;
        Atlases = Enumerable.Range(0, images.Length / 2).Select(i =>
            new WaWWorldLightmap(images[2 * i].Result?.Preview, images[2 * i + 1].Result?.Preview)).ToArray();
        VertexCount = world.VertexCount;
        Lightmaps = world.LightmapCount;
        Probes = world.ReflectionProbeCount;
        _grid = world.LightGrid;
        ReflectionProbes = world.ProbeImages.Length == world.ProbeOrigins.Length
            ? world.ProbeImages.Select((p, i) => new WaWReflectionProbe(world.ProbeOrigins[i], (uint)p.Raw,
                p.Result?.Preview is { IsCubemap: true } cube ? cube : null)).ToArray()
            : [];
        var sky = world.Skies.SelectMany(s => s.SurfaceIndices)
            .Where(i => i < world.SurfaceOrder.Length).Select(i => (int)world.SurfaceOrder[i]).ToHashSet();
        var colors = new Dictionary<int, Iw4SurfaceMaterial>();
        _batches = world.Surfaces.Select((s, i) =>
        {
            var material = s.Material.Result ?? (s.InferredMaterialIndex is int slot ? world.Materials[slot].Result : null);
            string name = material?.GetDisplayName ?? "";
            if (string.IsNullOrEmpty(name)) name = $"Material 0x{s.Material.Raw:X8}";
            if (s.InferredMaterialIndex.HasValue) name += " (inferred)";
            Iw4SurfaceMaterial? color = null;
            if (material != null && !colors.TryGetValue(material.Offset, out color))
                colors[material.Offset] = color = Iw4SurfaceMaterial.FromMaterial(s.Material.Raw, material);
            return new Batch(s.BaseVertex, s.FirstVertex, s.VertexCount, s.FirstIndex, s.TriangleCount, name,
                sky.Contains(i), s.LayerOffset, s.LightmapIndex, s.ReflectionProbeIndex, color);
        }).ToArray();
        _dynamic = world.DynamicEntities.Select(e => new Prop(e.ModelOffset ?? e.InferredModelOffset,
            e.Transform, e.InferredModelOffset.HasValue, 0)).ToArray();
        _props = world.Placements.Select(p =>
        {
            var model = p.Model.Result ?? (p.InferredModelIndex is int slot ? world.Placements[slot].Model.Result : null);
            return new Prop(model?.Offset, p.Transform, p.InferredModelIndex.HasValue, p.ReflectionProbeIndex);
        }).ToArray();
        _collision = world.Placements.Select((p, index) => (p, index))
            .Where(pair => pair.p.Collider.HasValue)
            .Select(pair => _props[pair.index] with
            {
                Transform = pair.p.Collider?.Transform,
                Inferred = _props[pair.index].Inferred || pair.p.Model.Kind == PointerKind.Inline
            }).ToArray();
    }

    public Iw4WorldMesh ReadMesh(ReadOnlySpan<byte> zone, string? material = null,
        IReadOnlyDictionary<int, Iw4ModelGeometry>? models = null, bool propsOnly = false, int probe = -1,
        bool dynamicEntities = false, bool collisionLod = false, bool completeScene = false, bool highDetail = false)
    {
        if (completeScene && (collisionLod || dynamicEntities || propsOnly || models == null))
            throw new ArgumentException("The complete scene requires the world and its model collection.");
        if (collisionLod && dynamicEntities) throw new ArgumentException("Dynamic entities have no static collision placement.");
        if (probe < -1 || probe >= Probes || dynamicEntities && probe >= 0) throw new ArgumentOutOfRangeException(nameof(probe));
        var positions = new List<Vector3>();
        var indices = new List<int>();
        var ranges = new List<Iw4WorldLayerRange>();
        var colors = new List<Iw4UvRange>();
        Vector2[] uv = [], lightUv = [];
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
            uv = new Vector2[VertexCount];
            if (Atlases.Count > 0) lightUv = new Vector2[VertexCount];
            var groups = Ps3WorldVertexLayers.Read(zone, _layerOffset, _layerSize,
                _batches.Select(b => ((uint)b.Base, b.LayerOffset, (ulong)b.First + (uint)b.Count)),
                uv, lightUv, []);
            foreach (var batch in _batches)
            {
                if (probe >= 0 && batch.Probe != probe) continue;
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
                if (batch.Triangles > 0 && groups.Contains(((uint)batch.Base, batch.LayerOffset)))
                {
                    int atlas = lightUv.Length == 0 ? -1 : Ps3WorldVertexLayers.LightmapIndex(
                        batch.LightmapIndex, Atlases.Count, lightUv.AsSpan(batch.Base + batch.First, batch.Count));
                    int firstTriangle = indices.Count / 3 - batch.Triangles;
                    ranges.Add(new(firstTriangle, batch.Triangles, atlas));
                    colors.Add(new(firstTriangle, batch.Triangles, batch.Color, batch.Color?.InferredColorMap == true));
                }
                surfaces++;
            }
        }

        int firstPropTriangle = indices.Count / 3, litProps = 0;
        int dynamicDrawn = 0;
        var propUv = new List<Vector2>();
        var lighting = new List<int>();
        if (models != null)
        {
            var sampler = _grid is { } grid ? new WaWLightGridSampler(zone, grid) : default;
            var cache = new Dictionary<int, Iw4Mesh>();
            var placements = dynamicEntities ? _dynamic : collisionLod ? _collision : _props;
            // Dynamic entities have no probe assignment. Keep them out of probe-specific selections.
            int appended = completeScene && probe < 0 ? _dynamic.Length : 0;
            for (int iProp = 0; iProp < placements.Length + appended; iProp++)
            {
                bool dynamicProp = dynamicEntities || iProp >= placements.Length;
                var prop = iProp < placements.Length ? placements[iProp] : _dynamic[iProp - placements.Length];
                if (probe >= 0 && prop.Probe != probe) continue;
                if (prop.Transform is not { } transform || prop.Model is not int offset ||
                    !models.TryGetValue(offset, out var model)) continue;
                if (!cache.TryGetValue(offset, out var mesh))
                {
                    var lod = collisionLod ? model.Lods.ElementAtOrDefault(model.CollisionLod ?? -1)
                        : highDetail ? model.Lods.FirstOrDefault(l => l.SurfaceCount > 0 && l.AvailableSurfaces == l.SurfaceCount)
                            ?? model.Lods.FirstOrDefault(l => l.AvailableSurfaces > 0)
                        : model.Lods.LastOrDefault(l => l.AvailableSurfaces > 0);
                    if (lod == null || collisionLod && (lod.AvailableSurfaces != lod.SurfaceCount ||
                        lod.PreviewSurfaces.Length != lod.SurfaceCount)) continue;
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
                int start = indices.Count;
                propUv.AddRange(mesh.TextureCoordinates);
                foreach (var range in mesh.UvRanges)
                    colors.Add(range with { FirstTriangle = start / 3 + range.FirstTriangle });
                foreach (int index in mesh.Indices) indices.Add(first + index);
                if (sampler.IsAvailable)
                {
                    bool sampled = sampler.TrySample(transform.Translation, out var light);
                    if (sampled) litProps++;
                    for (int i = start; i < indices.Count; i += 3)
                    {
                        var a = positions[indices[i]];
                        var b = positions[indices[i + 1]];
                        var c = positions[indices[i + 2]];
                        lighting.Add(sampled ? light.Shade(Vector3.Cross(b - a, c - a)) : 0);
                    }
                }
                if (dynamicProp) dynamicDrawn++;
                drawn++;
                if (prop.Inferred || mesh.InferredSurfaces > 0) inferred++;
            }
        }
        if (propUv.Count > 0)
        {
            int first = uv.Length;
            Array.Resize(ref uv, first + propUv.Count);
            propUv.CopyTo(uv, first);
        }
        return new(positions.ToArray(), indices.ToArray(), surfaces, drawn, inferred)
        {
            DynamicProps = dynamicDrawn,
            FirstPropTriangle = firstPropTriangle,
            GridLitProps = litProps,
            PropLighting = litProps > 0 ? lighting.ToArray() : [],
            ColorRanges = colors.ToArray(), TextureCoordinates = uv,
            LightmapCoordinates = lightUv,
            LayerRanges = ranges.ToArray()
        };
    }
}

public readonly record struct Iw4WorldLayerRange(int FirstTriangle, int TriangleCount, int LightmapIndex);

public sealed record Iw4WorldMesh(Vector3[] Positions, int[] Indices, int Surfaces, int Props, int InferredProps)
{
    public int DynamicProps { get; init; }
    public int FirstPropTriangle { get; init; }
    public int GridLitProps { get; init; }
    public int[] PropLighting { get; init; } = [];
    public Iw4UvRange[] ColorRanges { get; init; } = [];
    // Props share the base UV stream. Only world vertices have lightmap coordinates.
    public Vector2[] TextureCoordinates { get; init; } = [];
    public Vector2[] LightmapCoordinates { get; init; } = [];
    public Iw4WorldLayerRange[] LayerRanges { get; init; } = [];
}
