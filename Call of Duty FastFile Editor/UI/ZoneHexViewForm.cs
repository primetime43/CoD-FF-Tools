using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Be.Windows.Forms;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI
{
    public partial class ZoneHexViewForm : Form
    {
        private readonly ZoneAssetCatalog _catalog;
        private readonly List<AssetDisplayInfo> _assets = [];

        // Store all asset items for filtering
        private List<ListViewItem> _allAssetItems = new List<ListViewItem>();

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

        /// <summary>
        /// Creates a new ZoneHexViewForm with just raw data (legacy support).
        /// </summary>
        public ZoneHexViewForm(byte[] data) : this(data, ZoneAssetCatalog.Empty, false) { }

        public ZoneHexViewForm(byte[] data, ZoneAssetCatalog catalog, bool littleEndian)
        {
            InitializeComponent();
            _catalog = catalog;
            littleEndianItem.Checked = littleEndian;
            bigEndianItem.Checked = !littleEndianItem.Checked;
            assetEndColumn.Text = "End (exclusive)";
            assetEndColumn.Width = 106;
            assetListView.ShowItemToolTips = true;

            // Configure HexBox
            var dp = new DynamicByteProvider(data);
            hexBox.ByteProvider = dp;
            hexBox.ReadOnly = true;
            hexBox.StringViewVisible = true;
            hexBox.LineInfoVisible = true;
            hexBox.VScrollBarVisible = true;
            hexBox.BytesPerLine = 16;
            hexBox.GroupSize = 4;

            hexBox.SelectionStartChanged += (_, _) => RefreshStatus();
            hexBox.SelectionLengthChanged += (_, _) => RefreshStatus();

            // File menu actions
            saveAsToolStripMenuItem.Click += SaveAs;
            closeToolStripMenuItem.Click += (s, e) => Close();

            // Edit menu actions
            copyHexToolStripMenuItem.Click += (s, e) => hexBox.CopyHex();
            copyAsciiToolStripMenuItem.Click += (s, e) => hexBox.Copy();
            selectAllToolStripMenuItem.Click += (s, e) => hexBox.SelectAll();

            // Go To...
            goToToolStripMenuItem.Click += (s, e) => ShowGotoDialog();

            // Byte Order toggle
            littleEndianItem.Click += (s, e) =>
            {
                littleEndianItem.Checked = true;
                bigEndianItem.Checked = false;
                RefreshStatus();
            };
            bigEndianItem.Click += (s, e) =>
            {
                bigEndianItem.Checked = true;
                littleEndianItem.Checked = false;
                RefreshStatus();
            };

            // View menu actions
            showAssetPanelMenuItem.Click += (s, e) =>
            {
                mainSplitContainer.Panel2Collapsed = !showAssetPanelMenuItem.Checked;
            };

            // Asset panel events
            assetListView.SelectedIndexChanged += AssetListView_SelectedIndexChanged;
            assetListView.DoubleClick += AssetListView_DoubleClick;
            jumpToAssetButton.Click += JumpToAssetButton_Click;
            assetSearchTextBox.TextChanged += AssetSearchTextBox_TextChanged;

            // Populate asset list
            PopulateAssetList();

            // Update title with asset count
            if (_catalog.Entries.Count > 0)
            {
                this.Text = $"Zone File Hex Viewer - {_catalog.Entries.Count} Assets";
            }

            Load += (_, _) =>
            {
                // Leave room for both offsets beside the hex and ASCII columns.
                int panelWidth = assetListView.Columns.Cast<ColumnHeader>().Sum(c => c.Width)
                    + SystemInformation.VerticalScrollBarWidth + LogicalToDeviceUnits(12);
                Width = Math.Min(Screen.FromControl(this).WorkingArea.Width, LogicalToDeviceUnits(740) + panelWidth);
                mainSplitContainer.SplitterDistance = mainSplitContainer.Width - Math.Min(panelWidth, mainSplitContainer.Width / 2);
            };

            RefreshStatus();
        }

        private void PopulateAssetList()
        {
            assetListView.Items.Clear();
            assetListView.BeginUpdate();

            foreach (var asset in _catalog.Entries)
            {
                int startOffset = asset.Body?.StartOffset ?? asset.PoolOffset;
                int endOffset = asset.Body?.EndOffset ?? asset.PoolOffset + ZoneAssetPool.RecordSize;
                string name = asset.Body?.Name ?? asset.DisplayName;
                string typeName = asset.TypeName;
                var info = new AssetDisplayInfo(typeName, name, startOffset, endOffset);
                _assets.Add(info);
                var item = new ListViewItem(typeName) { Tag = info, ToolTipText = $"{name}\n{asset.Detail}" };
                item.SubItems.Add(name);
                item.SubItems.Add($"0x{startOffset:X}");
                item.SubItems.Add($"0x{endOffset:X}");

                // Apply color coding
                Color typeColor = GetAssetColor(typeName);
                item.BackColor = typeColor;

                assetListView.Items.Add(item);
            }

            assetListView.EndUpdate();

            // Store all items for filtering
            _allAssetItems.Clear();
            foreach (ListViewItem item in assetListView.Items)
            {
                _allAssetItems.Add((ListViewItem)item.Clone());
            }

            // Update panel label with count
            assetPanelLabel.Text = $"Asset Pool ({_catalog.Entries.Count})";
        }

        /// <summary>
        /// Filters the asset list based on search text.
        /// </summary>
        private void AssetSearchTextBox_TextChanged(object? sender, EventArgs e)
        {
            string searchText = assetSearchTextBox.Text.Trim().ToLowerInvariant();

            if (_allAssetItems == null || _allAssetItems.Count == 0)
                return;

            assetListView.BeginUpdate();
            try
            {
                assetListView.Items.Clear();

                int matchCount = 0;
                foreach (var item in _allAssetItems)
                {
                    if (string.IsNullOrEmpty(searchText))
                    {
                        // No filter - show all
                        assetListView.Items.Add((ListViewItem)item.Clone());
                        matchCount++;
                    }
                    else
                    {
                        // Check if type or name contains the search text
                        bool matches = false;
                        foreach (ListViewItem.ListViewSubItem subItem in item.SubItems)
                        {
                            if (subItem.Text.ToLowerInvariant().Contains(searchText))
                            {
                                matches = true;
                                break;
                            }
                        }

                        if (matches)
                        {
                            assetListView.Items.Add((ListViewItem)item.Clone());
                            matchCount++;
                        }
                    }
                }

                // Update label with filter count
                if (!string.IsNullOrEmpty(searchText))
                {
                    assetPanelLabel.Text = $"Asset Pool ({matchCount} of {_allAssetItems.Count})";
                }
                else
                {
                    assetPanelLabel.Text = $"Asset Pool ({_allAssetItems.Count})";
                }
            }
            finally
            {
                assetListView.EndUpdate();
            }
        }

        private sealed record AssetDisplayInfo(string Type, string Name, int StartOffset, int EndOffset);

        private Color GetAssetColor(string typeName)
        {
            string lowerType = typeName.ToLowerInvariant();
            if (AssetTypeColors.TryGetValue(lowerType, out Color color))
                return color;
            return DefaultAssetColor;
        }

        private void AssetListView_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (assetListView.SelectedItems.Count == 0)
                return;

            var selectedItem = assetListView.SelectedItems[0];
            var info = selectedItem.Tag as AssetDisplayInfo;
            if (info == null) return;

            // Auto-highlight the asset region in the hex view when selected
            if (highlightAssetsMenuItem.Checked)
            {
                HighlightAssetRegion(info);
            }
        }

        private void HighlightAssetRegion(AssetDisplayInfo info)
        {
            int length = info.EndOffset - info.StartOffset;
            if (info.StartOffset < 0 || length <= 0 || info.EndOffset > hexBox.ByteProvider.Length) return;
            hexBox.Select(info.StartOffset, length);
            // Fit short ranges in the viewport. For larger ones leave the start visible.
            hexBox.ScrollByteIntoView(info.EndOffset - 1);
            hexBox.ScrollByteIntoView(info.StartOffset);
            RefreshStatus();
        }

        private void AssetListView_DoubleClick(object? sender, EventArgs e)
        {
            JumpToSelectedAsset();
        }

        private void JumpToAssetButton_Click(object? sender, EventArgs e)
        {
            JumpToSelectedAsset();
        }

        private void JumpToSelectedAsset()
        {
            if (assetListView.SelectedItems.Count == 0)
            {
                MessageBox.Show("Please select an asset from the list.", "No Selection",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var selectedItem = assetListView.SelectedItems[0];
            var info = selectedItem.Tag as AssetDisplayInfo;
            if (info == null) return;

            // Use the pre-computed offsets
            HighlightAssetRegion(info);
        }


        private void RefreshStatus()
        {
            long pos = hexBox.SelectionStart;
            long len = hexBox.SelectionLength;

            offsetStatusLabel.Text = $"Offset: 0x{pos:X}";
            selStatusLabel.Text = $"Sel: {len} bytes";

            var provider = hexBox.ByteProvider;
            bool valid = pos >= 0 && pos < provider.Length && len >= 0 && len <= provider.Length - pos;
            valueStatusLabel.Text = valid && len == 1 ? $"Value: 0x{provider.ReadByte(pos):X2}" : "Value: --";
            var asset = valid ? _assets.FirstOrDefault(a => pos >= a.StartOffset && pos < a.EndOffset) : null;
            assetStatusLabel.Text = asset == null ? "Asset: --" : $"Asset: {asset.Type} - {asset.Name}";

            if (asset != null && pos == asset.StartOffset && len == asset.EndOffset - pos)
            {
                inspectorTextBox.Text = $"{assetStatusLabel.Text}\r\n" +
                    $"Range: 0x{pos:X} – 0x{asset.EndOffset - 1:X} inclusive\r\n" +
                    $"End (exclusive): 0x{asset.EndOffset:X}    Size: {len:N0} bytes";
            }
            else if (valid && len is > 0 and <= 8)
            {
                var bytes = new byte[len];
                for (int i = 0; i < len; i++) bytes[i] = provider.ReadByte(pos + i);
                inspectorTextBox.Text = $"Hex: {BitConverter.ToString(bytes).Replace('-', ' ')}";
                if (len == 4)
                {
                    uint word = FastFileConstants.ReadUInt32(bytes, 0, littleEndian: littleEndianItem.Checked);
                    inspectorTextBox.Text += $"\r\nUInt32: {word}\r\nInt32: {unchecked((int)word)}\r\nFloat: {BitConverter.UInt32BitsToSingle(word):G9}";
                }
            }
            else inspectorTextBox.Clear();
        }

        private void SaveAs(object? sender, EventArgs e)
        {
            using (var sfd = new SaveFileDialog { Filter = "Binary|*.*", Title = "Save Zone As" })
            {
                if (sfd.ShowDialog() == DialogResult.OK)
                {
                    var bytes = ((DynamicByteProvider)hexBox.ByteProvider).Bytes.ToArray();
                    System.IO.File.WriteAllBytes(sfd.FileName, bytes);
                }
            }
        }

        private void ShowGotoDialog()
        {
            // Ask for a hex offset (allow "0x" prefix)
            string input = Microsoft.VisualBasic.Interaction.InputBox(
                "Go to offset (hex)", "Go To", "0");

            if (string.IsNullOrEmpty(input))
                return;

            if (input.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                input = input.Substring(2);

            if (long.TryParse(input,
                              System.Globalization.NumberStyles.HexNumber,
                              null,
                              out var off))
            {
                // Clamp to valid range
                var max = ((DynamicByteProvider)hexBox.ByteProvider).Length - 1;
                if (off < 0) off = 0;
                if (off > max) off = max;

                // Move the caret, select that single byte, scroll it into view
                hexBox.SelectionStart = off;
                hexBox.SelectionLength = 1;
                hexBox.ScrollByteIntoView(off);

                RefreshStatus();
            }
            else
            {
                MessageBox.Show($"\"{input}\" is not a valid hex number.",
                                "Invalid Offset",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Warning);
            }
        }
    }
}
