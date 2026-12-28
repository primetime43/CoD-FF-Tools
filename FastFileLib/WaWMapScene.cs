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
        IReadOnlyDictionary<int, Matrix4x4>? brushTransforms = null)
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
        var props = world.ReadPlacedModels(zone, token);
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
