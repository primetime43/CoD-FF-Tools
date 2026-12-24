using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Be.Windows.Forms;
using FastFileLib;
using Call_of_Duty_FastFile_Editor.GameDefinitions;
using Call_of_Duty_FastFile_Editor.Models;

namespace Call_of_Duty_FastFile_Editor.UI
{
    public partial class ZoneHexViewForm : Form
    {
        private readonly List<ZoneAssetRecord> _assetRecords;
        private readonly ZoneFile? _zoneFile;
        private readonly IReadOnlyList<WaWAssetRange>? _verified;
        private readonly List<AssetDisplayInfo> _assets = [];

        // Parsed asset collections for name lookups
        private readonly List<RawFileNode> _rawFiles;
        private readonly List<LocalizedEntry> _localizedEntries;
        private readonly List<StringTable> _stringTables;
        private readonly List<WeaponAsset> _weapons;
        private readonly List<XAnimParts> _xanims;
        private readonly List<ImageAsset> _images;
        private readonly List<TechSetAsset> _techSets;
        private readonly List<MenuList> _menuLists;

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
        public ZoneHexViewForm(byte[] data) : this(data, null, null, null, null, null, null, null, null, null, null)
        {
        }

        /// <summary>
        /// Creates a new ZoneHexViewForm with zone data, asset records, and zone file reference.
        /// </summary>
        public ZoneHexViewForm(byte[] data, List<ZoneAssetRecord>? assetRecords, ZoneFile? zoneFile,
            List<RawFileNode>? rawFiles = null, List<LocalizedEntry>? localizedEntries = null,
            List<StringTable>? stringTables = null, List<WeaponAsset>? weapons = null,
            List<XAnimParts>? xanims = null, List<ImageAsset>? images = null,
            List<TechSetAsset>? techSets = null, List<MenuList>? menuLists = null,
            IReadOnlyList<WaWAssetRange>? verified = null)
        {
            InitializeComponent();

            _assetRecords = assetRecords ?? new List<ZoneAssetRecord>();
            _zoneFile = zoneFile;

            // Store parsed asset collections
            _rawFiles = rawFiles ?? new List<RawFileNode>();
            _localizedEntries = localizedEntries ?? new List<LocalizedEntry>();
            _stringTables = stringTables ?? new List<StringTable>();
            _weapons = weapons ?? new List<WeaponAsset>();
            _xanims = xanims ?? new List<XAnimParts>();
            _images = images ?? new List<ImageAsset>();
            _techSets = techSets ?? new List<TechSetAsset>();
            _menuLists = menuLists ?? new List<MenuList>();

            _verified = verified;
            littleEndianItem.Checked = zoneFile?.ParentFastFile?.IsPC == true;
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
            if (_assetRecords.Count > 0)
            {
                this.Text = $"Zone File Hex Viewer - {_assetRecords.Count} Assets";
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

            // Legacy layouts use the typed lists when no verified asset walk exists.
            int rawFileIndex = 0;
            int localizeIndex = 0;
            int menuIndex = 0;
            int techSetIndex = 0;
            int xanimIndex = 0;
            int stringTableIndex = 0;
            int weaponIndex = 0;
            int imageIndex = 0;

            // Legacy weapon discovery can return a second candidate inside the first
            // candidate's fixed header. Neither can be assigned a reliable body range.
            var conflicts = new HashSet<int>();
            WeaponAsset? previous = null;
            if (_verified == null)
            {
                foreach (var candidate in _weapons.OrderBy(w => w.StartOffset))
                {
                    if (previous != null && candidate.StartOffset < previous.StartOffset + previous.HeaderSize)
                    {
                        conflicts.Add(previous.StartOffset);
                        conflicts.Add(candidate.StartOffset);
                    }
                    previous = candidate;
                }
            }

            // Get game definition for asset type checking
            IGameDefinition? gameDefinition = null;
            if (_zoneFile?.ParentFastFile != null)
            {
                gameDefinition = _zoneFile.ParentFastFile.IsXbox360
                    ? GameDefinitionFactory.GetDefinition(_zoneFile.ParentFastFile, FastFilePlatform.Xbox360)
                    : GameDefinitionFactory.GetDefinition(_zoneFile.ParentFastFile);
            }

            for (int i = 0; i < _assetRecords.Count; i++)
            {
                var record = _assetRecords[i];
                int type = _zoneFile?.ParentFastFile is { } file ? MainWindowForm.GetAssetTypeValue(file, record) : 0;
                string typeName = gameDefinition?.GetAssetTypeName(type) ?? "unknown";
                string name = "(unnamed)";
                int startOffset = 0;
                int endOffset = 0;

                if (_verified != null)
                {
                    // A partial walk may stop before the end of the pool. Never shift a later
                    // parsed item into an unresolved slot just because it has the same type.
                    var range = i < _verified.Count ? _verified[i] : default;
                    if (range.PoolOffset == record.AssetPoolRecordOffset && range.TypeId == (uint)type)
                    {
                        startOffset = range.StartOffset;
                        endOffset = range.EndOffset;
                        name = range.Name ?? record.Name;
                    }
                }
                else if (gameDefinition != null && _zoneFile?.ParentFastFile?.IsGhostsFile != true)
                {
                    int assetTypeValue = type;
                    bool isRawFile = gameDefinition.IsRawFileType(assetTypeValue);
                    bool isLocalize = gameDefinition.IsLocalizeType(assetTypeValue);
                    bool isMenuFile = gameDefinition.IsMenuFileType(assetTypeValue);
                    bool isTechSet = gameDefinition.IsTechSetType(assetTypeValue);
                    bool isXAnim = gameDefinition.IsXAnimType(assetTypeValue);
                    bool isStringTable = gameDefinition.IsStringTableType(assetTypeValue);
                    bool isWeapon = gameDefinition.IsWeaponType(assetTypeValue);
                    bool isImage = gameDefinition.IsImageType(assetTypeValue);

                    if (isRawFile && rawFileIndex < _rawFiles.Count)
                    {
                        var node = _rawFiles[rawFileIndex++];
                        name = node.FileName ?? "(unnamed)";
                        startOffset = node.StartOfFileHeader;
                        endOffset = node.RawFileEndPosition;
                    }
                    else if (isLocalize && localizeIndex < _localizedEntries.Count)
                    {
                        var entry = _localizedEntries[localizeIndex++];
                        name = entry.Key ?? "(unnamed)";
                        startOffset = entry.StartOfFileHeader;
                        endOffset = entry.EndOfFileHeader;
                    }
                    else if (isMenuFile && menuIndex < _menuLists.Count)
                    {
                        var menu = _menuLists[menuIndex++];
                        name = menu.Name ?? "(unnamed)";
                        startOffset = menu.StartOfFileHeader;
                        if (menu.HasVerifiedRanges || menu.EndOfFileHeader <= startOffset)
                            endOffset = menu.DataEndOffset;
                        else
                        {
                            endOffset = menu.EndOfFileHeader;
                            name += " (header only)";
                        }
                    }
                    else if (isTechSet && techSetIndex < _techSets.Count)
                    {
                        var techSet = _techSets[techSetIndex++];
                        name = techSet.Name ?? "(unnamed)";
                        startOffset = techSet.StartOffset;
                        endOffset = techSet.EndOffset;
                    }
                    else if (isXAnim && xanimIndex < _xanims.Count)
                    {
                        var xanim = _xanims[xanimIndex++];
                        name = xanim.Name ?? "(unnamed)";
                        startOffset = xanim.StartOffset;
                        endOffset = xanim.EndOffset;
                    }
                    else if (isStringTable && stringTableIndex < _stringTables.Count)
                    {
                        var table = _stringTables[stringTableIndex++];
                        name = table.TableName ?? "(unnamed)";
                        startOffset = table.StartOfFileHeader;
                        endOffset = table.DataEndPosition;
                    }
                    else if (isWeapon && weaponIndex < _weapons.Count)
                    {
                        var weapon = _weapons[weaponIndex++];
                        name = weapon.InternalName ?? "(unnamed)";
                        startOffset = weapon.StartOffset;
                        if (weapon.HasVerifiedOffset) endOffset = weapon.EndOffset;
                        else if (weapon.HeaderSize > 0 && !conflicts.Contains(startOffset))
                        {
                            endOffset = startOffset + weapon.HeaderSize;
                            name += " (candidate header)";
                        }
                    }
                    else if (isImage && imageIndex < _images.Count)
                    {
                        var image = _images[imageIndex++];
                        name = image.Name ?? "(unnamed)";
                        startOffset = image.StartOffset;
                        endOffset = image.EndOffset;
                    }
                }

                if (_verified == null && startOffset == 0 && record.HeaderStartOffset > 0)
                {
                    startOffset = record.HeaderStartOffset;
                    endOffset = record.AssetRecordEndOffset > startOffset ? record.AssetRecordEndOffset : record.AssetDataEndOffset;
                    name = record.Name;
                }

                bool poolOnly = startOffset <= 0 || endOffset <= startOffset || endOffset > hexBox.ByteProvider.Length;
                if (poolOnly)
                {
                    startOffset = record.AssetPoolRecordOffset;
                    endOffset = startOffset + ZoneAssetPool.RecordSize;
                    name = "Pool record only";
                }
                if (string.IsNullOrEmpty(name)) name = "(unnamed)";
                var info = new AssetDisplayInfo(typeName, name, startOffset, endOffset);
                _assets.Add(info);
                var item = new ListViewItem(typeName) { Tag = info, ToolTipText = name };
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
            assetPanelLabel.Text = $"Asset Pool ({_assetRecords.Count})";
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
