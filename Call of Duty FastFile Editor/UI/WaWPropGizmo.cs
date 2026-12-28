using System.Drawing.Drawing2D;
using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Screen-sized transform handles anchored at the placed model's origin.</summary>
internal sealed class WaWPropGizmo
{
    private static readonly Color[] Colors = [Color.FromArgb(255, 99, 93), Color.FromArgb(99, 233, 140), Color.FromArgb(89, 183, 255)];
    private const int Segments = 64;
    private readonly record struct Handle(int Axis, Vector2 Center, Vector2 U, Vector2 V, float PixelsPerUnit, float DepthRate = 0)
    {
        public Vector2 Ring(float angle) => Center + U * MathF.Cos(angle) + V * MathF.Sin(angle);
        public float Angle(Vector2 point)
        {
            var d = point - Center;
            return MathF.Atan2(U.X * d.Y - U.Y * d.X, d.X * V.Y - d.Y * V.X);
        }
    }

    public WaWPropPose? Pose { get; set; }
    public bool Rotate { get; set; }
    public bool Local { get; set; }
    public float Step { get; set; }
    public event Action<WaWPropPose>? Changed;
    public event Action? Committed;
    public bool Dragging => _drag.HasValue || _surface != null;
    private Lazy<WaWPropSurfaceDrag>? _surface;
    private PreviewCamera _camera;
    private Handle? _drag;
    private WaWPropPose _start;
    private Vector2 _down;
    private float _lastAngle, _angle;

    private IEnumerable<Handle> Handles(PreviewCamera camera, float dpi)
    {
        if (Pose is not { } pose || camera.Scale <= 0) yield break;
        Vector2 Project(Vector3 v) => new(Vector3.Dot(v, camera.Right), Vector3.Dot(v, camera.Down));
        var relative = pose.Position - camera.Eye.GetValueOrDefault();
        float depth = camera.Eye.HasValue ? Vector3.Dot(relative, camera.Depth) : 1;
        if (depth < 1) yield break;
        float scale = camera.Scale / depth;
        var center = camera.Origin + (Project(relative) - camera.Center) * scale;
        float radius = 84 * dpi;
        if (center.X < -radius || center.Y < -radius || center.X > camera.Size.Width + radius ||
            center.Y > camera.Size.Height + radius) yield break;

        // Off-center perspective changes the apparent direction and speed of each axis.
        Vector2 Direction(int i)
        {
            var axis = pose.Axis(i % 3, Local);
            var projected = Project(axis);
            if (camera.Eye.HasValue) projected -= Project(relative) * (Vector3.Dot(axis, camera.Depth) / depth);
            return projected;
        }
        for (int i = 0; i < 3; i++)
        {
            if (!Rotate)
            {
                var direction = Direction(i);
                float length = direction.Length();
                if (length < 0.12f) continue;
                float depthRate = camera.Eye.HasValue ? Vector3.Dot(pose.Axis(i, Local), camera.Depth) / depth : 0;
                yield return new(i, center, direction * (radius / Math.Max(1, length)), default, scale * length, depthRate);
            }
            else
            {
                var u = Direction(i + 1);
                var v = Direction(i + 2);
                // A ring seen exactly edge-on has no unique drag angle.
                if (MathF.Abs(u.X * v.Y - u.Y * v.X) < 0.10f) continue;
                float size = radius / Math.Max(1, Math.Max(u.Length(), v.Length()));
                yield return new(i, center, u * size, v * size, scale);
            }
        }
    }

    public void Draw(Graphics graphics, PreviewCamera camera, float dpi, Font font)
    {
        if (!Pose.HasValue) return;
        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var outline = new Pen(Color.FromArgb(205, 12, 16, 23), 5 * dpi);
        foreach (var handle in Handles(camera, dpi))
        {
            Color color = _drag?.Axis == handle.Axis ? Color.Gold : Colors[handle.Axis];
            using var pen = new Pen(color, 2.5f * dpi);
            Vector2 end = handle.Center + handle.U;
            if (Rotate)
            {
                var points = new PointF[Segments];
                // Put the label on the outermost part of the ellipse, clear of the other rings.
                for (int j = 0; j < Segments; j++)
                {
                    var point = handle.Ring(MathF.Tau * j / Segments);
                    points[j] = PointAt(point);
                    if (j < Segments / 2 && Vector2.DistanceSquared(point, handle.Center) > Vector2.DistanceSquared(end, handle.Center))
                        end = point;
                }
                graphics.DrawPolygon(outline, points);
                graphics.DrawPolygon(pen, points);
            }
            else
            {
                graphics.DrawLine(outline, PointAt(handle.Center), PointAt(end));
                using var arrow = new AdjustableArrowCap(4, 6);
                pen.CustomEndCap = arrow;
                graphics.DrawLine(pen, PointAt(handle.Center), PointAt(end));
            }
            var label = end + Vector2.Normalize(end - handle.Center) * (12 * dpi);
            int half = (int)(9 * dpi);
            TextRenderer.DrawText(graphics, "XYZ"[handle.Axis].ToString(), font,
                new Rectangle((int)label.X - half, (int)label.Y - half, 2 * half, 2 * half),
                color, Color.FromArgb(24, 29, 38), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        graphics.Restore(state);

        static PointF PointAt(Vector2 point) => new(point.X, point.Y);
    }

    private Handle? Hit(Point point, PreviewCamera camera, float dpi)
    {
        Vector2 mouse = new(point.X, point.Y);
        Handle? nearest = null;
        float best = 7 * dpi;
        foreach (var handle in Handles(camera, dpi))
        {
            Vector2 a = Rotate ? handle.Ring(0) : handle.Center;
            for (int i = 1; i <= (Rotate ? Segments : 1); i++)
            {
                var b = Rotate ? handle.Ring(MathF.Tau * i / Segments) : handle.Center + handle.U;
                var line = b - a;
                float t = Math.Clamp(Vector2.Dot(mouse - a, line) / line.LengthSquared(), 0, 1);
                float distance = Vector2.Distance(mouse, a + t * line);
                if (distance < best)
                {
                    nearest = handle;
                    best = distance;
                }
                a = b;
            }
        }
        return nearest;
    }

    public bool Hover(Point point, PreviewCamera camera, float dpi) => Hit(point, camera, dpi).HasValue;

    public bool Begin(Point point, PreviewCamera camera, float dpi)
    {
        if (Pose is not { } pose || Hit(point, camera, dpi) is not { } handle) return false;
        _drag = handle;
        _start = pose;
        _down = new(point.X, point.Y);
        _lastAngle = handle.Angle(_down);
        _angle = 0;
        return true;
    }

    public bool BeginSurface(Point point, PreviewCamera camera, WaWMapScene scene, WaWPropPlacement prop,
        Vector3 grab, bool textured, WaWMapEnvironment? environment)
    {
        if (Pose is not { } pose || Rotate) return false;
        _start = pose;
        _camera = camera;
        _down = new(point.X, point.Y);
        // A click selects without building the surface index or changing the model's height.
        _surface = new(() => new WaWPropSurfaceDrag(scene, prop, grab, textured, environment));
        return true;
    }

    public void Move(Point point)
    {
        if (_surface != null)
        {
            if (!_surface.IsValueCreated && Math.Abs(point.X - _down.X) < SystemInformation.DragSize.Width / 2 &&
                Math.Abs(point.Y - _down.Y) < SystemInformation.DragSize.Height / 2) return;
            if (!new Rectangle(Point.Empty, _camera.Size).Contains(point)) return;
            var next = _surface.Value.Move(_camera.Ray(point), _start, Local, Step);
            if (next.HasValue && next != Pose) Changed?.Invoke(next.Value);
            return;
        }
        if (_drag is not { } handle) return;
        Vector2 mouse = new(point.X, point.Y);
        float delta;
        if (Rotate)
        {
            if (Vector2.DistanceSquared(mouse, handle.Center) < 4) return;
            float angle = handle.Angle(mouse);
            _angle += MathF.IEEERemainder(angle - _lastAngle, MathF.Tau);
            _lastAngle = angle;
            delta = _angle * (180 / MathF.PI);
        }
        else
        {
            // In perspective the pivot gets nearer or farther along an oblique axis.
            // Invert its screen displacement, stopping at the axis' vanishing point.
            float pixels = Vector2.Dot(mouse - _down, Vector2.Normalize(handle.U));
            float denominator = handle.PixelsPerUnit - pixels * handle.DepthRate;
            if (denominator <= 0) return;
            delta = pixels / denominator;
        }
        var pose = _start.Drag(handle.Axis, Local, Rotate, delta, Step);
        if (pose != Pose) Changed?.Invoke(pose);
    }

    public void Finish(bool cancel)
    {
        if (!Dragging) return;
        _drag = null;
        _surface = null;
        if (cancel) Changed?.Invoke(_start);
        else if (Pose != _start) Committed?.Invoke();
    }
}
