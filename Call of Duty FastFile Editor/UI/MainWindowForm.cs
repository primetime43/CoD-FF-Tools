using Call_of_Duty_FastFile_Editor.CodeOperations;
using Call_of_Duty_FastFile_Editor.Constants;
using Call_of_Duty_FastFile_Editor.IO;
using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.Services;
using Call_of_Duty_FastFile_Editor.UI;
using Call_of_Duty_FastFile_Editor.ZoneParsers;
using FastFileLib;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using CoD5AssetTypePS3 = FastFileLib.GameDefinitions.CoD5AssetTypePS3;
using static Call_of_Duty_FastFile_Editor.Service.GitHubReleaseChecker;

namespace Call_of_Duty_FastFile_Editor
{
    public partial class MainWindowForm : Form
    {
        private TreeNode _previousSelectedNode;
        private readonly IRawFileService _rawFileService;
        private readonly RecentFiles _recentFiles = new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ApplicationConstants.ProgramName, "recent-files.txt"));
        private readonly RecentFiles _waWDependencyFolders = new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ApplicationConstants.ProgramName, "waw-fastfile-folders.txt"));
        private readonly ToolStripMenuItem _recentFilesMenu = new("Recent Files");
        private readonly List<WaWXAnimModelSource> _animationModelSources = [];

        /// <summary>
        /// List of raw file nodes extracted from the zone file.
        /// </summary>
        private List<RawFileNode> _rawFileNodes;

        private List<LocalizedEntry> _localizedEntries;

        /// <summary>
        /// Tracks whether the zone contains unsupported asset types.
        /// If true, full zone rebuild would lose these assets.
        /// </summary>
        private bool _hasUnsupportedAssets;

        /// <summary>
        /// Tracks whether any modifications have been made that require saving.
        /// </summary>
        private bool _hasUnsavedChanges;

        /// <summary>
        /// Forces a full zone rebuild on save (set after import or when changes can't be patched in place).
        /// </summary>
        private bool _localizeNeedsRebuild;

        /// <summary>
        /// Original count of localize entries when file was loaded.
        /// Used to detect if new entries have been added.
        /// </summary>
        private int _originalLocalizeCount;

        /// <summary>
        /// List of menu lists extracted from the zone file.
        /// </summary>
        private List<MenuList> _menuLists;

        /// <summary>
        /// List of techsets extracted from the zone file.
        /// </summary>
        private List<TechSetAsset> _techSets;
        private readonly Button _viewTechSetButton = new() { Text = "View slots…", AutoSize = true, Enabled = false };

        /// <summary>
        /// List of XAnim assets extracted from the zone file.
        /// </summary>
        private List<XAnimParts> _xanims;

        /// <summary>
        /// List of Weapon assets extracted from the zone file.
        /// </summary>
        private List<WeaponAsset> _weapons;

        /// <summary>
        /// List of Image assets extracted from the zone file.
        /// </summary>
        private List<ImageAsset> _images;

        /// <summary>
        /// List of StringTable assets extracted from the zone file.
        /// </summary>
        private List<StringTable> _stringTables;

        /// <summary>
        /// List of StructuredDataDef (MW2 / IW4) layout dumps extracted from the zone file.
        /// </summary>
        private List<StructuredDataDefAsset> _structuredDataDefs = new();

        /// <summary>
        /// List of Material (shader) assets. Names come from the pattern scan for every game;
        /// the MW2 PS3 IW4 walk enriches them with texture/constant counts and detail.
        /// </summary>
        private List<MaterialAsset> _materials = new();

        /// <summary>
        /// List of tags extracted from the zone file.
        /// </summary>
        private TagCollection? _tags;

        /// <summary>
        /// Offset where the assset pool starts in the zone file.
        /// </summary>
        private int _assetPoolStartOffset;

        /// <summary>
        /// Offset where the assset pool ends in the zone file.
        /// </summary>
        private int _assetPoolEndOffset;

        /// <summary>
        /// FastFile instance representing the opened Fast File.
        /// </summary>
        private FastFile _openedFastFile;

        /// <summary>
        /// List of ZoneAssetRecords extracted from the opened Fast File's zone.
        /// </summary>
        private List<ZoneAssetRecord> _zoneAssetRecords;

        private AssetRecordCollection _processResult;

        /// <summary>
        /// Currently selected MenuList in the menu files tree.
        /// </summary>
        private MenuList? _selectedMenuList;

        /// <summary>
        /// Currently selected MenuDef in the menu files tree.
        /// </summary>
        private MenuDef? _selectedMenuDef;

        // Visual menu UI (replaces the old text decompiler dump): a layout preview + a properties grid.
        private UI.MenuPreviewControl? _menuPreview;
        private DataGridView? _menuPropsGrid;
        private ComboBox? _menuItemSelector;
        private bool _menuPreviewUiBuilt;

        /// <summary>
        /// Loading panel shown during file parsing.
        /// </summary>
        private Panel _loadingPanel;
        private Label _loadingLabel;

        /// <summary>
        /// Flag to prevent concurrent file loading operations.
        /// </summary>
        private bool _isLoading = false;

        /// <summary>
        /// Stores all asset pool items for filtering.
        /// </summary>
        private List<ListViewItem> _allAssetPoolItems = new List<ListViewItem>();

        public MainWindowForm(IRawFileService rawFileService)
        {
            InitializeComponent();
            var compareFastFiles = new ToolStripMenuItem("Compare FastFiles…");
            compareFastFiles.Click += (_, _) =>
            {
                using var dialog = new UI.FastFileComparisonForm(_openedFastFile is { IsFromZoneFile: false } opened
                    ? opened.FfFilePath : null);
                dialog.ShowDialog(this);
            };
            toolsToolStripMenuItem.DropDownItems.Add(compareFastFiles);
            var validateFastFile = new ToolStripMenuItem("Validate FastFile…");
            validateFastFile.Click += (_, _) =>
            {
                string? path = _openedFastFile is { } opened
                    ? opened.IsFromZoneFile ? opened.ZoneFilePath : opened.FfFilePath
                    : null;
                using var dialog = new FastFileLib.WinForms.FastFileValidationForm(path);
                ThemeManager.ApplyTheme(dialog);
                dialog.ShowDialog(this);
            };
            toolsToolStripMenuItem.DropDownItems.Add(validateFastFile);
            fileToolStripMenuItem.DropDownItems.Insert(
                fileToolStripMenuItem.DropDownItems.IndexOf(openFromFolderToolStripMenuItem) + 1, _recentFilesMenu);
            _recentFilesMenu.DropDown.ShowItemToolTips = true;
            RefreshRecentFilesMenu();
            InitializeStringTablesLayout();
            InitializeTechSetViewer();
            statusStripBottom.Items.Add(_saveState);
            saveFastFileToolStripMenuItem.ShortcutKeys = Keys.Control | Keys.S;
            saveFastFileAsToolStripMenuItem.ShortcutKeys = Keys.Control | Keys.Shift | Keys.S;
            _rawFileService = rawFileService;
            textEditorControlEx1.SyntaxHighlighting = "C#";
            this.SetProgramTitle();
            localizeListView.DoubleClick += localizeListView_DoubleClick;

            // Universal toolstrip menu item
            copyToolStripMenuItem.Click += copyToolStripMenuItem_Click;
            universalContextMenu.Opening += universalContextMenu_Opening;
            this.FormClosing += MainWindowForm_FormClosing;

            // Hide tabs initially - no file loaded
            mainTabControl.Visible = false;

            // Enable drag and drop
            this.AllowDrop = true;
            this.DragEnter += MainWindowForm_DragEnter;
            this.DragDrop += MainWindowForm_DragDrop;

            // Asset pool search filter
            mainTabControl.Selected += AssetTabSelected;
            xAnimsListView.DoubleClick += (_, _) => ViewSelectedXAnim();
            xAnimsListView.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter && ViewSelectedXAnim())
                    e.SuppressKeyPress = true;
            };
            mainTabControl.ShowToolTips = true;
            InitializeAssetPoolFilters();
            assetPoolListView.DoubleClick += (_, _) => ViewSelectedAsset();
            assetPoolListView.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter && ViewSelectedAsset())
                    e.SuppressKeyPress = true;
            };

            // Reflect the persisted theme in the View > Dark Mode toggle.
            darkModeToolStripMenuItem.Checked = ThemeManager.IsDark;

            // Re-color the raw-files tree (extension-based colors) when the theme changes
            // live, so its node colors switch to the readable light/dark variants.
            ThemeManager.ThemeChanged += () =>
            {
                if (filesTreeView.Nodes.Count > 0)
                    UIManager.SetRawFileTreeNodeColors(filesTreeView);
            };

            // Create loading panel
            CreateLoadingPanel();
        }

        private void darkModeToolStripMenuItem_Click(object sender, EventArgs e)
        {
            // CheckOnClick has already flipped Checked by the time we get here.
            ThemeManager.SetTheme(darkModeToolStripMenuItem.Checked ? AppTheme.Dark : AppTheme.Light);
        }

        /// <summary>
        /// Creates the loading indicator panel.
        /// </summary>
        private void CreateLoadingPanel()
        {
            _loadingPanel = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(240, 240, 240),
                Visible = false
            };

            _loadingLabel = new Label
            {
                Text = "Loading...",
                Font = new Font("Segoe UI", 16, FontStyle.Regular),
                ForeColor = Color.FromArgb(64, 64, 64),
                AutoSize = true
            };

            // Center the label in the panel
            _loadingPanel.Controls.Add(_loadingLabel);
            _loadingPanel.Resize += (s, e) =>
            {
                _loadingLabel.Location = new Point(
                    (_loadingPanel.Width - _loadingLabel.Width) / 2,
                    (_loadingPanel.Height - _loadingLabel.Height) / 2
                );
            };

            this.Controls.Add(_loadingPanel);
            _loadingPanel.BringToFront();
        }

        /// <summary>
        /// Shows the loading indicator with an optional message and disables UI interactions.
        /// </summary>
        private void ShowLoading(string message = "Loading...")
        {
            _isLoading = true;
            _loadingLabel.Text = message;
            _loadingPanel.Visible = true;
            SetUIEnabled(false);
            Application.DoEvents(); // Force UI update
        }

        /// <summary>
        /// Hides the loading indicator and re-enables UI interactions.
        /// </summary>
        private void HideLoading()
        {
            _loadingPanel.Visible = false;
            SetUIEnabled(true);
            _isLoading = false;
        }

        /// <summary>
        /// Enables or disables UI elements during loading.
        /// </summary>
        private void SetUIEnabled(bool enabled)
        {
            // Disable/enable menu bar
            menuStripTopToolbar.Enabled = enabled;

            // Disable/enable main content
            splitContainer1.Enabled = enabled;
        }

        /// <summary>
        /// Runs an action on the UI thread, invoking if necessary.
        /// </summary>
        private void RunOnUIThread(Action action)
        {
            if (InvokeRequired)
                Invoke(action);
            else
                action();
        }

        #region Drag and Drop Support

        private void MainWindowForm_DragEnter(object sender, DragEventArgs e)
        {
            // Don't accept drops while loading
            if (_isLoading)
            {
                e.Effect = DragDropEffects.None;
                return;
            }

            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files?.Length == 1)
                {
                    string file = files[0];
                    if (file.EndsWith(".ff", StringComparison.OrdinalIgnoreCase) ||
                        file.EndsWith(".ffm", StringComparison.OrdinalIgnoreCase) ||
                        file.EndsWith(".zone", StringComparison.OrdinalIgnoreCase))
                    {
                        e.Effect = DragDropEffects.Copy;
                        return;
                    }
                }
            }
            e.Effect = DragDropEffects.None;
        }

        private async void MainWindowForm_DragDrop(object sender, DragEventArgs e)
        {
            // Don't process drops while loading
            if (_isLoading)
                return;

            if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
                return;

            string filePath = files[0];

            if (filePath.EndsWith(".ff", StringComparison.OrdinalIgnoreCase) ||
                filePath.EndsWith(".ffm", StringComparison.OrdinalIgnoreCase))
            {
                await OpenFastFileAutoDetectAsync(filePath);
            }
            else if (filePath.EndsWith(".zone", StringComparison.OrdinalIgnoreCase))
            {
                await OpenZoneFileFromPathAsync(filePath);
            }
        }

        /// <summary>
        /// Opens a FastFile and auto-detects the game version (CoD4, WaW/CoD5, MW2).
        /// </summary>
        /// <param name="filePath">Path to the .ff file</param>
        private void OpenFastFileAutoDetect(string filePath)
        {
            if (_openedFastFile != null)
            {
                SaveCloseFastFileAndCleanUp();
                if (_openedFastFile != null)
                    return;
            }

            // Create a backup of the original FastFile before any modifications
            CreateBackupIfNeeded(filePath);

            try
            {
                _openedFastFile = new FastFile(filePath);
                UIManager.UpdateLoadedFileNameStatusStrip(loadedFileNameStatusLabel, _openedFastFile);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to read FastFile header: {ex.Message}", "Header Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (!_openedFastFile.IsValid)
            {
                MessageBox.Show("Invalid FastFile!\n\nThe FastFile you have selected is not a valid .ff file!\n\nSupported: CoD4, WaW (CoD5), MW2, Ghosts (decompress only)", "Error", MessageBoxButtons.OK, MessageBoxIcon.Hand);
                return;
            }

            // Determine game name for display
            string gameName = _openedFastFile.IsCod4File   ? "CoD4" :
                              _openedFastFile.IsCod5File   ? "WaW (CoD5)" :
                              _openedFastFile.IsMW2File    ? "MW2" :
                              _openedFastFile.IsGhostsFile ? "Ghosts" : "Unknown";

            try
            {
                // Show the opened FF path in the program's title text
                this.SetProgramTitle(_openedFastFile.FfFilePath);

                // Decompress the Fast File to get the zone file. Using the non-throwing
                // variant so an unsupported/hybrid file produces a clean dialog instead of
                // a VS debugger break under "Just My Code".
                if (!FastFileProcessor.TryDecompress(_openedFastFile.FfFilePath, _openedFastFile.ZoneFilePath, out _, out string? decompressError))
                {
                    MessageBox.Show($"Cannot open this FastFile:\n\n{decompressError}", "Unsupported FastFile", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    SaveCloseFastFileAndCleanUp();
                    return;
                }

                // Load & parse that zone in one go
                _openedFastFile.LoadZone();

                if (!SelectAssetTabs())
                {
                    SaveCloseFastFileAndCleanUp();
                    return;
                }

                // Show loading indicator while parsing assets
                ShowLoading($"Parsing {gameName} zone assets...");

                // Here is where the asset records actual data is parsed throughout the zone.
                // For Ghosts, GhostsGameDefinition returns null from all Parse* methods, so the
                // parsed-content lists (rawfile/localize/menu/etc.) come back empty — but the
                // asset-pool listing still works.
                LoadAssetRecordsData();
            }
            catch (Exception ex)
            {
                HideLoading();
                MessageBox.Show($"Failed to parse zone: {ex.Message}", "Zone Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            try
            {
                // Update loading message
                ShowLoading("Loading data to UI...");

                // Load all the parsed data from the zone file to the UI
                LoadZoneDataToUI();
            }
            catch (Exception ex)
            {
                HideLoading();
                MessageBox.Show($"Loading data failed: {ex.Message}", "Data Loading Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            finally
            {
                HideLoading();
            }

            EnableUI_Elements();
            RememberOpenedFile(filePath);
        }

        /// <summary>
        /// Opens a FastFile asynchronously to prevent UI lockup.
        /// </summary>
        /// <param name="filePath">Path to the .ff file</param>
        private async Task OpenFastFileAutoDetectAsync(string filePath)
        {
            if (_isLoading)
                return;

            if (_openedFastFile != null)
            {
                SaveCloseFastFileAndCleanUp();
                if (_openedFastFile != null)
                    return;
            }

            // Create a backup of the original FastFile before any modifications
            CreateBackupIfNeeded(filePath);

            try
            {
                _openedFastFile = new FastFile(filePath);
                UIManager.UpdateLoadedFileNameStatusStrip(loadedFileNameStatusLabel, _openedFastFile);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to read FastFile header: {ex.Message}", "Header Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (!_openedFastFile.IsValid)
            {
                MessageBox.Show("Invalid FastFile!\n\nThe FastFile you have selected is not a valid .ff file!\n\nSupported: CoD4, WaW (CoD5), MW2, Ghosts (decompress only)", "Error", MessageBoxButtons.OK, MessageBoxIcon.Hand);
                return;
            }

            // Determine game name for display
            string gameName = _openedFastFile.IsCod4File   ? "CoD4" :
                              _openedFastFile.IsCod5File   ? "WaW (CoD5)" :
                              _openedFastFile.IsMW2File    ? "MW2" :
                              _openedFastFile.IsGhostsFile ? "Ghosts" : "Unknown";

            try
            {
                // Show the opened FF path in the program's title text
                this.SetProgramTitle(_openedFastFile.FfFilePath);

                // Show loading indicator while decompressing
                ShowLoading($"Decompressing {gameName} FastFile...");

                // Decompress the Fast File on a background thread. Using the non-throwing
                // variant so an unsupported/hybrid file produces a clean dialog instead of
                // a VS debugger break under "Just My Code".
                string? decompressError = null;
                bool decompressOk = await Task.Run(() =>
                    FastFileProcessor.TryDecompress(_openedFastFile.FfFilePath, _openedFastFile.ZoneFilePath, out _, out decompressError));
                if (!decompressOk)
                {
                    RunOnUIThread(() => HideLoading());
                    MessageBox.Show($"Cannot open this FastFile:\n\n{decompressError}", "Unsupported FastFile", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    SaveCloseFastFileAndCleanUp();
                    return;
                }

                // Update loading message (ensure UI thread)
                RunOnUIThread(() => ShowLoading($"Loading {gameName} zone file..."));

                // Load & parse that zone on a background thread
                await Task.Run(() =>
                {
                    _openedFastFile.LoadZone();
                });

                bool selected = false;
                RunOnUIThread(() =>
                {
                    HideLoading();
                    selected = SelectAssetTabs();
                });
                if (!selected)
                {
                    SaveCloseFastFileAndCleanUp();
                    return;
                }

                // Show loading indicator while parsing assets
                RunOnUIThread(() => ShowLoading($"Parsing {gameName} zone assets..."));

                // Parse asset records on a background thread
                await Task.Run(() =>
                {
                    LoadAssetRecordsData();
                });
            }
            catch (Exception ex)
            {
                RunOnUIThread(() => HideLoading());
                MessageBox.Show($"Failed to parse zone: {ex.Message}", "Zone Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            try
            {
                // Load UI on UI thread
                RunOnUIThread(() =>
                {
                    ShowLoading("Loading data to UI...");
                    LoadZoneDataToUI();
                    HideLoading();
                    EnableUI_Elements();
                    RememberOpenedFile(filePath);
                });
            }
            catch (Exception ex)
            {
                RunOnUIThread(() => HideLoading());
                MessageBox.Show($"Loading data failed: {ex.Message}", "Data Loading Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        /// <summary>
        /// Opens a zone file asynchronously.
        /// </summary>
        private async Task OpenZoneFileFromPathAsync(string filePath)
        {
            if (_isLoading)
                return;

            // For zone files, we can call the sync version wrapped in Task.Run
            // since the zone loading is the main heavy operation
            ShowLoading("Loading zone file...");

            try
            {
                await Task.Run(() =>
                {
                    // Use Invoke to call the sync method on the UI thread where needed
                    this.Invoke(() => OpenZoneFileFromPath(filePath));
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to open zone file: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                HideLoading();
            }
        }

        #endregion

        #region Right Click Context Menu initialization
        private string _rightClickedItemText = string.Empty;

        private void universalContextMenu_Opening(object sender, CancelEventArgs e)
        {
            copyToolStripMenuItem.Enabled = !string.IsNullOrEmpty(_rightClickedItemText);
        }

        private void copyToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!string.IsNullOrEmpty(_rightClickedItemText))
            {
                Clipboard.SetText(_rightClickedItemText);
            }
        }
        #endregion

        /// <summary>
        /// Parses and processes the asset records from the opened Fast File's zone.
        /// </summary>
        private void LoadAssetRecordsData(bool forcePatternMatching = false)
        {
            var zone = _openedFastFile.OpenedFastFileZone;
            increaseFileSizeToolStripMenuItem.Text = IsWaWPs3Open ? "Resize File" : "Increase File Size";
            increaseRawFileSizeToolStripMenuItem.Text = IsWaWPs3Open ? "Resize Raw File" : "Increase Raw File Size";

            // Set the zone asset records to this form's field
            _zoneAssetRecords = zone.ZoneFileAssets.ZoneAssetRecords;

            // Set these so it's shorter/easier to use them later
            _assetPoolStartOffset = zone.AssetPoolStartOffset;
            _assetPoolEndOffset = zone.AssetPoolEndOffset;

            // Ghosts: walk the (already inflated) zone using the pool's type IDs as a
            // schedule, striding from one header to the next with a byte-scan fallback.
            // This pairs every pool entry with its located header so non-rawfile types
            // (scriptfile, stringtable, weapon, image, …) get named in the asset-pool
            // tab alongside rawfiles. The shared MW2-style AssetRecordProcessor doesn't
            // recognise IW6 asset shapes, so we bypass it entirely.
            if (_openedFastFile.IsGhostsFile)
            {
                _processResult = new AssetRecordCollection();
                _menuLists = new List<MenuList>();

                if (_zoneAssetRecords != null && _zoneAssetRecords.Count > 0)
                {
                    var walk = GhostsAssetWalker.Walk(zone.Data, _zoneAssetRecords, scanStart: _assetPoolEndOffset);
                    _rawFileNodes = walk.RawFileNodes;
                }
                else
                {
                    _rawFileNodes = new List<RawFileNode>();
                }
                RawFileNode.CurrentZone = zone;
                _localizedEntries = new List<LocalizedEntry>();
                _techSets = new List<TechSetAsset>();
                _xanims = new List<XAnimParts>();
                _weapons = new List<WeaponAsset>();
                _images = new List<ImageAsset>();
                _stringTables = new List<StringTable>();
                _structuredDataDefs = new List<StructuredDataDefAsset>();
                _materials = new List<MaterialAsset>();
                _hasUnsupportedAssets = true;       // IW6 has many types we don't parse
                _originalLocalizeCount = 0;
                _hasUnsavedChanges = false;
                _localizeNeedsRebuild = false;
                return;
            }

            _processResult = AssetRecordProcessor.ProcessAssetRecords(_openedFastFile, _zoneAssetRecords, forcePatternMatching);

            // Keep parsed data available regardless of which tabs are shown.
            _menuLists = _processResult.MenuLists ?? new List<MenuList>();

            // Filter out rawfiles that are actually MenuList names (they have same .txt name but are menu
            // data). Use the full menu list so hiding its tab has no effect on the Raw Files list.
            var menuListNames = new HashSet<string>(
                (_processResult.MenuLists ?? new List<MenuList>()).Select(m => m.Name),
                StringComparer.OrdinalIgnoreCase);
            _rawFileNodes = _processResult.RawFileNodes.Where(r => IsWaWPs3Open || !menuListNames.Contains(r.FileName)).ToList();
            RawFileNode.CurrentZone = zone;
            _localizedEntries = _processResult.LocalizedEntries;
            _techSets = _processResult.TechSets ?? new List<TechSetAsset>();
            _xanims = _processResult.XAnims ?? new List<XAnimParts>();
            _weapons = _processResult.Weapons ?? new List<WeaponAsset>();
            _images = _processResult.Images ?? new List<ImageAsset>();
            _stringTables = _processResult.StringTables ?? new List<StringTable>();
            _materials = _processResult.Materials ?? new List<MaterialAsset>();
            _structuredDataDefs = new List<StructuredDataDefAsset>(); // only the IW4 walk (MW2 PS3) produces these

            // MW2 PS3: prefer the IW4 pointer-following reader over pattern matching for every asset
            // type it walks (rawfile, localize, stringtable, weapon, techset), but only when the full
            // IW4 walk succeeds (a partial walk would miss assets). The walk returns assets in pool
            // order, so each list lines up with the asset-pool records of that type.
            // The IW4 reader classifies .csv files as stringtables rather than rawfiles, so any scanner
            // rawfile the IW4 walk didn't produce (e.g. the .csv tables) is kept from the scanner so it
            // stays editable in the Raw Files tab.
            if (_openedFastFile.IsMW2File && !_openedFastFile.IsPC && !_openedFastFile.IsXbox360)
            {
                var iw4 = Iw4AssetBridge.TryRead(zone);
                if (iw4 != null)
                {
                    if (iw4.Complete)
                    {
                        // A complete walk is authoritative for every type it covers — replace the scan.
                        var iw4Names = new HashSet<string>(iw4.RawFileNodes.Select(n => n.FileName), StringComparer.OrdinalIgnoreCase);
                        var scannerOnly = _rawFileNodes.Where(n => !iw4Names.Contains(n.FileName)).ToList();
                        _rawFileNodes = iw4.RawFileNodes
                            .Where(r => !menuListNames.Contains(r.FileName))
                            .Concat(scannerOnly)
                            .ToList();
                        _localizedEntries = iw4.LocalizedEntries;
                        _stringTables = iw4.StringTables;
                        _weapons = iw4.Weapons;
                        _techSets = iw4.TechSets;
                        if (iw4.MenuLists.Count > 0)
                            _menuLists = iw4.MenuLists;
                        _structuredDataDefs = iw4.StructuredDataDefs;
                    }
                    else if (iw4.LocalizedEntries.Count > 0
                             && iw4.LocalizedEntries.Count == iw4.DeclaredLocalizeCount)
                    {
                        // Partial walk, but it read EVERY declared localize entry before stopping
                        // (e.g. code_post_gfx_mp.ff: the whole localize block sits before the first
                        // un-ported type, Sound). Use the pointer-walk localize instead of the
                        // FF-marker pattern scan. Other types stay on the scanner for this zone.
                        _localizedEntries = iw4.LocalizedEntries;
                    }

                    // Materials surface from a full read of the material pool — a complete walk, or a
                    // partial walk that still resolved every declared material (the multi-block reader
                    // reads standalone materials/techsets/shaders correctly, e.g. mp_favela_load).
                    if (iw4.Materials.Count > 0
                        && (iw4.Complete || iw4.Materials.Count == iw4.DeclaredMaterialCount))
                        _materials = iw4.Materials;
                }
            }

            // Track unsupported assets and original counts for safe save detection
            _hasUnsupportedAssets = !ZoneFileBuilder.ContainsOnlySupportedAssets(zone, _openedFastFile);
            _originalLocalizeCount = _localizedEntries?.Count ?? 0;
            _hasUnsavedChanges = false; // Reset - no changes made yet
            _directZoneValueEdits = 0;  // Reset - no in-place value edits yet
            _localizeNeedsRebuild = false; // Reset - no rebuild needed yet

            // also store updated records
            _zoneAssetRecords = _processResult.UpdatedRecords;
        }

        /// <summary>
        /// Loads all parsed zone data into the UI components for display.
        /// </summary>
        private void LoadZoneDataToUI()
        {
            reloadRawFilesPatternMatchingToolStripMenuItem.Available = !IsWaWPs3Open;
            // Load the asset pool into the ListView
            // The data LoadAssetRecordsData gets
            LoadAssetPoolIntoListView();

            // Load the raw files into the TreeView
            LoadRawFilesTreeView();

            // Load the values parsed from the zone header (tag count, asset record count)
            LoadZoneHeaderValues(_openedFastFile.OpenedFastFileZone);

            PopulateLocalizeAssets();
            PopulateMenuFiles();
            PopulateTechSets();
            PopulateXAnims();
            PopulateWeapons();
            PopulateImages();
            PopulateStringTables();
            PopulateStructuredDataDefs();
            PopulateMaterials();
            PopulateCollision_Map_Asset_StringData();

            // Ghosts has no script-string parser.
            if (!_openedFastFile.IsGhostsFile && ShowAssetType("tags"))
            {
                PopulateTags();
                // Ensure tags tab is visible
                if (!mainTabControl.TabPages.Contains(tagsTabPage))
                {
                    mainTabControl.TabPages.Insert(Math.Min(2, mainTabControl.TabPages.IndexOf(assetPoolTabPage)), tagsTabPage);
                }
            }
            else
            {
                _tags = null;
                // Hide tags tab
                if (mainTabControl.TabPages.Contains(tagsTabPage))
                {
                    mainTabControl.TabPages.Remove(tagsTabPage);
                }
            }
            PopulateAssetTabs();
            PopulateDependencyGraph();
        }

        /// <summary>
        /// Once all data has been loaded to the UI, show UI elements that were previously hidden/disabled.
        /// </summary>
        private void EnableUI_Elements()
        {
            // Show the tab control now that a file is loaded
            mainTabControl.Visible = true;

            // Enable relevant menu items
            renameRawFileToolStripMenuItem.Enabled = true;
            saveFastFileToolStripMenuItem.Enabled = true;
            saveFastFileAsToolStripMenuItem.Enabled = true;
            localizeToolsMenuItem.Enabled = _localizedEntries != null && _localizedEntries.Count > 0;
            fileInfoToolStripMenuItem.Enabled = true;
            fileReportToolStripMenuItem.Enabled = true;
        }

        /// <summary>
        /// Populates the TreeView with TreeNodes corresponding to RawFileNodes.
        /// Groups files by folder and sorts alphabetically for better organization.
        /// </summary>
        private void LoadRawFilesTreeView()
        {
            // Apply current filter (empty filter shows everything)
            LoadRawFilesTreeView(rawFilesSearchTextBox?.Text);
        }

        /// <summary>
        /// Populates the file tree, optionally filtered to only show files whose name
        /// contains <paramref name="filter"/> (case-insensitive). Pass null/empty to show all.
        /// </summary>
        private void LoadRawFilesTreeView(string? filter)
        {
            filesTreeView.Nodes.Clear();
            filesTreeView.BeginUpdate();

            try
            {
                var folderNodes = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);

                var sourceNodes = _rawFileNodes.OrderBy(n => n.FileName, StringComparer.OrdinalIgnoreCase);
                bool isFiltering = !string.IsNullOrEmpty(filter);
                if (isFiltering)
                {
                    sourceNodes = sourceNodes
                        .Where(n => n.FileName?.IndexOf(filter!, StringComparison.OrdinalIgnoreCase) >= 0)
                        .OrderBy(n => n.FileName, StringComparer.OrdinalIgnoreCase);
                }
                var sortedNodes = sourceNodes.ToList();

                // Update the count label
                if (rawFilesSearchCountLabel != null)
                {
                    rawFilesSearchCountLabel.Text = isFiltering
                        ? $"{sortedNodes.Count} of {_rawFileNodes.Count}"
                        : $"{_rawFileNodes.Count} files";
                }

                foreach (var rawFileNode in sortedNodes)
                {
                    var fileName = rawFileNode.FileName;
                    var lastSlash = fileName.LastIndexOf('/');

                    if (lastSlash > 0)
                    {
                        // File is in a folder - extract folder path and file name
                        var folderPath = fileName.Substring(0, lastSlash);
                        var displayName = fileName.Substring(lastSlash + 1);

                        // Get or create the folder node hierarchy
                        var parentNode = GetOrCreateFolderNode(folderNodes, folderPath, filesTreeView.Nodes);

                        // Create file node under the folder
                        var fileNode = new TreeNode(fileName) // Keep full path as node text for compatibility
                        {
                            Tag = rawFileNode
                        };
                        parentNode.Nodes.Add(fileNode);
                    }
                    else
                    {
                        // File is at root level
                        var fileNode = new TreeNode(fileName)
                        {
                            Tag = rawFileNode
                        };
                        filesTreeView.Nodes.Add(fileNode);
                    }
                }

                // Sort root-level nodes (folders first, then files, all alphabetically)
                SortTreeNodes(filesTreeView.Nodes);

                // When filtering, expand all folder nodes so matches aren't hidden
                if (isFiltering)
                    filesTreeView.ExpandAll();
            }
            finally
            {
                filesTreeView.EndUpdate();
            }

            UIManager.SetRawFileTreeNodeColors(filesTreeView);
        }

        // -----------------------------------------------------------------
        //  Raw files inline search/filter
        // -----------------------------------------------------------------

        private void rawFilesSearchTextBox_TextChanged(object sender, EventArgs e)
        {
            // Re-render the tree with the current filter text. Empty text shows everything.
            if (_rawFileNodes == null) return;
            LoadRawFilesTreeView(rawFilesSearchTextBox.Text);
        }

        private void rawFilesSearchClearButton_Click(object sender, EventArgs e)
        {
            if (rawFilesSearchTextBox.Text.Length > 0)
                rawFilesSearchTextBox.Clear();  // triggers TextChanged → re-renders tree
            rawFilesSearchTextBox.Focus();
        }

        /// <summary>
        /// Gets or creates a folder node hierarchy for the given folder path.
        /// </summary>
        private TreeNode GetOrCreateFolderNode(Dictionary<string, TreeNode> folderNodes, string folderPath, TreeNodeCollection rootNodes)
        {
            if (folderNodes.TryGetValue(folderPath, out var existingNode))
                return existingNode;

            // Check if this folder has a parent folder
            var lastSlash = folderPath.LastIndexOf('/');
            TreeNodeCollection parentCollection;

            if (lastSlash > 0)
            {
                var parentPath = folderPath.Substring(0, lastSlash);
                var parentNode = GetOrCreateFolderNode(folderNodes, parentPath, rootNodes);
                parentCollection = parentNode.Nodes;
            }
            else
            {
                parentCollection = rootNodes;
            }

            // Create the folder node
            var folderName = lastSlash > 0 ? folderPath.Substring(lastSlash + 1) : folderPath;
            var newFolderNode = new TreeNode(folderName)
            {
                Tag = null // Folder nodes don't have an associated RawFileNode
            };
            parentCollection.Add(newFolderNode);
            folderNodes[folderPath] = newFolderNode;

            return newFolderNode;
        }

        /// <summary>
        /// Sorts tree nodes alphabetically with folders first, then files.
        /// </summary>
        private void SortTreeNodes(TreeNodeCollection nodes)
        {
            var nodeList = nodes.Cast<TreeNode>().ToList();

            // Sort: folders (Tag == null) first, then files, both alphabetically
            var sorted = nodeList
                .OrderBy(n => n.Tag != null ? 1 : 0) // Folders first
                .ThenBy(n => n.Text, StringComparer.OrdinalIgnoreCase)
                .ToList();

            nodes.Clear();
            foreach (var node in sorted)
            {
                nodes.Add(node);
                // Recursively sort child nodes
                if (node.Nodes.Count > 0)
                    SortTreeNodes(node.Nodes);
            }
        }

        /// <summary>
        /// Recursively searches tree nodes to find one with a matching Tag.
        /// </summary>
        private TreeNode FindTreeNodeByTag(TreeNodeCollection nodes, object tag)
        {
            foreach (TreeNode node in nodes)
            {
                if (ReferenceEquals(node.Tag, tag))
                    return node;
                if (node.Nodes.Count > 0)
                {
                    var found = FindTreeNodeByTag(node.Nodes, tag);
                    if (found != null)
                        return found;
                }
            }
            return null;
        }

        /// <summary>
        /// Handles actions before selecting a new TreeView node, prompting to save unsaved changes.
        /// </summary>
        private void filesTreeView_BeforeSelect(object sender, TreeViewCancelEventArgs e)
        {
            if (IsWaWPs3Open)
                return;
            if (_previousSelectedNode?.Tag is RawFileNode prevNode && prevNode.HasUnsavedChanges)
            {
                var result = MessageBox.Show(
                    "You have unsaved changes to this file. Do you want to save before switching?",
                    "Unsaved Changes",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Warning);

                if (result == DialogResult.Yes)
                {
                    // Save the previous node into the zone bytes...
                    _rawFileService.SaveZoneRawFileChanges(
                        filesTreeView,
                        _openedFastFile.FfFilePath,
                        _openedFastFile.ZoneFilePath,
                        _rawFileNodes,
                        prevNode.RawFileContent,
                        _openedFastFile
                    );
                    prevNode.HasUnsavedChanges = false;

                    // ...then push that into the .ff. Without this, the subsequent File > Save
                    // sees HasUnsavedChanges = false for every node (we just cleared the only
                    // dirty one), bails with "No changes to save", and the edit silently
                    // vanishes the next time the FF is reopened (issue #14).
                    try
                    {
                        FastFileSave.Save(_openedFastFile.ZoneFilePath,
                                          _openedFastFile.FfFilePath,
                                          _openedFastFile);
                    }
                    catch (Exception ex)
                    {
                        FastFileLib.Logging.LogService.Error("Switch",
                            $"Recompress to FF failed during save-on-switch: {ex.Message}", ex);
                        MessageBox.Show($"Saved zone changes but recompressing to .ff failed:\n\n{ex.Message}",
                            "Save Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
                else if (result == DialogResult.Cancel)
                {
                    // Cancel the switch entirely
                    e.Cancel = true;
                    return;
                }
                else // DialogResult.No → discard changes
                {
                    // Revert the node's content back to the last‐loaded bytes
                    var originalText = Encoding.UTF8.GetString(prevNode.RawFileBytes);
                    prevNode.RawFileContent = originalText;
                    prevNode.HasUnsavedChanges = false;

                    // Immediately update the editor so the user sees the discard
                    textEditorControlEx1.TextChanged -= textEditorControlEx1_TextChanged;
                    textEditorControlEx1.SetTextAndRefresh(originalText);
                    textEditorControlEx1.TextChanged += textEditorControlEx1_TextChanged;
                }
            }

            // Now allow the selection to change
            _previousSelectedNode = filesTreeView.SelectedNode;
        }

        /// <summary>
        /// Double-clicking an image-extension raw file (jpg/png/bmp/gif/tiff/ico)
        /// opens it in a modal image viewer. Non-image files fall through —
        /// the text editor on the right is the normal view for those.
        /// </summary>
        private void filesTreeView_NodeMouseDoubleClick(object? sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Node?.Tag is not RawFileNode node) return;
            if (!RawFileImageViewerForm.IsImageRawFile(node.FileName)) return;
            using var viewer = new RawFileImageViewerForm(node);
            viewer.ShowDialog(this);
        }

        /// <summary>
        /// Handles actions after selecting a new TreeView node, loading the corresponding file content.
        /// </summary>
        private void filesTreeView_AfterSelect(object sender, TreeViewEventArgs e)
        {
            if (e.Node?.Tag is RawFileNode selectedNode)
            {
                // Load the file content into the editor without retriggering TextChanged.
                // For image-extension raw files with no text content, show a hint so the
                // user knows to double-click for the modal viewer (rather than seeing
                // a blank panel and assuming nothing's there).
                string display = selectedNode.RawFileContent ?? string.Empty;
                if (string.IsNullOrEmpty(display) && RawFileImageViewerForm.IsImageRawFile(selectedNode.FileName))
                    display = $"-- {selectedNode.FileName}{Environment.NewLine}-- Image file ({selectedNode.MaxSize:N0} bytes). Double-click in the tree to open the image viewer.";

                textEditorControlEx1.TextChanged -= textEditorControlEx1_TextChanged;
                textEditorControlEx1.SetTextAndRefresh(display);
                textEditorControlEx1.TextChanged += textEditorControlEx1_TextChanged;

                // Update UI
                UIManager.UpdateSelectedFileStatusStrip(selectedItemStatusLabel, selectedNode.FileName);
                UIManager.UpdateStatusStrip(
                    selectedFileMaxSizeStatusLabel,
                    selectedFileCurrentSizeStatusLabel,
                    IsWaWPs3Open ? WaWRawAllocation(selectedNode) : selectedNode.MaxSize,
                    IsWaWPs3Open ? Encoding.UTF8.GetByteCount(textEditorControlEx1.Text) : textEditorControlEx1.Text.Length
                );

                // Reset this node’s dirty flag now that its content is in sync
                if (!IsWaWPs3Open)
                    selectedNode.HasUnsavedChanges = false;

                // Track for BeforeSelect logic
                _previousSelectedNode = e.Node;
            }
        }

        /// <summary>
        /// Handles text changes in the editor, marking the content as unsaved.
        /// </summary>
        private void textEditorControlEx1_TextChanged(object sender, EventArgs e)
        {
            // Fetch the selected node from the TreeView
            if (filesTreeView.SelectedNode?.Tag is RawFileNode selectedNode)
            {
                // Update the RawFileContent in memory
                selectedNode.RawFileContent = textEditorControlEx1.Text;
                // Mark the file as having unsaved changes (dirty)
                if (IsWaWPs3Open)
                {
                    selectedNode.HasUnsavedChanges = !string.Equals(selectedNode.RawFileContent,
                        Encoding.UTF8.GetString(selectedNode.RawFileBytes), StringComparison.Ordinal);
                    UpdateWaWSaveState();
                }
                else
                {
                    selectedNode.HasUnsavedChanges = true;
                    _hasUnsavedChanges = true;
                }

                // The "current size" is simply the length of the editor text
                int currentSize = IsWaWPs3Open ? Encoding.UTF8.GetByteCount(textEditorControlEx1.Text) : textEditorControlEx1.Text.Length;

                // Update the status strip to reflect the new size
                UIManager.UpdateStatusStrip(
                    selectedFileMaxSizeStatusLabel,       // The label displaying "Max Size: XYZ"
                    selectedFileCurrentSizeStatusLabel,   // The label displaying "Current Size: XYZ"
                    IsWaWPs3Open ? WaWRawAllocation(selectedNode) : selectedNode.MaxSize,
                    currentSize                           // The new size in the editor
                );
            }
        }

        /// <summary>
        /// Saves the current Fast File, recompressing it.
        /// Patches changes in place to preserve all assets.
        /// Only rebuilds zone when injecting files or increasing sizes.
        /// </summary>
        private void saveFastFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_openedFastFile == null)
            {
                MessageBox.Show("No Fast File is currently opened.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (IsWaWPs3Open)
            {
                TrySaveWaWEdits();
                return;
            }

            try
            {
                // Apply all changes using shared helper
                var result = ApplyAllChangesToZone();
                if (!result.Success)
                    return; // Error was already shown by helper

                // Check if there were any changes
                if (result.RawFileChangeCount == 0 && result.MenuChangeCount == 0 && result.LocalizeChangeCount == 0 &&
                    result.OtherChangeCount == 0 && result.EntityTextPatches.Count == 0 && result.MapBinaryPatches.Count == 0)
                {
                    MessageBox.Show("No changes to save.", "Save", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                SaveAppliedChanges(result, writeFastFile: !_openedFastFile.IsFromZoneFile);

                // Build save message
                var changes = new List<string>();
                if (result.RawFileChangeCount > 0) changes.Add($"{result.RawFileChangeCount} raw file(s)");
                if (result.MenuChangeCount > 0) changes.Add($"{result.MenuChangeCount} menu(s)");
                if (result.LocalizeChangeCount > 0) changes.Add("localize entries");
                if (result.OtherChangeCount > 0) changes.Add($"{result.OtherChangeCount} value edit(s)");
                if (result.EntityTextPatches.Count > 0) changes.Add("entity positions");
                if (result.MapBinaryPatches.Count > 0) changes.Add("map lighting and routes");

                string savedPath = _openedFastFile.IsFromZoneFile ? _openedFastFile.ZoneFilePath : _openedFastFile.FfFilePath;
                MessageBox.Show($"Saved to:\n\n{savedPath}\n\n" +
                                $"Patched {string.Join(" and ", changes)} in place. All assets preserved.",
                                "Saved",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Asterisk);

                // Reset dirty flags after successful save
                _hasUnsavedChanges = false;
                _directZoneValueEdits = 0;
                _localizeNeedsRebuild = false;

                // Remove asterisk from title
                if (this.Text.EndsWith("*"))
                {
                    this.Text = this.Text.TrimEnd('*');
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save Fast File: {ex.Message}",
                                "Save Error",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Saves the Fast File as a new file.
        /// Performs a normal Save first, then copies the FF to the new location.
        /// </summary>
        private void saveFastFileAsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_openedFastFile == null)
            {
                MessageBox.Show("No Fast File is currently opened.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            using (var saveFileDialog = new SaveFileDialog())
            {
                saveFileDialog.Filter = "Fast Files (*.ff;*.ffm)|*.ff;*.ffm|All Files (*.*)|*.*";
                saveFileDialog.Title = "Save Fast File As";
                saveFileDialog.FileName = Path.GetFileName(_openedFastFile.FfFilePath);

                if (saveFileDialog.ShowDialog() == DialogResult.OK)
                {
                    if (IsWaWPs3Open)
                    {
                        TrySaveWaWEdits(saveFileDialog.FileName);
                        return;
                    }
                    try
                    {
                        string newFilePath = saveFileDialog.FileName;

                        // Apply all changes using shared helper (same as Save)
                        var result = ApplyAllChangesToZone();
                        if (!result.Success)
                            return; // Error was already shown by helper

                        SaveAppliedChanges(result, writeFastFile: true, copyTo: newFilePath);

                        // Build save message
                        var changes = new List<string>();
                        if (result.RawFileChangeCount > 0) changes.Add($"{result.RawFileChangeCount} raw file(s)");
                        if (result.MenuChangeCount > 0) changes.Add($"{result.MenuChangeCount} menu(s)");
                        if (result.LocalizeChangeCount > 0) changes.Add("localize entries");
                        if (result.EntityTextPatches.Count > 0) changes.Add("entity positions");
                        if (result.MapBinaryPatches.Count > 0) changes.Add("map lighting and routes");
                        string saveMessage = changes.Count > 0
                            ? $"Patched {string.Join(" and ", changes)}."
                            : "No changes to save.";

                        MessageBox.Show($"Fast File saved to:\n\n{newFilePath}\n\n{saveMessage}",
                                        "Saved",
                                        MessageBoxButtons.OK,
                                        MessageBoxIcon.Asterisk);

                        // Reset dirty flags after successful save
                        _hasUnsavedChanges = false;
                        _directZoneValueEdits = 0;
                        _localizeNeedsRebuild = false;

                        // Remove asterisk from title
                        if (this.Text.EndsWith("*"))
                        {
                            this.Text = this.Text.TrimEnd('*');
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Failed to save Fast File As: {ex.Message}",
                                        "Save Error",
                                        MessageBoxButtons.OK,
                                        MessageBoxIcon.Error);
                    }
                }
            }
        }

        /// <summary>
        /// Result of applying changes to zone data.
        /// </summary>
        private class ApplyChangesResult
        {
            public bool Success { get; set; } = true;
            public int RawFileChangeCount { get; set; }
            public int MenuChangeCount { get; set; }
            public int LocalizeChangeCount { get; set; }
            /// <summary>Direct in-place value edits already written to zone.Data (IW4 weapon fields,
            /// menu rect/colors). They don't go through the typed rebuild paths, so they're counted
            /// separately to keep "No changes to save" from skipping them.</summary>
            public int OtherChangeCount { get; set; }
            public Dictionary<int, byte[]> EntityTextPatches { get; } = new();
            public Dictionary<int, byte[]> MapBinaryPatches { get; } = new();
        }

        // Count of direct byte edits made to zone.Data (IW4 weapon/menu value edits) since the last
        // save. These are already patched into zone.Data; the save just needs to write + recompress.
        private int _directZoneValueEdits;

        private void SaveAppliedChanges(ApplyChangesResult result, bool writeFastFile, string? copyTo = null)
        {
            var file = _openedFastFile;
            var zone = file.OpenedFastFileZone;
            if (result.EntityTextPatches.Count == 0 && result.MapBinaryPatches.Count == 0)
            {
                File.WriteAllBytes(file.ZoneFilePath, zone.Data);
                if (writeFastFile)
                    FastFileSave.Save(file.ZoneFilePath, file.FfFilePath, file);
            }
            else
            {
                byte[] data = (byte[])zone.Data.Clone();
                foreach (var (offset, text) in result.EntityTextPatches)
                    text.CopyTo(data, offset);
                foreach (var (offset, patch) in result.MapBinaryPatches)
                    patch.CopyTo(data, offset);
                IReadOnlyList<WaWAssetRange>? verified = null;
                if (result.MapBinaryPatches.Count != 0)
                {
                    verified = WaWStringReferences.Create(data, false, [], collectAssetRanges: true).AssetRanges;
                    var prior = _processResult.WaWAssetRanges;
                    if (!prior.Select(Bounds).SequenceEqual(verified.Select(Bounds)))
                        throw new InvalidDataException("The edited map did not preserve the verified zone ranges.");
                }
                SaveWaWZoneData(data, writeFastFile);
                zone.Data = data;
                if (verified != null)
                    _processResult.WaWAssetRanges = verified;
                ClearPendingMapEdits();
                PopulateCollision_Map_Asset_StringData();
            }

            if (copyTo != null && !string.Equals(Path.GetFullPath(file.FfFilePath), Path.GetFullPath(copyTo), StringComparison.OrdinalIgnoreCase))
                File.Copy(file.FfFilePath, copyTo, overwrite: true);

            static (int, uint, int, int, int, int) Bounds(WaWAssetRange range) =>
                (range.PoolOffset, range.TypeId, range.StartOffset, range.EndOffset, range.BlockStartOffset, range.BlockEndOffset);
        }

        /// <summary>
        /// Applies all pending changes (raw files, menus, localize) to the zone data.
        /// This is the shared logic used by both Save and Save As.
        /// </summary>
        /// <returns>Result indicating success and change counts.</returns>
        private ApplyChangesResult ApplyAllChangesToZone()
        {
            var result = new ApplyChangesResult();
            foreach (var (offset, patch) in _pendingLightEdits)
                result.MapBinaryPatches.Add(offset, patch);
            foreach (var (offset, pending) in _pendingNavigationEdits)
                result.MapBinaryPatches.Add(offset, WaWNavigationLinkEditor.CreatePatch(_openedFastFile.OpenedFastFileZone.Data,
                    pending.Graph, pending.Links));
            foreach (var (offset, pending) in _pendingEntityMoves)
            {
                var loaded = _openedFastFile.OpenedFastFileZone.Data.AsSpan(offset, pending.Source.DataSize);
                if (!string.Equals(Encoding.Latin1.GetString(loaded).TrimEnd('\0'), pending.Source.RawText, StringComparison.Ordinal))
                    throw new InvalidDataException("The entity text changed after the map was opened. Export the moved entities before reloading.");
                result.EntityTextPatches.Add(offset, WaWMapEntityOriginEditor.Replace(loaded, pending.Positions));
            }

            // Sync current raw file editor text to the selected node (if any)
            if (filesTreeView.SelectedNode?.Tag is RawFileNode selectedNode)
            {
                selectedNode.RawFileContent = textEditorControlEx1.Text;
            }

            // Sync current menu file editor text to the selected menu (if any)
            if (_selectedMenuDef != null)
            {
                _selectedMenuDef.StringContent = menuFilesTextEditor.Text;
            }

            // Apply raw file changes in place (patch directly into zone data)
            if (_rawFileNodes != null && _openedFastFile != null)
            {
                byte[] zoneData = _openedFastFile.OpenedFastFileZone.Data;

                foreach (var node in _rawFileNodes)
                {
                    if (node.HasUnsavedChanges && (IsWaWPs3Open || !string.IsNullOrEmpty(node.RawFileContent)))
                    {
                        byte[] newContent = Encoding.UTF8.GetBytes(node.RawFileContent ?? "");

                        // Handle internally compressed raw files (MW2 16-byte header format)
                        if (node.IsCompressed && node.CompressedSize > 0)
                        {
                            // Re-compress the content via the shared lib helper so the
                            // editor and lib produce byte-identical zlib output.
                            byte[] compressedContent = FastFileLib.CompressionHelper.CompressZlib(newContent);

                            if (compressedContent.Length > node.CompressedSize)
                            {
                                var rebuildResult = MessageBox.Show(
                                    $"Compressed content ({compressedContent.Length} bytes) exceeds original slot ({node.CompressedSize} bytes).\n\n" +
                                    $"Do you want to rebuild the zone to accommodate the new content?\n\n" +
                                    "(Note: This will convert the file to uncompressed format)",
                                    "Rebuild Zone",
                                    MessageBoxButtons.YesNo,
                                    MessageBoxIcon.Question);

                                if (rebuildResult == DialogResult.Yes)
                                {
                                    // Update the node with uncompressed content before rebuild
                                    node.RawFileBytes = newContent;
                                    node.IsCompressed = false;
                                    node.HasUnsavedChanges = false;

                                    if (RebuildZoneWithCurrentData())
                                    {
                                        // Zone was rebuilt - all raw file content is now in the new zone
                                        // Mark all nodes as saved and return (old offsets are now invalid)
                                        foreach (var n in _rawFileNodes!)
                                        {
                                            n.HasUnsavedChanges = false;
                                        }
                                        result.RawFileChangeCount = _rawFileNodes.Count(n => !string.IsNullOrEmpty(n.RawFileContent));
                                        return result;
                                    }
                                    else
                                    {
                                        MessageBox.Show("Failed to rebuild zone.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                                        result.Success = false;
                                        return result;
                                    }
                                }
                                result.Success = false;
                                return result;
                            }

                            // Update header fields (16-byte format: [FFFF][compLen][len][FFFF])
                            int hdrOff = node.StartOfFileHeader;
                            // compressedLen at offset +4
                            zoneData[hdrOff + 4] = (byte)(compressedContent.Length >> 24);
                            zoneData[hdrOff + 5] = (byte)(compressedContent.Length >> 16);
                            zoneData[hdrOff + 6] = (byte)(compressedContent.Length >> 8);
                            zoneData[hdrOff + 7] = (byte)(compressedContent.Length);
                            // len at offset +8
                            zoneData[hdrOff + 8] = (byte)(newContent.Length >> 24);
                            zoneData[hdrOff + 9] = (byte)(newContent.Length >> 16);
                            zoneData[hdrOff + 10] = (byte)(newContent.Length >> 8);
                            zoneData[hdrOff + 11] = (byte)(newContent.Length);

                            // Write compressed data (pad with zeros if smaller)
                            for (int i = 0; i < node.CompressedSize && node.CodeStartPosition + i < zoneData.Length; i++)
                            {
                                zoneData[node.CodeStartPosition + i] = i < compressedContent.Length ? compressedContent[i] : (byte)0;
                            }

                            node.RawFileBytes = newContent;
                            node.CompressedSize = compressedContent.Length;
                        }
                        else
                        {
                            // Standard uncompressed raw file
                            if (newContent.Length > node.MaxSize)
                            {
                                MessageBox.Show($"Raw file '{node.FileName}' content ({newContent.Length} bytes) exceeds max size ({node.MaxSize} bytes).\n\n" +
                                                "Resize the allocation or reduce the content size.",
                                                "Content Too Large",
                                                MessageBoxButtons.OK,
                                                MessageBoxIcon.Warning);
                                result.Success = false;
                                return result;
                            }

                            // Patch the content directly into the zone data
                            for (int i = 0; i < node.MaxSize && node.CodeStartPosition + i < zoneData.Length; i++)
                            {
                                zoneData[node.CodeStartPosition + i] = i < newContent.Length ? newContent[i] : (byte)0;
                            }

                            node.RawFileBytes = newContent;
                        }

                        node.HasUnsavedChanges = false;
                        result.RawFileChangeCount++;
                    }
                }
            }

            // Apply menu file changes in place
            if (_menuLists != null)
            {
                foreach (var menuList in _menuLists)
                {
                    result.MenuChangeCount += menuList.Menus.Count(m => m.HasUnsavedChanges);
                }

                if (result.MenuChangeCount > 0)
                {
                    ApplyMenuFileChangesToZone();

                    // Reset menu dirty flags
                    foreach (var menuList in _menuLists)
                    {
                        foreach (var menu in menuList.Menus)
                        {
                            menu.HasUnsavedChanges = false;
                        }
                    }
                }
            }

            // Apply localize changes in place (if the form-level dirty flag indicates changes)
            if (_hasUnsavedChanges && _localizedEntries != null && _localizedEntries.Count > 0)
            {
                // If import was done, force rebuild; otherwise check if we can patch in place
                bool canPatch = !_localizeNeedsRebuild && CanPatchLocalizeInPlace();

                if (canPatch)
                {
                    if (PatchLocalizeEntriesInPlace())
                    {
                        result.LocalizeChangeCount = _localizedEntries.Count;
                    }
                }
                else
                {
                    // Can't patch in place - need to rebuild zone
                    if (_hasUnsupportedAssets)
                    {
                        var unsupportedTypes = ZoneFileBuilder.GetUnsupportedAssetInfo(
                            _openedFastFile!.OpenedFastFileZone, _openedFastFile);
                        var typeList = string.Join(", ", unsupportedTypes.Distinct().Take(5));

                        var dialogResult = MessageBox.Show(
                            $"Localize text size increased - zone must be rebuilt.\n\n" +
                            $"This zone contains unsupported asset types ({typeList}).\n" +
                            $"These assets will be LOST if you continue.\n\n" +
                            $"Do you want to rebuild the zone anyway?",
                            "Rebuild Zone",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Warning);

                        if (dialogResult != DialogResult.Yes)
                        {
                            result.Success = false;
                            return result;
                        }
                    }

                    // Rebuild the zone with updated localize entries
                    if (RebuildZoneWithCurrentData())
                    {
                        result.LocalizeChangeCount = _localizedEntries.Count;
                    }
                    else
                    {
                        MessageBox.Show("Failed to rebuild zone with localize changes.",
                            "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        result.Success = false;
                        return result;
                    }
                }
            }

            // Direct IW4 weapon/menu value edits are already in zone.Data — report them so the save
            // doesn't short-circuit on "no changes".
            result.OtherChangeCount = _directZoneValueEdits;

            return result;
        }

        /// <summary>
        /// Exits the application.
        /// </summary>
        private void exitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SaveCloseFastFileAndCleanUp(!keepZoneFileToolStripMenuItem.Checked);
            if (_openedFastFile == null)
                Close();
        }

        /// <summary>
        /// Removes comments from the code in the editor.
        /// </summary>
        private void removeCommentsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            try
            {
                textEditorControlEx1.Text = CommentRemover.RemoveCStyleComments(textEditorControlEx1.Text);
                textEditorControlEx1.Text = CommentRemover.RemoveCustomComments(textEditorControlEx1.Text);
                textEditorControlEx1.Text = Regex.Replace(textEditorControlEx1.Text, "(\\r\\n){2,}", "\r\n\r\n");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to remove comments: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Compresses the code in the editor.
        /// </summary>
        private void compressCodeToolStripMenuItem_Click(object sender, EventArgs e)
        {
            try
            {
                textEditorControlEx1.Text = CommentRemover.RemoveCStyleComments(textEditorControlEx1.Text);
                textEditorControlEx1.Text = CommentRemover.RemoveCustomComments(textEditorControlEx1.Text);
                textEditorControlEx1.Text = CodeCompressor.CompressCode(textEditorControlEx1.Text);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to compress code: {ex.Message}", "Compression Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Formats/beautifies the code in the editor with proper indentation and line breaks.
        /// </summary>
        private void formatCodeToolStripMenuItem_Click(object sender, EventArgs e)
        {
            try
            {
                textEditorControlEx1.Text = CodeFormatter.FormatCode(textEditorControlEx1.Text);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to format code: {ex.Message}", "Format Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Checks the syntax of the code in the editor.
        /// </summary>
        private void checkSyntaxToolStripMenuItem_Click(object sender, EventArgs e)
        {
            try
            {
                SyntaxChecker.CheckSyntax(textEditorControlEx1.Text);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Syntax check failed: {ex.Message}", "Syntax Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async void checkForUpdate()
        {
            try
            {
                var release = await ReleaseChecker.CheckForNewRelease("primetime43", "CoD-FF-Tools");

                if (release != null)
                {
                    int latestReleaseInt = ReleaseChecker.convertVersionToInt(release.tag_name);
                    int localProgramVersionInt = ReleaseChecker.convertVersionToInt(ApplicationConstants.ProgramVersion);

                    if (latestReleaseInt > localProgramVersionInt)
                    {
                        DialogResult result = MessageBox.Show(
                            "Current version: " + ApplicationConstants.ProgramVersion + "\nNew release available: " + release.name + " (" + release.tag_name + ")\nDo you want to download it?",
                            "New Release",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question
                        );

                        if (result == DialogResult.Yes)
                        {
                            try
                            {
                                var startInfo = new ProcessStartInfo
                                {
                                    FileName = ReleaseChecker.releaseURL,
                                    UseShellExecute = true
                                };

                                Process.Start(startInfo);
                            }
                            catch (System.ComponentModel.Win32Exception ex)
                            {
                                MessageBox.Show("An error occurred: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            }
                        }
                    }
                    else if (latestReleaseInt == localProgramVersionInt)
                    {
                        MessageBox.Show("You are using the latest version.", "No Update Available", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        Debug.WriteLine("Local version is newer than the latest release.");
                    }
                }
                else
                {
                    MessageBox.Show("No new releases available.", "Update Check", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to check for updates: {ex.Message}", "Update Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void injectFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "Inject a File";
                ofd.Filter = "Allowed Files (*.cfg;*.gsc;*.atr;*.csc;*.rmb;*.arena;*.vision)|*.cfg;*.gsc;*.atr;*.csc;*.rmb;*.arena;*.vision|All Files (*.*)|*.*";

                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    string selectedFilePath = ofd.FileName;
                    string rawFileName = Path.GetFileName(selectedFilePath);

                    // Detect if file has zone header or is a plain file
                    bool hasZoneHeader = DetectZoneHeader(selectedFilePath);

                    string rawFileNameFromHeader;
                    byte[] rawFileContent;
                    int newFileMaxSize;

                    if (hasZoneHeader)
                    {
                        // Parse the file to obtain expected header details.
                        var parsedNodes = RawFileParser.ExtractAllRawFilesSizeAndName(selectedFilePath);
                        if (parsedNodes == null || parsedNodes.Count == 0)
                        {
                            MessageBox.Show("Failed to parse the file header. The file may be corrupted.",
                                "Parse Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            return;
                        }
                        RawFileNode newRawFileNode = parsedNodes[0];
                        rawFileNameFromHeader = newRawFileNode.FileName;
                        rawFileContent = newRawFileNode.RawFileBytes;
                        newFileMaxSize = newRawFileNode.MaxSize;
                    }
                    else
                    {
                        // Plain file - prompt user for game path
                        string gamePath = PromptForGamePath(rawFileName);
                        if (string.IsNullOrWhiteSpace(gamePath))
                        {
                            MessageBox.Show("Injection canceled. A game path is required for plain files.",
                                "Injection Canceled", MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        rawFileNameFromHeader = gamePath;
                        rawFileContent = File.ReadAllBytes(selectedFilePath);
                        newFileMaxSize = rawFileContent.Length;
                    }

                    // Check if a file with the same header name already exists.
                    RawFileNode existingNode = _rawFileNodes
                        .FirstOrDefault(node => node.FileName.Equals(rawFileNameFromHeader, StringComparison.OrdinalIgnoreCase));

                    if (existingNode != null)
                    {
                        try
                        {
                            if (IsWaWPs3Open)
                            {
                                if (CanResizeWaWRawFiles())
                                {
                                    if (rawFileContent.Length < existingNode.MaxSize)
                                        Array.Resize(ref rawFileContent, existingNode.MaxSize);
                                    SaveWaWRawResize(WaWPs3RawFileEditor.Replace(_openedFastFile.OpenedFastFileZone.Data,
                                        existingNode.StartOfFileHeader, rawFileContent));
                                }
                                return;
                            }
                            if (newFileMaxSize > existingNode.MaxSize)
                                _rawFileService.IncreaseSize(_openedFastFile.ZoneFilePath, existingNode, rawFileContent);
                            else
                                _rawFileService.UpdateFileContent(_openedFastFile.ZoneFilePath, existingNode, rawFileContent);
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show($"Failed to update file: {ex.Message}",
                                "Injection Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            return;
                        }
                    }
                    else
                    {
                        // File doesn't exist in the FastFile - cannot add new raw files here
                        MessageBox.Show(
                            $"The raw file '{rawFileNameFromHeader}' does not exist in this FastFile.\n\n" +
                            "This tool can only update existing raw files.\n\n" +
                            "To add custom raw files, use the FF Compiler to build a custom FastFile.",
                            "File Not Found",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        return;
                    }

                    // Recompress the modified zone back to the FF on disk. Without this step
                    // the user's inject lives only in the .zone file - File > Save then sees
                    // no "dirty" raw file nodes (inject bypasses HasUnsavedChanges) and bails
                    // with "No changes to save", so the .ff on disk keeps its original 2020
                    // mtime and the edit never reaches the game. (Root cause of issue #14.)
                    try
                    {
                        FastFileSave.Save(_openedFastFile.ZoneFilePath,
                                          _openedFastFile.FfFilePath,
                                          _openedFastFile);
                    }
                    catch (Exception ex)
                    {
                        FastFileLib.Logging.LogService.Error("Inject",
                            $"Recompress to FF failed after inject of '{rawFileName}': {ex.Message}", ex);
                        MessageBox.Show($"Inject updated the zone, but recompressing to .ff failed:\n\n{ex.Message}",
                            "Save Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    RefreshZoneData();
                    ReloadAllRawFileNodesAndUI();
                    MessageBox.Show($"File '{rawFileName}' was successfully injected and saved to the FastFile.",
                        "Inject Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        /// <summary>
        /// Detects if a file has a zone header (FF FF FF FF markers).
        /// </summary>
        private bool DetectZoneHeader(string filePath)
        {
            try
            {
                byte[] header = new byte[12];
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read))
                {
                    if (fs.Length < 12)
                        return false;
                    fs.Read(header, 0, 12);
                }

                // Check for first marker (FF FF FF FF) at offset 0
                bool hasFirstMarker = header[0] == 0xFF && header[1] == 0xFF &&
                                       header[2] == 0xFF && header[3] == 0xFF;

                // Check for second marker (FF FF FF FF) at offset 8
                bool hasSecondMarker = header[8] == 0xFF && header[9] == 0xFF &&
                                        header[10] == 0xFF && header[11] == 0xFF;

                return hasFirstMarker && hasSecondMarker;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Prompts the user to enter a game path for a plain file.
        /// Automatically converts filename conventions like "maps__load.gsc" to "maps/_load.gsc"
        /// where "__" represents "/" in the game path.
        /// </summary>
        private string PromptForGamePath(string defaultFileName)
        {
            // Convert filename to game path by replacing "__" with "/"
            // e.g., "maps__load.gsc" -> "maps/_load.gsc"
            // e.g., "maps_mp_gametypes__dm.gsc" -> "maps/mp/gametypes/_dm.gsc"
            string suggestedPath = ConvertFileNameToGamePath(defaultFileName);

            using (var dialog = new RenameDialog(suggestedPath))
            {
                dialog.Text = "Enter Game Path";
                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    return dialog.NewFileName;
                }
                return null;
            }
        }

        /// <summary>
        /// Converts a filename with underscore conventions to a game path.
        /// - Single underscore followed by another underscore ("__") becomes "/_" (underscore file/folder name)
        /// - Single underscore at word boundary becomes "/" (path separator)
        /// Examples:
        /// - "maps__load.gsc" -> "maps/_load.gsc"
        /// - "maps_mp_gametypes_dm.gsc" -> "maps/mp/gametypes/dm.gsc"
        /// </summary>
        private string ConvertFileNameToGamePath(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return fileName;

            // Replace "__" with a placeholder first (for underscore-prefixed names like "_load")
            const string placeholder = "\x00UNDERSCORE\x00";
            string result = fileName.Replace("__", placeholder);

            // Replace remaining single underscores with forward slashes
            result = result.Replace("_", "/");

            // Restore the underscore-prefixed names
            result = result.Replace(placeholder, "/_");

            return result;
        }

        /// <summary>
        /// Exports the selected file, including its header information, to a chosen location.
        /// This format can be re-injected back into a FastFile.
        /// </summary>
        private void exportFileMenuItem_Click(object sender, EventArgs e)
        {
            RawFileNode selectedNode = GetSelectedRawFileNode();
            if (selectedNode == null)
                return;

            string fileExtension = Path.GetExtension(selectedNode.FileName);
            _rawFileService.ExportRawFile(selectedNode, fileExtension);
        }

        /// <summary>
        /// Exports only the content of the selected file without zone header.
        /// This is a clean script file for external editing.
        /// </summary>
        private void exportContentOnlyMenuItem_Click(object sender, EventArgs e)
        {
            RawFileNode selectedNode = GetSelectedRawFileNode();
            if (selectedNode == null)
                return;

            string fileExtension = Path.GetExtension(selectedNode.FileName);
            _rawFileService.ExportRawFileContentOnly(selectedNode, fileExtension);
        }

        /// <summary>
        /// Close the opened fast file, clear the tree view, and reset the form.
        /// Recompresses the zone file back into the fast file. (saves changes)
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void closeFastFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SaveCloseFastFileAndCleanUp(!keepZoneFileToolStripMenuItem.Checked);
        }

        private void renameFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            PerformRawFileRename();
        }

        /// <summary>
        /// Handles the Edit menu Rename Raw File click.
        /// </summary>
        private void renameRawFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            PerformRawFileRename();
        }

        /// <summary>
        /// Performs the raw file rename operation.
        /// Used by both the Edit menu and context menu rename options.
        /// </summary>
        private void PerformRawFileRename()
        {
            RawFileNode selectedNode = GetSelectedRawFileNode();
            if (selectedNode == null)
                return;
            if (IsWaWPs3Open && !CanResizeWaWRawFiles())
                return;

            _rawFileService.RenameRawFile(filesTreeView, _openedFastFile.FfFilePath, _openedFastFile.ZoneFilePath, _rawFileNodes, _openedFastFile);

            // Recompress to .ff so the rename actually reaches the game (issue #14 family).
            // The rename modifies the zone bytes directly without setting any HasUnsavedChanges,
            // so File > Save would otherwise see no work to do.
            try
            {
                FastFileSave.Save(_openedFastFile.ZoneFilePath, _openedFastFile.FfFilePath, _openedFastFile);
            }
            catch (Exception ex)
            {
                FastFileLib.Logging.LogService.Error("Rename",
                    $"Recompress to FF failed after rename: {ex.Message}", ex);
                MessageBox.Show($"Renamed in the zone, but recompressing to .ff failed:\n\n{ex.Message}",
                    "Save Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            ReloadAllRawFileNodesAndUI();
        }

        // Row tint colours for the Zone Header grid, keyed off field severity.
        private static readonly Color ZoneSectionBack = Color.FromArgb(225, 231, 239);
        private static readonly Color ZoneGoodBack = Color.FromArgb(231, 247, 231);
        private static readonly Color ZoneWarnBack = Color.FromArgb(255, 247, 224);
        private static readonly Color ZoneCriticalBack = Color.FromArgb(253, 231, 231);

        /// <summary>
        /// Renders the zone header as a sectioned, validated report: a health banner at the top
        /// and one annotated row per field, with the crash-critical fields (MemAlloc values, asset
        /// count, pointer placeholders) highlighted when their values are wrong.
        /// </summary>
        private void LoadZoneHeaderValues(ZoneFile zone)
        {
            if (zone == null || zone.HeaderFieldValues == null)
            {
                _openedFastFile.OpenedFastFileZone.ReadHeaderFields();
            }

            zone ??= _openedFastFile.OpenedFastFileZone;
            int parsedAssetCount = zone?.ZoneFileAssets?.ZoneAssetRecords?.Count ?? 0;
            var report = ZoneHeaderInspector.Build(
                zone?.Data,
                _openedFastFile.GameVersionEnum,
                _openedFastFile.IsXbox360,
                _openedFastFile.IsPC,
                _openedFastFile.IsWii,
                _openedFastFile.IsGhostsFile,
                zone?.Data?.LongLength ?? 0,
                parsedAssetCount);

            // --- Health banner ---
            string glyph = report.OverallSeverity switch
            {
                ZoneFieldSeverity.Good => "✓  ",
                ZoneFieldSeverity.Warning => "⚠  ",
                ZoneFieldSeverity.Critical => "✕  ",
                _ => ""
            };
            zoneHeaderSummaryLabel.Font = new Font("Segoe UI", 9.75f, FontStyle.Regular);
            zoneHeaderSummaryLabel.Text = report.Headline + Environment.NewLine + glyph + report.Health;
            (zoneHeaderSummaryPanel.BackColor, zoneHeaderSummaryLabel.ForeColor) = report.OverallSeverity switch
            {
                ZoneFieldSeverity.Good => (ZoneGoodBack, Color.FromArgb(27, 94, 32)),
                ZoneFieldSeverity.Warning => (ZoneWarnBack, Color.FromArgb(124, 89, 0)),
                ZoneFieldSeverity.Critical => (ZoneCriticalBack, Color.FromArgb(155, 28, 28)),
                _ => (SystemColors.Control, SystemColors.ControlText)
            };

            // --- Grid columns (built once) ---
            if (zoneInfoDataGridView.Columns.Count == 0)
            {
                void AddCol(string name, string header, int width, DataGridViewAutoSizeColumnMode mode = DataGridViewAutoSizeColumnMode.None)
                {
                    var col = new DataGridViewTextBoxColumn
                    {
                        Name = name,
                        HeaderText = header,
                        Width = width,
                        AutoSizeMode = mode,
                        SortMode = DataGridViewColumnSortMode.NotSortable,
                        Resizable = DataGridViewTriState.True
                    };
                    zoneInfoDataGridView.Columns.Add(col);
                }

                AddCol("Field", "Field", 165);
                AddCol("Decimal", "Decimal", 120);
                AddCol("Hex", "Hex", 110);
                AddCol("Offset", "Offset", 70);
                AddCol("Meaning", "Meaning", 0, DataGridViewAutoSizeColumnMode.Fill);
                AddCol("Status", "Status", 300);

                zoneInfoDataGridView.Columns["Decimal"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                zoneInfoDataGridView.Columns["Hex"].DefaultCellStyle.Font = new Font("Consolas", 9f);
                zoneInfoDataGridView.Columns["Meaning"].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                zoneInfoDataGridView.Columns["Status"].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                zoneInfoDataGridView.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
                zoneInfoDataGridView.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            }

            // --- Rows ---
            zoneInfoDataGridView.Rows.Clear();
            foreach (var field in report.Fields)
            {
                int index = zoneInfoDataGridView.Rows.Add(
                    field.Name, field.Decimal, field.Hex, field.Offset, field.Meaning, field.Status);
                var row = zoneInfoDataGridView.Rows[index];

                switch (field.Severity)
                {
                    case ZoneFieldSeverity.Section:
                        row.DefaultCellStyle.BackColor = ZoneSectionBack;
                        row.DefaultCellStyle.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
                        break;
                    case ZoneFieldSeverity.Good:
                        row.DefaultCellStyle.BackColor = ZoneGoodBack;
                        break;
                    case ZoneFieldSeverity.Warning:
                        row.DefaultCellStyle.BackColor = ZoneWarnBack;
                        break;
                    case ZoneFieldSeverity.Critical:
                        row.DefaultCellStyle.BackColor = ZoneCriticalBack;
                        row.DefaultCellStyle.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
                        break;
                }
            }
        }

        /// <summary>
        /// Populates the Tags page view with the tags extracted from the zone file.
        /// </summary>
        private void PopulateTags()
        {
            // Fetch the results
            _tags = TagOperations.FindTags(_openedFastFile.OpenedFastFileZone);

            tagsListView.Items.Clear();
            tagsListView.Columns.Clear();
            if (_tags == null)
                return;

            tagsListView.View = View.Details;
            tagsListView.MultiSelect = true;
            tagsListView.FullRowSelect = true;
            bool showIndexes = _tags.TagEntries.Any(entry => entry.ScriptStringIndex.HasValue);
            if (showIndexes)
                tagsListView.Columns.Add("Index", 65);
            tagsListView.Columns.Add("Tag (" + _tags.TagEntries.Count + ")", 100);
            tagsListView.Columns.Add("Offset", 100);

            foreach (var entry in _tags.TagEntries)
            {
                string tag = entry.Tag switch { null => "(null)", "" => "(empty)", _ => entry.Tag };
                var lvi = new ListViewItem(showIndexes ? entry.ScriptStringIndex?.ToString() ?? "" : tag);
                if (showIndexes)
                    lvi.SubItems.Add(tag);
                lvi.SubItems.Add(entry.OffsetDec is int offset ? $"0x{offset:X}" : "");

                tagsListView.Items.Add(lvi);
            }

            tagsListView.AutoResizeColumns(ColumnHeaderAutoResizeStyle.HeaderSize);
        }

        private void PopulateLocalizeAssets()
        {
            // Check if we have any localized entries in our processed results.
            if (_localizedEntries == null || _localizedEntries.Count <= 0)
            {
                mainTabControl.TabPages.Remove(localizeTabPage); // hide the tab page if there's no data to show
                return;
            }

            // Re-add the tab page if it was previously removed
            if (!mainTabControl.TabPages.Contains(localizeTabPage))
                AddAssetTab(localizeTabPage);

            // Clear any existing items and columns.
            localizeListView.Items.Clear();
            localizeListView.Columns.Clear();

            // Set up the ListView.
            localizeListView.View = View.Details;
            localizeListView.FullRowSelect = true;
            localizeListView.GridLines = true;
            localizeListView.ShowItemToolTips = true;

            // Add the required columns with "Text" as the last column.
            localizeListView.Columns.Add("Key", 120);
            localizeListView.Columns.Add("Start Offset", 100);
            localizeListView.Columns.Add("End Offset", 100);
            localizeListView.Columns.Add("Size", 80);
            localizeListView.Columns.Add("Text", 300);

            // Loop through each localized entry.
            foreach (var entry in _localizedEntries)
            {
                // Calculate the size difference.
                int size = entry.EndOfFileHeader - entry.StartOfFileHeader;

                // Create a new ListViewItem with the Key as the main text.
                ListViewItem lvi = new ListViewItem(entry.Key);

                // Add subitems in the new order.
                lvi.SubItems.Add($"0x{entry.StartOfFileHeader:X}");
                lvi.SubItems.Add($"0x{entry.EndOfFileHeader:X}");
                lvi.SubItems.Add($"0x{size:X}");
                lvi.SubItems.Add(entry.DisplayText);
                if (entry.IsReadOnlyText)
                    lvi.ToolTipText = "Shared string · Read-only";

                // Add the ListViewItem to the ListView.
                localizeListView.Items.Add(lvi);
            }

            // Auto-resize columns to fit header size.
            localizeListView.AutoResizeColumns(ColumnHeaderAutoResizeStyle.HeaderSize);
        }

        /// <summary>
        /// True if the parsed menu has a synthetic name like "(menu_0)" or "(external_30008C06)",
        /// indicating the parser couldn't recover the real window name from inline data.
        /// </summary>
        private static bool MenuHasParserPlaceholderName(Models.MenuDef menu)
        {
            string n = menu?.Name;
            return string.IsNullOrEmpty(n)
                || n.StartsWith("(menu_", StringComparison.Ordinal)
                || n.StartsWith("(external_", StringComparison.Ordinal)
                || n.StartsWith("(unnamed", StringComparison.Ordinal);
        }

        private void PopulateMenuFiles()
        {
            ResetMenuDependencies();
            // Check if we have any parsed MenuList assets
            bool hasMenuLists = _menuLists != null && _menuLists.Count > 0;

            if (!hasMenuLists)
            {
                mainTabControl.TabPages.Remove(menuFilesTabPage); // hide the tab page if there's no data to show
                return;
            }

            // Ensure the tab is shown
            if (!mainTabControl.TabPages.Contains(menuFilesTabPage))
            {
                AddAssetTab(menuFilesTabPage);
            }

            // Build the visual preview + properties UI (once), then (re)wire the tree.
            BuildMenuPreviewUI();
            menuFilesTreeView.Nodes.Clear();
            _selectedMenuList = null;
            _selectedMenuDef = null;
            menuFilesTreeView.AfterSelect -= MenuFilesTreeView_AfterSelect;
            menuFilesTreeView.AfterSelect += MenuFilesTreeView_AfterSelect;

            // Tree layout (menus only — items are shown in the visual preview, not as nodes):
            //   - 1 menu, parsed       → flat row "name [N items]"
            //   - 1 menu, parse failed → flat row "name [1 menu (parse failed)]"
            //   - N > 1 menus          → "name (N menus)" parent + one child per parsed menu
            foreach (var menuList in _menuLists)
            {
                if (menuList.HasVerifiedRanges)
                {
                    var file = new TreeNode(menuList.Name) { Tag = menuList };
                    foreach (var menu in menuList.Menus)
                        file.Nodes.Add(new TreeNode(menu.ReferenceTarget is { } target ? $"{target} (reference)"
                            : MenuHasParserPlaceholderName(menu) ? "Unnamed menu" : menu.Name) { Tag = menu });
                    menuFilesTreeView.Nodes.Add(file);
                    continue;
                }
                bool isSingleMenu = menuList.MenuCount == 1;
                bool firstParsed = menuList.Menus.Count > 0;
                bool firstHasParseFailureName = firstParsed && MenuHasParserPlaceholderName(menuList.Menus[0]);

                if (isSingleMenu && firstParsed && !firstHasParseFailureName)
                {
                    var menu = menuList.Menus[0];
                    string suffix = menu.ItemCount > 0 ? $" [{menu.ItemCount} items]" : "";
                    menuFilesTreeView.Nodes.Add(new TreeNode($"{menuList.Name}{suffix}") { Tag = menu });
                }
                else if (isSingleMenu)
                {
                    menuFilesTreeView.Nodes.Add(new TreeNode($"{menuList.Name} [1 menu (parse failed)]") { Tag = menuList });
                }
                else
                {
                    var parentNode = new TreeNode($"{menuList.Name} ({menuList.MenuCount} menus)") { Tag = menuList };
                    for (int i = 0; i < menuList.Menus.Count; i++)
                    {
                        var menu = menuList.Menus[i];
                        string label = MenuHasParserPlaceholderName(menu) ? $"menu #{i}" : menu.Name;
                        if (menu.ItemCount > 0)
                            label += $" [{menu.ItemCount} items]";
                        parentNode.Nodes.Add(new TreeNode(label) { Tag = menu });
                    }
                    int missing = menuList.MenuCount - menuList.Menus.Count;
                    if (missing > 0)
                        parentNode.Nodes.Add(new TreeNode($"+{missing} menu(s) not located") { Tag = menuList });
                    menuFilesTreeView.Nodes.Add(parentNode);
                }
            }

            if (menuFilesTreeView.Nodes.Count > 0)
            {
                var first = menuFilesTreeView.Nodes.Cast<TreeNode>()
                    .FirstOrDefault(node => node.Tag is MenuDef || node.Nodes.Count > 0) ?? menuFilesTreeView.Nodes[0];
                first.Expand();
                var selected = first.Nodes.Count > 0 ? first.Nodes[0] : first;
                menuFilesTreeView.SelectedNode = selected;
                if (_selectedMenuDef == null && _selectedMenuList == null)
                    MenuFilesTreeView_AfterSelect(menuFilesTreeView, new TreeViewEventArgs(selected));
            }
            if (mainTabControl.SelectedTab == menuFilesTabPage)
                _ = SearchMenuDependencies();
        }

        /// <summary>
        /// Builds the right-hand menu UI once: replaces the old text-decompiler editor with a visual
        /// layout preview (<see cref="MenuPreviewControl"/>) on top and a properties grid below.
        /// </summary>
        private void BuildMenuPreviewUI()
        {
            if (_menuPreviewUiBuilt)
                return;

            // Drop the legacy text editor from the right pane.
            menuFilesSplitContainer.Panel2.Controls.Clear();

            var rightSplit = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterWidth = 6,
            };

            _menuPreview = new UI.MenuPreviewControl { Dock = DockStyle.Fill };
            _menuPreview.SelectionChanged += MenuPreview_SelectionChanged;
            rightSplit.Panel1.Controls.Add(_menuPreview);
            BuildMenuDependencyControls(rightSplit.Panel1);

            _menuPropsGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = false, // per-cell: only value rows backed by a MenuValue are editable
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = SystemColors.Window,
            };
            _menuPropsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Property", FillWeight = 32, SortMode = DataGridViewColumnSortMode.NotSortable, ReadOnly = true });
            _menuPropsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Value", FillWeight = 68, SortMode = DataGridViewColumnSortMode.NotSortable });
            // Only rows tagged with a MenuValue (the menu's rect/colors/floats) are editable; everything
            // else (name, itemCount, item props) is read-only. Edits patch the zone at the value's offset.
            _menuPropsGrid.CellBeginEdit += (s, e) =>
            {
                if (e.ColumnIndex != 1 || _menuPropsGrid!.Rows[e.RowIndex].Tag is not MenuValue)
                    e.Cancel = true;
            };
            _menuPropsGrid.CellEndEdit += MenuPropsGrid_CellEndEdit;
            rightSplit.Panel2.Controls.Add(_menuPropsGrid);
            _menuItemSelector = new ComboBox
            {
                AccessibleName = "Menu item",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Top,
                Visible = false
            };
            _menuItemSelector.SelectedIndexChanged += (_, _) =>
            {
                int index = _menuItemSelector.SelectedIndex - 1;
                var menu = _menuPreview.Menu;
                _menuPreview.SelectItem(menu != null && index >= 0 && index < menu.Items.Count ? menu.Items[index] : null);
            };
            rightSplit.Panel2.Controls.Add(_menuItemSelector);

            menuFilesSplitContainer.Panel2.Controls.Add(rightSplit);
            // Give the preview the larger share once the control has a real height.
            void SetSplit(object? s, EventArgs e)
            {
                int maxDistance = rightSplit.Height - rightSplit.SplitterWidth - rightSplit.Panel2MinSize;
                if (maxDistance >= rightSplit.Panel1MinSize)
                {
                    rightSplit.SplitterDistance = Math.Clamp((int)(rightSplit.Height * 0.62),
                        rightSplit.Panel1MinSize, maxDistance);
                    rightSplit.SizeChanged -= SetSplit;
                }
            }
            rightSplit.SizeChanged += SetSplit;

            _menuPreviewUiBuilt = true;
            UpdateMenuDependencyVisibility();
        }

        private void MenuFilesTreeView_AfterSelect(object? sender, TreeViewEventArgs e)
        {
            if (_menuPreview == null)
                return;
            TrackPreviewMenuSelection(e.Node);

            if (e.Node?.Tag is MenuDef menu)
            {
                _selectedMenuList = e.Node.Parent?.Tag as MenuList;
                _selectedMenuDef = menu;

                var definition = menu.ReferenceTarget is { } target
                    ? _menuLists.Where(list => list.HasVerifiedRanges).SelectMany(list => list.Menus)
                        .FirstOrDefault(candidate => candidate.ReferenceTarget == null &&
                            string.Equals(candidate.Name, target, StringComparison.OrdinalIgnoreCase))
                    : menu;
                _menuDefinitionSource = _menuDependencies?.ActiveSource;
                if (menu.ReferenceTarget is { } name && _menuDependencies?.FindMenu(name) is { } external)
                {
                    definition = ReferenceEquals(external.Source.Zone, _menuDependencies.ActiveZone) && definition != null
                        ? definition : external.Menu;
                    _menuDefinitionSource = external.Source;
                }
                _menuPreview.WaWMultiplayer = GetWaWMenuMode();
                _menuPreview.ShowMenu(definition, definition == null ? $"Missing menu definition: {menu.ReferenceTarget}" : null);
                PopulateMenuItemSelector(definition);
                PopulateMenuProps(menu);

                selectedItemStatusLabel.Text = menu.ReferenceTarget is { } reference ? $"Menu reference: {reference}" : $"Menu: {menu.Name}";
                selectedItemStatusLabel.Visible = true;
                selectedFileMaxSizeStatusLabel.Text = definition == null ? "" : $"Items: {definition.ItemCount}";
                selectedFileMaxSizeStatusLabel.Visible = definition != null;
                UpdateMenuDependencyStatus();
            }
            else if (e.Node?.Tag is MenuList menuList)
            {
                _selectedMenuList = menuList;
                _selectedMenuDef = null;
                _menuPreview.Menu = null;
                _menuDefinitionSource = null;
                UpdateMenuDependencyStatus();
                PopulateMenuItemSelector(null);

                _menuPropsGrid!.Rows.Clear();
                AddPropRow("Menu file", menuList.Name);
                AddPropRow("Menu slots", menuList.MenuCount.ToString());
                if (menuList.HasVerifiedRanges)
                {
                    AddPropRow("Zone range", $"0x{menuList.StartOfFileHeader:X}–0x{menuList.DataEndOffset:X} (end exclusive)");
                    if (menuList.Menus.Count < menuList.MenuCount)
                        AddPropRow("Empty or unresolved slots", (menuList.MenuCount - menuList.Menus.Count).ToString());
                }
                else
                {
                    AddPropRow("Menus located", menuList.Menus.Count.ToString());
                }

                selectedItemStatusLabel.Text = $"MenuList: {menuList.Name}";
                selectedItemStatusLabel.Visible = true;
                selectedFileMaxSizeStatusLabel.Text = $"Menus: {menuList.Menus.Count}";
                selectedFileMaxSizeStatusLabel.Visible = true;
            }
            else
            {
                _selectedMenuList = null;
                _selectedMenuDef = null;
                _menuPreview.Menu = null;
                _menuDefinitionSource = null;
                UpdateMenuDependencyStatus();
                PopulateMenuItemSelector(null);
                _menuPropsGrid?.Rows.Clear();
            }
        }

        private void MenuPreview_SelectionChanged(object? sender, EventArgs e)
        {
            if (_menuItemSelector is { Visible: true } && _menuPreview?.Menu is { } previewMenu)
            {
                int index = _menuPreview.SelectedItem is ItemDef selected ? previewMenu.Items.IndexOf(selected) + 1 : 0;
                if (_menuItemSelector.SelectedIndex != index)
                    _menuItemSelector.SelectedIndex = index;
            }
            if (_menuPreview?.SelectedItem is ItemDef item)
                PopulateItemProps(item);
            else if (_selectedMenuDef != null)
                PopulateMenuProps(_selectedMenuDef);
        }

        private void PopulateMenuItemSelector(MenuDef? menu)
        {
            if (_menuItemSelector == null)
                return;
            _menuItemSelector.Items.Clear();
            _menuItemSelector.Visible = menu?.Items.Count > 0;
            if (menu == null || menu.Items.Count == 0)
                return;
            _menuItemSelector.Items.Add("Menu properties");
            for (int i = 0; i < menu.Items.Count; i++)
            {
                var item = menu.Items[i];
                string name = !string.IsNullOrEmpty(item.Window?.Name) ? item.Window.Name
                    : !string.IsNullOrEmpty(item.Text) ? _menuPreview?.DisplayText(item.Text) ?? item.Text : ((ItemType)item.Type).ToString();
                _menuItemSelector.Items.Add($"{(item.SlotIndex ?? i) + 1}. {name}");
            }
            _menuItemSelector.SelectedIndex = 0;
        }

        private void AddPropRow(string prop, string value, Color? swatch = null)
        {
            int i = _menuPropsGrid!.Rows.Add(prop, value);
            if (swatch.HasValue)
            {
                _menuPropsGrid.Rows[i].Cells[1].Style.BackColor = swatch.Value;
                // Pick a readable foreground for the swatch.
                double lum = 0.299 * swatch.Value.R + 0.587 * swatch.Value.G + 0.114 * swatch.Value.B;
                _menuPropsGrid.Rows[i].Cells[1].Style.ForeColor = lum < 110 ? Color.White : Color.Black;
            }
        }

        private void PopulateMenuProps(MenuDef menu)
        {
            if (_menuPropsGrid == null) return;
            _menuPropsGrid.Rows.Clear();
            if (menu.ReferenceTarget is { } target)
            {
                AddPropRow("Name", target);
                AddPropRow("Entry", "Named menu reference");
                AddPropRow("Definition", _menuPreview?.Menu == null ? $"Missing {target}" : $"Zone offset 0x{_menuPreview.Menu.StartOffset:X}");
                if (_menuDefinitionSource is { } source)
                    AddPropRow("Source FastFile", Path.GetFileName(source.Path));
                AddPropRow("Reference offset", $"0x{menu.StartOffset:X}");
                return;
            }
            AddPropRow("Name", MenuHasParserPlaceholderName(menu) ? "Unnamed menu" : menu.Name);
            AddPropRow("Item slots", menu.ItemCount.ToString());
            if (menu.ItemCount != menu.Items.Count)
                AddPropRow("Items available", menu.Items.Count.ToString());
            AddPropRow("Zone offset", $"0x{menu.StartOffset:X}");
            AddMenuMaterialProperty(menu.Window);
            if (_selectedMenuList?.HasVerifiedRanges == true)
                AddPropRow("Zone end", $"0x{menu.EndOffset:X} (exclusive)");

            // EditableValues carry the menu's rect + 5 colors (parsed with their zone offsets). These
            // rows are editable — committing a change writes it back to the zone at the value's offset.
            if (menu.EditableValues != null)
            {
                foreach (var v in menu.EditableValues)
                {
                    if (string.Equals(v.Name, "itemCount", StringComparison.OrdinalIgnoreCase))
                        continue;
                    Color? swatch = v.Type == MenuValueType.Color ? ColorFromFloats(v.FloatValues) : null;
                    AddEditableRow(v, swatch);
                }
            }
        }

        /// <summary>Adds a menu-property row backed by an editable <see cref="MenuValue"/> (committing
        /// the Value cell writes it to the zone). The row Tag carries the value so the edit handler
        /// can find it.</summary>
        private void AddEditableRow(MenuValue v, Color? swatch)
        {
            int i = _menuPropsGrid!.Rows.Add(v.Name, v.GetDisplayValue());
            var row = _menuPropsGrid.Rows[i];
            row.Tag = v;
            row.Cells[1].ToolTipText = "Editable — double-click to change, Enter to commit";
            if (swatch.HasValue)
            {
                row.Cells[1].Style.BackColor = swatch.Value;
                double lum = 0.299 * swatch.Value.R + 0.587 * swatch.Value.G + 0.114 * swatch.Value.B;
                row.Cells[1].Style.ForeColor = lum < 110 ? Color.White : Color.Black;
            }
        }

        private void MenuPropsGrid_CellEndEdit(object? sender, DataGridViewCellEventArgs e)
        {
            if (_menuPropsGrid == null || e.ColumnIndex != 1) return;
            var row = _menuPropsGrid.Rows[e.RowIndex];
            if (row.Tag is not MenuValue mv) return;

            string text = row.Cells[1].Value?.ToString() ?? string.Empty;
            if (mv.ParseValue(text) && _openedFastFile?.OpenedFastFileZone?.Data != null)
            {
                mv.IsModified = true;
                ZoneParsers.MenuDecompiler.ApplyMenuValueChanges(
                    _openedFastFile.OpenedFastFileZone.Data, new List<MenuValue> { mv }, !_openedFastFile.IsPC);
                _hasUnsavedChanges = true;
                _directZoneValueEdits++;
                UpdateWaWSaveState();

                // Re-display canonical formatting + refresh the color swatch.
                row.Cells[1].Value = mv.GetDisplayValue();
                if (mv.Type == MenuValueType.Color)
                {
                    var sw = ColorFromFloats(mv.FloatValues);
                    row.Cells[1].Style.BackColor = sw;
                    double lum = 0.299 * sw.R + 0.587 * sw.G + 0.114 * sw.B;
                    row.Cells[1].Style.ForeColor = lum < 110 ? Color.White : Color.Black;
                }
            }
            else
            {
                // Invalid input — revert to the stored value.
                row.Cells[1].Value = mv.GetDisplayValue();
            }
        }

        private void PopulateItemProps(ItemDef item)
        {
            if (_menuPropsGrid == null) return;
            _menuPropsGrid.Rows.Clear();
            string typeName = Enum.IsDefined(typeof(ItemType), item.Type) ? ((ItemType)item.Type).ToString() : $"type {item.Type}";
            AddPropRow("Item type", typeName);
            if (item.StartOffset is int offset) AddPropRow("Zone offset", $"0x{offset:X}");
            if (!string.IsNullOrEmpty(item.Window?.Name)) AddPropRow("name", item.Window!.Name);
            if (item.WaWVisibility is { } visibility)
                AddPropRow("Visibility", visibility switch
                {
                    WaWMenuVisibility.Hidden => "Hidden in stored layout",
                    WaWMenuVisibility.RuntimeConditional => "Depends on game state",
                    _ => "Visible in stored layout"
                });
            if (!string.IsNullOrEmpty(item.Text))
            {
                string display = _menuPreview?.DisplayText(item.Text) ?? item.Text;
                AddPropRow("text", display);
                if (!string.Equals(display, item.Text, StringComparison.Ordinal))
                    AddPropRow("Localization key", item.Text);
                else if (_menuDependencies != null && item.Text.StartsWith('@'))
                    AddPropRow("Localization", $"Missing {item.Text}");
            }
            AddMenuMaterialProperty(item.Window);
            if (item.WaWSlider is { } slider)
            {
                AddPropRow("Slider variable", slider.Name);
                AddPropRow("Slider range", FormattableString.Invariant($"{slider.Minimum:g}–{slider.Maximum:g}"));
                AddPropRow("Slider default", FormattableString.Invariant($"{slider.Default:g}"));
            }
            if (!string.IsNullOrEmpty(item.Dvar)) AddPropRow("dvar", item.Dvar);
            if (!string.IsNullOrEmpty(item.DvarTest)) AddPropRow("dvarTest", item.DvarTest);
            if (!string.IsNullOrEmpty(item.EnableDvar)) AddPropRow("enableDvar", item.EnableDvar);
            if (item.Window?.Rect is RectDef r)
                AddPropRow("rect", $"{r.X:0.#}, {r.Y:0.#}, {r.W:0.#}, {r.H:0.#}");
            if (item.StartOffset.HasValue && item.Window?.RectClient is RectDef client)
                AddPropRow("rectClient", $"{client.X:0.#}, {client.Y:0.#}, {client.W:0.#}, {client.H:0.#}");
        }

        private static Color ColorFromFloats(float[]? c)
        {
            if (c == null || c.Length < 3) return Color.Gray;
            int R = (int)Math.Clamp(c[0] * 255f, 0, 255);
            int G = (int)Math.Clamp(c[1] * 255f, 0, 255);
            int B = (int)Math.Clamp(c[2] * 255f, 0, 255);
            return Color.FromArgb(R, G, B);
        }

        /// <summary>
        /// Handles text changes in the menu files text editor.
        /// </summary>
        private void MenuFilesTextEditor_TextChanged(object? sender, EventArgs e)
        {
            if (_selectedMenuDef == null)
                return;

            // Mark as having unsaved changes
            _selectedMenuDef.HasUnsavedChanges = true;
            _selectedMenuDef.StringContent = menuFilesTextEditor.Text;

            // Update the title to show unsaved changes
            if (!this.Text.EndsWith("*"))
            {
                this.Text += "*";
            }
        }

        /// <summary>
        /// Applies menu file string changes to the zone data.
        /// Modified strings are written back to their original offsets.
        /// Parses the formatted text to match strings regardless of formatting.
        /// </summary>
        private void ApplyMenuFileChangesToZone(byte[]? stagedData = null)
        {
            if (_menuLists == null || _openedFastFile?.OpenedFastFileZone?.Data == null)
                return;

            byte[] zoneData = stagedData ?? _openedFastFile.OpenedFastFileZone.Data;
            // PC zones store multi-byte values little-endian; console (PS3 / Xbox 360)
            // and Wii are big-endian. The parser reads with the right endianness via
            // FastFile.IsPC, so writes must match — otherwise edited colors/rects/floats
            // get stored byte-swapped and the engine sees garbage values.
            bool isBigEndian = !_openedFastFile.IsPC;

            // Iterate over all menus in all menu lists
            foreach (var menuList in _menuLists)
            {
                foreach (var menu in menuList.Menus)
                {
                    if (!menu.HasUnsavedChanges)
                        continue;

                    // Parse and apply MenuValue changes (colors, rect, floats, etc.)
                    if (menu.EditableValues != null && menu.EditableValues.Count > 0)
                    {
                        var values = stagedData == null ? menu.EditableValues :
                            menu.EditableValues.Select(value => new MenuValue(value.Name, value.Type, value.Offset)
                            {
                                Size = value.Size,
                                StringValue = value.StringValue,
                                IntValue = value.IntValue,
                                FloatValues = (float[])value.FloatValues.Clone()
                            }).ToList();
                        var modifiedValues = ZoneParsers.MenuDecompiler.ParseEditedValues(menu.StringContent, values);

                        // Apply the float/color/rect changes to zone data
                        ZoneParsers.MenuDecompiler.ApplyMenuValueChanges(zoneData, modifiedValues, isBigEndian);
                    }

                    // Parse and apply string changes
                    if (menu.ExtractedStrings != null && menu.ExtractedStrings.Count > 0)
                    {
                        var stringChanges = ZoneParsers.MenuDecompiler.ParseEditedText(
                            menu.StringContent, menu.ExtractedStrings);

                        // Apply each string change to the zone data
                        foreach (var (original, newValue) in stringChanges)
                        {
                            if (string.IsNullOrEmpty(newValue))
                                continue;

                            // Write the new string to the zone data at the original offset
                            // Pad with nulls if shorter, truncate if longer
                            int maxLength = original.OriginalLength;
                            string valueToWrite = newValue.Length <= maxLength
                                ? newValue.PadRight(maxLength, '\0')
                                : newValue.Substring(0, maxLength);

                            byte[] newBytes = Encoding.ASCII.GetBytes(valueToWrite);

                            // Copy the new string bytes to the zone data
                            for (int j = 0; j < maxLength && original.Offset + j < zoneData.Length; j++)
                            {
                                zoneData[original.Offset + j] = j < newBytes.Length ? newBytes[j] : (byte)0;
                            }

                            if (stagedData == null)
                            {
                                original.Value = newValue;
                                original.IsModified = true;
                            }
                        }
                    }

                    // Reset the unsaved changes flag
                    if (stagedData == null)
                        menu.HasUnsavedChanges = false;
                }
            }
        }

        private void InitializeTechSetViewer()
        {
            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(2)
            };
            actions.Controls.Add(_viewTechSetButton);
            techSetsTabPage.Controls.Add(actions);
            _viewTechSetButton.Click += (_, _) => ViewSelectedTechSet();
            techSetsListView.DoubleClick += (_, _) => ViewSelectedTechSet();
            techSetsListView.SelectedIndexChanged += (_, _) =>
                _viewTechSetButton.Enabled = techSetsListView.SelectedItems.Count == 1 &&
                    techSetsListView.SelectedItems[0].Tag is TechSetAsset { HasSlotDetails: true };
        }

        private void ViewSelectedTechSet()
        {
            if (techSetsListView.SelectedItems.Count != 1 ||
                techSetsListView.SelectedItems[0].Tag is not TechSetAsset { HasSlotDetails: true } asset)
                return;
            var localDefinition = asset.ReferencedName is { } target
                ? _techSets.FirstOrDefault(set => set.HasSlotDetails && set.ReferencedName == null &&
                    string.Equals(set.Name, target, StringComparison.OrdinalIgnoreCase))
                : null;
            using var viewer = new TechSetViewerForm(asset, localDefinition);
            viewer.ShowDialog(this);
        }

        private void PopulateTechSets()
        {
            if (_techSets == null || _techSets.Count == 0)
            {
                mainTabControl.TabPages.Remove(techSetsTabPage); // hide the tab page if there's no data to show
                return;
            }

            bool showPs3Details = _openedFastFile is { IsCod5File: true, Platform: "PS3" };

            // Ensure the tab is shown
            if (!mainTabControl.TabPages.Contains(techSetsTabPage))
            {
                AddAssetTab(techSetsTabPage);
            }

            // Clear any existing items and columns.
            techSetsListView.Items.Clear();
            techSetsListView.Columns.Clear();

            // Set up the ListView.
            techSetsListView.View = View.Details;
            techSetsListView.FullRowSelect = true;
            techSetsListView.GridLines = true;

            // Add the required columns.
            techSetsListView.Columns.Add("Name", 200);
            if (showPs3Details)
                techSetsListView.Columns.Add("Entry", 140);
            techSetsListView.Columns.Add(showPs3Details ? "Populated Slots" : "Active Techniques", 120);
            techSetsListView.Columns.Add("World Vert Format", 120);
            techSetsListView.Columns.Add("Start Offset", 100);
            techSetsListView.Columns.Add("End Offset", 100);
            techSetsListView.Columns.Add(showPs3Details ? "Stored Size" : "Size", 80);
            _viewTechSetButton.Parent!.Visible = showPs3Details;
            if (!showPs3Details)
                techSetsListView.Columns.Add("Technique List", 400);

            // Loop through each techset.
            foreach (var techSet in _techSets)
            {
                // Create a new ListViewItem with the Name as the main text.
                ListViewItem lvi = new ListViewItem(techSet.Name);

                // Add subitems.
                if (showPs3Details)
                    lvi.SubItems.Add(techSet.ReferencedName is { } target ? $"Reference to {target}" : "Definition");
                lvi.SubItems.Add($"{techSet.ActiveTechniqueCount}/{techSet.Techniques.Length}");
                lvi.SubItems.Add($"0x{techSet.WorldVertFormat:X2}");
                lvi.SubItems.Add($"0x{techSet.StartOffset:X}");
                lvi.SubItems.Add($"0x{techSet.EndOffset:X}");
                int size = techSet.EndOffset - techSet.StartOffset;
                lvi.SubItems.Add($"0x{size:X}");

                if (!showPs3Details)
                    lvi.SubItems.Add(string.Join(", ", techSet.Techniques
                        .Where(technique => technique is { IsPresent: true }).Select(technique => technique.Name)));

                // Store the techset reference for potential selection handling
                lvi.Tag = techSet;

                // Add the ListViewItem to the ListView.
                techSetsListView.Items.Add(lvi);
            }

            // Auto-resize columns to fit header size.
            techSetsListView.AutoResizeColumns(ColumnHeaderAutoResizeStyle.HeaderSize);
        }

        private void PopulateXAnims()
        {
            var verified = _processResult?.WaWAssetRanges.Where(range => range.Animation != null).ToArray() ?? [];
            int verifiedEnd = _processResult?.WaWVerifiedEndOffset ?? 0;
            var scanned = _xanims?.Where(animation => animation.StartOffset >= verifiedEnd).ToArray() ?? [];
            if (verified.Length == 0 && scanned.Length == 0)
            {
                mainTabControl.TabPages.Remove(xAnimsTabPage); // hide the tab page if there's no data to show
                return;
            }

            // Ensure the tab is shown
            if (!mainTabControl.TabPages.Contains(xAnimsTabPage))
            {
                AddAssetTab(xAnimsTabPage);
            }

            // Clear any existing items and columns.
            xAnimsListView.Items.Clear();
            xAnimsListView.Columns.Clear();

            // Set up the ListView.
            xAnimsListView.View = View.Details;
            xAnimsListView.FullRowSelect = true;
            xAnimsListView.GridLines = true;
            xAnimsListView.ShowItemToolTips = true;

            // Add the required columns.
            xAnimsListView.Columns.Add("Name", 250);
            xAnimsListView.Columns.Add("Frames", 70);
            xAnimsListView.Columns.Add("Framerate", 80);
            xAnimsListView.Columns.Add("Duration", 80);
            xAnimsListView.Columns.Add("Bones", 60);
            xAnimsListView.Columns.Add("Loops", 50);
            xAnimsListView.Columns.Add("Delta", 50);
            xAnimsListView.Columns.Add("Start Offset", 100);
            xAnimsListView.Columns.Add("End Offset", 100);
            xAnimsListView.Columns.Add("Size", 80);

            foreach (var range in verified)
            {
                var animation = range.Animation!;
                AddRow(range, range.Name ?? $"XAnim at 0x{range.StartOffset:X}", animation.FrameCount,
                    animation.FrameRate, animation.Duration, animation.BoneCount, animation.Loops, animation.HasDelta,
                    range.StartOffset, range.EndOffset);
            }
            foreach (var animation in scanned)
                AddRow(animation, animation.Name, animation.NumFrames, animation.Framerate, animation.Duration,
                    animation.TotalBoneCount, animation.IsLooping, animation.HasDelta, animation.StartOffset, animation.EndOffset);

            void AddRow(object tag, string name, ushort frames, float rate, double? duration, int bones,
                bool loops, bool delta, int start, int end)
            {
                var row = new ListViewItem([name, frames.ToString(), float.IsFinite(rate) && rate > 0 ? $"{rate:F1}" : "—",
                    duration is double seconds && double.IsFinite(seconds) ? $"{seconds:F2}s" : "—",
                    bones.ToString(), loops ? "Yes" : "No", delta ? "Yes" : "No",
                    $"0x{start:X}", $"0x{end:X}", $"0x{end - start:X}"]) { Tag = tag };
                if (tag is WaWAssetRange)
                    row.ToolTipText = "Double-click or press Enter to inspect this animation.";
                xAnimsListView.Items.Add(row);
            }
        }

        private bool ViewSelectedXAnim() =>
            xAnimsListView.SelectedItems.Count == 1 && OpenAssetInspector(xAnimsListView.SelectedItems[0]);

        private static string Dash(string? s) => string.IsNullOrEmpty(s) ? "—" : s;

        private void PopulateWeapons()
        {
            // Check if we have any weapons in our processed results.
            if (_weapons == null || _weapons.Count <= 0)
            {
                mainTabControl.TabPages.Remove(weaponsTabPage); // hide the tab page if there's no data to show
                return;
            }

            // Ensure the tab is shown
            if (!mainTabControl.TabPages.Contains(weaponsTabPage))
            {
                AddAssetTab(weaponsTabPage);
            }

            // Clear any existing items and columns.
            weaponsListView.Items.Clear();
            weaponsListView.Columns.Clear();

            // Set up the ListView.
            weaponsListView.View = View.Details;
            weaponsListView.FullRowSelect = true;
            weaponsListView.GridLines = true;

            // Add the required columns.
            weaponsListView.Columns.Add("Internal Name", 180);
            weaponsListView.Columns.Add("Display Name", 150);
            weaponsListView.Columns.Add("Type", 60);
            weaponsListView.Columns.Add("Class", 70);
            weaponsListView.Columns.Add("Fire Type", 80);
            weaponsListView.Columns.Add("Penetrate", 70);
            weaponsListView.Columns.Add("Impact", 80);
            weaponsListView.Columns.Add("Inventory", 70);
            weaponsListView.Columns.Add("Damage", 55);
            weaponsListView.Columns.Add("Clip Size", 60);
            weaponsListView.Columns.Add("Max Ammo", 65);
            weaponsListView.Columns.Add("Start Offset", 85);
            weaponsListView.Columns.Add("End Offset", 85);

            // Loop through each weapon.
            foreach (var weapon in _weapons)
            {
                // Create a new ListViewItem with the Name as the main text.
                ListViewItem lvi = new ListViewItem(weapon.InternalName);

                lvi.SubItems.Add(weapon.DisplayName);

                if (weapon.IsStructuredView)
                {
                    // IW4 (MW2 PS3): enum columns come from the WeaponDef enum block decoded with the
                    // IW4 enum lists; numeric Damage/MaxAmmo aren't located in the layout yet → "—".
                    lvi.SubItems.Add(Dash(weapon.TypeName));
                    lvi.SubItems.Add(Dash(weapon.ClassName));
                    lvi.SubItems.Add(Dash(weapon.FireTypeName));
                    lvi.SubItems.Add(Dash(weapon.PenetrateName));
                    lvi.SubItems.Add(Dash(weapon.ImpactName));
                    lvi.SubItems.Add(Dash(weapon.InventoryName));
                    lvi.SubItems.Add(weapon.Damage >= 0 ? weapon.Damage.ToString() : "—");
                    lvi.SubItems.Add(weapon.ClipSize >= 0 ? weapon.ClipSize.ToString() : "—");
                    lvi.SubItems.Add(weapon.MaxAmmo >= 0 ? weapon.MaxAmmo.ToString() : "—");
                }
                else
                {
                    // Add subitems - use "N/A" for unparsed numeric fields (-1)
                    lvi.SubItems.Add(weapon.Damage >= 0 ? weapon.WeapType.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.Damage >= 0 ? weapon.WeapClass.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.Damage >= 0 ? weapon.FireType.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.Damage >= 0 ? weapon.PenetrateType.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.Damage >= 0 ? weapon.ImpactType.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.Damage >= 0 ? weapon.InventoryType.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.Damage >= 0 ? weapon.Damage.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.ClipSize >= 0 ? weapon.ClipSize.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.MaxAmmo >= 0 ? weapon.MaxAmmo.ToString() : "N/A");
                }

                lvi.SubItems.Add($"0x{weapon.StartOffset:X}");
                lvi.SubItems.Add($"0x{weapon.EndOffset:X}");

                // Store the weapon reference for potential selection handling
                lvi.Tag = weapon;

                // Add the ListViewItem to the ListView.
                weaponsListView.Items.Add(lvi);
            }

            // Auto-resize columns to fit header size.
            weaponsListView.AutoResizeColumns(ColumnHeaderAutoResizeStyle.HeaderSize);
        }

        private void PopulateImages()
        {
            // Check if we have any images in our processed results.
            if (_images == null || _images.Count <= 0)
            {
                mainTabControl.TabPages.Remove(imagesTabPage); // hide the tab page if there's no data to show
                return;
            }

            // Ensure the tab is shown
            if (!mainTabControl.TabPages.Contains(imagesTabPage))
            {
                AddAssetTab(imagesTabPage);
            }

            // Clear any existing items and columns.
            imagesListView.Items.Clear();
            imagesListView.Columns.Clear();

            // Set up the ListView.
            imagesListView.View = View.Details;
            imagesListView.FullRowSelect = true;
            imagesListView.GridLines = true;

            // Add the required columns.
            imagesListView.Columns.Add("Name", 280);
            imagesListView.Columns.Add("Resolution", 80);
            imagesListView.Columns.Add("Depth", 50);
            imagesListView.Columns.Add("Size", 80);
            imagesListView.Columns.Add("Map Type", 70);
            imagesListView.Columns.Add("Category", 60);
            imagesListView.Columns.Add("Streaming", 70);
            imagesListView.Columns.Add("Start Offset", 85);
            imagesListView.Columns.Add("End Offset", 85);

            // Loop through each image.
            foreach (var image in _images)
            {
                // Create a new ListViewItem with the Name as the main text.
                ListViewItem lvi = new ListViewItem(image.Name);

                // Add subitems
                lvi.SubItems.Add(image.Resolution);
                lvi.SubItems.Add(image.Depth.ToString());
                lvi.SubItems.Add(image.FormattedSize);
                lvi.SubItems.Add(image.MapType.ToString());
                lvi.SubItems.Add(image.Category.ToString());
                lvi.SubItems.Add(image.IsStreaming ? "Yes" : "No");
                lvi.SubItems.Add($"0x{image.StartOffset:X}");
                lvi.SubItems.Add($"0x{image.EndOffset:X}");

                // Store the image reference for potential selection handling
                lvi.Tag = image;

                // Add the ListViewItem to the ListView.
                imagesListView.Items.Add(lvi);
            }

            // Auto-resize columns to fit header size.
            imagesListView.AutoResizeColumns(ColumnHeaderAutoResizeStyle.HeaderSize);
        }

        /// <summary>
        /// Shows a preview of the selected image when double-clicked.
        /// </summary>
        private void imagesListView_DoubleClick(object? sender, EventArgs e)
        {
            if (imagesListView.SelectedItems.Count == 0)
                return;

            var selectedItem = imagesListView.SelectedItems[0];
            if (selectedItem.Tag is ImageAsset image)
            {
                using var previewForm = new ImagePreviewForm(image);
                previewForm.ShowDialog(this);
            }
        }

        /// <summary>
        /// Exports the selected XAnim's raw binary data from the zone file.
        /// </summary>
        private void exportXAnimMenuItem_Click(object? sender, EventArgs e)
        {
            if (xAnimsListView.SelectedItems.Count == 0)
            {
                MessageBox.Show("Please select an XAnim to export.", "No Selection",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var selectedItem = xAnimsListView.SelectedItems[0];
            var (name, start, end, frames, rate) = selectedItem.Tag switch
            {
                XAnimParts xanim => (xanim.Name, xanim.StartOffset, xanim.EndOffset, xanim.NumFrames, xanim.Framerate),
                WaWAssetRange { Animation: { } xanim } asset => (asset.Name, asset.StartOffset, asset.EndOffset, xanim.FrameCount, xanim.FrameRate),
                _ => (null, -1, -1, (ushort)0, 0f)
            };
            if (start < 0)
            {
                MessageBox.Show("Could not get XAnim data.", "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // Clean up name for filename
            string safeName = name ?? "xanim";
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                safeName = safeName.Replace(c, '_');
            }

            using (SaveFileDialog saveDialog = new SaveFileDialog())
            {
                saveDialog.Title = "Export XAnim Data";
                saveDialog.Filter = "Binary Data (*.bin)|*.bin|XAnim Data (*.xanim)|*.xanim|All Files (*.*)|*.*";
                saveDialog.FileName = $"{safeName}.bin";

                if (saveDialog.ShowDialog() == DialogResult.OK)
                {
                    try
                    {
                        // Get the zone data
                        byte[] zoneData = _openedFastFile.OpenedFastFileZone.Data;
                        int startOffset = start;
                        int length = end - start;

                        if (startOffset < 0 || startOffset + length > zoneData.Length)
                        {
                            MessageBox.Show("Invalid XAnim data offsets.", "Error",
                                MessageBoxButtons.OK, MessageBoxIcon.Error);
                            return;
                        }

                        byte[] xanimData = new byte[length];
                        Array.Copy(zoneData, startOffset, xanimData, 0, length);

                        File.WriteAllBytes(saveDialog.FileName, xanimData);

                        MessageBox.Show($"XAnim '{name}' exported successfully.\n\n" +
                                       $"Size: {length} bytes (0x{length:X})\n" +
                                       $"Frames: {frames}\n" +
                                       $"Framerate: {rate:F1} fps",
                                       "Export Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Failed to export XAnim: {ex.Message}", "Export Error",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        /// <summary>
        /// Opens the weapon editor when a weapon is double-clicked.
        /// </summary>
        private void weaponsListView_DoubleClick(object? sender, EventArgs e)
        {
            EditSelectedWeapon();
        }

        /// <summary>
        /// Opens the weapon editor from the context menu.
        /// </summary>
        private void editWeaponMenuItem_Click(object? sender, EventArgs e)
        {
            EditSelectedWeapon();
        }

        /// <summary>
        /// Opens the advanced weapon editor from the context menu.
        /// </summary>
        private void advancedEditWeaponMenuItem_Click(object? sender, EventArgs e)
        {
            if (weaponsListView.SelectedItems.Count == 0)
            {
                MessageBox.Show("Please select a weapon to edit.", "No Selection",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var selectedItem = weaponsListView.SelectedItems[0];
            var weapon = selectedItem.Tag as WeaponAsset;
            if (weapon == null)
            {
                MessageBox.Show("Could not get weapon data.", "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // IW4 pointer-walk weapons (MW2 PS3) are read-only — the WaW-tuned editor uses the wrong
            // byte layout. Show the structure detail view instead of the offset editor.
            if (weapon.IsStructuredView)
            {
                // MW2 PS3 (IW4): the WaW-tuned editor would corrupt the 0x684 layout, so use the
                // IW4 editor that writes only the byte-offset-verified scalar fields.
                byte[] iw4Zone = _openedFastFile.OpenedFastFileZone.Data;
                using (var editor = new Iw4WeaponEditorForm(weapon, iw4Zone))
                {
                    if (editor.ShowDialog(this) == DialogResult.OK && editor.ChangesSaved)
                    {
                        PopulateWeapons();
                        _hasUnsavedChanges = true;
                        _directZoneValueEdits++;
                    }
                }
                return;
            }

            // Open the advanced weapon editor dialog
            byte[] zoneData = _openedFastFile.OpenedFastFileZone.Data;
            var gameDefinition = GameDefinitions.GameDefinitionFactory.GetDefinition(_openedFastFile);

            using (var editorForm = new AdvancedWeaponEditorForm(weapon, zoneData, gameDefinition))
            {
                if (editorForm.ShowDialog(this) == DialogResult.OK && editorForm.ChangesSaved)
                {
                    // Update the ListView item with new values (re-read from zone data)
                    var updatedWeapon = weapon.HasVerifiedOffset
                        ? AssetRecordProcessor.ReadWaWWeapon(zoneData,
                            _processResult!.WaWAssetRanges.First(range => range.StartOffset == weapon.StartOffset))
                        : gameDefinition.ParseWeapon(zoneData, weapon.StartOffset);
                    if (updatedWeapon != null)
                    {
                        // Update the weapon object with new values
                        weapon.WeapClass = updatedWeapon.WeapClass;
                        weapon.WeapType = updatedWeapon.WeapType;
                        weapon.FireType = updatedWeapon.FireType;
                        weapon.PenetrateType = updatedWeapon.PenetrateType;
                        weapon.ImpactType = updatedWeapon.ImpactType;
                        weapon.InventoryType = updatedWeapon.InventoryType;
                        weapon.Damage = updatedWeapon.Damage;
                        weapon.ClipSize = updatedWeapon.ClipSize;
                        weapon.MaxAmmo = updatedWeapon.MaxAmmo;
                    }

                    UpdateWeaponListViewItem(selectedItem, weapon);

                    // Mark as modified
                    _hasUnsavedChanges = true;
                }
            }
        }

        /// <summary>
        /// Opens the weapon editor dialog for the selected weapon.
        /// </summary>
        private void EditSelectedWeapon()
        {
            if (weaponsListView.SelectedItems.Count == 0)
            {
                MessageBox.Show("Please select a weapon to edit.", "No Selection",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var selectedItem = weaponsListView.SelectedItems[0];
            var weapon = selectedItem.Tag as WeaponAsset;
            if (weapon == null)
            {
                MessageBox.Show("Could not get weapon data.", "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // IW4 pointer-walk weapons (MW2 PS3): the WaW-tuned byte-offset editor would write the
            // wrong layout and corrupt the zone, so show the read-only structure view instead.
            if (weapon.IsStructuredView)
            {
                // MW2 PS3 (IW4): the WaW-tuned editor would corrupt the 0x684 layout, so use the
                // IW4 editor that writes only the byte-offset-verified scalar fields.
                byte[] iw4Zone = _openedFastFile.OpenedFastFileZone.Data;
                using (var editor = new Iw4WeaponEditorForm(weapon, iw4Zone))
                {
                    if (editor.ShowDialog(this) == DialogResult.OK && editor.ChangesSaved)
                    {
                        PopulateWeapons();
                        _hasUnsavedChanges = true;
                        _directZoneValueEdits++;
                    }
                }
                return;
            }

            // Check if weapon data is valid (Damage >= 0 indicates successful parsing)
            if (weapon.Damage < 0)
            {
                MessageBox.Show($"Weapon '{weapon.InternalName}' could not be fully parsed.\n" +
                               "Editing is not available for weapons with incomplete data.",
                               "Cannot Edit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Open the weapon editor dialog
            byte[] zoneData = _openedFastFile.OpenedFastFileZone.Data;
            using (var editorForm = new WeaponEditorForm(weapon, zoneData))
            {
                if (editorForm.ShowDialog(this) == DialogResult.OK && editorForm.ChangesSaved)
                {
                    // Update the ListView item with new values
                    UpdateWeaponListViewItem(selectedItem, weapon);

                    // Mark as modified
                    _hasUnsavedChanges = true;

                    MessageBox.Show($"Weapon '{weapon.InternalName}' updated successfully.\n\n" +
                                   "Note: Changes are in memory. Use File > Save to write to disk.",
                                   "Weapon Updated", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        /// <summary>
        /// Updates a ListView item with the weapon's current values.
        /// </summary>
        private void UpdateWeaponListViewItem(ListViewItem item, WeaponAsset weapon)
        {
            item.SubItems[0].Text = weapon.InternalName;
            item.SubItems[1].Text = weapon.DisplayName;
            item.SubItems[2].Text = weapon.WeapType.ToString();
            item.SubItems[3].Text = weapon.WeapClass.ToString();
            item.SubItems[4].Text = weapon.FireType.ToString();
            item.SubItems[5].Text = weapon.PenetrateType.ToString();
            item.SubItems[6].Text = weapon.ImpactType.ToString();
            item.SubItems[7].Text = weapon.InventoryType.ToString();
            item.SubItems[8].Text = weapon.Damage.ToString();
            item.SubItems[9].Text = weapon.ClipSize.ToString();
            item.SubItems[10].Text = weapon.MaxAmmo.ToString();
        }

        private SplitContainer _stringTablesSplit = null!;
        private StringTableViewer? _stringTablePreview;

        private void InitializeStringTablesLayout()
        {
            _stringTablesSplit = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Width = 650,
                FixedPanel = FixedPanel.Panel1,
                SplitterDistance = 300,
                Panel1MinSize = 150,
                Panel2MinSize = 160
            };
            stringTablesInstructionLabel.Hide();
            stringTablesListView.MultiSelect = false;
            stringTablesListView.HideSelection = false;
            stringTablesListView.ShowItemToolTips = true;
            _stringTablesSplit.Panel1.Controls.Add(stringTablesListView);
            stringTablesTabPage.Controls.Add(_stringTablesSplit);

            stringTablesListView.SelectedIndexChanged += (_, _) => ShowStringTablePreview(SelectedStringTable());
            stringTablesListView.ClientSizeChanged += (_, _) => ResizeStringTableList();
        }

        private void PopulateStringTables()
        {
            stringTablesListView.Items.Clear();
            stringTablesListView.Columns.Clear();
            ShowStringTablePreview(null);
            if (_stringTables == null || _stringTables.Count <= 0)
            {
                mainTabControl.TabPages.Remove(stringTablesTabPage);
                return;
            }

            if (!mainTabControl.TabPages.Contains(stringTablesTabPage))
                AddAssetTab(stringTablesTabPage);

            stringTablesListView.Columns.Add("Table", 210);
            stringTablesListView.Columns.Add("Rows × cols", 75);
            foreach (var table in _stringTables)
            {
                var item = new ListViewItem(table.TableName)
                {
                    Tag = table,
                    ToolTipText = $"{table.TableName}\n{table.CellCount:N0} cells  •  Zone 0x{table.StartOfFileHeader:X}–0x{table.DataEndPosition:X}"
                };
                item.SubItems.Add($"{table.RowCount:N0} × {table.ColumnCount:N0}");
                stringTablesListView.Items.Add(item);
            }

            ResizeStringTableList();
            stringTablesListView.Items[0].Selected = true;
            ShowStringTablePreview(_stringTables[0]);
        }

        private void ResizeStringTableList()
        {
            if (stringTablesListView.Columns.Count == 2)
                stringTablesListView.Columns[0].Width = Math.Max(75, stringTablesListView.ClientSize.Width -
                    stringTablesListView.Columns[1].Width - SystemInformation.VerticalScrollBarWidth);
        }

        private StringTable? SelectedStringTable() => stringTablesListView.SelectedItems.Count == 0
            ? null
            : stringTablesListView.SelectedItems[0].Tag as StringTable;

        private void ShowStringTablePreview(StringTable? table)
        {
            if (ReferenceEquals(_stringTablePreview?.Table, table))
                return;

            _stringTablePreview?.Dispose();
            _stringTablePreview = null;
            if (table != null)
            {
                _stringTablePreview = new StringTableViewer(table, embedded: true, (_, _) => OpenStringTableWindow(table));
                _stringTablesSplit.Panel2.Controls.Add(_stringTablePreview);
            }
        }

        private void stringTablesListView_DoubleClick(object? sender, EventArgs e)
        {
            if (SelectedStringTable() is { } table)
                OpenStringTableWindow(table);
        }

        private void OpenStringTableWindow(StringTable table)
        {
            var headers = table.ViewerHeaders;
            using var viewer = new StringTableViewerForm(table);
            viewer.ShowDialog(this);
            if (!ReferenceEquals(headers, table.ViewerHeaders) && ReferenceEquals(_stringTablePreview?.Table, table))
            {
                ShowStringTablePreview(null);
                ShowStringTablePreview(table);
            }
        }

        // Code-built "Struct Data" tab (StructuredDataDef layout dumps). Built lazily so it only
        // appears for zones that actually have structureddatadef assets (MW2 PS3, via the IW4 walk).
        private TabPage? _structDataTabPage;
        private ListView? _structDataListView;

        /// <summary>
        /// Populates the Struct Data tab with the parsed StructuredDataDef layout dumps. Each row is a
        /// DefSet; double-click opens the full layout dump (enums / structs / arrays / root type).
        /// </summary>
        private void PopulateStructuredDataDefs()
        {
            if (_structuredDataDefs == null || _structuredDataDefs.Count == 0)
            {
                if (_structDataTabPage != null && mainTabControl.TabPages.Contains(_structDataTabPage))
                    mainTabControl.TabPages.Remove(_structDataTabPage);
                return;
            }

            if (_structDataTabPage == null)
            {
                _structDataTabPage = new TabPage("Struct Data");
                _structDataListView = new ListView
                {
                    Dock = DockStyle.Fill,
                    View = View.Details,
                    FullRowSelect = true,
                    GridLines = true,
                };
                _structDataListView.Columns.Add("Name", 340);
                _structDataListView.Columns.Add("Defs", 60);
                _structDataListView.Columns.Add("Enums", 70);
                _structDataListView.Columns.Add("Structs", 70);
                _structDataListView.Columns.Add("Offset", 100);
                _structDataListView.DoubleClick += structDataListView_DoubleClick;
                _structDataTabPage.Controls.Add(_structDataListView);
            }

            if (!mainTabControl.TabPages.Contains(_structDataTabPage))
                AddAssetTab(_structDataTabPage);

            _structDataListView!.Items.Clear();
            foreach (var def in _structuredDataDefs)
            {
                var lvi = new ListViewItem(def.Name);
                lvi.SubItems.Add(def.DefCount.ToString());
                lvi.SubItems.Add(def.EnumCount.ToString());
                lvi.SubItems.Add(def.StructCount.ToString());
                lvi.SubItems.Add($"0x{def.Offset:X}");
                lvi.Tag = def;
                _structDataListView.Items.Add(lvi);
            }
        }

        private void structDataListView_DoubleClick(object? sender, EventArgs e)
        {
            if (_structDataListView == null || _structDataListView.SelectedItems.Count == 0)
                return;
            if (_structDataListView.SelectedItems[0].Tag is StructuredDataDefAsset def)
            {
                using var viewer = new StructuredDataDefViewerForm(def);
                viewer.ShowDialog(this);
            }
        }

        // Code-built "Materials" tab (shader materials). Built lazily so it only appears for zones
        // that have material assets. Names come from the pattern scan for every game; the MW2 PS3
        // IW4 walk adds texture/constant/state-bit counts, the technique-set name, and per-texture /
        // per-constant detail (double-click).
        private TabPage? _materialsTabPage;
        private ListView? _materialsListView;
        private TextBox? _materialsSearchBox;

        private void PopulateMaterials()
        {
            if (_materials == null || _materials.Count == 0)
            {
                if (_materialsTabPage != null && mainTabControl.TabPages.Contains(_materialsTabPage))
                    mainTabControl.TabPages.Remove(_materialsTabPage);
                return;
            }

            if (_materialsTabPage == null)
            {
                _materialsTabPage = new TabPage("Materials");
                _materialsListView = new ListView
                {
                    Dock = DockStyle.Fill,
                    View = View.Details,
                    FullRowSelect = true,
                    GridLines = true,
                };
                _materialsListView.Columns.Add("Name", 320);
                _materialsListView.Columns.Add("Textures", 70);
                _materialsListView.Columns.Add("Constants", 70);
                _materialsListView.Columns.Add("State Bits", 70);
                _materialsListView.Columns.Add("Technique Set", 220);
                _materialsListView.Columns.Add("Source", 150);
                _materialsListView.Columns.Add("Offset", 90);
                _materialsListView.ItemActivate += materialsListView_DoubleClick;
                _materialsTabPage.Controls.Add(_materialsListView);
                _materialsSearchBox = new TextBox
                {
                    Dock = DockStyle.Top, PlaceholderText = "Filter by name, TechSet, owner, or offset",
                    AccessibleName = "Filter materials"
                };
                _materialsSearchBox.TextChanged += (_, _) => RefreshMaterialsList();
                _materialsTabPage.Controls.Add(_materialsSearchBox);
                // The form was already themed before this tab existed, so theme it now (the
                // auto-themer only walks each form once); no-op in light mode.
                UI.ThemeManager.ApplyTheme(_materialsTabPage);
            }

            if (!mainTabControl.TabPages.Contains(_materialsTabPage))
                AddAssetTab(_materialsTabPage);

            if (_materialsSearchBox!.TextLength != 0)
                _materialsSearchBox.Clear();
            else
                RefreshMaterialsList();
        }

        private void RefreshMaterialsList()
        {
            if (_materialsListView == null)
                return;

            string query = _materialsSearchBox?.Text.Trim() ?? "";
            _materialsListView.BeginUpdate();
            try
            {
                _materialsListView.Items.Clear();
                foreach (var mat in _materials ?? [])
                {
                    string offset = $"0x{mat.StartOfFileHeader:X}";
                    if (query.Length != 0 && !mat.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !mat.TechniqueSetName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !mat.AdditionalData.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !offset.Contains(query, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string name = mat.WaWDetails == null ? mat.Name : mat.Name.TrimStart(',');
                    string techSet = mat.WaWDetails == null ? mat.TechniqueSetName : mat.TechniqueSetName.TrimStart(',');
                    var row = new ListViewItem([name, mat.IsStructuredView ? mat.TextureCount.ToString() : "—",
                        mat.IsStructuredView ? mat.ConstantCount.ToString() : "—",
                        mat.IsStructuredView ? mat.StateBitsCount.ToString() : "—", techSet,
                        mat.AdditionalData, offset]) { Tag = mat };
                    _materialsListView.Items.Add(row);
                }
            }
            finally
            {
                _materialsListView.EndUpdate();
            }
        }

        private void materialsListView_DoubleClick(object? sender, EventArgs e)
        {
            if (_materialsListView == null || _materialsListView.SelectedItems.Count == 0)
                return;
            if (_materialsListView.SelectedItems[0].Tag is MaterialAsset mat)
            {
                if (mat.WaWDetails is { } details)
                {
                    OpenWaWMaterialInspector(details, this);
                    return;
                }
                using var viewer = new MaterialViewerForm(mat);
                viewer.ShowDialog(this);
            }
        }

        /// <summary>
        /// Stores the parsed collision map data for the viewer.
        /// </summary>
        private MapEntsData _mapEntsData;
        private readonly Dictionary<int, (MapEntsData Source, Dictionary<int, string> Positions)> _pendingEntityMoves = new();
        private ClipMapAsset _clipMapAsset;
        private TreeView _collisionEntityTreeView;
        private DataGridView _collisionPropertyGrid;
        private ListView _collisionMaterialsListView;
        private ToolStripTextBox _collisionSearchTextBox;
        private TextBox _collisionMaterialSearchTextBox;
        private Label _collisionStatusLabel;
        private Label _collisionMaterialStatusLabel;
        private Label _collisionEntityTitle = null!;
        private Label _collisionEntityOffset = null!;
        private Button _collisionEditEntityButton = null!;
        private ToolStripItem? _collisionShowOnMapButton;
        private Func<MapEntity, bool, Action?>? _getCollisionEntityMapAction;

        private void PopulateCollision_Map_Asset_StringData()
        {
            ClearCollisionMapView();
            var zone = _openedFastFile.OpenedFastFileZone;
            var ranges = _processResult?.WaWAssetRanges ?? [];
            WaWAssetRange[] geometry = ranges.Where(range => range.CollisionMap.HasValue).ToArray();
            var verifiedMaterials = !IsWaWPs3Open ? null : geometry
                .SelectMany(range => range.CollisionMap.GetValueOrDefault().ReadMaterials(zone.Data)).ToArray();
            var entitySources = ranges.Select(range => (range.Name, Body: range.CollisionMap?.MapEntities ?? range.MapEntities))
                .Where(source => source.Body is { TextLength: > 0 })
                .DistinctBy(source => source.Body!.Value.HeaderOffset)
                .Select(source => (source.Name, Data: ClipMapParser.ParseVerifiedMapEnts(zone.Data, source.Body!.Value)))
                .Where(source => source.Data != null)
                .ToArray();
            foreach (var (_, data) in entitySources)
            {
                if (_pendingEntityMoves.TryGetValue(data.DataStartOffset, out var pending))
                    foreach (var entity in data.Entities)
                        if (pending.Positions.TryGetValue(entity.SourceOffset - data.DataStartOffset, out var position))
                            entity.Properties["origin"] = position;
            }
            _mapEntsData = IsWaWPs3Open
                ? entitySources.FirstOrDefault().Data
                : ClipMapParser.ParseMapEnts(zone);
            _clipMapAsset = ClipMapParser.ParseClipMap(zone, _openedFastFile.IsPC, verifiedMaterials, _mapEntsData);
            bool hasEntities = _mapEntsData != null;
            bool hasMaterials = _clipMapAsset?.Materials?.Count > 0;

            if (geometry.Length == 0 && !hasEntities && !hasMaterials)
            {
                mainTabControl.TabPages.Remove(collision_Map_AssetTabPage);
                return;
            }

            collision_Map_AssetTabPage.Text = "Collision Map";
            if (!mainTabControl.TabPages.Contains(collision_Map_AssetTabPage))
                mainTabControl.TabPages.Insert(Math.Min(1, mainTabControl.TabPages.Count), collision_Map_AssetTabPage);

            var sections = new TabControl
            {
                Dock = DockStyle.Fill,
                Padding = new Point(6, 3)
            };
            bool hasRenderedMap = false;
            if (geometry.Length > 0)
            {
                var geometryTab = BuildCollisionGeometryTab(geometry, zone.Data, out var selectMap);
                sections.TabPages.Add(geometryTab);
                var renderedMaps = ranges.Where(range => range.GraphicsWorld != null && range.Name != null)
                    .Select(range => (World: range, Collision: geometry.FirstOrDefault(collision => collision.Name != null &&
                        string.Equals(Path.GetFileNameWithoutExtension(collision.Name), Path.GetFileNameWithoutExtension(range.Name),
                            StringComparison.OrdinalIgnoreCase))))
                    .Where(pair => pair.Collision.CollisionMap.HasValue)
                    .Select(pair => (pair.World, pair.Collision, Entities: entitySources.FirstOrDefault(source =>
                        source.Data.DataStartOffset == pair.Collision.CollisionMap?.MapEntities?.TextOffset).Data,
                        Navigation: ranges.FirstOrDefault(range => range.Navigation != null &&
                            range.TypeId == (uint)(pair.Collision.TypeId == (uint)CoD5AssetTypePS3.col_map_mp
                                ? CoD5AssetTypePS3.game_map_mp : CoD5AssetTypePS3.game_map_sp) &&
                            string.Equals(range.Name, pair.Collision.Name, StringComparison.OrdinalIgnoreCase)).Navigation,
                        Lights: ranges.FirstOrDefault(range => range.PrimaryLights != null &&
                            string.Equals(range.Name, pair.Collision.Name, StringComparison.OrdinalIgnoreCase)).PrimaryLights))
                    .ToArray();
                hasRenderedMap = renderedMaps.Length > 0;
                var lightDefinitions = ranges.Where(range => range.LightDefinition.HasValue && range.Name != null)
                    .GroupBy(range => range.Name!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.First().LightDefinition.GetValueOrDefault(), StringComparer.OrdinalIgnoreCase);
                Func<int, WaWGraphicsWorldPreview>? selectRenderedMap = null;
                var renderedTab = hasRenderedMap ? AddRenderedMapTab(sections, renderedMaps, lightDefinitions, zone.Data, out selectRenderedMap) : null;
                _getCollisionEntityMapAction = (entity, preferRendered) =>
                {
                    if (_mapEntsData is not { } source || !entity.TryGetOrigin(out var origin))
                        return null;
                    int mapIndex = Array.FindIndex(geometry, range =>
                        range.CollisionMap?.MapEntities?.TextOffset == source.DataStartOffset);
                    if (mapIndex < 0)
                        return null;
                    int renderedIndex = preferRendered && renderedTab != null ? Array.FindIndex(renderedMaps, pair =>
                        pair.Collision.PoolOffset == geometry[mapIndex].PoolOffset) : -1;

                    return () =>
                    {
                        if (renderedIndex >= 0 && selectRenderedMap != null)
                        {
                            var preview = selectRenderedMap(renderedIndex);
                            sections.SelectedTab = renderedTab;
                            if (preview.ShowEntity(entity))
                                return;
                        }
                        sections.SelectedTab = geometryTab;
                        selectMap(mapIndex).ShowEntity(origin, entity.DisplayName,
                            movedPosition => StageCollisionEntityMove(source, entity, movedPosition));
                    };
                };
            }
            if (hasEntities)
            {
                var entitiesTab = new TabPage("Entities");
                BuildEntitiesTabUI(entitiesTab, entitySources, hasRenderedMap);
                sections.TabPages.Add(entitiesTab);
                PopulateCollisionEntityTree();
            }
            if (hasMaterials)
            {
                var materialsTab = new TabPage("Materials");
                BuildMaterialsTabUI(materialsTab);
                sections.TabPages.Add(materialsTab);
                PopulateCollisionMaterialsList();
            }
            if (hasEntities || hasMaterials)
            {
                var summaryTab = new TabPage("Summary");
                BuildSummaryTabUI(summaryTab);
                sections.TabPages.Add(summaryTab);
            }

            collision_Map_AssetTabPage.Controls.Add(sections);
            ThemeManager.ApplyTheme(sections);
        }

        private void StageCollisionEntityMove(MapEntsData source, MapEntity entity, Vector3 movedPosition)
        {
            string position = FormattableString.Invariant($"{movedPosition.X:R} {movedPosition.Y:R} {movedPosition.Z:R}");
            entity.Properties["origin"] = position;
            if (!_pendingEntityMoves.TryGetValue(source.DataStartOffset, out var pending))
                _pendingEntityMoves.Add(source.DataStartOffset, pending = (source, new()));
            pending.Positions[entity.SourceOffset - source.DataStartOffset] = position;
            UpdateWaWSaveState();
            PopulateCollisionEntityTree(_collisionSearchTextBox.Text);
        }

        private TabPage AddRenderedMapTab(TabControl sections,
            (WaWAssetRange World, WaWAssetRange Collision, MapEntsData? Entities, WaWNavigationGraph? Navigation,
                IReadOnlyList<WaWPrimaryLight>? Lights)[] worlds, IReadOnlyDictionary<string, WaWLightDefinition> lightDefinitions, byte[] zone,
            out Func<int, WaWGraphicsWorldPreview> selectMap)
        {
            var tab = new TabPage("Rendered Map");
            sections.TabPages.Add(tab);
            Panel? host = null;
            ComboBox? maps = null;
            WaWGraphicsWorldPreview? preview = null;
            int selected = 0;
            sections.Selected += (_, e) =>
            {
                if (e.TabPage == tab)
                    ShowWorld(selected).RefreshEntities();
            };
            selectMap = ShowWorld;
            return tab;

            WaWGraphicsWorldPreview ShowWorld(int index)
            {
                if (preview != null && selected == index)
                    return preview;
                if (host == null)
                {
                    host = new Panel { Dock = DockStyle.Fill };
                    tab.Controls.Add(host);
                    if (worlds.Length > 1)
                    {
                        maps = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Rendered map" };
                        foreach (var world in worlds)
                            maps.Items.Add(world.World.Name!);
                        maps.SelectedIndex = index;
                        maps.SelectedIndexChanged += (_, _) =>
                        {
                            if (maps.SelectedIndex >= 0)
                                ShowWorld(maps.SelectedIndex);
                        };
                        tab.Controls.Add(maps);
                        ThemeManager.ApplyTheme(maps);
                    }
                }
                selected = index;
                preview?.Dispose();
                var pair = worlds[index];
                var navigation = pair.Navigation;
                if (navigation != null && _pendingNavigationEdits.TryGetValue(navigation.HeaderOffset, out var pending))
                    navigation = WaWNavigationLinkEditor.WithEdits(navigation, pending.Links);
                var lights = pair.Lights?.Select(light => _pendingLightEdits.TryGetValue(light.RecordOffset, out var bytes)
                    ? WaWPrimaryLightEditor.ReadPatch(bytes, light) : light).ToArray() ?? [];
                preview = new WaWGraphicsWorldPreview(pair.World.GraphicsWorld!, pair.Collision.CollisionMap.GetValueOrDefault(),
                    zone, pair.Entities?.Entities ?? [], navigation, lights, lightDefinitions, pair.Entities is { } source
                        ? (entity, position) => StageCollisionEntityMove(source, entity, position)
                        : null, StagePrimaryLight, pair.Navigation is { CanEditLinks: true } graph
                        ? (node, link, removed) => StageNavigationLink(graph, node, link, removed) : null) { Dock = DockStyle.Fill };
                host.Controls.Add(preview);
                ThemeManager.ApplyTheme(preview);
                if (maps != null)
                    maps.SelectedIndex = index;
                return preview;
            }
        }

        private static TabPage BuildCollisionGeometryTab(WaWAssetRange[] geometry, byte[] zone,
            out Func<int, CollisionMapPreviewControl> selectMap)
        {
            var tab = new TabPage("Geometry");
            var host = new Panel { Dock = DockStyle.Fill };
            tab.Controls.Add(host);
            var preview = CreatePreview(0);
            selectMap = _ => preview;
            if (geometry.Length == 1)
                return tab;

            var maps = new ComboBox
            {
                Dock = DockStyle.Top,
                DropDownStyle = ComboBoxStyle.DropDownList,
                AccessibleName = "Collision map"
            };
            foreach (var range in geometry)
                maps.Items.Add(range.Name is { Length: > 0 } name ? $"{name}  (0x{range.StartOffset:X})" : $"0x{range.StartOffset:X}");
            maps.SelectedIndex = 0;
            maps.SelectedIndexChanged += (_, _) =>
            {
                if (maps.SelectedIndex >= 0)
                {
                    preview.Dispose();
                    preview = CreatePreview(maps.SelectedIndex);
                }
            };
            selectMap = index =>
            {
                maps.SelectedIndex = index;
                return preview;
            };
            tab.Controls.Add(maps);
            return tab;

            CollisionMapPreviewControl CreatePreview(int index)
            {
                var control = new CollisionMapPreviewControl(geometry[index], zone) { Dock = DockStyle.Fill };
                host.Controls.Add(control);
                ThemeManager.ApplyTheme(control);
                return control;
            }
        }

        private void ClearCollisionMapView()
        {
            while (collision_Map_AssetTabPage.Controls.Count > 0)
                collision_Map_AssetTabPage.Controls[0].Dispose();
            _clipMapAsset = null;
            _mapEntsData = null;
            _getCollisionEntityMapAction = null;
            _collisionShowOnMapButton = null;
        }

        private void BuildEntitiesTabUI(TabPage tab, (string? Name, MapEntsData Data)[] entitySources, bool hasRenderedMap)
        {
            var export = new ToolStripDropDownButton("Export");
            export.DropDownItems.Add("Entity file (.ent)", null, CollisionExportEntities_Click);
            export.DropDownItems.Add("Original entity text (.txt)", null, CollisionExportRaw_Click);
            var expandAll = new ToolStripButton("Expand all");
            expandAll.Click += (_, _) => _collisionEntityTreeView.ExpandAll();
            var collapseAll = new ToolStripButton("Collapse all");
            collapseAll.Click += (_, _) => _collisionEntityTreeView.CollapseAll();

            _collisionSearchTextBox = new ToolStripTextBox
            {
                AutoSize = false,
                Width = 230,
                AccessibleName = "Filter entities",
                ToolTipText = "Search class names, properties, and values"
            };
            _collisionSearchTextBox.TextChanged += CollisionSearchTextBox_TextChanged;
            var clear = new ToolStripButton("Clear") { Enabled = false, AccessibleName = "Clear entity filter" };
            clear.Click += (_, _) => _collisionSearchTextBox.Clear();
            _collisionSearchTextBox.TextChanged += (_, _) => clear.Enabled = _collisionSearchTextBox.TextLength > 0;
            var toolbar = new ToolStrip(new ToolStripLabel("Filter"), _collisionSearchTextBox, clear,
                new ToolStripSeparator(), expandAll, collapseAll, new ToolStripSeparator(), export)
            { GripStyle = ToolStripGripStyle.Hidden };
            if (_getCollisionEntityMapAction != null)
            {
                if (hasRenderedMap)
                {
                    var show = new ToolStripSplitButton("Show on map") { Enabled = false };
                    show.ButtonClick += (_, _) => ShowSelectedEntity(preferRendered: true);
                    show.DropDownItems.Add("Collision Geometry", null, (_, _) => ShowSelectedEntity(preferRendered: false));
                    _collisionShowOnMapButton = show;
                }
                else
                {
                    var show = new ToolStripButton("Show on map") { Enabled = false };
                    show.Click += (_, _) => ShowSelectedEntity(preferRendered: false);
                    _collisionShowOnMapButton = show;
                }
                toolbar.Items.Insert(toolbar.Items.Count - 1, _collisionShowOnMapButton);

                void ShowSelectedEntity(bool preferRendered)
                {
                    if (_collisionEntityTreeView.SelectedNode?.Tag is MapEntity entity)
                        _getCollisionEntityMapAction?.Invoke(entity, preferRendered)?.Invoke();
                }
            }
            if (entitySources.Length > 1)
            {
                var sourcePicker = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                foreach (var (name, data) in entitySources)
                    sourcePicker.Items.Add($"{name ?? "Map entities"} (0x{data.DataStartOffset:X})");
                sourcePicker.SelectedIndex = 0;
                sourcePicker.SelectedIndexChanged += (_, _) =>
                {
                    if (sourcePicker.SelectedIndex < 0)
                        return;
                    _mapEntsData = entitySources[sourcePicker.SelectedIndex].Data;
                    _clipMapAsset.MapEnts = _mapEntsData;
                    PopulateCollisionEntityTree(_collisionSearchTextBox.Text);
                };
                toolbar.Items.Insert(0, sourcePicker);
                toolbar.Items.Insert(0, new ToolStripLabel("Entity source"));
            }

            _collisionStatusLabel = new Label
            {
                Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0)
            };

            // Entity tree view
            _collisionEntityTreeView = new TreeView
            {
                Dock = DockStyle.Fill,
                HideSelection = false,
                ShowNodeToolTips = true,
                AccessibleName = "Entities by class"
            };
            _collisionEntityTreeView.AfterSelect += CollisionEntityTreeView_AfterSelect;
            _collisionEntityTreeView.NodeMouseDoubleClick += CollisionEntityTreeView_NodeMouseDoubleClick;

            _collisionPropertyGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                BackgroundColor = SystemColors.Window,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
                ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
                AccessibleName = "Selected entity properties"
            };
            _collisionPropertyGrid.BackgroundColorChanged += (sender, _) =>
            {
                if (!ThemeManager.IsDark && sender is DataGridView grid && grid.BackgroundColor != SystemColors.Window)
                    grid.BackgroundColor = SystemColors.Window;
            };
            _collisionPropertyGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Property", FillWeight = 25 });
            _collisionPropertyGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Value", FillWeight = 75 });

            _collisionEntityTitle = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            _collisionEntityOffset = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            _collisionEditEntityButton = new Button { Anchor = AnchorStyles.Right, AutoSize = true, Text = "Edit entity" };
            _collisionEditEntityButton.Click += (_, _) =>
            {
                if (_collisionEntityTreeView.SelectedNode?.Tag is MapEntity entity)
                    ShowMapEntityEditor(entity);
            };
            var detailsHeader = new TableLayoutPanel
            {
                Dock = DockStyle.Top, Height = 52, Padding = new Padding(5, 3, 5, 3), ColumnCount = 2, RowCount = 2
            };
            detailsHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            detailsHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            detailsHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            detailsHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            detailsHeader.Controls.Add(_collisionEntityTitle, 0, 0);
            detailsHeader.Controls.Add(_collisionEntityOffset, 0, 1);
            detailsHeader.Controls.Add(_collisionEditEntityButton, 1, 0);
            detailsHeader.SetRowSpan(_collisionEditEntityButton, 2);

            var splitContainer = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterWidth = 6,
                FixedPanel = FixedPanel.Panel1
            };

            splitContainer.Panel1.Controls.Add(_collisionEntityTreeView);
            splitContainer.Panel2.Controls.Add(_collisionPropertyGrid);
            splitContainer.Panel2.Controls.Add(detailsHeader);

            tab.Controls.Add(splitContainer);
            tab.Controls.Add(_collisionStatusLabel);
            tab.Controls.Add(toolbar);

            splitContainer.SizeChanged += SetInitialSplit;
            SetInitialSplit(splitContainer, EventArgs.Empty);
            void SetInitialSplit(object? sender, EventArgs e)
            {
                if (splitContainer.Width < 480)
                    return;
                splitContainer.SizeChanged -= SetInitialSplit;
                splitContainer.SplitterDistance = Math.Clamp(splitContainer.Width / 3, 220, 340);
            }
        }

        private void BuildMaterialsTabUI(TabPage tab)
        {
            // Create toolbar panel
            var toolbarPanel = new Panel { Dock = DockStyle.Top, Height = 30 };

            var exportMaterialsBtn = new Button { Text = "Export Materials", Location = new Point(5, 3), AutoSize = true };
            exportMaterialsBtn.Click += CollisionExportMaterials_Click;

            var searchLabel = new Label { Text = "Search:", Location = new Point(130, 7), AutoSize = true };
            _collisionMaterialSearchTextBox = new TextBox { Location = new Point(180, 4), Width = 200 };
            _collisionMaterialSearchTextBox.TextChanged += CollisionMaterialSearchTextBox_TextChanged;

            toolbarPanel.Controls.AddRange(new Control[] { exportMaterialsBtn, searchLabel, _collisionMaterialSearchTextBox });

            // Create status label
            _collisionMaterialStatusLabel = new Label { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft, BorderStyle = BorderStyle.Fixed3D };

            // Materials list view
            _collisionMaterialsListView = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true
            };
            _collisionMaterialsListView.Columns.Add("Material Name", 250);
            _collisionMaterialsListView.Columns.Add("Surface Type", 150);
            _collisionMaterialsListView.Columns.Add("Content Flags", 200);
            _collisionMaterialsListView.Columns.Add("Surface Flags (Hex)", 120);
            _collisionMaterialsListView.Columns.Add("Content Flags (Hex)", 120);
            _collisionMaterialsListView.Columns.Add("Offset", 80);

            // Add controls
            tab.Controls.Add(_collisionMaterialsListView);
            tab.Controls.Add(_collisionMaterialStatusLabel);
            tab.Controls.Add(toolbarPanel);
        }

        private void BuildSummaryTabUI(TabPage tab)
        {
            var summaryTextBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 10f),
                BackColor = SystemColors.Window
            };

            summaryTextBox.Text = BuildCollisionSummary();
            tab.Enter += (_, _) => summaryTextBox.Text = BuildCollisionSummary();
            tab.Controls.Add(summaryTextBox);
        }

        private string BuildCollisionSummary()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("=== Collision Map Summary ===");
            sb.AppendLine();

            if (_mapEntsData != null)
            {
                sb.AppendLine("--- Map Entities ---");
                sb.AppendLine($"  Total Entities: {_mapEntsData.Entities.Count:N0}");
                sb.AppendLine($"  Data Size: {_mapEntsData.DataSize:N0} bytes");
                sb.AppendLine($"  Data Offset: 0x{_mapEntsData.DataStartOffset:X}");
                sb.AppendLine();

                // Entity type breakdown
                var entityGroups = _mapEntsData.Entities.GroupBy(e => e.ClassName).OrderByDescending(g => g.Count()).ToList();
                sb.AppendLine("  Entity Types:");
                foreach (var group in entityGroups.Take(20))
                {
                    sb.AppendLine($"    {group.Key}: {group.Count()}");
                }
                if (entityGroups.Count > 20)
                    sb.AppendLine($"    ... and {entityGroups.Count - 20} more types");
                sb.AppendLine();
            }

            if (_clipMapAsset?.Materials != null && _clipMapAsset.Materials.Count > 0)
            {
                sb.AppendLine("--- Collision Materials ---");
                sb.AppendLine($"  Total Materials: {_clipMapAsset.Materials.Count:N0}");
                sb.AppendLine();

                // Surface type breakdown
                var surfaceGroups = _clipMapAsset.Materials
                    .GroupBy(m => m.SurfaceFlagsDescription.Split('|')[0].Trim())
                    .OrderByDescending(g => g.Count())
                    .ToList();
                sb.AppendLine("  Surface Types:");
                foreach (var group in surfaceGroups.Take(15))
                {
                    sb.AppendLine($"    {group.Key}: {group.Count()}");
                }
                sb.AppendLine();

                // Content flags breakdown
                var contentGroups = _clipMapAsset.Materials
                    .Where(m => m.ContentFlags != 0)
                    .GroupBy(m => m.ContentFlagsDescription)
                    .OrderByDescending(g => g.Count())
                    .ToList();
                if (contentGroups.Count > 0)
                {
                    sb.AppendLine("  Content Flag Combinations:");
                    foreach (var group in contentGroups.Take(10))
                    {
                        sb.AppendLine($"    {group.Key}: {group.Count()}");
                    }
                }
            }

            return sb.ToString();
        }

        private void PopulateCollisionMaterialsList(string searchFilter = null)
        {
            if (_collisionMaterialsListView == null || _clipMapAsset?.Materials == null) return;

            _collisionMaterialsListView.BeginUpdate();
            _collisionMaterialsListView.Items.Clear();

            IEnumerable<ClipMapMaterial> materials = _clipMapAsset.Materials;

            // Apply search filter if provided
            if (!string.IsNullOrWhiteSpace(searchFilter))
            {
                string filter = searchFilter.ToLowerInvariant();
                materials = materials.Where(m =>
                    m.Name.ToLowerInvariant().Contains(filter) ||
                    m.SurfaceFlagsDescription.ToLowerInvariant().Contains(filter) ||
                    m.ContentFlagsDescription.ToLowerInvariant().Contains(filter));
            }

            foreach (var material in materials)
            {
                var item = new ListViewItem(material.Name);
                item.SubItems.Add(material.SurfaceFlagsDescription);
                item.SubItems.Add(material.ContentFlagsDescription);
                item.SubItems.Add($"0x{material.SurfaceFlags:X8}");
                item.SubItems.Add($"0x{material.ContentFlags:X8}");
                item.SubItems.Add($"0x{material.Offset:X}");
                item.Tag = material;

                // Color code by content flags
                if ((material.ContentFlags & 0x1) != 0) // SOLID
                    item.BackColor = Color.FromArgb(255, 240, 240);
                else if ((material.ContentFlags & (material.IsVerified ? 0x20U : 0x4U)) != 0)
                    item.BackColor = Color.FromArgb(230, 240, 255);
                else if (!material.IsVerified && (material.ContentFlags & 0x400) != 0) // LADDER
                    item.BackColor = Color.FromArgb(255, 255, 220);

                _collisionMaterialsListView.Items.Add(item);
            }

            _collisionMaterialsListView.EndUpdate();
            UpdateCollisionMaterialStatus();
        }

        private void CollisionMaterialSearchTextBox_TextChanged(object sender, EventArgs e)
        {
            PopulateCollisionMaterialsList(_collisionMaterialSearchTextBox?.Text);
        }

        private void CollisionExportMaterials_Click(object sender, EventArgs e)
        {
            if (_clipMapAsset?.Materials == null || _clipMapAsset.Materials.Count == 0) return;

            using var dialog = new SaveFileDialog
            {
                Filter = "CSV Files (*.csv)|*.csv|Text Files (*.txt)|*.txt|All Files (*.*)|*.*",
                DefaultExt = "csv",
                FileName = "collision_materials"
            };

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                try
                {
                    using var writer = new StreamWriter(dialog.FileName);
                    writer.WriteLine("Name,Surface Type,Content Flags,Surface Flags (Hex),Content Flags (Hex),Offset");
                    foreach (var material in _clipMapAsset.Materials)
                    {
                        // Escape commas in descriptions
                        string surfDesc = material.SurfaceFlagsDescription.Replace(",", ";");
                        string contDesc = material.ContentFlagsDescription.Replace(",", ";");
                        writer.WriteLine($"\"{material.Name}\",\"{surfDesc}\",\"{contDesc}\",0x{material.SurfaceFlags:X8},0x{material.ContentFlags:X8},0x{material.Offset:X}");
                    }
                    MessageBox.Show($"Exported {_clipMapAsset.Materials.Count} materials.", "Export Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Export failed: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void UpdateCollisionMaterialStatus()
        {
            if (_collisionMaterialStatusLabel == null || _clipMapAsset?.Materials == null) return;

            int displayedCount = _collisionMaterialsListView?.Items.Count ?? 0;
            int totalCount = _clipMapAsset.Materials.Count;
            int solidCount = _clipMapAsset.Materials.Count(m => (m.ContentFlags & 0x1) != 0);

            _collisionMaterialStatusLabel.Text = $"Total: {totalCount} materials | Showing: {displayedCount} | Solid: {solidCount}";
        }

        private void PopulateCollisionEntityTree(string searchFilter = null)
        {
            if (_collisionEntityTreeView == null || _mapEntsData == null) return;

            MapEntity? selectedEntity = _collisionEntityTreeView.SelectedNode?.Tag as MapEntity;
            _collisionEntityTreeView.BeginUpdate();
            _collisionEntityTreeView.Nodes.Clear();

            IEnumerable<MapEntity> entities = _mapEntsData.Entities;

            if (!string.IsNullOrWhiteSpace(searchFilter))
            {
                string filter = searchFilter.Trim();
                entities = entities.Where(e =>
                    e.ClassName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    e.Properties.Any(p => p.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        p.Value.Contains(filter, StringComparison.OrdinalIgnoreCase)));
            }

            TreeNode? firstMatch = null;
            TreeNode? selectedMatch = null;
            int displayedCount = 0;
            foreach (var group in entities.GroupBy(e => e.ClassName).OrderBy(g => g.Key))
            {
                var groupNode = new TreeNode($"{group.Key} ({group.Count():N0})");

                foreach (var entity in group)
                {
                    var entityNode = new TreeNode(entity.DisplayName)
                    {
                        Tag = entity,
                        ToolTipText = $"Offset: 0x{entity.SourceOffset:X}"
                    };
                    groupNode.Nodes.Add(entityNode);
                    firstMatch ??= entityNode;
                    if (ReferenceEquals(entity, selectedEntity))
                        selectedMatch = entityNode;
                    displayedCount++;
                }

                _collisionEntityTreeView.Nodes.Add(groupNode);
            }

            var selection = selectedMatch ?? firstMatch;
            _collisionEntityTreeView.SelectedNode = selection;
            if (selection?.Parent is { } selectedClass && selectedMatch == null)
            {
                selectedClass.Expand();
                _collisionEntityTreeView.TopNode = selectedClass;
            }
            else
            {
                selection?.EnsureVisible();
            }
            if (selection == null)
                ShowCollisionEntity(null);
            _collisionEntityTreeView.EndUpdate();

            int totalCount = _mapEntsData.Entities.Count;
            int classCount = _collisionEntityTreeView.Nodes.Count;
            string count = displayedCount == totalCount ? $"{totalCount:N0} entities" : $"{displayedCount:N0} of {totalCount:N0} entities";
            _collisionStatusLabel.Text = $"{count}  •  {classCount:N0} {(classCount == 1 ? "class" : "classes")}";
        }

        private void CollisionEntityTreeView_AfterSelect(object sender, TreeViewEventArgs e)
        {
            ShowCollisionEntity(e.Node);
        }

        private void ShowCollisionEntity(TreeNode? node)
        {
            _collisionPropertyGrid.Rows.Clear();
            var entity = node?.Tag as MapEntity;
            _collisionEditEntityButton.Enabled = entity != null;
            if (_collisionShowOnMapButton != null)
                _collisionShowOnMapButton.Enabled = entity != null && _getCollisionEntityMapAction?.Invoke(entity, true) != null;
            _collisionEntityTitle.Text = entity?.DisplayName ?? node?.Text ?? "No matching entities";
            _collisionEntityOffset.Text = entity != null ? $"Zone offset 0x{entity.SourceOffset:X}" :
                node != null ? "Select an entity in this class." : string.Empty;
            if (entity == null)
                return;

            foreach (var prop in entity.Properties.OrderBy(p => p.Key))
                _collisionPropertyGrid.Rows.Add(prop.Key, prop.Value);
            _collisionPropertyGrid.ClearSelection();
        }

        private void CollisionEntityTreeView_NodeMouseDoubleClick(object? sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Button == MouseButtons.Left && e.Node?.Tag is MapEntity entity)
            {
                var locate = _getCollisionEntityMapAction?.Invoke(entity, true);
                if (locate != null)
                    locate();
                else
                    ShowMapEntityEditor(entity);
            }
        }

        private void ShowMapEntityEditor(MapEntity entity)
        {
            using var form = new Form
            {
                Text = $"Edit Entity: {entity.ClassName}",
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = true,
                FormBorderStyle = FormBorderStyle.Sizable,
                ClientSize = new Size(600, 500),
                MinimumSize = new Size(400, 300)
            };

            // Info label
            var infoLabel = new Label
            {
                Text = $"Entity: {entity.ClassName}  |  Offset: 0x{entity.SourceOffset:X}",
                Dock = DockStyle.Top,
                Height = 25,
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.FromArgb(240, 240, 240),
                Padding = new Padding(5, 0, 0, 0)
            };

            // Property grid using DataGridView for editing
            var dataGridView = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = true,
                AllowUserToDeleteRows = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
                EditMode = DataGridViewEditMode.EditOnEnter
            };

            // Add columns
            dataGridView.Columns.Add(new DataGridViewTextBoxColumn { Name = "Key", HeaderText = "Property", FillWeight = 40 });
            dataGridView.Columns.Add(new DataGridViewTextBoxColumn { Name = "Value", HeaderText = "Value", FillWeight = 60 });

            // Populate with entity properties
            foreach (var prop in entity.Properties.OrderBy(p => p.Key))
            {
                int rowIndex = dataGridView.Rows.Add(prop.Key, prop.Value);
                // Make classname key read-only (but value editable)
                if (prop.Key.Equals("classname", StringComparison.OrdinalIgnoreCase))
                {
                    dataGridView.Rows[rowIndex].Cells["Key"].ReadOnly = true;
                    dataGridView.Rows[rowIndex].Cells["Key"].Style.BackColor = Color.FromArgb(230, 230, 250);
                }
            }

            // Button panel
            var buttonPanel = new Panel { Dock = DockStyle.Bottom, Height = 40 };

            var saveButton = new Button
            {
                Text = "Save Changes",
                DialogResult = DialogResult.OK,
                Location = new Point(10, 8),
                Size = new Size(100, 25)
            };

            var cancelButton = new Button
            {
                Text = "Cancel",
                DialogResult = DialogResult.Cancel,
                Location = new Point(120, 8),
                Size = new Size(80, 25)
            };

            var addPropertyBtn = new Button
            {
                Text = "Add Property",
                Location = new Point(210, 8),
                Size = new Size(100, 25)
            };
            addPropertyBtn.Click += (s, e) =>
            {
                dataGridView.Rows.Add("new_key", "value");
                dataGridView.CurrentCell = dataGridView.Rows[dataGridView.Rows.Count - 2].Cells[0];
                dataGridView.BeginEdit(true);
            };

            var helpLabel = new Label
            {
                Text = "Tip: Edit origin (x y z) to move, angles (pitch yaw roll) to rotate",
                AutoSize = true,
                Location = new Point(320, 12),
                ForeColor = Color.Gray
            };

            buttonPanel.Controls.AddRange(new Control[] { saveButton, cancelButton, addPropertyBtn, helpLabel });

            form.Controls.Add(dataGridView);
            form.Controls.Add(buttonPanel);
            form.Controls.Add(infoLabel);
            form.AcceptButton = saveButton;
            form.CancelButton = cancelButton;

            if (form.ShowDialog() == DialogResult.OK)
            {
                // Collect updated properties
                var newProperties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (DataGridViewRow row in dataGridView.Rows)
                {
                    if (row.IsNewRow) continue;
                    var key = row.Cells["Key"].Value?.ToString()?.Trim();
                    var value = row.Cells["Value"].Value?.ToString() ?? "";
                    if (!string.IsNullOrEmpty(key))
                    {
                        newProperties[key] = value;
                    }
                }

                // Check if anything changed
                bool hasChanges = entity.Properties.Count != newProperties.Count;
                if (!hasChanges)
                {
                    foreach (var kvp in entity.Properties)
                    {
                        if (!newProperties.TryGetValue(kvp.Key, out var newVal) || newVal != kvp.Value)
                        {
                            hasChanges = true;
                            break;
                        }
                    }
                }

                if (hasChanges)
                {
                    // Update entity properties
                    entity.Properties.Clear();
                    foreach (var kvp in newProperties)
                    {
                        entity.Properties[kvp.Key] = kvp.Value;
                    }

                    // Update the property list view
                    ShowCollisionEntity(_collisionEntityTreeView.SelectedNode);

                    // Update the tree node display name
                    if (_collisionEntityTreeView?.SelectedNode != null)
                    {
                        _collisionEntityTreeView.SelectedNode.Text = entity.DisplayName;
                    }

                    MessageBox.Show("Entity properties updated. Use Export → Entity file to keep your changes.",
                        "Entity Modified", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private void CollisionSearchTextBox_TextChanged(object sender, EventArgs e)
        {
            PopulateCollisionEntityTree(_collisionSearchTextBox?.Text);
        }

        private void CollisionExportEntities_Click(object sender, EventArgs e)
        {
            if (_mapEntsData == null) return;

            using var dialog = new SaveFileDialog
            {
                Filter = "Entity Files (*.ent)|*.ent|Text Files (*.txt)|*.txt|All Files (*.*)|*.*",
                DefaultExt = "ent",
                FileName = "mapents"
            };

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                try
                {
                    using var writer = new StreamWriter(dialog.FileName);
                    _mapEntsData.WriteEntities(writer);
                    MessageBox.Show($"Exported {_mapEntsData.Entities.Count} entities.", "Export Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Export failed: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void CollisionExportRaw_Click(object sender, EventArgs e)
        {
            if (_mapEntsData == null) return;

            using var dialog = new SaveFileDialog
            {
                Filter = "Text Files (*.txt)|*.txt|All Files (*.*)|*.*",
                DefaultExt = "txt",
                FileName = "mapents_raw"
            };

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                try
                {
                    File.WriteAllText(dialog.FileName, _mapEntsData.RawText);
                    MessageBox.Show("Raw map ents exported successfully.", "Export Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Export failed: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void listView_MouseDownCopy(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                var lv = (ListView)sender;
                ListViewHitTestInfo hit = lv.HitTest(e.Location);
                if (hit.Item != null)
                {
                    _rightClickedItemText = hit.SubItem.Text;
                }
                else
                {
                    _rightClickedItemText = string.Empty;
                }
            }
        }

        private void treeView_MouseDownCopy(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                var tv = (TreeView)sender;
                TreeNode node = tv.GetNodeAt(e.X, e.Y);
                if (node != null)
                {
                    tv.SelectedNode = node;
                    _rightClickedItemText = node.Text;
                }
                else
                {
                    _rightClickedItemText = string.Empty;
                }
            }
        }

        private void dataGrid_MouseDownCopy(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                var dgv = (DataGridView)sender;
                // Get row/column of the clicked cell
                DataGridView.HitTestInfo hit = dgv.HitTest(e.X, e.Y);

                if (hit.RowIndex >= 0 && hit.ColumnIndex >= 0)
                {
                    // Optionally select the clicked row/cell
                    dgv.ClearSelection();
                    dgv.Rows[hit.RowIndex].Selected = true;
                    dgv.CurrentCell = dgv[hit.ColumnIndex, hit.RowIndex];

                    // Store the cell's value in our right-clicked text
                    object cellValue = dgv[hit.ColumnIndex, hit.RowIndex].Value;
                    _rightClickedItemText = cellValue?.ToString() ?? string.Empty;
                }
                else
                {
                    // Right-clicked outside a valid cell
                    _rightClickedItemText = string.Empty;
                }
            }
        }

        private bool ConfirmPendingMapEdits()
        {
            if (!HasPendingMapEdits)
                return true;
            var choice = MessageBox.Show("Save map edits before closing this file?", "Unsaved Map Edits",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (choice == DialogResult.Cancel)
                return false;
            if (choice == DialogResult.Yes)
                saveFastFileToolStripMenuItem_Click(this, EventArgs.Empty);
            else
                ClearPendingMapEdits();
            return !HasPendingMapEdits;
        }

        private void SaveCloseFastFileAndCleanUp(bool deleteZoneFile = false)
        {
            if (IsWaWPs3Open)
            {
                if (!ConfirmWaWSave())
                    return;
                if (deleteZoneFile)
                    DeleteWorkingZone(_openedFastFile);
                _openedFastFile = null;
                ResetAllViews();
                return;
            }
            if (!ConfirmPendingMapEdits())
                return;
            try
            {
                if (_openedFastFile != null && (_openedFastFile.IsFromZoneFile || File.Exists(_openedFastFile.FfFilePath)))
                {
                    // Store the path before we null it out
                    string savedPath = _openedFastFile.FfFilePath;

                    // If no changes were made, just close without saving
                    System.Diagnostics.Debug.WriteLine($"[DEBUG] SaveCloseFastFileAndCleanUp: _hasUnsavedChanges = {_hasUnsavedChanges}");
                    if (!_hasUnsavedChanges)
                    {
                        System.Diagnostics.Debug.WriteLine("[DEBUG] No unsaved changes, closing without saving");
                        if (deleteZoneFile && !_openedFastFile.IsFromZoneFile)
                        {
                            try { File.Delete(_openedFastFile.ZoneFilePath); }
                            catch { }
                        }
                        ResetAllViews();
                        _openedFastFile = null;
                        return;
                    }

                    bool useInPlacePatching = false;
                    bool proceedWithSave = true;

                    // Determine save strategy based on unsupported assets and changes
                    if (_hasUnsupportedAssets)
                    {
                        if (CanPatchLocalizeInPlace())
                        {
                            // Safe to patch in place - preserves unsupported assets
                            useInPlacePatching = true;
                        }
                        else
                        {
                            // Need full rebuild but will lose unsupported assets - warn user
                            var unsupportedTypes = ZoneFileBuilder.GetUnsupportedAssetInfo(
                                _openedFastFile.OpenedFastFileZone, _openedFastFile);
                            var typeList = string.Join(", ", unsupportedTypes.Distinct().Take(5));
                            if (unsupportedTypes.Count > 5) typeList += ", ...";

                            var result = MessageBox.Show(
                                $"This zone contains unsupported asset types ({typeList}).\n\n" +
                                $"Your changes require a full zone rebuild, which will REMOVE these unsupported assets.\n\n" +
                                $"Do you want to continue saving?",
                                "Warning: Unsupported Assets Will Be Lost",
                                MessageBoxButtons.YesNo,
                                MessageBoxIcon.Warning);

                            proceedWithSave = (result == DialogResult.Yes);
                        }
                    }

                    if (!proceedWithSave)
                        return;

                    // Apply changes to zone file
                    bool saveSuccess;
                    if (useInPlacePatching)
                    {
                        // Patch localize entries in place (preserves unsupported assets)
                        saveSuccess = PatchLocalizeEntriesInPlace();
                    }
                    else
                    {
                        // Full zone rebuild
                        saveSuccess = RebuildZoneWithCurrentData();
                    }

                    if (!saveSuccess)
                    {
                        MessageBox.Show("Failed to save zone file changes; FastFile was not saved.", "Save Error",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    // Recompress zone -> ff
                    FastFileSave.Save(_openedFastFile.ZoneFilePath, _openedFastFile.FfFilePath, _openedFastFile);

                    // Clear the dirty flag after successful save
                    _hasUnsavedChanges = false;
                    ResetAllViews();

                    if (deleteZoneFile && !_openedFastFile.IsFromZoneFile)
                    {
                        try { File.Delete(_openedFastFile.ZoneFilePath); }
                        catch { }
                    }

                    _openedFastFile = null;
                    string patchNote = useInPlacePatching ? " (in-place patch)" : "";
                    MessageBox.Show($"Fast File Saved & Closed{patchNote}.\n\nSaved to:\n{savedPath}", "Close Complete",
                                    MessageBoxButtons.OK,
                                    MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to close fastfile: {ex.Message}",
                                "Close Error",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Error);
            }
        }

        private bool RebuildZoneWithCurrentData()
        {
            if (_openedFastFile == null)
                return false;
            if (HasPendingMapEdits)
                throw new InvalidOperationException("The zone rebuild cannot preserve pending entity moves. Export the entity file before rebuilding.");

            // Allow rebuilding with just localize entries (raw files can be empty)
            var rawFiles = _rawFileNodes ?? new List<RawFileNode>();
            var localizeEntries = _localizedEntries ?? new List<LocalizedEntry>();

            // Need at least some content to rebuild
            if (rawFiles.Count == 0 && localizeEntries.Count == 0)
                return false;

            // Debug: log what we're about to build
            System.Diagnostics.Debug.WriteLine($"[RebuildZone] Building with {rawFiles.Count} rawfiles, {localizeEntries.Count} localize entries");
            foreach (var le in localizeEntries.Take(5))
            {
                System.Diagnostics.Debug.WriteLine($"[RebuildZone]   Entry: {le.Key}, TextLen={le.TextBytes?.Length ?? -1}, Text='{le.LocalizedText?.Substring(0, Math.Min(30, le.LocalizedText?.Length ?? 0))}'");
            }

            var newZoneData = ZoneFileBuilder.BuildFreshZone(
                rawFiles,
                localizeEntries,
                _openedFastFile,
                Path.GetFileNameWithoutExtension(_openedFastFile.FastFileName));

            if (newZoneData == null)
                return false;

            // Update the in-memory zone data so subsequent save logic uses the new data
            _openedFastFile.OpenedFastFileZone.Data = newZoneData;
            File.WriteAllBytes(_openedFastFile.ZoneFilePath, newZoneData);
            return true;
        }

        /// <summary>
        /// Checks if all localize edits can be patched in place (no size increases, no new entries).
        /// </summary>
        private bool CanPatchLocalizeInPlace()
        {
            if (_localizedEntries == null || _openedFastFile?.OpenedFastFileZone?.Data == null)
            {
                System.Diagnostics.Debug.WriteLine($"[CanPatch] null check failed: entries={_localizedEntries != null}, zoneData={_openedFastFile?.OpenedFastFileZone?.Data != null}");
                return false;
            }

            // If new entries were added, can't patch in place
            if (_localizedEntries.Count > _originalLocalizeCount)
            {
                System.Diagnostics.Debug.WriteLine($"[CanPatch] new entries added: current={_localizedEntries.Count}, original={_originalLocalizeCount}");
                return false;
            }

            // Check each entry - if any has increased in size, can't patch
            foreach (var entry in _localizedEntries)
            {
                if (entry.IsReadOnlyText)
                    continue;

                // New entries (StartOfFileHeader == 0) can't be patched
                if (entry.StartOfFileHeader == 0)
                {
                    System.Diagnostics.Debug.WriteLine($"[CanPatch] entry has StartOfFileHeader=0: {entry.Key}");
                    return false;
                }

                // For Case B entries (empty text), there's no text field - nothing to check
                int textLen = entry.TextBytes?.Length ?? 0;
                if (textLen == 0)
                    continue; // Case B entries don't need size check - key stays in place

                // For Case A entries: check if new text + null fits before the key
                // Available space for text = KeyStartOffset - (StartOfFileHeader + 8)
                int textAreaSize = entry.KeyStartOffset - entry.StartOfFileHeader - 8;
                int newTextSize = textLen + 1; // text + null terminator

                if (newTextSize > textAreaSize)
                {
                    System.Diagnostics.Debug.WriteLine($"[CanPatch] text too large: {entry.Key}, available={textAreaSize}, new={newTextSize}");
                    return false;
                }
            }

            System.Diagnostics.Debug.WriteLine($"[CanPatch] all checks passed, returning true");
            return true;
        }

        /// <summary>
        /// Patches localize entries in place within the existing zone data.
        /// Only works when new data fits within original space.
        /// </summary>
        private bool PatchLocalizeEntriesInPlace()
        {
            if (_openedFastFile?.OpenedFastFileZone?.Data == null || _localizedEntries == null)
                return false;

            byte[] zoneData = _openedFastFile.OpenedFastFileZone.Data;

            foreach (var entry in _localizedEntries)
            {
                if (entry.StartOfFileHeader == 0 || entry.IsReadOnlyText)
                    continue;

                int textStart = entry.StartOfFileHeader + 8; // After the FF marker
                byte[] textBytes = entry.TextBytes ?? Array.Empty<byte>();

                // Case B (empty text): Key stays at its original position, nothing to patch
                if (textBytes.Length == 0)
                    continue;

                // Case A (has text): Write new text, pad with nulls until key position
                // The key stays at its original position (KeyStartOffset) - we don't touch it
                int pos = textStart;

                // Write new text bytes
                for (int i = 0; i < textBytes.Length && pos < zoneData.Length; i++, pos++)
                    zoneData[pos] = textBytes[i];

                // Pad with spaces from end of new text up to where the key starts (minus 1 for null terminator)
                // Using spaces (0x20) instead of nulls to avoid parser issues
                while (pos < entry.KeyStartOffset - 1 && pos < zoneData.Length)
                    zoneData[pos++] = 0x20; // Space character

                // Write text null terminator right before the key
                if (pos < zoneData.Length)
                    zoneData[pos++] = 0x00;

                // Key remains untouched at its original position
            }

            // Write the patched zone data back to file
            File.WriteAllBytes(_openedFastFile.ZoneFilePath, zoneData);
            return true;
        }

        /// <summary>
        /// Determines if a full zone rebuild is needed (vs in-place patching).
        /// </summary>
        private bool NeedsFullRebuild()
        {
            // If no unsupported assets, always safe to rebuild
            if (!_hasUnsupportedAssets)
                return true; // Use rebuild (it's safe)

            // If can patch in place, don't need rebuild
            if (CanPatchLocalizeInPlace())
                return false;

            // Need rebuild but have unsupported assets - caller should warn
            return true;
        }

        /// <summary>
        /// Opens a Form to search for text throughout all of the raw files
        /// </summary>
        private void searchRawFileTxtMenuItem_Click(object sender, EventArgs e)
        {
            if (_rawFileNodes?.Count > 0)
                new RawFileSearcherForm(_rawFileNodes).Show();
            else
                MessageBox.Show("No raw files found to search through.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private void exportLocalizeToTxtMenuItem_Click(object sender, EventArgs e)
        {
            if (_localizedEntries == null || _localizedEntries.Count == 0)
            {
                MessageBox.Show("No localize entries are loaded.", "Export Localize", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string defaultName = _openedFastFile != null
                ? $"{Path.GetFileNameWithoutExtension(_openedFastFile.FastFileName)}_localize.txt"
                : "localize.txt";

            using SaveFileDialog dialog = new SaveFileDialog
            {
                Filter = "Text Files (*.txt)|*.txt|All Files (*.*)|*.*",
                FileName = defaultName
            };

            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            var lines = new List<string>
            {
                "# Format: key<TAB>text (one entry per line)",
                "# Escape sequences: \\t = tab, \\n = newline, \\r = carriage return, \\\\ = backslash"
            };

            int unresolved = 0;
            foreach (var entry in _localizedEntries)
            {
                if (entry.HasUnresolvedText)
                {
                    unresolved++;
                    continue;
                }
                string key = EscapeLocalizeValue(entry.Key ?? string.Empty);
                string text = EscapeLocalizeValue(entry.LocalizedText ?? string.Empty);
                lines.Add($"{key}\t{text}");
            }

            File.WriteAllLines(dialog.FileName, lines, Encoding.UTF8);
            string status = $"Exported {_localizedEntries.Count - unresolved} entries to:\n{dialog.FileName}";
            if (unresolved > 0)
                status += $"\n\nSkipped {unresolved} entries with unresolved shared text.";
            MessageBox.Show(status, "Export Localize", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void importLocalizeFromTxtMenuItem_Click(object sender, EventArgs e)
        {
            if (_processResult == null)
            {
                MessageBox.Show("No FastFile is currently loaded.", "Import Localize", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            using OpenFileDialog dialog = new OpenFileDialog
            {
                Filter = "Text Files (*.txt)|*.txt|All Files (*.*)|*.*"
            };

            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            if (_localizedEntries == null)
                _localizedEntries = new List<LocalizedEntry>();

            var lines = File.ReadAllLines(dialog.FileName, Encoding.UTF8);
            var existingKeys = new HashSet<string>(
                _localizedEntries.Where(e => !string.IsNullOrWhiteSpace(e.Key)).Select(e => e.Key),
                StringComparer.OrdinalIgnoreCase);

            // First pass: count how many new entries would be added
            int wouldAdd = 0;
            foreach (var rawLine in lines)
            {
                if (string.IsNullOrWhiteSpace(rawLine)) continue;
                var trimmed = rawLine.TrimStart();
                if (trimmed.StartsWith("#")) continue;
                var parts = rawLine.Split('\t', 2);
                if (parts.Length < 2) continue;
                string key = UnescapeLocalizeValue(parts[0].Trim());
                if (string.IsNullOrWhiteSpace(key)) continue;
                if (!existingKeys.Contains(key)) wouldAdd++;
            }

            // Warn if adding new entries to a zone with unsupported assets
            if (wouldAdd > 0 && _hasUnsupportedAssets && !IsWaWPs3Open)
            {
                var unsupportedTypes = ZoneFileBuilder.GetUnsupportedAssetInfo(
                    _openedFastFile.OpenedFastFileZone, _openedFastFile);
                var typeList = string.Join(", ", unsupportedTypes.Distinct().Take(5));
                if (unsupportedTypes.Count > 5) typeList += ", ...";

                var result = MessageBox.Show(
                    $"This import would add {wouldAdd} new localize entries.\n\n" +
                    $"WARNING: This zone contains unsupported asset types ({typeList}).\n" +
                    $"Saving after this import will require a zone rebuild, which will REMOVE these unsupported assets.\n\n" +
                    $"Do you want to continue?",
                    "Warning: Unsupported Assets",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);

                if (result != DialogResult.Yes)
                    return;
            }

            var map = _localizedEntries
                .Where(e => !string.IsNullOrWhiteSpace(e.Key))
                .ToDictionary(e => e.Key, StringComparer.OrdinalIgnoreCase);

            int updated = 0, added = 0, skipped = 0, readOnly = 0;

            foreach (var rawLine in lines)
            {
                if (string.IsNullOrWhiteSpace(rawLine))
                    continue;

                var trimmed = rawLine.TrimStart();
                if (trimmed.StartsWith("#"))
                    continue;

                var parts = rawLine.Split('\t', 2);
                if (parts.Length < 2)
                {
                    skipped++;
                    continue;
                }

                string key = UnescapeLocalizeValue(parts[0].Trim());
                string text = UnescapeLocalizeValue(parts[1]);

                if (string.IsNullOrWhiteSpace(key))
                {
                    skipped++;
                    continue;
                }

                if (map.TryGetValue(key, out var existing))
                {
                    if (existing.IsReadOnlyText)
                    {
                        if (!string.Equals(existing.LocalizedText, text, StringComparison.Ordinal))
                            readOnly++;
                        continue;
                    }
                    if (string.Equals(existing.LocalizedText, text, StringComparison.Ordinal))
                        continue;
                    if (IsWaWPs3Open)
                    {
                        if (WaWLocalizeEditError(existing, text) != null)
                        {
                            skipped++;
                            continue;
                        }
                        _pendingWaWLocalize.Add(existing);
                    }
                    existing.LocalizedText = text;
                    updated++;
                }
                else
                {
                    if (IsWaWPs3Open)
                    {
                        skipped++;
                        continue;
                    }
                    var newEntry = new LocalizedEntry
                    {
                        Key = key,
                        LocalizedText = text,
                        StartOfFileHeader = 0,
                        EndOfFileHeader = 0,
                        StartOfFileData = 0,
                        EndOfFileData = 0
                    };
                    _localizedEntries.Add(newEntry);
                    map[key] = newEntry;
                    added++;
                }
            }

            _processResult.LocalizedEntries = _localizedEntries;
            PopulateLocalizeAssets();
            localizeToolsMenuItem.Enabled = _localizedEntries.Count > 0;

            // Mark as modified if any entries were changed
            if (updated > 0 || added > 0)
            {
                _hasUnsavedChanges = true;
                _localizeNeedsRebuild = !IsWaWPs3Open;
                UpdateWaWSaveState();
            }

            string status = $"Import complete.\nUpdated: {updated}\nAdded: {added}\nSkipped: {skipped}";
            if (readOnly > 0)
                status += $"\nShared strings kept read-only: {readOnly}";
            if (IsWaWPs3Open && skipped > 0)
                status += "\nWaW PS3 imports update existing strings that fit their text allocation.";
            MessageBox.Show(status, "Import Localize", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void localizeListView_DoubleClick(object sender, EventArgs e)
        {
            if (_localizedEntries == null || _localizedEntries.Count == 0)
                return;
            if (localizeListView.SelectedItems.Count == 0)
                return;

            int index = localizeListView.SelectedItems[0].Index;
            if (index < 0 || index >= _localizedEntries.Count)
                return;

            var entry = _localizedEntries[index];
            string currentKey = entry.Key ?? "(no key)";
            string? newText = PromptForLocalizeEdit(currentKey, entry.DisplayText, entry.IsReadOnlyText);
            if (newText == null)
                return;
            if (string.Equals(entry.LocalizedText, newText, StringComparison.Ordinal))
                return;
            if (IsWaWPs3Open)
            {
                if (WaWLocalizeEditError(entry, newText) is { } error)
                {
                    MessageBox.Show(this, error, "Localize Edit", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                _pendingWaWLocalize.Add(entry);
            }

            entry.LocalizedText = newText;
            UpdateLocalizeListViewRow(index, entry);
            _processResult.LocalizedEntries = _localizedEntries;
            localizeToolsMenuItem.Enabled = _localizedEntries.Count > 0;
            _hasUnsavedChanges = true; // Mark as modified
            UpdateWaWSaveState();
            System.Diagnostics.Debug.WriteLine($"[DEBUG] Localize entry modified: {entry.Key}");
            System.Diagnostics.Debug.WriteLine($"[DEBUG]   NewText='{newText}'");
            System.Diagnostics.Debug.WriteLine($"[DEBUG]   TextBytes.Length={entry.TextBytes?.Length ?? -1}");
            System.Diagnostics.Debug.WriteLine($"[DEBUG]   LocalizedText='{entry.LocalizedText}'");
        }

        private static string? PromptForLocalizeEdit(string key, string currentText, bool readOnly)
        {
            int originalLength = currentText?.Length ?? 0;

            using var form = new Form
            {
                Text = readOnly ? $"View Localize: {key}" : $"Edit Localize: {key}",
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                ClientSize = new Size(640, 360)
            };

            var label = new Label
            {
                Text = $"Key: {key}",
                AutoSize = true,
                Location = new Point(10, 10)
            };

            var charCountLabel = new Label
            {
                AutoSize = true,
                Location = new Point(10, 310)
            };

            var textbox = new TextBox
            {
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                Location = new Point(10, 35),
                Size = new Size(620, 270),
                Text = currentText,
                ReadOnly = readOnly
            };

            // Update character count label
            void UpdateCharCount()
            {
                int current = textbox.Text?.Length ?? 0;
                string status = current > originalLength ? " (will rebuild zone)" :
                               current < originalLength ? " (will pad with spaces)" : "";
                charCountLabel.Text = $"Characters: {current} / Original: {originalLength}{status}";
                charCountLabel.ForeColor = current > originalLength ? Color.OrangeRed : SystemColors.ControlText;
            }

            textbox.TextChanged += (s, e) => UpdateCharCount();
            if (readOnly)
                charCountLabel.Text = "Shared string · Read-only";
            else
                UpdateCharCount();

            var cancel = new Button { Text = readOnly ? "Close" : "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(550, 320), Width = 80 };

            form.Controls.Add(label);
            form.Controls.Add(charCountLabel);
            form.Controls.Add(textbox);
            if (readOnly)
                form.AcceptButton = cancel;
            else
            {
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(455, 320), Width = 80 };
                form.Controls.Add(ok);
                form.AcceptButton = ok;
            }
            form.Controls.Add(cancel);
            form.CancelButton = cancel;

            return form.ShowDialog() == DialogResult.OK ? textbox.Text : null;
        }

        private void UpdateLocalizeListViewRow(int index, LocalizedEntry entry)
        {
            if (index < 0 || index >= localizeListView.Items.Count)
                return;

            var item = localizeListView.Items[index];
            if (item.SubItems.Count < 5)
                return;

            item.SubItems[0].Text = entry.Key ?? "-";
            item.SubItems[4].Text = entry.DisplayText;
        }

        private static string EscapeLocalizeValue(string value)
        {
            return value.Replace("\\", "\\\\")
                        .Replace("\t", "\\t")
                        .Replace("\r", "\\r")
                        .Replace("\n", "\\n");
        }

        private static string UnescapeLocalizeValue(string value)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\\' && i + 1 < value.Length)
                {
                    char next = value[++i];
                    switch (next)
                    {
                        case 't': sb.Append('\t'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case '\\': sb.Append('\\'); break;
                        default:
                            sb.Append('\\').Append(next);
                            break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// Populates the Zone Asset Pool list view from the _zoneAssetRecords.
        /// Shows ALL assets from the asset pool, with parsed data where available.
        /// </summary>
        private void LoadAssetPoolIntoListView()
        {
            // Make sure we have valid data
            if (_openedFastFile == null ||
                _openedFastFile.OpenedFastFileZone == null ||
                _zoneAssetRecords == null)
            {
                return;
            }

            // Clear existing items and columns
            assetPoolListView.Items.Clear();
            assetPoolListView.Columns.Clear();

            // Use "Details" view with full-row select
            assetPoolListView.View = View.Details;
            assetPoolListView.FullRowSelect = true;
            assetPoolListView.GridLines = true;
            assetPoolListView.ShowItemToolTips = true;

            // Get game definition for asset type names
            var gameDefinition = GameDefinitions.GameDefinitionFactory.GetDefinition(_openedFastFile);

            // Count total parsed assets
            int totalParsed = (_rawFileNodes?.Count ?? 0) + (_localizedEntries?.Count ?? 0) +
                              (_menuLists?.Count ?? 0) + (_techSets?.Count ?? 0) + (_xanims?.Count ?? 0) +
                              (_stringTables?.Count ?? 0);
            int totalAssets = _zoneAssetRecords.Count;
            var verifiedRanges = _processResult?.WaWAssetRanges ?? [];
            int verifiedEnd = _processResult?.WaWVerifiedEndOffset ?? 0;
            bool hasWaWRangeVerification = IsWaWPs3Open;

            // Columns for the list view
            assetPoolListView.Columns.Add($"Index", 60);
            assetPoolListView.Columns.Add("Asset Type", 120);
            assetPoolListView.Columns.Add("Pool Offset", 90);
            assetPoolListView.Columns.Add("Data Start", 90);
            assetPoolListView.Columns.Add(hasWaWRangeVerification ? "End Offset (Exclusive)" : "Data End", 90);
            assetPoolListView.Columns.Add("Size", 70);
            assetPoolListView.Columns.Add("Name", 250);
            assetPoolListView.Columns.Add("Status", 200);

            // Place the asset pool header info at the top
            var pool = new ListViewItem("--");
            pool.SubItems.Add("ASSET POOL");
            pool.SubItems.Add($"0x{_assetPoolStartOffset:X}");
            pool.SubItems.Add($"0x{_assetPoolEndOffset:X}");
            pool.SubItems.Add("");
            pool.SubItems.Add($"0x{(_assetPoolEndOffset - _assetPoolStartOffset):X}");
            uint declaredAssets = _openedFastFile.OpenedFastFileZone.AssetCount;
            _assetPoolSummary = !hasWaWRangeVerification
                ? $"Total: {totalAssets} assets, {totalParsed} parsed"
                : declaredAssets != totalAssets
                    ? $"Could not verify the asset table ({declaredAssets:N0} declared)"
                    : $"{verifiedRanges.Count:N0} of {totalAssets:N0} asset ranges verified";
            pool.SubItems.Add(_assetPoolSummary);
            uint declaredBlockSize = _openedFastFile.OpenedFastFileZone.BlockSizeLarge;
            int blockCursor = _processResult?.WaWVerifiedEndBlockOffset ?? 0;
            bool blockSizeDiffers = hasWaWRangeVerification && verifiedRanges.Count == declaredAssets &&
                verifiedEnd > 0 && blockCursor != declaredBlockSize;
            pool.SubItems.Add(blockSizeDiffers ? "Block 4 size differs from header" : "");
            if (blockSizeDiffers)
                pool.ToolTipText = $"Block 4 cursor: 0x{blockCursor:X}. Header size: 0x{declaredBlockSize:X}.";
            pool.Font = new System.Drawing.Font(assetPoolListView.Font, System.Drawing.FontStyle.Bold);
            assetPoolListView.Items.Add(pool);

            // Create lookup sets for quick matching against parsed data
            int rawFileIndex = 0;
            int localizeIndex = 0;
            int menuIndex = 0;
            int techSetIndex = 0;
            int xanimIndex = 0;
            int stringTableIndex = 0;
            int structDataIndex = 0;
            int weaponIndex = 0;
            int imageIndex = 0;
            int materialIndex = 0;

            // Iterate through ALL asset records from the asset pool
            for (int i = 0; i < _zoneAssetRecords.Count; i++)
            {
                var record = _zoneAssetRecords[i];

                // Get the asset type based on game
                int assetTypeValue = GetAssetTypeValue(_openedFastFile, record);
                string assetTypeName = gameDefinition.GetAssetTypeName(assetTypeValue);
                bool isRawFile = gameDefinition.IsRawFileType(assetTypeValue);
                bool isLocalize = gameDefinition.IsLocalizeType(assetTypeValue);
                bool isMenuFile = gameDefinition.IsMenuFileType(assetTypeValue);
                bool isTechSet = gameDefinition.IsTechSetType(assetTypeValue);
                bool isXAnim = gameDefinition.IsXAnimType(assetTypeValue);
                bool isStringTable = gameDefinition.IsStringTableType(assetTypeValue);
                bool isWeapon = gameDefinition.IsWeaponType(assetTypeValue);
                bool isImage = gameDefinition.IsImageType(assetTypeValue);
                bool isMaterial = gameDefinition.IsMaterialType(assetTypeValue);
                bool isStructuredData = gameDefinition.IsStructuredDataDefType(assetTypeValue);

                var lvi = new ListViewItem((i + 1).ToString());
                lvi.SubItems.Add(assetTypeName);
                lvi.SubItems.Add($"0x{record.AssetPoolRecordOffset:X}");

                // Check if this record has been parsed by matching against parsed lists
                bool isParsed = false;
                string name = "-";
                string dataStart = "-";
                string dataEnd = "-";
                string size = "-";
                // Determine appropriate status message based on asset type.
                // For Ghosts (IW6), the older games' "External reference (data in
                // another zone)" default is misleading: tracing patch_ui_mp.ff
                // showed 472/510 image-typed entries have FFFFFFFF pointer
                // placeholders, meaning the engine expects their bodies inline
                // in *this* zone — they're flat-binary GfxImage structs +
                // texture data, not external references. We just don't have a
                // parser for the IW6 image struct yet.
                string status;
                bool isSupportedType = isRawFile || isLocalize || isMenuFile || isTechSet || isXAnim || isStringTable || isWeapon || isImage || isMaterial || isStructuredData;
                bool isGhosts = _openedFastFile.IsGhostsFile;
                if (isGhosts && isImage)
                {
                    status = "Flat-binary GfxImage (IW6 image parser not implemented)";
                }
                else if (isGhosts && isSupportedType)
                {
                    status = "Flat-binary asset (IW6 content parser not implemented)";
                }
                else if (isSupportedType)
                {
                    status = "External reference (data in another zone)";
                }
                else
                {
                    status = "Not parsed (unsupported type)";
                }

                if (hasWaWRangeVerification)
                {
                    name = "Name not read";
                    status = i == verifiedRanges.Count ? "Range verification stopped here" : "Range unverified";
                    if (i == verifiedRanges.Count && verifiedEnd > 0)
                        dataStart = $"0x{verifiedEnd:X}";
                }
                else if (isRawFile && _rawFileNodes != null && rawFileIndex < _rawFileNodes.Count)
                {
                    var node = _rawFileNodes[rawFileIndex];
                    isParsed = true;
                    name = node.FileName ?? "-";
                    dataStart = $"0x{node.CodeStartPosition:X}";
                    dataEnd = $"0x{node.CodeEndPosition:X}";
                    size = $"0x{node.MaxSize:X}";
                    status = node.AdditionalData ?? "Parsed";
                    rawFileIndex++;
                }
                else if (isLocalize && _localizedEntries != null && localizeIndex < _localizedEntries.Count)
                {
                    var entry = _localizedEntries[localizeIndex];
                    isParsed = true;
                    name = entry.Key ?? "-";
                    dataStart = $"0x{entry.StartOfFileHeader:X}";
                    dataEnd = $"0x{entry.EndOfFileHeader:X}";
                    int entrySize = entry.EndOfFileHeader - entry.StartOfFileHeader;
                    size = $"0x{entrySize:X}";
                    status = !string.IsNullOrEmpty(entry.AdditionalData) ? entry.AdditionalData : "Parsed";
                    localizeIndex++;
                }
                else if (isMenuFile && _menuLists != null && menuIndex < _menuLists.Count)
                {
                    var menu = _menuLists[menuIndex];
                    isParsed = true;
                    name = menu.Name ?? "-";
                    dataStart = $"0x{menu.DataStartOffset:X}";
                    dataEnd = $"0x{menu.DataEndOffset:X}";
                    int menuSize = menu.DataEndOffset - menu.DataStartOffset;
                    size = $"0x{menuSize:X}";
                    string parseMethod = !string.IsNullOrEmpty(menu.AdditionalData) ? menu.AdditionalData : "Parsed";
                    status = $"{parseMethod} ({menu.MenuCount} menus)";
                    menuIndex++;
                }
                else if (isTechSet && _techSets != null && techSetIndex < _techSets.Count)
                {
                    var techSet = _techSets[techSetIndex];
                    isParsed = true;
                    name = techSet.Name ?? "-";
                    dataStart = $"0x{techSet.StartOffset:X}";
                    dataEnd = $"0x{techSet.EndOffset:X}";
                    int techSetSize = techSet.EndOffset - techSet.StartOffset;
                    size = $"0x{techSetSize:X}";
                    string parseMethod = !string.IsNullOrEmpty(techSet.AdditionalData) ? techSet.AdditionalData : "Parsed";
                    status = $"{parseMethod} ({techSet.ActiveTechniqueCount} techniques)";
                    techSetIndex++;
                }
                else if (isXAnim && _xanims != null && xanimIndex < _xanims.Count)
                {
                    var xanim = _xanims[xanimIndex];
                    isParsed = true;
                    name = xanim.Name ?? "-";
                    dataStart = $"0x{xanim.StartOffset:X}";
                    dataEnd = $"0x{xanim.EndOffset:X}";
                    int xanimSize = xanim.EndOffset - xanim.StartOffset;
                    size = $"0x{xanimSize:X}";
                    string parseMethod = !string.IsNullOrEmpty(xanim.AdditionalData) ? xanim.AdditionalData : "Parsed";
                    status = $"{parseMethod} ({xanim.GetSummary()})";
                    xanimIndex++;
                }
                else if (isStringTable && _stringTables != null && stringTableIndex < _stringTables.Count)
                {
                    var stringTable = _stringTables[stringTableIndex];
                    isParsed = true;
                    name = stringTable.TableName ?? "-";
                    dataStart = $"0x{stringTable.StartOfFileHeader:X}";
                    dataEnd = $"0x{stringTable.DataEndPosition:X}";
                    int tableSize = stringTable.DataEndPosition - stringTable.StartOfFileHeader;
                    size = $"0x{tableSize:X}";
                    string parseMethod = !string.IsNullOrEmpty(stringTable.AdditionalData) ? stringTable.AdditionalData : "Parsed";
                    status = $"{parseMethod} ({stringTable.RowCount}x{stringTable.ColumnCount}, {stringTable.CellCount} cells)";
                    stringTableIndex++;
                }
                else if (isWeapon && _weapons != null && weaponIndex < _weapons.Count)
                {
                    var weapon = _weapons[weaponIndex];
                    isParsed = true;
                    name = weapon.InternalName ?? "-";
                    dataStart = $"0x{weapon.StartOffset:X}";
                    dataEnd = $"0x{weapon.EndOffset:X}";
                    int weaponSize = weapon.EndOffset - weapon.StartOffset;
                    size = $"0x{weaponSize:X}";
                    string parseMethod = !string.IsNullOrEmpty(weapon.AdditionalData) ? weapon.AdditionalData : "Parsed";
                    status = $"{parseMethod} ({weapon.DisplayName})";
                    weaponIndex++;
                }
                else if (isImage && _images != null && imageIndex < _images.Count)
                {
                    var image = _images[imageIndex];
                    isParsed = true;
                    name = image.Name ?? "-";
                    dataStart = $"0x{image.StartOffset:X}";
                    dataEnd = $"0x{image.EndOffset:X}";
                    int imageSize = image.EndOffset - image.StartOffset;
                    size = $"0x{imageSize:X}";
                    string parseMethod = !string.IsNullOrEmpty(image.AdditionalData) ? image.AdditionalData : "Parsed";
                    status = $"{parseMethod} ({image.Resolution}, {image.FormattedSize})";
                    imageIndex++;
                }
                else if (isStructuredData && _structuredDataDefs != null && structDataIndex < _structuredDataDefs.Count)
                {
                    var sdd = _structuredDataDefs[structDataIndex];
                    isParsed = true;
                    name = string.IsNullOrEmpty(sdd.Name) ? "-" : sdd.Name;
                    dataStart = $"0x{sdd.Offset:X}";
                    status = $"IW4 pointer-walk ({sdd.DefCount} defs, {sdd.EnumCount} enums, {sdd.StructCount} structs)";
                    structDataIndex++;
                }
                else if (isMaterial && _materials != null && materialIndex < _materials.Count)
                {
                    // Materials parsed in pool order (IW4 walk for MW2 PS3, MaterialParser scan otherwise).
                    var mat = _materials[materialIndex];
                    isParsed = true;
                    name = string.IsNullOrEmpty(mat.Name) ? "-" : mat.Name;
                    dataStart = $"0x{mat.StartOfFileHeader:X}";
                    string parseMethod = !string.IsNullOrEmpty(mat.AdditionalData) ? mat.AdditionalData : "Parsed";
                    status = mat.IsStructuredView
                        ? $"{parseMethod} (tex {mat.TextureCount}, const {mat.ConstantCount}, techset {(string.IsNullOrEmpty(mat.TechniqueSetName) ? "—" : mat.TechniqueSetName)})"
                        : parseMethod;
                    materialIndex++;
                }

                // Generic fallback: if no typed parser claimed this record but the
                // walker resolved its name + body offsets (Ghosts non-rawfile types
                // land here), surface them directly from the ZoneAssetRecord. The
                // walker sets AdditionalData to a descriptive string ("GfxImage
                // 256×256 (color / 2D)" etc.) — use it verbatim as the status.
                if (!hasWaWRangeVerification && !isParsed && !string.IsNullOrEmpty(record.Name) && record.HeaderStartOffset > 0)
                {
                    isParsed = true;
                    name = record.Name;
                    dataStart = $"0x{record.AssetDataStartPosition:X}";
                    dataEnd = $"0x{record.AssetDataEndOffset:X}";
                    size = $"0x{record.Size:X}";
                    status = !string.IsNullOrEmpty(record.AdditionalData)
                        ? record.AdditionalData
                        : "Located";
                }

                if (hasWaWRangeVerification && i < verifiedRanges.Count)
                {
                    var range = verifiedRanges[i];
                    if (range.PoolOffset == record.AssetPoolRecordOffset && range.TypeId == (uint)assetTypeValue)
                    {
                        isParsed = true;
                        dataStart = $"0x{range.StartOffset:X}";
                        dataEnd = $"0x{range.EndOffset:X}";
                        size = $"0x{range.EndOffset - range.StartOffset:X}";
                        status = "Range verified";
                        if (range.Name is { Length: > 0 } storedName)
                        {
                            bool isReference = !isLocalize && storedName.Length > 1 && storedName[0] == ',';
                            name = isReference ? storedName[1..] : storedName;
                            if (isReference)
                                status = "Range verified (named reference)";
                            if (range.TypeId == (uint)FastFileLib.GameDefinitions.CoD5AssetTypePS3.fx)
                            {
                                int separator = name.LastIndexOfAny(['/', '\\']);
                                if (separator >= 0 && separator < name.Length - 1)
                                    name = name[(separator + 1)..];
                            }
                            if (name != storedName)
                            {
                                lvi.Tag = storedName;
                                lvi.ToolTipText = isReference ? $"Reference to {storedName[1..]}" : storedName;
                            }
                        }
                        else
                        {
                            name = range.UnresolvedNamePointer is uint pointer
                                ? $"Unresolved name (0x{pointer:X8})"
                                : "Unnamed asset";
                        }

                        if (range.CollisionMap.HasValue)
                        {
                            lvi.Tag = range;
                            lvi.ToolTipText = "Double-click or press Enter to view the collision map.";
                            status = "Range verified (collision preview)";
                        }
                        else if (range.Model != null)
                        {
                            lvi.Tag = range;
                            lvi.ToolTipText = "Double-click or press Enter to view the XModel.";
                        }
                        else if (range.Effect != null)
                        {
                            lvi.Tag = range;
                            lvi.ToolTipText = $"{lvi.ToolTipText}\nDouble-click or press Enter to inspect the effect.".TrimStart();
                        }
                        else if (range.ImpactEffects != null)
                        {
                            lvi.Tag = range;
                            lvi.ToolTipText = "Double-click or press Enter to inspect impact effects.";
                        }
                        else if (range.Font != null)
                        {
                            lvi.Tag = range;
                            lvi.ToolTipText = "Double-click or press Enter to inspect the font.";
                        }
                        else if (range.Sound != null)
                        {
                            lvi.Tag = range;
                            lvi.ToolTipText = $"{lvi.ToolTipText}\nDouble-click or press Enter to inspect sound aliases.".TrimStart();
                        }
                        else if (range.Destructible != null)
                        {
                            lvi.Tag = range;
                            lvi.ToolTipText = "Double-click or press Enter to inspect destructible pieces.";
                        }
                        else if (range.TopLevelPhysics != null)
                        {
                            lvi.Tag = range;
                            lvi.ToolTipText = "Double-click or press Enter to inspect this physics asset.";
                        }
                        else if (range.Material is { Details: not null })
                        {
                            lvi.Tag = range;
                            lvi.ToolTipText = "Double-click or press Enter to inspect this material.";
                        }
                        else if (range.Animation != null)
                        {
                            lvi.Tag = range;
                            lvi.ToolTipText = "Double-click or press Enter to inspect this animation.";
                        }
                    }
                }

                lvi.SubItems.Add(dataStart);
                lvi.SubItems.Add(dataEnd);
                lvi.SubItems.Add(size);
                lvi.SubItems.Add(name);
                lvi.SubItems.Add(status);

                if (!isParsed)
                {
                    lvi.ForeColor = System.Drawing.Color.Gray;
                }

                assetPoolListView.Items.Add(lvi);
            }

            // Auto-resize columns to fit header size or content
            assetPoolListView.AutoResizeColumns(ColumnHeaderAutoResizeStyle.HeaderSize);

            // Store all items for filtering (skip the header row)
            _allAssetPoolItems.Clear();
            for (int i = 1; i < assetPoolListView.Items.Count; i++)
            {
                _allAssetPoolItems.Add((ListViewItem)assetPoolListView.Items[i].Clone());
            }

            ResetAssetPoolFilters();
        }

        private bool ViewSelectedAsset()
        {
            return assetPoolListView.SelectedItems.Count == 1 && OpenAssetInspector(assetPoolListView.SelectedItems[0]);
        }

        private bool OpenAssetInspector(ListViewItem row)
        {
            if (row.Tag is not WaWAssetRange range || _openedFastFile?.OpenedFastFileZone?.Data is not byte[] zone)
                return false;

            using Form? viewer = range.Model is { } model ? new WaWModelViewerForm(range, model, zone, OpenWaWMaterialInspector) :
                range.Material is { Details: { } material } ? MakeWaWMaterialInspector(material, zone) :
                range.CollisionMap.HasValue ? new CollisionMapViewerForm(range, zone) :
                range.Effect != null ? new WaWEffectViewerForm(range, _allAssetPoolItems.Select(item => item.Tag)
                    .OfType<WaWAssetRange>(), GetSoundPreviewSource(zone)) :
                range.ImpactEffects is { } impactEffects ? new WaWImpactEffectsViewerForm(range, impactEffects,
                    _processResult!.WaWAssetRanges, GetSoundPreviewSource(zone)) :
                range.Font is { } font ? new WaWFontViewerForm(range, font, zone) :
                range.Sound != null ? new WaWSoundViewerForm(range, GetSoundPreviewSource(zone)) :
                range.Destructible is { } destructible ? new WaWDestructibleViewerForm(range, destructible, zone) :
                range.TopLevelPhysics is { } physicsAsset ? new WaWPhysicsViewerForm(physicsAsset, zone) :
                range.Animation != null ? new WaWXAnimViewerForm(range,
                    new WaWXAnimModelSource(_openedFastFile.IsFromZoneFile ? _openedFastFile.ZoneFilePath : _openedFastFile.FfFilePath,
                        zone, _processResult?.WaWAssetRanges ?? []), _animationModelSources.ToArray(), _recentFiles.Paths.ToArray(),
                    RememberAnimationModelSource, _waWDependencyFolders) : null;
            if (viewer == null)
                return false;
            viewer.ShowDialog(this);
            return true;
        }

        private void RememberAnimationModelSource(WaWXAnimModelSource source)
        {
            _animationModelSources.RemoveAll(existing => string.Equals(existing.Path, source.Path, StringComparison.OrdinalIgnoreCase));
            _animationModelSources.Insert(0, source);
            // Keep enough zones for separate player, weapon, and viewmodel sources.
            if (_animationModelSources.Count > 3)
                _animationModelSources.RemoveAt(3);
        }

        private WaWSoundPreviewSource GetSoundPreviewSource(byte[] zone)
        {
            if (_soundPreviewSource?.Zone != zone)
                _soundPreviewSource = new WaWSoundPreviewSource(zone, _openedFastFile?.FfFilePath);
            return _soundPreviewSource;
        }

        private void AssetPoolFilterChanged(object? sender, EventArgs e)
        {
            string searchText = assetPoolSearchTextBox.Text.Trim();
            string? type = (_assetPoolTypeFilter.SelectedItem as AssetPoolTypeChoice)?.Type;

            // If no items stored or no listview items, skip
            if (_allAssetPoolItems == null || _allAssetPoolItems.Count == 0)
                return;

            assetPoolListView.BeginUpdate();
            try
            {
                // Keep the header row (first item)
                ListViewItem? headerItem = null;
                if (assetPoolListView.Items.Count > 0 && assetPoolListView.Items[0].SubItems[1].Text == "ASSET POOL")
                {
                    headerItem = assetPoolListView.Items[0];
                }

                assetPoolListView.Items.Clear();

                // Re-add header
                if (headerItem != null)
                {
                    assetPoolListView.Items.Add(headerItem);
                }

                var matches = _allAssetPoolItems.Where(item =>
                        (type == null || string.Equals(type, item.SubItems[1].Text, StringComparison.OrdinalIgnoreCase)) &&
                        MatchesAssetPoolRow(item, searchText))
                    .Select(item => (ListViewItem)item.Clone()).ToArray();
                assetPoolListView.Items.AddRange(matches);
                if (headerItem != null)
                    headerItem.SubItems[6].Text = type == null && searchText.Length == 0 ? _assetPoolSummary :
                        $"Showing {matches.Length:N0} of {_allAssetPoolItems.Count:N0} assets";
            }
            finally
            {
                assetPoolListView.EndUpdate();
            }
        }

        /// <summary>
        /// Gets the asset type value from a record based on the current game.
        /// </summary>
        internal static int GetAssetTypeValue(FastFile fastFile, Models.ZoneAssetRecord record)
        {
            if (fastFile.IsCod4File && fastFile.IsPC)
                return (int)record.AssetType_COD4_PC;
            // CoD4 Wii uses the Xbox 360 enum (rawfile=0x20 etc), verified against
            // retail Reflex zones. Asymmetric vs CoD5 Wii which uses the PC enum.
            if (fastFile.IsCod4File && (fastFile.IsXbox360 || fastFile.IsWii))
                return (int)record.AssetType_COD4_Xbox360;
            if (fastFile.IsCod4File)
                return (int)record.AssetType_COD4;
            // Wii uses the PC enum (no shader asset slots) - the type byte lives in
            // AssetType_COD5_PC even though Wii is big-endian.
            if (fastFile.IsCod5File && (fastFile.IsPC || fastFile.IsWii))
                return (int)record.AssetType_COD5_PC;
            if (fastFile.IsCod5File && fastFile.IsXbox360)
                return (int)record.AssetType_COD5_Xbox360;
            if (fastFile.IsCod5File)
                return (int)record.AssetType_COD5;
            if (fastFile.IsMW2File && fastFile.IsPC)
                return (int)record.AssetType_MW2_PC;
            if (fastFile.IsMW2File && fastFile.IsXbox360)
                return (int)record.AssetType_MW2_Xbox360;
            if (fastFile.IsMW2File)
                return (int)record.AssetType_MW2;
            if (fastFile.IsGhostsFile)
                return (int)record.AssetType_Ghosts;
            return 0;
        }

        /// <summary>
        /// Extracts all raw file content (without zone headers) to a chosen folder.
        /// </summary>
        private void extractAllRawFilesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            // Check that there are raw files available
            if (_rawFileNodes == null || _rawFileNodes.Count == 0)
            {
                MessageBox.Show("No raw files available for extraction.", "No Files", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Prompt the user to choose a destination folder
            using (FolderBrowserDialog folderBrowserDialog = new FolderBrowserDialog())
            {
                folderBrowserDialog.Description = "Select the destination folder to extract all raw files";
                if (folderBrowserDialog.ShowDialog() != DialogResult.OK)
                {
                    return;
                }

                string destinationFolder = folderBrowserDialog.SelectedPath;

                // Loop through all raw file nodes and write each one to the selected folder
                foreach (var rawFileNode in _rawFileNodes)
                {
                    try
                    {
                        // Replace any forward or backslashes in the file name with underscores to avoid invalid characters
                        string safeFileName = rawFileNode.FileName.Replace("/", "_").Replace("\\", "_");

                        // Construct the destination file path using the sanitized file name
                        string destFilePath = Path.Combine(destinationFolder, safeFileName);

                        // Write the raw content bytes to the destination file (no zone headers)
                        File.WriteAllBytes(destFilePath, rawFileNode.RawFileBytes);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Failed to extract {rawFileNode.FileName}: {ex.Message}",
                            "Extraction Error",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Error);
                    }
                }

                MessageBox.Show("All raw files extracted successfully.",
                    "Extraction Complete",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
        }

        // move this eventually maybe
        private void RefreshZoneData()
        {
            if (_openedFastFile == null)
                return;

            var zone = _openedFastFile.OpenedFastFileZone;
            zone.LoadData();
            zone.ReadHeaderFields();
            zone.ParseAssetPool();
            ResetAllViews();
            LoadAssetRecordsData();
            LoadZoneDataToUI();
        }

        /// <summary>
        /// Clears out the relevant UI elements, so they can be repopulated cleanly.
        /// </summary>
        private void ResetAllViews()
        {
            // Hide the tab control when no file is loaded
            mainTabControl.Visible = false;

            // Clear all list views and tree views
            filesTreeView.Nodes.Clear();
            assetPoolListView.Items.Clear();
            assetPoolListView.Columns.Clear();
            _allAssetPoolItems.Clear();
            ClearAssetTabs();
            ClearDependencyGraph();
            _soundPreviewSource = null;
            ResetAssetPoolFilters();
            tagsListView.Items.Clear();
            tagsListView.Columns.Clear();
            localizeListView.Items.Clear();
            localizeListView.Columns.Clear();
            techSetsListView.Items.Clear();
            techSetsListView.Columns.Clear();
            xAnimsListView.Items.Clear();
            xAnimsListView.Columns.Clear();
            weaponsListView.Items.Clear();
            weaponsListView.Columns.Clear();
            imagesListView.Items.Clear();
            imagesListView.Columns.Clear();
            ShowStringTablePreview(null);
            stringTablesListView.Items.Clear();
            stringTablesListView.Columns.Clear();
            ClearCollisionMapView();

            // Clear menu files UI
            menuFilesTreeView.Nodes.Clear();
            menuFilesTextEditor.ResetText();
            _selectedMenuList = null;
            _selectedMenuDef = null;
            _previousSelectedNode = null;
            _pendingWaWLocalize.Clear();
            _pendingWaWRawSizes.Clear();
            ClearPendingMapEdits();
            _saveState.Visible = false;
            _menuLists?.Clear();

            // Clear data collections
            _rawFileNodes?.Clear();
            _localizedEntries?.Clear();
            _techSets?.Clear();
            _xanims?.Clear();
            _weapons?.Clear();
            _images?.Clear();
            _stringTables?.Clear();
            _tags = null;

            zoneInfoDataGridView.DataSource = null;
            textEditorControlEx1.ResetText();
            loadedFileNameStatusLabel.Visible = false;
            selectedFileMaxSizeStatusLabel.Visible = false;
            selectedItemStatusLabel.Visible = false;
            selectedFileCurrentSizeStatusLabel.Visible = false;
            saveFastFileToolStripMenuItem.Enabled = false;
            saveFastFileAsToolStripMenuItem.Enabled = false;
            fileInfoToolStripMenuItem.Enabled = false;
            fileReportToolStripMenuItem.Enabled = false;
            this.SetProgramTitle();
        }


        private void MainWindowForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && IsWaWPs3Open)
            {
                e.Cancel = !ConfirmWaWSave();
                if (!e.Cancel)
                    DeleteWorkingZone(_openedFastFile);
                return;
            }
            if (e.CloseReason == CloseReason.UserClosing && !ConfirmPendingMapEdits())
            {
                e.Cancel = true;
                return;
            }
            if (e.CloseReason == CloseReason.UserClosing && _rawFileNodes != null)
            {
                // Find any raw files with unsaved changes
                var dirtyNodes = _rawFileNodes.Where(n => n.HasUnsavedChanges).ToList();
                if (dirtyNodes.Count > 0)
                {
                    var result = MessageBox.Show(
                        $"You have unsaved changes in {dirtyNodes.Count} file(s). Save before exiting?",
                        "Unsaved Changes",
                        MessageBoxButtons.YesNoCancel,
                        MessageBoxIcon.Warning);

                    if (result == DialogResult.Yes)
                    {
                        // Save each dirty file's content into the zone bytes.
                        foreach (var node in dirtyNodes)
                        {
                            // Select the corresponding TreeNode so SaveZoneRawFileChanges targets it
                            var treeNode = FindTreeNodeByTag(filesTreeView.Nodes, node);
                            if (treeNode == null)
                                continue; // Skip if node not found in tree
                            filesTreeView.SelectedNode = treeNode;

                            _rawFileService.SaveZoneRawFileChanges(
                                filesTreeView,
                                _openedFastFile.FfFilePath,
                                _openedFastFile.ZoneFilePath,
                                _rawFileNodes,
                                node.RawFileContent,
                                _openedFastFile
                            );
                            node.HasUnsavedChanges = false;
                        }

                        // Recompress the modified zone into the .ff on disk. Without this, the
                        // changes only live in the .zone file and the actual .ff the game loads
                        // keeps its original mtime + bytes (issue #14). There's no opportunity to
                        // save again after this since the editor is closing.
                        try
                        {
                            FastFileSave.Save(_openedFastFile.ZoneFilePath,
                                              _openedFastFile.FfFilePath,
                                              _openedFastFile);
                        }
                        catch (Exception ex)
                        {
                            FastFileLib.Logging.LogService.Error("Close",
                                $"Recompress to FF failed during save-on-close: {ex.Message}", ex);
                            MessageBox.Show($"Saved zone changes but recompressing to .ff failed:\n\n{ex.Message}",
                                "Save Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                    }
                    else if (result == DialogResult.Cancel)
                    {
                        // Cancel the close
                        e.Cancel = true;
                        return;
                    }
                    // if No, proceed and discard unsaved changes
                }

                // Clean up the temp zone file (unless user wants to keep it, or it was
                // loaded directly as a .zone rather than extracted from an .ff)
                if (!keepZoneFileToolStripMenuItem.Checked &&
                    _openedFastFile != null && !_openedFastFile.IsFromZoneFile &&
                    File.Exists(_openedFastFile.ZoneFilePath))
                {
                    try
                    {
                        File.Delete(_openedFastFile.ZoneFilePath);
                    }
                    catch
                    {
                        // ignore any deletion errors
                    }
                }
            }
        }

        /// <summary>
        /// Adjust the size of the selected raw file node.
        /// Rebuilds the entire zone file to avoid data corruption from byte shifting.
        /// </summary>
        private bool IsWaWPs3Open => _openedFastFile is { IsCod5File: true, IsPC: false, IsWii: false, IsXbox360: false };

        private bool CanResizeWaWRawFiles()
        {
            if (!HasPendingWaWSave)
                return true;
            MessageBox.Show("Save pending changes before running this raw file operation.", "Unsaved Changes",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        private void SaveWaWRawResize(byte[] data)
        {
            int verified = SaveWaWZoneData(data, writeFastFile: !_openedFastFile.IsFromZoneFile);
            RefreshZoneData();
            EnableUI_Elements();
            this.SetProgramTitle(_openedFastFile.IsFromZoneFile
                ? $"{_openedFastFile.ZoneFilePath} (Zone File)" : _openedFastFile.FfFilePath);
            _saveState.Text = $"Saved and verified · {verified:N0} asset ranges";
            _saveState.Visible = true;
        }

        private int SaveWaWZoneData(byte[] data, bool writeFastFile)
        {
            var file = _openedFastFile;
            return WaWPs3VerifiedSave.Save(data, file.ZoneFilePath, writeFastFile ? file.FfFilePath : null);
        }

        private void increaseFileSizeToolStripMenuItem_Click(object sender, EventArgs e)
        {
            RawFileNode selectedNode = GetSelectedRawFileNode();
            if (selectedNode == null)
                return;
            if (IsWaWPs3Open)
            {
                using var dialog = new RawFileSizeAdjust { CurrentFileSize = WaWRawAllocation(selectedNode), AllowShrink = true };
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                try
                {
                    StageWaWRawSize(selectedNode, dialog.NewFileSize);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "Raw File Resize", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return;
            }

            // Show warning about how this feature works
            var warningResult = MessageBox.Show(
                "WARNING: Increasing Raw File Size\n\n" +
                "This operation will REBUILD the zone file from scratch. This means:\n\n" +
                "  - Raw files will be preserved\n" +
                "  - Localized entries will be preserved\n" +
                "  - OTHER ASSETS WILL BE LOST (weapons, images, xanims, etc.)\n\n" +
                "Alternative: Use 'Transfer Space Between Files' to move space from another\n" +
                "raw file to this one. This preserves ALL assets.\n\n" +
                "Do you want to continue with the rebuild method?",
                "Increase File Size - Warning",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (warningResult != DialogResult.Yes)
                return;

            // Create the size adjust dialog and pass in the current file size.
            using (RawFileSizeAdjust sizeAdjustDialog = new RawFileSizeAdjust())
            {
                sizeAdjustDialog.CurrentFileSize = selectedNode.MaxSize;
                if (sizeAdjustDialog.ShowDialog(this) == DialogResult.OK)
                {
                    int newSize = sizeAdjustDialog.NewFileSize;
                    if (newSize <= selectedNode.MaxSize)
                    {
                        MessageBox.Show("The new size must be greater than the current size.",
                            "Invalid Size", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }

                    try
                    {
                        // Update the selected node's max size and pad its content
                        int oldSize = selectedNode.MaxSize;
                        byte[] currentContent = selectedNode.RawFileBytes ?? Array.Empty<byte>();
                        byte[] newContent = new byte[newSize];
                        Array.Copy(currentContent, newContent, Math.Min(currentContent.Length, newSize));

                        selectedNode.MaxSize = newSize;
                        selectedNode.RawFileBytes = newContent;
                        selectedNode.RawFileContent = System.Text.Encoding.Default.GetString(newContent);

                        // Rebuild the zone file from all raw file nodes
                        byte[]? newZoneData = ZoneFileBuilder.BuildFreshZone(
                            _rawFileNodes,
                            _localizedEntries,
                            _openedFastFile,
                            Path.GetFileNameWithoutExtension(_openedFastFile.FastFileName));

                        if (newZoneData == null)
                        {
                            // Revert the changes
                            selectedNode.MaxSize = oldSize;
                            selectedNode.RawFileBytes = currentContent;
                            selectedNode.RawFileContent = System.Text.Encoding.Default.GetString(currentContent);

                            MessageBox.Show("Failed to rebuild zone file.",
                                "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            return;
                        }

                        // Write the new zone data
                        File.WriteAllBytes(_openedFastFile.ZoneFilePath, newZoneData);

                        // Recompress zone back to FF
                        FastFileSave.Save(_openedFastFile.ZoneFilePath, _openedFastFile.FfFilePath, _openedFastFile);

                        MessageBox.Show($"File '{selectedNode.FileName}' size increased to {newSize} bytes successfully.\nZone file rebuilt and FF updated.",
                            "Size Increase Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);

                        RefreshZoneData();
                        ReloadAllRawFileNodesAndUI();

                        // Clean up zone file if keep option is not checked (skip when the
                        // zone was loaded directly rather than extracted from an .ff)
                        if (!keepZoneFileToolStripMenuItem.Checked && !_openedFastFile.IsFromZoneFile && File.Exists(_openedFastFile.ZoneFilePath))
                        {
                            try { File.Delete(_openedFastFile.ZoneFilePath); } catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Error increasing file size: {ex.Message}",
                            "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        /// <summary>
        /// Opens the Space Transfer dialog to move allocated space between raw files.
        /// </summary>
        private void transferSpaceToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_rawFileNodes == null || _rawFileNodes.Count == 0)
            {
                MessageBox.Show("No raw files are loaded.", "No Files", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            bool verifiedTransfer = IsWaWPs3Open;
            if (verifiedTransfer && !CanResizeWaWRawFiles())
                return;
            using (var transferForm = new SpaceTransferForm(_rawFileNodes, verifiedTransfer))
            {
                if (transferForm.ShowDialog(this) == DialogResult.OK)
                {
                    try
                    {
                        var donor = transferForm.SelectedDonor;
                        var recipient = transferForm.SelectedRecipient;
                        int bytesToTransfer = transferForm.BytesToTransfer;
                        if (verifiedTransfer)
                        {
                            SaveWaWRawResize(WaWPs3RawFileEditor.Transfer(_openedFastFile.OpenedFastFileZone.Data,
                                donor.StartOfFileHeader, recipient.StartOfFileHeader, bytesToTransfer));
                            return;
                        }
                        bool useInPlace = transferForm.UseInPlaceTransfer;

                        // Store old values in case we need to revert
                        int oldDonorSize = donor.MaxSize;
                        int oldRecipientSize = recipient.MaxSize;
                        byte[] currentRecipientContent = recipient.RawFileBytes ?? Array.Empty<byte>();

                        byte[]? newZoneData;

                        if (useInPlace)
                        {
                            // In-place transfer - preserves all assets
                            byte[] currentZoneData = File.ReadAllBytes(_openedFastFile.ZoneFilePath);
                            newZoneData = ZoneFileBuilder.TransferSpaceInPlace(
                                currentZoneData,
                                donor,
                                recipient,
                                bytesToTransfer,
                                _rawFileNodes);
                        }
                        else
                        {
                            // Rebuild mode - only keeps raw files and localized entries
                            // Update sizes first
                            donor.MaxSize -= bytesToTransfer;
                            recipient.MaxSize += bytesToTransfer;

                            // Expand recipient's byte array to new size
                            byte[] newRecipientContent = new byte[recipient.MaxSize];
                            Array.Copy(currentRecipientContent, newRecipientContent, Math.Min(currentRecipientContent.Length, recipient.MaxSize));
                            recipient.RawFileBytes = newRecipientContent;
                            recipient.RawFileContent = System.Text.Encoding.Default.GetString(newRecipientContent);

                            newZoneData = ZoneFileBuilder.BuildFreshZone(
                                _rawFileNodes,
                                _localizedEntries,
                                _openedFastFile,
                                Path.GetFileNameWithoutExtension(_openedFastFile.FastFileName));
                        }

                        if (newZoneData == null)
                        {
                            // Revert the changes if using rebuild mode
                            if (!useInPlace)
                            {
                                donor.MaxSize = oldDonorSize;
                                recipient.MaxSize = oldRecipientSize;
                                recipient.RawFileBytes = currentRecipientContent;
                                recipient.RawFileContent = System.Text.Encoding.Default.GetString(currentRecipientContent);
                            }

                            MessageBox.Show("Failed to transfer space. Changes have been reverted.",
                                "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            return;
                        }

                        // Write the new zone data
                        File.WriteAllBytes(_openedFastFile.ZoneFilePath, newZoneData);

                        // Recompress zone back to FF
                        FastFileSave.Save(_openedFastFile.ZoneFilePath, _openedFastFile.FfFilePath, _openedFastFile);

                        string modeText = useInPlace ? "All assets preserved." : "Zone rebuilt (raw files and localized entries only).";

                        MessageBox.Show(
                            $"Space transfer complete!\n\n" +
                            $"Donor '{Path.GetFileName(donor.FileName)}': {oldDonorSize:N0} -> {(useInPlace ? oldDonorSize - bytesToTransfer : donor.MaxSize):N0} bytes\n" +
                            $"Recipient '{Path.GetFileName(recipient.FileName)}': {oldRecipientSize:N0} -> {(useInPlace ? oldRecipientSize + bytesToTransfer : recipient.MaxSize):N0} bytes\n\n" +
                            modeText,
                            "Transfer Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);

                        RefreshZoneData();
                        ReloadAllRawFileNodesAndUI();

                        // Clean up zone file if keep option is not checked (skip when the
                        // zone was loaded directly rather than extracted from an .ff)
                        if (!keepZoneFileToolStripMenuItem.Checked && !_openedFastFile.IsFromZoneFile && File.Exists(_openedFastFile.ZoneFilePath))
                        {
                            try { File.Delete(_openedFastFile.ZoneFilePath); } catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Error transferring space: {ex.Message}",
                            "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        /// <summary>
        /// Returns the currently selected RawFileNode from the TreeView.
        /// If no node is selected or the selected node does not have a valid RawFileNode,
        /// a message box is shown and the method returns null.
        /// </summary>
        private RawFileNode GetSelectedRawFileNode()
        {
            if (filesTreeView.SelectedNode == null || !(filesTreeView.SelectedNode.Tag is RawFileNode selectedNode))
            {
                MessageBox.Show("Please select a raw file.", "No File Selected", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            return selectedNode;
        }

        private void aboutToolStripMenuItem_Click(object sender, EventArgs e)
        {
            MessageBox.Show(ApplicationConstants.About, "About Call of Duty Fast File Editor");
        }

        private void supportedFormatsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using (var form = new SupportedFormatsForm())
            {
                form.ShowDialog(this);
            }
        }

        /// <summary>
        /// Shows a popup with the current file's information.
        /// </summary>
        private void fileInfoToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_openedFastFile == null)
            {
                MessageBox.Show("No file is currently loaded.", "File Information", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Get file info using shared library methods
            string gameName = _openedFastFile.IsCod4File ? "CoD4" :
                              _openedFastFile.IsCod5File ? "WaW" :
                              _openedFastFile.IsMW2File ? "MW2" : "Unknown";

            // Use FastFile's detected platform (handles PC detection via little-endian version)
            string platform = _openedFastFile.Platform;
            bool isSigned = _openedFastFile.FastFileMagic == FastFileLib.FastFileInfo.SignedMagic;
            string fileSize = FastFileLib.FastFileInfo.FormatFileSize(_openedFastFile.FileLength);

            string message = $"File: {_openedFastFile.FastFileName}\n\n" +
                           $"Game: {gameName}\n" +
                           $"Platform: {platform}\n" +
                           $"Signed: {(isSigned ? "Yes" : "No")}\n" +
                           $"Size: {fileSize}";

            MessageBox.Show(message, "File Information", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void CheckForUpdatesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            checkForUpdate();
        }

        private void zoneHexViewToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_openedFastFile == null)
            {
                MessageBox.Show("Open a .ff first", "No Zone Loaded", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Get zone data and use the processed/updated asset records (which have names populated)
            var zone = _openedFastFile.OpenedFastFileZone;
            var zoneData = zone.Data;

            // Use the updated records from processing (has names), fall back to original if not available
            var assetRecords = _zoneAssetRecords ?? zone.ZoneFileAssets?.ZoneAssetRecords;

            // Pass all parsed asset collections so hex view can build name lookups
            var hexForm = new ZoneHexViewForm(zoneData, assetRecords, zone,
                _rawFileNodes, _localizedEntries, _stringTables, _weapons, _xanims, _images, _techSets, _menuLists);
            hexForm.Show();
        }

        private void fileReportToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_openedFastFile == null)
            {
                MessageBox.Show("Open a .ff first", "No File Loaded", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var reportForm = new FileReportForm(_openedFastFile, _rawFileNodes, _localizedEntries);
            reportForm.Show();
        }

        /// <summary>
        /// Creates a backup of the FastFile if one doesn't already exist.
        /// </summary>
        private void CreateBackupIfNeeded(string filePath)
        {
            try
            {
                string backupPath = filePath + ".bak";
                if (!File.Exists(backupPath))
                {
                    File.Copy(filePath, backupPath);
                    Debug.WriteLine($"[Backup] Created backup: {backupPath}");
                }
                else
                {
                    Debug.WriteLine($"[Backup] Backup already exists: {backupPath}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Backup] Failed to create backup: {ex.Message}");
                // Don't block opening the file if backup fails
            }
        }

        private void RememberOpenedFile(string path)
        {
            _recentFiles.Record(path);
            RefreshRecentFilesMenu();
        }

        private void RefreshRecentFilesMenu()
        {
            while (_recentFilesMenu.DropDownItems.Count > 0)
                _recentFilesMenu.DropDownItems[0].Dispose();

            if (_recentFiles.Paths.Count == 0)
            {
                _recentFilesMenu.DropDownItems.Add(new ToolStripMenuItem("No recent files") { Enabled = false });
                return;
            }

            var duplicateNames = _recentFiles.Paths.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string path in _recentFiles.Paths)
            {
                string name = Path.GetFileName(path);
                string label = duplicateNames.Contains(name) ? $"{name} — {Path.GetDirectoryName(path)}" : name;
                var item = new ToolStripMenuItem(label.Replace("&", "&&")) { ToolTipText = path };
                item.Click += async (_, _) => await OpenRecentFileAsync(path);
                _recentFilesMenu.DropDownItems.Add(item);
            }
        }

        private async Task OpenRecentFileAsync(string path)
        {
            if (_isLoading)
                return;
            if (!File.Exists(path))
            {
                _recentFiles.Remove(path);
                RefreshRecentFilesMenu();
                MessageBox.Show(this, $"The file could not be found.{Environment.NewLine}{Environment.NewLine}{path}",
                    "Recent Files", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (string.Equals(Path.GetExtension(path), ".zone", StringComparison.OrdinalIgnoreCase))
                await OpenZoneFileFromPathAsync(path);
            else
                await OpenFastFileAutoDetectAsync(path);
        }

        private async void openFastFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_isLoading) return;

            using var openFileDialog = new OpenFileDialog
            {
                Title = "Select a FastFile (CoD4, WaW, or MW2)",
                Filter = "Fast Files (*.ff;*.ffm)|*.ff;*.ffm|All Files (*.*)|*.*"
            };

            if (openFileDialog.ShowDialog() != DialogResult.OK)
                return;

            FastFileLib.Logging.LogService.Info("FileOpen", $"Opening FastFile: {openFileDialog.FileName}");
            await OpenFastFileAutoDetectAsync(openFileDialog.FileName);
        }

        private async void openFromFolderToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_isLoading) return;

            using var folderPicker = new FolderFastFilePickerDialog();
            if (folderPicker.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(folderPicker.SelectedFilePath))
            {
                await OpenFastFileAutoDetectAsync(folderPicker.SelectedFilePath);
            }
        }

        // There's a lot of duplicate code around this issue. This needs revisited & fixed/cleaned up
        private void ReloadAllRawFileNodesAndUI()
        {
            if (IsWaWPs3Open)
            {
                RefreshZoneData();
                return;
            }
            // Reparse the raw file nodes from disk
            _rawFileNodes = RawFileParser.ExtractAllRawFilesSizeAndName(_openedFastFile.ZoneFilePath);
            RawFileNode.CurrentZone = _openedFastFile.OpenedFastFileZone;

            // Rebuild UI for files list
            LoadRawFilesTreeView();
        }

        private void reloadRawFilesPatternMatchingToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (IsWaWPs3Open)
                return;

            ResetAllViews();
            LoadAssetRecordsData(forcePatternMatching: true);
            LoadZoneDataToUI();
        }

        private void reportIssuesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            string url = "https://github.com/primetime43/CoD-FF-Tools/issues";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                };
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"An unexpected error occurred: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void compressZoneToFFToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using var openFileDialog = new OpenFileDialog
            {
                Title = "Select Zone File to Compress",
                Filter = "Zone Files (*.zone)|*.zone|All Files (*.*)|*.*",
                FilterIndex = 1
            };

            if (openFileDialog.ShowDialog() != DialogResult.OK)
                return;

            string zonePath = openFileDialog.FileName;
            byte[] zoneData;

            try
            {
                zoneData = File.ReadAllBytes(zonePath);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to read zone file: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // Detect game version + platform from zone bytes. The previous code only
            // matched BE MemAlloc1 magic constants — for PC zones (LE, often custom
            // per-zone MemAlloc), detection silently fell through to WaW + PS3 and
            // the compressor wrote BE 64KB-block format. The engine then read the
            // version field LE, got 0x83010000 = -2097086464, and bailed with
            // "newer than client executable". Use FastFileLib helpers that handle
            // all formats including PC zones with non-magic MemAlloc.
            var libGameVersion = FastFileLib.FastFileInfo.DetectGameFromZoneData(zoneData);
            FastFileLib.GameVersion? detectedVersion = libGameVersion == FastFileLib.GameVersion.Unknown
                ? null
                : (FastFileLib.GameVersion?)libGameVersion;
            bool detectedIsPC = FastFileLib.FastFileInfo.IsZoneDataPC(zoneData);

            // Ask user to confirm or select game version
            string[] versionOptions = { "Call of Duty: World at War (WaW)", "Call of Duty 4: Modern Warfare (CoD4)", "Call of Duty: Modern Warfare 2 (MW2)" };
            int defaultIndex = detectedVersion switch
            {
                FastFileLib.GameVersion.WaW => 0,
                FastFileLib.GameVersion.CoD4 => 1,
                FastFileLib.GameVersion.MW2 => 2,
                _ => 0
            };

            string detectedText = detectedVersion.HasValue ? $"Detected: {detectedVersion.Value}" : "Could not auto-detect version";

            using var versionForm = new Form
            {
                Text = "Select Game Version",
                Size = new Size(350, 180),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false
            };

            var label = new Label { Text = $"Select the game version for this zone file:\n({detectedText})", Location = new Point(10, 10), Size = new Size(320, 40) };
            var comboBox = new ComboBox { Location = new Point(10, 55), Size = new Size(310, 25), DropDownStyle = ComboBoxStyle.DropDownList };
            comboBox.Items.AddRange(versionOptions);
            comboBox.SelectedIndex = defaultIndex;

            var okButton = new Button { Text = "Compress", Location = new Point(160, 95), Size = new Size(80, 30), DialogResult = DialogResult.OK };
            var cancelButton = new Button { Text = "Cancel", Location = new Point(250, 95), Size = new Size(70, 30), DialogResult = DialogResult.Cancel };

            versionForm.Controls.AddRange(new Control[] { label, comboBox, okButton, cancelButton });
            versionForm.AcceptButton = okButton;
            versionForm.CancelButton = cancelButton;

            if (versionForm.ShowDialog() != DialogResult.OK)
                return;

            FastFileLib.GameVersion selectedVersion = comboBox.SelectedIndex switch
            {
                0 => FastFileLib.GameVersion.WaW,
                1 => FastFileLib.GameVersion.CoD4,
                2 => FastFileLib.GameVersion.MW2,
                _ => FastFileLib.GameVersion.WaW
            };

            // Ask where to save the FastFile
            string defaultFileName = Path.GetFileNameWithoutExtension(zonePath) + ".ff";
            using var saveFileDialog = new SaveFileDialog
            {
                Title = "Save FastFile As",
                Filter = "FastFile (*.ff;*.ffm)|*.ff;*.ffm|All Files (*.*)|*.*",
                FilterIndex = 1,
                FileName = defaultFileName,
                InitialDirectory = Path.GetDirectoryName(zonePath)
            };

            if (saveFileDialog.ShowDialog() != DialogResult.OK)
                return;

            string ffPath = saveFileDialog.FileName;

            try
            {
                // No FastFile context here — we're compressing an arbitrary zone the user picked.
                // The lib's SaveDetectingFromZone sniffs platform from the zone bytes so PC/Wii
                // zones don't fall through to the PS3 default compressor.
                FastFileLib.FastFileSaveService.SaveDetectingFromZone(zoneData, ffPath, fallbackGame: selectedVersion);

                MessageBox.Show($"Successfully compressed zone to FastFile:\n{ffPath}", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to compress zone file: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void deleteRawFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_openedFastFile == null || _rawFileNodes == null)
            {
                MessageBox.Show("No file is currently open.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (IsWaWPs3Open && !CanResizeWaWRawFiles())
                return;

            if (filesTreeView.SelectedNode == null)
            {
                MessageBox.Show("Please select a raw file to delete.", "No Selection", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Get the selected raw file
            string selectedFileName = filesTreeView.SelectedNode.Text;
            var rawFileToDelete = _rawFileNodes.FirstOrDefault(r => r.FileName == selectedFileName);

            if (rawFileToDelete == null)
            {
                MessageBox.Show($"Could not find raw file: {selectedFileName}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // Confirm deletion
            var result = MessageBox.Show(
                $"Are you sure you want to delete '{selectedFileName}'?\n\nThis action will rebuild the zone file and cannot be undone.",
                "Confirm Delete",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (result != DialogResult.Yes)
                return;

            try
            {
                // Remove the raw file from the list
                _rawFileNodes.Remove(rawFileToDelete);

                // Rebuild the zone with remaining raw files and localized entries
                byte[]? newZoneData = ZoneFileBuilder.BuildFreshZone(
                    _rawFileNodes,
                    _localizedEntries,
                    _openedFastFile,
                    Path.GetFileNameWithoutExtension(_openedFastFile.ZoneFilePath));

                if (newZoneData == null)
                {
                    // Restore the deleted file if rebuild failed
                    _rawFileNodes.Add(rawFileToDelete);
                    MessageBox.Show("Failed to rebuild zone after deletion.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                // Write the new zone data to disk
                File.WriteAllBytes(_openedFastFile.ZoneFilePath, newZoneData);

                // Recompress zone back to FF
                FastFileSave.Save(_openedFastFile.ZoneFilePath, _openedFastFile.FfFilePath, _openedFastFile);

                // Remove from TreeView
                filesTreeView.Nodes.Remove(filesTreeView.SelectedNode);

                // Update status
                MessageBox.Show($"Successfully deleted '{selectedFileName}'.\n\nThe zone file has been rebuilt.", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);

                // Reload to ensure everything is in sync
                ReloadAllRawFileNodesAndUI();

                // Clean up zone file if keep option is not checked (skip when the
                // zone was loaded directly rather than extracted from an .ff)
                if (!keepZoneFileToolStripMenuItem.Checked && !_openedFastFile.IsFromZoneFile && File.Exists(_openedFastFile.ZoneFilePath))
                {
                    try { File.Delete(_openedFastFile.ZoneFilePath); } catch { }
                }
            }
            catch (Exception ex)
            {
                // Restore the deleted file on error
                if (!_rawFileNodes.Contains(rawFileToDelete))
                    _rawFileNodes.Add(rawFileToDelete);

                MessageBox.Show($"Failed to delete raw file: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void openZoneFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using var openFileDialog = new OpenFileDialog
            {
                Title = "Select a Zone File",
                Filter = "Zone Files (*.zone)|*.zone|All Files (*.*)|*.*",
                FilterIndex = 1
            };

            if (openFileDialog.ShowDialog() != DialogResult.OK)
                return;

            OpenZoneFileFromPath(openFileDialog.FileName);
        }

        /// <summary>
        /// Opens a zone file from the specified path.
        /// </summary>
        /// <param name="zonePath">Path to the .zone file</param>
        private void OpenZoneFileFromPath(string zonePath)
        {
            if (_openedFastFile != null)
            {
                SaveCloseFastFileAndCleanUp();
                if (_openedFastFile != null)
                    return;
            }

            // Detect game version from zone file
            GameType? detectedType = FastFile.DetectGameTypeFromZone(zonePath);

            // Ask user to confirm or select game version
            string[] versionOptions = { "Call of Duty: World at War (WaW/COD5)", "Call of Duty 4: Modern Warfare (CoD4)", "Call of Duty: Modern Warfare 2 (MW2)" };
            int defaultIndex = detectedType switch
            {
                GameType.CoD5 => 0,
                GameType.CoD4 => 1,
                GameType.MW2 => 2,
                _ => 0
            };

            string detectedText = detectedType.HasValue ? $"Detected: {detectedType.Value}" : "Could not auto-detect version";

            using var versionForm = new Form
            {
                Text = "Select Game Version",
                Size = new Size(350, 180),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false
            };

            var label = new Label { Text = $"Select the game version for this zone file:\n({detectedText})", Location = new Point(10, 10), Size = new Size(320, 40) };
            var comboBox = new ComboBox { Location = new Point(10, 55), Size = new Size(310, 25), DropDownStyle = ComboBoxStyle.DropDownList };
            comboBox.Items.AddRange(versionOptions);
            comboBox.SelectedIndex = defaultIndex;

            var okButton = new Button { Text = "Open", Location = new Point(175, 95), Size = new Size(70, 30), DialogResult = DialogResult.OK };
            var cancelButton = new Button { Text = "Cancel", Location = new Point(255, 95), Size = new Size(70, 30), DialogResult = DialogResult.Cancel };

            versionForm.Controls.AddRange(new Control[] { label, comboBox, okButton, cancelButton });
            versionForm.AcceptButton = okButton;
            versionForm.CancelButton = cancelButton;

            if (versionForm.ShowDialog() != DialogResult.OK)
                return;

            GameType selectedGameType = comboBox.SelectedIndex switch
            {
                0 => GameType.CoD5,
                1 => GameType.CoD4,
                2 => GameType.MW2,
                _ => GameType.CoD5
            };

            try
            {
                // Create FastFile from zone file
                _openedFastFile = FastFile.FromZoneFile(zonePath, selectedGameType);
                UIManager.UpdateLoadedFileNameStatusStrip(loadedFileNameStatusLabel, _openedFastFile);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to load zone file: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (_openedFastFile.IsValid)
            {
                try
                {
                    // Show the opened zone path in the program's title text
                    this.SetProgramTitle(_openedFastFile.ZoneFilePath + " (Zone File)");

                    // Load & parse the zone directly (no decompression needed)
                    _openedFastFile.LoadZone();

                    if (!SelectAssetTabs())
                    {
                        SaveCloseFastFileAndCleanUp();
                        return;
                    }

                    // Parse asset records from the zone
                    LoadAssetRecordsData();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to parse zone: {ex.Message}", "Zone Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                try
                {
                    // Update loading message
                    ShowLoading("Loading data to UI...");

                    // Load all the parsed data from the zone file to the UI
                    LoadZoneDataToUI();
                }
                catch (Exception ex)
                {
                    HideLoading();
                    MessageBox.Show($"Loading data failed: {ex.Message}", "Data Loading Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                finally
                {
                    HideLoading();
                }
            }
            else
            {
                MessageBox.Show("Invalid Zone File!\n\nThe zone file could not be validated.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Hand);
                return;
            }
            EnableUI_Elements();
            RememberOpenedFile(zonePath);
        }
    }
}
