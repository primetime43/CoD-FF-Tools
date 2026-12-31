using System.Numerics;

namespace FastFileLib;

/// <summary>Decoded world and placed props shared by the interactive map and scene exporter.</summary>
public sealed record WaWMapScene(Vector3[] Positions, int[] WorldIndices, int[] AllIndices,
    Vector2[] Coordinates, WaWModelTexture?[] Textures, Vector2[] LightmapCoordinates,
    WaWModelTexture?[] Lightmaps, int[] PropLighting, IReadOnlyList<WaWPropPlacement> Props,
    IReadOnlyDictionary<WaWModelTexture, string> TextureNames, int SurfaceCount)
{
    public IReadOnlyList<WaWMissingTexture> MissingTextures { get; init; } = [];
    public WaWWorldLayers? Layers { get; init; }
    public int[] ShadowIndices { get; init; } = [];
    public IReadOnlyList<WaWMapMaterialRange> MaterialRanges { get; init; } = [];
    public string[] MissingNames => MissingTextures.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Return the inline *N model owning the visible world surface, when unambiguous.</summary>
    public int? PickBrush(WaWMapRay ray, WaWGraphicsWorld world, ReadOnlySpan<byte> zone, bool props,
        bool textured, WaWMapEnvironment? environment)
    {
        if (world.Data?.Brushes is not { Count: > 1 } brushes ||
            Intersect(ray, 0, props ? AllIndices.Length : WorldIndices.Length, float.PositiveInfinity, textured, environment)
                is not { } hit || hit.Index >= WorldIndices.Length) return null;
        int triangle = hit.Index / 3;
        foreach (var range in MaterialRanges)
        {
            if (range.WorldSurface < 0 || triangle < range.FirstTriangle || triangle - range.FirstTriangle >= range.TriangleCount)
                continue;
            int? owner = null;
            for (int i = 0; i < brushes.Count; i++)
            {
                var brush = brushes.Read(zone, i);
                if (range.WorldSurface < brush.FirstSurface || range.WorldSurface - brush.FirstSurface >= brush.SurfaceCount) continue;
                if (i == 0 || owner != null) return null;
                owner = i;
            }
            return owner;
        }
        return null;
    }

    /// <summary>Intersect the visible mesh on click. Orthographic rays can start on either side of the map.</summary>
    public WaWPropPlacement? PickProp(Vector3 origin, Vector3 direction, float near,
        bool textured = true, WaWMapEnvironment? environment = null) =>
        PickProp(new WaWMapRay(origin, direction, near), out _, textured, environment);

    public WaWPropPlacement? PickProp(WaWMapRay ray, out Vector3 grabPoint,
        bool textured = true, WaWMapEnvironment? environment = null)
    {
        grabPoint = default;
        var hit = Intersect(ray, 0, AllIndices.Length, float.PositiveInfinity, textured, environment);
        if (hit is not { } surface || surface.Index < WorldIndices.Length) return null;
        grabPoint = ray.Origin + surface.Distance * ray.Direction;
        int local = (surface.Index - WorldIndices.Length) / 3;
        foreach (var prop in Props)
            if (local >= prop.FirstTriangle && local - prop.FirstTriangle < prop.TriangleCount) return prop;
        return null;
    }

    internal (int Index, float Distance)? Intersect(WaWMapRay ray, int start, int end, float closest,
        bool textured, WaWMapEnvironment? environment)
    {
        var (origin, direction, near) = ray;
        int hit = -1;
        // Double-sided ray/triangle intersection. World triangles occlude props behind them.
        for (int i = start; i < end; i += 3)
        {
            int a = AllIndices[i], b = AllIndices[i + 1], c = AllIndices[i + 2];
            Vector3 p = Positions[a], ab = Positions[b] - p, ac = Positions[c] - p;
            Vector3 h = Vector3.Cross(direction, ac);
            float det = Vector3.Dot(ab, h);
            if (MathF.Abs(det) < 1e-7f) continue;
            Vector3 s = origin - p;
            float u = Vector3.Dot(s, h) / det;
            if (u < 0 || u > 1) continue;
            Vector3 q = Vector3.Cross(s, ab);
            float v = Vector3.Dot(direction, q) / det;
            if (v < 0 || u + v > 1) continue;
            float distance = Vector3.Dot(ac, q) / det;
            if (!(distance >= near && distance < closest)) continue;

            int triangle = i / 3;
            if (textured && Layers != null && Array.BinarySearch(Layers.BlendTriangles, triangle) >= 0) continue;
            if (textured && triangle < Textures.Length && Textures[triangle] is { } image)
            {
                Vector2 uv = Coordinates[a] * (1 - u - v) + Coordinates[b] * u + Coordinates[c] * v;
                if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) continue;
                uint alpha = (uint)image.Sample(uv) >> 24;
                bool visible = environment?.Triangles[triangle]?.AlphaTest switch
                {
                    WaWAlphaTest.Disabled => true,
                    WaWAlphaTest.Below128 => alpha < 128,
                    WaWAlphaTest.GreaterThanZero => alpha > 0,
                    _ => alpha >= 128
                };
                if (!visible) continue;
            }
            closest = distance;
            hit = i;
        }
        return hit < 0 ? null : (hit, closest);
    }

    /// <summary>Resolve named color images against their owning zone without retaining the provider's bytes.</summary>
    public WaWMapScene WithImages(byte[] zone, IReadOnlyList<WaWAssetRange> ranges, CancellationToken token = default)
    {
        if (MissingTextures.Count == 0) return this;
        var requested = MissingNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, WaWModelTexture>(StringComparer.OrdinalIgnoreCase);
        foreach (var image in ranges.SelectMany(r => r.Images ?? []))
        {
            token.ThrowIfCancellationRequested();
            if (image.Name is not { } name || !requested.Contains(name) || image.DecodeBaseMip(zone) is not { } texture)
                continue;
            found.Add(name, texture);
            requested.Remove(name);
            if (requested.Count == 0) break;
        }
        if (found.Count == 0) return this;
        var textures = (WaWModelTexture?[])Textures.Clone();
        var names = new Dictionary<WaWModelTexture, string>(TextureNames);
        var remaining = new List<WaWMissingTexture>();
        foreach (var entry in MissingTextures)
        {
            if (found.TryGetValue(entry.Name, out var texture))
            {
                Array.Fill(textures, texture, entry.FirstTriangle, entry.TriangleCount);
                names[texture] = entry.Name;
            }
            else remaining.Add(entry);
        }
        return this with { Textures = textures, TextureNames = names, MissingTextures = remaining };
    }

    public static WaWMapScene? Read(WaWGraphicsWorld world, byte[] zone, CancellationToken token = default,
        IReadOnlyDictionary<int, Matrix4x4>? brushTransforms = null, bool? highDetail = null)
    {
        var mesh = world.ReadMesh(zone, token, brushTransforms);
        if (mesh == null) return null;
        var atlases = world.Lightmaps.Select(atlas =>
        {
            token.ThrowIfCancellationRequested();
            return atlas.DecodePreview(zone);
        }).ToArray();
        var lightmaps = Array.ConvertAll(mesh.LightmapIndices, index => index >= 0 ? atlases[index] : null);
        var positions = mesh.Positions;
        var coordinates = mesh.Coordinates;
        var indices = mesh.Indices;
        var props = world.ReadPlacedModels(zone, token, highDetail);
        if (props.Indices.Length > 0)
        {
            // World triangles stay first so the same UVs, lights and textures work with props hidden.
            positions = [.. mesh.Positions, .. props.Positions];
            coordinates = [.. mesh.Coordinates, .. props.Coordinates];
            indices = new int[mesh.Indices.Length + props.Indices.Length];
            mesh.Indices.CopyTo(indices, 0);
            for (int i = 0; i < props.Indices.Length; i++)
                indices[mesh.Indices.Length + i] = props.Indices[i] + mesh.Positions.Length;
        }

        var decoded = new Dictionary<WaWModelImage, WaWModelTexture?>();
        var textures = new WaWModelTexture?[indices.Length / 3];
        Decode(mesh.Textures, 0);
        Decode(props.Textures, mesh.Indices.Length / 3);
        var names = new Dictionary<WaWModelTexture, string>();
        foreach (var (image, texture) in decoded)
            if (texture != null && !string.IsNullOrWhiteSpace(image.Name))
                names[texture] = image.Name;
        return new WaWMapScene(positions, mesh.Indices, indices, coordinates, textures,
            mesh.LightmapCoordinates, lightmaps, props.BakedTriangleLighting, props.Placements, names, mesh.SurfaceCount)
        {
            Layers = mesh.Layers,
            ShadowIndices = mesh.ShadowIndices,
            MaterialRanges = [.. mesh.MaterialRanges, .. props.MaterialRanges.Select(range =>
                range with { FirstTriangle = range.FirstTriangle + mesh.Indices.Length / 3 })],
            MissingTextures = [.. mesh.MissingTextures, .. props.MissingTextures.Select(m =>
                m with { FirstTriangle = m.FirstTriangle + mesh.Indices.Length / 3 })]
        };

        void Decode(WaWModelImage?[] images, int start)
        {
            for (int i = 0; i < images.Length; i++)
            {
                if (images[i] is not { } image) continue;
                if (!decoded.TryGetValue(image, out var texture))
                {
                    token.ThrowIfCancellationRequested();
                    decoded.Add(image, texture = image.DecodeBaseMip(zone));
                }
                textures[start + i] = texture;
            }
        }
    }
}
