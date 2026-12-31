using FastFileLib;
using System.Globalization;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Controls for one instance in the rendered map preview.</summary>
internal sealed class WaWPropInspector : Panel
{
    private readonly Label _hint;
    private readonly Font _headingFont;
    private readonly TableLayoutPanel _fields;
    private readonly TextBox _name, _index, _offset, _x, _y, _z, _pitch, _yaw, _roll, _scale;

    private readonly Label _error = new() { AutoSize = true, Visible = false };
    private readonly Button _apply = new() { Text = "Apply", Dock = DockStyle.Top, AutoSize = true };
    private readonly Button _reset = new() { Text = "Reset prop", Dock = DockStyle.Top, AutoSize = true };
    private readonly Button _remove = new() { Text = "Remove placement and collision", Dock = DockStyle.Top, AutoSize = true };
    private readonly Label _reason = new() { AutoSize = true };
    private readonly TextBox? _collision;
    public CheckBox ShowCollision { get; } = new()
    {
        Text = "Show collision", Checked = true, Enabled = false, AutoSize = true
    };
    private readonly Button _nextCopy = new() { AutoSize = true, Dock = DockStyle.Top, Visible = false };
    private readonly Label _copyHint = new() { AutoSize = true, Visible = false };
    private readonly ComboBox _removed = new() { AccessibleName = "Pending removals", Dock = DockStyle.Top,
        DropDownStyle = ComboBoxStyle.DropDownList, DropDownWidth = 380 };
    private readonly GroupBox _pending = new() { Text = "Pending removals", Dock = DockStyle.Top, AutoSize = true, Visible = false };
    private sealed record RemovedProp(int Index, string? Name)
    {
        public override string ToString() => $"#{Index}  {Name}";
    }
    private readonly ComboBox _tool, _axes, _snap;
    private readonly TextBox[] _numbers;
    public event Action<WaWPropPose>? Edited;
    public event Action<int>? CopyRequested;
    public event Action? ResetRequested;
    public event Action? RemoveRequested;
    public event Action<int>? RestoreRequested;
    public event Action? SettingsChanged;
    public bool Rotate => _tool.SelectedIndex == 1;
    public bool Local => _axes.SelectedIndex == 1;
    public float Step => _snap.SelectedItem is int step ? step : 0;

    public WaWPropInspector(bool canSave, bool canRemove)
    {
        Dock = DockStyle.Right;
        Width = LogicalToDeviceUnits(252);
        Padding = new Padding(10);
        AutoScroll = true;
        AccessibleName = "XModel placement";
        Visible = false;
        _headingFont = new Font(Font, FontStyle.Bold);
        var title = new Label { Text = canSave ? "Placed XModel" : "Placed XModel  ·  Preview only", Font = _headingFont, Dock = DockStyle.Top, Height = Font.Height * 2 };
        _hint = new Label { Text = "Drag a prop across surfaces or click to select it. Drag a colored arrow to move along one axis.", Dock = DockStyle.Top, Height = Font.Height * 5 };
        _fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Visible = false };
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(92)));
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(_pending);
        Controls.Add(_fields);
        Controls.Add(_hint);
        Controls.Add(title);

        _name = new TextBox { ReadOnly = true, Multiline = true, Height = Font.Height * 3, Dock = DockStyle.Top,
            AccessibleName = "XModel name" };
        _fields.Controls.Add(_name, 0, _fields.RowCount++);
        _fields.SetColumnSpan(_name, 2);
        _index = Field("Instance");
        _offset = Field("Zone offset");
        if (canSave)
        {
            _collision = Field("Collision");
            _copyHint.MaximumSize = new Size(Width - Padding.Horizontal - 10, 0);
            _fields.Controls.Add(_copyHint, 0, _fields.RowCount++);
            _fields.SetColumnSpan(_copyHint, 2);
            _fields.Controls.Add(_nextCopy, 0, _fields.RowCount++);
            _fields.SetColumnSpan(_nextCopy, 2);
            _nextCopy.Click += (_, _) =>
            {
                if (_nextCopy.Tag is int next) CopyRequested?.Invoke(next);
            };
        }
        _fields.Controls.Add(ShowCollision, 0, _fields.RowCount++);
        _fields.SetColumnSpan(ShowCollision, 2);
        var legend = new Label { Text = "Cyan blocks players\nViolet lets players through", AutoSize = true,
            MaximumSize = new Size(Width - Padding.Horizontal - 10, 0) };
        _fields.Controls.Add(legend, 0, _fields.RowCount++);
        _fields.SetColumnSpan(legend, 2);
        void UpdateLegend() => legend.Visible = ShowCollision.Enabled && ShowCollision.Checked;
        ShowCollision.EnabledChanged += (_, _) => UpdateLegend();
        ShowCollision.CheckedChanged += (_, _) => UpdateLegend();
        UpdateLegend();
        _tool = Choice("Tool", "Move", "Rotate");
        _axes = Choice("Axes", "World", "Local");
        object[] grid = ["Off", 1, 4, 8, 16, 32, 64];
        _snap = Choice("Snap", grid);
        _snap.FormattingEnabled = true;
        _snap.Format += (_, e) =>
        {
            if (e.ListItem is int step) e.Value = Rotate ? $"{step}°" : $"{step} {(step == 1 ? "unit" : "units")}";
        };
        int moveSnap = 0, rotateSnap = 0;
        _tool.SelectedIndexChanged += (_, _) =>
        {
            if (Rotate) moveSnap = _snap.SelectedIndex;
            else rotateSnap = _snap.SelectedIndex;
            _snap.Items.Clear();
            _snap.Items.AddRange(Rotate ? ["Off", 1, 5, 15, 30, 45, 90] : grid);
            _snap.SelectedIndex = Rotate ? rotateSnap : moveSnap;
        };
        _axes.SelectedIndexChanged += (_, _) => SettingsChanged?.Invoke();
        _snap.SelectedIndexChanged += (_, _) => SettingsChanged?.Invoke();
        (_x, _y, _z) = VectorFields("World position", "X", "Y", "Z");
        (_pitch, _yaw, _roll) = VectorFields("Rotation (degrees)", "Pitch", "Yaw", "Roll");
        _scale = Field("Scale");
        _numbers = [_x, _y, _z, _pitch, _yaw, _roll, _scale];
        foreach (var box in _numbers)
        {
            box.ReadOnly = false;
            box.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                ApplyFields();
            };
        }
        _fields.Controls.Add(_error, 0, _fields.RowCount++);
        _fields.SetColumnSpan(_error, 2);
        _fields.Controls.Add(_reset, 0, _fields.RowCount++);
        _fields.Controls.Add(_apply, 1, _fields.RowCount - 1);
        _apply.Click += (_, _) => ApplyFields();
        _reset.Click += (_, _) => ResetRequested?.Invoke();
        if (canSave)
        {
            _remove.Visible = canRemove;
            _fields.Controls.Add(_remove, 0, _fields.RowCount++);
            _fields.SetColumnSpan(_remove, 2);
            _reason.MaximumSize = new Size(Width - Padding.Horizontal - 10, 0);
            _fields.Controls.Add(_reason, 0, _fields.RowCount++);
            _fields.SetColumnSpan(_reason, 2);
            _remove.Click += (_, _) => RemoveRequested?.Invoke();
            var restore = new Button { Text = "Restore placement and collision", Dock = DockStyle.Top, AutoSize = true };
            restore.Click += (_, _) =>
            {
                if (_removed.SelectedItem is RemovedProp prop) RestoreRequested?.Invoke(prop.Index);
            };
            _pending.Controls.Add(restore);
            _pending.Controls.Add(_removed);
        }
        var note = new Label { AutoSize = true, MaximumSize = new Size(Width - Padding.Horizontal - 10, 0),
            Text = canSave ? "Linked collision follows moves, rotations and scale on save. World brushes stay in place."
                : "Preview edits are excluded from saves and exports." };
        _fields.Controls.Add(note, 0, _fields.RowCount++);
        _fields.SetColumnSpan(note, 2);
    }

    public void ShowCopies(int current, int[] copies)
    {
        int position = Array.IndexOf(copies, current);
        _copyHint.Visible = _nextCopy.Visible = copies.Length > 1 && position >= 0;
        if (copies.Length <= 1 || position < 0) return;
        int next = copies[(position + 1) % copies.Length];
        _copyHint.Text = $"Copy {position + 1} of {copies.Length} loaded at this spot. Edits affect only this copy and its collider.";
        _nextCopy.Text = $"Select copy #{next}";
        _nextCopy.Tag = next;
    }

    public void SetCollision(int? index, string? reason, bool blocked = false)
    {
        if (_collision != null)
            _collision.Text = blocked ? "Edit blocked" : index.HasValue ? $"Linked #{index}" : "Visual only";
        if (blocked)
        {
            foreach (var box in _numbers) box.Enabled = false;
            _apply.Enabled = _reset.Enabled = false;
        }
        _remove.Enabled = reason == null;
        _reason.Text = reason;
        _reason.Visible = reason != null;
    }

    public void ShowRemoved(HashSet<int> indices, WaWGraphicsWorld world)
    {
        _removed.Items.Clear();
        foreach (int index in indices)
            _removed.Items.Add(new RemovedProp(index, world.Models[index].Model?.AssetName));
        _removed.SelectedIndex = indices.Count - 1;
        _pending.Text = $"Pending removals ({indices.Count})";
        _pending.Visible = indices.Count != 0;
    }

    private ComboBox Choice(string label, params object[] options)
    {
        int row = _fields.RowCount++;
        _fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        var box = new ComboBox { AccessibleName = label, Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        box.Items.AddRange(options);
        box.SelectedIndex = 0;
        _fields.Controls.Add(box, 1, row);
        return box;
    }

    private void ApplyFields()
    {
        Span<float> values = stackalloc float[7];
        for (int i = 0; i < _numbers.Length; i++)
        {
            var field = _numbers[i];
            // Depth scaling uses squared lengths. Reject values that already overflow when squared.
            if (!float.TryParse(field.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out float value) ||
                !float.IsFinite(value * value) || field == _scale && value <= 0)
            {
                _error.Text = field == _scale ? "Enter a valid positive scale." : $"Enter a valid number for {field.AccessibleName}.";
                _error.Visible = true;
                field.Focus();
                field.SelectAll();
                return;
            }
            values[i] = value;
        }
        Edited?.Invoke(new(new(values[..3]), new(values[3..6]), values[6]));
    }

    private (TextBox, TextBox, TextBox) VectorFields(string text, params string[] names)
    {
        var heading = new Label { Text = text, Font = _headingFont, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
        _fields.Controls.Add(heading, 0, _fields.RowCount++);
        _fields.SetColumnSpan(heading, 2);
        var row = new TableLayoutPanel { ColumnCount = 3, RowCount = 2, AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
        _fields.Controls.Add(row, 0, _fields.RowCount++);
        _fields.SetColumnSpan(row, 2);
        var boxes = new TextBox[3];
        for (int i = 0; i < 3; i++)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
            row.Controls.Add(new Label { Text = names[i], AutoSize = true }, i, 0);
            boxes[i] = new TextBox { AccessibleName = names[i], Dock = DockStyle.Top };
            row.Controls.Add(boxes[i], i, 1);
        }
        return (boxes[0], boxes[1], boxes[2]);
    }

    private TextBox Field(string label)
    {
        int row = _fields.RowCount++;
        _fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        var value = new TextBox { ReadOnly = true, Dock = DockStyle.Top, AccessibleName = label };
        _fields.Controls.Add(value, 1, row);
        return value;
    }

    public void Inspect(WaWPropPlacement? selection, WaWGraphicsWorld world, WaWPropPose? pose) =>
        Inspect(selection, selection is { } prop ? world.Models[prop.ModelIndex].InstanceOffset : -1, pose);

    public void Inspect(WaWPropPlacement? selection, int instanceOffset, WaWPropPose? pose)
    {
        _nextCopy.Visible = _copyHint.Visible = false;
        _fields.Visible = selection.HasValue;
        _hint.Visible = !selection.HasValue;
        if (selection is not { } prop) return;
        _name.Text = prop.Name ?? "(unnamed XModel)";
        _index.Text = prop.ModelIndex.ToString();
        _offset.Text = $"0x{instanceOffset:X}";
        foreach (var box in _numbers) box.Enabled = pose.HasValue;
        _apply.Enabled = _reset.Enabled = pose.HasValue;
        if (pose.HasValue) ShowPose(pose.Value);
        else foreach (var box in _numbers) box.Text = "Unavailable";
    }

    public void ShowPose(WaWPropPose pose)
    {
        _error.Visible = false;
        _x.Text = pose.Position.X.ToString("G");
        _y.Text = pose.Position.Y.ToString("G");
        _z.Text = pose.Position.Z.ToString("G");
        _pitch.Text = Angle(pose.Angles.X);
        _yaw.Text = Angle(pose.Angles.Y);
        _roll.Text = Angle(pose.Angles.Z);
        _scale.Text = pose.Scale.ToString("G");

        static string Angle(float angle) => angle == 0 ? "0" : angle.ToString("G");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _headingFont.Dispose();
        base.Dispose(disposing);
    }
}
