using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private TabPage? _dependencyGraphTab;
    private readonly Button _showReferences = new()
    {
        Text = "References", AutoSize = true, Anchor = AnchorStyles.Left, Visible = false,
        AccessibleName = "Show the selected asset's external references in Graph"
    };

    private int? SelectedSourceIndex => assetPoolListView.SelectedItems is [ListViewItem selected]
        ? _allAssetPoolItems.FirstOrDefault(item => item.Row == selected).Entry?.Index
        : null;

    private void UpdateReferenceButton()
    {
        if (IsMw2Ps3Open)
        {
            _showReferences.Enabled = SelectedSourceIndex is int selected &&
                _assetCatalog.Entries[selected].Body?.MissingFields.Count > 0;
            return;
        }
        _showReferences.Enabled = _dependencyGraphTab != null && SelectedSourceIndex is int index &&
            _processResult?.WaWDependencies?.ExternalReferences.Any(r => r.SourceAssetIndex == index) == true;
    }

    private void ShowSelectedReferences()
    {
        if (IsMw2Ps3Open && SelectedSourceIndex is int selected)
        {
            var entry = _assetCatalog.Entries[selected];
            if (entry.Body is { MissingFields.Count: > 0 } body)
            {
                using var viewer = new Iw4UnresolvedFieldsForm(entry.DisplayName, body);
                viewer.ShowDialog(this);
            }
            return;
        }
        if (_dependencyGraphTab?.Controls[0] is not WaWDependencyGraph graph || SelectedSourceIndex is not int index)
            return;

        mainTabControl.SelectedTab = _dependencyGraphTab;
        graph.ShowSource(index);
    }

    private void PopulateDependencyGraph()
    {
        ClearDependencyGraph();
        _showReferences.Text = IsMw2Ps3Open ? "Unresolved fields…" : "References";
        _showReferences.AccessibleName = IsMw2Ps3Open ? "Inspect unresolved pointer fields" :
            "Show the selected asset's external references in Graph";
        _showReferences.Visible = IsMw2Ps3Open && _assetCatalog.Entries.Any(e => e.Body?.MissingFields.Count > 0);
        if (IsMw2Ps3Open)
        {
            UpdateReferenceButton();
            return;
        }
        if (WaWFeatures.Target is not { } platform || _processResult is not { WaWDependencies: { } dependencies } result ||
            _openedFastFile == null)
            return;

        var graph = new WaWDependencyGraph(ActiveWaWPath, platform, dependencies.ExternalReferences,
            result.Catalog.Total.Verified, _openedFastFile.OpenedFastFileZone.AssetCount, ShowGraphSourceAsset,
            ProjectPeers().Where(p => WaWEditorCapabilities.For(p.File).Target == platform &&
                p.Records.WaWDependencies != null).Select(p =>
                (p.File.FfFilePath, p.Records.WaWDependencies!, p.Records.Catalog.Total.Verified != p.File.OpenedFastFileZone.AssetCount)));
        _dependencyGraphTab = new TabPage("Graph");
        _dependencyGraphTab.Controls.Add(graph);
        _showReferences.Visible = dependencies.ExternalReferences.Count > 0;
        UpdateReferenceButton();
        mainTabControl.TabPages.Insert(mainTabControl.TabPages.IndexOf(assetPoolTabPage), _dependencyGraphTab);
    }

    private void ClearDependencyGraph()
    {
        if (_dependencyGraphTab is not { } tab)
            return;

        _showReferences.Visible = false;
        _dependencyGraphTab = null;
        mainTabControl.TabPages.Remove(tab);
        tab.Dispose();
    }

    private void ShowGraphSourceAsset(int index)
    {
        _coverageFilter.SelectedIndex = 0;
        assetPoolSearchTextBox.Clear();
        _assetPoolTypeFilter.SelectedIndex = 0;
        mainTabControl.SelectedTab = assetPoolTabPage;
        var row = _allAssetPoolItems.FirstOrDefault(item => item.Entry.Index == index).Row;
        if (row?.ListView == assetPoolListView)
        {
            assetPoolListView.SelectedItems.Clear();
            row.Selected = row.Focused = true;
            row.EnsureVisible();
            assetPoolListView.Focus();
        }
    }
}
