using FastFileLib;
using FastFileLib.Iw4;

namespace Call_of_Duty_FastFile_Editor.UI;

// A viewer-local cache. PNGs are optional preview sources and never replace serialized images.
internal sealed class Iw4ColorMaps(byte[] zone)
{
    private readonly Dictionary<WaWModelImage, WaWModelTexture?> embedded = [];
    private readonly Dictionary<string, WaWModelTexture?> local = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Iw4StreamTexture, WaWModelTexture?> streamed = [];
    private Dictionary<string, string> archives = new(StringComparer.OrdinalIgnoreCase);
    private WaWMapCube? sky;
    private bool checkedSky;

    public WaWMapCube? Sky(Iw4StreamTexture? source)
    {
        if (checkedSky || archives.Count == 0 || source?.Levels is not [{ Range: { } range }]) return sky;
        checkedSky = true;
        if (!archives.TryGetValue($"imagefile{range.ArchiveId}", out var path)) return null;
        try
        {
            using var file = File.OpenRead(path);
            sky = source.DecodeExpandedCube(file, range.ArchiveId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (sky == null) Failed++;
        return sky;
    }

    private const int PixelBudget = 32 * 1024 * 1024;
    private int remaining;
    private int perImage = PixelBudget;
    public int Failed { get; private set; }
    private readonly HashSet<string> missing = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> external = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<string> MissingNames => missing;
    public IReadOnlySet<string> MissingExternalNames => external;

    private static string? ImageName(Iw4SurfaceMaterial? material)
    {
        var name = material?.ColorName?.TrimStart(',');
        return string.IsNullOrEmpty(name) || name.StartsWith("Image 0x", StringComparison.Ordinal) ? null : name;
    }

    public ToolStripButton FolderButton(Action refresh)
    {
        var button = new ToolStripButton("Texture folder…")
        {
            ToolTipText = "Search this folder and subfolders for unique PNG names or expanded MW2 PS3 streams (imagefile1.raw, imagefile2.raw, …)."
        };
        button.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = button.ToolTipText, ShowNewFolderButton = false };
            if (dialog.ShowDialog(button.Owner) != DialogResult.OK) return;
            try
            {
                LoadFolder(dialog.SelectedPath);
                button.ToolTipText = dialog.SelectedPath;
                refresh();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(button.Owner, ex.Message, "Texture folder");
            }
        };
        return button;
    }

    internal void LoadAdjacent(string? file)
    {
        if (Path.GetDirectoryName(file) is not { Length: > 0 } directory) return;
        try { IndexFiles(Enumerate(directory, false)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Failed++; }
    }

    internal void LoadFolder(string folder) => IndexFiles(Enumerate(folder, true));

    private static IEnumerable<string> Enumerate(string directory, bool recursive)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recursive, AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };
        foreach (var path in Directory.EnumerateFiles(directory, "*", options))
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".raw", StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(path).StartsWith("imagefile", StringComparison.OrdinalIgnoreCase))
                yield return path;
        if (recursive) yield break;
        foreach (var child in Directory.EnumerateDirectories(directory, "*", options))
            if (Path.GetFileName(child).ToLowerInvariant() is "images" or "textures")
                foreach (var path in Enumerate(child, true)) yield return path;
    }

    private void IndexFiles(IEnumerable<string> files)
    {
        var byExtension = files.ToLookup(Path.GetExtension, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> Unique(string extension) => byExtension[extension]
            .GroupBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
        paths = Unique(".png");
        archives = Unique(".raw");
        sky = null;
        checkedSky = false;
        streamed.Clear();
        local.Clear();
        remaining = PixelBudget;
        Failed = 0;
    }

    internal WaWModelTexture? Resolve(Iw4SurfaceMaterial? handle)
    {
        var material = handle?.GetPreviewMaterial();
        if (material?.ColorImage is { } image)
        {
            if (!embedded.TryGetValue(image, out var texture))
                embedded[image] = texture = image.DecodeBaseMip(zone);
            if (texture != null) return texture;
        }
        if (archives.Count != 0 && material?.StreamTexture is { } source)
        {
            if (!streamed.TryGetValue(source, out var texture))
                streamed[source] = texture = LoadExpanded(source);
            if (texture != null) return texture;
        }
        if (ImageName(material) is not { } name || !paths.TryGetValue(name, out string? path)) return null;
        if (local.TryGetValue(path, out var cached)) return cached;
        try
        {
            if (remaining <= 0) return null;
            var map = WaWTextureBitmap.LoadPreview(path, PixelBudget).LimitPixels(Math.Min(remaining, perImage));
            remaining -= map.Width * map.Height;
            return local[path] = map;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            Failed++;
            return local[path] = null;
        }
    }

    private WaWModelTexture? LoadExpanded(Iw4StreamTexture source)
    {
        // Prefer a moderate mip for large worlds so the preview can cover many materials.
        foreach (var level in source.Levels.OrderByDescending(l => l.ByteCount))
        {
            if (level.Range is not { } range || level.Width > 512 || level.Height > 512 ||
                level.Width * level.Height > Math.Min(remaining, perImage)) continue;
            if (!archives.TryGetValue($"imagefile{range.ArchiveId}", out var path)) continue;
            try
            {
                using var file = File.OpenRead(path);
                if (source.DecodeExpanded(file, range.ArchiveId, level) is { } texture)
                {
                    remaining -= texture.Width * texture.Height;
                    return texture;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Failed++;
        }
        return null;
    }

    // These swatches are preview aids only. Never report them as decoded textures.
    private readonly Dictionary<int, WaWModelTexture> swatches = [];
    private WaWModelTexture Swatch(Iw4SurfaceMaterial material)
    {
        string name = (ImageName(material) ?? material.Name ?? "").ToLowerInvariant();
        int rgb = name switch
        {
            _ when name.Contains("rust") => 0x996347,
            _ when name.Contains("sand") || name.Contains("desert") => 0xDBC295,
            _ when name.Contains("dirt") || name.Contains("mud") => 0x907256,
            _ when name.Contains("rock") || name.Contains("cliff") => 0x978674,
            _ when name.Contains("concrete") || name.Contains("cement") || name.Contains("rubble") => 0xA09D94,
            _ when name.Contains("brick") => 0xA07560,
            _ when name.Contains("wood") || name.Contains("crate") => 0xAB885F,
            _ when name.Contains("drygrass") || name.Contains("dry_grass") => 0xAE995F,
            _ when name.Contains("grass") || name.Contains("tree") || name.Contains("shrub") || name.Contains("foliage") => 0x747854,
            _ when name.Contains("glass") || name.Contains("window") => 0x67828D,
            _ when name.Contains("tire") || name.Contains("black") || name.Contains("asphalt") => 0x444447,
            _ when name.Contains("yellow") => 0xDAAD48,
            _ when name.Contains("red") => 0xA65045,
            _ when name.Contains("green") => 0x616D58,
            _ when name.Contains("white") => 0xD9D7CB,
            _ when name.Contains("metal") || name.Contains("steel") || name.Contains("pipe") || name.Contains("wire") => 0x858E92,
            _ => 0xB2AEA3
        };
        if (!swatches.TryGetValue(rgb, out var texture))
            swatches[rgb] = texture = WaWModelTexture.FromArgb(1, 1, [rgb | unchecked((int)0xFF000000)]);
        return texture;
    }

    // Estimate a sky gradient only if several probes agree on the upward (+Z) texel.
    public static WaWMapCube? EstimateSky(IReadOnlyList<WaWReflectionProbe> probes, byte[] zone)
    {
        var samples = new List<int>();
        foreach (var probe in probes.Take(32))
        {
            if (probe.Image is not { Width: <= 256, Height: <= 256 } image ||
                image.DecodeMip(zone, 0, 4) is not { } top) continue;
            samples.Add(top.Sample(new(0.5f, 0.5f)) & 0xFFFFFF);
        }
        var common = samples.GroupBy(rgb => rgb).MaxBy(group => group.Count());
        if (common == null || common.Count() < 3) return null;
        int rgb = common.Key;
        var zenith = new System.Numerics.Vector3(rgb >> 16, (rgb >> 8) & 255, rgb & 255);
        const int size = 64;
        var faces = new WaWModelTexture[6];
        int[] pixels = new int[size * size];
        for (int face = 0; face < 6; face++)
        {
            for (int i = 0; i < pixels.Length; i++)
            {
                float x = (i % size + 0.5f) * 2 / size - 1;
                float y = (i / size + 0.5f) * 2 / size - 1;
                float z = face switch { 0 => -x, 1 => x, 2 => y, 3 => -y, 4 => 1, _ => -1 };
                float height = Math.Clamp(z / MathF.Sqrt(1 + x * x + y * y), 0, 1);
                var color = System.Numerics.Vector3.Lerp(new(218, 218, 212), zenith, MathF.Sqrt(height));
                pixels[i] = unchecked((int)0xFF000000) | (int)color.X << 16 | (int)color.Y << 8 | (int)color.Z;
            }
            faces[face] = WaWModelTexture.FromArgb(size, size, pixels);
        }
        return new(size, 1, faces);
    }

    private readonly Dictionary<WaWModelImage, WaWMapCube?> cubes = [];

    public WaWMapCube? Cube(WaWModelImage? image)
    {
        if (image is not { IsCubemap: true, Width: <= 512 }) return null;
        if (!cubes.TryGetValue(image, out var cube))
            cubes[image] = cube = WaWMapEnvironment.DecodeCube(image, zone, default);
        return cube;
    }

    public ModelTextureMapping ApplyWorld(Iw4WorldGeometry world, Iw4WorldMesh mesh,
        ModelTextureMapping? mapping, WaWMapCube? sky, bool surfaceDetail, bool shadows, bool estimates)
    {
        int count = mesh.Indices.Length / 3;
        mapping ??= new(mesh.TextureCoordinates, new WaWModelTexture?[count]);
        var details = new WaWMapDetail?[count];
        var casters = new bool[count];
        var blended = new List<int>();
        byte[] opacity = [];
        var overlays = mesh.Overlays.Select(o => new PreviewOverlay(o.Coordinates, o.Alpha, [])).ToArray();
        var cache = new Dictionary<(Iw4SurfaceMaterial Material, int Probe, bool Pane), WaWMapDetail>();
        foreach (var range in mesh.ColorRanges)
        {
            if (shadows && range.CastsShadow) Array.Fill(casters, true, range.FirstTriangle, range.TriangleCount);
            var material = range.Material?.GetPreviewMaterial();
            if (material == null && !range.GlassPane) continue;
            material ??= new(0, null, null, null, null);
            if (!cache.TryGetValue((material, range.Probe, range.GlassPane), out var detail))
            {
                string technique = material.Technique ?? "";
                string name = material.Name ?? "";
                bool cutout = technique.Contains("_t0c0", StringComparison.Ordinal) ||
                    technique.EndsWith("_atest", StringComparison.Ordinal);
                bool translucent = technique.Contains("_b0c0", StringComparison.Ordinal);
                bool glass = range.GlassPane || translucent && name.Contains("glass", StringComparison.OrdinalIgnoreCase);
                bool water = translucent && (name.Contains("/water_", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("_river_water", StringComparison.OrdinalIgnoreCase));
                var specular = surfaceDetail ? Resolve(material.Specular) : null;
                var normal = surfaceDetail ? Resolve(material.Normal) : null;
                WaWMapCube? probe = null;
                if (specular != null || glass || water)
                {
                    if ((uint)range.Probe < world.ReflectionProbes.Count)
                        probe = Cube(world.ReflectionProbes[range.Probe].Image);
                    probe ??= sky;
                }
                detail = new(null, null, probe, cutout ? WaWAlphaTest.AtLeast128 :
                    technique.Contains("_r0c0", StringComparison.Ordinal) ? WaWAlphaTest.Disabled : WaWAlphaTest.Unspecified)
                {
                    Glass = glass, ReflectiveWater = water, NormalPixels = normal, SpecularPixels = specular
                };
                cache.Add((material, range.Probe, range.GlassPane), detail);
            }
            Array.Fill(details, detail, range.FirstTriangle, range.TriangleCount);
            // Use the diffuse alpha directly for blended decals and translucent props.
            if (detail.Glass || detail.ReflectiveWater ||
                material.Technique?.Contains("_b0c0", StringComparison.Ordinal) == true && Resolve(material) != null)
            {
                if (opacity.Length == 0)
                {
                    opacity = new byte[mesh.Positions.Length];
                    Array.Fill(opacity, byte.MaxValue);
                }
                for (int i = range.FirstTriangle; i < range.FirstTriangle + range.TriangleCount; i++)
                {
                    blended.Add(i);
                    for (int j = i * 3; j < i * 3 + 3; j++)
                        opacity[mesh.Indices[j]] = detail.Glass ? (byte)107 : detail.ReflectiveWater ? (byte)184 : byte.MaxValue;
                }
                continue;
            }
            if (!surfaceDetail) continue;
            for (int layer = 0; layer < range.ExtraLayers; layer++)
            {
                if (material.Layers[layer] is not { } channel) continue;
                var texture = Resolve(channel);
                // Without a decal's alpha mask a solid swatch would cover the entire base surface.
                if (texture == null && estimates && material.Technique?.Contains($"_b{layer + 1}c") == true)
                    texture = Swatch(channel);
                if (texture != null) overlays[layer].Ranges.Add((range.FirstTriangle, range.TriangleCount, texture));
            }
        }
        return mapping with
        {
            Layers = new(opacity, blended.ToArray(), []), SurfaceDetail = surfaceDetail, Overlays = overlays,
            Environment = WaWMapEnvironment.FromSurfaces(sky, world.Sun, details, casters)
        };
    }

    public ModelTextureMapping? Map(System.Numerics.Vector2[] uv, int triangleCount, Iw4UvRange[] ranges,
        WaWModelTexture? checker, out int mapped, bool previewColors = false)
    {
        // Reserve space for each distinct base image before loading optional material channels.
        if (checker == null && ranges.Length > 0 && remaining == PixelBudget)
        {
            int count = ranges.Select(r => ImageName(r.Material?.GetPreviewMaterial()))
                .Where(name => name != null && (archives.Count != 0 || paths.ContainsKey(name)))
                .Distinct(StringComparer.OrdinalIgnoreCase).Count();
            perImage = PixelBudget / Math.Max(1, count);
        }
        mapped = 0;
        missing.Clear();
        external.Clear();
        var triangles = new WaWModelTexture?[triangleCount];
        foreach (var range in ranges)
        {
            var texture = checker ?? Resolve(range.Material);
            if (texture != null) mapped++;
            else
            {
                var material = range.Material?.GetPreviewMaterial();
                if (ImageName(material) is { } name)
                {
                    missing.Add(name);
                    // Only validated stream metadata establishes external storage.
                    if (material?.StreamLevel != null) external.Add(name);
                }
                if (!previewColors || material == null) continue;
                texture = Swatch(material);
            }
            Array.Fill(triangles, texture, range.FirstTriangle, range.TriangleCount);
        }
        return mapped > 0 || previewColors ? new ModelTextureMapping(uv, triangles) : null;
    }
}
