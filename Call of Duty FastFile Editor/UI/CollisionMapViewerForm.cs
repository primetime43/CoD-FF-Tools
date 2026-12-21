using FastFileLib;
using System.Drawing.Drawing2D;
using System.Numerics;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class CollisionMapViewerForm : Form
{
    public CollisionMapViewerForm(WaWAssetRange asset, byte[] zone)
    {
        Text = $"Collision Map – {asset.Name ?? $"0x{asset.StartOffset:X}"}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1050, 730);
        MinimumSize = new Size(640, 400);

        var preview = new CollisionMapPreviewControl(asset, zone) { Dock = DockStyle.Fill };
        Controls.Add(preview);
        Shown += (_, _) => preview.FocusViewport();
    }
}

internal sealed class CollisionMapPreviewControl : UserControl
{
    private readonly CollisionPreview _preview;

    public CollisionMapPreviewControl(WaWAssetRange asset, byte[] zone)
    {
        WaWCollisionMap map = asset.CollisionMap.GetValueOrDefault();
        bool hasGeometry = map.TryReadGeometry(zone, out var vertices, out var indices, out var brushes);
        var preview = new CollisionPreview(vertices, indices, brushes) { Dock = DockStyle.Fill };
        _preview = preview;
        var views = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Viewing angle" };
        views.Items.AddRange(["Top (XY)", "Front (XZ)", "Side (YZ)", "Isometric"]);
        views.SelectedIndex = 0;
        views.SelectedIndexChanged += (_, _) => preview.SetView(views.SelectedIndex);
        var fit = new ToolStripButton("Fit");
        fit.Click += (_, _) => preview.Fit();
        var mesh = new ToolStripButton("Mesh") { CheckOnClick = true, Checked = true, Enabled = indices.Length > 0 };
        mesh.CheckedChanged += (_, _) => preview.ShowMesh(mesh.Checked);
        var bounds = new ToolStripButton("Brush bounds")
        {
            CheckOnClick = true, Checked = indices.Length == 0, Enabled = brushes.Length > 0
        };
        bounds.CheckedChanged += (_, _) => preview.ShowBrushes(bounds.Checked);
        preview.ShowBrushes(bounds.Checked);
        preview.Fit();
        var toolbar = new ToolStrip(views, fit, new ToolStripSeparator(), mesh, bounds) { GripStyle = ToolStripGripStyle.Hidden };
        var status = new StatusStrip { SizingGrip = false };
        status.Items.Add(new ToolStripStatusLabel(hasGeometry
            ? $"{map.TriangleCount:N0} triangles  •  {map.BrushCount:N0} brushes  •  {map.StaticModelCount:N0} static models"
            : "Geometry could not be read from the zone."));
        status.Items.Add(new ToolStripStatusLabel("Drag to pan  •  Scroll to zoom") { Spring = true, TextAlign = ContentAlignment.MiddleRight });

        Controls.Add(preview);
        Controls.Add(toolbar);
        Controls.Add(status);
    }

    public void FocusViewport() => _preview.Focus();

    private sealed class CollisionPreview : Control
    {
        private readonly Vector3[] _vertices;
        private readonly ushort[] _indices;
        private readonly (Vector3 Minimum, Vector3 Maximum)[] _brushes;
        private Vector2[] _projected = [];
        private (Vector2 Minimum, Vector2 Maximum)[] _projectedBrushes = [];
        private (Vector2 Minimum, Vector2 Maximum) _meshBounds;
        private (Vector2 Minimum, Vector2 Maximum) _brushBounds;
        private Vector2 _center;
        private Vector2 _extent = Vector2.One;
        private float _zoom = 1;
        private Vector2 _pan;
        private Point _dragPoint;
        private bool _showMesh = true;
        private bool _showBrushes;

        public CollisionPreview(Vector3[] vertices, ushort[] indices, (Vector3 Minimum, Vector3 Maximum)[] brushes)
        {
            _vertices = vertices;
            _indices = indices;
            _brushes = brushes;
            DoubleBuffered = true;
            ResizeRedraw = true;
            TabStop = true;
            SetView(0);
        }

        public void ShowMesh(bool value) { _showMesh = value; Invalidate(); }
        public void ShowBrushes(bool value) { _showBrushes = value; Invalidate(); }

        public void Fit()
        {
            Vector2 min = new(float.PositiveInfinity);
            Vector2 max = new(float.NegativeInfinity);
            if (_showMesh && _indices.Length > 0)
            {
                min = _meshBounds.Minimum;
                max = _meshBounds.Maximum;
            }
            if (_showBrushes && _brushes.Length > 0)
            {
                min = Vector2.Min(min, _brushBounds.Minimum);
                max = Vector2.Max(max, _brushBounds.Maximum);
            }
            Vector2 size = max - min;
            if (IsFinite(size))
            {
                _center = min / 2 + max / 2;
                _extent = Vector2.Max(size, Vector2.One);
            }
            _zoom = 1;
            _pan = Vector2.Zero;
            Invalidate();
        }

        public void SetView(int view)
        {
            var min = new Vector2(float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity);
            _projected = new Vector2[_vertices.Length];
            for (int i = 0; i < _vertices.Length; i++)
            {
                _projected[i] = Project(_vertices[i], view);
            }
            foreach (ushort index in _indices)
                if (index < _projected.Length)
                    Include(_projected[index]);
            _meshBounds = (min, max);

            min = new(float.PositiveInfinity);
            max = new(float.NegativeInfinity);
            _projectedBrushes = new (Vector2, Vector2)[_brushes.Length];
            for (int i = 0; i < _brushes.Length; i++)
            {
                var (low, high) = _brushes[i];
                if (!(low.X <= high.X && low.Y <= high.Y && low.Z <= high.Z))
                    continue;
                var boundsMin = new Vector2(float.PositiveInfinity);
                var boundsMax = new Vector2(float.NegativeInfinity);
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector2 point = Project(new Vector3((corner & 1) == 0 ? low.X : high.X,
                        (corner & 2) == 0 ? low.Y : high.Y, (corner & 4) == 0 ? low.Z : high.Z), view);
                    boundsMin = Vector2.Min(boundsMin, point);
                    boundsMax = Vector2.Max(boundsMax, point);
                }
                _projectedBrushes[i] = (boundsMin, boundsMax);
                Include(boundsMin);
                Include(boundsMax);
            }

            _brushBounds = (min, max);
            Fit();

            void Include(Vector2 point)
            {
                if (!IsFinite(point))
                    return;
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(Color.FromArgb(25, 29, 35));

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_indices.Length == 0 && _brushes.Length == 0)
            {
                TextRenderer.DrawText(e.Graphics, "No collision geometry to display", Font, ClientRectangle, Color.Gainsboro,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            Vector2 origin = new Vector2(Width, Height) / 2 + _pan;
            float scale = Math.Min(Math.Max(1, Width - 32) / _extent.X,
                Math.Max(1, Height - 32) / _extent.Y) * _zoom;
            Vector2 Screen(Vector2 point) => (point - _center) * scale + origin;
            bool Visible(Vector2 min, Vector2 max) => max.X >= 0 && min.X <= Width && max.Y >= 0 && min.Y <= Height;

            if (_showMesh)
            {
                using var path = new GraphicsPath();
                using var pen = new Pen(Color.FromArgb(116, 151, 186));
                for (int i = 0; i < _indices.Length; i += 3)
                {
                    int a = _indices[i], b = _indices[i + 1], c = _indices[i + 2];
                    if (a >= _projected.Length || b >= _projected.Length || c >= _projected.Length)
                        continue;
                    Vector2 pa = Screen(_projected[a]), pb = Screen(_projected[b]), pc = Screen(_projected[c]);
                    if (!IsFinite(pa) || !IsFinite(pb) || !IsFinite(pc) ||
                        !Visible(Vector2.Min(pa, Vector2.Min(pb, pc)), Vector2.Max(pa, Vector2.Max(pb, pc))))
                        continue;
                    path.StartFigure();
                    path.AddLine(pa.X, pa.Y, pb.X, pb.Y);
                    path.AddLine(pb.X, pb.Y, pc.X, pc.Y);
                    path.CloseFigure();
                }
                if (path.PointCount > 0)
                    e.Graphics.DrawPath(pen, path);
            }

            if (_showBrushes)
            {
                using var pen = new Pen(Color.FromArgb(164, 233, 164, 75));
                foreach (var (min, max) in _projectedBrushes)
                {
                    Vector2 low = Screen(min), high = Screen(max);
                    Vector2 size = high - low;
                    if (IsFinite(low) && IsFinite(high) && size.X > 0 && size.Y > 0 && Visible(low, high))
                        e.Graphics.DrawRectangle(pen, low.X, low.Y, size.X, size.Y);
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                Focus();
                _dragPoint = e.Location;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!Capture)
                return;
            _pan += new Vector2(e.X - _dragPoint.X, e.Y - _dragPoint.Y);
            _dragPoint = e.Location;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
                Capture = false;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            float zoom = Math.Clamp(_zoom * MathF.Pow(1.2f, e.Delta / 120f), 0.1f, 32f);
            Vector2 cursor = new Vector2(e.X, e.Y) - new Vector2(Width, Height) / 2;
            _pan = cursor - (cursor - _pan) * (zoom / _zoom);
            _zoom = zoom;
            Invalidate();
        }

        private static Vector2 Project(Vector3 point, int view) => view switch
        {
            1 => new(point.X, -point.Z),
            2 => new(point.Y, -point.Z),
            3 => new((point.X - point.Y) * 0.866f, (point.X + point.Y) * 0.5f - point.Z),
            _ => new(point.X, -point.Y)
        };

        private static bool IsFinite(Vector2 point) => float.IsFinite(point.X) && float.IsFinite(point.Y);
    }
}
