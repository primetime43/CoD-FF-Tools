using System.Globalization;
using System.Numerics;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWDoorInspector : UserControl
{
    private readonly IReadOnlyList<MapEntity> _entities;
    private readonly WaWZombieDoor[] _doors;
    private readonly Action _redraw;
    private readonly Func<WaWMapRay, int?> _pickBrush;
    private readonly ComboBox _filter = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Door type" };
    private readonly ListBox _targets = List("Door and barrier targets"), _links = List("Linked entities");
    private readonly Label _title = new() { AutoSize = true }, _note = new() { Dock = DockStyle.Fill };
    private readonly ComboBox _price = new() { Dock = DockStyle.Fill, AccessibleName = "Purchase cost in points" };
    private readonly Button _apply = new() { Text = "Apply", AutoSize = true }, _reset = new() { Text = "Reset", AutoSize = true };
    private readonly TextBox _details = new() { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private WaWZombieDoor[] _visible = [];
    private readonly Dictionary<int, Vector3> _positions = [];
    private IReadOnlyDictionary<string, int[]>? _prompts;
    private int _revision;
    private WaWZombieDoor? Selected => _targets.SelectedIndex < 0 ? null : _visible[_targets.SelectedIndex];
    private int? Linked => _links.SelectedIndex >= 0 && Selected is { } door
        ? door.Triggers.Concat(door.Parts).ElementAt(_links.SelectedIndex) : null;
    private static ListBox List(string name) => new() { Dock = DockStyle.Fill, IntegralHeight = false,
        AccessibleName = name, HorizontalScrollbar = true, MinimumSize = new Size(0, 62) };

    public WaWDoorInspector(IReadOnlyList<MapEntity> entities, Action<WaWZombieDoor, int?> stage,
        Action<Vector3> focus, Action redraw, Func<WaWMapRay, int?> pickBrush)
    {
        _entities = entities;
        _redraw = redraw;
        _pickBrush = pickBrush;
        _doors = WaWZombieDoor.Read(entities.Select(e => e.Properties).ToArray()).OrderBy(d => d.Kind).ThenBy(d => d.Target).ToArray();
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Padding = new Padding(7) };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        Controls.Add(layout);
        void Row(Control c, int share = 0, int height = 0)
        {
            layout.RowStyles.Add(share > 0 ? new(SizeType.Percent, share) :
                height > 0 ? new(SizeType.Absolute, height) : new(SizeType.AutoSize));
            layout.Controls.Add(c, 0, layout.RowCount++);
        }
        Row(new Label { Text = "Doors and barriers", AutoSize = true });
        _filter.Items.AddRange(["Doors and debris", "Doors", "Debris", "Rebuildable barriers", "All targets"]);
        Row(_filter);
        var legend = new Panel { Dock = DockStyle.Fill };
        legend.Paint += (_, e) =>
        {
            float dpi = legend.DeviceDpi / 96f;
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int mid = legend.Width / 2;
            Key(0, 0, WaWDoorKind.Door, "Door");
            Key(mid, 0, WaWDoorKind.Debris, "Debris");
            Key(0, legend.Height / 2, WaWDoorKind.Window, "Barrier");
            Key(mid, legend.Height / 2, null, "Linked part");
            void Key(int x, int y, WaWDoorKind? kind, string name)
            {
                float center = y + legend.Height / 4f;
                Marker(g, new(x + 8 * dpi, center), kind, dpi);
                TextRenderer.DrawText(g, name, Font, new Point(x + (int)(17 * dpi), (int)(center - Font.Height / 2f)), ForeColor);
            }
        };
        Row(legend, height: 48);
        Row(_targets, 53);
        Row(_title);
        var cost = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Dock = DockStyle.Fill, Margin = Padding.Empty };
        cost.ColumnStyles.Add(new(SizeType.Percent, 100));
        cost.ColumnStyles.Add(new(SizeType.AutoSize));
        cost.ColumnStyles.Add(new(SizeType.AutoSize));
        cost.Controls.AddRange([_price, _apply, _reset]);
        Row(cost);
        Row(_note, height: 51);
        Row(new Label { Text = "Linked triggers and parts", AutoSize = true });
        Row(_links, 47);
        var locate = new Button { AutoSize = true, Text = "Focus selected", Enabled = false };
        Row(locate);
        Row(_details, height: 126);
        _filter.SelectedIndex = _doors.Any(d => d.Kind != WaWDoorKind.Window) ? 0 : 3;
        _filter.SelectedIndexChanged += (_, _) => Reload();
        _targets.SelectedIndexChanged += (_, _) => Describe();
        _links.SelectedIndexChanged += (_, _) =>
        {
            locate.Enabled = Linked is int index && _positions.ContainsKey(index);
            _details.Text = Linked is int i ? $"#{i} · 0x{_entities[i].SourceOffset:X}\r\n" +
                string.Join("\r\n", _entities[i].Properties.Select(p => $"{p.Key}   {p.Value}")) : "";
            _redraw();
        };
        locate.Click += (_, _) => { if (Linked is int i && _positions.TryGetValue(i, out var p)) focus(p); };
        _targets.DoubleClick += (_, _) => locate.PerformClick();
        _links.DoubleClick += (_, _) => locate.PerformClick();
        _price.TextChanged += (_, _) => CheckPrice();
        _apply.Click += (_, _) =>
        {
            if (int.TryParse(_price.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int cost)) Commit(cost);
        };
        _reset.Click += (_, _) => Commit(null);

        void Commit(int? value)
        {
            if (Selected is not { } door) return;
            try { stage(door, value); }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException)
            {
                MessageBox.Show(this, ex.Message, "Purchase cost", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    public async void LoadPrompts((string File, string Text)[] scripts)
    {
        int revision = ++_revision;
        _prompts = null;
        try
        {
            var result = await Task.Run(() => WaWZombieDoor.ReadPrompts(scripts));
            if (IsDisposed || Disposing || revision != _revision) return;
            _prompts = result;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
        {
            if (IsDisposed || Disposing || revision != _revision) return;
            _prompts = new Dictionary<string, int[]>();
        }
        SetOptions();
    }

    private int[] Options => _prompts?.GetValueOrDefault(Selected?.Kind == WaWDoorKind.Debris ? "debris" : "door") ?? [];
    private void SetOptions()
    {
        string text = _price.Text;
        _price.Items.Clear();
        foreach (int option in Options) _price.Items.Add(option.ToString(CultureInfo.InvariantCulture));
        _price.Text = text;
        CheckPrice();
    }

    private string? Price(int index) => _entities[index].Properties.GetValueOrDefault("zombie_cost");
    private bool Changed(WaWZombieDoor d) => d.Triggers.Any(i => Price(i) != _entities[i].OriginalZombieCost);
    private string Amount(WaWZombieDoor d) => d.Triggers.Select(Price).Distinct().Count() == 1 ? Price(d.Triggers[0]) ?? "" : "Mixed";

    public void Reload()
    {
        var previous = Selected;
        int? linked = Linked;
        _targets.BeginUpdate();
        _targets.Items.Clear();
        _positions.Clear();
        _visible = _doors.Where(d => _filter.SelectedIndex switch
        {
            0 => d.Kind != WaWDoorKind.Window, 1 => d.Kind is WaWDoorKind.Door or WaWDoorKind.DoubleDoor,
            2 => d.Kind == WaWDoorKind.Debris, 3 => d.Kind == WaWDoorKind.Window, _ => true
        }).ToArray();
        foreach (var d in _visible)
        {
            foreach (int i in d.Triggers.Concat(d.Parts))
                if (_entities[i].TryGetOrigin(out var p)) _positions[i] = p;
            string amount = d.ReadOnlyReason == null ? Amount(d) : "View";
            _targets.Items.Add($"{(Changed(d) ? "* " : "")}{amount}  ·  {d.Target}");
        }
        _targets.EndUpdate();
        if (_visible.Length > 0) SelectDoor(previous != null && _visible.Contains(previous) ? previous : _visible[0], linked);
        else Describe();
    }

    private void Describe()
    {
        var d = Selected;
        _links.Items.Clear();
        _details.Clear();
        _price.Enabled = d != null && d.ReadOnlyReason == null;
        _reset.Enabled = d != null && Changed(d);
        _title.Text = d == null ? "No matching targets" : d.ReadOnlyReason != null ? "View only" :
            $"Cost in points · {d.Triggers.Length} {(d.Triggers.Length == 1 ? "trigger" : "triggers")}" + (Changed(d) ? " · Pending" : "");
        _price.Text = _price.Enabled ? Amount(d!) : "";
        SetOptions();
        if (d != null)
        {
            foreach (int i in d.Triggers)
                _links.Items.Add(d.Kind == WaWDoorKind.Window ? $"Repair goal #{i}" :
                    $"Trigger #{i}  ·  {_entities[i].Properties.GetValueOrDefault("targetname")}");
            foreach (int i in d.Parts)
            {
                var e = _entities[i];
                _links.Items.Add($"#{i}  ·  {e.Properties.GetValueOrDefault("model") ?? e.ClassName}  {e.Properties.GetValueOrDefault("script_noteworthy")}");
            }
            _links.SelectedIndex = 0;
        }
        _redraw();
    }

    private void CheckPrice()
    {
        _apply.Enabled = false;
        if (Selected is not { } d || d.ReadOnlyReason != null) { _note.Text = Selected?.ReadOnlyReason ?? ""; return; }
        if (!int.TryParse(_price.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int cost))
        {
            _note.Text = "Enter a whole number of points for all linked triggers.";
            return;
        }
        _apply.Enabled = d.Triggers.Any(i => Price(i) != cost.ToString(CultureInfo.InvariantCulture));
        if (d.Triggers.Any(i => _entities[i].Properties.ContainsKey("script_hint")))
            _note.Text = "A custom script hint may still display the original price.";
        else if (_prompts == null) _note.Text = "Checking price prompts…";
        else if (_prompts.Count == 0) _note.Text = "Could not read the price prompts. Check the loaded scripts.";
        else _note.Text = Options.Contains(cost)
                ? "Applies to all linked triggers. Save As writes a test copy."
                : "No matching prompt in loaded scripts. The in-game price hint may be missing.";
    }

    private void SelectDoor(WaWZombieDoor door, int? entity)
    {
        _targets.SelectedIndex = Array.IndexOf(_visible, door);
        if (entity is not int i) return;
        int row = Array.IndexOf(door.Triggers.Concat(door.Parts).ToArray(), i);
        if (row >= 0) _links.SelectedIndex = row;
    }

    private bool Project(int i, PreviewCamera camera, out Vector2 point)
    {
        point = default;
        return _positions.TryGetValue(i, out var position) && camera.TryProjectMarker(position, out point);
    }

    public bool Pick(Point mouse, PreviewCamera camera, float dpi)
    {
        float best = 100 * dpi * dpi;
        WaWZombieDoor? picked = null;
        int index = -1;
        foreach (var d in _visible)
        foreach (int i in d == Selected ? d.Triggers.Concat(d.Parts) : d.Triggers)
        {
            if (!Project(i, camera, out var point)) continue;
            float distance = Vector2.DistanceSquared(point, new(mouse.X, mouse.Y));
            if (distance >= best) continue;
            best = distance;
            picked = d;
            index = i;
        }
        if (picked == null && _pickBrush(camera.Ray(mouse)) is int brush)
        {
            string model = $"*{brush}";
            foreach (var d in _visible)
            foreach (int i in d.Parts)
                if (_entities[i].Properties.GetValueOrDefault("model") == model)
                {
                    if (picked != null) return false;
                    picked = d;
                    index = i;
                }
        }
        if (picked == null) return false;
        SelectDoor(picked, index);
        return true;
    }

    public void Draw(Graphics g, PreviewCamera camera, float dpi)
    {
        var state = g.Save();
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (Selected is { } d)
        {
            using var line = new Pen(Color.Turquoise, 1.5f * dpi);
            foreach (int part in d.Parts)
            {
                if (!Project(part, camera, out var to)) continue;
                foreach (int trigger in d.Triggers)
                    if (Project(trigger, camera, out var from)) g.DrawLine(line, from.X, from.Y, to.X, to.Y);
                Marker(g, to, null, dpi);
            }
        }
        foreach (var door in _visible)
        foreach (int i in door.Triggers)
            if (Project(i, camera, out var p)) Marker(g, p, door.Kind, dpi);
        if (Linked is int selected && Project(selected, camera, out var point))
        {
            using var ring = new Pen(Color.White, 2 * dpi);
            g.DrawEllipse(ring, point.X - 10 * dpi, point.Y - 10 * dpi, 20 * dpi, 20 * dpi);
            var door = Selected!;
            string label = door.Target + (door.ReadOnlyReason == null ? $" · {Amount(door)} pts" : "");
            var size = TextRenderer.MeasureText(label, Font);
            var rect = new Rectangle(Math.Clamp((int)point.X - size.Width / 2, 0, Math.Max(0, camera.Size.Width - size.Width)),
                (int)(point.Y < size.Height + 18 * dpi ? point.Y + 13 * dpi : point.Y - 16 * dpi - size.Height), size.Width, size.Height + 3);
            TextRenderer.DrawText(g, label, Font, rect, Color.White, Color.FromArgb(21, 28, 37),
                TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
        }
        g.Restore(state);
    }

    private static void Marker(Graphics g, Vector2 point, WaWDoorKind? kind, float dpi)
    {
        float r = (kind == null ? 4 : 6) * dpi;
        var rect = new RectangleF(point.X - r, point.Y - r, r * 2, r * 2);
        if (kind == null) { g.FillEllipse(Brushes.Turquoise, rect); g.DrawEllipse(Pens.Black, rect); }
        else
        {
            g.FillRectangle(kind switch { WaWDoorKind.Debris => Brushes.DarkOrange, WaWDoorKind.Window => Brushes.Violet,
                _ => Brushes.DeepSkyBlue }, rect);
            g.DrawRectangle(Pens.Black, rect.X, rect.Y, rect.Width, rect.Height);
        }
    }
}
