using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed record ModelTextureMapping(Vector2[] Coordinates, WaWModelTexture?[] Triangles);
internal sealed record ModelBakedLighting(int FirstTriangle, int[] Colors);

internal sealed class CollisionSurfaceRenderer : IDisposable
{
    public static readonly Color Background = Color.FromArgb(25, 29, 35);
    private static readonly Vector3 Light = Vector3.Normalize(new Vector3(-0.45f, -0.65f, 0.75f));
    private static readonly byte[] BakedColor = BuildBakedColorTable();

    private readonly Vector3[] _screenVertices;
    private Bitmap? _image;
    private int[] _pixels = [];
    private float[] _depth = [];
    private readonly record struct Frame(Vector3[] Vertices, int[] Indices, int[] Colors, Size Size, Vector2 Center,
        Vector2 Origin, float Scale, ModelTextureMapping? Textures, ModelTextureMapping? Lightmaps, ModelBakedLighting? ModelLighting);
    private Frame _frame;
    private Vector3[]? _snapshot;
    private bool _rendering;
    private bool _failed;
    private volatile bool _disposed;

    public CollisionSurfaceRenderer(int vertexCount)
    {
        _screenVertices = new Vector3[vertexCount];
    }

    public void InvalidateProjection() => _frame = default;

    public bool Draw(Graphics graphics, Vector3[] vertices, int[] indices, int[] colors,
        Size size, Vector2 center, Vector2 origin, float scale, ModelTextureMapping? textures, ModelTextureMapping? lightmaps,
        ModelBakedLighting? modelLighting, bool interactive, Action? redraw = null)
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
        var frame = new Frame(vertices, indices, colors, rasterSize, center, origin, scale, textures, lightmaps, modelLighting);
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
            graphics.DrawImage(_image, new Rectangle(Point.Empty, size));
            graphics.InterpolationMode = previous;
        }
        else
            graphics.DrawImageUnscaled(_image, Point.Empty);
        return true;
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
        var (vertices, indices, colors, size, center, origin, scale, textures, lightmaps, modelLighting) = frame;
        if (_pixels.Length != size.Width * size.Height)
        {
            _pixels = new int[size.Width * size.Height];
            _depth = new float[_pixels.Length];
        }

        Array.Fill(_pixels, Background.ToArgb());
        Array.Fill(_depth, float.NegativeInfinity);
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 vertex = vertices[i];
            Vector2 screen = (new Vector2(vertex.X, vertex.Y) - center) * scale + origin;
            _screenVertices[i] = new Vector3(screen, vertex.Z);
        }

        for (int i = 0; i < indices.Length; i += 3)
        {
            if ((i & 4095) == 0 && _disposed) return;
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            int triangle = i / 3;
            int bakedLight = 0;
            if (modelLighting != null && (uint)(triangle - modelLighting.FirstTriangle) < modelLighting.Colors.Length)
                bakedLight = modelLighting.Colors[triangle - modelLighting.FirstTriangle];
            if (a < vertices.Length && b < vertices.Length && c < vertices.Length)
                Rasterize(a, b, c, vertices, size,
                    colors.Length == 0 || colors[triangle] == 0 ? Color.Empty : Color.FromArgb(colors[triangle]),
                    textures?.Triangles[triangle], textures?.Coordinates,
                    lightmaps != null && triangle < lightmaps.Triangles.Length ? lightmaps.Triangles[triangle] : null,
                    lightmaps?.Coordinates, bakedLight, interactive);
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

    private void Rasterize(int first, int second, int third, Vector3[] vertices, Size size, Color materialColor,
        WaWModelTexture? texture, Vector2[]? coordinates, WaWModelTexture? lightmap, Vector2[]? lightmapCoordinates, int bakedLight,
        bool interactive)
    {
        Vector3 a = _screenVertices[first], b = _screenVertices[second], c = _screenVertices[third];
        float minY = Math.Min(a.Y, Math.Min(b.Y, c.Y)), maxY = Math.Max(a.Y, Math.Max(b.Y, c.Y));
        if (interactive && (maxY < 0.5f || minY > size.Height - 0.5f))
            return;
        Vector3 ab = b - a, ac = c - a;
        float area = ab.X * ac.Y - ac.X * ab.Y;
        if (!float.IsFinite(area) || MathF.Abs(area) < 0.0001f)
            return;

        float minX = Math.Min(a.X, Math.Min(b.X, c.X)), maxX = Math.Max(a.X, Math.Max(b.X, c.X));
        // Reject triangles that cannot cover a pixel center before setting up shading.
        minX = Math.Max(0, interactive ? MathF.Ceiling(minX - 0.5f) : MathF.Floor(minX));
        minY = Math.Max(0, interactive ? MathF.Ceiling(minY - 0.5f) : MathF.Floor(minY));
        maxX = Math.Min(size.Width - 1, interactive ? MathF.Floor(maxX - 0.5f) : MathF.Ceiling(maxX));
        maxY = Math.Min(size.Height - 1, interactive ? MathF.Floor(maxY - 0.5f) : MathF.Ceiling(maxY));
        if (minX > maxX || minY > maxY)
            return;

        int baseTexel = materialColor.IsEmpty ? -1 : materialColor.ToArgb();
        int intensity = 0, color = 0;
        if ((lightmap == null && bakedLight == 0) || !interactive)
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
            int pixel = y * size.Width + left;
            for (int x = left; x <= right; x++, pixel++, u += uStep, v += vStep)
            {
                if (u < 0 || v < 0 || u + v > 1)
                    continue;
                float z = a.Z + u * ab.Z + v * ac.Z;
                if (z > _depth[pixel])
                {
                    int texel = baseTexel;
                    if (texture != null && coordinates != null)
                    {
                        texel = mip.Sample(uv0 + u * uv1 + v * uv2);
                        if ((uint)texel >> 24 < 128)
                            continue;
                    }
                    int shaded = color;
                    if (lightmap != null || bakedLight != 0)
                    {
                        int light = lightmap == null ? bakedLight : lightMip.SampleClamped(lightUv0 + u * lightUv1 + v * lightUv2);
                        shaded = unchecked((int)0xFF000000) |
                            BakedColor[(texel >> 16 & 255) * 256 + (light >> 16 & 255)] << 16 |
                            BakedColor[(texel >> 8 & 255) * 256 + (light >> 8 & 255)] << 8 |
                            BakedColor[(texel & 255) * 256 + (light & 255)];
                    }
                    else if (texture != null)
                        shaded = unchecked((int)0xFF000000) | ((texel >> 16 & 255) * intensity / 200 << 16) |
                            ((texel >> 8 & 255) * intensity / 200 << 8) | (texel & 255) * intensity / 200;
                    _depth[pixel] = z;
                    _pixels[pixel] = shaded;
                }
            }
        }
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
