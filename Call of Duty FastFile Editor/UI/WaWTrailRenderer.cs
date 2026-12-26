using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Draw translucent, textured trail strips behind the sprite layer.</summary>
internal sealed class WaWTrailRenderer : IDisposable
{
    private Bitmap? _frame;
    private int[] _pixels = [];
    private readonly Dictionary<WaWModelImage, WaWModelTexture?> _images = [];

    public bool Draw(Graphics graphics, Size size, Color background, IEnumerable<WaWTrailQuad> strips,
        Func<Vector3, Vector2> project, Func<WaWModelImage, WaWModelTexture?> decode)
    {
        if (_frame?.Size != size)
        {
            _frame?.Dispose();
            _frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            _pixels = new int[size.Width * size.Height];
        }
        Array.Fill(_pixels, background.ToArgb());
        var outlines = new List<PointF[]>();
        foreach (var quad in strips)
        {
            var a = project(quad.A.Position);
            var b = project(quad.B.Position);
            var c = project(quad.C.Position);
            var d = project(quad.D.Position);
            WaWModelTexture? texture = null;
            if (quad.Image is { } image && !_images.TryGetValue(image, out texture))
                _images[image] = texture = decode(image);
            if (texture == null)
            {
                outlines.Add([new(a.X, a.Y), new(b.X, b.Y), new(c.X, c.Y), new(d.X, d.Y)]);
                continue;
            }
            Triangle(size, texture, quad.Additive, a, b, c, quad.A, quad.B, quad.C);
            Triangle(size, texture, quad.Additive, a, c, d, quad.A, quad.C, quad.D);
        }
        var data = _frame.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, _frame.PixelFormat);
        try { Marshal.Copy(_pixels, 0, data.Scan0, _pixels.Length); }
        finally { _frame.UnlockBits(data); }
        graphics.DrawImageUnscaled(_frame, 0, 0);
        foreach (var outline in outlines) graphics.DrawPolygon(Pens.LightSlateGray, outline);
        return outlines.Count > 0;
    }

    private void Triangle(Size size, WaWModelTexture texture, bool additive, Vector2 a, Vector2 b, Vector2 c,
        WaWTrailPoint p, WaWTrailPoint q, WaWTrailPoint r)
    {
        var ab = b - a;
        var ac = c - a;
        float area = ab.X * ac.Y - ab.Y * ac.X;
        if (!float.IsFinite(area) || Math.Abs(area) < 0.001f) return;
        var min = Vector2.Max(Vector2.Zero, Vector2.Min(a, Vector2.Min(b, c)));
        var max = Vector2.Min(new(size.Width, size.Height), Vector2.Max(a, Vector2.Max(b, c)));
        if (min.X >= max.X || min.Y >= max.Y) return;

        var dx = new Vector2(ac.Y, -ab.Y) / area;
        var dy = new Vector2(-ac.X, ab.X) / area;
        var du = q.UV - p.UV;
        var dv = r.UV - p.UV;
        var mip = texture.ForFootprint(dx.X * du + dx.Y * dv, dy.X * du + dy.Y * dv);
        // Assign pixels on shared edges to one triangle so additive strips have no bright seams.
        bool includeAB = TopLeft(ab), includeAC = TopLeft(-ac), includeBC = TopLeft(c - b);
        bool TopLeft(Vector2 edge) => (edge.Y == 0 ? edge.X > 0 : edge.Y < 0) == (area > 0);
        for (int y = (int)min.Y; y < max.Y; y++)
        {
            for (int x = (int)min.X; x < max.X; x++)
            {
                var weights = (x + 0.5f - a.X) * dx + (y + 0.5f - a.Y) * dy;
                float u = weights.X, v = weights.Y;
                if (u < 0 || v < 0 || u + v > 1 || u == 0 && !includeAC ||
                    v == 0 && !includeAB || u + v == 1 && !includeBC) continue;
                var uv = p.UV + u * du + v * dv;
                if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) continue;
                int pixel = mip.Sample(uv);
                var tint = (1 - u - v) * p.Color + u * q.Color + v * r.Color;
                float alpha = tint.W * (pixel >>> 24) / 255f;
                float keep = additive ? 1 : 1 - alpha;
                ref int output = ref _pixels[y * size.Width + x];
                int dest = output;
                int Channel(int shift, float color) => Math.Clamp((int)(((pixel >> shift) & 255) * color * alpha +
                    ((dest >> shift) & 255) * keep + 0.5f), 0, 255);
                output = unchecked((int)0xFF000000) | Channel(16, tint.X) << 16 | Channel(8, tint.Y) << 8 | Channel(0, tint.Z);
            }
        }
    }

    public void Dispose()
    {
        _frame?.Dispose();
        _frame = null;
        _pixels = [];
        _images.Clear();
    }
}
