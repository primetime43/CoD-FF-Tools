using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib.Iw4;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Fixed-layout PS3 weapon fields. Disk writes stay with File > Save.</summary>
internal sealed class Iw4WeaponEditorForm : Form
{
    private readonly Iw4WeaponEdit _edit;
    private readonly byte[] _zone;
    private readonly Dictionary<int, string> _changes = [];
    private readonly TextBox _search = new() { Dock = DockStyle.Fill, PlaceholderText = "Search fields, groups or offsets" };
    private readonly ComboBox _groups = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        SelectionMode = DataGridViewSelectionMode.CellSelect, MultiSelect = false,
        EditMode = DataGridViewEditMode.EditOnEnter
    };
    private readonly Label _status = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button _apply = new() { Text = "Apply changes", AutoSize = true, Enabled = false };
    private bool _loading;
    private const int ValueColumn = 2;
    internal WeaponVariantDef? UpdatedWeapon { get; private set; }

    public Iw4WeaponEditorForm(WeaponAsset weapon, byte[] zone)
    {
        _zone = zone;
        _edit = Iw4WeaponEdit.Open(zone, weapon.StartOffset);
        if (_edit.Variant.InternalName != weapon.InternalName)
            throw new InvalidDataException("The selected weapon changed. Reload the zone.");

        Text = $"Edit weapon · {weapon.InternalName}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(990, 680);
        MinimumSize = new Size(760, 440);
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 2, RowCount = 4 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var note = new Label { AutoSize = true, Padding = new Padding(2, 4, 2, 8),
            Text = _edit.HasDefinition
                ? "Definition and table edits can affect other variants sharing them. Gray fields are read-only. Use File > Save to write changes."
                : _edit.Variant.WeaponDefPtr is { Result: { } source } pointer
                    ? $"Shared definition 0x{pointer.Raw:X8} resolves to zone 0x{source.Offset:X}. Only this variant's fields are editable here."
                    : "Only variant fields are available. The weapon definition is unresolved or absent." };
        panel.Controls.Add(note, 0, 0);
        panel.SetColumnSpan(note, 2);
        panel.Controls.Add(_groups, 0, 1);
        panel.Controls.Add(_search, 1, 1);
        panel.Controls.Add(_grid, 0, 2);
        panel.SetColumnSpan(_grid, 2);
        panel.Controls.Add(_status, 0, 3);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var reset = new Button { Text = "Reset selected", AutoSize = true };
        var details = new Button { Text = "Weapon details…", AutoSize = true };
        buttons.Controls.AddRange([cancel, _apply, reset, details]);
        panel.Controls.Add(buttons, 1, 3);
        Controls.Add(panel);
        CancelButton = cancel;
        details.Click += (_, _) =>
        {
            using var viewer = new WeaponDetailForm(weapon);
            ThemeManager.ApplyTheme(viewer);
            viewer.ShowDialog(this);
        };
        foreach (var (title, weight) in new[] { ("Section", 100), ("Field", 165), ("Value", 125),
                     ("Original", 115), ("Type", 65), ("Offset", 65), ("Zone", 80) })
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, FillWeight = weight,
                ReadOnly = title != "Value", SortMode = DataGridViewColumnSortMode.NotSortable });
        _groups.Items.AddRange(["All fields", "Changed fields"]);
        foreach (var group in _edit.Fields.Select(f => f.Group).Distinct()) _groups.Items.Add(group);
        _groups.SelectedIndex = 0;
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (!_loading && _grid.IsCurrentCellDirty) _apply.Enabled = true;
            if (!_loading && _grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewComboBoxCell)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellValueChanged += (_, e) =>
        {
            if (_loading || e.ColumnIndex != ValueColumn || e.RowIndex < 0) return;
            var row = _grid.Rows[e.RowIndex];
            if (row.Tag is not WeaponValue field || field.Type == WeaponValueType.Raw) return;
            string value = row.Cells[ValueColumn].Value?.ToString()?.Trim() ?? "";
            if (value == field.Text) _changes.Remove(field.Address);
            else _changes[field.Address] = value;
            UpdateStatus();
        };
        reset.Click += (_, _) =>
        {
            if (_grid.CurrentRow?.Tag is WeaponValue field)
            {
                _grid.CancelEdit();
                _changes.Remove(field.Address);
                ShowFields();
            }
        };
        _groups.SelectedIndexChanged += (_, _) => ShowFields();
        _search.TextChanged += (_, _) => ShowFields();
        _apply.Click += (_, _) => Apply();
        ShowFields();
    }

    private void ShowFields()
    {
        _grid.EndEdit();
        _loading = true;
        _grid.SuspendLayout();
        try
        {
            _grid.Rows.Clear();
            foreach (var field in _edit.Fields)
            {
                if (_groups.SelectedIndex == 1 && !_changes.ContainsKey(field.Address) ||
                    _groups.SelectedIndex > 1 && field.Group != _groups.Text) continue;
                string offset = $"+0x{field.RelativeOffset:X3}", zone = $"0x{field.Address:X}";
                if (!$"{field.Group} {field.Name} {field.ResolvedName} {offset} {zone}".Contains(_search.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                var row = _grid.Rows[_grid.Rows.Add(field.Group, field.Name, null, field.Text, field.Type, offset, zone)];
                row.Tag = field;
                if (field.Choices != null)
                    row.Cells[ValueColumn] = new DataGridViewComboBoxCell
                    {
                        DataSource = field.Choices.ToArray(),
                        FlatStyle = FlatStyle.Flat,
                        DisplayStyleForCurrentCellOnly = true
                    };
                row.Cells[ValueColumn].Value = _changes.GetValueOrDefault(field.Address, field.Text);
                if (field.Type == WeaponValueType.Raw)
                {
                    row.ReadOnly = true;
                    row.DefaultCellStyle.ForeColor = SystemColors.GrayText;
                }
            }
        }
        finally
        {
            _grid.ResumeLayout();
            _loading = false;
        }
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        _status.Text = $"{_grid.Rows.Count} shown · {_changes.Count} changed";
        _apply.Enabled = _changes.Count != 0;
    }

    private void Apply()
    {
        if (!_grid.EndEdit()) return;
        UpdateStatus();
        if (_changes.Count == 0) return;
        try
        {
            UpdatedWeapon = _edit.Apply(_zone, _changes).Variant;
            DialogResult = DialogResult.OK;
        }
        catch (InvalidDataException error)
        {
            MessageBox.Show(this, error.Message, "Weapon edit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
