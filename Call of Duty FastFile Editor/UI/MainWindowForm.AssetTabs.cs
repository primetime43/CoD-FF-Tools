using Call_of_Duty_FastFile_Editor.UI;
using Call_of_Duty_FastFile_Editor.Services;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly Dictionary<TabPage, Action?> _assetTabs = new();
    private WaWSoundPreviewSource? _soundPreviewSource;
    private readonly ComboBox _assetPoolTypeFilter = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 190, DropDownWidth = 210, AccessibleName = "Asset type"
    };
    private ZoneAssetCatalog _assetCatalog = ZoneAssetCatalog.Empty;
    private readonly ComboBox _coverageFilter = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 145, AccessibleName = "Coverage filter",
        Items = { "All coverage", "Verified ranges", "Fully parsed", "Partially parsed", "Unsupported", "Editable" }
    };
    private readonly Button _coverageButton = new() { Text = "Coverage…", AutoSize = true, Anchor = AnchorStyles.Left };
    private string _assetPoolSummary = string.Empty;
    private IReadOnlySet<string>? _selectedAssetTypes;

    private bool ReviewAssetGroups(AssetRecordCollection records)
    {
        HideLoading();
        using var dialog = new AssetSelectionDialog(records, _openedFastFile!);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            SaveCloseFastFileAndCleanUp();
            return false;
        }

        _selectedAssetTypes = dialog.SelectedTypes;
        ApplyAssetRecords(records);
        return true;
    }

    private bool ShowAssetType(string type) => _selectedAssetTypes == null || _selectedAssetTypes.Contains(type);

    private sealed record AssetPoolTypeChoice(string? Type, string Label)
    {
        public override string ToString() => Label;
    }

    private void InitializeAssetPoolFilters()
    {
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 1, Padding = new Padding(3, 0, 3, 0) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        assetPoolSearchPanel.Height = Math.Max(30, _assetPoolTypeFilter.PreferredHeight + 8);
        assetPoolSearchLabel.Text = "Search";
        assetPoolSearchLabel.Anchor = AnchorStyles.Left;
        assetPoolSearchLabel.Margin = new Padding(8, 0, 2, 0);
        assetPoolSearchTextBox.Dock = DockStyle.Fill;
        assetPoolSearchTextBox.MaximumSize = new Size(360, 0);
        assetPoolSearchTextBox.PlaceholderText = "Name or offset";
        assetPoolSearchTextBox.AccessibleName = "Search assets";
        bar.Controls.Add(_assetActionsButton, 0, 0);
        _assetActionsButton.Click += (_, _) => ShowWaWAssetActions();
        bar.Controls.Add(_assetPoolTypeFilter, 1, 0);
        bar.Controls.Add(assetPoolSearchLabel, 2, 0);
        bar.Controls.Add(assetPoolSearchTextBox, 3, 0);
        bar.Controls.Add(_coverageFilter, 4, 0);
        bar.Controls.Add(_coverageButton, 5, 0);
        bar.Controls.Add(_showReferences, 6, 0);
        assetPoolListView.SelectedIndexChanged += (_, _) => UpdateReferenceButton();
        _showReferences.Click += (_, _) => ShowSelectedReferences();
        _coverageButton.Click += (_, _) => ShowAssetCoverage();
        assetPoolSearchPanel.Controls.Add(bar);
        ResetAssetPoolFilters();
    }

    private void ResetAssetPoolFilters()
    {
        _assetActionsButton.Visible = CanRebuildWaWPool || IsMw2Ps3Open;
        var types = _assetCatalog.ByType.Select(group => group.TypeName)
            .Select(type => new AssetPoolTypeChoice(type, AssetTypeFilterLabel(type)))
            .OrderBy(choice => choice.Label, StringComparer.OrdinalIgnoreCase).ToArray();
        _coverageFilter.SelectedIndexChanged -= AssetPoolFilterChanged;
        _coverageFilter.SelectedIndex = 0;
        _coverageFilter.Enabled = _coverageButton.Enabled = types.Length > 0;
        _coverageFilter.SelectedIndexChanged += AssetPoolFilterChanged;
        _assetPoolTypeFilter.SelectedIndexChanged -= AssetPoolFilterChanged;
        assetPoolSearchTextBox.TextChanged -= AssetPoolFilterChanged;
        _assetPoolTypeFilter.Items.Clear();
        _assetPoolTypeFilter.Items.Add(new AssetPoolTypeChoice(null, "All asset types"));
        _assetPoolTypeFilter.Items.AddRange(types);
        _assetPoolTypeFilter.SelectedIndex = 0;
        _assetPoolTypeFilter.Enabled = types.Length > 0;
        assetPoolSearchTextBox.Clear();
        _assetPoolTypeFilter.SelectedIndexChanged += AssetPoolFilterChanged;
        assetPoolSearchTextBox.TextChanged += AssetPoolFilterChanged;
    }

    private bool MatchesCoverage(ZoneAssetEntry entry) => _coverageFilter.SelectedIndex switch
    {
        1 => entry.Verified,
        2 => entry.Level == AssetParseLevel.Full,
        3 => entry.Level == AssetParseLevel.Partial,
        4 => entry.Level == AssetParseLevel.Unsupported,
        5 => entry.Editable,
        _ => true
    };

    private void ShowAssetCoverage()
    {
        using var dialog = new Form
        {
            Text = "Asset coverage", StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
            ClientSize = new Size(820, 530), MinimumSize = new Size(680, 380), Padding = new Padding(12),
            Font = Font, MinimizeBox = false
        };
        var total = _assetCatalog.Total;
        var summary = new Label
        {
            Dock = DockStyle.Top, Height = 54,
            Text = $"{total.Total:N0} pool records    •    {total.Verified:N0} verified ranges    •    {total.Editable:N0} editable\n" +
                "Double-click a count or press Enter to show those assets in the pool. This replaces the current filters."
        };
        var legend = new Label
        {
            Dock = DockStyle.Bottom, Height = 72, Padding = new Padding(0, 8, 0, 0),
            Text = "Full means the reader decoded the contents. Partial includes named references and limited previews.\n" +
                "Unsupported means only the pool record is available. This can happen when an earlier asset stops the reader.\n" +
                "Verified measures byte ranges. Editable means at least one field or payload can be changed."
        };
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, RowHeadersVisible = false, MultiSelect = false,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = SystemColors.Window,
            SelectionMode = DataGridViewSelectionMode.CellSelect, BorderStyle = BorderStyle.FixedSingle,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, GridColor = SystemColors.ControlLight,
            ColumnHeadersHeight = 32, RowTemplate = { Height = 27 }, AccessibleName = "Asset coverage by type"
        };
        foreach (string title in new[] { "Asset type", "Total", "Verified", "Full", "Partial", "Unsupported", "Editable" })
        {
            var column = new DataGridViewTextBoxColumn
            {
                HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable,
                FillWeight = title == "Asset type" ? 190 : title == "Unsupported" ? 125 : 85
            };
            if (grid.Columns.Count > 0)
            {
                column.DefaultCellStyle.Alignment = column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
                column.DefaultCellStyle.Format = "N0";
                column.DefaultCellStyle.Padding = new Padding(0, 0, 8, 0);
            }
            grid.Columns.Add(column);
        }
        foreach (var counts in _assetCatalog.ByType.Prepend(total))
        {
            int i = grid.Rows.Add(counts.TypeName, counts.Total, counts.Verified, counts.Full, counts.Partial,
                counts.Unsupported, counts.Editable);
            var row = grid.Rows[i];
            row.Tag = counts;
            if (i == 0)
            {
                row.Frozen = true;
                row.DefaultCellStyle.BackColor = ThemeManager.InfoBackground;
            }
            else if (!ThemeManager.IsDark && i % 2 == 0) row.DefaultCellStyle.BackColor = Color.FromArgb(246, 248, 250);
            foreach (DataGridViewCell cell in row.Cells)
                if (cell.Value is 0) cell.Style.ForeColor = ThemeManager.Muted;
        }
        grid.CellDoubleClick += (_, e) => DrillDown(e.RowIndex, e.ColumnIndex);
        grid.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || grid.CurrentCell == null) return;
            e.SuppressKeyPress = true;
            DrillDown(grid.CurrentCell.RowIndex, grid.CurrentCell.ColumnIndex);
        };
        dialog.Controls.AddRange([grid, legend, summary]);
        dialog.KeyPreview = true;
        dialog.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) dialog.Close(); };
        dialog.ShowDialog(this);

        void DrillDown(int row, int column)
        {
            if (row < 0 || column < 0 || grid[column, row].Value is 0) return;
            string? type = row == 0 ? null : ((AssetCoverage)grid.Rows[row].Tag!).TypeName;
            assetPoolSearchTextBox.Clear();
            _assetPoolTypeFilter.SelectedItem = _assetPoolTypeFilter.Items.Cast<AssetPoolTypeChoice>().First(c => c.Type == type);
            _coverageFilter.SelectedIndex = Math.Max(0, column - 1);
            dialog.Close();
        }
    }

    internal static string AssetTypeFilterLabel(string type) => type.ToLowerInvariant() switch
    {
        "col_map_mp" => "Collision Maps (MP)",
        "col_map_sp" => "Collision Maps (SP)",
        "col_map" => "Collision Map",
        "com_map" => "Common World",
        "destructibledef" => "Destructibles",
        "fx" => "Effects",
        "font" => "Fonts",
        "game_map_mp" => "Game World (MP)",
        "game_map_sp" => "Game World (SP)",
        "gfx_map" => "Graphics World",
        "image" => "Images",
        "impactfx" => "Impact Effects",
        "lightdef" => "Light Definitions",
        "loaded_sound" => "Loaded Sounds",
        "localize" => "Localize",
        "map_ents" => "Map Entities",
        "material" => "Materials",
        "menu" => "Menu Definitions",
        "menufile" => "Menus",
        "packindex" => "Pack Indexes",
        "pixelshader" => "Pixel Shaders",
        "physpreset" => "Physics Presets",
        "physconstraints" => "Physics Constraints",
        "rawfile" => "Raw Files",
        "scriptfile" => "Compiled Scripts",
        "sound" => "Sounds",
        "snddriverglobals" => "Sound Driver Globals",
        "stringtable" => "String Tables",
        "structureddatadef" => "Struct Data",
        "techset" => "TechSets",
        "vertexshader" => "Vertex Shaders",
        "weapon" => "Weapons",
        "xanim" => "XAnims",
        "xmodel" => "XModels",
        "xmodelpieces" => "Model Pieces",
        _ => type
    };

    private void AssetTabSelected(object? sender, TabControlEventArgs e)
    {
        if (e.TabPage is { } page && _assetTabs.TryGetValue(page, out var activate) && activate != null)
        {
            _assetTabs[page] = null;
            activate();
        }
    }

    private void PopulateAssetTabs()
    {
        string? selectedType = mainTabControl.SelectedTab is { } selected && _assetTabs.ContainsKey(selected)
            ? selected.Name : null;
        ClearAssetTabs();
        if (_openedFastFile?.OpenedFastFileZone?.Data is not byte[] zone)
            return;

        ApplyAssetTabSelection();
        var types = _allAssetPoolItems.GroupBy(item => item.Entry.TypeName, item => item.Row, StringComparer.OrdinalIgnoreCase)
            .Where(group => ShowAssetType(group.Key))
            .OrderBy(group => AssetTypeFilterLabel(group.Key), StringComparer.OrdinalIgnoreCase).ToArray();
        bool hasMenuFiles = types.Any(group => string.Equals(group.Key, "menufile", StringComparison.OrdinalIgnoreCase));
        var usedPages = new HashSet<TabPage>();
        var physics = _processResult?.WaWAssetRanges
            .Where(range => range.PhysicsAssets != null)
            .SelectMany(range => range.PhysicsAssets!.Select(asset => (Range: range, Asset: asset))).ToArray() ?? [];
        AddPhysicsTab("physpreset", physics.Where(entry => entry.Asset is WaWPhysicsPreset).ToArray());
        AddPhysicsTab("physconstraints", physics.Where(entry => entry.Asset is WaWPhysicsConstraints).ToArray());
        foreach (var group in types)
        {
            string type = group.Key.ToLowerInvariant();
            if (type is ("physpreset" or "physconstraints") && mainTabControl.TabPages.ContainsKey(type))
                continue;
            var dedicated = GetDedicatedAssetTab(type, hasMenuFiles);
            if (dedicated != null && _mapSections.TabPages.Contains(dedicated)) continue;
            if (dedicated != null && mainTabControl.TabPages.Contains(dedicated) && usedPages.Add(dedicated))
                continue;

            var rows = group.ToArray();
            if (type == "xmodel")
            {
                var page = CreateXModelsTab(rows, zone, out var activate);
                Register(page, type, activate);
                int animationTab = mainTabControl.TabPages.IndexOf(xAnimsTabPage);
                int poolTab = mainTabControl.TabPages.IndexOf(assetPoolTabPage);
                mainTabControl.TabPages.Insert(animationTab >= 0 ? animationTab + 1 : poolTab, page);
                ThemeManager.ApplyTheme(page);
            }
            else
            {
                var page = new TabPage(AssetTypeFilterLabel(group.Key));
                Register(page, type, () => PopulateAssetListTab(page, rows, type));
                AddAssetTab(page);
            }
        }
        if (_processResult?.Iw4Models.Count > 0 && ShowAssetType("xmodel") &&
            !types.Any(g => string.Equals(g.Key, "xmodel", StringComparison.OrdinalIgnoreCase)))
        {
            var page = CreateXModelsTab([], zone, out var activate);
            Register(page, "xmodel", activate);
            AddAssetTab(page);
        }
        if (selectedType != null && mainTabControl.TabPages.ContainsKey(selectedType))
            mainTabControl.SelectedTab = mainTabControl.TabPages[selectedType];

        void Register(TabPage page, string type, Action activate)
        {
            page.Name = type;
            page.ToolTipText = type;
            _assetTabs.Add(page, activate);
        }

        void AddPhysicsTab(string type, (WaWAssetRange Range, WaWPhysicsAsset Asset)[] entries)
        {
            if (!ShowAssetType(type) || entries.Length == 0)
                return;
            var page = new TabPage(AssetTypeFilterLabel(type));
            Register(page, type, () => PopulatePhysicsListTab(page, entries, zone));
            AddAssetTab(page);
        }
    }

    private void PopulatePhysicsListTab(TabPage page, (WaWAssetRange Range, WaWPhysicsAsset Asset)[] entries, byte[] zone)
    {
        var list = CreateAssetList(("Name", 235), ("Stored in", 255), ("Zone offset", 105), ("Entry", 120));
        list.AccessibleName = page.Text;
        var rows = entries.Select(entry =>
        {
            var (range, asset) = entry;
            string name = asset.Name.Value?.TrimStart(',') ??
                (asset.Name.Pointer == 0 ? "Unnamed" : $"Unresolved name 0x{asset.Name.Pointer:X8}");
            string owner = asset.Offset == range.StartOffset ? "Asset Pool" : range.Name ?? $"0x{range.StartOffset:X}";
            return new ListViewItem([name, owner, $"0x{asset.Offset:X}",
                asset.Name.Value?.StartsWith(',') == true ? "Named reference" : "Definition"])
            {
                Tag = asset,
                ToolTipText = "Double-click or press Enter to inspect this asset."
            };
        }).OrderBy(row => row.Text, StringComparer.OrdinalIgnoreCase).ToArray();
        list.ItemActivate += (_, _) =>
        {
            if (list.SelectedItems.Count == 1 && list.SelectedItems[0].Tag is WaWPhysicsAsset asset)
            {
                var current = _processResult?.WaWAssetRanges.SelectMany(a => a.PhysicsAssets ?? [])
                    .FirstOrDefault(p => p.Offset == asset.Offset) ?? asset;
                using var viewer = CreatePhysicsViewer(current, zone);
                viewer.ShowDialog(this);
            }
        };
        page.Controls.Add(CreateAssetBrowser(rows, list, source => (ListViewItem)source.Clone()));
        ThemeManager.ApplyTheme(page);
    }

    private void ApplyAssetTabSelection()
    {
        bool showRawFiles = _openedFastFile?.IsGhostsFile == true
            ? AssetGroupCoverage.GhostsRawFileTypes.Any(ShowAssetType)
            : ShowAssetType("rawfile");
        if (showRawFiles && !mainTabControl.TabPages.Contains(rawFilesPage))
            mainTabControl.TabPages.Insert(0, rawFilesPage);
        else if (!showRawFiles)
            mainTabControl.TabPages.Remove(rawFilesPage);

        HideUnless(localizeTabPage, "localize");
        HideUnless(menuFilesTabPage, "menufile", "menu");
        HideUnless(techSetsTabPage, "techset");
        HideUnless(xAnimsTabPage, "xanim");
        HideUnless(weaponsTabPage, "weapon");
        HideUnless(imagesTabPage, "image");
        HideUnless(stringTablesTabPage, "stringtable");
        HideUnless(_structDataTabPage, "structureddatadef");
        HideUnless(_materialsTabPage, "material");

        void HideUnless(TabPage? page, params string[] typeNames)
        {
            if (page != null && !typeNames.Any(ShowAssetType))
                mainTabControl.TabPages.Remove(page);
        }
    }

    private void AddAssetTab(TabPage page) =>
        mainTabControl.TabPages.Insert(mainTabControl.TabPages.IndexOf(assetPoolTabPage), page);

    private TabPage? GetDedicatedAssetTab(string type, bool hasMenuFiles) => type switch
    {
        "rawfile" => rawFilesPage,
        "localize" => localizeTabPage,
        "menufile" => menuFilesTabPage,
        "menu" when !hasMenuFiles => menuFilesTabPage,
        "techset" => techSetsTabPage,
        "xanim" => xAnimsTabPage,
        "weapon" => weaponsTabPage,
        "image" => imagesTabPage,
        "stringtable" => stringTablesTabPage,
        "structureddatadef" => _structDataTabPage,
        "material" => _materialsTabPage,
        "col_map" or "col_map_sp" or "col_map_mp" => collision_Map_AssetTabPage,
        "map_ents" => _entitiesPage,
        _ => null
    };

    private void ClearAssetTabs()
    {
        var pages = _assetTabs.Keys.ToArray();
        _assetTabs.Clear();
        foreach (var page in pages)
            page.Dispose();
    }

    private void PopulateAssetListTab(TabPage page, ListViewItem[] rows, string type)
    {
        if (type == "snddriverglobals" && rows.Length == 1 &&
            rows[0].Tag is WaWAssetRange { SoundDriverGlobals: { } settings } asset &&
            asset.Name?.StartsWith(',') != true)
        {
            page.Controls.Add(new WaWSoundDriverView(settings));
            ThemeManager.ApplyTheme(page);
            return;
        }
        var list = CreateAssetList(("Name", 300));
        string[] worldColumns = type switch
        {
            "col_map_mp" when _processResult?.Iw4Collisions.Count > 0 => ["Triangles", "Vertices", "Brushes", "Static models"],
            "gfx_map" => ["Surfaces", "Vertices", "Props", "Lightmaps", "Probes"],
            "game_map_mp" when rows.Any(r => r.Tag is FastFileLib.Iw4.GameWorldMp) => ["Glass pieces", "Glass groups"],
            "game_map_mp" or "game_map_sp" => ["Path nodes", "Active links", "Removed links"],
            "com_map" when _processResult?.Iw4Previews.Count > 0 => ["Active lights", "Light slots"],
            "com_map" => ["Active lights", "Light slots", "Water cells", "Burnable cells"],
            _ => []
        };
        foreach (string column in worldColumns)
            list.Columns.Add(column, 100);
        if (type == "lightdef")
        {
            list.Columns.Add("Attenuation image", 220);
            list.Columns.Add("Sampler", 90);
            list.Columns.Add("Lightmap start", 110);
        }
        else if (type == "fx")
            list.Columns.Add("Emitters", 75);
        else if (type == "impactfx")
            list.Columns.Add("Used slots", 85);
        else if (type == "font")
        {
            list.Columns.Add("Pixel height", 85);
            list.Columns.Add("Glyphs", 75);
        }
        else if (type == "sound")
        {
            list.Columns.Add("Aliases", 75);
            list.Columns.Add("Audio in zone", 150);
        }
        else if (type == "destructibledef")
            list.Columns.Add("Pieces", 75);
        list.Columns.Add("Index", 65);
        list.Columns.Add("Pool offset", 90);
        list.Columns.Add("Data start", 90);
        list.Columns.Add("Data end", 90);
        list.Columns.Add("Size", 75);
        list.Columns.Add("Status", 235);
        list.AccessibleName = page.Text;
        list.DoubleClick += (_, _) => OpenSelected();
        list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && OpenSelected())
                e.SuppressKeyPress = true;
        };
        var browser = CreateAssetBrowser(rows, list, source =>
        {
            var item = new ListViewItem(source.SubItems[6].Text) { Tag = source, ToolTipText = source.ToolTipText };
            if (worldColumns.Length > 0)
            {
                var asset = source.Tag is WaWAssetRange rangeData ? rangeData : default;
                long[] counts = asset switch
                {
                    { GraphicsWorld: { } world } => [world.Surfaces.Count, world.VertexCount, world.Models.Count,
                        world.Lightmaps.Count, world.ReflectionProbes.Count],
                    { Navigation: { } graph } => [graph.Nodes.Count, graph.Nodes.Sum(node => (long)node.DeclaredLinks),
                        graph.Nodes.Sum(node => (long)node.Links.Count(link => link.IsRemoved))],
                    { CommonWorld: { } common } => [asset.PrimaryLights?.Count(l => l.Type != 0) ?? 0,
                        common.LightCount, common.WaterCount, common.BurnableCount],
                    { PrimaryLights: { } lights } => [lights.Count(l => l.Type != 0), lights.Count],
                    _ when source.Tag is FastFileLib.Iw4.GameWorldMp { Glass: { } glass } =>
                        [glass.Pieces.Count, glass.Groups.Count],
                    _ when source.Tag is FastFileLib.Iw4.CollisionMap collision =>
                        [collision.TriangleCount, collision.VertexCount, collision.BrushCount, collision.StaticModelCount],
                    _ when source.Tag is FastFileLib.Iw4.Iw4WorldGeometry map =>
                        [map.SurfaceCount, map.VertexCount, map.PlacementCount, map.Lightmaps, map.Probes],
                    _ => []
                };
                for (int i = 0; i < worldColumns.Length; i++)
                    item.SubItems.Add(i < counts.Length ? counts[i].ToString("N0") : "—");
                if (counts.Length > 0 && !(type == "com_map" && _processResult?.Iw4Previews.Count > 0) &&
                    mainTabControl.TabPages.Contains(_mapEditorPage))
                    item.ToolTipText += "\nDouble-click or press Enter to open the matching map in Map Editor.";
            }
            if (type == "lightdef")
            {
                var definition = source.Tag is WaWAssetRange range ? range.LightDefinition : null;
                string? imageName = definition?.AttenuationName;
                item.SubItems.Add(imageName?.StartsWith(',') == true ? imageName[1..] + " (reference)"
                    : !string.IsNullOrEmpty(imageName) ? imageName
                    : definition is { AttenuationPointer: > 0 } unresolved
                        ? $"Unresolved (0x{unresolved.AttenuationPointer:X8})" : "—");
                item.SubItems.Add(definition is { } light ? $"0x{light.SamplerState:X2}" : "—");
                item.SubItems.Add(definition?.LightmapLookupStart.ToString() ?? "—");
                if (definition?.AttenuationImage?.HasPixels == true)
                    item.ToolTipText += "\nDouble-click to inspect the attenuation image.";
            }
            else if (type == "fx")
                item.SubItems.Add(source.Tag is FastFileLib.Iw4.FxEffectDef fx ? fx.ElemDefs?.Result?.Length.ToString("N0") ?? "—" :
                    source.Tag is WaWAssetRange { Effect: { } effect } range && range.Name?.StartsWith(',') != true
                    ? effect.Elements.Count.ToString("N0") : "—");
            else if (type == "impactfx")
                item.SubItems.Add(source.Tag is WaWAssetRange { ImpactEffects: { } table }
                    ? table.Rows.Sum(row => row.Slots.Count(slot => slot.Pointer != 0)).ToString("N0") : "—");
            else if (type == "font")
            {
                var font = source.Tag is WaWAssetRange range ? range.Font : null;
                var iw4Font = source.Tag as FastFileLib.Iw4.FontAsset;
                item.SubItems.Add(iw4Font?.PixelHeight.ToString() ?? font?.PixelHeight.ToString() ?? "—");
                item.SubItems.Add(iw4Font?.GlyphCount.ToString("N0") ?? font?.GlyphCount.ToString("N0") ?? "—");
            }
            else if (type == "sound")
            {
                var sound = source.Tag is WaWAssetRange asset ? asset.Sound : null;
                item.SubItems.Add(sound?.DeclaredCount.ToString("N0") ?? "—");
                item.SubItems.Add(DescribeAudio(sound));
            }
            else if (type == "destructibledef")
                item.SubItems.Add(source.Tag is WaWAssetRange { Destructible: { } definition }
                    ? definition.DeclaredPieceCount.ToString("N0") : "—");
            foreach (int index in new[] { 0, 2, 3, 4, 5, 7 })
                item.SubItems.Add(source.SubItems[index].Text);
            return item;
        });
        page.Controls.Add(browser);
        if (type == "sound" && _openedFastFile?.OpenedFastFileZone?.Data is byte[] zone &&
            rows.Any(row => row.Tag is WaWAssetRange { Sound: not null }))
            AddSoundExportControls(browser, list, GetSoundPreviewSource(zone));
        ThemeManager.ApplyTheme(page);

        bool OpenSelected() => list.SelectedItems.Count == 1 &&
            list.SelectedItems[0].Tag is ListViewItem source && OpenAssetInspector(source);
    }

    private static string DescribeAudio(WaWSoundAliasList? sound)
    {
        if (sound == null) return "—";
        int clips = 0, previews = 0;
        foreach (var alias in sound.Aliases)
        {
            if (alias.File is not { EmbeddedBytes: > 0 } file) continue;
            if (file.Type == 3) previews++;
            else clips++;
        }
        if (previews > 0 && clips > 0) return $"{clips} full, {previews} partial";
        int streamed = sound.Aliases.Count(a => a.File?.Iw4Stream != null || a.File is { Type: 2, Name.Length: > 0 });
        if (streamed > 0) return clips > 0 ? $"{clips} embedded, {streamed} streamed" : $"{streamed} streamed";
        if (clips > 0) return $"{clips} embedded";
        if (previews > 0) return $"{previews} partial";
        if (sound.Aliases.Count > 0 && sound.Aliases.All(a => a.File?.Name?.StartsWith(',') == true)) return "External reference";
        return sound.Aliases.Count < sound.DeclaredCount || sound.Aliases.Any(a => a.File == null && a.FilePointer != 0)
            ? "Unresolved" : "None";
    }

    private void AddSoundExportControls(Panel browser, ListView list, WaWSoundPreviewSource source)
    {
        list.MultiSelect = true;
        var export = new Button { Text = $"Export selected {source.Extension.ToUpperInvariant()}…", AutoSize = true, Enabled = false };
        var choosePack = new Button { Text = "Choose Sound Pack…", AutoSize = true, Visible = source.SupportsPacks };
        var status = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        bar.Controls.AddRange([export, choosePack, status]);
        browser.Controls.Add(bar);

        list.SelectedIndexChanged += (_, _) => export.Enabled = list.SelectedItems.Count > 0;
        list.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.A)
            {
                foreach (ListViewItem item in list.Items)
                    item.Selected = true;
                e.SuppressKeyPress = true;
            }
        };
        choosePack.Click += (_, _) =>
        {
            using var dialog = source.CreatePackDialog();
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                source.SoundPackPath = dialog.FileName;
                status.Text = Path.GetFileName(dialog.FileName);
            }
        };
        export.Click += async (_, _) =>
        {
            var sounds = list.SelectedItems.Cast<ListViewItem>().Select(item =>
            {
                var row = (ListViewItem)item.Tag!;
                return (row.SubItems[6].Text, row.Tag is WaWAssetRange asset ? asset.Sound : null);
            }).ToArray();
            using var dialog = new FolderBrowserDialog { Description = "Choose a folder for the selected sounds",
                UseDescriptionForTitle = true };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            string folder = dialog.SelectedPath;
            browser.Enabled = false;
            status.Text = "Exporting sounds…";
            try
            {
                var result = await Task.Run(() => WaWSoundExporter.ExportBatch(source, folder, sounds));
                if (!browser.IsDisposed && !IsDisposed)
                    ShowSoundExportResult(folder, result);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                if (!browser.IsDisposed && !IsDisposed)
                    MessageBox.Show(this, ex.Message, "Sound Export", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (!browser.IsDisposed)
                {
                    browser.Enabled = true;
                    status.Text = Path.GetFileName(source.SoundPackPath) ?? "";
                }
            }
        };
    }

    private void ShowSoundExportResult(string folder, WaWSoundExporter.Result result)
    {
        string summary = $"Exported {result.Saved:N0} audio files to {folder}.";
        if (result.Previews > 0)
            summary += $" {result.Previews:N0} contain only the embedded preview.";
        if (result.Issues.Count == 0)
        {
            MessageBox.Show(this, summary, "Sound Export");
            return;
        }

        using var report = new Form { Text = "Sound Export", StartPosition = FormStartPosition.CenterParent,
            Size = new Size(800, 400), MinimumSize = new Size(440, 240), ShowInTaskbar = false };
        var details = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Both, WordWrap = false, AccessibleName = "Sound export results",
            Text = $"{summary}\r\n\r\n{string.Join("\r\n", result.Issues)}" };
        var close = new Button { Text = "Close", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom };
        report.Controls.Add(details);
        report.Controls.Add(close);
        report.CancelButton = close;
        ThemeManager.ApplyTheme(report);
        report.ShowDialog(this);
    }

    private TabPage CreateXModelsTab(ListViewItem[] rows, byte[] zone, out Action activate)
    {
        var page = new TabPage("XModels");
        if (_processResult?.Iw4Models.Count > 0)
        {
            var standalone = rows.Select(r => r.Tag).OfType<FastFileLib.Iw4.Iw4ModelGeometry>().Select(m => m.Offset).ToHashSet();
            var nested = _processResult.Iw4Models.Values.Where(m => !standalone.Contains(m.Offset))
                .Select(m => new ListViewItem([m.DisplayName, $"0x{m.Offset:X}"]) { Tag = m, ToolTipText = $"Embedded XModel at 0x{m.Offset:X}" });
            rows = [.. rows, .. nested];
        }
        var models = CreateAssetList(("Name", 210), ("LODs", 45), ("Surfaces", 60), ("Bones", 55));
        var browser = CreateAssetBrowser(rows, models, source =>
        {
            if (source.Tag is FastFileLib.Iw4.Iw4ModelGeometry iw4)
                return new ListViewItem([iw4.DisplayName, iw4.Lods.Length.ToString(), iw4.SurfaceCount.ToString(),
                    iw4.Bones.ToString()]) { Tag = source, ToolTipText = source.ToolTipText };
            var model = source.Tag is WaWAssetRange range ? range.Model : null;
            return new ListViewItem([
                source.SubItems[6].Text, model?.Lods.Count.ToString() ?? "—",
                model?.Surfaces.Count.ToString() ?? "—", model?.BoneCount.ToString() ?? "—"
            ]) { Tag = source, ToolTipText = source.ToolTipText };
        });

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Width = 720, FixedPanel = FixedPanel.Panel1,
            SplitterDistance = 390, Panel1MinSize = 160, Panel2MinSize = 180
        };
        split.Panel1.Controls.Add(browser);
        page.Controls.Add(split);

        ListViewItem? shown = null;
        int revision = _textureRevision;
        page.VisibleChanged += (_, _) =>
        {
            if (page.Visible && revision != _textureRevision) ShowSelection();
        };
        models.SelectedIndexChanged += (_, _) => ShowSelection();
        activate = () =>
        {
            if (models.SelectedItems.Count == 0 && models.Items.Count > 0)
                models.Items[0].Selected = true;
            ShowSelection();
        };
        return page;

        void ShowSelection()
        {
            var row = models.SelectedItems.Count == 1 ? models.SelectedItems[0].Tag as ListViewItem : null;
            if (ReferenceEquals(row, shown) && split.Panel2.Controls.Count > 0 && revision == _textureRevision)
                return;
            revision = _textureRevision;
            shown = row;
            if (split.Panel2.Controls.Count > 0)
                split.Panel2.Controls[0].Dispose();
            Control detail = row?.Tag is FastFileLib.Iw4.Iw4ModelGeometry iw4
                ? new Iw4ModelViewer(iw4, zone, _openedFastFile?.FfFilePath)
                : row?.Tag is WaWAssetRange { Model: { } model } asset
                ? new WaWModelViewer(asset, model, zone, OpenWaWMaterialInspector)
                : new Label
                {
                    Text = row == null ? "Select a model to preview it." : $"Model preview unavailable.\n{row.SubItems[7].Text}",
                    TextAlign = ContentAlignment.MiddleCenter
                };
            detail.Dock = DockStyle.Fill;
            split.Panel2.Controls.Add(detail);
            ThemeManager.ApplyTheme(detail);
        }
    }

    private static Panel CreateAssetBrowser(ListViewItem[] rows, ListView list, Func<ListViewItem, ListViewItem> createItem)
    {
        var filter = new TextBox { Dock = DockStyle.Top, PlaceholderText = "Filter by name or offset", AccessibleName = "Filter assets" };
        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4) };
        panel.Controls.Add(list);
        panel.Controls.Add(filter);
        filter.TextChanged += (_, _) => RefreshRows();
        RefreshRows();
        return panel;

        void RefreshRows()
        {
            string query = filter.Text.Trim();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                list.Items.AddRange(rows.Where(row => MatchesAssetPoolRow(row, query)).Select(createItem).ToArray());
            }
            finally
            {
                list.EndUpdate();
            }
        }
    }

    private static ListView CreateAssetList(params (string Name, int Width)[] columns)
    {
        var list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true,
            HideSelection = false, MultiSelect = false, ShowItemToolTips = true
        };
        foreach (var (name, width) in columns)
            list.Columns.Add(name, width);
        return list;
    }

    private static bool MatchesAssetPoolRow(ListViewItem row, string query)
    {
        if (query.Length == 0)
            return true;
        string? storedName = row.Tag is WaWAssetRange asset ? asset.Name : row.Tag as string;
        return storedName?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
            row.SubItems.Cast<ListViewItem.ListViewSubItem>()
                .Any(subItem => subItem.Text.Contains(query, StringComparison.OrdinalIgnoreCase));
    }
}
