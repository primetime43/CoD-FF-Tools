using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWWorldSurface(uint LayerOffset, uint VertexBase, uint FirstVertex, int VertexCount,
    uint FirstIndex, int TriangleCount, WaWModelMaterial Material)
{
    public int LightmapIndex { get; init; } = -1;
    public int ReflectionProbeIndex { get; init; }
}

public readonly record struct WaWReflectionProbe(Vector3 Origin, uint ImagePointer, WaWModelImage? Image);

public readonly record struct WaWWaterTriangle(int A, int B, int C, int Argb)
{
    public WaWMaterialDetails? Material { get; init; }
    public int ReflectionProbeIndex { get; init; }
}
public readonly record struct WaWMapMaterialRange(int FirstTriangle, int TriangleCount,
    WaWMaterialDetails Material, int ReflectionProbeIndex, int WorldSurface = -1);
public sealed record WaWWorldLayers(byte[] VertexAlpha, int[] BlendTriangles, WaWWaterTriangle[] Water);

public readonly record struct WaWWorldLightmap(WaWModelImage? Primary, WaWModelImage? Secondary)
{
    /// <summary>Combines the two stored RGB planes for a static lighting preview.</summary>
    public WaWModelTexture? DecodePreview(ReadOnlySpan<byte> zone)
    {
        if (Primary is not { Format: 0x81 } primary || Secondary is not { Format: 0x85 } secondary ||
            primary.Width != 2 * secondary.Width || primary.Height != secondary.Height || secondary.Height % 2 != 0 ||
            secondary.DecodeBaseMipPixels(zone) is not { } planes)
            return null;

        int width = secondary.Width;
        int height = secondary.Height / 2;
        var pixels = new int[width * height];
        for (int i = 0; i < pixels.Length; i++)
        {
            int first = planes[i];
            int second = planes[i + pixels.Length];
            int Channel(int shift) => Math.Min(255, (first >> shift & 255) + (second >> shift & 255));
            pixels[i] = unchecked((int)0xFF000000) | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
        }
        return new WaWModelTexture(width, height, pixels);
    }
}

public readonly record struct WaWWiiSurfaceCoverage(int StaticDraws, int LocalDraws, int GroupedWithoutDraw, int Unresolved);

public sealed record WaWWorldSurfaceGroup(string Name, uint ByteCount, int SurfaceCount, IReadOnlyList<ushort> SurfaceIndices);

public readonly record struct WaWWorldModel(int InstanceOffset, WaWModel? Model)
{
    internal Platform? InlinePlatform { get; init; }
    internal int RecordSize => InlinePlatform switch { Platform.PC => 92, Platform.Wii => 64, _ => 60 };
    internal int PointerOffset => InstanceOffset + (InlinePlatform == null ? 32 : 56);
    internal int TransformOffset => InstanceOffset + (InlinePlatform == Platform.Wii ? 0 : 4);
    public int BoundsOffset { get; init; } = -1;
    public byte ReflectionProbeIndex { get; init; }

    public bool TryReadTransform(ReadOnlySpan<byte> zone, out Matrix4x4 transform) =>
        TryReadTransform(zone, out transform, out _);

    public bool TryReadPose(ReadOnlySpan<byte> zone, out Vector3 angles, out float scale)
    {
        angles = default;
        if (!TryReadTransform(zone, out var matrix, out scale)) return false;

        angles = WaWPropPose.ReadAngles(matrix);
        return true;
    }

    internal bool TryReadTransform(ReadOnlySpan<byte> zone, out Matrix4x4 transform, out float scale)
    {
        transform = default;
        scale = 0;
        if (!WaWModel.Contains(zone, InstanceOffset, 1, RecordSize))
            return false;

        var record = zone[InstanceOffset..];
        bool pc = InlinePlatform == Platform.PC;
        bool wii = InlinePlatform == Platform.Wii;
        Vector3 origin = Vector(record[(wii ? 36 : 4)..], pc);
        scale = pc ? BinaryPrimitives.ReadSingleLittleEndian(record[52..]) :
            BinaryPrimitives.ReadSingleBigEndian(record[(wii ? 48 : 28)..]);
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y) || !float.IsFinite(origin.Z) ||
            !float.IsFinite(scale) || scale <= 0)
            return false;

        Vector3 x, y, z;
        if (pc || wii)
        {
            // PC stores the float basis after the origin. Wii stores it before the origin.
            var axes = record[(pc ? 16 : 0)..];
            x = Vector(axes, pc);
            y = Vector(axes[12..], pc);
            z = Vector(axes[24..], pc);
            // Wii has already applied the scale to every basis vector.
            if (wii)
            {
                x /= scale;
                y /= scale;
                z /= scale;
            }
            if (!Unit(x) || !Unit(y) || !Unit(z)) return false;
        }
        else
        {
            x = WaWGraphicsWorld.ReadPackedDirection(record[0x10..]);
            y = WaWGraphicsWorld.ReadPackedDirection(record[0x14..]);
            z = WaWGraphicsWorld.ReadPackedDirection(record[0x18..]);
        }
        if (Vector3.Dot(Vector3.Cross(x, y), z) < 0.98f)
            return false;

        transform = new Matrix4x4(
            x.X * scale, x.Y * scale, x.Z * scale, 0,
            y.X * scale, y.Y * scale, y.Z * scale, 0,
            z.X * scale, z.Y * scale, z.Z * scale, 0,
            origin.X, origin.Y, origin.Z, 1);
        return true;

        static bool Unit(Vector3 axis) => MathF.Abs(axis.LengthSquared() - 1f) < 0.01f;
        static Vector3 Vector(ReadOnlySpan<byte> bytes, bool pc) => pc
            ? new(BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
                BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]))
            : WaWGraphicsWorld.ReadVector(bytes);
    }
}

public sealed class WaWGraphicsWorld
{
    internal static Vector3 ReadPackedDirection(ReadOnlySpan<byte> bytes)
    {
        int packed = BinaryPrimitives.ReadInt32BigEndian(bytes);
        return new Vector3((packed << 21 >> 21) / 1023f, (packed << 10 >> 21) / 1023f, (packed >> 22) / 511f);
    }

    private readonly WaWWorldLightGrid? _lightGrid;

    internal WaWGraphicsWorld(int positionOffset, int vertexCount, int layerOffset, int layerSize, int indexOffset,
        int indexCount, WaWWorldSurface[] surfaces, WaWWorldModel[] models, WaWWorldLightmap[] lightmaps, WaWWorldLightGrid? lightGrid)
    {
        PositionOffset = positionOffset;
        VertexCount = vertexCount;
        LayerOffset = layerOffset;
        LayerSize = layerSize;
        IndexOffset = indexOffset;
        IndexCount = indexCount;
        Surfaces = Array.AsReadOnly(surfaces);
        Models = Array.AsReadOnly(models);
        Lightmaps = Array.AsReadOnly(lightmaps);
        _lightGrid = lightGrid;
    }

    internal WaWInlineWorld? InlineGeometry { get; init; }
    internal (int First, int Stride) MaterialFields { get; init; }

    public int? MaterialSurfaceIndex(int field)
    {
        int offset = field - MaterialFields.First;
        int stride = MaterialFields.Stride;
        return stride > 0 && offset >= 0 && offset % stride == 0 && offset / stride < Surfaces.Count
            ? offset / stride : null;
    }
    public IReadOnlyList<WaWWorldSurfaceGroup> SurfaceGroups { get; internal init; } = [];
    /// <summary>Partition the Wii surface table by resolved draw records, before decoding triangles.</summary>
    public WaWWiiSurfaceCoverage? WiiSurfaceCoverage()
    {
        if (InlineGeometry is not { Draws: { } draws } geometry) return null;
        var grouped = new HashSet<int>();
        foreach (var group in SurfaceGroups)
            foreach (var id in group.SurfaceIndices)
                grouped.Add(id);
        int world = 0, local = 0, missing = 0, unresolved = 0;
        for (int i = 0; i < draws.Length; i++)
        {
            if (draws[i] == null)
            {
                if (grouped.Contains(i)) missing++;
                else unresolved++;
            }
            else if (i >= geometry.First && i - geometry.First < geometry.Count) world++;
            else local++;
        }
        return new(world, local, missing, unresolved);
    }

    public bool GeometryOnly => InlineGeometry != null;
    public bool HasGeometry => InlineGeometry?.Draws is { } draws
        ? draws.Any(draw => draw != null) : VertexCount > 0 && IndexCount > 0 && Surfaces.Count > 0;

    public int PositionOffset { get; }
    public WaWWorldData? Data { get; internal init; }
    public int VertexCount { get; }
    public int LayerOffset { get; }
    public int LayerSize { get; }
    public int IndexOffset { get; }
    public int IndexCount { get; }
    public IReadOnlyList<WaWWorldSurface> Surfaces { get; }
    public IReadOnlyList<WaWWorldModel> Models { get; }
    public IReadOnlyList<WaWWorldLightmap> Lightmaps { get; }
    public IReadOnlyList<WaWReflectionProbe> ReflectionProbes { get; internal init; } = [];
    public bool HasLightGrid => _lightGrid.HasValue;

    public WaWWorldMesh? ReadMesh(ReadOnlySpan<byte> zone) => ReadMesh(zone, CancellationToken.None);

    public WaWWorldMesh? ReadMesh(ReadOnlySpan<byte> zone, CancellationToken cancellationToken,
        IReadOnlyDictionary<int, Matrix4x4>? brushTransforms = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (InlineGeometry != null) return InlineGeometry.Read(this, zone, cancellationToken);
        if (VertexCount <= 0 || IndexCount <= 0 || !WaWModel.Contains(zone, PositionOffset, VertexCount, 16) ||
            !WaWModel.Contains(zone, IndexOffset, IndexCount, 2))
            return null;

        var positions = new Vector3[VertexCount];
        var coordinates = new Vector2[VertexCount];
        Vector2[] lightmapCoordinates = Lightmaps.Count == 0 ? [] : new Vector2[VertexCount];
        for (int i = 0; i < VertexCount; i++)
            positions[i] = ReadVector(zone[(PositionOffset + i * 16)..]);

        // Brush zero is already in world space. Other ranges are local to their *N entity.
        // Keep the original surface numbers for material and shadow lookups.
        bool[]? visible = null;
        if (Data?.Brushes is { Count: > 0 } brushes)
        {
            visible = new bool[Surfaces.Count];
            for (int i = 0; i < brushes.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var brush = brushes.Read(zone, i);
                if (!HasSurfaces(brush)) continue;
                if (i != 0)
                {
                    if (brushTransforms == null || !brushTransforms.TryGetValue(i, out var transform)) continue;
                    TransformBrush(zone, positions, brush, transform);
                }
                Array.Fill(visible, true, (int)brush.FirstSurface, (int)brush.SurfaceCount);
            }
        }

        var alpha = new byte[VertexCount];
        var blends = new List<int>();
        var water = new List<WaWWaterTriangle>();
        var shadowIndices = new List<int>();
        var layerGroups = ReadLayerGroups(zone, coordinates, lightmapCoordinates, alpha);
        var indices = new List<int>(IndexCount);
        var materials = new List<WaWModelImage?>(IndexCount / 3);
        var ranges = new List<WaWMapMaterialRange>();
        var missing = new List<WaWMissingTexture>();
        var lightmapIndices = new List<int>(Lightmaps.Count == 0 ? 0 : IndexCount / 3);
        int surfacesRead = 0, texturedSurfaces = 0;
        for (int surfaceIndex = 0; surfaceIndex < Surfaces.Count; surfaceIndex++)
        {
            var surface = Surfaces[surfaceIndex];
            cancellationToken.ThrowIfCancellationRequested();
            if (visible != null && !visible[surfaceIndex]) continue;
            int waterColor = 0;
            bool shadowOnly = string.Equals(surface.Material.Name, "w/shadowcaster", StringComparison.OrdinalIgnoreCase);
            if (surface.Material.Name?.StartsWith("wc/sky_", StringComparison.OrdinalIgnoreCase) == true)
                continue;
            if (surface.Material.Name is string waterName &&
                (waterName.StartsWith("wc/water_", StringComparison.OrdinalIgnoreCase) ||
                 waterName.StartsWith("w/water_", StringComparison.OrdinalIgnoreCase)))
            {
                waterColor = WaterPreviewColor(surface.Material.Details);
                if (waterColor == 0) continue;
            }
            uint first = surface.FirstVertex;
            uint count = (uint)surface.VertexCount;
            ulong groupEnd = (ulong)first + count;
            if (surface.TriangleCount == 0 || surface.VertexBase + (ulong)groupEnd > (uint)VertexCount ||
                surface.FirstIndex + 3UL * (uint)surface.TriangleCount > (uint)IndexCount)
                continue;

            bool hasLayers = layerGroups.Contains((surface.VertexBase, surface.LayerOffset));
            if (waterColor != 0 && !hasLayers) continue;
            bool blend = hasLayers && UsesLayerAlpha(surface.Material.Details);
            var texture = hasLayers ? surface.Material.ColorImage : null;
            int lightmapIndex = -1;
            if (hasLayers && surface.LightmapIndex != 0x1F && (uint)surface.LightmapIndex < Lightmaps.Count)
            {
                var surfaceUv = lightmapCoordinates.AsSpan((int)(surface.VertexBase + first), (int)count);
                lightmapIndex = surface.LightmapIndex;
                foreach (Vector2 uv in surfaceUv)
                    if (!(uv.X is >= 0 and <= 1 && uv.Y is >= 0 and <= 1))
                    {
                        lightmapIndex = -1;
                        break;
                    }
            }
            bool any = false;
            int firstTriangle = materials.Count;
            int offset = IndexOffset + (int)surface.FirstIndex * 2;
            for (int triangle = 0; triangle < surface.TriangleCount; triangle++, offset += 6)
            {
                ushort a = BinaryPrimitives.ReadUInt16BigEndian(zone[offset..]);
                ushort b = BinaryPrimitives.ReadUInt16BigEndian(zone[(offset + 2)..]);
                ushort c = BinaryPrimitives.ReadUInt16BigEndian(zone[(offset + 4)..]);
                if (a < first || b < first || c < first || a >= groupEnd || b >= groupEnd || c >= groupEnd)
                    continue;
                int vertexBase = (int)surface.VertexBase;
                if (shadowOnly)
                {
                    shadowIndices.Add(vertexBase + a);
                    shadowIndices.Add(vertexBase + b);
                    shadowIndices.Add(vertexBase + c);
                    continue;
                }
                if (waterColor != 0)
                {
                    water.Add(new(vertexBase + a, vertexBase + b, vertexBase + c, waterColor)
                    {
                        Material = surface.Material.Details, ReflectionProbeIndex = surface.ReflectionProbeIndex
                    });
                    continue;
                }
                if (blend) blends.Add(materials.Count);
                indices.Add(vertexBase + a);
                indices.Add(vertexBase + b);
                indices.Add(vertexBase + c);
                materials.Add(texture);
                if (Lightmaps.Count > 0)
                    lightmapIndices.Add(lightmapIndex);
                any = true;
            }
            if (any)
            {
                if (hasLayers && surface.Material.Details is { } details)
                    ranges.Add(new(firstTriangle, materials.Count - firstTriangle, details, surface.ReflectionProbeIndex, surfaceIndex));
                if (hasLayers && texture == null && ColorReference(surface.Material) is { } reference)
                    missing.Add(new(reference, firstTriangle, materials.Count - firstTriangle));
                surfacesRead++;
                if (texture?.FileOffset >= 0)
                    texturedSurfaces++;
            }
        }

        return indices.Count > 0
            ? new WaWWorldMesh(positions, indices.ToArray(), coordinates, materials.ToArray(), surfacesRead, texturedSurfaces)
            {
                LightmapCoordinates = lightmapCoordinates,
                LightmapIndices = lightmapIndices.ToArray(),
                ShadowIndices = shadowIndices.ToArray(),
                MaterialRanges = ranges,
                Layers = blends.Count == 0 && water.Count == 0 ? null : new(alpha, blends.ToArray(), water.ToArray()),
                MissingTextures = missing
            }
            : null;
    }

    private bool HasSurfaces(WaWWorldBrush brush) => brush.SurfaceCount > 0 &&
        (ulong)brush.FirstSurface + brush.SurfaceCount <= (uint)Surfaces.Count;

    private void TransformBrush(ReadOnlySpan<byte> zone, Vector3[] positions, WaWWorldBrush brush, Matrix4x4 transform)
    {
        for (int i = (int)brush.FirstSurface; i < brush.FirstSurface + brush.SurfaceCount; i++)
        {
            var surface = Surfaces[i];
            ulong start = (ulong)surface.VertexBase + surface.FirstVertex;
            if (start + (uint)surface.VertexCount > (uint)VertexCount) continue;
            // Always read the local position from the zone so edits and shared vertices never accumulate offsets.
            for (int v = (int)start; v < (int)start + surface.VertexCount; v++)
                positions[v] = Vector3.Transform(ReadVector(zone[(PositionOffset + v * 16)..]), transform);
        }
    }

    /// <summary>Refresh moved brush vertices without changing a scene being exported or rendered.</summary>
    public WaWMapScene UpdateBrushes(ReadOnlySpan<byte> zone, WaWMapScene scene,
        IReadOnlyDictionary<int, Matrix4x4> previous, IReadOnlyDictionary<int, Matrix4x4> current)
    {
        if (Data?.Brushes is not { Count: > 1 } brushes || scene.Positions.Length < VertexCount ||
            !WaWModel.Contains(zone, PositionOffset, VertexCount, 16)) return scene;
        Vector3[]? updated = null;
        foreach (var (index, transform) in current)
        {
            if (index <= 0 || index >= brushes.Count || !previous.TryGetValue(index, out var old) || old == transform)
                continue;
            var brush = brushes.Read(zone, index);
            if (!HasSurfaces(brush)) continue;
            updated ??= (Vector3[])scene.Positions.Clone();
            TransformBrush(zone, updated, brush, transform);
        }
        return updated == null ? scene : scene with { Positions = updated };
    }

    private static bool UsesLayerAlpha(WaWMaterialDetails? material)
    {
        if (material?.TechniqueSetName?.TrimStart(',') is not ("wc_l_sm_b0c0n0s0" or "w_l_sm_b0c0n0s0"))
            return false;
        return material.States.Entries.Any(state => state.Words?.ColorBlend is
            { Source: WaWBlendFactor.SourceAlpha, Destination: WaWBlendFactor.InverseSourceAlpha, Operation: WaWBlendOperation.Add });
    }

    // Static preview only. Dynamic water uses the reflected sky tint, since its
    // waterColor RGB can be a placeholder. Do not treat a normal map as diffuse.
    private static int WaterPreviewColor(WaWMaterialDetails? material)
    {
        if (material == null) return 0;
        var technique = material.TechniqueSetName?.TrimStart(',');
        if (technique is not ("wc_water_dynamic" or "wc_water" or "w_water")) return 0;
        var constants = material.Constants.Entries;
        var color = constants.FirstOrDefault(c => c.Name == "waterColor").Value;
        if (!(color.W is > 0 and <= 1)) return 0;
        if (technique == "wc_water_dynamic")
        {
            var sky = constants.FirstOrDefault(c => c.Name == "waterSkyColo");
            if (sky.Name == null) return 0;
            color = sky.Value with { W = color.W };
        }
        static int Byte(float value) => (int)MathF.Round(value * 255);
        return color is { X: >= 0 and <= 1, Y: >= 0 and <= 1, Z: >= 0 and <= 1 }
            ? Byte(color.W) << 24 | Byte(color.X) << 16 | Byte(color.Y) << 8 | Byte(color.Z)
            : 0;
    }

    public WaWWorldMesh ReadPlacedModels(ReadOnlySpan<byte> zone) => ReadPlacedModels(zone, CancellationToken.None);

    public WaWWorldMesh ReadPlacedModels(ReadOnlySpan<byte> zone, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var prototypes = new Dictionary<WaWModel, WaWWorldMesh>();
        int detail = SelectPropDetail(cancellationToken);
        // Size the mesh from valid instances before allocating the large vertex and triangle arrays.
        var instances = new List<(WaWWorldMesh Mesh, Matrix4x4 Transform, string? Name, byte Probe, int Index)>(Models.Count);
        int vertexCount = 0, indexCount = 0, surfaces = 0, texturedSurfaces = 0;
        for (int modelIndex = 0; modelIndex < Models.Count; modelIndex++)
        {
            var instance = Models[modelIndex];
            cancellationToken.ThrowIfCancellationRequested();
            if (instance.Model is not { } model || !instance.TryReadTransform(zone, out var transform))
                continue;

            if (!prototypes.TryGetValue(model, out var prototype))
            {
                prototype = ReadModelLod(zone, model, detail);
                prototypes.Add(model, prototype);
            }
            if (prototype.Indices.Length == 0)
                continue;

            instances.Add((prototype, transform, model.AssetName, instance.ReflectionProbeIndex, modelIndex));
            vertexCount = checked(vertexCount + prototype.Positions.Length);
            indexCount = checked(indexCount + prototype.Indices.Length);
            surfaces += prototype.SurfaceCount;
            texturedSurfaces += prototype.TexturedSurfaceCount;
        }

        var positions = new Vector3[vertexCount];
        var indices = new int[indexCount];
        var coordinates = new Vector2[vertexCount];
        var textures = new WaWModelImage?[indexCount / 3];
        var sampler = _lightGrid is { } grid ? new WaWLightGridSampler(zone, grid) : default;
        int[] triangleLights = sampler.IsAvailable ? new int[indexCount / 3] : [];
        int vertexStart = 0, indexStart = 0;
        var placements = new List<WaWPropPlacement>(instances.Count);
        var missing = new List<WaWMissingTexture>();
        var ranges = new List<WaWMapMaterialRange>();
        foreach (var (prototype, transform, name, probe, modelIndex) in instances)
        {
            cancellationToken.ThrowIfCancellationRequested();
            placements.Add(new(name, transform.Translation, indexStart / 3, prototype.Indices.Length / 3) { ModelIndex = modelIndex });
            foreach (var range in prototype.MaterialRanges)
                ranges.Add(range with { FirstTriangle = range.FirstTriangle + indexStart / 3, ReflectionProbeIndex = probe });
            foreach (var entry in prototype.MissingTextures)
                missing.Add(entry with { FirstTriangle = entry.FirstTriangle + indexStart / 3 });
            for (int i = 0; i < prototype.Positions.Length; i++)
                positions[vertexStart + i] = Vector3.Transform(prototype.Positions[i], transform);
            for (int i = 0; i < prototype.Indices.Length; i++)
                indices[indexStart + i] = vertexStart + prototype.Indices[i];
            prototype.Coordinates.CopyTo(coordinates, vertexStart);
            prototype.Textures.CopyTo(textures, indexStart / 3);
            if (sampler.IsAvailable && sampler.TrySample(transform.Translation, out var light))
            {
                for (int i = indexStart; i < indexStart + prototype.Indices.Length; i += 3)
                {
                    Vector3 a = positions[indices[i]];
                    Vector3 b = positions[indices[i + 1]];
                    Vector3 c = positions[indices[i + 2]];
                    triangleLights[i / 3] = light.Shade(Vector3.Cross(b - a, c - a));
                }
            }
            vertexStart += prototype.Positions.Length;
            indexStart += prototype.Indices.Length;
        }
        return new WaWWorldMesh(positions, indices, coordinates, textures, surfaces, texturedSurfaces, instances.Count)
        {
            BakedTriangleLighting = triangleLights,
            MaterialRanges = ranges,
            Placements = placements,
            MissingTextures = missing
        };
    }

    private static WaWModelLod PropLod(WaWModel model, int detail)
    {
        if (model.Lods.Count == 0)
            return model.InlinePlatform == Platform.Wii ? default : new(0, 0, 0, model.Surfaces.Count);
        int selected = Math.Min(detail, model.Lods.Count - 1);
        if (model.InlinePlatform != Platform.Wii) return model.Lods[selected];

        // Use the nearest complete Wii display LOD. Secondary position buffers
        // are useful for inspection but do not establish rendered geometry.
        int bestIndex = -1;
        for (int i = 0; i < model.Lods.Count; i++)
        {
            var lod = model.Lods[i];
            bool complete = lod.SurfaceCount > 0;
            for (int s = lod.FirstSurface; s < lod.FirstSurface + lod.SurfaceCount; s++)
            {
                var surface = model.Surfaces[s];
                if (!surface.HasMeshData || surface.DisplayListOffset == null) { complete = false; break; }
            }
            if (complete && (bestIndex < 0 || Math.Abs(i - selected) < Math.Abs(bestIndex - selected)))
                bestIndex = i;
        }
        return bestIndex < 0 ? default : model.Lods[bestIndex];
    }

    // The preview expands every placement. Count instances, including repeated props,
    // before allocating meshes and retain all placements even on unusually dense maps.
    private int SelectPropDetail(CancellationToken token)
    {
        const int triangleBudget = 300_000, vertexBudget = 450_000;
        for (int detail = 0; ; detail++)
        {
            long triangles = 0, vertices = 0;
            bool canReduce = false;
            foreach (var instance in Models)
            {
                token.ThrowIfCancellationRequested();
                if (instance.Model is not { } model) continue;
                canReduce |= detail + 1 < model.Lods.Count;
                var lod = PropLod(model, detail);
                for (int i = lod.FirstSurface; i < lod.FirstSurface + lod.SurfaceCount; i++)
                {
                    triangles += model.Surfaces[i].DisplayTriangleCount;
                    vertices += model.Surfaces[i].VertexCount;
                }
            }
            if (!canReduce || (triangles <= triangleBudget && vertices <= vertexBudget))
                return detail;
        }
    }

    private static WaWWorldMesh ReadModelLod(ReadOnlySpan<byte> zone, WaWModel model, int detail)
    {
        var lod = PropLod(model, detail);
        var positions = new List<Vector3>();
        var indices = new List<int>();
        var coordinates = new List<Vector2>();
        var textures = new List<WaWModelImage?>();
        var ranges = new List<WaWMapMaterialRange>();
        var missing = new List<WaWMissingTexture>();
        int count = 0, texturedCount = 0;
        for (int i = lod.FirstSurface; i < lod.FirstSurface + lod.SurfaceCount; i++)
        {
            var surface = model.Surfaces[i];
            if (!surface.TryReadMesh(zone, out var vertices, out var triangles))
            {
                if (model.InlinePlatform != null) return new([], [], [], [], 0, 0);
                continue;
            }
            int start = positions.Count;
            positions.AddRange(vertices);
            foreach (ushort index in triangles)
                indices.Add(start + index);
            var material = i < model.Materials.Count ? model.Materials[i] : default;
            var texture = material.ColorImage;
            string? reference = texture == null ? ColorReference(material) : null;
            if ((texture?.HasPixels == true || reference != null) && surface.TryReadTextureCoordinates(zone, out var uv))
            {
                coordinates.AddRange(uv);
                if (material.Details is { } details)
                    ranges.Add(new(textures.Count, triangles.Length / 3, details, 0));
                if (reference != null)
                    missing.Add(new(reference, textures.Count, triangles.Length / 3));
                else
                    texturedCount++;
            }
            else
            {
                coordinates.AddRange(Enumerable.Repeat(Vector2.Zero, vertices.Length));
                texture = null;
            }
            textures.AddRange(Enumerable.Repeat(texture, triangles.Length / 3));
            count++;
        }
        return new WaWWorldMesh(positions.ToArray(), indices.ToArray(), coordinates.ToArray(), textures.ToArray(), count, texturedCount)
        {
            MaterialRanges = ranges,
            MissingTextures = missing
        };
    }

    private static string? ColorReference(WaWModelMaterial material)
    {
        var name = material.Details?.Textures.Entries.FirstOrDefault(t => t.Semantic == 2).ImageName?.TrimStart(',');
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private HashSet<(uint VertexBase, uint LayerOffset)> ReadLayerGroups(ReadOnlySpan<byte> zone, Span<Vector2> coordinates,
        Span<Vector2> lightmapCoordinates, Span<byte> alpha)
    {
        var decoded = new HashSet<(uint, uint)>();
        if (!WaWModel.Contains(zone, LayerOffset, LayerSize, 1))
            return decoded;

        var groups = Surfaces.GroupBy(s => (s.VertexBase, s.LayerOffset))
            .OrderBy(group => group.Key.VertexBase).ToArray();
        for (int i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            uint vertexStart = group.Key.VertexBase;
            uint layerStart = group.Key.LayerOffset;
            uint vertexEnd = i + 1 < groups.Length ? groups[i + 1].Key.VertexBase : (uint)VertexCount;
            uint layerEnd = i + 1 < groups.Length ? groups[i + 1].Key.LayerOffset : (uint)LayerSize;
            if (vertexEnd <= vertexStart || vertexEnd > VertexCount || layerEnd <= layerStart || layerEnd > LayerSize ||
                vertexEnd - vertexStart != group.Max(s => (ulong)s.FirstVertex + (uint)s.VertexCount))
                continue;
            uint count = vertexEnd - vertexStart;
            uint length = layerEnd - layerStart;
            uint stride = length / count;
            if (length % count != 0 || stride < 28 || (stride & 3) != 0)
                continue;

            bool valid = true;
            for (uint j = 0; j < count; j++)
            {
                var data = zone[(LayerOffset + (int)(layerStart + stride * j) + 4)..];
                float u = BinaryPrimitives.ReadSingleBigEndian(data);
                float v = BinaryPrimitives.ReadSingleBigEndian(data[4..]);
                if (!float.IsFinite(u) || !float.IsFinite(v))
                {
                    valid = false;
                    break;
                }
                int index = (int)(vertexStart + j);
                alpha[index] = zone[LayerOffset + (int)(layerStart + stride * j) + 3];
                coordinates[index] = new Vector2(u, v);
                if (!lightmapCoordinates.IsEmpty)
                    lightmapCoordinates[index] = new Vector2(BinaryPrimitives.ReadSingleBigEndian(data[8..]),
                        BinaryPrimitives.ReadSingleBigEndian(data[12..]));
            }
            if (valid)
                decoded.Add(group.Key);
        }
        return decoded;
    }

    internal static Vector3 ReadVector(ReadOnlySpan<byte> bytes) => new(BinaryPrimitives.ReadSingleBigEndian(bytes),
        BinaryPrimitives.ReadSingleBigEndian(bytes[4..]), BinaryPrimitives.ReadSingleBigEndian(bytes[8..]));
}

public sealed record WaWWorldMesh(Vector3[] Positions, int[] Indices, Vector2[] Coordinates,
    WaWModelImage?[] Textures, int SurfaceCount, int TexturedSurfaceCount, int InstanceCount = 0)
{
    public IReadOnlyList<WaWPropPlacement> Placements { get; init; } = [];
    public int[] ShadowIndices { get; init; } = [];
    public IReadOnlyList<WaWMapMaterialRange> MaterialRanges { get; init; } = [];
    public WaWWorldLayers? Layers { get; init; }
    public IReadOnlyList<WaWMissingTexture> MissingTextures { get; init; } = [];
    public Vector2[] LightmapCoordinates { get; init; } = [];
    public int[] LightmapIndices { get; init; } = [];
    /// <summary>Placed-model light-grid RGB in ARGB form. Zero indicates that a triangle has no sample.</summary>
    public int[] BakedTriangleLighting { get; init; } = [];
}

public readonly record struct WaWPropPlacement(string? Name, Vector3 Origin, int FirstTriangle, int TriangleCount)
{
    public int ModelIndex { get; init; } = -1;
}
public readonly record struct WaWMissingTexture(string Name, int FirstTriangle, int TriangleCount);
