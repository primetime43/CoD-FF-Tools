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
using static Call_of_Duty_FastFile_Editor.Service.GitHubReleaseChecker;

namespace Call_of_Duty_FastFile_Editor
{
    public partial class MainWindowForm : Form
    {
        private TreeNode? _previousSelectedNode;
        private RawFileImagePreview? _rawImagePreview;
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
        private bool _canRebuildFromDecodedAssets;

        /// <summary>
        /// Tracks whether any modifications have been made that require saving.
        /// </summary>
        private bool _hasUnsavedChanges;

        /// <summary>
        /// Forces a full zone rebuild on save (set after import or when changes can't be patched in place).
        /// </summary>
        private bool _localizeNeedsRebuild;
        private bool _mw2LocalizedTextChanged;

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
        /// Materials supplied by the structured zone readers.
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
        private readonly List<(FastFileLib.ZoneAssetEntry Entry, ListViewItem Row)> _allAssetPoolItems = [];

        public MainWindowForm(IRawFileService rawFileService)
        {
            InitializeComponent();
            _mapEditorPage.Controls.Add(PageViewport(_mapSections));
            foreach (var page in new[] { _renderedMapPage, collision_Map_AssetTabPage, _entitiesPage })
                page.VisibleChanged += (_, _) =>
                {
                    if (page.Visible) _activateMapTab?.Invoke(page);
                };
            reloadRawFilesPatternMatchingToolStripMenuItem.Available = false;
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
                using var dialog = new FastFileLib.WinForms.FastFileValidationForm(path, SavedOriginal(path));
                ThemeManager.ApplyTheme(dialog);
                dialog.ShowDialog(this);
            };
            toolsToolStripMenuItem.DropDownItems.Add(validateFastFile);
            fileToolStripMenuItem.DropDownItems.Insert(
                fileToolStripMenuItem.DropDownItems.IndexOf(openFromFolderToolStripMenuItem) + 1, _recentFilesMenu);
            _recentFilesMenu.DropDown.ShowItemToolTips = true;
            RefreshRecentFilesMenu();
            InitializeZoneHeader();
            InitializeStringTablesLayout();
            InitializeTechSetViewer();
            InitializeXAnimTiming();
            statusStripBottom.Items.Add(_saveState);
            InitializeChangesInspector();
            statusStripBottom.ShowItemToolTips = true;
            foreach (var label in new[] { selectedItemStatusLabel, selectedFileMaxSizeStatusLabel, selectedFileCurrentSizeStatusLabel })
                label.Margin = new Padding(18, 3, 0, 2);
            saveFastFileToolStripMenuItem.ShortcutKeys = Keys.Control | Keys.S;
            saveFastFileAsToolStripMenuItem.ShortcutKeys = Keys.Control | Keys.Shift | Keys.S;
            _rawFileService = rawFileService;
            textEditorControlEx1.SyntaxHighlighting = "C#";
            InitializeScriptTools();
            InitializeAssistant();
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
            mainTabControl.SelectedIndexChanged += (_, _) => RefreshSelectionStatus();
            RefreshSelectionStatus();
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
            darkModeToolStripMenuItem.Checked = ThemeManager.Current == AppTheme.Dark;

            // Re-color the raw-files tree (extension-based colors) when the theme changes
            // live, so its node colors switch to the readable light/dark variants.
            ThemeManager.ThemeChanged += RefreshEditorColors;
            Disposed += (_, _) => ThemeManager.ThemeChanged -= RefreshEditorColors;
            void RefreshEditorColors()
            {
                if (_activeScript != null) RunScriptCommand(ScriptCommand.Refresh);
                darkModeToolStripMenuItem.Checked = ThemeManager.Current == AppTheme.Dark;
                RefreshSelectionStatus();
                if (_zoneHeader != null) _zoneHealth.ForeColor = CheckColor(_zoneHeader.OverallSeverity);
                if (filesTreeView.Nodes.Count > 0)
                    UIManager.SetRawFileTreeNodeColors(filesTreeView);
            }

            // Create loading panel
            InitializeWorkspace(validateFastFile);
            InitializeModProjects();
            CreateLoadingPanel();
            ThemeManager.ApplyTheme(this);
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
            QueueWorkspace();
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
            _workspace.Enabled = enabled;
            _leftPane.SetInteractive(enabled);
            _rightPane.SetInteractive(enabled);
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
                if (files is { Length: > 1 } && files.All(f => f.EndsWith(".ff", StringComparison.OrdinalIgnoreCase)))
                {
                    e.Effect = DragDropEffects.Copy;
                    return;
                }
                if (files?.Length == 1)
                {
                    string file = files[0];
                    if (file.EndsWith(".ffmod", StringComparison.OrdinalIgnoreCase) ||
                        file.EndsWith(".ff", StringComparison.OrdinalIgnoreCase) ||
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
            if (files.Length > 1) { await AddMembers(files); return; }
            if (filePath.EndsWith(".ffmod", StringComparison.OrdinalIgnoreCase)) { await OpenProject(filePath); return; }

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

                ShowLoading($"Parsing {gameName} zone assets...");
                if (!ReviewAssetGroups(ParseAssetRecords(_openedFastFile))) return;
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
            if (_member != null && filePath.EndsWith(".ff", StringComparison.OrdinalIgnoreCase))
            {
                await AddMembers([filePath]);
                return;
            }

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

                // Show loading indicator while parsing assets
                RunOnUIThread(() => ShowLoading($"Parsing {gameName} zone assets..."));

                // Only the parser runs on the worker. Menu text changes can trigger WinForms layout.
                var file = _openedFastFile;
                var records = await Task.Run(() => ParseAssetRecords(file));
                if (IsDisposed || _openedFastFile != file || !ReviewAssetGroups(records)) return;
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

        private static AssetRecordCollection ParseAssetRecords(FastFile file) =>
            AssetRecordProcessor.ProcessAssetRecords(file, file.OpenedFastFileZone.ZoneFileAssets.ZoneAssetRecords);

        private void ApplyAssetRecords(AssetRecordCollection records)
        {
            ResetEditHistory();
            BindAssetRecords(records);
            _hasUnsavedChanges = false;
            _pendingCells.Clear();
            _pendingWaWValues.Clear();
            _pendingWaWProviders.Clear();
            _directZoneValueEdits = 0;
            _localizeNeedsRebuild = false;
            _mw2LocalizedTextChanged = false;
        }

        private void BindAssetRecords(AssetRecordCollection records)
        {
            var zone = _openedFastFile.OpenedFastFileZone;
            _assetPoolStartOffset = zone.AssetPoolStartOffset;
            _assetPoolEndOffset = zone.AssetPoolEndOffset;
            _processResult = records;
            _assetCatalog = _processResult.Catalog;
            _zoneAssetRecords = _processResult.UpdatedRecords;
            RawFileNode.CurrentZone = zone;
            _rawFileNodes = _processResult.RawFileNodes;
            ResetScriptWorkspace();
            _menuLists = _processResult.MenuLists;
            _localizedEntries = _processResult.LocalizedEntries;
            ResetTechSetSearch();
            _techSets = _processResult.TechSets;
            _weapons = _processResult.Weapons;
            _images = _processResult.Images;
            records.PcTextures?.Apply(_images.Select(i => i.WaWImage).OfType<WaWModelImage>());
            _stringTables = _processResult.StringTables;
            _materials = _processResult.Materials;
            _structuredDataDefs = _processResult.StructuredDataDefs;

            // Track unsupported assets and original counts for safe save detection
            _hasUnsupportedAssets = _openedFastFile.IsGhostsFile || _assetCatalog.Total.Verified != zone.AssetCount ||
                !ZoneFileBuilder.ContainsOnlySupportedAssets(zone, _openedFastFile);
            // Capture completeness before edits can add or remove entries.
            _canRebuildFromDecodedAssets = !_openedFastFile.IsGhostsFile &&
                _assetCatalog.Total.Total == zone.AssetCount &&
                _assetCatalog.Entries.All(e => e.TypeId.HasValue &&
                    (e.TypeName is not ("rawfile" or "localize") || e.Level == FastFileLib.AssetParseLevel.Full)) &&
                _assetCatalog.Entries.Count(e => e.TypeName == "rawfile" && !e.IsZoneFooter) == _rawFileNodes.Count &&
                _assetCatalog.Entries.Count(e => e.TypeName == "localize") == _localizedEntries.Count;
            _originalLocalizeCount = _localizedEntries?.Count ?? 0;
        }

        /// <summary>
        /// Loads all parsed zone data into the UI components for display.
        /// </summary>
        private void LoadZoneDataToUI()
        {
            RefreshTableEdits(reloading: true);
            increaseFileSizeToolStripMenuItem.Text = CanResizeWaWRawFiles ? "Resize File" : "Increase File Size";
            increaseRawFileSizeToolStripMenuItem.Text = CanResizeWaWRawFiles ? "Resize Raw File" : "Increase Raw File Size";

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
            PrepareMapTabs();
            PopulateAssetTabs();
            PopulateDependencyGraph();
            PopulateDiscoveries();
            if (mainTabControl.SelectedIndex < 0 && mainTabControl.TabCount > 0)
                mainTabControl.SelectedIndex = 0;
        }

        /// <summary>
        /// Once all data has been loaded to the UI, show UI elements that were previously hidden/disabled.
        /// </summary>
        private void EnableUI_Elements()
        {
            // Show the tab control now that a file is loaded
            mainTabControl.Visible = true;
            QueueWorkspace();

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
            ShowRawFile(null);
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
                        var fileNode = new TreeNode(displayName)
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
            if (UsesWaWPendingEdits || IsMw2Ps3Open)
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
            if (!node.IsMedia) return;
            using var viewer = new RawFileImageViewerForm(node);
            viewer.ShowDialog(this);
        }

        /// <summary>
        /// Handles actions after selecting a new TreeView node, loading the corresponding file content.
        /// </summary>
        private void filesTreeView_AfterSelect(object? sender, TreeViewEventArgs e)
        {
            _previousSelectedNode = e.Node;
            ShowRawFile(e.Node?.Tag as RawFileNode);
        }

        private void ShowRawFile(RawFileNode? node)
        {
            QueueWorkspace();
            bool isScript = WaWScriptDocument.IsScript(node?.FileName);
            HideScriptTools(keepAssistant: isScript && _assistant is { Busy: false });
            bool script = WaWFeatures.ScriptTools && isScript;
            ThemeManager.SetScriptMode(textEditorControlEx1, script);
            _rawImagePreview?.Dispose();
            _rawImagePreview = null;
            var image = node is { IsMedia: true } ? node : null;
            textEditorControlEx1.TextChanged -= textEditorControlEx1_TextChanged;
            try
            {
                textEditorControlEx1.IsReadOnly = WaWFeatures.FixedLayout && !UsesWaWPendingEdits;
                textEditorControlEx1.Visible = image == null;
                textEditorControlEx1.SetTextAndRefresh(image != null ? string.Empty : node?.RawFileContent ?? string.Empty);
            }
            finally
            {
                textEditorControlEx1.TextChanged += textEditorControlEx1_TextChanged;
            }
            if (image != null)
            {
                _rawImagePreview = new RawFileImagePreview(image);
                splitContainer1.Panel2.Controls.Add(_rawImagePreview);
            }
            if (script) ShowScriptTools(node!);
            UpdateAssistantToolbar(node);
            RefreshSelectionStatus();
        }

        private void RefreshSelectionStatus()
        {
            var raw = mainTabControl.SelectedTab == rawFilesPage ? filesTreeView.SelectedNode?.Tag as RawFileNode : null;
            bool text = raw is { IsMedia: false };
            checkSyntaxToolStripMenuItem.Enabled = text;
            compressCodeToolStripMenuItem.Enabled = formatCodeToolStripMenuItem.Enabled =
                removeCommentsToolStripMenuItem.Enabled = text && !textEditorControlEx1.IsReadOnly;

            selectedFileCurrentSizeStatusLabel.Visible = raw != null;
            if (raw != null)
            {
                selectedItemStatusLabel.Text = text && textEditorControlEx1.IsReadOnly
                    ? $"{raw.FileName} · Read-only (incomplete asset ranges)" : raw.FileName;
                selectedItemStatusLabel.Visible = selectedFileMaxSizeStatusLabel.Visible = true;
                UIManager.UpdateRawFileSizes(selectedFileMaxSizeStatusLabel, selectedFileCurrentSizeStatusLabel,
                    raw, CanResizeWaWRawFile(raw), WaWRawAllocation(raw));
                if (WaWFeatures.FixedLayout && UsesWaWPendingEdits)
                    selectedFileMaxSizeStatusLabel.Text += CanResizeWaWRawFile(raw) ? " · Resizable" : " · Fixed size";
                return;
            }

            selectedFileMaxSizeStatusLabel.ToolTipText = string.Empty;
            string? name = null, count = null;
            if (mainTabControl.SelectedTab == menuFilesTabPage)
            {
                if (_selectedMenuDef is { } menu)
                {
                    name = menu.ReferenceTarget is { } reference ? $"Menu reference: {reference}" : $"Menu: {menu.Name}";
                    if (_menuPreview?.Menu is { } definition) count = $"Items: {definition.ItemCount}";
                }
                else if (_selectedMenuList is { } list)
                {
                    name = $"MenuList: {list.Name}";
                    count = $"Menus: {list.Menus.Count}";
                }
            }
            selectedItemStatusLabel.Text = name ?? string.Empty;
            selectedItemStatusLabel.Visible = name != null;
            selectedFileMaxSizeStatusLabel.Text = count ?? string.Empty;
            selectedFileMaxSizeStatusLabel.Visible = count != null;
        }

        /// <summary>
        /// Handles text changes in the editor, marking the content as unsaved.
        /// </summary>
        private void textEditorControlEx1_TextChanged(object? sender, EventArgs e)
        {
            if (textEditorControlEx1.IsReadOnly) return;
            if (filesTreeView.SelectedNode?.Tag is RawFileNode { IsMedia: false } selectedNode)
            {
                // Update the RawFileContent in memory
                selectedNode.RawFileContent = textEditorControlEx1.Text;
                if (selectedNode == _activeScript) ScriptChanged();
                // Mark the file as having unsaved changes (dirty)
                if (UsesWaWPendingEdits)
                {
                    selectedNode.HasUnsavedChanges = !string.Equals(selectedNode.RawFileContent,
                        Encoding.UTF8.GetString(selectedNode.RawFileBytes), StringComparison.Ordinal);
                    UpdateWaWSaveState(selectedNode);
                }
                else
                {
                    selectedNode.HasUnsavedChanges = true;
                    _hasUnsavedChanges = true;
                    QueueWorkspace();
                }

                RefreshSelectionStatus();
            }
        }

        /// <summary>
        /// Saves the current Fast File, recompressing it.
        /// Patches changes in place to preserve all assets.
        /// Only rebuilds zone when injecting files or increasing sizes.
        /// </summary>
        private void saveFastFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_member != null) { SaveProject(); return; }
            if (_openedFastFile == null)
            {
                MessageBox.Show("No Fast File is currently opened.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (UsesWaWPendingEdits || WaWFeatures.FixedLayout)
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
                                $"Saved {string.Join(" and ", changes)}." +
                                (_openedFastFile.IsFromZoneFile ? "" : "\nReopened FastFile matches the prepared zone."),
                                "Saved",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Asterisk);

                // Reset dirty flags after successful save
                _hasUnsavedChanges = false;
                _directZoneValueEdits = 0;
                _localizeNeedsRebuild = false;
                _mw2LocalizedTextChanged = false;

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
                saveFileDialog.Title = _member == null ? "Save Fast File As" : "Build active FastFile to a separate copy";
                saveFileDialog.FileName = Path.GetFileName(_openedFastFile.FfFilePath);

                if (saveFileDialog.ShowDialog() == DialogResult.OK)
                {
                    if (UsesWaWPendingEdits || WaWFeatures.FixedLayout)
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

                        SaveAppliedChanges(result, writeFastFile: true, destination: newFilePath);

                        // Build save message
                        var changes = new List<string>();
                        if (result.RawFileChangeCount > 0) changes.Add($"{result.RawFileChangeCount} raw file(s)");
                        if (result.MenuChangeCount > 0) changes.Add($"{result.MenuChangeCount} menu(s)");
                        if (result.LocalizeChangeCount > 0) changes.Add("localize entries");
                        if (result.OtherChangeCount > 0) changes.Add($"{result.OtherChangeCount} value edit(s)");
                        if (result.EntityTextPatches.Count > 0) changes.Add("entity positions");
                        if (result.MapBinaryPatches.Count > 0) changes.Add("map lighting and routes");
                        string saveMessage = changes.Count > 0
                            ? $"Patched {string.Join(" and ", changes)}."
                            : "No changes to save.";

                        MessageBox.Show($"Fast File saved to:\n\n{newFilePath}\n\n{saveMessage}\nReopened FastFile matches the prepared zone.",
                                        "Saved",
                                        MessageBoxButtons.OK,
                                        MessageBoxIcon.Asterisk);

                        // Reset dirty flags after successful save
                        _hasUnsavedChanges = false;
                        _directZoneValueEdits = 0;
                        _localizeNeedsRebuild = false;
                        _mw2LocalizedTextChanged = false;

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
        private bool IsMw2Ps3Open => _openedFastFile is
            { IsMW2File: true, IsPC: false, IsXbox360: false, IsWii: false };

        private class ApplyChangesResult
        {
            public bool Success { get; set; } = true;
            public int RawFileChangeCount { get; set; }
            public Dictionary<int, byte[]> Mw2RawFiles { get; } = new();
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

        private void SaveAppliedChanges(ApplyChangesResult result, bool writeFastFile, string? destination = null)
        {
            var file = _openedFastFile;
            var zone = file.OpenedFastFileZone;
            destination ??= file.FfFilePath;
            if (writeFastFile && SamePath(file.ZoneFilePath, destination))
                throw new InvalidOperationException("Choose a FastFile destination other than the open zone.");
            if (IsMw2Ps3Open && HasPendingMapEdits)
            {
                if (!CanEditIw4Map || _pendingEntityMoves.Count > 1 ||
                    _pendingEntityMoves.Any(p => !CanMoveEntities(p.Value.Source)))
                    throw new InvalidDataException("The loaded map no longer matches the pending edits.");
                var prepared = FastFileLib.Iw4.Iw4MapEditor.Prepare(zone.Data,
                    _pendingEntityMoves.Values.SingleOrDefault().Positions ?? new(),
                    _pendingClips.ToDictionary(p => p.Key, p => p.Value.State), _iw4Placements);
                if (result.Mw2RawFiles.Count > 0)
                    prepared = Mw2Ps3RawFileEditor.Replace(prepared, result.Mw2RawFiles);
                FastFileLib.Iw4.Iw4VerifiedSave.Save(prepared, file.ZoneFilePath, writeFastFile ? destination : null);
                ClearPendingMapEdits();
                RefreshZoneData();
                return;
            }
            if (result.Mw2RawFiles.Count > 0)
            {
                var data = Mw2Ps3RawFileEditor.Replace(zone.Data, result.Mw2RawFiles);
                Mw2Ps3RawFileEditor.Save(data, file.ZoneFilePath, writeFastFile ? destination : null);
                RefreshZoneData();
                return;
            }
            if (result.EntityTextPatches.Count == 0 && result.MapBinaryPatches.Count == 0)
            {
                if (IsMw2Ps3Open && result.OtherChangeCount > 0)
                {
                    FastFileLib.Iw4.Iw4VerifiedSave.Save(zone.Data, file.ZoneFilePath, writeFastFile ? destination : null);
                    return;
                }
                File.WriteAllBytes(file.ZoneFilePath, zone.Data);
                if (writeFastFile)
                    FastFileSave.Save(file.ZoneFilePath, destination, file);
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
                    if (!prior.Select(ZoneRangeBounds).SequenceEqual(verified.Select(ZoneRangeBounds)))
                        throw new InvalidDataException("The edited map did not preserve the verified zone ranges.");
                }
                WaWPs3VerifiedSave.Save(data, file.ZoneFilePath, writeFastFile ? destination : null);
                zone.Data = data;
                if (verified != null)
                    _processResult.WaWAssetRanges = verified;
                ClearPendingMapEdits();
                PrepareMapTabs();
            }
        }

        private static (int, uint, int, int, int, int) ZoneRangeBounds(WaWAssetRange range) =>
            (range.PoolOffset, range.TypeId, range.StartOffset, range.EndOffset, range.BlockStartOffset, range.BlockEndOffset);

        /// <summary>
        /// Applies all pending changes (raw files, menus, localize) to the zone data.
        /// This is the shared logic used by both Save and Save As.
        /// </summary>
        /// <returns>Result indicating success and change counts.</returns>
        private ApplyChangesResult ApplyAllChangesToZone()
        {
            var result = new ApplyChangesResult();
            if (IsMw2Ps3Open) result.OtherChangeCount = _pendingClips.Count + _iw4Placements.Count;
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
            if (filesTreeView.SelectedNode?.Tag is RawFileNode { IsMedia: false, HasUnsavedChanges: true } selectedNode)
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
                    if (node.HasUnsavedChanges && IsMw2Ps3Open)
                    {
                        result.Mw2RawFiles.Add(node.StartOfFileHeader, node.GetContentBytes());
                        result.RawFileChangeCount++;
                        continue;
                    }
                    if (node.HasUnsavedChanges && (IsWaWPs3Open || !string.IsNullOrEmpty(node.RawFileContent)))
                    {
                        byte[] newContent = node.GetContentBytes();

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
                    ApplyMenuFileChangesToZone(_openedFastFile, _menuLists);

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
            if (_hasUnsavedChanges && _localizedEntries != null && _localizedEntries.Count > 0 &&
                (!IsMw2Ps3Open || _mw2LocalizedTextChanged || _localizeNeedsRebuild))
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
                    if (result.Mw2RawFiles.Count != 0 || IsMw2Ps3Open && HasPendingMapEdits)
                        throw new InvalidOperationException("The localized text requires rebuilding. Save raw file or map edits separately.");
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
            result.OtherChangeCount += _directZoneValueEdits;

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
                if (!formatCodeToolStripMenuItem.Enabled || textEditorControlEx1.IsReadOnly) return;
                string source = textEditorControlEx1.Text;
                var raw = filesTreeView.SelectedNode?.Tag as RawFileNode;
                string formatted = WaWScriptDocument.IsScript(raw?.FileName)
                    ? GscFormatter.Format(source)
                    : CodeFormatter.FormatCode(source);
                if (source == formatted) return;

                var area = ScriptArea;
                area.SelectionManager.ClearSelection();
                area.Caret.Position = area.Document.OffsetToPosition(0);
                area.Document.Replace(0, area.Document.TextLength, formatted);
                textEditorControlEx1.Refresh();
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
            if (_activeScript != null)
            {
                RunScriptCommand(ScriptCommand.Check);
                return;
            }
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

                    byte[] record = File.ReadAllBytes(selectedFilePath);
                    var raw = RawFileScanner.TryParseAt(record, 0, _openedFastFile.GameVersionEnum, _openedFastFile.IsPC);

                    string rawFileNameFromHeader;
                    byte[] rawFileContent;
                    int newFileMaxSize;

                    if (raw != null && raw.EndOffset == record.Length)
                    {
                        var newRawFileNode = RawFileParser.ToRawFileNode(raw);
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
                        rawFileContent = record;
                        newFileMaxSize = rawFileContent.Length;
                    }

                    if (IsMw2Ps3Open)
                    {
                        SaveMw2RawChange(zone =>
                        {
                            var matches = _rawFileNodes.Where(n => string.Equals(n.FileName.Replace('\\', '/'), rawFileNameFromHeader.Replace('\\', '/'),
                                StringComparison.OrdinalIgnoreCase)).ToArray();
                            if (matches.Length > 1)
                                throw new InvalidDataException("Multiple raw files have this name. Select the specific record in the editor.");
                            string action = matches.Length == 0 ? "Add" : "Replace";
                            if (MessageBox.Show(this, $"{action} '{rawFileNameFromHeader}' and save immediately?",
                                    "Inject raw file", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                                return null;
                            return matches.Length == 0
                                ? Mw2Ps3RawFileEditor.Add(zone, rawFileNameFromHeader, rawFileContent)
                                : Mw2Ps3RawFileEditor.Replace(zone,
                                    new Dictionary<int, byte[]> { [matches[0].StartOfFileHeader] = rawFileContent });
                        });
                        return;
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
                                if (CanChangeWaWLayout())
                                {
                                    if (rawFileContent.Length < existingNode.MaxSize)
                                        Array.Resize(ref rawFileContent, existingNode.MaxSize);
                                    SaveWaWRawResize(WaWPs3RawFileEditor.Replace(_openedFastFile.OpenedFastFileZone.Data,
                                        existingNode.StartOfFileHeader, rawFileContent),
                                        new Dictionary<int, byte[]> { [existingNode.StartOfFileHeader] = rawFileContent });
                                }
                                return;
                            }
                            if (WaWFeatures.FixedLayout)
                            {
                                if (!UsesWaWPendingEdits) throw new InvalidDataException("Cannot inject into a zone with unverified asset ranges.");
                                if (!CanChangeWaWLayout()) return;
                                SaveWaWEdits(null, new Dictionary<int, byte[]> { [existingNode.StartOfFileHeader] = rawFileContent });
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
                        if (CanRebuildWaWPool)
                        {
                            RebuildWaWZone($"Add raw file '{rawFileNameFromHeader}'",
                                builder => builder.AddRawFile(rawFileNameFromHeader, rawFileContent), "rawfile");
                            return;
                        }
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
                    MessageBox.Show($"File '{rawFileName}' was successfully injected and saved to the FastFile.",
                        "Inject Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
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
            if (selectedNode.HasUnsavedChanges)
            {
                MessageBox.Show(this, "Save this file first to export its serialized header, or export content only to include pending edits.",
                    "Unsaved raw file", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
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

        private void SaveMw2RawChange(Func<byte[], byte[]?> prepare)
        {
            if (!CanChangeWaWLayout()) return;
            try
            {
                if (_hasUnsavedChanges) throw new InvalidOperationException("Save pending changes before editing the raw file layout.");
                var data = prepare(_openedFastFile.OpenedFastFileZone.Data);
                if (data == null) return;
                Mw2Ps3RawFileEditor.Save(data, _openedFastFile.ZoneFilePath,
                    _openedFastFile.IsFromZoneFile ? null : _openedFastFile.FfFilePath);
                RefreshZoneData();
                _saveState.Text = "Raw file changes saved and verified";
                _saveState.Visible = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "MW2 raw file", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void PerformRawFileRename()
        {
            RawFileNode selectedNode = GetSelectedRawFileNode();
            if (selectedNode == null)
                return;
            if (IsMw2Ps3Open)
            {
                SaveMw2RawChange(zone =>
                {
                    using var dialog = new RenameDialog(selectedNode.FileName) { Text = "Rename raw file" };
                    if (dialog.ShowDialog(this) != DialogResult.OK || dialog.NewFileName == selectedNode.FileName ||
                        MessageBox.Show(this, $"Rename to '{dialog.NewFileName}' and save now? Script references will keep the old name.",
                            "Rename raw file", MessageBoxButtons.YesNo) != DialogResult.Yes) return null;
                    return Mw2Ps3RawFileEditor.Rename(zone, selectedNode.StartOfFileHeader, dialog.NewFileName);
                });
                return;
            }
            if (CanRebuildWaWPool)
            {
                RenameWaWAsset(selectedNode.StartOfFileHeader, selectedNode.FileName);
                return;
            }

            if (WaWFeatures.FixedLayout && !CanRebuildFromDecodedAssets()) return;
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

            RefreshZoneData();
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
            tagsListView.Columns.Add("Tag (" + _tags.TagEntries.Count + ")", 310);
            tagsListView.Columns.Add("Offset", 100);

            var rows = new List<ListViewItem>(_tags.TagEntries.Count);
            foreach (var entry in _tags.TagEntries)
            {
                string tag = entry.Tag switch { null => "(null)", "" => "(empty)", _ => entry.Tag };
                var lvi = new ListViewItem(showIndexes ? entry.ScriptStringIndex?.ToString() ?? "" : tag);
                if (showIndexes)
                    lvi.SubItems.Add(tag);
                lvi.SubItems.Add(entry.OffsetDec is int offset ? $"0x{offset:X}" : "");

                rows.Add(lvi);
            }

            tagsListView.Items.AddRange(rows.ToArray());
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
                    lvi.ToolTipText = entry.LayoutReadOnly ? "Read-only · Incomplete layout or unresolved string aliases" : "Shared string · Read-only";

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
                        if (menu.SharedMenuPointer.HasValue)
                            label += " (shared reference)";
                        else if (menu.InferredSource != null)
                            label += " (inferred reference)";
                        else if (menu.HasInferredName)
                            label += " (inferred name)";
                        parentNode.Nodes.Add(new TreeNode(label) { Tag = menu });
                    }
                    int missing = menuList.MenuCount - menuList.Menus.Count;
                    if (missing > 0)
                        parentNode.Nodes.Add(new TreeNode(menuList.UnresolvedReferences.Count == missing
                            ? $"+{missing} unresolved menu references" : $"+{missing} menu(s) not located") { Tag = menuList });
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
                _menuDefinitionSource = definition == null ? null : _menuDependencies?.ActiveSource;
                if (menu.ReferenceTarget is { } name && _menuDependencies?.FindMenu(name) is { } external)
                {
                    definition = ReferenceEquals(external.Source.Zone, _menuDependencies.ActiveZone) && definition != null
                        ? definition : external.Menu;
                    _menuDefinitionSource = external.Source;
                }
                _menuPreview.WaWMultiplayer = GetWaWMenuMode();
                _menuPreview.ShowMenu(definition, definition == null ? MissingMenuMessage(menu.ReferenceTarget!) : null);
                PopulateMenuItemSelector(definition);
                PopulateMenuProps(menu);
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
                    int inferred = menuList.Menus.Count(menu => menu.InferredSource != null);
                    AddPropRow("Menus located", (menuList.Menus.Count - inferred).ToString());
                    if (inferred > 0)
                        AddPropRow("Inferred previews", inferred.ToString());
                    foreach (string reference in menuList.UnresolvedReferences)
                        AddPropRow("Unresolved reference", reference);
                    if (menuList.UnresolvedReferences.Count > 0 && e.Node.Parent != null)
                        _menuPreview.ShowMenu(null, "These menu references have no confirmed definition. See slot addresses below.");
                }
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
            RefreshSelectionStatus();
        }

        private void MenuPreview_SelectionChanged(object? sender, EventArgs e)
        {
            if (_menuItemSelector != null && _menuPreview?.Menu is { } previewMenu &&
                _menuItemSelector.Items.Count == previewMenu.Items.Count + 1)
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
                string name = !string.IsNullOrEmpty(item.Text) ? _menuPreview?.DisplayText(item.Text) ?? item.Text
                    : item.PreviewLabel;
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
                AddPropRow("Referenced by", Path.GetFileName(ActiveWaWPath));
                AddPropRow("Reference offset", $"0x{menu.StartOffset:X}");
                if (_menuPreview?.Menu is { } definition)
                {
                    string path = _menuDefinitionSource?.Path ?? ActiveWaWPath;
                    AddPropRow("Defined in", Path.GetFileName(path));
                    AddPropRow("Definition offset", $"0x{definition.StartOffset:X}");
                    AddPropRow("Definition path", path);
                }
                else
                {
                    AddPropRow("Defined in", _menuDependencySearch == null ? "Not found" : "Searching…");
                    if (SuggestedMenuFiles() is { Length: > 0 } suggestions)
                        AddPropRow(MenuSourceLabel(suggestions.Length), string.Join(", ", suggestions));
                }
                return;
            }
            AddPropRow("Name", MenuHasParserPlaceholderName(menu) ? "Unnamed menu" : menu.Name);
            if (menu.SharedMenuPointer is int shared)
                AddPropRow("Shared source (read-only)", $"0x{shared:X8} → zone 0x{menu.StartOffset:X}");
            if (menu.InferredSource != null)
                AddPropRow("Inferred source (read-only)", menu.InferredSource);
            if (menu.HasInferredName) AddPropRow("Name source", "Inferred from shared UI strings");
            AddPropRow("Item slots", menu.ItemCount.ToString());
            if (menu.ItemCount != menu.Items.Count)
                AddPropRow("Items available", menu.Items.Count.ToString());
            AddPropRow("Zone offset", $"0x{menu.StartOffset:X}");
            AddMenuMaterialProperty(menu.Window);
            if (_selectedMenuList?.HasVerifiedRanges == true)
                AddPropRow("Zone end", $"0x{menu.EndOffset:X} (exclusive)");

            if (menu.EditableValues != null)
            {
                bool editable = !WaWFeatures.FixedLayout || UsesWaWPendingEdits &&
                    WaWFixedMenuEdit.CanEdit(_assetCatalog, _processResult.WaWAssetRanges, menu.StartOffset, menu.Name);
                foreach (var v in menu.EditableValues)
                {
                    if (string.Equals(v.Name, "itemCount", StringComparison.OrdinalIgnoreCase))
                        continue;
                    Color? swatch = v.Type == MenuValueType.Color ? ColorFromFloats(v.FloatValues) : null;
                    AddEditableRow(v, swatch, editable);
                }
            }
        }

        /// <summary>Adds a menu-property row backed by an editable <see cref="MenuValue"/> (committing
        /// the Value cell writes it to the zone). The row Tag carries the value so the edit handler
        /// can find it.</summary>
        private void AddEditableRow(MenuValue v, Color? swatch, bool editable)
        {
            int i = _menuPropsGrid!.Rows.Add(v.Name, v.GetDisplayValue());
            var row = _menuPropsGrid.Rows[i];
            row.Tag = v;
            row.Cells[1].ReadOnly = !editable;
            row.Cells[1].ToolTipText = row.Cells[1].ReadOnly ? "Requires a verified local menu definition" :
                "Editable — double-click to change, Enter to commit";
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
            if (row.Cells[1].ReadOnly || row.Tag is not MenuValue mv) return;

            string text = row.Cells[1].Value?.ToString() ?? string.Empty;
            row.Cells[1].ErrorText = "";
            if (text == mv.GetDisplayValue()) return;
            if (WaWFeatures.FixedLayout)
            {
                ApplyFixedMenuValue(row, mv, text);
                return;
            }
            if (mv.ParseValue(text) && _openedFastFile?.OpenedFastFileZone?.Data != null)
            {
                mv.IsModified = true;
                var original = IsWaWPs3Open ? _openedFastFile.OpenedFastFileZone.Data.AsSpan(mv.Offset, mv.Size).ToArray() : null;
                ZoneParsers.MenuDecompiler.ApplyMenuValueChanges(
                    _openedFastFile.OpenedFastFileZone.Data, new List<MenuValue> { mv }, !_openedFastFile.IsPC);
                _hasUnsavedChanges = true;
                if (original != null)
                    TrackWaWBytes(mv.Offset, original, "Menu", $"{_selectedMenuDef?.Name} · {mv.Name}", mv.Type.ToString());
                else
                    _directZoneValueEdits++;

                if (_selectedMenuDef?.Window is { IsIw4: true } window)
                {
                    if (mv.Type == MenuValueType.Rect)
                    {
                        var c = mv.FloatValues;
                        (window.Rect.X, window.Rect.Y, window.Rect.W, window.Rect.H) = (c[0], c[1], c[2], c[3]);
                    }
                    _menuPreview?.Invalidate();
                }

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
                row.Cells[1].ErrorText = "Invalid value. Enter all components as finite numbers.";
                row.Cells[1].Value = mv.GetDisplayValue();
            }
        }

        private void ApplyFixedMenuValue(DataGridViewRow row, MenuValue value, string input)
        {
            var menu = _selectedMenuDef!;
            var platform = WaWFeatures.Target!.Value;
            var parts = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            try
            {
                if (parts.Length != (value.Type == MenuValueType.Int ? 1 : 4))
                    throw new InvalidDataException("Enter one fullScreen value or four components.");
                var components = new float[parts.Length];
                for (int i = 0; i < parts.Length; i++)
                    if (!float.TryParse(parts[i], System.Globalization.NumberStyles.Float, null, out components[i]))
                        throw new InvalidDataException("Enter numeric values separated by spaces.");
                var edit = WaWFixedMenuEdit.Create(platform, menu.StartOffset, menu.Name, value.Name, components);
                if (edit.Offset != value.Offset || edit.Value.Length != value.Size)
                    throw new InvalidDataException("The menu field does not match the loaded layout.");
                var data = _openedFastFile.OpenedFastFileZone.Data.AsSpan(edit.Offset, value.Size);
                var before = data.ToArray();
                edit.Value.CopyTo(data);
                if (value.Type == MenuValueType.Int)
                    menu.Fullscreen = value.IntValue = (int)components[0];
                else
                {
                    if (platform == Platform.Wii && value.Type == MenuValueType.Color)
                        for (int i = 0; i < 4; i++) components[i] = edit.Value[i] / 255f;
                    components.CopyTo(value.FloatValues, 0);
                    if (value.Type == MenuValueType.Rect)
                    {
                        var rect = menu.Window.Rect;
                        (rect.X, rect.Y, rect.W, rect.H) = (components[0], components[1], components[2], components[3]);
                    }
                    else
                    {
                        var color = ColorFromFloats(components);
                        row.Cells[1].Style.BackColor = color;
                        row.Cells[1].Style.ForeColor = color.GetBrightness() < 0.45f ? Color.White : Color.Black;
                    }
                }
                TrackWaWBytes(value.Offset, before, "Menu", $"{menu.Name} · {value.Name}", value.Type.ToString(), menu: edit);
                _menuPreview?.Invalidate();
                row.Cells[1].ErrorText = "";
            }
            catch (InvalidDataException ex)
            {
                row.Cells[1].ErrorText = ex.Message;
            }
            row.Cells[1].Value = value.GetDisplayValue();
        }

        private void PopulateItemProps(ItemDef item)
        {
            if (_menuPropsGrid == null) return;
            _menuPropsGrid.Rows.Clear();
            string typeName = Enum.IsDefined(typeof(ItemType), item.Type) ? ((ItemType)item.Type).ToString() : $"type {item.Type}";
            AddPropRow("Item type", typeName);
            if (item.SlotIndex is int slot) AddPropRow("Item slot", (slot + 1).ToString());
            if (item.HasInferredContent) AddPropRow("Source", "Includes inferred menu references");
            if (item.Iw4Source is { } source)
            {
                if (source.Window?.Background is { Raw: not 0 } material)
                {
                    AddPropRow("Stored material", $"0x{material.Raw:X8}");
                    if (source.InferredBackground is { } candidate)
                        AddPropRow("Inferred material source", $"Zone 0x{candidate.Offset:X}");
                }
                AddPropRow("Window flags", $"0x{source.Window?.StaticFlags:X8}");
                AddPropRow("Owner draw flags", $"0x{source.Window?.OwnerDrawFlags:X8}");
                if (source.FloatExpressions?.Result is { Length: > 0 } expressions)
                    foreach (var expression in expressions)
                        AddStatement($"Float target {(int)expression.Target}", expression.Expression);
                AddStatement("Visibility", source.VisibleExp);
                AddStatement("Disabled", source.DisabledExp);
                AddStatement("Text", source.TextExp);
                AddStatement("Material", source.MaterialExp);

                void AddStatement(string field, FastFileLib.Iw4.ZonePointer<FastFileLib.Iw4.Statement>? pointer)
                {
                    if (pointer == null || pointer.Raw == 0) return;
                    AddPropRow(field + " expression", pointer.Result is { } statement
                        ? pointer.HasSourceSpan ? $"Zone 0x{pointer.SourceOffset:X} · {statement.NumEntries} entries"
                            : $"Shared 0x{pointer.Raw:X8} · {statement.NumEntries} entries"
                        : $"Reference 0x{pointer.Raw:X8}");
                }
            }
            if (item.TextReference is int address) AddPropRow("Text reference", $"0x{address:X8}");
            if (item.UnresolvedText) AddPropRow("Text", "Unresolved shared reference");
            if (item.HasTextExpression) AddPropRow("Text preview", string.IsNullOrEmpty(item.Text)
                ? "Requires game state" : "Static preview");
            if (item.WaWOpenMenu is { } link) AddPropRow("Opens menu", link);
            if (item.Window is { OwnerDraw: not 0 } owner) AddPropRow("Owner draw", owner.OwnerDraw.ToString());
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
                if (_menuDependencies != null && item.Text.StartsWith('@') && _menuDependencies.FindText(item.Text[1..]) == null)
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
            if (_selectedMenuDef == null || WaWFeatures.FixedLayout)
                return;

            // Mark as having unsaved changes
            if (IsWaWPs3Open) _originalMenuText.TryAdd(_selectedMenuDef, _selectedMenuDef.StringContent);
            _selectedMenuDef.HasUnsavedChanges = true;
            _selectedMenuDef.StringContent = menuFilesTextEditor.Text;
            if (IsWaWPs3Open)
            {
                _selectedMenuDef.HasUnsavedChanges = _originalMenuText[_selectedMenuDef] != _selectedMenuDef.StringContent;
                UpdateWaWSaveState(_selectedMenuDef);
                return;
            }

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
        private static void ApplyMenuFileChangesToZone(FastFile? file, IEnumerable<MenuList> menus,
            byte[]? stagedData = null, WaWPs3SavePlan? plan = null)
        {
            if (menus == null || file?.OpenedFastFileZone?.Data == null)
                return;

            byte[] zoneData = stagedData ?? file.OpenedFastFileZone.Data;
            // PC zones store multi-byte values little-endian; console (PS3 / Xbox 360)
            // and Wii are big-endian. The parser reads with the right endianness via
            // FastFile.IsPC, so writes must match — otherwise edited colors/rects/floats
            // get stored byte-swapped and the engine sees garbage values.
            bool isBigEndian = !file.IsPC;

            // Iterate over all menus in all menu lists
            foreach (var menuList in menus)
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
                        if (plan != null)
                            foreach (var value in modifiedValues.Where(v => v.IsModified && v.Type != MenuValueType.String))
                                plan.ExpectBytes(value.Offset, zoneData.AsSpan(value.Offset, value.Size));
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
                            plan?.ExpectBytes(original.Offset, newBytes);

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
            actions.Controls.AddRange([_viewTechSetButton, _techSetBrowse, _techSetStatus]);
            mainTabControl.Selected += async (_, e) =>
            {
                if (e.TabPage == techSetsTabPage || e.TabPage == assetPoolTabPage)
                    await SearchTechSets();
            };
            _techSetBrowse.Click += async (_, _) =>
            {
                using var dialog = new FolderBrowserDialog { Description = "Search for MW2 PS3 FastFiles" };
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    await SearchTechSets(dialog.SelectedPath);
            };
            Disposed += (_, _) => ResetTechSetSearch();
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
            OpenTechSet(asset);
        }

        private async void OpenTechSet(TechSetAsset asset)
        {
            var document = _processResult;
            if (asset.ReferencedName != null && IsMw2Ps3Open)
                await SearchTechSets();
            if (IsDisposed || document == null || document != _processResult) return;
            var localDefinition = asset.ReferencedName is { } target
                ? _techSets.FirstOrDefault(set => set.HasSlotDetails && set.ReferencedName == null &&
                    string.Equals(set.Name, target, StringComparison.OrdinalIgnoreCase))
                : null;
            string? source = null;
            if (IsMw2Ps3Open && localDefinition == null && asset.ReferencedName is { } name)
            {
                if (_techSetResults?.Matches.TryGetValue(name, out var match) == true)
                {
                    localDefinition = Iw4AssetBridge.ToTechSet(match.Definition);
                    source = $"Reference to {name}  ·  Preview from {Path.GetFileName(match.Path)}  ·  " +
                        $"{match.DecodedSlots}/{localDefinition.ActiveTechniqueCount} populated slots decoded  ·  Offsets in source zone";
                }
                else
                    source = $"External reference to {name}. No matching definition found. Use Search folder in TechSets.";
            }
            using var viewer = new TechSetViewerForm(asset, localDefinition, _openedFastFile.OpenedFastFileZone.Data,
                applied: IsWaWPs3Open ? RecordWaWEdit : null, source: source);
            viewer.ShowDialog(this);
        }

        private void PopulateTechSets()
        {
            if (_techSets == null || _techSets.Count == 0)
            {
                mainTabControl.TabPages.Remove(techSetsTabPage); // hide the tab page if there's no data to show
                return;
            }

            _techSetStatus.Visible = _techSetBrowse.Visible = IsMw2Ps3Open && _techSets.Any(t => t.ReferencedName != null);
            bool showSlotDetails = _techSets.Any(t => t.HasSlotDetails);
            bool referencesOnly = _techSets.All(t => t is { NativePlatform: Platform.Xbox360, ReferencedName: not null });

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
            if (showSlotDetails || referencesOnly)
                techSetsListView.Columns.Add("Entry", 140);
            if (!referencesOnly)
            {
                techSetsListView.Columns.Add(showSlotDetails ? "Populated Slots" : "Active Techniques", 120);
                techSetsListView.Columns.Add("World Vert Format", 120);
            }
            techSetsListView.Columns.Add("Start Offset", 100);
            techSetsListView.Columns.Add("End Offset", 100);
            techSetsListView.Columns.Add(showSlotDetails ? "Stored Size" : "Size", 80);
            _viewTechSetButton.Parent!.Visible = showSlotDetails;
            if (!showSlotDetails && !referencesOnly)
                techSetsListView.Columns.Add("Technique List", 400);

            // Loop through each techset.
            foreach (var techSet in _techSets)
            {
                // Create a new ListViewItem with the Name as the main text.
                ListViewItem lvi = new ListViewItem(techSet.Name);

                // Add subitems.
                if (referencesOnly)
                    lvi.SubItems.Add($"External reference to {techSet.ReferencedName}");
                else
                {
                    if (showSlotDetails)
                        lvi.SubItems.Add(techSet.ReferencedName is { } target ? $"Reference to {target}" : "Definition");
                    lvi.SubItems.Add($"{techSet.ActiveTechniqueCount}/{techSet.Techniques.Length}");
                    lvi.SubItems.Add($"0x{techSet.WorldVertFormat:X2}");
                }
                lvi.SubItems.Add($"0x{techSet.StartOffset:X}");
                lvi.SubItems.Add($"0x{techSet.EndOffset:X}");
                int size = techSet.EndOffset - techSet.StartOffset;
                lvi.SubItems.Add($"0x{size:X}");

                if (!showSlotDetails && !referencesOnly)
                    lvi.SubItems.Add(string.Join(", ", techSet.Techniques
                        .Where(technique => technique is { IsPresent: true }).Select(technique => technique.Name)));

                // Store the techset reference for potential selection handling
                lvi.Tag = techSet;

                // Add the ListViewItem to the ListView.
                techSetsListView.Items.Add(lvi);
            }

            // Auto-resize columns to fit header size.
            techSetsListView.AutoResizeColumns(ColumnHeaderAutoResizeStyle.HeaderSize);
            UpdateTechSetMatches();
        }

        private readonly Button _editXAnimTiming = new() { Text = "Edit frame rate…", AutoSize = true, Enabled = false };

        private void InitializeXAnimTiming()
        {
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2) };
            bar.Controls.Add(_editXAnimTiming);
            xAnimsTabPage.Controls.Add(bar);
            xAnimsListView.SelectedIndexChanged += (_, _) =>
                _editXAnimTiming.Enabled = xAnimsListView.SelectedItems.Count == 1 &&
                    xAnimsListView.SelectedItems[0].Tag is WaWAssetRange asset && CanEditWaWTiming(asset);
            _editXAnimTiming.Click += (_, _) =>
            {
                if (xAnimsListView.SelectedItems.Count != 1) return;
                var row = xAnimsListView.SelectedItems[0];
                if (row.Tag is not WaWAssetRange { Animation: { } clip } asset || !CanEditWaWTiming(asset)) return;
                using var dialog = new WaWValueEditDialog($"Animation – {asset.Name}",
                    $"Changes playback speed for all {clip.FrameCount} frames. Events stay at their original frames.",
                    [("Frames per second", clip.FrameRate)], values =>
                    {
                        var current = ApplyWaWTiming(asset, values[0]);
                        row.Tag = current;
                        row.SubItems[2].Text = current.Animation!.FrameRate.ToString("0.0###");
                        row.SubItems[3].Text = $"{current.Animation.Duration:F2}s";
                    });
                dialog.ShowDialog(this);
            };
        }

        private void PopulateXAnims()
        {
            _editXAnimTiming.Visible = IsWaWPs3Open || WaWFeatures.FixedLayout && UsesWaWPendingEdits;
            var verified = _processResult?.WaWAssetRanges.Concat(_processResult.Iw4Previews.Values)
                .Where(range => range.Animation != null).ToArray() ?? [];
            if (verified.Length == 0)
            {
                xAnimsListView.Items.Clear();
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
            xAnimsListView.Columns.Add("Tracks", 100);

            var editableClips = WaWFeatures.FixedLayout
                ? _assetCatalog.Entries.Where(e => e.TypeName == "xanim" && e.Editable).Select(e => e.PoolOffset).ToHashSet()
                : null;
            foreach (var asset in verified)
            {
                var clip = asset.Animation!;
                string name = asset.Name ?? $"XAnim at 0x{asset.StartOffset:X}";
                bool reference = name.StartsWith(',');
                string tracks = reference ? "Reference" : clip.IsEventOnly ? "Events only" :
                    clip.BoneCount > 0 ? "Bone tracks" : clip.HasDelta ? "Delta" : "—";
                var row = new ListViewItem([name, reference ? "—" : clip.FrameCount.ToString(),
                    !reference && clip.Duration.HasValue ? clip.FrameRate.ToString("0.0###") : "—",
                    !reference && clip.Duration is double seconds ? $"{seconds:F2}s" : "—",
                    reference ? "—" : clip.BoneCount.ToString(), reference ? "—" : clip.Loops ? "Yes" : "No",
                    reference ? "—" : clip.HasDelta ? "Yes" : "No",
                    $"0x{asset.StartOffset:X}", $"0x{asset.EndOffset:X}", $"0x{asset.EndOffset - asset.StartOffset:X}", tracks])
                {
                    Tag = asset,
                    ToolTipText = reference ? "External reference. Double-click to find a matching animation in same-platform FastFiles." :
                        clip.IsEventOnly ? "Events only. Double-click to play the event timeline." :
                        "Double-click or press Enter to inspect this animation."
                };
                if (_processResult?.Iw4Previews.Count > 0)
                    row.ToolTipText += "\nMW2 PS3 animation preview is read-only.";
                else if (!reference && !(editableClips?.Contains(asset.PoolOffset) ?? WaWValueEditor.CanEditTiming(asset)))
                    row.ToolTipText += clip.FrameCount == 0 ? "\nA zero-frame clip has no playback rate to adjust."
                        : !UsesWaWPendingEdits ? "\nThe asset walk is incomplete. This clip is read-only."
                        : "\nEditing requires a local clip with matching frame rate and frequency.";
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
            bool inspectOnly = WaWFeatures.FixedLayout && !UsesWaWPendingEdits;
            editWeaponMenuItem.Text = inspectOnly ? "Inspect weapon…" : "Quick Edit...";
            advancedEditWeaponMenuItem.Text = inspectOnly ? "Inspect all fields…" : "Advanced Edit...";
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
            if (WaWFeatures.HasViewer("weapon"))
            {
                weaponsListView.Columns.Add("Start Ammo", 80);
                weaponsListView.Columns.Add("Min Damage", 85);
                weaponsListView.Columns.Add("Melee Damage", 95);
                weaponsListView.Columns.Add("Fire Interval (ms)", 110);
            }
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
                    // Variants with a shared WeaponDef can lack local damage and ammo values.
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
                    lvi.SubItems.Add(weapon.HasVerifiedOffset ? weapon.ImpactName :
                        weapon.Damage >= 0 ? weapon.ImpactType.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.Damage >= 0 ? weapon.InventoryType.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.Damage >= 0 ? weapon.Damage.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.ClipSize >= 0 ? weapon.ClipSize.ToString() : "N/A");
                    lvi.SubItems.Add(weapon.MaxAmmo >= 0 ? weapon.MaxAmmo.ToString() : "N/A");
                }

                if (WaWFeatures.HasViewer("weapon"))
                {
                    lvi.SubItems.Add(weapon.StartingAmmo.ToString());
                    lvi.SubItems.Add(weapon.MinDamage.ToString());
                    lvi.SubItems.Add(weapon.MeleeDamage.ToString());
                    lvi.SubItems.Add(weapon.FireTime.ToString());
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

        private TextBox? _imageFilter;

        private void PopulateImages()
        {
            // Check if we have any images in our processed results.
            if (_images == null || _images.Count <= 0)
            {
                imagesListView.Items.Clear();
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

            bool imageViewer = WaWFeatures.HasViewer("image") || _images.Any(i => i.IsIw4);
            imagesInstructionLabel.Visible = !imageViewer;
            ConfigurePcTextures();
            if (_imageFilter != null)
                _imageFilter.Visible = imageViewer;
            if (imageViewer)
            {
                if (_imageFilter == null)
                {
                    _imageFilter = new TextBox
                    {
                        Dock = DockStyle.Top, AccessibleName = "Filter images",
                        PlaceholderText = "Filter by image, format, storage or source asset. Double-click to preview or export a texture."
                    };
                    _imageFilter.TextChanged += (_, _) => PopulateImageRows();
                    imagesTabPage.Controls.Add(_imageFilter);
                }
                imagesListView.Columns.Add("Name", 290);
                imagesListView.Columns.Add("Format", 92);
                imagesListView.Columns.Add("Resolution", 95);
                imagesListView.Columns.Add("Mips", 50);
                imagesListView.Columns.Add("Faces", 50);
                imagesListView.Columns.Add("Payload", 85);
                imagesListView.Columns.Add("Storage", 80);
                imagesListView.Columns.Add("Header", 90);
                imagesListView.Columns.Add("Pixels", 90);
                imagesListView.Columns.Add("Source asset", 300);
                if (_images.Any(i => i.IsIw4)) imagesListView.Columns.Add("Image role", 100).DisplayIndex = 2;
                else if (WaWFeatures.Target == Platform.PC) imagesListView.Columns.Add("External source", 360);
                if (_imageFilter.TextLength == 0)
                    PopulateImageRows();
                else
                    _imageFilter.Clear();
                return;
            }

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

        private void PopulateImageRows()
        {
            string query = _imageFilter!.Text.Trim();
            imagesListView.BeginUpdate();
            try
            {
                imagesListView.Items.Clear();
                foreach (var image in _images)
                {
                    var data = image.WaWImage;
                    var streamed = image.Iw4StreamLevels?.MaxBy(l => l.ByteCount);
                    string format = data?.FormatName ?? (streamed != null ? FastFileLib.WaWModelImage.Ps3FormatName(image.TextureFormat) : "—");
                    string storage = data?.ExternalSource != null ? "External" :
                        data?.CanLoadExternal == true ? "Needs IWI" :
                        streamed != null ? "Streamed" :
                        image.Name.StartsWith(',') ? "Reference" :
                        data == null || data.UnavailableReason != null ? "Header only" :
                        image.IsStreaming ? "Streamed" : "Inline";
                    if (!storage.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !image.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !format.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        data?.ExternalSource?.Contains(query, StringComparison.OrdinalIgnoreCase) != true &&
                        !image.Iw4Role.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !image.AdditionalData.Contains(query, StringComparison.OrdinalIgnoreCase))
                        continue;
                    bool available = data is { UnavailableReason: null };
                    imagesListView.Items.Add(new ListViewItem([image.Name, format, image.Name.StartsWith(',') ? "—" : image.Resolution,
                        available ? data!.Mips.Count.ToString() : streamed?.MipCount.ToString() ?? "—",
                        available ? data!.FaceCount.ToString() : streamed != null ? image.FaceCount.ToString() : "—",
                        streamed != null || available && data!.ExternalSource == null ? image.FormattedSize : "—",
                        storage,
                        $"0x{image.StartOffset:X}", image.DataOffset < 0 ? "—" : $"0x{image.DataOffset:X}",
                        image.AdditionalData, image.IsIw4 ? image.Iw4Role : data?.ExternalSource ?? "—"]) { Tag = image });
                }
            }
            finally
            {
                imagesListView.EndUpdate();
            }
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
                if (image.IsIw4 && image.WaWImage == null)
                {
                    var levels = image.Iw4StreamLevels!;
                    string text = levels.Count > 0
                        ? "Streamed texture. Pixel data is external.\n\n" + string.Join("\n", levels.Select(l =>
                            $"{l.Width} × {l.Height}    {l.MipCount} mips    {l.ByteCount:N0} bytes" +
                            (l.Range is { } range
                                ? $"\n    Inferred archive {range.ArchiveId}    [0x{range.StoredStart:X}, 0x{range.StoredEnd:X})" +
                                  $"\n    Logical 0x{range.LogicalStart:X}    Skip {range.BlockSkip:N0}    Adds {range.AddedBytes:N0} bytes\n"
                                : "")))
                        : "No supported pixel payload in this zone.";
                    MessageBox.Show(this, text, image.Name);
                    return;
                }
                if (IsWaWPs3Open && image.WaWImage == null)
                {
                    MessageBox.Show(this, "This image has no decoded pixel payload in the current zone.", image.Name);
                    return;
                }
                using var previewForm = image.WaWImage is { } data
                    ? WaWImagePreview.CreateViewer(data, _openedFastFile.OpenedFastFileZone.Data,
                        CanEditWaWImages ? ApplyWaWImageEdit : null)
                    : new ImagePreviewForm(image);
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

            if (weapon.IsStructuredView)
            {
                EditIw4Weapon(weapon);
                return;
            }

            if (WaWFeatures.HasViewer("weapon"))
            {
                EditWaWWeapon(selectedItem, weapon, advanced: true);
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
                    var updatedWeapon = gameDefinition.ParseWeapon(zoneData, weapon.StartOffset);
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

            if (WaWFeatures.HasViewer("weapon"))
            {
                EditWaWWeapon(selectedItem, weapon, advanced: false);
                return;
            }

            if (weapon.IsStructuredView)
            {
                EditIw4Weapon(weapon);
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

        private void EditIw4Weapon(WeaponAsset weapon)
        {
            var zone = _openedFastFile.OpenedFastFileZone.Data;
            try
            {
                using var editor = new Iw4WeaponEditorForm(weapon, zone);
                ThemeManager.ApplyTheme(editor);
                if (editor.ShowDialog(this) != DialogResult.OK || editor.UpdatedWeapon == null) return;
                _weapons[_weapons.IndexOf(weapon)] = Iw4AssetBridge.ToWeaponAsset(editor.UpdatedWeapon, zone);
                _hasUnsavedChanges = true;
                _directZoneValueEdits++;
                PopulateWeapons();
                QueueWorkspace();
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(this, error.Message, "Weapon editing unavailable", MessageBoxButtons.OK, MessageBoxIcon.Information);
                using var viewer = new WeaponDetailForm(weapon);
                ThemeManager.ApplyTheme(viewer);
                viewer.ShowDialog(this);
            }
        }

        private void EditWaWWeapon(ListViewItem item, WeaponAsset weapon, bool advanced)
        {
            var range = _processResult!.WaWAssetRanges.FirstOrDefault(r => r.StartOffset == weapon.StartOffset);
            if (!weapon.HasVerifiedOffset || range.WeaponPreview == null || range.EndOffset != weapon.EndOffset)
            {
                MessageBox.Show(this, "No verified WaW weapon definition was found for this row.", "Weapon");
                return;
            }
            var zone = _openedFastFile.OpenedFastFileZone.Data;
            using var editor = new WaWWeaponEditorForm(zone, range, advanced, () =>
                new WaWWeaponBrowser(range, AnimationSource(zone), CompanionModels(),
                    _recentFiles.Paths.ToArray(), _waWDependencyFolders, RememberAnimationModelSource, OpenWaWMaterialInspector),
                _processResult.WaWAssetRanges, _processResult.WaWStructure, UsesWaWPendingEdits);
            if (!UsesWaWPendingEdits)
            {
                editor.ShowDialog(this);
                return;
            }
            var previous = zone[range.StartOffset..range.EndOffset];
            var originalRange = range;
            if (editor.ShowDialog(this) != DialogResult.OK) return;

            if (editor.UpdatedFixedRanges is { } fixedRanges && editor.UpdatedCatalog is { } catalog)
            {
                _assetCatalog = _processResult.Catalog = catalog;
                _processResult.WaWDependencies = catalog.Dependencies;
                RefreshValueReferences(fixedRanges);
                range = fixedRanges.First(r => r.PoolOffset == range.PoolOffset);
                PopulateDependencyGraph();
            }
            if (editor.UpdatedReferences is { } references)
            {
                foreach (var (field, path) in editor.ChangedLinkSources)
                {
                    var key = (range.PoolOffset, field);
                    if (path == null) _pendingWaWProviders.Remove(key);
                    else _pendingWaWProviders[key] = path;
                }
                RefreshValueReferences(references.AssetRanges, editor.UpdatedStructure);
                range = references.AssetRanges.First(r => r.PoolOffset == range.PoolOffset);
                _processResult.WaWDependencies = WaWAssetDependencies.Read(references);
                PopulateDependencyGraph();
            }
            AssetRecordProcessor.ReadWaWWeapon(zone, range, weapon);
            foreach (var field in editor.Tables.Modified)
            {
                string label = $"{field.Name} · {string.Join(" / ", field.Uses)}";
                TrackWaWBytes(field.WriteOffset, editor.PreviousValues[field.Offset], "Weapon", label,
                    field.Numeric ? "Weapon number" : "Weapon binding", field.Value, editor.Tables.Value(field.Offset),
                    (range.PoolOffset, field.Parent), weaponBindingIndex: field.BindingIndex);
            }
            TrackWaWWeaponEdit(originalRange, range, editor.ChangedFields, previous);
            UpdateWeaponListViewItem(item, weapon);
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
            item.SubItems[6].Text = weapon.HasVerifiedOffset ? weapon.ImpactName : weapon.ImpactType.ToString();
            item.SubItems[7].Text = weapon.InventoryType.ToString();
            item.SubItems[8].Text = weapon.Damage.ToString();
            item.SubItems[9].Text = weapon.ClipSize.ToString();
            item.SubItems[10].Text = weapon.MaxAmmo.ToString();
            if (WaWFeatures.HasViewer("weapon"))
            {
                item.SubItems[11].Text = weapon.StartingAmmo.ToString();
                item.SubItems[12].Text = weapon.MinDamage.ToString();
                item.SubItems[13].Text = weapon.MeleeDamage.ToString();
                item.SubItems[14].Text = weapon.FireTime.ToString();
            }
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
                _stringTablePreview = new StringTableViewer(table, embedded: true, (_, _) => OpenStringTableWindow(table), TableEditor(table));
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
            using var viewer = new StringTableViewerForm(table, TableEditor(table));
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
                _materialsListView.Columns.Add("Uses", 65);
                _materialsListView.ItemActivate += materialsListView_DoubleClick;
                _materialsTabPage.Controls.Add(_materialsListView);
                _materialsSearchBox = new TextBox
                {
                    Dock = DockStyle.Fill, PlaceholderText = "Filter by material, TechSet, source, asset using it, or offset",
                    AccessibleName = "Filter materials"
                };
                _materialsSearchBox.TextChanged += (_, _) => RefreshMaterialsList();
                _materialsTabPage.Controls.Add(CreateMaterialsToolbar(_materialsListView, _materialsSearchBox));
                // The form was already themed before this tab existed, so theme it now (the
                // auto-themer only walks each form once); no-op in light mode.
                UI.ThemeManager.ApplyTheme(_materialsTabPage);
            }

            _exportSelectedMaterials.Visible = _exportShownMaterials.Visible = WaWFeatures.HasViewer("material");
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
            var uses = _processResult?.WaWStructure?.MaterialLinks.Where(link => link.FieldOffset >= 0)
                .ToLookup(link => link.MaterialOffset, link => _processResult.WaWAssetRanges[link.AssetIndex].Name ?? "");
            if (WaWFeatures.FixedLayout && _assetCatalog.MaterialLinks.Count > 0)
                uses = _assetCatalog.MaterialLinks.Where(link => link.FieldOffset >= 0)
                    .ToLookup(link => link.MaterialOffset, link => _assetCatalog.Entries[link.AssetIndex].Body?.Name ?? "");
            _materialsListView.Columns[7].Width = uses?.Count > 0 ? 65 : 0;
            _materialsListView.BeginUpdate();
            try
            {
                _materialsListView.Items.Clear();
                foreach (var mat in _materials ?? [])
                {
                    string offset = $"0x{mat.StartOfFileHeader:X}";
                    var users = mat.WaWDetails == null ? null : uses?[mat.WaWDetails.Offset];
                    if (query.Length != 0 && !mat.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !mat.TechniqueSetName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !mat.AdditionalData.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !offset.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        users?.Any(user => user.Contains(query, StringComparison.OrdinalIgnoreCase)) != true)
                        continue;
                    string name = mat.WaWDetails == null ? mat.Name : mat.Name.TrimStart(',');
                    string techSet = mat.WaWDetails == null ? mat.TechniqueSetName : mat.TechniqueSetName.TrimStart(',');
                    bool external = mat.WaWDetails?.Name?.StartsWith(',') == true;
                    bool showCounts = mat.IsStructuredView && !external;
                    var row = new ListViewItem([name, showCounts ? mat.TextureCount.ToString() : "—",
                        showCounts ? mat.ConstantCount.ToString() : "—",
                        showCounts ? mat.StateBitsCount.ToString() : "—", external ? "Named reference" : techSet,
                        mat.AdditionalData, offset, users?.Count().ToString("N0") ?? "—"]) { Tag = mat };
                    _materialsListView.Items.Add(row);
                }
            }
            finally
            {
                _materialsListView.EndUpdate();
                _exportSelectedMaterials.Enabled = _materialsListView.SelectedItems.Count > 0;
                _exportShownMaterials.Enabled = _materialsListView.Items.Count > 0;
                _exportShownMaterials.Text = $"Export shown ({_materialsListView.Items.Count:N0})…";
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

        private void StageCollisionEntityMove(MapEntsData source, MapEntity entity, Vector3 movedPosition)
        {
            if (IsMw2Ps3Open)
            {
                if (!CanMoveEntities(source) || !source.Entities.Contains(entity))
                    throw new InvalidDataException("This entity does not belong to the loaded map.");
                var moves = new Dictionary<int, string>(_pendingEntityMoves.GetValueOrDefault(source.DataStartOffset).Positions ?? []);
                int index = entity.SourceOffset - source.DataStartOffset;
                if (PendingOrigin(entity, movedPosition) is { } next) moves[index] = next;
                else moves.Remove(index);
                WaWMapEntityOriginEditor.Replace(_openedFastFile.OpenedFastFileZone.Data.AsSpan(source.DataStartOffset, source.DataSize), moves);
            }
            else if (WaWFeatures.FixedLayout)
            {
                var owner = FixedEntityOwner(source);
                if (owner == null || !source.Entities.Contains(entity))
                    throw new InvalidDataException("The selected entity is no longer editable. Reopen the map.");
                var positions = new Dictionary<int, string>(_pendingEntityMoves.GetValueOrDefault(source.DataStartOffset).Positions ?? []);
                int key = entity.SourceOffset - source.DataStartOffset;
                if (PendingOrigin(entity, movedPosition) is { } position) positions[key] = position;
                else positions.Remove(key);
                FixedEntityEdit(source, positions).Prepare(_openedFastFile.OpenedFastFileZone.Data, WaWFeatures.Target!.Value, owner);
            }
            SetPendingOrigin(source, entity, movedPosition);
            MapEditChanged();
            if (_collisionSearchTextBox != null)
                PopulateCollisionEntityTree(_collisionSearchTextBox.Text);
        }

        private static string? PendingOrigin(MapEntity entity, Vector3 point) =>
            WaWMapEntities.TryReadVector(entity.OriginalOrigin, out var original) && original == point
                ? null : FormattableString.Invariant($"{point.X:R} {point.Y:R} {point.Z:R}");

        private void SetPendingOrigin(MapEntsData source, MapEntity entity, Vector3 movedPosition)
        {
            string? position = PendingOrigin(entity, movedPosition);
            entity.Properties["origin"] = position ?? entity.OriginalOrigin!;
            if (!_pendingEntityMoves.TryGetValue(source.DataStartOffset, out var pending))
                _pendingEntityMoves.Add(source.DataStartOffset, pending = (source, new()));
            int key = entity.SourceOffset - source.DataStartOffset;
            if (position == null)
            {
                pending.Positions.Remove(key);
                if (pending.Positions.Count == 0) _pendingEntityMoves.Remove(source.DataStartOffset);
            }
            else pending.Positions[key] = position;
        }


        private Action? _refreshCollisionEdits;

        private TabPage BuildCollisionGeometryTab(WaWAssetRange[] geometry, byte[] zone,
            out Func<int, CollisionMapPreviewControl> selectMap)
        {
            var tab = new TabPage("Geometry");
            var host = new Panel { Dock = DockStyle.Fill };
            tab.Controls.Add(host);
            var preview = CreatePreview(0);
            _refreshCollisionEdits = () => preview.RefreshEdits();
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
                if (CanEditPlayerClips(geometry[index].PoolOffset))
                    control.EnablePlayerClips(geometry[index].CollisionMap!.Value, zone, ClipState, StagePlayerClip);
                host.Controls.Add(control);
                ThemeManager.ApplyTheme(control);
                return control;
            }
        }

        private void ClearMapViews()
        {
            _mapTargets = null;
            _wallSources = null;
            _refreshMapEdits = null;
            _refreshCollisionEdits = null;
            _activateMapTab = null;
            _openMapAsset = null;
            _mapSections.TabPages.Clear();
            _entitySourcePicker = null;
            foreach (var page in new[] { _renderedMapPage, collision_Map_AssetTabPage, _entitiesPage })
                while (page.Controls.Count > 0)
                    page.Controls[0].Dispose();
            _clipMapAsset = null;
            _mapEntsData = null;
            _getCollisionEntityMapAction = null;
            _collisionShowOnMapButton = null;
            _collisionEntityTreeView = null!;
            _collisionPropertyGrid = null!;
            _collisionMaterialsListView = null!;
            _collisionSearchTextBox = null!;
            _collisionMaterialSearchTextBox = null!;
            _collisionStatusLabel = _collisionMaterialStatusLabel = null!;
            _collisionEntityTitle = _collisionEntityOffset = null!;
            _collisionEditEntityButton = null!;
        }

        private void BuildEntitiesTabUI(TabPage tab, (string? Name, MapEntsData Data)[] entitySources, bool hasRenderedMap, bool hasGeometry)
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
                if (hasRenderedMap && hasGeometry)
                {
                    var show = new ToolStripSplitButton("Show on map") { Enabled = false };
                    show.ButtonClick += (_, _) => ShowSelectedEntity(preferRendered: true);
                    show.DropDownItems.Add("Collision Geometry", null, (_, _) => ShowSelectedEntity(preferRendered: false));
                    _collisionShowOnMapButton = show;
                }
                else
                {
                    var show = new ToolStripButton("Show on map") { Enabled = false };
                    show.Click += (_, _) => ShowSelectedEntity(preferRendered: hasRenderedMap);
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
                _entitySourcePicker = sourcePicker;
                foreach (var (name, data) in entitySources)
                    sourcePicker.Items.Add($"{name ?? "Map entities"} (0x{data.DataStartOffset:X})");
                sourcePicker.SelectedIndex = 0;
                sourcePicker.SelectedIndexChanged += (_, _) =>
                {
                    if (sourcePicker.SelectedIndex < 0)
                        return;
                    _mapEntsData = entitySources[sourcePicker.SelectedIndex].Data;
                    if (_clipMapAsset != null) _clipMapAsset.MapEnts = _mapEntsData;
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
            _collisionEditEntityButton = new Button { Anchor = AnchorStyles.Right, AutoSize = true,
                Visible = _mapEntsData?.IsReadOnly != true, Enabled = false,
                Text = WaWFeatures.FixedLayout || IsMw2Ps3Open ? "Move entity" : "Edit entity" };
            _collisionEditEntityButton.Click += (_, _) =>
            {
                if (_mapEntsData == null || _collisionEntityTreeView.SelectedNode?.Tag is not MapEntity entity) return;
                if (!WaWFeatures.FixedLayout && !_mapEntsData.IsReadOnly) ShowMapEntityEditor(entity);
                else if (_mapEntsData != null) EditEntityOrigin(_mapEntsData, entity);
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
            _collisionEditEntityButton.Visible = _mapEntsData != null && (!_mapEntsData.IsReadOnly || CanMoveEntities(_mapEntsData));
            _collisionEditEntityButton.Enabled = entity != null && _mapEntsData != null &&
                (!WaWFeatures.FixedLayout && !_mapEntsData.IsReadOnly || entity.TryGetOrigin(out _) && CanMoveEntities(_mapEntsData));
            if (_collisionShowOnMapButton != null)
            {
                _collisionShowOnMapButton.Enabled = entity != null && _getCollisionEntityMapAction?.Invoke(entity, true) != null;
                if (_collisionShowOnMapButton is ToolStripSplitButton show)
                    show.DropDownItems[0].Enabled = entity != null && _getCollisionEntityMapAction?.Invoke(entity, false) != null;
            }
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
                else if (_mapEntsData?.IsReadOnly == true)
                    return;
                else if (!WaWFeatures.FixedLayout)
                    ShowMapEntityEditor(entity);
                else if (_mapEntsData != null)
                    EditEntityOrigin(_mapEntsData, entity);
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
                    dataGridView.Rows[rowIndex].Cells["Key"].Style.BackColor = ThemeManager.InfoBackground;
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
                    _rightClickedItemText = node.Tag is RawFileNode file ? file.FileName : node.Text;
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
            if (_member != null)
            {
                if (!ConfirmProjectClose()) return;
                ReleaseProject();
                UpdateProjectBar();
                _openedFastFile = null;
                ResetAllViews();
                return;
            }
            if (UsesWaWPendingEdits)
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

        private bool CanRebuildFromDecodedAssets()
        {
            if (WaWFeatures.FixedLayout && (_hasUnsupportedAssets || !CanChangeWaWLayout()))
            {
                if (_hasUnsupportedAssets)
                    MessageBox.Show(this, "Rebuilding this zone would discard assets. Edit existing allocations instead.",
                        "Rebuild unavailable", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (_canRebuildFromDecodedAssets) return true;
            MessageBox.Show("The asset table, raw files or localized strings could not be fully decoded. " +
                "Rebuilding could discard data. Check Asset Pool → Coverage.",
                "Rebuild unavailable", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        private bool RebuildZoneWithCurrentData()
        {
            if (_openedFastFile == null || !CanRebuildFromDecodedAssets())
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
            if (wouldAdd > 0 && _hasUnsupportedAssets && !UsesWaWPendingEdits)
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
                    if (UsesWaWPendingEdits)
                    {
                        if (WaWLocalizeEditError(existing, text, WaWFeatures.Target, CanResizeWaWLocalizedText) != null)
                        {
                            skipped++;
                            continue;
                        }
                        TrackLocalizedText(existing, text);
                    }
                    existing.LocalizedText = text;
                    updated++;
                }
                else
                {
                    if (UsesWaWPendingEdits)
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
                _localizeNeedsRebuild = !UsesWaWPendingEdits;
                UpdateWaWSaveState();
            }

            string status = $"Import complete.\nUpdated: {updated}\nAdded: {added}\nSkipped: {skipped}";
            if (readOnly > 0)
                status += $"\nShared strings kept read-only: {readOnly}";
            if (UsesWaWPendingEdits && skipped > 0)
                status += CanResizeWaWLocalizedText
                    ? "\nOnly existing, editable keys with valid Latin-1 text can be imported."
                    : "\nWaW imports update existing strings that fit their text allocation.";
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
            string? newText = PromptForLocalizeEdit(currentKey, entry.DisplayText, entry.IsReadOnlyText,
                UsesWaWPendingEdits && WaWFeatures.FixedLayout ? entry : null);
            if (newText == null)
                return;
            if (string.Equals(entry.LocalizedText, newText, StringComparison.Ordinal))
                return;
            if (UsesWaWPendingEdits)
            {
                if (IsWaWPs3Open && !entry.IsReadOnlyText && newText.Length > entry.KeyStartOffset - entry.StartOfFileHeader - 9)
                {
                    RebuildWaWZone($"Expand localized text for '{currentKey}'",
                        builder => builder.SetLocalizedValue(entry.StartOfFileHeader, newText));
                    return;
                }
                if (WaWLocalizeEditError(entry, newText, WaWFeatures.Target, CanResizeWaWLocalizedText) is { } error)
                {
                    MessageBox.Show(this, error, "Localize Edit", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                TrackLocalizedText(entry, newText);
            }

            if (IsMw2Ps3Open) _mw2LocalizedTextChanged = true;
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

        private string? PromptForLocalizeEdit(string key, string currentText, bool readOnly, LocalizedEntry? native = null, bool structural = false)
        {
            int originalLength = native == null ? currentText.Length : native.KeyStartOffset - native.StartOfFileHeader - 9;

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

            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(455, 320), Width = 80 };
            void UpdateCharCount()
            {
                int current = textbox.Text.Length;
                if (native != null)
                {
                    string? error = WaWLocalizeEditError(native, textbox.Text, WaWFeatures.Target, CanResizeWaWLocalizedText);
                    ok.Enabled = error == null;
                    charCountLabel.AutoSize = false;
                    charCountLabel.Size = new Size(435, 44);
                    charCountLabel.ForeColor = error == null ? ThemeManager.Text : ThemeManager.Error;
                    string mode = CanResizeWaWLocalizedText ? "Resizes on save" : "Fixed size · Shorter text is padded";
                    charCountLabel.Text = error ?? $"{current:N0} bytes  ·  Original {originalLength:N0} bytes  ·  {mode}";
                    return;
                }
                if (structural)
                {
                    bool valid = !textbox.Text.Any(c => c == 0 || c > 255);
                    ok.Enabled = valid;
                    charCountLabel.Text = valid ? $"{current:N0} bytes · Saves after confirmation" : "Use Latin-1 text without embedded NULs.";
                    charCountLabel.ForeColor = valid ? ThemeManager.Text : ThemeManager.Error;
                    return;
                }
                string status = current > originalLength ? " (will rebuild zone)" :
                               current < originalLength ? " (will pad with spaces)" : "";
                charCountLabel.Text = $"Characters: {current} / Original: {originalLength}{status}";
                charCountLabel.ForeColor = current > originalLength ? ThemeManager.Error : ThemeManager.Text;
            }

            textbox.TextChanged += (s, e) => UpdateCharCount();
            if (readOnly)
                charCountLabel.Text = native?.LayoutReadOnly == true ? "Unverified layout · Read-only" : "Shared string · Read-only";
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
        /// Populates the Asset Pool from the same catalog as the hex viewer and file report.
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

            int totalAssets = _assetCatalog.Total.Total;
            var verifiedRanges = _processResult?.WaWAssetRanges ?? [];
            int verifiedEnd = _processResult?.WaWVerifiedEndOffset ?? 0;
            bool hasWaWRangeVerification = WaWFeatures.ConsoleDefinitions;

            // Columns for the list view
            assetPoolListView.Columns.Add($"Index", 60);
            assetPoolListView.Columns.Add("Asset Type", 120);
            assetPoolListView.Columns.Add("Pool Offset", 90);
            assetPoolListView.Columns.Add("Data Start", 90);
            assetPoolListView.Columns.Add("End (exclusive)", 100);
            assetPoolListView.Columns.Add("Size", 70);
            assetPoolListView.Columns.Add("Name", 320);
            assetPoolListView.Columns.Add("Status", 280);
            assetPoolListView.Columns.Add("Coverage", 100);
            assetPoolListView.Columns.Add("Editable", 70);

            // Place the asset pool header info at the top
            var pool = new ListViewItem("--");
            pool.SubItems.Add("ASSET POOL");
            pool.SubItems.Add($"0x{_assetPoolStartOffset:X}");
            pool.SubItems.Add("");
            pool.SubItems.Add($"0x{_assetPoolEndOffset:X}");
            pool.SubItems.Add($"0x{(_assetPoolEndOffset - _assetPoolStartOffset):X}");
            uint declaredAssets = _openedFastFile.OpenedFastFileZone.AssetCount;
            _assetPoolSummary = declaredAssets != totalAssets
                ? $"{totalAssets:N0} records read of {declaredAssets:N0} declared"
                : $"{_assetCatalog.Total.Verified:N0} of {totalAssets:N0} asset ranges verified";
            pool.SubItems.Add(_assetPoolSummary);
            uint declaredBlockSize = _openedFastFile.OpenedFastFileZone.BlockSizeLarge;
            int blockCursor = _processResult?.WaWVerifiedEndBlockOffset ?? 0;
            bool blockSizeDiffers = hasWaWRangeVerification && verifiedRanges.Count == declaredAssets &&
                verifiedEnd > 0 && blockCursor != declaredBlockSize;
            var firstUnverified = _assetCatalog.Entries.FirstOrDefault(e => !e.Verified);
            pool.SubItems.Add(blockSizeDiffers ? "Block 4 size differs from header" :
                firstUnverified == null ? "" : $"First unverified #{firstUnverified.Index + 1} ({firstUnverified.TypeName})");
            if (blockSizeDiffers)
                pool.ToolTipText = $"Block 4 cursor: 0x{blockCursor:X}. Header size: 0x{declaredBlockSize:X}.";
            pool.Font = new System.Drawing.Font(assetPoolListView.Font, System.Drawing.FontStyle.Bold);
            var rows = new List<ListViewItem>(totalAssets + 1) { pool };

            _allAssetPoolItems.Clear();
            var byOffset = verifiedRanges.ToDictionary(range => range.PoolOffset);
            var iw4TechSets = IsMw2Ps3Open ? _techSets?.ToDictionary(t => t.StartOffset) : null;
            foreach (var asset in _assetCatalog.Entries)
            {
                var body = asset.Body;
                var lvi = new ListViewItem(new[]
                {
                    (asset.Index + 1).ToString(), asset.TypeName, $"0x{asset.PoolOffset:X}",
                    body == null ? "—" : $"0x{body.StartOffset:X}",
                    body == null ? "—" : $"0x{body.EndOffset:X}",
                    body == null ? "—" : $"0x{body.EndOffset - body.StartOffset:X}",
                    asset.DisplayName, asset.Detail, asset.Level.ToString(), asset.Editable ? "Yes" : "—"
                })
                {
                    Tag = body?.Name,
                    ToolTipText = $"{body?.Name ?? asset.TypeName}\n{asset.Detail}"
                };
                if (body == null)
                    lvi.ForeColor = SystemColors.GrayText;
                else if (asset.TypeName == "techset" && iw4TechSets?.TryGetValue(body.StartOffset, out var techSet) == true)
                {
                    lvi.Tag = techSet;
                    lvi.ToolTipText += "\nDouble-click or press Enter to inspect slots.";
                }
                else if (_processResult != null && _processResult.Iw4Previews.TryGetValue(asset.PoolOffset, out var media))
                {
                    lvi.Tag = media;
                    if (media.LightDefinition != null && media.UnresolvedNamePointer is uint shared)
                    {
                        lvi.SubItems[6].Text = $"{media.Name} (inferred)";
                        lvi.ToolTipText += $"\nInferred definition name from 0x{shared:X8}.";
                    }
                    if (media.LightDefinition?.AttenuationName is { } attenuation && attenuation.StartsWith(','))
                        lvi.ToolTipText += $"\nExternal attenuation image {attenuation[1..]}";
                    else if (media.LightDefinition == null || media.LightDefinition?.AttenuationImage?.HasPixels == true)
                        lvi.ToolTipText += "\nDouble-click or press Enter to inspect.";
                }
                else if (_processResult != null && asset.TypeName == "col_map_mp" &&
                    _processResult.Iw4Collisions.TryGetValue(body.StartOffset, out var collision))
                {
                    lvi.Tag = collision;
                    lvi.ToolTipText += "\nDouble-click or press Enter to preview collision geometry.";
                }
                else if (_processResult != null && asset.TypeName == "gfx_map" &&
                    _processResult.Iw4Worlds.TryGetValue(body.StartOffset, out var iw4World))
                {
                    lvi.Tag = iw4World;
                    lvi.ToolTipText += "\nDouble-click or press Enter to preview the map.";
                }
                else if (_processResult != null && asset.TypeName == "xmodel" &&
                    _processResult.Iw4Models.TryGetValue(body.StartOffset, out var iw4Model))
                {
                    lvi.Tag = iw4Model;
                    lvi.ToolTipText += "\nDouble-click or press Enter to inspect.";
                }
                else if (_processResult?.Iw4Details.TryGetValue(asset.PoolOffset, out var definition) == true)
                {
                    lvi.Tag = definition;
                    lvi.ToolTipText += "\nDouble-click or press Enter to inspect decoded fields.";
                }
                else if (byOffset.TryGetValue(asset.PoolOffset, out var range) && range.TypeId == asset.TypeId)
                {
                    lvi.Tag = range;
                    if (range.Sound != null && range.UnresolvedNamePointer is uint address)
                        lvi.SubItems[6].Text = $"Shared name 0x{address:X8}";
                    if (range.PrimaryLights != null || range.LightDefinition?.AttenuationImage?.HasPixels == true ||
                        range.CollisionMap.HasValue || range.Model != null || range.Effect != null || range.Image != null ||
                        range.ImpactEffects != null || range.Font != null || range.Sound != null || range.SoundDriverGlobals != null ||
                        range.Destructible != null || range.TopLevelPhysics != null || range.Shader != null ||
                        range.PackIndex != null || range.ModelPieces != null || range.LoadedSound != null ||
                        range.Material is { Details: not null } || range.Animation != null)
                        lvi.ToolTipText += "\nDouble-click or press Enter to inspect.";
                }
                _allAssetPoolItems.Add((asset, lvi));
                rows.Add(lvi);
            }

            assetPoolListView.Items.AddRange(rows.ToArray());

            ResetAssetPoolFilters();
            UpdateTechSetMatches();
        }

        private bool ViewSelectedAsset()
        {
            return assetPoolListView.SelectedItems.Count == 1 && OpenAssetInspector(assetPoolListView.SelectedItems[0]);
        }

        private bool OpenAssetInspector(ListViewItem row)
        {
            if (_openedFastFile?.OpenedFastFileZone?.Data is not byte[] zone) return false;
            if (row.Tag is TechSetAsset techSet)
            {
                OpenTechSet(techSet);
                return true;
            }
            if (row.Tag is FastFileLib.Iw4.BaseAsset definition)
            {
                using var inspector = new Iw4AssetInspector(definition);
                inspector.ShowDialog(this);
                return true;
            }
            if (row.Tag is FastFileLib.Iw4.CollisionMap collision)
            {
                using var viewerForm = new CollisionMapViewerForm(collision, zone,
                    collision.GetDisplayName ?? $"MW2 PS3 0x{collision.Offset:X}");
                ThemeManager.ApplyTheme(viewerForm);
                viewerForm.ShowDialog(this);
                return true;
            }
            if (row.Tag is FastFileLib.Iw4.Iw4WorldGeometry world && _processResult != null)
            {
                if (_mapSections.TabPages.Contains(_renderedMapPage) && _processResult.Iw4Worlds.Count == 1)
                {
                    OpenMapPage(_renderedMapPage);
                    return true;
                }
                using var viewerForm = new Form { Text = world.Name ?? "Graphics world", Size = new Size(1100, 760),
                    StartPosition = FormStartPosition.CenterParent };
                viewerForm.Controls.Add(new Iw4WorldViewer(world, zone, _processResult.Iw4Models, null, [],
                    LightDefinitions(_processResult.Iw4Previews.Values), sourceFile: _openedFastFile?.FfFilePath)
                    { Dock = DockStyle.Fill });
                ThemeManager.ApplyTheme(viewerForm);
                viewerForm.ShowDialog(this);
                return true;
            }
            if (row.Tag is FastFileLib.Iw4.Iw4ModelGeometry iw4)
            {
                using var dialog = new Form
                {
                    Text = $"XModel – {iw4.DisplayName}", Size = new Size(1050, 730),
                    StartPosition = FormStartPosition.CenterParent
                };
                dialog.Controls.Add(new Iw4ModelViewer(iw4, zone, _openedFastFile?.FfFilePath) { Dock = DockStyle.Fill });
                ThemeManager.ApplyTheme(dialog);
                dialog.ShowDialog(this);
                return true;
            }
            if (row.Tag is not WaWAssetRange range) return false;

            if (WaWFeatures.Target != null && _processResult != null)
            {
                var current = _processResult.WaWAssetRanges.FirstOrDefault(a => a.PoolOffset == range.PoolOffset);
                if (current.StartOffset == range.StartOffset && current.TypeId == range.TypeId) range = current;
            }
            if (_openMapAsset?.Invoke(range) == true) return true;
            using Form? viewer = range.Model is { } model ? new WaWModelViewerForm(range, model, zone, OpenWaWMaterialInspector) :
                range.Image is { } image ? WaWImagePreview.CreateViewer(image, zone, CanEditWaWImages ? ApplyWaWImageEdit : null) :
                range.LightDefinition?.AttenuationImage is { HasPixels: true } attenuation ? WaWImagePreview.CreateViewer(attenuation, zone, CanEditWaWImages ? ApplyWaWImageEdit : null) :
                range.Material is { Details: { } material } ? MakeWaWMaterialInspector(material, zone) :
                range.PrimaryLights != null ? CreatePrimaryLightViewer(range) :
                range.Navigation != null ? CreateNavigationViewer(range) :
                range.CollisionMap.HasValue ? new CollisionMapViewerForm(range, zone) :
                range.Effect != null ? new WaWEffectViewerForm(range, _processResult!.WaWAssetRanges,
                    GetSoundPreviewSource(zone), CanEditWaWEffects ? ApplyWaWEffectEdit : null, IsWaWPs3Open ? RecordWaWEdit : null,
                    CanEditWaWEffects && WaWFeatures.FixedLayout ? ApplyFixedCurves : null, OpenWaWMaterialInspector) :
                range.ImpactEffects is { } impactEffects ? new WaWImpactEffectsViewerForm(range, impactEffects,
                    _processResult!.WaWAssetRanges, GetSoundPreviewSource(zone), OpenWaWMaterialInspector,
                    _processResult.Iw4Details.GetValueOrDefault(range.PoolOffset) as FastFileLib.Iw4.ImpactTable) :
                range.Font is { } font ? new WaWFontViewerForm(range, font, zone) :
                range.Sound != null || range.LoadedSound != null ? new WaWSoundViewerForm(range, GetSoundPreviewSource(zone),
                    apply: WaWFeatures.Target != null && CanEditWaWSound(range) ? ApplyWaWSoundEdit : null) :
                range.Shader is { } shader ? new WaWShaderPassViewerForm(range.Name, shader, _processResult?.WaWTechniques, zone) :
                range.ModelPieces != null || range.PackIndex != null ? WaWStandaloneTables.Create(range) :
                range.SoundDriverGlobals is { } settings ? WaWSoundDriverView.CreateDialog(range, settings) :
                range.Destructible != null ? new WaWDestructibleViewerForm(range, zone, _processResult!.WaWAssetRanges,
                    OpenWaWMaterialInspector, IsWaWPs3Open ? RecordWaWEdit : null,
                    WaWFeatures.Target == Platform.Wii && UsesWaWPendingEdits ? ApplyFixedDestructible : null) :
                range.TopLevelPhysics is { } physicsAsset ? CreatePhysicsViewer(physicsAsset, zone) :
                range.Animation != null ? new WaWXAnimViewerForm(range, AnimationSource(zone),
                    CompanionModels(), _recentFiles.Paths.ToArray(),
                    RememberAnimationModelSource, _waWDependencyFolders) : null;
            if (viewer == null)
                return false;
            viewer.ShowDialog(this);
            return true;
        }

        private WaWXAnimModelSource AnimationSource(byte[] zone) => new(
            _openedFastFile.IsFromZoneFile ? _openedFastFile.ZoneFilePath : _openedFastFile.FfFilePath,
            zone, _processResult?.WaWAssetRanges ?? [], WaWFeatures.Target ?? Platform.PS3,
            _processResult?.Iw4Previews.Count > 0 ? _processResult.Iw4Models : null);

        private void RememberAnimationModelSource(WaWXAnimModelSource source)
        {
            if (_members.Any(m => SamePath(m.File.FfFilePath, source.Path))) return;
            _animationModelSources.RemoveAll(existing => string.Equals(existing.Path, source.Path, StringComparison.OrdinalIgnoreCase));
            _animationModelSources.Insert(0, source);
            // Keep enough zones for separate player, weapon, and viewmodel sources.
            if (_animationModelSources.Count > 3)
                _animationModelSources.RemoveAt(3);
        }

        private WaWSoundPreviewSource GetSoundPreviewSource(byte[] zone)
        {
            if (_soundPreviewSource?.Zone != zone)
                _soundPreviewSource = new WaWSoundPreviewSource(zone, _openedFastFile?.FfFilePath, WaWFeatures.Target ?? Platform.PS3)
                    { IsIw4 = _processResult?.Iw4Previews.Count > 0 };
            return _soundPreviewSource;
        }

        private void AssetPoolFilterChanged(object? sender, EventArgs e)
        {
            string searchText = assetPoolSearchTextBox.Text.Trim();
            string? type = (_assetPoolTypeFilter.SelectedItem as AssetPoolTypeChoice)?.Type;

            // During reset there are no rows to filter.
            if (_allAssetPoolItems.Count == 0)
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
                        MatchesCoverage(item.Entry) &&
                        (type == null || string.Equals(type, item.Entry.TypeName, StringComparison.OrdinalIgnoreCase)) &&
                        MatchesAssetPoolRow(item.Row, searchText))
                    .Select(item => item.Row).ToArray();
                assetPoolListView.Items.AddRange(matches);
                if (headerItem != null)
                    headerItem.SubItems[6].Text = type == null && searchText.Length == 0 && _coverageFilter.SelectedIndex == 0 ? _assetPoolSummary :
                        $"Showing {matches.Length:N0} of {_allAssetPoolItems.Count:N0} assets";
            }
            finally
            {
                assetPoolListView.EndUpdate();
            }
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

                var paths = new RawFileExportPaths(destinationFolder);
                int extracted = 0;
                foreach (var rawFileNode in _rawFileNodes)
                {
                    try
                    {
                        // Replace any forward or backslashes in the file name with underscores to avoid invalid characters
                        string safeFileName = rawFileNode.FileName.Replace("/", "_").Replace("\\", "_");

                        // Construct the destination file path using the sanitized file name
                        string destFilePath = paths.Reserve(safeFileName, rawFileNode.StartOfFileHeader);

                        // Write the raw content bytes to the destination file (no zone headers)
                        File.WriteAllBytes(destFilePath, rawFileNode.GetContentBytes());
                        extracted++;
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Failed to extract {rawFileNode.FileName}: {ex.Message}",
                            "Extraction Error",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Error);
                    }
                }

                MessageBox.Show($"Extracted {extracted} of {_rawFileNodes.Count} raw files.",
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
            // Offsets can move on resize. Preserve the occurrence of a duplicate name.
            var reopen = _documents.OpenDocuments.Select(d => (d.Page.Name, d.Page.Text, Raw: d.Raw?.FileName,
                Occurrence: d.Raw == null ? 0 : _rawFileNodes?.TakeWhile(n => n != d.Raw)
                    .Count(n => n.FileName == d.Raw.FileName) ?? 0)).ToArray();
            var textures = _processResult?.PcTextures;
            ResetAllViews();
            var records = ParseAssetRecords(_openedFastFile);
            records.PcTextures = textures;
            ApplyAssetRecords(records);
            LoadZoneDataToUI();
            // A verified save rereads the zone. Never hold a pre-save asset or disposed page in a document.
            var pages = mainTabControl.TabPages.Cast<TabPage>().Concat(_mapSections.TabPages.Cast<TabPage>()).ToArray();
            foreach (var (name, text, path, occurrence) in reopen)
            {
                var page = pages.FirstOrDefault(p => p.Name == name && p.Text == text);
                var file = path == null ? null : _rawFileNodes?.Where(n => n.FileName == path).ElementAtOrDefault(occurrence);
                if (page != null && (path == null || file != null)) _documents.SelectDocument(new(page, file));
            }
        }

        /// <summary>
        /// Clears out the relevant UI elements, so they can be repopulated cleanly.
        /// </summary>
        private void ResetAllViews(bool keepRecords = false)
        {
            _previousSelectedNode = null;
            // Hide the tab control when no file is loaded
            mainTabControl.Visible = false;
            _documents.RemoveWhere(_ => true);
            _explorer.SetEntries([]);
            QueueWorkspace();
            // Removing dynamic pages can invalidate the cached index of Asset Pool or Logs.
            mainTabControl.SelectedIndex = -1;

            // Clear all list views and tree views
            filesTreeView.Nodes.Clear();
            assetPoolListView.Items.Clear();
            assetPoolListView.Columns.Clear();
            _assetCatalog = FastFileLib.ZoneAssetCatalog.Empty;
            _canRebuildFromDecodedAssets = false;
            _allAssetPoolItems.Clear();
            ClearAssetTabs();
            ClearDependencyGraph();
            ClearDiscoveries();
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
            ClearMapViews();

            // Clear menu files UI
            menuFilesTreeView.Nodes.Clear();
            _selectedMenuList = null;
            _selectedMenuDef = null;
            menuFilesTextEditor.ResetText();
            _pendingCells.Clear();
            _pendingWaWValues.Clear();
            _pendingWaWProviders.Clear();
            _pendingWaWLocalize.Clear();
            _originalMenuText.Clear();
            _pendingWaWRawSizes.Clear();
            ResetEditHistory();
            ClearPendingMapEdits();
            _saveState.Visible = false;
            ResetMenuDependencies();

            // Clear data collections
            RawFileNode.CurrentZone = null!;
            ResetTechSetSearch();
            _processResult = null!;
            _zoneAssetRecords = null!;
            _materialsListView?.Items.Clear();
            if (!keepRecords)
            {
                _menuLists?.Clear();
                _materials.Clear();
                _structuredDataDefs.Clear();
                _rawFileNodes?.Clear();
                _localizedEntries?.Clear();
                _techSets?.Clear();
                _weapons?.Clear();
                _images?.Clear();
                _stringTables?.Clear();
            }
            _tags = null;

            ClearZoneHeader();
            ResetScriptWorkspace();
            ShowRawFile(null);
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
            if (_isLoading) { e.Cancel = true; return; }
            if (_member != null)
            {
                e.Cancel = !ConfirmProjectClose();
                return;
            }
            if (e.CloseReason == CloseReason.UserClosing && UsesWaWPendingEdits)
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
                        if (IsMw2Ps3Open)
                        {
                            saveFastFileToolStripMenuItem_Click(sender, EventArgs.Empty);
                            e.Cancel = _rawFileNodes.Any(n => n.HasUnsavedChanges);
                            return;
                        }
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

        private WaWEditorCapabilities WaWFeatures => WaWEditorCapabilities.For(_openedFastFile);
        private bool IsWaWPs3Open => WaWFeatures.Ps3Layout;
        private bool CanResizeWaWRawFiles => IsWaWPs3Open || WaWFeatures.FixedLayout && _assetCatalog.HasResizableRawFiles;
        private bool CanResizeWaWRawFile(RawFileNode node) => IsWaWPs3Open ||
            WaWFeatures.FixedLayout && _assetCatalog.CanResizeRawFile(node.StartOfFileHeader);
        private bool UsesWaWPendingEdits => IsWaWPs3Open || WaWFeatures.Target is { } target &&
            WaWFixedLayoutSave.Supports(_assetCatalog, target);

        private bool CheckWaWRawResize(RawFileNode? node = null)
        {
            if (node == null ? CanResizeWaWRawFiles : CanResizeWaWRawFile(node)) return true;
            string reason = WaWFeatures.Target == Platform.Xbox360
                ? "Resizing requires a complete Xbox 360 asset walk with verified allocations and references."
                : "Resizing requires verified allocations and references, or an inline raw file at the end of the asset list. Other files must fit their existing allocation.";
            MessageBox.Show(this, reason,
                "Resize unavailable", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        private bool CanChangeWaWLayout()
        {
            if (_member != null)
            {
                MessageBox.Show(this, "This command immediately rebuilds the asset layout. Build a copy and open it outside the project to use this command.",
                    "Project originals are protected", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            if (_menuPropsGrid?.EndEdit() == false)
                return false;
            if (!HasPendingWaWSave)
                return true;
            MessageBox.Show("Save pending changes before modifying the zone layout.", "Unsaved Changes",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        private void SaveWaWRawResize(byte[] data, IReadOnlyDictionary<int, byte[]> replacements)
        {
            SaveWaWZoneChange(data, new WaWPs3SavePlan(_openedFastFile.ZoneFilePath, _assetCatalog, replacements));
        }

        private void SaveWaWZoneChange(byte[] data, WaWPs3SavePlan? plan = null, string? addedType = null)
        {
            var file = _openedFastFile;
            var tab = mainTabControl.SelectedTab;
            string? target = file.IsFromZoneFile ? null : file.FfFilePath;
            int verified = IsWaWPs3Open
                ? WaWPs3VerifiedSave.Save(data, file.ZoneFilePath, target, plan)
                : WaWFixedLayoutSave.Save(data, WaWFeatures.Target!.Value, file.ZoneFilePath, target,
                    new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [], file.IsSigned, target);
            if (addedType != null && _selectedAssetTypes != null)
                _selectedAssetTypes = _selectedAssetTypes.Append(addedType).ToHashSet(StringComparer.OrdinalIgnoreCase);
            RefreshZoneData();
            EnableUI_Elements();
            if (tab != null && mainTabControl.TabPages.Contains(tab))
                mainTabControl.SelectedTab = tab;
            this.SetProgramTitle(_openedFastFile.IsFromZoneFile
                ? $"{_openedFastFile.ZoneFilePath} (Zone File)" : _openedFastFile.FfFilePath);
            _saveState.Text = $"Saved and verified · {verified:N0} asset ranges";
            _saveState.Visible = true;
            StartBootCheck(target ?? file.ZoneFilePath);
        }

        private void increaseFileSizeToolStripMenuItem_Click(object sender, EventArgs e)
        {
            RawFileNode selectedNode = GetSelectedRawFileNode();
            if (selectedNode == null)
                return;
            if (IsMw2Ps3Open)
            {
                SaveMw2RawChange(zone =>
                {
                    if (!selectedNode.IsCompressed || !Mw2Ps3RawFileEditor.CanResize(_assetCatalog, selectedNode.StartOfFileHeader))
                        throw new InvalidOperationException("Only compressed files in the final run of inline raw files can reserve space. Use Inject File to replace content.");
                    using var dialog = new RawFileSizeAdjust
                    {
                        CurrentFileSize = selectedNode.CompressedSize, AllowShrink = true, CompressedAllocation = true
                    };
                    return dialog.ShowDialog(this) == DialogResult.OK
                        ? Mw2Ps3RawFileEditor.ResizeCompressed(zone, new Dictionary<int, int>
                            { [selectedNode.StartOfFileHeader] = dialog.NewFileSize }) : null;
                });
                return;
            }
            if (IsWaWPs3Open || WaWFeatures.FixedLayout)
            {
                if (!CheckWaWRawResize(selectedNode)) return;
                PromptWaWRawSize(selectedNode);
                return;
            }

            if (!CanRebuildFromDecodedAssets()) return;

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

            if (IsMw2Ps3Open)
            {
                SaveMw2RawChange(zone =>
                {
                    var files = _rawFileNodes.Where(n => n.IsCompressed &&
                        Mw2Ps3RawFileEditor.CanResize(_assetCatalog, n.StartOfFileHeader)).ToList();
                    if (files.Count < 2)
                        throw new InvalidOperationException("Transfer requires two compressed files in the final run of inline raw files.");
                    using var dialog = new SpaceTransferForm(files, verifiedOnly: true, compressed: true);
                    if (dialog.ShowDialog(this) != DialogResult.OK) return null;
                    return Mw2Ps3RawFileEditor.ResizeCompressed(zone, new Dictionary<int, int>
                    {
                        [dialog.SelectedDonor.StartOfFileHeader] = dialog.SelectedDonor.CompressedSize - dialog.BytesToTransfer,
                        [dialog.SelectedRecipient.StartOfFileHeader] = checked(dialog.SelectedRecipient.CompressedSize + dialog.BytesToTransfer)
                    });
                });
                return;
            }
            if (WaWFeatures.FixedLayout && !CheckWaWRawResize()) return;
            bool verifiedTransfer = CanResizeWaWRawFiles;
            if (verifiedTransfer && !CanChangeWaWLayout()) return;
            var candidates = WaWFeatures.FixedLayout ? _rawFileNodes.Where(CanResizeWaWRawFile).ToList() : _rawFileNodes;
            if (verifiedTransfer && candidates.Count < 2)
            {
                MessageBox.Show(this, "A transfer requires two resizable raw files.", "Transfer unavailable",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var transferForm = new SpaceTransferForm(candidates, verifiedTransfer))
            {
                if (transferForm.ShowDialog(this) == DialogResult.OK)
                {
                    try
                    {
                        var donor = transferForm.SelectedDonor;
                        var recipient = transferForm.SelectedRecipient;
                        int bytesToTransfer = transferForm.BytesToTransfer;
                        if (verifiedTransfer && WaWFeatures.FixedLayout)
                        {
                            SaveWaWEdits(null, transfer: new Dictionary<int, int>
                            {
                                [donor.StartOfFileHeader] = donor.MaxSize - bytesToTransfer,
                                [recipient.StartOfFileHeader] = checked(recipient.MaxSize + bytesToTransfer)
                            });
                            return;
                        }
                        if (verifiedTransfer)
                        {
                            byte[] transferred = WaWPs3RawFileEditor.Transfer(_openedFastFile.OpenedFastFileZone.Data,
                                donor.StartOfFileHeader, recipient.StartOfFileHeader, bytesToTransfer, out var replacements);
                            SaveWaWRawResize(transferred, replacements);
                            return;
                        }
                        bool useInPlace = transferForm.UseInPlaceTransfer;
                        if (!useInPlace && !CanRebuildFromDecodedAssets()) return;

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

            ShowZoneHex(showAssets: true);
        }

        private void fileReportToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_openedFastFile == null)
            {
                MessageBox.Show("Open a .ff first", "No File Loaded", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var reportForm = new FileReportForm(_openedFastFile, _rawFileNodes, _localizedEntries, _assetCatalog, _processResult?.WaWStructure);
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
                Title = "Open a FastFile or select multiple WaW PS3 FastFiles for a project",
                Multiselect = true,
                Filter = "FastFiles and mod projects|*.ff;*.ffm;*.ffmod|All Files (*.*)|*.*"
            };

            if (openFileDialog.ShowDialog() != DialogResult.OK)
                return;

            if (openFileDialog.FileNames.Length > 1) { await AddMembers(openFileDialog.FileNames); return; }
            if (openFileDialog.FileName.EndsWith(".ffmod", StringComparison.OrdinalIgnoreCase))
            {
                await OpenProject(openFileDialog.FileName);
                return;
            }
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

        // The designer still wires this hidden legacy command. Never reload by scanning bytes.
        private void reloadRawFilesPatternMatchingToolStripMenuItem_Click(object sender, EventArgs e) { }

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
            if (filesTreeView.SelectedNode == null)
            {
                MessageBox.Show("Please select a raw file to delete.", "No Selection", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (CanRebuildWaWPool)
            {
                if (GetSelectedRawFileNode() is { } node)
                    RemoveWaWAsset(node.StartOfFileHeader, node.FileName);
                return;
            }

            // Get the selected raw file
            var rawFileToDelete = filesTreeView.SelectedNode.Tag as RawFileNode;
            string selectedFileName = rawFileToDelete?.FileName ?? filesTreeView.SelectedNode.Text;

            if (rawFileToDelete == null)
            {
                MessageBox.Show($"Could not find raw file: {selectedFileName}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (IsMw2Ps3Open)
            {
                SaveMw2RawChange(zone => MessageBox.Show(this,
                    $"Delete '{selectedFileName}' and save immediately? This cannot be undone.", "Delete raw file",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes
                        ? Mw2Ps3RawFileEditor.Remove(zone, rawFileToDelete.StartOfFileHeader) : null);
                return;
            }
            if (!CanRebuildFromDecodedAssets()) return;
            if (_hasUnsupportedAssets)
            {
                MessageBox.Show("Deleting a raw file would also discard other asset types in this zone.",
                    "Delete unavailable", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
                RefreshZoneData();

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

        private async void openZoneFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using var openFileDialog = new OpenFileDialog
            {
                Title = "Select a Zone File",
                Filter = "Zone Files (*.zone)|*.zone|All Files (*.*)|*.*",
                FilterIndex = 1
            };

            if (openFileDialog.ShowDialog() != DialogResult.OK)
                return;

            await OpenZoneFileFromPathAsync(openFileDialog.FileName);
        }

        /// <summary>
        /// Opens a zone file from the specified path.
        /// </summary>
        /// <param name="zonePath">Path to the .zone file</param>
        private async Task OpenZoneFileFromPathAsync(string zonePath)
        {
            if (_isLoading) return;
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
            ShowLoading("Reading zone file...");
            try
            {
                var file = FastFile.FromZoneFile(zonePath, selectedGameType);
                if (!file.IsValid)
                    throw new InvalidDataException("The zone file could not be validated.");

                await Task.Run(() => file.LoadZone());
                if (IsDisposed) return;

                _openedFastFile = file;
                UIManager.UpdateLoadedFileNameStatusStrip(loadedFileNameStatusLabel, file);
                this.SetProgramTitle(file.ZoneFilePath + " (Zone File)");
                _loadingLabel.Text = "Parsing zone assets...";
                var records = await Task.Run(() => ParseAssetRecords(file));
                if (IsDisposed || _openedFastFile != file || !ReviewAssetGroups(records)) return;
                ShowLoading("Loading data to UI...");
                LoadZoneDataToUI();
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    _openedFastFile = null;
                    ResetAllViews();
                    MessageBox.Show($"Failed to open zone file: {ex.Message}", "Zone Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return;
            }
            finally
            {
                if (!IsDisposed) HideLoading();
            }
            EnableUI_Elements();
            RememberOpenedFile(zonePath);
        }
    }
}
