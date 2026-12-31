using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using FastFileLib.Iw4;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly Button _techSetBrowse = new() { Text = "Search folder…", AutoSize = true, Visible = false };
    private readonly Label _techSetStatus = new() { AutoSize = true, Anchor = AnchorStyles.Left, Visible = false };
    private CancellationTokenSource? _techSetCancellation;
    private Task? _techSetSearch;
    private Iw4TechSetSearch? _techSetResults;

    private void ResetTechSetSearch()
    {
        _techSetCancellation?.Cancel();
        _techSetCancellation = null;
        _techSetSearch = null;
        _techSetResults = null;
        if (!IsDisposed && !Disposing)
        {
            _techSetStatus.Text = "";
            _techSetBrowse.Enabled = true;
        }
    }

    private Task SearchTechSets(string? folder = null)
    {
        if (!IsMw2Ps3Open || _processResult == null || _techSets == null) return Task.CompletedTask;
        if (_techSetSearch != null && (folder == null || !_techSetSearch.IsCompleted)) return _techSetSearch;
        var names = _techSets.Select(t => t.ReferencedName).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length == 0) return Task.CompletedTask;
        return _techSetSearch = FindTechSets(_openedFastFile.FfFilePath, names, folder);
    }

    private async Task FindTechSets(string active, string[] names, string? folder)
    {
        using var cancel = new CancellationTokenSource();
        _techSetCancellation = cancel;
        _techSetBrowse.Enabled = false;
        _techSetStatus.Text = "Searching for external techsets…";
        foreach (var (_, row) in _allAssetPoolItems)
            if (row.Tag is TechSetAsset { ReferencedName: not null }) row.SubItems[7].Text = "External techset · searching…";
        try
        {
            var token = cancel.Token;
            var results = await Task.Run(() =>
            {
                var search = new Iw4TechSetSearch(names);
                active = Path.GetFullPath(active);
                var adjacent = Directory.EnumerateFiles(Path.GetDirectoryName(active)!, "*.ff")
                    .Where(path => !path.Equals(active, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);
                var paths = folder == null ? adjacent.AsEnumerable() :
                    WaWDependencyFiles.Find(active, [], [folder], token, includeNearby: false)
                        .Concat(adjacent).Distinct(StringComparer.OrdinalIgnoreCase);
                search.Search(paths, token);
                return search;
            }, token);
            if (token.IsCancellationRequested || IsDisposed) return;
            _techSetResults = results;
            _techSetStatus.Text = $"{results.Matches.Count}/{names.Length} references matched  ·  {results.FilesRead} files checked" +
                (results.Skipped == 0 ? "" : $"  ·  {results.Skipped} skipped");
            UpdateTechSetMatches();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            if (!cancel.IsCancellationRequested && !IsDisposed)
            {
                _techSetStatus.Text = $"Search failed. {ex.Message}";
                foreach (var (_, row) in _allAssetPoolItems)
                    if (row.Tag is TechSetAsset { ReferencedName: not null }) row.SubItems[7].Text = "External techset · search failed";
                UpdateTechSetMatches();
            }
        }
        finally
        {
            if (_techSetCancellation == cancel)
            {
                _techSetCancellation = null;
                if (!IsDisposed) _techSetBrowse.Enabled = true;
            }
        }
    }

    private void UpdateTechSetMatches()
    {
        if (_techSetResults == null || !IsMw2Ps3Open) return;
        foreach (var (_, row) in _allAssetPoolItems)
        {
            if (row.Tag is not TechSetAsset { ReferencedName: { } name }) continue;
            var match = _techSetResults.Matches.GetValueOrDefault(name);
            row.SubItems[7].Text = match == null ? "External techset · no match" : $"External · {Path.GetFileName(match.Path)}";
            row.ToolTipText = match == null ? $",{name}\nNo definition found. Search another folder in TechSets." :
                $",{name}\nPreview from {match.Path}\nDouble-click to inspect slots and passes.";
        }
        foreach (ListViewItem row in techSetsListView.Items)
        {
            if (row.SubItems.Count < 4 || row.Tag is not TechSetAsset { ReferencedName: { } name }) continue;
            var match = _techSetResults.Matches.GetValueOrDefault(name);
            row.SubItems[1].Text = match == null ? "External · no match" : $"External · {Path.GetFileName(match.Path)}";
            row.SubItems[2].Text = match == null ? "—" :
                $"{match.DecodedSlots}/{match.Definition.Techniques.Count(t => t.Raw != 0)} decoded";
            row.SubItems[3].Text = "—";
        }
        if (techSetsListView.Columns.Count > 1) techSetsListView.AutoResizeColumn(1, ColumnHeaderAutoResizeStyle.ColumnContent);
    }
}
