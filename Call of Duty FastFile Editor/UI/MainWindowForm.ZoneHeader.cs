using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;
using System.Text;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly Label _zoneHealth = new() { Dock = DockStyle.Fill, UseMnemonic = false };
    private readonly Button _copyHeader = new() { AutoSize = true, Text = "Copy report", Enabled = false };
    private readonly Button _viewHeaderHex = new() { AutoSize = true, Text = "View hex…", Enabled = false };
    private ZoneHeaderReport? _zoneHeader;
    private ZoneHexViewForm? _zoneHexViewer;

    private void InitializeZoneHeader()
    {
        var grid = zoneInfoDataGridView;
        var bold = new Font(grid.Font, FontStyle.Bold);
        var mono = new Font("Consolas", grid.Font.Size);
        grid.Disposed += (_, _) => { bold.Dispose(); mono.Dispose(); };

        var raw = new CheckBox { Text = "Show raw values", AutoSize = true, Anchor = AnchorStyles.Left };
        var tools = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(6, 4, 0, 0)
        };
        tools.Controls.AddRange([raw, _viewHeaderHex, _copyHeader]);
        zoneHeaderSummaryPanel.BackColor = SystemColors.Window;
        zoneHeaderSummaryLabel.Font = bold;
        zoneHeaderSummaryLabel.Dock = DockStyle.Top;
        zoneHeaderSummaryPanel.Controls.Add(_zoneHealth);
        _zoneHealth.BringToFront();
        zoneHeaderSummaryPanel.Controls.Add(tools);
        tools.SendToBack();
        zoneHeaderSummaryPanel.SizeChanged += (_, _) => SizeZoneSummary();
        _copyHeader.Click += (_, _) => CopyZoneHeader();
        _viewHeaderHex.Click += (_, _) => ShowHeaderHex(grid.SelectedRows.Count > 0 ? grid.SelectedRows[0].Tag as ZoneHeaderField : null);
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && grid.Rows[e.RowIndex].Tag is ZoneHeaderField { ByteOffset: >= 0 } field)
                ShowHeaderHex(field);
        };

        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = SystemColors.Control, ForeColor = SystemColors.ControlText,
            Font = bold, Padding = new Padding(8, 6, 8, 6)
        };
        grid.DefaultCellStyle.Padding = new Padding(8, 7, 8, 7);
        grid.GridColor = SystemInformation.HighContrast ? SystemColors.ControlDark : Color.FromArgb(228, 232, 237);
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        grid.MultiSelect = false;

        void Column(string name, string title, int width, int weight = 0, bool visible = true)
        {
            var column = new DataGridViewTextBoxColumn
            {
                Name = name, HeaderText = title, Visible = visible, SortMode = DataGridViewColumnSortMode.NotSortable,
                MinimumWidth = LogicalToDeviceUnits(width),
                AutoSizeMode = weight > 0 ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.AllCells
            };
            if (weight > 0)
            {
                column.FillWeight = weight;
                column.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            }
            grid.Columns.Add(column);
        }

        Column("Field", "Field", 190);
        Column("Offset", "Offset", 80);
        Column("Value", "Value", 115);
        Column("Decimal", "Decimal", 125, visible: false);
        Column("Hex", "Hex", 116, visible: false);
        Column("Meaning", "What it means", 220, 65);
        Column("Status", "Check", 180, 35);
        grid.Columns["Offset"].DefaultCellStyle.Font = mono;
        grid.Columns["Hex"].DefaultCellStyle.Font = mono;
        grid.Columns["Decimal"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.CellStyle is not { } style ||
                grid.Rows[e.RowIndex].Tag is not ZoneHeaderField field) return;
            if (field.Severity == ZoneFieldSeverity.Section)
            {
                style.BackColor = style.SelectionBackColor = SystemInformation.HighContrast
                    ? SystemColors.Control : ThemeManager.InfoBackground;
                style.ForeColor = style.SelectionForeColor = SystemInformation.HighContrast
                    ? SystemColors.ControlText : ThemeManager.IsDark ? ThemeManager.Accent : Color.FromArgb(33, 70, 112);
            }
            else if (e.ColumnIndex == grid.Columns["Status"].Index)
            {
                style.ForeColor = CheckColor(field.Severity);
                if (!SystemInformation.HighContrast && field.Severity is ZoneFieldSeverity.Warning or ZoneFieldSeverity.Critical)
                    style.BackColor = field.Severity == ZoneFieldSeverity.Warning
                        ? ThemeManager.WarningBackground : ThemeManager.ErrorBackground;
            }
        };
        raw.CheckedChanged += (_, _) =>
        {
            grid.Columns["Value"].Visible = !raw.Checked;
            grid.Columns["Decimal"].Visible = grid.Columns["Hex"].Visible = raw.Checked;
            grid.ClearSelection();
        };
    }

    private void SizeZoneSummary()
    {
        if (zoneHeaderSummaryLabel.Width <= 0) return;
        int HeightFor(Label label) => TextRenderer.MeasureText(label.Text, label.Font,
            new Size(label.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
        zoneHeaderSummaryLabel.Height = HeightFor(zoneHeaderSummaryLabel) + LogicalToDeviceUnits(5);
        zoneHeaderSummaryPanel.Height = zoneHeaderSummaryPanel.Padding.Vertical +
            Math.Max(LogicalToDeviceUnits(40), zoneHeaderSummaryLabel.Height + HeightFor(_zoneHealth));
    }

    private static Color CheckColor(ZoneFieldSeverity severity) =>
        SystemInformation.HighContrast ? SystemColors.WindowText : severity switch
        {
            ZoneFieldSeverity.Critical => ThemeManager.IsDark ? ThemeManager.Error : Color.FromArgb(165, 34, 34),
            ZoneFieldSeverity.Warning => ThemeManager.IsDark ? ThemeManager.Warning : Color.FromArgb(139, 83, 0),
            ZoneFieldSeverity.Good => ThemeManager.IsDark ? ThemeManager.Success : Color.FromArgb(24, 105, 72),
            _ => ThemeManager.IsDark ? ThemeManager.Muted : Color.FromArgb(73, 86, 103)
        };

    private void LoadZoneHeaderValues(ZoneFile zone)
    {
        var report = ZoneHeaderInspector.Build(zone.Data, _openedFastFile.GameVersionEnum,
            _openedFastFile.IsXbox360, _openedFastFile.IsPC, _openedFastFile.IsWii, _openedFastFile.IsGhostsFile,
            zone.Data.LongLength, zone.ZoneFileAssets?.ZoneAssetRecords?.Count, _processResult?.WaWStructure, _assetCatalog);

        ClearZoneHeader();
        zoneHeaderSummaryLabel.Text = report.Headline;
        _zoneHealth.ForeColor = CheckColor(report.OverallSeverity);
        _zoneHealth.Text = report.OverallSeverity switch
        {
            ZoneFieldSeverity.Critical => "Error  ·  " + report.Health,
            ZoneFieldSeverity.Warning => "Review  ·  " + report.Health,
            _ => report.Health
        };
        SizeZoneSummary();
        var grid = zoneInfoDataGridView;
        grid.SuspendLayout();
        foreach (var field in report.Fields)
        {
            var row = grid.Rows[grid.Rows.Add(field.DisplayName, field.Offset, field.Value, field.Decimal,
                field.Hex, field.Meaning, field.Status)];
            row.Tag = field;
            if (field.Severity == ZoneFieldSeverity.Section)
            {
                row.DefaultCellStyle.Font = grid.ColumnHeadersDefaultCellStyle.Font;
                continue;
            }

            if (field.Severity is ZoneFieldSeverity.Warning or ZoneFieldSeverity.Critical)
                row.Cells["Status"].Style.Font = grid.ColumnHeadersDefaultCellStyle.Font;
            string tip = $"{field.DisplayName} at zone offset {field.Offset}\n{field.Decimal}  ·  {field.Hex}\n{field.Meaning}\n{field.Status}";
            foreach (DataGridViewCell cell in row.Cells)
                cell.ToolTipText = tip;
        }
        grid.ClearSelection();
        grid.ResumeLayout();
        _zoneHeader = report;
        _viewHeaderHex.Enabled = !report.HeaderBytes.IsEmpty;
        _copyHeader.Enabled = report.Fields.Count > 0;
    }

    private void ShowHeaderHex(ZoneHeaderField? selected) => ShowZoneHex(showAssets: false, selected);

    private void ShowZoneHex(bool showAssets, ZoneHeaderField? selected = null)
    {
        var zone = _openedFastFile.OpenedFastFileZone;
        if (_zoneHeader == null || (!_zoneHeader.HeaderBytes.IsEmpty &&
            (!zone.Data.AsSpan().StartsWith(_zoneHeader.HeaderBytes.Span) || _zoneHeader.Sections[^1].End != zone.Data.Length)))
            LoadZoneHeaderValues(zone);

        if (_zoneHexViewer != null && !_zoneHexViewer.Matches(zone.Data, _assetCatalog))
            _zoneHexViewer.Close();

        if (_zoneHexViewer == null)
        {
            string path = _openedFastFile.IsFromZoneFile ? _openedFastFile.ZoneFilePath : _openedFastFile.FfFilePath;
            _zoneHexViewer = new ZoneHexViewForm(zone.Data, _assetCatalog, _openedFastFile.IsPC, _zoneHeader, Path.GetFileName(path));
            _zoneHexViewer.FormClosed += (_, _) => _zoneHexViewer = null;
            _zoneHexViewer.Show(this);
        }

        if (_zoneHexViewer.WindowState == FormWindowState.Minimized)
            _zoneHexViewer.WindowState = FormWindowState.Normal;
        _zoneHexViewer.Activate();
        _zoneHexViewer.ShowNavigation(showAssets, selected?.ByteOffset ?? 0);
    }

    private void ClearZoneHeader()
    {
        _zoneHexViewer?.Close();
        _zoneHeader = null;
        _viewHeaderHex.Enabled = false;
        _copyHeader.Enabled = false;
        _zoneHealth.Text = zoneHeaderSummaryLabel.Text = "";
        zoneInfoDataGridView.Rows.Clear();
    }

    private void CopyZoneHeader()
    {
        var text = new StringBuilder().AppendLine(zoneHeaderSummaryLabel.Text).AppendLine(_zoneHealth.Text);
        foreach (DataGridViewRow row in zoneInfoDataGridView.Rows)
        {
            if (row.Tag is not ZoneHeaderField field) continue;
            if (field.Severity == ZoneFieldSeverity.Section)
                text.AppendLine().AppendLine(field.DisplayName);
            else
                text.AppendLine($"{field.Offset}\t{field.DisplayName}\t{field.Value}\t{field.Decimal}\t{field.Hex}\t{field.Meaning}\t{field.Status}");
        }
        Clipboard.SetText(text.ToString());
    }
}
