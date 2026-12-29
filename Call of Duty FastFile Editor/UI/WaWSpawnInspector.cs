using System.Numerics;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWSpawnInspector : UserControl
{
    private readonly IReadOnlyList<MapEntity> _entities;
    private readonly Func<(string File, string Text)[]> _scripts;
    private readonly Action _clear, _redraw;
    private readonly Action<Vector3> _center;
    private readonly WaWCollisionMap? _map;
    private readonly byte[] _zone;
    private readonly ComboBox _group = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Spawn zone or group", DropDownWidth = 340 };
    private readonly ListBox _points = new() { Dock = DockStyle.Fill, HorizontalScrollbar = true, IntegralHeight = false, AccessibleName = "Spawn points" };
    private readonly ListBox _rules = new() { Dock = DockStyle.Fill, HorizontalScrollbar = true, IntegralHeight = false, AccessibleName = "Activation conditions" };
    private readonly Label _counts = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly TextBox _details = new() { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly CheckBox _zombies = Toggle("Zombies"), _risers = Toggle("Risers"), _dogs = Toggle("Dogs"),
        _bounds = Toggle("Zone bounds"), _doors = Toggle("Triggers"), _labels = Toggle("Zone names");
    private readonly Button _move = new() { AutoSize = true, Text = "Move", Enabled = false };
    private readonly Button _focus = new() { AutoSize = true, Text = "Focus", Enabled = false };
    private readonly Button _source = new() { AutoSize = true, Text = "Open script", Enabled = false };
    private (string File, string Text)[]? _snapshot;
    private int _revision;
    private bool _updating;
    private WaWZombieSpawns _data = new([], []);
    private WaWSpawnZone? Selected => _group.SelectedIndex > 0 ? _data.Zones[_group.SelectedIndex - 1] : null;
    private readonly List<(WaWSpawnZone Zone, WaWSpawnPoint Point)> _visible = [];
    private readonly Dictionary<int, Vector3[]> _boxes = [];
    private readonly Dictionary<int, Vector3> _locations = [];
    private readonly HashSet<int> _gates = [];
    private int? _highlight;
    private static CheckBox Toggle(string text) => new() { Text = text, AutoSize = true, Checked = true };

    public WaWSpawnInspector(IReadOnlyList<MapEntity> entities, WaWCollisionMap? map, byte[] zone,
        Func<(string File, string Text)[]> scripts, Action<string, int> open, Action<Vector3> center,
        Action<MapEntity> move, Action clear, Action redraw)
    {
        _entities = entities;
        _scripts = scripts;
        _center = center;
        _clear = clear;
        _redraw = redraw;
        _map = map;
        _zone = zone;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(7), AutoScroll = true };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        Controls.Add(layout);
        void Row(Control control, int height = 0, int share = 0)
        {
            layout.RowStyles.Add(share > 0 ? new RowStyle(SizeType.Percent, share) :
                height > 0 ? new RowStyle(SizeType.Absolute, height) : new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control, 0, layout.RowCount++);
        }
        static FlowLayoutPanel Flow(params Control[] controls)
        {
            var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
            row.Controls.AddRange(controls);
            return row;
        }
        Row(new Label { Text = "Zombie spawns", AutoSize = true, Padding = new Padding(0, 4, 0, 4) });
        Row(_group);
        Row(BuildLegend());
        Row(_counts, 36);
        Row(_points, share: 52);
        Row(Flow(_focus, _move, _source));
        Row(new Label { Text = "Activation conditions", AutoSize = true });
        Row(_rules, share: 48);
        Row(_details, 112);
        foreach (var box in new[] { _zombies, _risers, _dogs, _bounds, _doors })
            box.CheckedChanged += (_, _) => Refill();
        _labels.CheckedChanged += (_, _) => _redraw();
        _group.SelectedIndexChanged += (_, _) => Refill();
        _points.SelectedIndexChanged += (_, _) =>
        {
            if (_updating || _points.SelectedIndex < 0) return;
            if (Selected == null)
            {
                SelectPoint(_visible[_points.SelectedIndex]);
                return;
            }
            _clear();
            _rules.ClearSelected();
            DescribePoint();
        };
        _rules.SelectedIndexChanged += (_, _) =>
        {
            if (_updating || Rule is not { } rule) return;
            _clear();
            _points.ClearSelected();
            _highlight = rule.Trigger;
            _focus.Enabled = rule.Trigger.HasValue;
            _move.Enabled = false;
            _source.Enabled = rule.File != null;
            _details.Text = rule.Description + (rule.File != null ? $"\r\n{rule.File} · line {rule.Line}" :
                rule.Trigger is int gate ? $"\r\nTrigger at {_entities[gate].Properties.GetValueOrDefault("origin")}" : "");
            _redraw();
        };
        _source.Click += (_, _) => { if (Rule is { File: { } file } rule) open(file, rule.Offset); };
        _focus.Click += (_, _) => { if (_highlight is int i && _entities[i].TryGetOrigin(out var pos)) _center(pos); };
        _move.Click += (_, _) => { if (_points.SelectedIndex >= 0 && _highlight is int i) move(_entities[i]); };
        _points.DoubleClick += (_, _) => _focus.PerformClick();
        _rules.DoubleClick += (_, _) => { if (_source.Enabled) _source.PerformClick(); else _focus.PerformClick(); };
    }

    private static readonly Color ZoneColor = Color.Turquoise;
    private static readonly Brush TriggerBrush = Brushes.Gold, SelectionBrush = Brushes.White;
    private static Brush SpawnBrush(WaWSpawnKind kind) => kind switch
    {
        WaWSpawnKind.Zombie => Brushes.DarkOrange,
        WaWSpawnKind.Riser => Brushes.Violet,
        _ => Brushes.DeepSkyBlue
    };

    private static Pen ActivationArrow(float width) => new(TriggerBrush, width) { EndCap = System.Drawing.Drawing2D.LineCap.ArrowAnchor };

    private Control BuildLegend()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty,
            ColumnCount = 4, RowCount = 4, AccessibleName = "Spawn map legend" };
        for (int i = 0; i < 2; i++)
        {
            grid.ColumnStyles.Add(new(SizeType.AutoSize));
            grid.ColumnStyles.Add(new(SizeType.Percent, 50));
        }
        for (int i = 0; i < 4; i++) grid.RowStyles.Add(new(SizeType.AutoSize));
        Add(0, 0, _zombies, g => DrawDot(g, SpawnBrush(WaWSpawnKind.Zombie), false, 9, 9, 1.25f));
        Add(2, 0, _risers, g => DrawDot(g, SpawnBrush(WaWSpawnKind.Riser), false, 9, 9, 1.25f));
        Add(0, 1, _dogs, g => DrawDot(g, SpawnBrush(WaWSpawnKind.Dog), false, 9, 9, 1.25f));
        Add(2, 1, _doors, g => DrawDot(g, TriggerBrush, true, 9, 9, 1.25f));
        Add(0, 2, _bounds, g =>
        {
            using var outline = new Pen(ZoneColor, 1.5f);
            g.DrawRectangle(outline, 2, 4, 13, 10);
        });
        Add(2, 2, _labels, g => g.DrawString("Aa", SystemFonts.DefaultFont, SelectionBrush, 0, 1));
        Add(0, 3, new Label { Text = "Selected", AutoSize = true }, g =>
        {
            using var ring = new Pen(SelectionBrush, 2);
            g.DrawEllipse(ring, 3, 3, 12, 12);
        });
        Add(2, 3, new Label { Text = "Activation link", AutoSize = true }, g =>
        {
            using var arrow = ActivationArrow(2.5f);
            g.DrawLine(arrow, 2, 9, 16, 9);
        });
        return grid;

        void Add(int column, int row, Control label, Action<Graphics> draw)
        {
            var icon = new Panel { Size = new Size(18, 18), Anchor = AnchorStyles.Left, Margin = new Padding(3, 2, 1, 2) };
            icon.Paint += (_, e) =>
            {
                var g = e.Graphics;
                g.Clear(Color.FromArgb(21, 28, 37));
                g.ScaleTransform(icon.Width / 18f, icon.Height / 18f);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                draw(g);
            };
            if (label is CheckBox box)
            {
                icon.Cursor = Cursors.Hand;
                icon.Click += (_, _) => box.Checked = !box.Checked;
            }
            label.Anchor = AnchorStyles.Left;
            grid.Controls.Add(icon, column, row);
            grid.Controls.Add(label, column + 1, row);
        }
    }

    private WaWSpawnCondition? Rule => _rules.SelectedIndex >= 0 && Selected is { } zone ? zone.Conditions[_rules.SelectedIndex] : null;

    public async void Reload()
    {
        var scripts = _scripts();
        if (_snapshot != null && _snapshot.SequenceEqual(scripts))
        {
            if (_points.SelectedIndex >= 0) DescribePoint();
            RefreshBounds();
            return;
        }
        _snapshot = scripts;
        int revision = ++_revision;
        _counts.Text = "Reading spawn conditions…";
        var fields = _entities.Select(e => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(
            e.Properties, StringComparer.OrdinalIgnoreCase)).ToArray();
        try
        {
            var data = await Task.Run(() => WaWZombieSpawns.Read(fields, scripts));
            if (IsDisposed || Disposing || revision != _revision) return;
            string? previous = Selected?.Name;
            _updating = true;
            _data = data;
            _group.Items.Clear();
            _group.Items.Add("All spawn points");
            foreach (var z in data.Zones)
                _group.Items.Add($"{(z.Volumes.Count == 0 ? "Group" : "Zone")} · {z.Name} ({z.Points.Count})");
            int index = data.Zones.TakeWhile(z => z.Name != previous).Count();
            _group.SelectedIndex = index < data.Zones.Count ? index + 1 : 0;
            _updating = false;
            Refill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or ArgumentException)
        {
            if (IsDisposed || revision != _revision) return;
            _snapshot = null;
            _updating = false;
            _counts.Text = "Unable to read spawn conditions.";
            _details.Text = ex.Message;
        }
    }

    private void Refill()
    {
        if (_updating || IsDisposed || Disposing) return;
        _updating = true;
        _clear();
        _visible.Clear();
        _gates.Clear();
        _highlight = null;
        _focus.Enabled = _move.Enabled = _source.Enabled = false;
        _points.BeginUpdate();
        _rules.BeginUpdate();
        _points.Items.Clear();
        _rules.Items.Clear();
        foreach (var z in _data.Zones)
        {
            if (Selected != null && Selected != z) continue;
            foreach (var p in z.Points)
            {
                if (!(p.Kind switch { WaWSpawnKind.Zombie => _zombies.Checked, WaWSpawnKind.Riser => _risers.Checked, _ => _dogs.Checked })) continue;
                _visible.Add((z, p));
                _points.Items.Add($"{p.Kind}  #{p.Entity}  ·  {p.Group}");
            }
            if (_doors.Checked)
                _gates.UnionWith(z.Conditions.Where(c => c.Trigger.HasValue).Select(c => c.Trigger!.Value));
        }
        if (Selected != null)
            foreach (var rule in Selected.Conditions)
                _rules.Items.Add(rule.Trigger is int i ? $"#{i} · {rule.Description}" : rule.Description);
        _points.EndUpdate();
        _rules.EndUpdate();
        _gates.RemoveWhere(i => !_entities[i].TryGetOrigin(out _));
        RefreshBounds();
        _details.Text = (Selected == null ? "Select a zone or click a spawn to see its rules." :
            Selected.Conditions.Count == 0 ? "No activation link verified in this FastFile." : "Select a rule to inspect its source or focus a trigger.") +
            "\r\nStatic links only. Scripts can change them at runtime.";
        _updating = false;
        _redraw();
    }

    private void DescribePoint()
    {
        var (z, p) = _visible[_points.SelectedIndex];
        var entity = _entities[p.Entity];
        _highlight = p.Entity;
        _source.Enabled = false;
        _focus.Enabled = _move.Enabled = true;
        _details.Text = $"{p.Kind} · {z.Name}\r\n{p.Group}\r\nOrigin {entity.Properties.GetValueOrDefault("origin")} · 0x{entity.SourceOffset:X}\r\n" +
            (z.Conditions.Count == 0 ? "No verified activation link." : "Select a rule below Activation conditions to inspect it.");
        _redraw();
    }

    private void RefreshBounds()
    {
        // Resolve the current pending origins once per refresh, outside the camera's paint loop.
        _locations.Clear();
        foreach (var zone in _data.Zones)
        {
            foreach (int i in zone.Volumes) Cache(i);
            foreach (var p in zone.Points) Cache(p.Entity);
            foreach (var c in zone.Conditions)
                if (c.Trigger is int i) Cache(i);
        }
        void Cache(int i)
        {
            if (_entities[i].TryGetOrigin(out var position)) _locations[i] = position;
        }
        _boxes.Clear();
        if (_bounds.Checked && _map?.Data?.Submodels is { Complete: true } models)
        {
            var transforms = WaWMapEntities.BrushTransforms(_entities.Select(e => e.Properties));
            foreach (var z in _data.Zones)
            {
                if (Selected != null && Selected != z) continue;
                foreach (int index in z.Volumes)
                {
                    var model = _entities[index].Properties.GetValueOrDefault("model");
                    if (model == null || !model.StartsWith('*') || !int.TryParse(model.AsSpan(1), out int n) ||
                        !transforms.TryGetValue(n, out var transform) || n >= models.Count) continue;
                    var b = models.Read(_zone, n);
                    var vertices = new Vector3[8];
                    for (int j = 0; j < 8; j++)
                        vertices[j] = Vector3.Transform(new((j & 1) == 0 ? b.Min.X : b.Max.X,
                            (j & 2) == 0 ? b.Min.Y : b.Max.Y, (j & 4) == 0 ? b.Min.Z : b.Max.Z), transform);
                    _boxes[index] = vertices;
                }
            }
        }
        _counts.Text = $"{_visible.Count} points · {_boxes.Count} bounds · {_gates.Count} triggers" +
            (_data.SkippedScripts.Count > 0 ? $"\r\n{_data.SkippedScripts.Count} scripts skipped" : "");
    }

    public bool Pick(Point mouse, PreviewCamera camera, float dpi)
    {
        if (_updating) return false;
        float best = 81 * dpi * dpi;
        int picked = -1;
        foreach (int index in _gates)
        {
            if (!Project(index, camera, out var xy)) continue;
            float distance = Vector2.DistanceSquared(xy, new(mouse.X, mouse.Y));
            if (distance >= best) continue;
            best = distance;
            picked = index;
        }
        int row = -1;
        for (int i = 0; i < _visible.Count; i++)
        {
            if (!Project(_visible[i].Point.Entity, camera, out var xy)) continue;
            float distance = Vector2.DistanceSquared(xy, new(mouse.X, mouse.Y));
            if (distance >= best) continue;
            best = distance;
            row = i;
        }
        if (row >= 0) SelectPoint(_visible[row]);
        else if (picked >= 0)
        {
            if (Selected == null)
                _group.SelectedIndex = _data.Zones.TakeWhile(z => !z.Conditions.Any(c => c.Trigger == picked)).Count() + 1;
            if (Selected != null) _rules.SelectedIndex = Selected.Conditions.TakeWhile(c => c.Trigger != picked).Count();
        }
        else return false;
        return true;
    }

    private void SelectPoint((WaWSpawnZone Zone, WaWSpawnPoint Point) choice)
    {
        if (Selected == null) _group.SelectedIndex = _data.Zones.TakeWhile(z => z != choice.Zone).Count() + 1;
        _points.SelectedIndex = _visible.IndexOf(choice);
    }

    private bool Project(int index, PreviewCamera camera, out Vector2 point)
    {
        point = default;
        if (!_locations.TryGetValue(index, out var p)) return false;
        var relative = p - camera.Eye.GetValueOrDefault();
        float depth = camera.Eye.HasValue ? Vector3.Dot(relative, camera.Depth) : 1;
        if (depth < 1) return false;
        point = camera.Origin + (camera.Plane(relative) - camera.Center) * (camera.Scale / depth);
        return point.X >= -10 && point.Y >= -10 && point.X <= camera.Size.Width + 10 && point.Y <= camera.Size.Height + 10;
    }

    private static void DrawDot(Graphics g, Brush color, bool square, float x, float y, float dpi)
    {
        float r = (square ? 4 : 4.5f) * dpi;
        var rect = new RectangleF(x - r, y - r, r * 2, r * 2);
        if (square) { g.FillRectangle(color, rect); g.DrawRectangle(Pens.Black, rect.X, rect.Y, rect.Width, rect.Height); }
        else { g.FillEllipse(color, rect); g.DrawEllipse(Pens.Black, rect); }
    }

    public void Draw(Graphics g, PreviewCamera camera, float dpi)
    {
        if (_updating) return;
        var state = g.Save();
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var pen = new Pen(Color.FromArgb(Selected == null ? 95 : 205, ZoneColor), dpi * (Selected == null ? 1 : 1.6f));
        foreach (var box in _boxes.Values)
            for (int i = 0; i < 8; i++)
                for (int bit = 1; bit <= 4; bit <<= 1)
                    if ((i & bit) == 0) Edge(box[i], box[i | bit]);
        using var ring = new Pen(SelectionBrush, 2 * dpi);
        foreach (int gate in _gates) Dot(gate, TriggerBrush, true);
        foreach (var (_, p) in _visible)
            Dot(p.Entity, SpawnBrush(p.Kind), false);
        if (_labels.Checked && !camera.Eye.HasValue && _highlight == null && Rule == null)
        {
            var occupied = new List<RectangleF>();
            foreach (var area in _data.Zones)
            {
                if (area.Volumes.Count == 0 || Selected != null && Selected != area || !Anchor(area, out var anchor)) continue;
                var size = g.MeasureString(area.Name, Font);
                var rect = new RectangleF(anchor.X - size.Width / 2 - 6, anchor.Y - size.Height - 16 * dpi,
                    size.Width + 12, size.Height + 6);
                if (rect.Left < 0 || rect.Right > camera.Size.Width || rect.Top < 0 || occupied.Any(rect.IntersectsWith)) continue;
                occupied.Add(rect);
                Caption(anchor, area.Name);
            }
        }
        if (_highlight is int index && Project(index, camera, out var selected))
        {
            g.DrawEllipse(ring, selected.X - 9 * dpi, selected.Y - 9 * dpi, 18 * dpi, 18 * dpi);
            Caption(selected, Rule?.Description ?? Selected?.Name ?? "");
        }
        else if (Rule is { } rule && Selected is { } zone && Anchor(zone, out var end))
        {
            var labelPoint = end;
            if (rule.FromZone is { } from && _data.Zones.FirstOrDefault(z => z.Name == from && z.Volumes.Count > 0) is { } origin &&
                Anchor(origin, out var start) && Vector2.DistanceSquared(start, end) > 100)
            {
                using var arrow = ActivationArrow(3 * dpi);
                g.DrawLine(arrow, start.X, start.Y, end.X, end.Y);
                labelPoint = (start + end) * .5f;
            }
            Caption(labelPoint, rule.Description);
        }
        g.Restore(state);

        bool Anchor(WaWSpawnZone group, out Vector2 point)
        {
            foreach (var i in group.Volumes)
                if (Project(i, camera, out point)) return true;
            foreach (var p in group.Points)
                if (Project(p.Entity, camera, out point)) return true;
            point = default;
            return false;
        }

        void Caption(Vector2 selected, string label)
        {
            var size = g.MeasureString(label, Font);
            float x = Math.Clamp(selected.X - size.Width / 2, 5, Math.Max(5, camera.Size.Width - size.Width - 6));
            float y = selected.Y < size.Height + 20 ? selected.Y + 13 * dpi : selected.Y - size.Height - 13 * dpi;
            using var fill = new SolidBrush(Color.FromArgb(225, 21, 28, 37));
            g.FillRectangle(fill, x - 4, y - 2, size.Width + 8, size.Height + 4);
            g.DrawString(label, Font, Brushes.White, x, y);
        }

        void Dot(int index, Brush color, bool square)
        {
            if (!Project(index, camera, out var p)) return;
            DrawDot(g, color, square, p.X, p.Y, dpi);
        }

        void Edge(Vector3 a, Vector3 b)
        {
            a -= camera.Eye.GetValueOrDefault();
            b -= camera.Eye.GetValueOrDefault();
            float u = camera.Eye.HasValue ? Vector3.Dot(a, camera.Depth) : 1;
            float v = camera.Eye.HasValue ? Vector3.Dot(b, camera.Depth) : 1;
            if (u < 1 && v < 1) return;
            if (u < 1) { a = Vector3.Lerp(a, b, (1 - u) / (v - u)); u = 1; }
            if (v < 1) { b = Vector3.Lerp(b, a, (1 - v) / (u - v)); v = 1; }
            var p = camera.Origin + (camera.Plane(a) - camera.Center) * (camera.Scale / u);
            var q = camera.Origin + (camera.Plane(b) - camera.Center) * (camera.Scale / v);
            if (float.IsFinite(p.X + p.Y + q.X + q.Y)) g.DrawLine(pen, p.X, p.Y, q.X, q.Y);
        }
    }
}
