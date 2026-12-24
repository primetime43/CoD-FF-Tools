using FastFileLib;
using System.Globalization;

namespace Call_of_Duty_FastFile_Editor;

/// <summary>Read-only zone view with linked header fields and structural boundaries.</summary>
internal sealed class ZoneHeaderHexForm : Form
{
    private readonly DataGridView _fields = Grid("Header fields", "Offset", "Field", "Value");
    private readonly DataGridView _sections = Grid("Zone sections", "Start", "Section", "Bytes");
    private readonly Label _title = new() { AutoSize = true };
    private readonly Label _details = new() { AutoSize = true };
    private readonly Font _mono = new("Consolas", 10);
    private readonly Font _bold = new(SystemFonts.MessageBoxFont!, FontStyle.Bold);
    private readonly ZoneByteView _view;
    private readonly ZoneHeaderReport _report;
    private readonly byte[] _data;
    private int _offset, _length;

    public ZoneHeaderHexForm(string fileName, ZoneHeaderReport report, byte[] data, ZoneHeaderField? selected)
    {
        _data = data;
        _report = report;
        Text = $"Zone Hex Viewer – {fileName}";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(1020, 580);
        ClientSize = new Size(1170, 740);
        Padding = new Padding(9);
        _view = new ZoneByteView(data, report.Sections) { Dock = DockStyle.Fill, Font = _mono };
        _view.ByteSelected += offset => SelectOffset(offset);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 370));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Label Caption(string text) => new() { Text = text, Font = _bold, AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
        var headline = Caption(report.Headline);
        layout.Controls.Add(headline, 0, 0);
        layout.SetColumnSpan(headline, 2);
        layout.Controls.Add(_view, 0, 1);
        var sidebar = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, RowCount = 4, ColumnCount = 1 };
        sidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        sidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        sidebar.Controls.Add(Caption("Header fields"));
        sidebar.Controls.Add(_fields);
        sidebar.Controls.Add(Caption("Zone sections"));
        sidebar.Controls.Add(_sections);
        layout.Controls.Add(sidebar, 1, 1);

        foreach (var section in report.Sections)
        {
            int index = _sections.Rows.Add($"0x{section.Start:X2}", section.Name, $"{section.End - section.Start:N0}");
            _sections.Rows[index].DefaultCellStyle.BackColor = ZoneByteView.Tint(index);
        }
        foreach (var field in report.Fields.Where(f => f.ByteOffset >= 0))
        {
            var row = _fields.Rows[_fields.Rows.Add(field.Offset, field.DisplayName, field.Value)];
            row.Tag = field;
            row.DefaultCellStyle.BackColor = ZoneByteView.Tint(SectionAt(field.ByteOffset));
            foreach (DataGridViewCell cell in row.Cells) cell.ToolTipText = field.Meaning;
        }
        Connect(_fields, i => ((ZoneHeaderField)_fields.Rows[i].Tag!).ByteOffset);
        Connect(_sections, i => report.Sections[i].Start);

        var info = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
        _title.Font = _bold;
        _title.Margin = new Padding(3, 5, 3, 4);
        _details.MinimumSize = new Size(0, 2 * Font.Height);
        _details.UseMnemonic = false;
        info.Controls.AddRange([_title, _details]);
        layout.Controls.Add(info, 0, 2);

        var actions = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, Anchor = AnchorStyles.Right };
        var go = new Button { Text = "Go", AutoSize = true };
        var address = new TextBox { PlaceholderText = "0x00000000", AccessibleName = "Zone offset in hex", Width = 113 };
        var jump = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        jump.Controls.AddRange([new Label { Text = "Go to hex offset", AutoSize = true, Anchor = AnchorStyles.Left }, address, go]);
        go.Click += (_, _) =>
        {
            string input = address.Text.Trim();
            if (input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) input = input[2..];
            if (int.TryParse(input, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int offset) && (uint)offset < data.Length)
            {
                SelectOffset(offset, jump: true);
                _view.Focus();
                return;
            }
            MessageBox.Show(this, $"Enter a hexadecimal offset from 0x0 to 0x{data.Length - 1:X}.", "Go to offset");
            address.SelectAll();
            address.Focus();
        };
        address.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            go.PerformClick();
        };
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right };
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        var copy = new Button { Text = "Copy selected bytes", AutoSize = true };
        copy.Click += (_, _) => Clipboard.SetText(BitConverter.ToString(data, _offset, _length).Replace('-', ' '));
        CancelButton = close;
        buttons.Controls.AddRange([copy, close]);
        actions.Controls.AddRange([jump, buttons]);
        layout.Controls.Add(actions, 1, 2);
        Controls.Add(layout);
        Shown += (_, _) =>
        {
            SelectOffset(Math.Max(0, selected?.ByteOffset ?? 0), jump: true);
            _view.Focus();
        };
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

    private void Connect(DataGridView grid, Func<int, int> offset)
    {
        grid.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0) SelectOffset(offset(e.RowIndex), jump: true);
        };
        grid.KeyUp += (_, e) =>
        {
            if (grid.CurrentRow != null && e.KeyCode is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageDown or Keys.PageUp or Keys.Enter)
                SelectOffset(offset(grid.CurrentRow.Index), jump: true);
        };
    }

    private int SectionAt(int offset) => _report.Sections.FindIndex(s => offset >= s.Start && offset < s.End);

    private void SelectOffset(int offset, bool jump = false)
    {
        int index = SectionAt(offset);
        var section = _report.Sections[index];
        _sections.CurrentCell = _sections.Rows[index].Cells[0];
        _sections.Rows[index].Selected = true;
        if (offset < _report.HeaderBytes.Length)
        {
            var row = _fields.Rows[offset / sizeof(uint)];
            var field = (ZoneHeaderField)row.Tag!;
            _fields.CurrentCell = row.Cells[0];
            row.Selected = true;
            _offset = field.ByteOffset;
            _length = sizeof(uint);
            _title.Text = $"{field.DisplayName}    ·    {field.Offset} – 0x{_offset + _length - 1:X2} inclusive    ·    {field.Hex}    ·    {field.Decimal}";
            string severity = field.Severity switch
            {
                ZoneFieldSeverity.Critical => "Error  ·  ",
                ZoneFieldSeverity.Warning => "Review  ·  ",
                _ => ""
            };
            _details.Text = $"{field.Meaning}\n{severity}{field.Status}";
        }
        else
        {
            _fields.ClearSelection();
            _offset = offset;
            _length = 1;
            _title.Text = $"{section.Name}    ·    0x{offset:X8}    ·    0x{_data[offset]:X2}    ·    {_data[offset]}";
            _details.Text = $"Section range  0x{section.Start:X} – 0x{section.End - 1:X} inclusive    ·    {section.End - section.Start:N0} bytes";
        }
        _view.Highlight(_offset, _length, jump);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _mono.Dispose();
            _bold.Dispose();
        }
        base.Dispose(disposing);
    }
}
