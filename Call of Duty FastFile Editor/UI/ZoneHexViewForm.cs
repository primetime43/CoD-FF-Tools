using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI
{
    public partial class ZoneHexViewForm : Form
    {
        private readonly ZoneAssetCatalog _catalog;
        private readonly List<AssetDisplayInfo> _assets = [];

        // Store all asset items for filtering
        private readonly List<ListViewItem> _allAssetItems = [];

        // Color mapping for asset types
        private static readonly Dictionary<string, Color> AssetTypeColors = new Dictionary<string, Color>
        {
            { "rawfile", Color.FromArgb(144, 238, 144) },      // Light green
            { "localize", Color.FromArgb(173, 216, 230) },     // Light blue
            { "stringtable", Color.FromArgb(255, 182, 193) },  // Light pink
            { "menufile", Color.FromArgb(255, 218, 185) },     // Peach
            { "material", Color.FromArgb(221, 160, 221) },     // Plum
            { "techset", Color.FromArgb(176, 196, 222) },      // Light steel blue
            { "xanim", Color.FromArgb(255, 255, 224) },        // Light yellow
            { "weapon", Color.FromArgb(255, 160, 122) },       // Light salmon
            { "image", Color.FromArgb(152, 251, 152) },        // Pale green
            { "xmodel", Color.FromArgb(230, 230, 250) },       // Lavender
            { "sound", Color.FromArgb(255, 228, 196) },        // Bisque
            { "fx", Color.FromArgb(240, 128, 128) },           // Light coral
            { "font", Color.FromArgb(135, 206, 250) },         // Light sky blue
            { "physpreset", Color.FromArgb(216, 191, 216) },   // Thistle
            { "col_map_sp", Color.FromArgb(188, 143, 143) },   // Rosy brown
            { "col_map_mp", Color.FromArgb(188, 143, 143) },   // Rosy brown
            { "map_ents", Color.FromArgb(144, 238, 144) },     // Light green
            { "gfx_map", Color.FromArgb(175, 238, 238) },      // Pale turquoise
        };

        private static readonly Color DefaultAssetColor = Color.FromArgb(211, 211, 211); // Light gray

        private readonly byte[] _data;
        private readonly ZoneByteView _view;
        private readonly ZoneStructurePanel _structure;
        private readonly TabControl _navigation = new() { Dock = DockStyle.Fill };
        private readonly Button _poolButton = new() { Text = "Table record", AutoSize = true };
        private readonly ToolStripStatusLabel _sectionLabel = new();
        private bool _syncing;

        public ZoneHexViewForm(byte[] data) : this(data, ZoneAssetCatalog.Empty, false) { }

        public ZoneHexViewForm(byte[] data, ZoneAssetCatalog catalog, bool littleEndian,
            ZoneHeaderReport? report = null, string? fileName = null)
        {
            InitializeComponent();
            _data = (byte[])data.Clone();
            _catalog = catalog;
            Text = string.IsNullOrEmpty(fileName) ? "Zone Hex Viewer" : $"Zone Hex Viewer – {fileName}";
            MinimumSize = new Size(1000, 580);
            ClientSize = new Size(1240, 780);
            littleEndianItem.Checked = littleEndian;
            bigEndianItem.Checked = !littleEndian;

            // Replace the designer's plain HexBox with one outlined byte surface for both entry points.
            IReadOnlyList<ZoneByteSection> sections = report?.Sections is { Count: > 0 } ranges
                ? ranges : data.Length > 0 ? [new("Zone data", 0, data.Length)] : [];
            _view = new ZoneByteView(_data, sections) { Dock = DockStyle.Fill, Font = inspectorTextBox.Font };
            var host = hexBox.Parent!;
            hexBox.Dispose();
            host.Controls.Add(_view);
            _view.BringToFront();
            inspectorTextBox.Height = inspectorTextBox.Font.Height * 5 + 8;
            statusStrip1.Items.Insert(0, _sectionLabel);
            statusStrip1.Items.Insert(1, new ToolStripSeparator());

            _structure = new ZoneStructurePanel(report, sections);
            _structure.RangeRequested += _view.SelectRange;
            _navigation.TabPages.Add("Structure");
            _navigation.TabPages.Add("Assets");
            _navigation.TabPages[0].Controls.Add(_structure);
            _navigation.TabPages[1].Controls.Add(assetPanel);
            mainSplitContainer.Panel2.Controls.Add(_navigation);
            mainSplitContainer.FixedPanel = FixedPanel.Panel2;
            showAssetPanelMenuItem.Text = "Navigation panel";
            showAssetPanelMenuItem.CheckedChanged += (_, _) =>
                mainSplitContainer.Panel2Collapsed = !showAssetPanelMenuItem.Checked;
            _navigation.SelectedIndexChanged += (_, _) => RefreshStatus();

            if (!string.IsNullOrEmpty(report?.Headline))
            {
                var summary = new Label { Dock = DockStyle.Top, Text = report.Headline, UseMnemonic = false,
                    AutoEllipsis = true, Height = Font.Height + 14, Padding = new Padding(7, 0, 0, 0),
                    TextAlign = ContentAlignment.MiddleLeft };
                Controls.Add(summary);
                summary.BringToFront();
                mainSplitContainer.BringToFront();
            }

            saveAsToolStripMenuItem.Click += SaveAs;
            closeToolStripMenuItem.Click += (_, _) => Close();
            copyHexToolStripMenuItem.Click += (_, _) => CopySelection(hex: true);
            copyAsciiToolStripMenuItem.Click += (_, _) => CopySelection(hex: false);
            selectAllToolStripMenuItem.Click += (_, _) => _view.SelectRange(0, _data.Length);
            goToToolStripMenuItem.ShortcutKeys = Keys.Control | Keys.G;
            goToToolStripMenuItem.Click += (_, _) => ShowGotoDialog();
            littleEndianItem.Click += (_, _) => SetByteOrder(true);
            bigEndianItem.Click += (_, _) => SetByteOrder(false);
            var copyBytes = new ToolStripMenuItem("Copy selected bytes") { Alignment = ToolStripItemAlignment.Right };
            copyBytes.Click += (_, _) => CopySelection(hex: true);
            menuStrip1.Items.Add(copyBytes);
            _view.KeyDown += (_, e) =>
            {
                if (e.Control && e.KeyCode == Keys.C) CopySelection(hex: e.Shift);
                else if (e.Control && e.KeyCode == Keys.A) _view.SelectRange(0, _data.Length);
                else return;
                e.SuppressKeyPress = true;
            };
            copyHexToolStripMenuItem.ShortcutKeyDisplayString = "Ctrl+Shift+C";
            copyAsciiToolStripMenuItem.ShortcutKeyDisplayString = "Ctrl+C";
            selectAllToolStripMenuItem.ShortcutKeyDisplayString = "Ctrl+A";

            ConfigureAssets();
            _view.SelectionChanged += RefreshStatus;
            Load += (_, _) =>
            {
                int panelWidth = assetListView.Columns.Cast<ColumnHeader>().Sum(c => c.Width)
                    + SystemInformation.VerticalScrollBarWidth + LogicalToDeviceUnits(22);
                mainSplitContainer.SplitterDistance = mainSplitContainer.Width - Math.Min(panelWidth, mainSplitContainer.Width / 2);
                mainSplitContainer.Panel1MinSize = Math.Min(LogicalToDeviceUnits(600), mainSplitContainer.Width * 2 / 3);
                mainSplitContainer.Panel2MinSize = LogicalToDeviceUnits(260);
                RefreshStatus();
            };
        }

        internal bool Matches(byte[] data, ZoneAssetCatalog catalog) =>
            _catalog == catalog && _data.AsSpan().SequenceEqual(data);

        internal void ShowNavigation(bool showAssets, int offset)
        {
            showAssetPanelMenuItem.Checked = true;
            _navigation.SelectedIndex = showAssets ? 1 : 0;
            if (!showAssets) _view.SelectRange(Math.Max(0, offset), sizeof(uint));
            _view.Focus();
        }

        private void SetByteOrder(bool littleEndian)
        {
            littleEndianItem.Checked = littleEndian;
            bigEndianItem.Checked = !littleEndian;
            RefreshStatus();
        }

        private sealed record AssetDisplayInfo(ZoneAssetEntry Entry)
        {
            public string Name => Entry.Body?.Name ?? Entry.DisplayName;
            public int StartOffset => Entry.Body?.StartOffset ?? Entry.PoolOffset;
            public int EndOffset => Entry.Body?.EndOffset ?? Entry.PoolOffset + ZoneAssetPool.RecordSize;
        }

        private AssetDisplayInfo? SelectedAsset => assetListView.SelectedItems.Count > 0
            ? assetListView.SelectedItems[0].Tag as AssetDisplayInfo : null;

        private void ConfigureAssets()
        {
            assetEndColumn.Text = "End (exclusive)";
            assetEndColumn.Width = 106;
            assetNameColumn.Width = 188;
            assetStartColumn.Width = 84;
            assetListView.ShowItemToolTips = true;
            assetListView.HideSelection = false;
            assetSearchTextBox.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            assetSearchTextBox.Width = assetSearchPanel.Width - 6;
            assetSearchTextBox.PlaceholderText = "Filter by name, type or offset";
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false };
            jumpToAssetButton.Dock = DockStyle.None;
            jumpToAssetButton.AutoSize = true;
            jumpToAssetButton.Text = "Asset data";
            actions.Controls.AddRange([jumpToAssetButton, _poolButton]);
            assetPanel.Controls.Add(actions);
            assetListView.BringToFront();

            foreach (var entry in _catalog.Entries)
            {
                var info = new AssetDisplayInfo(entry);
                _assets.Add(info);
                var item = new ListViewItem([entry.TypeName, info.Name, $"0x{info.StartOffset:X}", $"0x{info.EndOffset:X}"])
                {
                    Tag = info, ToolTipText = $"{info.Name}\nTable record 0x{entry.PoolOffset:X}\n{entry.Detail}",
                    BackColor = SystemInformation.HighContrast ? SystemColors.Window :
                        AssetTypeColors.GetValueOrDefault(entry.TypeName.ToLowerInvariant(), DefaultAssetColor)
                };
                _allAssetItems.Add(item);
            }
            assetListView.SelectedIndexChanged += (_, _) =>
            {
                UpdateAssetActions();
                if (!_syncing && highlightAssetsMenuItem.Checked && SelectedAsset is { } info)
                    HighlightAssetRegion(info);
            };
            assetListView.ItemActivate += (_, _) => JumpToSelectedAsset();
            jumpToAssetButton.Click += (_, _) => JumpToSelectedAsset();
            _poolButton.Click += (_, _) =>
            {
                if (SelectedAsset is { } info)
                    _view.SelectRange(info.Entry.PoolOffset, ZoneAssetPool.RecordSize);
            };
            assetSearchTextBox.TextChanged += (_, _) => FilterAssets();
            FilterAssets();
        }

        private void FilterAssets()
        {
            string filter = assetSearchTextBox.Text.Trim();
            _syncing = true;
            assetListView.BeginUpdate();
            try
            {
                assetListView.SelectedItems.Clear();
                assetListView.Items.Clear();
                var matches = _allAssetItems.Where(item => filter.Length == 0 ||
                    item.SubItems.Cast<ListViewItem.ListViewSubItem>().Any(sub => sub.Text.Contains(filter, StringComparison.OrdinalIgnoreCase)));
                assetListView.Items.AddRange(matches.ToArray());
                assetPanelLabel.Text = filter.Length == 0 ? $"Asset pool ({_assets.Count:N0})"
                    : $"Asset pool ({assetListView.Items.Count:N0} of {_assets.Count:N0})";
            }
            finally
            {
                assetListView.EndUpdate();
                _syncing = false;
            }
            UpdateAssetActions();
            RefreshStatus();
        }

        private void UpdateAssetActions()
        {
            _poolButton.Enabled = SelectedAsset != null;
            jumpToAssetButton.Enabled = SelectedAsset?.Entry.Body != null;
        }

        private void JumpToSelectedAsset()
        {
            if (SelectedAsset is { } info) HighlightAssetRegion(info);
        }

        private void HighlightAssetRegion(AssetDisplayInfo info) =>
            _view.SelectRange(info.StartOffset, info.EndOffset - info.StartOffset);

        private void FollowAsset(AssetDisplayInfo? asset)
        {
            if (_navigation.SelectedIndex != 1 || !highlightAssetsMenuItem.Checked || SelectedAsset == asset) return;
            _syncing = true;
            try
            {
                assetListView.SelectedItems.Clear();
                if (asset == null) return;
                var item = _allAssetItems[asset.Entry.Index];
                if (item.ListView != assetListView) return; // Filtered out.
                item.Selected = true;
                item.EnsureVisible();
            }
            finally { _syncing = false; }
        }

        private void RefreshStatus()
        {
            int pos = _view.SelectionStart, len = _view.SelectionLength;
            offsetStatusLabel.Text = $"Offset: 0x{pos:X}";
            selStatusLabel.Text = $"Sel: {len} bytes";
            valueStatusLabel.Text = len == 1 ? $"Value: 0x{_data[pos]:X2}" : "Value: --";
            var (section, field) = _structure.Follow(pos, len);
            _sectionLabel.Text = section?.Name ?? "Empty zone";

            var asset = _assets.FirstOrDefault(a =>
                (pos >= a.Entry.PoolOffset && pos + len <= a.Entry.PoolOffset + ZoneAssetPool.RecordSize) ||
                (pos >= a.StartOffset && pos + len <= a.EndOffset));
            FollowAsset(asset);
            assetStatusLabel.Text = asset == null ? "" : $"Asset: {asset.Entry.TypeName} - {asset.Name}";
            if (len == 0) return;

            var lines = new List<string>();
            if (field != null && len == sizeof(uint))
            {
                lines.Add($"{field.DisplayName}  ·  {field.Offset}  ·  {field.Hex}  ·  {field.Decimal}");
                lines.Add(field.Meaning);
                string prefix = field.Severity switch
                {
                    ZoneFieldSeverity.Critical => "Error  ·  ",
                    ZoneFieldSeverity.Warning => "Review  ·  ",
                    _ => ""
                };
                if (field.Status.Length > 0) lines.Add(prefix + field.Status);
            }
            else
            {
                if (field != null) lines.Add($"{field.DisplayName}  ·  {field.Offset}  ·  {field.Value}");
                bool record = asset != null && pos >= asset.Entry.PoolOffset && pos < asset.Entry.PoolOffset + ZoneAssetPool.RecordSize;
                if (asset != null)
                    lines.Add($"{assetStatusLabel.Text}  ·  {(record ? "Table record" : "Asset data")}  ·  #{asset.Entry.Index + 1}");
                lines.Add($"Range: 0x{pos:X} – 0x{pos + len - 1:X} inclusive    End (exclusive): 0x{pos + len:X}    Size: {len:N0} bytes");
                if (section != null)
                    lines.Add($"{section.Name}  ·  0x{section.Start:X} – 0x{section.End - 1:X} inclusive  ·  {section.End - section.Start:N0} bytes");
            }
            if (len <= 8) lines.Add($"Hex: {HexBytes()}");
            if (len == sizeof(uint))
            {
                uint word = FastFileConstants.ReadUInt32(_data, pos, littleEndian: littleEndianItem.Checked);
                lines.Add($"{(littleEndianItem.Checked ? "LE" : "BE")}  UInt32: {word}    Int32: {unchecked((int)word)}    Float: {BitConverter.UInt32BitsToSingle(word):G9}");
            }
            inspectorTextBox.Lines = lines.ToArray();
        }

        private string HexBytes() => BitConverter.ToString(_data, _view.SelectionStart, _view.SelectionLength).Replace('-', ' ');

        private void CopySelection(bool hex)
        {
            if (_view.SelectionLength == 0) return;
            try
            {
                Clipboard.SetText(hex ? HexBytes() : _view.SelectedAscii());
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentException or OutOfMemoryException)
            {
                MessageBox.Show(this, $"Could not copy the selection. {ex.Message}", "Copy bytes", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void SaveAs(object? sender, EventArgs e)
        {
            using var dialog = new SaveFileDialog { Filter = "Zone file|*.zone|All files|*.*", Title = "Save Zone As" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try { File.WriteAllBytes(dialog.FileName, _data); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex.Message, "Could not save zone", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ShowGotoDialog()
        {
            if (_data.Length == 0) return;
            string input = Microsoft.VisualBasic.Interaction.InputBox("Go to offset (hex)", "Go To", "0").Trim();
            if (input.Length == 0) return;
            if (input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) input = input[2..];
            if (int.TryParse(input, System.Globalization.NumberStyles.HexNumber, null, out int offset) && (uint)offset < _data.Length)
            {
                _view.SelectRange(offset, 1);
                _view.Focus();
            }
            else MessageBox.Show(this, $"Enter a hexadecimal offset from 0x0 to 0x{_data.Length - 1:X}.", "Invalid Offset",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
