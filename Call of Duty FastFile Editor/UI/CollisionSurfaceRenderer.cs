using System.Buffers;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed record PreviewOverlay(Vector2[] Coordinates, byte[] Alpha,
    List<(int First, int Count, WaWModelTexture Texture)> Ranges);
internal sealed record ModelTextureMapping(Vector2[] Coordinates, WaWModelTexture?[] Triangles, WaWWorldLayers? Layers = null,
    WaWMapEnvironment? Environment = null, bool SurfaceDetail = true)
{
    public PreviewOverlay[] Overlays { get; init; } = [];
}
internal sealed record ModelBakedLighting(int FirstTriangle, int[] Colors);
internal readonly record struct PreviewHighlight(int Start, int End)
{
    public bool Contains(int vertex) => vertex >= Start && vertex < End;
}

internal sealed class CollisionSurfaceRenderer : IDisposable
{
    public static readonly Color Background = Color.FromArgb(25, 29, 35);
    private static readonly Vector3 Light = Vector3.Normalize(new Vector3(-0.45f, -0.65f, 0.75f));
    private static readonly byte[] BakedColor = BuildBakedColorTable();

    private const int SamplesPerAxis = 3;
    private readonly bool _highQuality;
    private readonly Vector3[] _screenVertices;
    private Bitmap? _image;
    private int[] _pixels = [];
    private float[] _depth = [];
    private readonly record struct Frame(Vector3[] Vertices, int[] Indices, int[] Colors, Size Size, Vector2 Center,
        Vector2 Origin, float Scale, ModelTextureMapping? Textures, ModelTextureMapping? Lightmaps, ModelBakedLighting? ModelLighting,
        PreviewHighlight Highlight);
    private Frame _frame;
    private Vector3[]? _snapshot;
    private bool _rendering;
    private bool _failed;
    private volatile bool _disposed;

    public CollisionSurfaceRenderer(int vertexCount, bool highQuality = false)
    {
        _highQuality = highQuality;
        _screenVertices = new Vector3[vertexCount];
    }

    public void InvalidateProjection() => _frame = default;

    public bool Draw(Graphics graphics, Vector3[] vertices, int[] indices, int[] colors,
        Size size, Vector2 center, Vector2 origin, float scale, ModelTextureMapping? textures, ModelTextureMapping? lightmaps,
        ModelBakedLighting? modelLighting, bool interactive, Action? redraw = null, PreviewHighlight highlight = default,
        float opacity = 1)
    {
        if (size.Width <= 0 || size.Height <= 0)
            return true;
        if (_rendering || _failed || _disposed)
            return false;

        Size rasterSize = size;
        if (interactive)
        {
            const float motionScale = 0.375f;
            rasterSize = new Size((int)MathF.Ceiling(size.Width * motionScale), (int)MathF.Ceiling(size.Height * motionScale));
            origin *= motionScale;
            scale *= motionScale;
        }
        var frame = new Frame(vertices, indices, colors, rasterSize, center, origin, scale, textures, lightmaps, modelLighting, highlight);
        if (_image == null || _frame != frame)
        {
            if (redraw != null)
            {
                _ = RenderAsync(frame, redraw);
                return false;
            }
            Render(frame, interactive);
            Publish(rasterSize);
            _frame = frame;
        }
        if (_image == null) return false;
        if (interactive)
        {
            var previous = graphics.InterpolationMode;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            DrawImage(graphics, _image, size, opacity);
            graphics.InterpolationMode = previous;
        }
        else
            DrawImage(graphics, _image, size, opacity);
        return true;
    }

    public static void DrawImage(Graphics graphics, Bitmap image, Size size, float opacity)
    {
        if (opacity == 1)
        {
            if (image.Size == size) graphics.DrawImageUnscaled(image, Point.Empty);
            else graphics.DrawImage(image, new Rectangle(Point.Empty, size));
            return;
        }
        using var attributes = new ImageAttributes();
        attributes.SetColorKey(Background, Background);
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = opacity });
        graphics.DrawImage(image, new Rectangle(Point.Empty, size), 0, 0, image.Width, image.Height,
            GraphicsUnit.Pixel, attributes);
    }

    // Keep only one full-size frame in flight. The next paint requests the latest camera
    // position. Only the projection changes in place, so it needs a private snapshot.
    private async Task RenderAsync(Frame frame, Action redraw)
    {
        _rendering = true;
        _frame = frame;
        try
        {
            _snapshot ??= new Vector3[frame.Vertices.Length];
            frame.Vertices.CopyTo(_snapshot, 0);
            var snapshot = frame with { Vertices = _snapshot };
            await Task.Run(() => Render(snapshot, false));
            if (!_disposed && _frame == frame)
                Publish(frame.Size);
        }
        catch (Exception ex)
        {
            // Keep the interactive renderer usable if a full-resolution frame fails.
            _failed = true;
            System.Diagnostics.Trace.TraceError($"Map rendering failed: {ex}");
        }
        finally
        {
            _rendering = false;
            if (!_disposed) redraw();
        }
    }

    private void Render(Frame frame, bool interactive)
    {
        var size = frame.Size;
        int count = checked(size.Width * size.Height);
        if (_pixels.Length != count)
            _pixels = new int[count];

        int samples = _highQuality && !interactive ? SamplesPerAxis : 1;
        for (int i = 0; i < frame.Vertices.Length; i++)
        {
            Vector3 vertex = frame.Vertices[i];
            Vector2 screen = (new Vector2(vertex.X, vertex.Y) - frame.Center) * frame.Scale + frame.Origin;
            _screenVertices[i] = new Vector3(screen * samples, vertex.Z);
        }

        int width = checked(size.Width * samples);
        if (samples == 1)
        {
            if (_depth.Length != count) _depth = new float[count];
            RenderRows(frame, interactive, width, 0, size.Height, _pixels, _depth);
            return;
        }

        // Keep supersampled color and depth buffers local to a strip, even at 4K.
        int rows = Math.Clamp(1_048_576 / width / samples, 1, 256);
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 4) };
        Parallel.For(0, (size.Height + rows - 1) / rows, options, band =>
        {
            if (_disposed) return;
            int start = band * rows, end = Math.Min(start + rows, size.Height);
            int length = checked(width * (end - start) * samples);
            var pixels = ArrayPool<int>.Shared.Rent(length);
            var depth = ArrayPool<float>.Shared.Rent(length);
            try
            {
                RenderRows(frame, false, width, start * samples, end * samples, pixels, depth);
                if (!_disposed) ResolveRows(pixels, width, start, end);
            }
            finally
            {
                ArrayPool<float>.Shared.Return(depth);
                ArrayPool<int>.Shared.Return(pixels);
            }
        });
    }

    private void ResolveRows(int[] pixels, int width, int start, int end)
    {
        const int count = SamplesPerAxis * SamplesPerAxis;
        int target = start * (width / SamplesPerAxis);
        for (int y = start; y < end; y++)
        {
            int row = (y - start) * SamplesPerAxis * width;
            for (int x = 0; x < width; x += SamplesPerAxis)
            {
                int r = count / 2, g = count / 2, b = count / 2;
                for (int j = 0; j < SamplesPerAxis; j++)
                for (int i = 0; i < SamplesPerAxis; i++)
                {
                    int pixel = pixels[row + j * width + x + i];
                    r += pixel >> 16 & 255;
                    g += pixel >> 8 & 255;
                    b += pixel & 255;
                }
                _pixels[target++] = unchecked((int)0xFF000000) | (r / count << 16) | (g / count << 8) | b / count;
            }
        }
    }

    private void RenderRows(Frame frame, bool interactive, int width, int start, int end, int[] pixels, float[] depth)
    {
        var (vertices, indices, colors, _, _, _, _, textures, lightmaps, modelLighting, highlight) = frame;
        int length = width * (end - start);
        Array.Fill(pixels, Background.ToArgb(), 0, length);
        Array.Fill(depth, float.NegativeInfinity, 0, length);
        var layers = textures?.Layers;
        int nextBlend = 0;
        for (int i = 0; i < indices.Length; i += 3)
        {
            if ((i & 4095) == 0 && _disposed) return;
            if (layers != null && nextBlend < layers.BlendTriangles.Length && i / 3 == layers.BlendTriangles[nextBlend])
            {
                nextBlend++;
                continue;
            }
            DrawTriangle(i, null);
        }
        if (layers == null) return;
        if (textures?.SurfaceDetail == true)
            foreach (var overlay in textures.Overlays)
            foreach (var (first, count, image) in overlay.Ranges)
            for (int triangle = first; triangle < first + count; triangle++)
                DrawTriangle(triangle * 3, overlay.Alpha, image, overlay.Coordinates);
        foreach (int triangle in layers.BlendTriangles)
            DrawTriangle(triangle * 3, layers.VertexAlpha);
        foreach (var water in layers.Water)
            Rasterize(water.A, water.B, water.C, vertices, width, start, end, pixels, depth, Color.Empty,
                null, null, null, null, 0, interactive, layers.VertexAlpha, water.Argb);

        void DrawTriangle(int i, byte[]? alpha, WaWModelTexture? image = null, Vector2[]? uv = null)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            int triangle = i / 3;
            int bakedLight = 0;
            if (modelLighting != null && (uint)(triangle - modelLighting.FirstTriangle) < modelLighting.Colors.Length)
                bakedLight = modelLighting.Colors[triangle - modelLighting.FirstTriangle];
            if (a < vertices.Length && b < vertices.Length && c < vertices.Length)
                Rasterize(a, b, c, vertices, width, start, end, pixels, depth,
                    colors.Length == 0 || colors[triangle] == 0 ? Color.Empty : Color.FromArgb(colors[triangle]),
                    image ?? textures?.Triangles[triangle], uv ?? textures?.Coordinates,
                    lightmaps != null && triangle < lightmaps.Triangles.Length ? lightmaps.Triangles[triangle] : null,
                    lightmaps?.Coordinates, bakedLight, interactive, alpha, 0, highlight.Contains(a),
                    textures?.Environment?.Triangles[triangle]?.AlphaTest ?? WaWAlphaTest.Unspecified);
        }
    }

    private void Publish(Size size)
    {
        if (_image?.Size != size)
        {
            _image?.Dispose();
            _image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        }
        BitmapData data = _image.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, _image.PixelFormat);
        try
        {
            Marshal.Copy(_pixels, 0, data.Scan0, _pixels.Length);
        }
        finally
        {
            _image.UnlockBits(data);
        }
    }

    private void Rasterize(int first, int second, int third, Vector3[] vertices,
        int width, int start, int end, int[] pixels, float[] depth, Color materialColor,
        WaWModelTexture? texture, Vector2[]? coordinates, WaWModelTexture? lightmap, Vector2[]? lightmapCoordinates, int bakedLight,
        bool interactive, byte[]? alpha, int waterColor, bool selected = false,
        WaWAlphaTest alphaTest = WaWAlphaTest.Unspecified)
    {
        Vector3 a = _screenVertices[first], b = _screenVertices[second], c = _screenVertices[third];
        float minY = Math.Min(a.Y, Math.Min(b.Y, c.Y)), maxY = Math.Max(a.Y, Math.Max(b.Y, c.Y));
        if (maxY < start + 0.5f || minY > end - 0.5f)
            return;
        Vector3 ab = b - a, ac = c - a;
        float area = ab.X * ac.Y - ac.X * ab.Y;
        if (!float.IsFinite(area) || MathF.Abs(area) < 0.0001f)
            return;

        float minX = Math.Min(a.X, Math.Min(b.X, c.X)), maxX = Math.Max(a.X, Math.Max(b.X, c.X));
        // Reject triangles that cannot cover a pixel center before setting up shading.
        minX = Math.Max(0, MathF.Ceiling(minX - 0.5f));
        minY = Math.Max(start, MathF.Ceiling(minY - 0.5f));
        maxX = Math.Min(width - 1, MathF.Floor(maxX - 0.5f));
        maxY = Math.Min(end - 1, MathF.Floor(maxY - 0.5f));
        if (minX > maxX || minY > maxY)
            return;

        int baseTexel = materialColor.IsEmpty ? -1 : materialColor.ToArgb();
        int intensity = 0, color = 0;
        bool filter = _highQuality && !interactive;
        if (waterColor != 0)
        {
            color = baseTexel = waterColor;
        }
        else if (lightmap == null && bakedLight == 0)
        {
            Vector3 normal = Vector3.Cross(vertices[second] - vertices[first], vertices[third] - vertices[first]);
            // Collision faces can have either winding. Light the side facing the viewer.
            if (normal.Z < 0)
                normal = -normal;
            float diffuse = Math.Clamp(Vector3.Dot(Vector3.Normalize(normal), Light), 0, 1);
            if (!float.IsFinite(diffuse))
                return;
            intensity = 60 + (int)(140 * diffuse);
            color = materialColor.IsEmpty
                ? unchecked((int)0xFF000000) | intensity * 0x010101
                : Color.FromArgb(materialColor.R * intensity / 200, materialColor.G * intensity / 200,
                    materialColor.B * intensity / 200).ToArgb();
        }
        Vector2 uv0 = default, uv1 = default, uv2 = default;
        WaWModelTexture.Mip mip = default;
        if (texture != null && coordinates != null)
        {
            uv0 = coordinates[first];
            uv1 = coordinates[second] - uv0;
            uv2 = coordinates[third] - uv0;
            mip = texture.ForFootprint((ac.Y * uv1 - ab.Y * uv2) / area, (ab.X * uv2 - ac.X * uv1) / area);
        }
        Vector2 lightUv0 = default, lightUv1 = default, lightUv2 = default;
        WaWModelTexture.Mip lightMip = default;
        if (lightmap != null && lightmapCoordinates != null)
        {
            lightUv0 = lightmapCoordinates[first];
            lightUv1 = lightmapCoordinates[second] - lightUv0;
            lightUv2 = lightmapCoordinates[third] - lightUv0;
            lightMip = lightmap.ForFootprint((ac.Y * lightUv1 - ab.Y * lightUv2) / area,
                (ab.X * lightUv2 - ac.X * lightUv1) / area);
        }

        // Interpolate depth with barycentric coordinates at each pixel center.
        float uStep = ac.Y / area, vStep = -ab.Y / area;
        int left = (int)minX, top = (int)minY, right = (int)maxX, bottom = (int)maxY;
        for (int y = top; y <= bottom; y++)
        {
            float xOffset = left + 0.5f - a.X, yOffset = y + 0.5f - a.Y;
            float u = (xOffset * ac.Y - yOffset * ac.X) / area;
            float v = (ab.X * yOffset - ab.Y * xOffset) / area;
            int pixel = (y - start) * width + left;
            for (int x = left; x <= right; x++, pixel++, u += uStep, v += vStep)
            {
                if (u < 0 || v < 0 || u + v > 1)
                    continue;
                float z = a.Z + u * ab.Z + v * ac.Z;
                // World blend passes share their base terrain's depth. Allow for
                // small interpolation differences between coplanar triangles.
                if (z > depth[pixel] || (alpha != null && waterColor == 0 && z >= depth[pixel] - 0.01f))
                {
                    int texel = baseTexel;
                    if (texture != null && coordinates != null)
                    {
                        Vector2 uv = uv0 + u * uv1 + v * uv2;
                        texel = filter ? mip.SampleBilinear(uv) : mip.Sample(uv);
                        if (alpha == null && !alphaTest.Passes((uint)texel >> 24))
                            continue;
                    }
                    int shaded = color;
                    if (lightmap != null || bakedLight != 0)
                    {
                        int light = bakedLight;
                        if (lightmap != null)
                        {
                            Vector2 uv = lightUv0 + u * lightUv1 + v * lightUv2;
                            light = filter ? lightMip.SampleBilinear(uv, clamp: true) : lightMip.SampleClamped(uv);
                        }
                        shaded = unchecked((int)0xFF000000) |
                            BakedColor[(texel >> 16 & 255) * 256 + (light >> 16 & 255)] << 16 |
                            BakedColor[(texel >> 8 & 255) * 256 + (light >> 8 & 255)] << 8 |
                            BakedColor[(texel & 255) * 256 + (light & 255)];
                    }
                    else if (texture != null)
                        shaded = unchecked((int)0xFF000000) | ((texel >> 16 & 255) * intensity / 200 << 16) |
                            ((texel >> 8 & 255) * intensity / 200 << 8) | (texel & 255) * intensity / 200;
                    if (alpha != null)
                    {
                        float weight = alpha[first] + u * (alpha[second] - alpha[first]) + v * (alpha[third] - alpha[first]);
                        int opacity = (int)MathF.Round(weight * ((uint)texel >> 24) / 255f);
                        if (opacity <= 0) continue;
                        shaded = Composite(pixels[pixel], shaded, opacity);
                    }
                    if (alpha == null || waterColor != 0) depth[pixel] = z;
                    pixels[pixel] = selected ? Composite(shaded, 0xFFAD0F, 166) : shaded;
                }
            }
        }
    }

    private static int Composite(int background, int foreground, int opacity)
    {
        int Channel(int shift) => ((background >> shift & 255) * (255 - opacity) +
            (foreground >> shift & 255) * opacity + 127) / 255;
        return unchecked((int)0xFF000000) | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }

    private static byte[] BuildBakedColorTable()
    {
        var table = new byte[256 * 256];
        for (int color = 0; color < 256; color++)
        {
            float srgb = color / 255f;
            float linear = srgb <= 0.04045f ? srgb / 12.92f : MathF.Pow((srgb + 0.055f) / 1.055f, 2.4f);
            for (int light = 0; light < 256; light++)
            {
                float shaded = linear * light / 255f;
                float display = shaded <= 0.0031308f ? 12.92f * shaded : 1.055f * MathF.Pow(shaded, 1f / 2.4f) - 0.055f;
                table[color * 256 + light] = (byte)MathF.Round(display * 255f);
            }
        }
        return table;
    }

    public void Dispose()
    {
        _disposed = true;
        _image?.Dispose();
    }
}
