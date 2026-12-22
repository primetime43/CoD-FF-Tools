using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private TabPage? _xModelsTab;
    private Action? _activateXModels;
    private readonly ComboBox _assetPoolTypeFilter = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 190, DropDownWidth = 210, AccessibleName = "Asset type"
    };
    private string _assetPoolSummary = string.Empty;

    private sealed record AssetPoolTypeChoice(string? Type, string Label)
    {
        public override string ToString() => Label;
    }

    private void InitializeAssetPoolFilters()
    {
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(3, 0, 3, 0) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        assetPoolSearchPanel.Height = Math.Max(30, _assetPoolTypeFilter.PreferredHeight + 8);
        assetPoolSearchLabel.Text = "Search";
        assetPoolSearchLabel.Anchor = AnchorStyles.Left;
        assetPoolSearchLabel.Margin = new Padding(8, 0, 2, 0);
        assetPoolSearchTextBox.Dock = DockStyle.Fill;
        assetPoolSearchTextBox.MaximumSize = new Size(360, 0);
        assetPoolSearchTextBox.PlaceholderText = "Name or offset";
        assetPoolSearchTextBox.AccessibleName = "Search assets";
        bar.Controls.Add(_assetPoolTypeFilter, 0, 0);
        bar.Controls.Add(assetPoolSearchLabel, 1, 0);
        bar.Controls.Add(assetPoolSearchTextBox, 2, 0);
        assetPoolSearchPanel.Controls.Add(bar);
        ResetAssetPoolFilters();
    }

    private void ResetAssetPoolFilters()
    {
        var types = _allAssetPoolItems.Select(row => row.SubItems[1].Text).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(type => new AssetPoolTypeChoice(type, AssetTypeFilterLabel(type)))
            .OrderBy(choice => choice.Label, StringComparer.OrdinalIgnoreCase).ToArray();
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

    private static string AssetTypeFilterLabel(string type) => type.ToLowerInvariant() switch
    {
        "col_map_mp" => "Collision Maps (MP)",
        "col_map_sp" => "Collision Maps (SP)",
        "com_map" => "Common World",
        "fx" => "Effects",
        "game_map_mp" => "Game World (MP)",
        "game_map_sp" => "Game World (SP)",
        "gfx_map" => "Graphics World",
        "lightdef" => "Light Definitions",
        "map_ents" => "Map Entities",
        "physpreset" => "Physics Presets",
        "rawfile" => "Raw Files",
        "sound" => "Sounds",
        "weapon" => "Weapons",
        "xanim" => "XAnims",
        "xmodel" => "XModels",
        _ => type
    };

    private void XModelsTabSelected(object? sender, TabControlEventArgs e)
    {
        if (_xModelsTab != null && e.TabPage == _xModelsTab)
        {
            var activate = _activateXModels;
            _activateXModels = null;
            activate?.Invoke();
        }
    }

    private void PopulateXModelsTab()
    {
        ClearXModelsTab();
        if (_openedFastFile?.OpenedFastFileZone?.Data is not byte[] zone)
            return;

        var rows = _allAssetPoolItems.Where(row => string.Equals(row.SubItems[1].Text, "xmodel", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (rows.Length == 0)
            return;

        _xModelsTab = CreateXModelsTab(rows, zone, out _activateXModels);
        int animationTab = mainTabControl.TabPages.IndexOf(xAnimsTabPage);
        int poolTab = mainTabControl.TabPages.IndexOf(assetPoolTabPage);
        mainTabControl.TabPages.Insert(animationTab >= 0 ? animationTab + 1 : Math.Max(0, poolTab), _xModelsTab);
        ThemeManager.ApplyTheme(_xModelsTab);
    }

    private void ClearXModelsTab()
    {
        _activateXModels = null;
        _xModelsTab?.Dispose();
        _xModelsTab = null;
    }

    private static TabPage CreateXModelsTab(ListViewItem[] rows, byte[] zone, out Action activate)
    {
        var page = new TabPage("XModels");
        var models = CreateAssetList(("Name", 210), ("LODs", 45), ("Surfaces", 60), ("Bones", 55));
        var browser = CreateAssetBrowser(rows, models, source =>
        {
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
            if (ReferenceEquals(row, shown) && split.Panel2.Controls.Count > 0)
                return;
            shown = row;
            if (split.Panel2.Controls.Count > 0)
                split.Panel2.Controls[0].Dispose();
            Control detail = row?.Tag is WaWAssetRange { Model: { } model } asset
                ? new WaWModelViewer(asset, model, zone)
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
