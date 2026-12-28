using Call_of_Duty_FastFile_Editor.UI;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private TabPage? _dependencyGraphTab;

    private void PopulateDependencyGraph()
    {
        ClearDependencyGraph();
        if (!IsWaWPs3Open || _processResult is not { } result || _openedFastFile == null)
            return;

        var graph = new WaWDependencyGraph(_openedFastFile.FfFilePath, result.WaWDependencies?.ExternalReferences ?? [], result.WaWAssetRanges.Count,
            _openedFastFile.OpenedFastFileZone.AssetCount, ShowGraphSourceAsset,
            ProjectPeers().Where(p => p.Records.WaWDependencies != null).Select(p =>
                (p.File.FfFilePath, p.Records.WaWDependencies!, p.Records.WaWAssetRanges.Count != p.File.OpenedFastFileZone.AssetCount)));
        _dependencyGraphTab = new TabPage("Graph");
        _dependencyGraphTab.Controls.Add(graph);
        mainTabControl.TabPages.Insert(mainTabControl.TabPages.IndexOf(assetPoolTabPage), _dependencyGraphTab);
    }

    private void ClearDependencyGraph()
    {
        if (_dependencyGraphTab is not { } tab)
            return;

        _dependencyGraphTab = null;
        mainTabControl.TabPages.Remove(tab);
        tab.Dispose();
    }

    private void ShowGraphSourceAsset(int index)
    {
        assetPoolSearchTextBox.Clear();
        _assetPoolTypeFilter.SelectedIndex = 0;
        mainTabControl.SelectedTab = assetPoolTabPage;
        if (index + 1 < assetPoolListView.Items.Count)
        {
            var row = assetPoolListView.Items[index + 1];
            assetPoolListView.SelectedItems.Clear();
            row.Selected = row.Focused = true;
            row.EnsureVisible();
            assetPoolListView.Focus();
        }
    }
}
