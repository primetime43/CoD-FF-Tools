using System.Drawing.Drawing2D;
using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWClipInspector : Panel
{
    private sealed class Item(WaWPlayerClip brush, WaWClipState state)
    {
        public WaWPlayerClip Brush { get; } = brush;
        public WaWClipState State { get; } = state;
        public IReadOnlyList<Vector3> Points { get; } = brush.OutlinePoints(state);
        public PointF[] Hull = [];
        public int HullSize;
        public float Depth;
        public override string ToString() =>
            $"#{Brush.Index}   {Brush.Material}{(State.BlocksPlayers ? "" : "   ·   Passable")}{(Brush.Original != State ? " *" : "")}";
    }

    private readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Player clip filter" };
    private readonly TextBox _search = new() { PlaceholderText = "Brush number or material", AccessibleName = "Find player clip" };
    private readonly ListBox _list = new() { IntegralHeight = false, HorizontalScrollbar = true, AccessibleName = "Player collision brushes" };
    private readonly Label _status = new() { AutoSize = true };
    private readonly Label _info = new() { AutoSize = true };
    private readonly Label _message = new() { AutoSize = true };
    private readonly Button _toggle = new() { AutoSize = true };
    private readonly Button _focus = new() { Text = "Focus", AutoSize = true };
    private readonly Button _reset = new() { Text = "Reset brush", AutoSize = true };
    private readonly Button _apply = new() { Text = "Apply bounds", AutoSize = true };
    private readonly TextBox[] _fields = new TextBox[6];
    private readonly List<Item> _items = [];
    private CollisionMapPreviewControl.CollisionPreview _preview;
    private Item? Selected => _list.SelectedItem as Item;

    private readonly bool _readOnly;
    private readonly Action<Item, WaWClipState> _change;
    private readonly List<PointF> _points = [];
    private readonly record struct Face(int Axis, bool Maximum, Vector2 Center,
        Vector2 Direction, float PixelsPerUnit, float DepthRate);
    private readonly List<Face> _faces = [];
    private (Face Face, Vector2 Down, Item Start)? _drag;
    private Item? _previewItem;
    public bool Dragging => _drag.HasValue;
    public Action ReloadClips { get; }

    public WaWClipInspector(IReadOnlyList<WaWPlayerClip> clips, Func<WaWPlayerClip, WaWClipState> read,
        Action<WaWPlayerClip, WaWClipState>? stage, CollisionMapPreviewControl.CollisionPreview preview)
    {
        _preview = preview;
        _readOnly = stage == null;
        _toggle.Visible = _reset.Visible = !_readOnly;
        _change = Change;
        Dock = DockStyle.Right;
        Width = LogicalToDeviceUnits(290);
        Padding = new Padding(8);
        AutoScroll = true;
        var table = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 3 };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(32)));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        Controls.Add(table);
        _filter.Items.AddRange(["Player only", "All player clips"]);
        if (!_readOnly) _filter.Items.AddRange(["Resizable boxes", "Passable", "Pending edits"]);
        _filter.SelectedIndex = clips.Any(c => c.PlayerOnly) ? 0 : 1;
        _list.Height = Font.Height * 9;
        Full(_filter);
        Full(_search);
        Full(_status);
        Full(_list);
        Full(_info);
        Full(_toggle);
        int row = table.RowCount++;
        table.Controls.Add(new Label { Text = "Minimum", AutoSize = true }, 1, row);
        table.Controls.Add(new Label { Text = "Maximum", AutoSize = true }, 2, row);
        for (int i = 0; i < 3; i++)
        {
            row = table.RowCount++;
            table.Controls.Add(new Label { Text = "XYZ"[i].ToString(), AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            for (int j = 0; j < 2; j++)
            {
                var box = new TextBox { Dock = DockStyle.Top, AccessibleName = $"{(j == 0 ? "Minimum" : "Maximum")} {"XYZ"[i]}" };
                table.Controls.Add(box, j + 1, row);
                _fields[i + j * 3] = box;
            }
        }
        Full(_apply);
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([_focus, _reset]);
        Full(buttons);
        Full(_message);

        _filter.SelectedIndexChanged += (_, _) => RefreshList();
        _search.TextChanged += (_, _) => RefreshList();
        _list.SelectedIndexChanged += (_, _) => SelectBrush();
        _list.DoubleClick += (_, _) => FocusBrush();
        _focus.Click += (_, _) => FocusBrush();
        _reset.Click += (_, _) => { if (Selected is { } item) Change(item, item.Brush.Original); };
        _toggle.Click += (_, _) =>
        {
            if (Selected is { } item) Change(item, item.State with { BlocksPlayers = !item.State.BlocksPlayers });
        };
        _apply.Click += (_, _) =>
        {
            if (Selected is not { } item) return;
            Span<float> values = stackalloc float[6];
            for (int i = 0; i < values.Length; i++)
                if (!float.TryParse(_fields[i].Text, out values[i]) || !float.IsFinite(values[i]))
                {
                    _message.Text = "Enter a finite number for each coordinate.";
                    _fields[i].Focus();
                    return;
                }
            Change(item, item.State with { Minimum = new(values[..3]), Maximum = new(values[3..]) });
        };
        RefreshList();
        ReloadClips = RefreshList;
        VisibleChanged += (_, _) => { if (Visible) RefreshList(); };

        void Full(Control control)
        {
            if (control is Label) control.MaximumSize = new Size(Width - Padding.Horizontal - 20, 0);
            control.Dock = DockStyle.Top;
            table.Controls.Add(control, 0, table.RowCount++);
            table.SetColumnSpan(control, 3);
        }

        void FocusBrush()
        {
            if (Selected is { } item) _preview.FocusClip(item.State);
        }

        void Change(Item item, WaWClipState state)
        {
            try
            {
                if (stage == null) return;
                stage(item.Brush, state);
                _preview.FirstPerson?.ClearHit();
                RefreshList();
            }
            catch (InvalidDataException ex) { _message.Text = ex.Message; }
        }

        void RefreshList()
        {
            FinishDrag(cancel: true);
            var selected = Selected?.Brush;
            string query = _search.Text.Trim().TrimStart('#');
            _items.Clear();
            _list.BeginUpdate();
            _list.Items.Clear();
            int edits = 0;
            foreach (var brush in clips)
            {
                var state = read(brush);
                _preview.UpdateBrushBounds(brush.Index, state);
                if (state != brush.Original) edits++;
                bool show = _filter.SelectedIndex switch
                {
                    0 => brush.PlayerOnly,
                    2 => brush.CanResize,
                    3 => !state.BlocksPlayers,
                    4 => state != brush.Original,
                    _ => true
                };
                if (!show || query.Length != 0 && !brush.Index.ToString().Contains(query) &&
                    !brush.Material.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                _items.Add(new Item(brush, state));
            }
            _list.Items.AddRange(_items.ToArray());
            _list.SelectedIndex = _items.FindIndex(i => i.Brush == selected);
            _list.EndUpdate();
            _status.Text = _readOnly ? $"{_items.Count:N0} of {clips.Count:N0} clips  ·  Read-only" : $"{_items.Count:N0} shown   ·   {edits:N0} pending   ·   * unsaved";
            SelectBrush();
        }
    }

    // The viewer rebuilds its mesh when changing layers. Keep the same
    // inspector, search, filter and selection for the same collision map.
    public void BindPreview(CollisionMapPreviewControl.CollisionPreview preview)
    {
        if (_preview == preview) return;
        _preview = preview;
        ReloadClips();
    }

    public bool SelectBrush(int index)
    {
        if (!_items.Any(item => item.Brush.Index == index))
        {
            _search.Clear();
            _filter.SelectedIndex = 1;
        }
        int row = _items.FindIndex(item => item.Brush.Index == index);
        if (row < 0) return false;
        _list.SelectedIndex = row;
        _preview.Focus();
        return true;
    }

    private void SelectBrush()
    {
        FinishDrag(cancel: true);
        _faces.Clear();
        var item = Selected;
        _focus.Enabled = item != null;
        _toggle.Enabled = !_readOnly && item is { Brush.IsReadOnly: false };
        _reset.Enabled = item != null && item.State != item.Brush.Original;
        _apply.Visible = !_readOnly && item?.Brush.CanResize == true;
        _toggle.Text = item is { State.BlocksPlayers: false } ? "Restore player collision" : "Let players pass";
        _info.Text = _items.Count == 0 ? "No matching player clips. Try another filter."
            : item == null ? "Click a highlighted wall or select a brush. Click again to cycle through overlapping walls."
            : $"Brush #{item.Brush.Index}   ·   0x{item.Brush.Offset:X}   ·   {(item.State.BlocksPlayers ? "Blocking" : "Passable")}";
        _message.Text = _readOnly || item?.Brush.IsReadOnly == true ? "Orange outlines show player clip bounds. Sloped brushes may occupy only part of the box. Double-click to focus." :
            item == null ? "Orange blocks players. Blue is passable. Double-click a row to focus."
            : (item.Brush.CanResize ? "Drag a colored face handle within the loaded bounds. Esc cancels." :
                item.Brush.BoundsOnly ? "Only the bounding box is available." : "Bounds are read-only for this brush.")
                + " Other collision flags stay unchanged. Use File → Save As to keep a copy.";
        foreach (var field in _fields) field.ReadOnly = _readOnly || item?.Brush.CanResize != true;
        ShowBounds(item);
    }

    private void ShowBounds(Item? item)
    {
        for (int i = 0; i < 6; i++)
            _fields[i].Text = item == null ? "" : (i < 3 ? item.State.Minimum : item.State.Maximum)[i % 3].ToString("G");
        if (item != null) _preview.UpdateBrushBounds(item.Brush.Index, item.State);
        _preview.Invalidate();
    }

    private Face? Hit(Point point)
    {
        float radius = LogicalToDeviceUnits(10);
        Face? hit = null;
        foreach (var face in _faces)
        {
            float distance = Vector2.Distance(face.Center, new(point.X, point.Y));
            if (distance > radius) continue;
            radius = distance;
            hit = face;
        }
        return hit;
    }

    public bool Hover(Point point) => Hit(point).HasValue;

    public bool BeginDrag(Point point)
    {
        if (_readOnly || Selected is not { Brush.CanResize: true } start || Hit(point) is not { } face) return false;
        _drag = (face, new(point.X, point.Y), start);
        _previewItem = start;
        return true;
    }

    public void DragTo(Point point)
    {
        if (_drag is not { } drag) return;
        var (face, down, start) = drag;
        float pixels = Vector2.Dot(new Vector2(point.X, point.Y) - down, face.Direction);
        if (!PreviewCamera.TryAxisDelta(pixels, face.PixelsPerUnit, face.DepthRate, out float delta)) return;
        var state = start.Brush.ResizeFace(start.State, face.Axis, face.Maximum, delta);
        if (state == _previewItem?.State) return;
        _previewItem = new Item(start.Brush, state);
        ShowBounds(_previewItem);
    }

    public void FinishDrag(bool cancel)
    {
        if (_drag is not { } drag || _previewItem is not { } edited) return;
        _previewItem = null;
        _drag = null;
        _faces.Clear();
        ShowBounds(drag.Start);
        if (!cancel && drag.Start.State != edited.State) _change(drag.Start, edited.State);
    }

    public void Draw(Graphics graphics, PreviewCamera camera, float dpi)
    {
        using var active = new Pen(Color.FromArgb(185, 255, 154, 60), 1.3f);
        using var inactive = new Pen(Color.DeepSkyBlue, 1.6f) { DashStyle = DashStyle.Dash };
        using var highlight = new Pen(Color.Gold, 2.5f);
        using var fill = new SolidBrush(Color.FromArgb(76, Color.Gold));
        using var path = new GraphicsPath();
        var selected = Selected;
        _faces.Clear();
        foreach (var item in _items)
        {
            if (item == selected) continue;
            Project(item, camera);
            if (item.HullSize < 3) continue;
            Outline(item);
            graphics.DrawPath(item.State.BlocksPlayers ? active : inactive, path);
        }
        selected = _previewItem ?? selected;
        if (selected == null) return;
        Project(selected, camera);
        if (selected.HullSize >= 3)
        {
            Outline(selected);
            graphics.FillPath(fill, path);
            graphics.DrawPath(highlight, path);
            if (!_readOnly && selected.Brush.CanResize) DrawFaces(graphics, camera, selected.State, dpi);
        }

        void Outline(Item item)
        {
            path.Reset();
            for (int i = 1; i < item.HullSize; i++) path.AddLine(item.Hull[i - 1], item.Hull[i]);
            path.CloseFigure();
        }
    }

    private void DrawFaces(Graphics graphics, PreviewCamera camera, WaWClipState state, float dpi)
    {
        var midpoint = (state.Minimum + state.Maximum) * 0.5f;
        using var line = new Pen(Color.Black, 2 * dpi);
        using var brush = new SolidBrush(Color.White);
        for (int i = 0; i < 6; i++)
        {
            int axis = i % 3;
            bool maximum = i >= 3;
            var position = midpoint;
            position[axis] = (maximum ? state.Maximum : state.Minimum)[axis];
            var relative = position - camera.Eye.GetValueOrDefault();
            float depth = camera.Eye.HasValue ? Vector3.Dot(relative, camera.Depth) : 1;
            if (depth < 1) continue;
            var unit = Vector3.Zero;
            unit[axis] = 1;
            var direction = camera.AxisDirection(relative, depth, unit, out float rate);
            float length = direction.Length();
            if (length < 0.12f) continue;
            direction /= length;
            float scale = camera.Scale / depth;
            var anchor = camera.Origin + (camera.Plane(relative) - camera.Center) * scale;
            var center = anchor + direction * ((maximum ? 20 : -20) * dpi);
            float radius = 7 * dpi;
            if (center.X < -radius || center.Y < -radius || center.X > camera.Size.Width + radius ||
                center.Y > camera.Size.Height + radius) continue;
            _faces.Add(new(axis, maximum, center, direction, scale * length, rate));
            bool moving = _drag is { } drag && drag.Face.Axis == axis && drag.Face.Maximum == maximum;
            brush.Color = moving ? Color.Gold : axis switch { 0 => Color.Salmon, 1 => Color.LightGreen, _ => Color.LightSkyBlue };
            line.Color = brush.Color;
            graphics.DrawLine(line, anchor.X, anchor.Y, center.X, center.Y);
            var rect = Rectangle.Round(new RectangleF(center.X - 10 * dpi, center.Y - radius, 20 * dpi, radius * 2));
            graphics.FillRectangle(brush, rect);
            graphics.DrawRectangle(Pens.Black, rect);
            TextRenderer.DrawText(graphics, $"{"XYZ"[axis]}{(maximum ? "+" : "−")}", Font, rect, Color.Black,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    public void Pick(Point location)
    {
        var hits = _items.Where(ContainsPoint).OrderByDescending(i => i.Depth).ToList();
        if (hits.Count == 0) _list.ClearSelected();
        else _list.SelectedItem = hits[(hits.FindIndex(i => i == Selected) + 1) % hits.Count];

        bool ContainsPoint(Item item)
        {
            for (int i = 0; i < item.HullSize; i++)
                if (Cross(item.Hull[i], item.Hull[(i + 1) % item.HullSize], location) < 0) return false;
            return item.HullSize >= 3;
        }
    }

    private void Project(Item item, PreviewCamera camera)
    {
        _points.Clear();
        item.HullSize = 0;
        item.Depth = float.NegativeInfinity;
        var eye = camera.Eye.GetValueOrDefault();
        bool perspective = camera.Eye.HasValue;
        foreach (var vertex in item.Points)
        {
            var relative = vertex - eye;
            float depth = Vector3.Dot(relative, camera.Depth);
            if (perspective && depth < 1) continue;
            Add(relative, perspective ? depth : 1);
            item.Depth = Math.Max(item.Depth, perspective ? -depth : depth);
        }
        if (_points.Count == 0) return;
        if (perspective && _points.Count < item.Points.Count)
        {
            // Clip against the GPU near plane before projecting. For a convex brush
            // all chords lie inside it, so the hull keeps just the boundary crossings.
            foreach (var vertex in item.Points)
            {
                var a = vertex - eye;
                float z = Vector3.Dot(a, camera.Depth);
                if (z >= 1) continue;
                foreach (var other in item.Points)
                {
                    var b = other - eye;
                    float end = Vector3.Dot(b, camera.Depth);
                    if (end > 1) Add(Vector3.Lerp(a, b, (1 - z) / (end - z)), 1);
                }
            }
            item.Depth = -1;
        }
        void Add(Vector3 relative, float divisor)
        {
            var p = camera.Origin + (camera.Plane(relative) - camera.Center) * (camera.Scale / divisor);
            _points.Add(new(p.X, p.Y));
        }

        var points = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_points);
        points.Sort(static (a, b) => a.X == b.X ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        if (item.Hull.Length < points.Length * 2) item.Hull = new PointF[points.Length * 2];
        var hull = item.Hull;
        int n = 0;
        foreach (var point in points)
        {
            while (n >= 2 && Cross(hull[n - 2], hull[n - 1], point) <= 0) n--;
            hull[n++] = point;
        }
        int split = n;
        for (int i = points.Length - 2; i >= 0; i--)
        {
            while (n > split && Cross(hull[n - 2], hull[n - 1], points[i]) <= 0) n--;
            hull[n++] = points[i];
        }
        item.HullSize = n - 1;
    }

    private static float Cross(PointF a, PointF b, PointF c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
}
