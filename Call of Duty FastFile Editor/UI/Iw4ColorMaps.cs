using FastFileLib;
using FastFileLib.Iw4;

namespace Call_of_Duty_FastFile_Editor.UI;

// A viewer-local cache. PNGs are optional preview sources and never replace serialized images.
internal sealed class Iw4ColorMaps(byte[] zone)
{
    private readonly Dictionary<WaWModelImage, WaWModelTexture?> embedded = [];
    private readonly Dictionary<string, WaWModelTexture?> local = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> paths = new(StringComparer.OrdinalIgnoreCase);
    private int remaining;
    public int Failed { get; private set; }

    public ToolStripButton FolderButton(Action refresh)
    {
        var button = new ToolStripButton("PNG folder…")
        {
            ToolTipText = "Match local PNG filenames to color map names for this preview."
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

    internal void LoadFolder(string folder)
    {
        paths = Directory.EnumerateFiles(folder, "*.png")
            .GroupBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
        local.Clear();
        remaining = 32 * 1024 * 1024;
        Failed = 0;
    }

    private WaWModelTexture? Resolve(Iw4SurfaceMaterial? handle)
    {
        var material = handle?.GetPreviewMaterial();
        if (material?.ColorImage is { } image)
        {
            if (!embedded.TryGetValue(image, out var texture))
                embedded[image] = texture = image.DecodeBaseMip(zone);
            if (texture != null) return texture;
        }
        if (material?.ColorName is not { Length: > 0 } name || name.StartsWith("Image 0x") ||
            !paths.TryGetValue(name.TrimStart(','), out string? path)) return null;
        if (local.TryGetValue(path, out var cached)) return cached;
        try
        {
            var map = WaWTextureBitmap.LoadPreview(path, remaining);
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

    public ModelTextureMapping? Map(System.Numerics.Vector2[] uv, int triangleCount, Iw4UvRange[] ranges,
        WaWModelTexture? checker, out int mapped)
    {
        mapped = 0;
        var triangles = new WaWModelTexture?[triangleCount];
        foreach (var range in ranges)
        {
            var texture = checker ?? Resolve(range.Material);
            if (texture == null) continue;
            Array.Fill(triangles, texture, range.FirstTriangle, range.TriangleCount);
            mapped++;
        }
        return mapped > 0 ? new ModelTextureMapping(uv, triangles) : null;
    }
}
