using System.Drawing.Drawing2D;
using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>X-ray wireframe of one placement. Drawn after the scene and before editing handles.</summary>
internal static class PropCollisionOverlay
{
    public static void Draw(Graphics graphics, PreviewCamera camera, WaWCollisionTriangle[] triangles, float dpi)
    {
        using var blocking = new GraphicsPath();
        using var other = new GraphicsPath();
        var eye = camera.Eye.GetValueOrDefault();
        foreach (var t in triangles)
        {
            var path = t.BlocksPlayer ? blocking : other;
            Edge(path, t.A - eye, t.B - eye);
            Edge(path, t.B - eye, t.C - eye);
            Edge(path, t.C - eye, t.A - eye);
        }
        using var border = new Pen(Color.FromArgb(128, 12, 17, 24), 2.5f * dpi);
        using var violet = new Pen(Color.FromArgb(205, 142, 255), dpi);
        using var cyan = new Pen(Color.FromArgb(42, 245, 255), dpi);
        if (other.PointCount > 0)
        {
            graphics.DrawPath(border, other);
            graphics.DrawPath(violet, other);
        }
        if (blocking.PointCount > 0)
        {
            graphics.DrawPath(border, blocking);
            graphics.DrawPath(cyan, blocking);
        }

        void Edge(GraphicsPath path, Vector3 a, Vector3 b)
        {
            float start = camera.Eye.HasValue ? Vector3.Dot(a, camera.Depth) : 1;
            float end = camera.Eye.HasValue ? Vector3.Dot(b, camera.Depth) : 1;
            if (start < 1 && end < 1) return;
            if (start < 1) a = Vector3.Lerp(a, b, (1 - start) / (end - start));
            else if (end < 1) b = Vector3.Lerp(b, a, (1 - end) / (start - end));
            var p = camera.Origin + (camera.Plane(a) - camera.Center) * (camera.Scale / Math.Max(1, start));
            var q = camera.Origin + (camera.Plane(b) - camera.Center) * (camera.Scale / Math.Max(1, end));
            if (!float.IsFinite(p.LengthSquared() + q.LengthSquared())) return;
            path.StartFigure();
            path.AddLine(p.X, p.Y, q.X, q.Y);
        }
    }
}
