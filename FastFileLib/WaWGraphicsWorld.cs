using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWWorldSurface(uint LayerOffset, uint VertexBase, uint FirstVertex, int VertexCount,
    uint FirstIndex, int TriangleCount, WaWModelMaterial Material)
{
    public int LightmapIndex { get; init; } = -1;
}

public readonly record struct WaWReflectionProbe(Vector3 Origin, uint ImagePointer, WaWModelImage? Image);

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

public readonly record struct WaWWorldModel(int InstanceOffset, WaWModel? Model)
{
    public bool TryReadTransform(ReadOnlySpan<byte> zone, out Matrix4x4 transform)
    {
        transform = default;
        if (!WaWModel.Contains(zone, InstanceOffset, 1, 0x3C))
            return false;

        var record = zone[InstanceOffset..];
        Vector3 origin = WaWGraphicsWorld.ReadVector(record[4..]);
        float scale = BinaryPrimitives.ReadSingleBigEndian(record[0x1C..]);
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y) || !float.IsFinite(origin.Z) ||
            !float.IsFinite(scale) || scale <= 0)
            return false;

        Vector3 x = WaWGraphicsWorld.ReadPackedDirection(record[0x10..]);
        Vector3 y = WaWGraphicsWorld.ReadPackedDirection(record[0x14..]);
        Vector3 z = WaWGraphicsWorld.ReadPackedDirection(record[0x18..]);
        if (Vector3.Dot(Vector3.Cross(x, y), z) < 0.98f)
            return false;

        transform = new Matrix4x4(
            x.X * scale, x.Y * scale, x.Z * scale, 0,
            y.X * scale, y.Y * scale, y.Z * scale, 0,
            z.X * scale, z.Y * scale, z.Z * scale, 0,
            origin.X, origin.Y, origin.Z, 1);
        return true;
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

    public WaWWorldMesh? ReadMesh(ReadOnlySpan<byte> zone, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (VertexCount <= 0 || IndexCount <= 0 || !WaWModel.Contains(zone, PositionOffset, VertexCount, 16) ||
            !WaWModel.Contains(zone, IndexOffset, IndexCount, 2))
            return null;

        var positions = new Vector3[VertexCount];
        var coordinates = new Vector2[VertexCount];
        Vector2[] lightmapCoordinates = Lightmaps.Count == 0 ? [] : new Vector2[VertexCount];
        for (int i = 0; i < VertexCount; i++)
            positions[i] = ReadVector(zone[(PositionOffset + i * 16)..]);

        var layerGroups = ReadLayerGroups(zone, coordinates, lightmapCoordinates);
        var indices = new List<int>(IndexCount);
        var materials = new List<WaWModelImage?>(IndexCount / 3);
        var missing = new List<WaWMissingTexture>();
        var lightmapIndices = new List<int>(Lightmaps.Count == 0 ? 0 : IndexCount / 3);
        int surfacesRead = 0, texturedSurfaces = 0;
        foreach (var surface in Surfaces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // These passes depend on game lighting, water simulation, or a separate sky render.
            if (surface.Material.Name is string name &&
                (name.StartsWith("wc/sky_", StringComparison.OrdinalIgnoreCase) ||
                 name.StartsWith("wc/water_", StringComparison.OrdinalIgnoreCase) ||
                 name.StartsWith("w/water_", StringComparison.OrdinalIgnoreCase) ||
                 name.Equals("w/shadowcaster", StringComparison.OrdinalIgnoreCase)))
                continue;
            uint first = surface.FirstVertex;
            uint count = (uint)surface.VertexCount;
            ulong groupEnd = (ulong)first + count;
            if (surface.TriangleCount == 0 || surface.VertexBase + (ulong)groupEnd > (uint)VertexCount ||
                surface.FirstIndex + 3UL * (uint)surface.TriangleCount > (uint)IndexCount)
                continue;

            bool hasLayers = layerGroups.Contains((surface.VertexBase, surface.LayerOffset));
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
                MissingTextures = missing
            }
            : null;
    }

    public WaWWorldMesh ReadPlacedModels(ReadOnlySpan<byte> zone) => ReadPlacedModels(zone, CancellationToken.None);

    public WaWWorldMesh ReadPlacedModels(ReadOnlySpan<byte> zone, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var prototypes = new Dictionary<WaWModel, WaWWorldMesh>();
        // Size the mesh from valid instances before allocating the large vertex and triangle arrays.
        var instances = new List<(WaWWorldMesh Mesh, Matrix4x4 Transform, string? Name)>(Models.Count);
        int vertexCount = 0, indexCount = 0, surfaces = 0, texturedSurfaces = 0;
        foreach (var instance in Models)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (instance.Model is not { } model || !instance.TryReadTransform(zone, out var transform))
                continue;

            if (!prototypes.TryGetValue(model, out var prototype))
            {
                prototype = ReadModelLod(zone, model);
                prototypes.Add(model, prototype);
            }
            if (prototype.Indices.Length == 0)
                continue;

            instances.Add((prototype, transform, model.AssetName));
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
        foreach (var (prototype, transform, name) in instances)
        {
            cancellationToken.ThrowIfCancellationRequested();
            placements.Add(new(name, transform.Translation, indexStart / 3, prototype.Indices.Length / 3));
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
            Placements = placements,
            MissingTextures = missing
        };
    }

    private static WaWWorldMesh ReadModelLod(ReadOnlySpan<byte> zone, WaWModel model)
    {
        // A map-wide view uses each prop's lowest published level of detail.
        var lod = model.Lods.Count > 0 ? model.Lods[^1] : new WaWModelLod(0, 0, 0, model.Surfaces.Count);
        var positions = new List<Vector3>();
        var indices = new List<int>();
        var coordinates = new List<Vector2>();
        var textures = new List<WaWModelImage?>();
        var missing = new List<WaWMissingTexture>();
        int count = 0, texturedCount = 0;
        for (int i = lod.FirstSurface; i < lod.FirstSurface + lod.SurfaceCount; i++)
        {
            var surface = model.Surfaces[i];
            if (!surface.TryReadMesh(zone, out var vertices, out var triangles))
                continue;
            int start = positions.Count;
            positions.AddRange(vertices);
            foreach (ushort index in triangles)
                indices.Add(start + index);
            var material = i < model.Materials.Count ? model.Materials[i] : default;
            var texture = material.ColorImage;
            string? reference = texture == null ? ColorReference(material) : null;
            if ((texture?.FileOffset >= 0 || reference != null) && surface.TryReadTextureCoordinates(zone, out var uv))
            {
                coordinates.AddRange(uv);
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
            MissingTextures = missing
        };
    }

    private static string? ColorReference(WaWModelMaterial material)
    {
        var name = material.Details?.Textures.Entries.FirstOrDefault(t => t.Semantic == 2).ImageName?.TrimStart(',');
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private HashSet<(uint VertexBase, uint LayerOffset)> ReadLayerGroups(ReadOnlySpan<byte> zone, Span<Vector2> coordinates,
        Span<Vector2> lightmapCoordinates)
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
    public IReadOnlyList<WaWMissingTexture> MissingTextures { get; init; } = [];
    public Vector2[] LightmapCoordinates { get; init; } = [];
    public int[] LightmapIndices { get; init; } = [];
    /// <summary>Placed-model light-grid RGB in ARGB form. Zero indicates that a triangle has no sample.</summary>
    public int[] BakedTriangleLighting { get; init; } = [];
}

public readonly record struct WaWPropPlacement(string? Name, Vector3 Origin, int FirstTriangle, int TriangleCount);
public readonly record struct WaWMissingTexture(string Name, int FirstTriangle, int TriangleCount);
