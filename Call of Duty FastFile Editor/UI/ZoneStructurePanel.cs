using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Linked section and field navigation for the zone hex viewer.</summary>
internal sealed class ZoneStructurePanel : TableLayoutPanel
{
    private readonly DataGridView _fields = Grid("Header fields", "Offset", "Field", "Value");
    private readonly DataGridView _sections = Grid("Zone sections", "Start", "Section", "Bytes");
    private readonly IReadOnlyList<ZoneByteSection> _ranges;
    public event Action<int, int>? RangeRequested;

    public ZoneStructurePanel(ZoneHeaderReport? report, IReadOnlyList<ZoneByteSection> ranges)
    {
        _ranges = ranges;
        Dock = DockStyle.Fill;
        RowCount = 4;
        ColumnCount = 1;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
        Controls.Add(Caption("Header fields"));
        Controls.Add(_fields);
        Controls.Add(Caption("Zone sections"));
        Controls.Add(_sections);

        foreach (var section in ranges)
        {
            int index = _sections.Rows.Add($"0x{section.Start:X2}", section.Name, $"{section.End - section.Start:N0}");
            var row = _sections.Rows[index];
            foreach (DataGridViewCell cell in row.Cells)
                cell.ToolTipText = $"{section.Name}  ·  0x{section.Start:X} – 0x{section.End - 1:X} inclusive";
        }
        _sections.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.CellStyle != null) e.CellStyle.BackColor = ZoneByteView.Tint(e.RowIndex);
        };
        Connect(_sections, i =>
        {
            var section = ranges[i];
            RangeRequested?.Invoke(section.Start, section.End - section.Start);
        });
        if (report == null || report.HeaderBytes.IsEmpty)
        {
            _fields.ColumnHeadersVisible = false;
            _fields.Rows.Add();
            _fields.Rows[0].Cells[1].Value = report?.Health ?? "No header layout available.";
            _fields.Columns[0].Visible = _fields.Columns[2].Visible = false;
            _fields.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _fields.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            return;
        }
        foreach (var field in report.Fields.Where(f => f.ByteOffset >= 0))
        {
            var row = _fields.Rows[_fields.Rows.Add(field.Offset, field.DisplayName, field.Value)];
            row.Tag = field;
            foreach (DataGridViewCell cell in row.Cells) cell.ToolTipText = field.Meaning;
        }
        _fields.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.CellStyle != null && _fields.Rows[e.RowIndex].Tag is ZoneHeaderField field)
                e.CellStyle.BackColor = ZoneByteView.Tint(SectionAt(field.ByteOffset));
        };
        Connect(_fields, i => RangeRequested?.Invoke(((ZoneHeaderField)_fields.Rows[i].Tag!).ByteOffset, sizeof(uint)));
    }

    private static DataGridView Grid(string name, params string[] columns)
    {
        var grid = new DataGridView
        {
            AccessibleName = name, Dock = DockStyle.Fill, ReadOnly = true, RowHeadersVisible = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, StandardTab = true,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.None, GridColor = SystemColors.ControlLight,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        foreach (string title in columns)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns[1].FillWeight = 170;
        grid.RowTemplate.Height = grid.Font.Height + 6;
        grid.DefaultCellStyle.Padding = new Padding(3, 0, 3, 0);
        return grid;
    }

    private static void Connect(DataGridView grid, Action<int> jump)
    {
        grid.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0) jump(e.RowIndex);
        };
        grid.KeyUp += (_, e) =>
        {
            if (grid.CurrentRow != null && e.KeyCode is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageDown or Keys.PageUp or Keys.Enter)
                jump(grid.CurrentRow.Index);
        };
    }

    private int SectionAt(int offset)
    {
        for (int i = 0; i < _ranges.Count; i++)
            if (offset >= _ranges[i].Start && offset < _ranges[i].End) return i;
        return -1;
    }

    public (ZoneByteSection? Section, ZoneHeaderField? Field) Follow(int start, int length)
    {
        int index = SectionAt(start);
        SelectRow(_sections, index < 0 ? null : _sections.Rows[index]);
        var row = _fields.Rows.Cast<DataGridViewRow>().FirstOrDefault(r =>
            r.Tag is ZoneHeaderField f && start >= f.ByteOffset && start + length <= f.ByteOffset + sizeof(uint));
        SelectRow(_fields, row);
        return (index < 0 ? null : _ranges[index], row?.Tag as ZoneHeaderField);
    }

    private static void SelectRow(DataGridView grid, DataGridViewRow? row)
    {
        if (row == null) grid.ClearSelection();
        else if (!row.Selected || grid.CurrentRow != row)
        {
            grid.CurrentCell = row.Cells[0];
            row.Selected = true;
        }
    }
}
