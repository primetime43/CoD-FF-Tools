using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class CollisionSurfaceRenderer : IDisposable
{
    public static readonly Color Background = Color.FromArgb(25, 29, 35);
    private static readonly Vector3 Light = Vector3.Normalize(new Vector3(-0.45f, -0.65f, 0.75f));

    private readonly Vector3[] _screenVertices;
    private Bitmap? _image;
    private int[] _pixels = [];
    private float[] _depth = [];
    private (Vector3[] Vertices, ushort[] Indices, Color[] Colors, Size Size, Vector2 Center, Vector2 Origin, float Scale) _frame;

    public CollisionSurfaceRenderer(int vertexCount)
    {
        _screenVertices = new Vector3[vertexCount];
    }

    public void InvalidateProjection() => _frame = default;

    public void Draw(Graphics graphics, Vector3[] vertices, ushort[] indices, Color[] colors,
        Size size, Vector2 center, Vector2 origin, float scale)
    {
        if (size.Width <= 0 || size.Height <= 0)
            return;

        var frame = (vertices, indices, colors, size, center, origin, scale);
        if (_image == null || _frame != frame)
        {
            Render(vertices, indices, colors, size, center, origin, scale);
            _frame = frame;
        }
        if (_image != null)
            graphics.DrawImageUnscaled(_image, Point.Empty);
    }

    private void Render(Vector3[] vertices, ushort[] indices, Color[] colors, Size size, Vector2 center, Vector2 origin, float scale)
    {
        if (_image?.Size != size)
        {
            _image?.Dispose();
            _image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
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
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if (a < vertices.Length && b < vertices.Length && c < vertices.Length)
                Rasterize(a, b, c, vertices, size, colors.Length == 0 ? Color.Empty : colors[i / 3]);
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

    private void Rasterize(int first, int second, int third, Vector3[] vertices, Size size, Color materialColor)
    {
        Vector3 a = _screenVertices[first], b = _screenVertices[second], c = _screenVertices[third];
        Vector3 ab = b - a, ac = c - a;
        float area = ab.X * ac.Y - ac.X * ab.Y;
        if (!float.IsFinite(area) || MathF.Abs(area) < 0.0001f)
            return;

        float minX = Math.Max(0, MathF.Floor(Math.Min(a.X, Math.Min(b.X, c.X))));
        float minY = Math.Max(0, MathF.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
        float maxX = Math.Min(size.Width - 1, MathF.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
        float maxY = Math.Min(size.Height - 1, MathF.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
        if (minX > maxX || minY > maxY)
            return;

        Vector3 normal = Vector3.Cross(vertices[second] - vertices[first], vertices[third] - vertices[first]);
        // Collision faces can have either winding. Light the side facing the viewer.
        if (normal.Z < 0)
            normal = -normal;
        float diffuse = Math.Clamp(Vector3.Dot(Vector3.Normalize(normal), Light), 0, 1);
        if (!float.IsFinite(diffuse))
            return;
        int intensity = 60 + (int)(140 * diffuse);
        int color = materialColor.IsEmpty
            ? unchecked((int)0xFF000000) | intensity * 0x010101
            : Color.FromArgb(materialColor.R * intensity / 200, materialColor.G * intensity / 200,
                materialColor.B * intensity / 200).ToArgb();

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
                    _depth[pixel] = z;
                    _pixels[pixel] = color;
                }
            }
        }
    }

    public void Dispose() => _image?.Dispose();
}
