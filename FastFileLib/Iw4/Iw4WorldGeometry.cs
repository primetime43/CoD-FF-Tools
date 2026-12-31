using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib.Iw4;

/// <summary>Read-only draw metadata without the full world and material dependency graph.</summary>
public sealed class Iw4WorldGeometry
{
    private readonly record struct Batch(int Base, int First, int Count, int Index, int Triangles, string Material,
        bool Sky, uint LayerOffset, byte LightmapIndex, byte Probe, Iw4SurfaceMaterial? Color, bool Caster);
    private readonly record struct Prop(int? Model, Matrix4x4? Transform, bool Inferred, byte Probe, bool Caster = false, bool Refined = false, int Index = -1);
    public IReadOnlyList<WorldGlassPane> Glass { get; }
    public WaWPrimaryLight? Sun { get; }
    public IReadOnlyList<WaWPrimaryLight> Lights { get; }
    public IReadOnlyList<WorldCell> Cells { get; }
    public IReadOnlyList<WorldBspNode> Bsp { get; }
    public IReadOnlyList<WorldPlane> Planes { get; }
    public WaWModelImage? EmbeddedSky { get; }
    private readonly WaWWorldLightGrid? _grid;
    private readonly Batch[] _batches;
    private readonly Prop[] _props, _dynamic, _collision;
    public GfxWorldHeader Header { get; }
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
        Header = world;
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
        Glass = ReadGlass(world.GlassWorld);
        Lights = world.Lights;
        Cells = world.Cells;
        Bsp = world.Bsp;
        Planes = world.Planes;
        if (world.Skies is [var localSky]) EmbeddedSky = localSky.Image.Result?.Preview;
        var sun = world.Lights.FirstOrDefault(l => l.Type == 1);
        if (sun.Direction.LengthSquared() is > 0.98f and < 1.02f && float.IsFinite(sun.Color.LengthSquared()))
            Sun = sun;
        var shadow = Sun.HasValue ? world.Shadows.ElementAtOrDefault(sun.Index) : null;
        var shadowSurfaces = shadow?.Surfaces.Select(s => (int)s).ToHashSet();
        var shadowModels = shadow?.Models.Select(s => (int)s).ToHashSet();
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
                sky.Contains(i), s.LayerOffset, s.LightmapIndex, s.ReflectionProbeIndex, color, shadowSurfaces?.Contains(i) == true);
        }).ToArray();
        _dynamic = world.DynamicEntities.Select(e => new Prop(e.ModelOffset ?? e.InferredModelOffset,
            e.Transform, e.InferredModelOffset.HasValue, 0)).ToArray();
        _props = world.Placements.Select((p, index) =>
        {
            var model = p.Model.Result ?? (p.InferredModelIndex is int slot ? world.Placements[slot].Model.Result : null);
            // MatchStatic accepts only unique poses with matching model pointers and scale.
            var precise = p.Collider?.Transform;
            return new Prop(model?.Offset, precise ?? p.Transform, p.InferredModelIndex.HasValue, p.ReflectionProbeIndex,
                shadowModels?.Contains(index) == true, precise.HasValue, index);
        }).ToArray();
        _collision = world.Placements.Select((p, index) => (p, index))
            .Where(pair => pair.p.Collider.HasValue)
            .Select(pair => _props[pair.index] with
            {
                Transform = pair.p.Collider?.Transform,
                Inferred = _props[pair.index].Inferred || pair.p.Model.Kind == PointerKind.Inline
            }).ToArray();
    }

    public WaWWalkWorld ReadWalkWorld(byte[] zone, CollisionMap map, IReadOnlyDictionary<int, Iw4ModelGeometry> models,
        Func<WaWPlayerClip, WaWClipState>? current = null, IReadOnlyDictionary<int, WaWPropPose>? edits = null)
    {
        var walk = map.ReadWalkWorld(zone, current);
        var cache = new Dictionary<(int Model, int Surface), Iw4Mesh>();
        int remaining = MapPropLod.MaxIndices;
        foreach (var prop in _collision)
        {
            if (prop.Transform is not { } transform || prop.Model is not int offset ||
                !models.TryGetValue(offset, out var model) || model.CollisionLod is not int level) continue;
            var lod = model.Lods[level];
            if (lod.AvailableSurfaces != lod.SurfaceCount || lod.PreviewSurfaces.Length != model.CollisionContents.Length) continue;
            if (edits != null && edits.TryGetValue(prop.Index, out var pose))
                transform = Matrix4x4.CreateScale(pose.Scale) * pose.Rotation * Matrix4x4.CreateTranslation(pose.Position);
            var source = new WaWWalkSource(WaWWalkKind.XModel, prop.Index,
                Header.Placements[prop.Index].Collider!.Value.Offset, model.Name);
            bool added = false;
            for (int i = 0; i < model.CollisionContents.Length; i++)
            {
                uint contents = model.CollisionContents[i];
                if ((contents & WaWCollisionTriangle.PlayerMask) == 0) continue;
                if (!cache.TryGetValue((offset, i), out var mesh))
                    cache.Add((offset, i), mesh = lod.ReadMesh(zone, i));
                if ((remaining -= mesh.Indices.Length) < 0)
                    throw new InvalidDataException("Too many static collision triangles for Walk.");
                Vector3 Point(int j) => Vector3.Transform(mesh.Positions[mesh.Indices[j]], transform);
                for (int j = 0; j < mesh.Indices.Length; j += 3)
                    walk.AddTriangle(new(Point(j), Point(j + 1), Point(j + 2), contents), source);
                added |= mesh.Indices.Length != 0;
            }
            if (added) walk.DecodedPropCount++;
        }
        return walk;
    }

    private static WorldGlassPane[] ReadGlass(FxWorld? fx)
    {
        if (fx == null || fx.Pieces.Length == 0) return [];
        var materials = new Iw4SurfaceMaterial?[fx.Definitions.Length];
        var panes = new List<WorldGlassPane>();
        foreach (var piece in fx.Pieces)
        {
            var def = fx.Definitions[piece.Definition];
            if (!float.IsFinite(def.TextureAxes.LengthSquared())) continue;
            var source = fx.Definitions[def.InferredSource ?? piece.Definition];
            if (source.Material.Result is { } material)
                materials[piece.Definition] ??= Iw4SurfaceMaterial.FromMaterial(def.Material.Raw, material);
            panes.Add(new(piece, def.TextureAxes, def.HalfThickness, materials[piece.Definition],
                def.InferredSource.HasValue));
        }
        return panes.ToArray();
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
        var props = new List<WaWPropPlacement>();
        var ranges = new List<Iw4WorldLayerRange>();
        var colors = new List<Iw4UvRange>();
        Vector2[] uv = [], lightUv = [];
        var overlays = new List<Iw4WorldOverlay>();
        var strides = new Dictionary<(uint, uint), (int Stride, int Count)>();
        var layerCounts = new Dictionary<(int, uint), int>();
        int refined = 0, missingModels = 0, missingGeometry = 0, invalidTransforms = 0;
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
                uv, lightUv, [], strides);
            foreach (var batch in _batches)
            {
                if (probe >= 0 && batch.Probe != probe) continue;
                if (material == null ? batch.Sky : batch.Material != material) continue;
                int count = batch.Triangles * 3;
                if (indices.Count + count > MapPropLod.MaxIndices)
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
                    int extra = 0;
                    if (batch.Color?.Layers.Length > 0)
                    {
                        var key = (batch.Base, batch.LayerOffset);
                        if (!layerCounts.TryGetValue(key, out extra))
                        {
                            var (stride, countInGroup) = strides[((uint)batch.Base, batch.LayerOffset)];
                            extra = ReadOverlays(zone, _layerOffset + (int)batch.LayerOffset, stride, batch.Base,
                                countInGroup, VertexCount, overlays);
                            layerCounts.Add(key, extra);
                        }
                        while (extra > 0 && batch.Color.Layers[extra - 1] == null) extra--;
                    }
                    colors.Add(new(firstTriangle, batch.Triangles, batch.Color, batch.Color?.InferredColorMap == true)
                        { Probe = batch.Probe, CastsShadow = batch.Caster, ExtraLayers = extra });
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
            IEnumerable<(Prop Prop, Iw4ModelGeometry Model, bool Dynamic)> VisibleProps(bool report = false)
            {
                for (int i = 0; i < placements.Length + appended; i++)
                {
                    var prop = i < placements.Length ? placements[i] : _dynamic[i - placements.Length];
                    if (probe >= 0 && prop.Probe != probe) continue;
                    if (!prop.Transform.HasValue) { if (report) invalidTransforms++; continue; }
                    if (prop.Model is not int offset || !models.TryGetValue(offset, out var model))
                    {
                        if (report) missingModels++;
                        continue;
                    }
                    yield return (prop, model, dynamicEntities || i >= placements.Length);
                }
            }

            static int DisplayLevel(Iw4ModelGeometry model, int detail) =>
                MapPropLod.Select(model.Lods.Length, true,
                    i => (model.Lods[i].AvailableSurfaces, model.Lods[i].SurfaceCount), detail);

            int detail = collisionLod || highDetail ? 0 : MapPropLod.Automatic(level =>
            {
                long triangles = 0, vertices = 0;
                bool canReduce = false;
                foreach (var (_, model, _) in VisibleProps())
                {
                    canReduce |= level + 1 < model.Lods.Length;
                    int selected = DisplayLevel(model, level);
                    if (selected < 0) continue;
                    foreach (var surface in model.Lods[selected].PreviewSurfaces)
                    {
                        if (!surface.HasGeometry) continue;
                        triangles += surface.TriangleCount;
                        vertices += surface.VertexCount;
                    }
                }
                return (triangles, vertices, canReduce);
            });
            foreach (var (prop, model, dynamicProp) in VisibleProps(report: true))
            {
                var transform = prop.Transform!.Value;
                int offset = prop.Model!.Value;
                if (!cache.TryGetValue(offset, out var mesh))
                {
                    int level = collisionLod ? model.CollisionLod ?? -1 : DisplayLevel(model, detail);
                    var lod = model.Lods.ElementAtOrDefault(level);
                    if (lod == null || collisionLod && (lod.AvailableSurfaces != lod.SurfaceCount ||
                        lod.PreviewSurfaces.Length != lod.SurfaceCount))
                    {
                        missingGeometry++;
                        continue;
                    }
                    cache.Add(offset, mesh = lod.ReadMesh(zone));
                }
                // Repeated instances can expand a small zone into an impractically large software preview.
                if (positions.Count + (long)mesh.Positions.Length > MapPropLod.MaxVertices ||
                    indices.Count + (long)mesh.Indices.Length > MapPropLod.MaxIndices)
                    throw new InvalidDataException("Too many prop triangles for this preview. Select world geometry only.");
                if (prop.Refined && !collisionLod) refined++;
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
                    colors.Add(range with { FirstTriangle = start / 3 + range.FirstTriangle,
                        Probe = dynamicProp ? -1 : prop.Probe, CastsShadow = prop.Caster });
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
                if (!dynamicProp)
                    props.Add(new(model.Name, transform.Translation, start / 3 - firstPropTriangle, mesh.Indices.Length / 3)
                        { ModelIndex = prop.Index });
                if (dynamicProp) dynamicDrawn++;
                drawn++;
                if (prop.Inferred || mesh.InferredSurfaces > 0) inferred++;
            }
        }
        int panes = 0;
        // The FX Map stores initial glass separately. It has no world material/probe assignment.
        if (completeScene && material == null && probe < 0)
        {
            foreach (var pane in Glass)
            {
                if (positions.Count > MapPropLod.MaxVertices - 4 || indices.Count > MapPropLod.MaxIndices - 6)
                    throw new InvalidDataException("Too many glass pieces for this preview.");
                int first = positions.Count;
                var piece = pane.Piece;
                var axes = pane.TextureAxes;
                foreach (var point in piece.Outline)
                {
                    positions.Add(piece.Origin + Vector3.Transform(new Vector3(point, 0), piece.Rotation));
                    propUv.Add(piece.TextureOrigin + new Vector2(axes.X * point.X + axes.Y * point.Y,
                        axes.Z * point.X + axes.W * point.Y));
                }
                colors.Add(new(indices.Count / 3, 2, pane.Material, pane.InferredMaterial)
                    { Probe = -1, GlassPane = true });
                indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
                if (litProps > 0) { lighting.Add(0); lighting.Add(0); }
                panes++;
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
            GlassPanes = panes, DynamicProps = dynamicDrawn, RefinedTransforms = refined, MissingModels = missingModels,
            MissingGeometry = missingGeometry, InvalidTransforms = invalidTransforms, Overlays = overlays.ToArray(),
            Placements = props, FirstPropTriangle = firstPropTriangle,
            GridLitProps = litProps,
            PropLighting = litProps > 0 ? lighting.ToArray() : [],
            ColorRanges = colors.ToArray(), TextureCoordinates = uv,
            LightmapCoordinates = lightUv,
            LayerRanges = ranges.ToArray()
        };
    }

    private static int ReadOverlays(ReadOnlySpan<byte> zone, int start, int stride, int first, int count,
        int vertices, List<Iw4WorldOverlay> overlays)
    {
        // Extra UV pairs precede the optional packed tangent words. Only use full, finite pairs.
        int levels = Math.Min(4, (stride - 28) / 8);
        for (int layer = 0; layer < levels; layer++)
        {
            while (overlays.Count <= layer) overlays.Add(new(new Vector2[vertices], new byte[vertices]));
            var overlay = overlays[layer];
            for (int i = 0; i < count; i++)
            {
                var row = zone.Slice(start + i * stride, stride);
                int offset = 28 + 8 * layer;
                var uv = new Vector2(BinaryPrimitives.ReadSingleBigEndian(row[offset..]),
                    BinaryPrimitives.ReadSingleBigEndian(row[(offset + 4)..]));
                if (!float.IsFinite(uv.LengthSquared())) return layer;
                overlay.Coordinates[first + i] = uv;
                overlay.Alpha[first + i] = row[(layer + 1) % 4];
            }
        }
        return levels;
    }
}

public sealed record WorldGlassPane(GlassPiece Piece, Vector4 TextureAxes, float HalfThickness,
    Iw4SurfaceMaterial? Material, bool InferredMaterial);

public sealed record Iw4WorldOverlay(Vector2[] Coordinates, byte[] Alpha);

public readonly record struct Iw4WorldLayerRange(int FirstTriangle, int TriangleCount, int LightmapIndex);

public sealed record Iw4WorldMesh(Vector3[] Positions, int[] Indices, int Surfaces, int Props, int InferredProps)
{
    public Iw4WorldOverlay[] Overlays { get; init; } = [];
    public int GlassPanes { get; init; }
    public int MissingModels { get; init; }
    public int MissingGeometry { get; init; }
    public int InvalidTransforms { get; init; }
    public int RefinedTransforms { get; init; }
    public int DynamicProps { get; init; }
    public IReadOnlyList<WaWPropPlacement> Placements { get; init; } = [];
    public int FirstPropTriangle { get; init; }
    public int GridLitProps { get; init; }
    public int[] PropLighting { get; init; } = [];
    public Iw4UvRange[] ColorRanges { get; init; } = [];
    // Props share the base UV stream. Only world vertices have lightmap coordinates.
    public Vector2[] TextureCoordinates { get; init; } = [];
    public Vector2[] LightmapCoordinates { get; init; } = [];
    public Iw4WorldLayerRange[] LayerRanges { get; init; } = [];
}
