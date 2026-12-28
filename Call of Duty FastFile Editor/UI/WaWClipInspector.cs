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
        private PointF[]? _hull;
        public PointF[] Hull => _hull ??= new PointF[Points.Count * 2];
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
    private readonly CollisionMapPreviewControl.CollisionPreview _preview;
    private Item? Selected => _list.SelectedItem as Item;

    public WaWClipInspector(IReadOnlyList<WaWPlayerClip> clips, Func<WaWPlayerClip, WaWClipState> read,
        Action<WaWPlayerClip, WaWClipState> stage, CollisionMapPreviewControl.CollisionPreview preview)
    {
        _preview = preview;
        Dock = DockStyle.Right;
        Width = LogicalToDeviceUnits(290);
        Padding = new Padding(8);
        AutoScroll = true;
        var table = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 3 };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(32)));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        Controls.Add(table);
        _filter.Items.AddRange(["Player only", "All player clips", "Resizable boxes", "Passable", "Pending edits"]);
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

        void Full(Control control)
        {
            if (control is Label) control.MaximumSize = new Size(Width - Padding.Horizontal - 20, 0);
            control.Dock = DockStyle.Top;
            table.Controls.Add(control, 0, table.RowCount++);
            table.SetColumnSpan(control, 3);
        }

        void FocusBrush()
        {
            if (Selected is { } item) preview.FocusClip(item.State);
        }

        void Change(Item item, WaWClipState state)
        {
            try
            {
                stage(item.Brush, state);
                RefreshList();
            }
            catch (InvalidDataException ex) { _message.Text = ex.Message; }
        }

        void RefreshList()
        {
            var selected = Selected?.Brush;
            string query = _search.Text.Trim().TrimStart('#');
            _items.Clear();
            _list.BeginUpdate();
            _list.Items.Clear();
            int edits = 0;
            foreach (var brush in clips)
            {
                var state = read(brush);
                preview.UpdateBrushBounds(brush.Index, state);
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
            _status.Text = $"{_items.Count:N0} shown   ·   {edits:N0} pending   ·   * unsaved";
            SelectBrush();
        }
    }

    private void SelectBrush()
    {
        var item = Selected;
        _focus.Enabled = _toggle.Enabled = item != null;
        _reset.Enabled = item != null && item.State != item.Brush.Original;
        _apply.Visible = item?.Brush.CanResize == true;
        _toggle.Text = item is { State.BlocksPlayers: false } ? "Restore player collision" : "Let players pass";
        _info.Text = _items.Count == 0 ? "No matching player clips. Try another filter."
            : item == null ? "Click a highlighted wall or select a brush. Click again to cycle through overlapping walls."
            : $"Brush #{item.Brush.Index}   ·   0x{item.Brush.Offset:X}   ·   {(item.State.BlocksPlayers ? "Blocking" : "Passable")}";
        _message.Text = item == null ? "Orange blocks players. Blue is passable. Double-click a row to focus."
            : (item.Brush.CanResize ? "Keep the box inside its loaded bounds." :
                item.Brush.BoundsOnly ? "Only the bounding box is available." : "Bounds are read-only for this brush.")
                + " Other collision flags stay unchanged. Use File → Save As to keep a copy.";
        for (int i = 0; i < 6; i++)
        {
            _fields[i].ReadOnly = item?.Brush.CanResize != true;
            _fields[i].Text = item == null ? "" : (i < 3 ? item.State.Minimum : item.State.Maximum)[i % 3].ToString("G");
        }
        _preview.Invalidate();
    }

    public void Draw(Graphics graphics, Func<Vector3, Vector3> project)
    {
        using var active = new Pen(Color.FromArgb(185, 255, 154, 60), 1.3f);
        using var inactive = new Pen(Color.DeepSkyBlue, 1.6f) { DashStyle = DashStyle.Dash };
        using var highlight = new Pen(Color.Gold, 2.5f);
        using var fill = new SolidBrush(Color.FromArgb(76, Color.Gold));
        using var path = new GraphicsPath();
        var selected = Selected;
        foreach (var item in _items)
        {
            Project(item, project);
            if (item.HullSize < 3 || item == selected) continue;
            Outline(item);
            graphics.DrawPath(item.State.BlocksPlayers ? active : inactive, path);
        }
        if (selected is { HullSize: >= 3 })
        {
            Outline(selected);
            graphics.FillPath(fill, path);
            graphics.DrawPath(highlight, path);
        }

        void Outline(Item item)
        {
            path.Reset();
            for (int i = 1; i < item.HullSize; i++) path.AddLine(item.Hull[i - 1], item.Hull[i]);
            path.CloseFigure();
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

    // Orthographic projection preserves convexity. The projected vertex hull
    // gives the silhouette even for sloped brushes with extra clipping planes.
    private static void Project(Item item, Func<Vector3, Vector3> project)
    {
        Span<PointF> points = stackalloc PointF[item.Points.Count];
        item.Depth = float.NegativeInfinity;
        for (int i = 0; i < points.Length; i++)
        {
            var p = project(item.Points[i]);
            points[i] = new(p.X, p.Y);
            item.Depth = Math.Max(item.Depth, p.Z);
        }
        points.Sort(static (a, b) => a.X == b.X ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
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
