using System.Drawing.Drawing2D;
using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWXAnimPreview(WaWXAnimPose pose, int frameCount) : UserControl
{
    private WaWXAnimRig? rig;
    private WaWXAnimMesh? mesh;
    private Vector3[] joints = [];
    private Quaternion[] rotations = [];
    private bool showBones;
    private bool playing;
    private int view;
    private RectangleF bounds;
    private PointF[] trail = [];
    private bool rootMotion = true;
    private bool followRoot = true;
    private float frame;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DoubleBuffered = true;
        ResizeRedraw = true;
        Fit();
    }

    public void SetRig(WaWXAnimRig? value, WaWXAnimMesh? geometry)
    {
        mesh?.Dispose();
        mesh = geometry;
        rig = value;
        joints = new Vector3[rig?.Bones.Count ?? 0];
        rotations = new Quaternion[joints.Length];
        Fit();
    }

    public void SetShowBones(bool value) { showBones = value; Invalidate(); }

    public void SetPlaying(bool value) { playing = value; Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            mesh?.Dispose();
        base.Dispose(disposing);
    }

    public void SetView(int value)
    {
        view = value;
        Fit();
    }

    public void SetRootMotion(bool value)
    {
        rootMotion = value;
        Fit();
    }

    public void SetFollowRoot(bool value)
    {
        followRoot = value;
        Fit();
    }

    public void SetFrame(float value)
    {
        frame = value;
        Invalidate();
    }

    private PointF Project(Vector3 point) => view switch
    {
        1 => new PointF(point.X, -point.Z),
        2 => new PointF(point.Y, -point.Z),
        3 => new PointF(point.X, -point.Y),
        _ => new PointF((point.X - point.Y) * .7071f, (point.X + point.Y) * .4082f - point.Z * .8165f)
    };

    private Vector3 ProjectMesh(Vector3 point)
    {
        PointF plane = Project(point);
        float depth = view switch
        {
            1 => -point.Y,
            2 => point.X,
            3 => point.Z,
            _ => (point.X + point.Y + point.Z) * .57735f
        };
        return new Vector3(plane.X, plane.Y, depth);
    }

    private void Fit()
    {
        const int samples = 25;
        var min = new Vector2(float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity);
        trail = rootMotion && pose.HasRootMotion && (rig == null || !followRoot) ? new PointF[samples] : [];
        for (int i = 0; i < samples; i++)
        {
            float sample = frameCount * i / (float)(samples - 1);
            if (trail.Length > 0)
            {
                trail[i] = Project(pose.SampleRoot(sample).Translation ?? Vector3.Zero);
                Include(trail[i]);
            }
            if (rig != null)
            {
                var origin = ViewOrigin(sample);
                rig.Sample(pose, sample, rootMotion, joints, rotations);
                if (mesh != null)
                {
                    mesh.Update(rig.Bones, joints, rotations, origin, ProjectMesh);
                    foreach (var vertex in mesh.Projected)
                        Include(new PointF(vertex.X, vertex.Y));
                }
                else
                {
                    foreach (var joint in joints)
                        Include(Project(joint - origin));
                }
            }
        }
        bounds = float.IsFinite(min.X) && float.IsFinite(max.X)
            ? new RectangleF(min.X, min.Y, Math.Max(1, max.X - min.X), Math.Max(1, max.Y - min.Y))
            : RectangleF.Empty;
        Invalidate();

        void Include(PointF point)
        {
            var vector = new Vector2(point.X, point.Y);
            min = Vector2.Min(min, vector);
            max = Vector2.Max(max, vector);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.Clear(CollisionSurfaceRenderer.Background);
        if (bounds.IsEmpty || ClientSize.Width < 64 || ClientSize.Height < 64)
        {
            if (bounds.IsEmpty)
                TextRenderer.DrawText(g, "No matching skeleton in this preview. Open a model file to continue.",
                    Font, ClientRectangle, Color.Gainsboro,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = Math.Min((ClientSize.Width - 54) / bounds.Width, (ClientSize.Height - 54) / bounds.Height);
        var center = new PointF(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        PointF Screen(PointF point) => new(ClientSize.Width / 2f + (point.X - center.X) * scale,
            ClientSize.Height / 2f + (point.Y - center.Y) * scale);
        var origin = ViewOrigin(frame);
        if (rig != null)
        {
            rig.Sample(pose, frame, rootMotion, joints, rotations);
            if (mesh != null)
            {
                mesh.Update(rig.Bones, joints, rotations, origin, ProjectMesh);
                mesh.Draw(g, ClientSize, new Vector2(center.X, center.Y), scale, playing);
            }
        }
        if (trail.Length > 0)
        {
            using var path = new Pen(Color.FromArgb(117, 132, 155), 1.5f) { DashStyle = DashStyle.Dash };
            g.DrawLines(path, trail.Select(Screen).ToArray());
            PointF root = Screen(Project(pose.SampleRoot(frame).Translation ?? Vector3.Zero));
            g.FillEllipse(Brushes.Gold, root.X - 4, root.Y - 4, 8, 8);
            if (rig == null)
            {
                Quaternion rotation = pose.SampleRoot(frame).Rotation ?? Quaternion.Identity;
                Vector3 forward = Vector3.Transform(Vector3.UnitX, rotation);
                PointF direction = Project(forward);
                float length = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
                if (length > .01f)
                {
                    using var heading = new Pen(Color.Gold, 2);
                    g.DrawLine(heading, root, new PointF(root.X + direction.X * 22 / length, root.Y + direction.Y * 22 / length));
                }
            }
        }
        if (rig == null || mesh != null && !showBones)
            return;
        var points = joints.Select(bone => Screen(Project(bone - origin))).ToArray();
        using var segment = new Pen(Color.FromArgb(141, 207, 251), 2);
        using var joint = new SolidBrush(Color.FromArgb(204, 234, 255));
        for (int i = 0; i < points.Length; i++)
        {
            if (rig.Bones[i].Parent is int parent)
                g.DrawLine(segment, points[parent], points[i]);
            g.FillEllipse(joint, points[i].X - 2, points[i].Y - 2, 4, 4);
        }
    }

    private Vector3 ViewOrigin(float sample) => rootMotion && followRoot
        ? pose.SampleRoot(sample).Translation ?? Vector3.Zero : Vector3.Zero;
}
