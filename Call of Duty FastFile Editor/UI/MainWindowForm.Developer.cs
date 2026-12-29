using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;
using FastFileLib.AI;
using System.Text;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private TabPage? _developerPage, _eggsPage, _gameplayPage;

    private void ClearDiscoveries()
    {
        foreach (var tab in new[] { _developerPage, _eggsPage, _dvarPage, _gameplayPage })
        {
            if (tab == null) continue;
            mainTabControl.TabPages.Remove(tab);
            tab.Dispose();
        }
        _developerPage = _eggsPage = _dvarPage = _gameplayPage = null;
    }

    private void PopulateDiscoveries()
    {
        ClearDiscoveries();
        if (!UsesWaWPendingEdits) return;
        PopulateDvars();
        if (!ShowAssetType("rawfile") || _rawFileNodes == null) return;
        var nodes = _rawFileNodes.Where(n => WaWDeveloperContent.Supports(n.FileName)).ToArray();
        if (nodes.Length == 0) return;
        _developerPage = AddPage(false, nodes);
        var scripts = nodes.Where(n => WaWScriptDocument.IsScript(n.FileName)).ToArray();
        PopulateZombieGameplay(scripts);
        if (scripts.Length > 0) _eggsPage = AddPage(true, scripts);

        TabPage AddPage(bool eggs, RawFileNode[] files)
        {
            var page = new TabPage(eggs ? "Easter Eggs" : "Developer Content") { Name = eggs ? "easterEggs" : "developerContent" };
            var view = new WaWDiscoveryView(files, eggs, (node, item) =>
            {
                OpenWorkspacePage(rawFilesPage);
                SelectScript(node, item.Offset, item.Length);
            }, () => _mapTargets?.Invoke() ?? [], eggs || !IsWaWPs3Open ? null : ReviewSoloMenu);
            page.Controls.Add(view);
            mainTabControl.TabPages.Insert(mainTabControl.TabPages.IndexOf(assetPoolTabPage), page);
            ThemeManager.ApplyTheme(page);
            return page;
        }
    }

    private async Task ReviewSoloMenu(RawFileNode node, string source)
    {
        try
        {
            var session = _openedFastFile;
            string origin = session.FfFilePath;
            var local = _rawFileNodes.Where(n => n.FileName.Replace('\\', '/').Equals(source, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (local.Length > 1 || _rawFileNodes.Count(n => n.FileName.Equals(node.FileName, StringComparison.OrdinalIgnoreCase)) != 1)
                throw new InvalidDataException("The mode or developer script has multiple definitions. Resolve the duplicate first.");
            string developer;
            string mode = node.RawFileContent.TrimEnd('\0');
            if (local.Length == 0)
            {
                // A qualified GSC call names the script, never its FastFile. Suggest a sibling but let the user choose.
                string stem = Path.GetFileNameWithoutExtension(origin);
                using var dialog = new OpenFileDialog { Title = $"Select the FastFile containing {source}",
                    InitialDirectory = Path.GetDirectoryName(origin), Filter = "WaW PS3 FastFile or zone|*.ff;*.zone" };
                if (stem.EndsWith("_patch", StringComparison.OrdinalIgnoreCase)) dialog.FileName = stem[..^6] + ".ff";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                origin = dialog.FileName;
                developer = await Task.Run(() => WaWZombieMenu.ReadDeveloperSource(origin, source));
                if (IsDisposed || session != _openedFastFile || !_rawFileNodes.Contains(node)) return;
                if (mode != node.RawFileContent.TrimEnd('\0')) throw new InvalidOperationException("The script changed. Review the menu again.");
            }
            else
            {
                _ = new UTF8Encoding(false, true).GetString(local[0].RawFileBytes);
                developer = local[0].RawFileContent.TrimEnd('\0');
            }
            var proposal = WaWZombieMenu.Toggle(mode, developer, WaWZombieMenu.SourceMap(mode) ?? "local", node.FileName, source);
            string pending = proposal.Mode;
            if (_pendingWaWRawSizes.TryGetValue(node, out int size) && Encoding.UTF8.GetByteCount(pending) > size)
                throw new InvalidDataException($"The requested size for {node.FileName} is too small. Revert the resize first.");
            string original = Encoding.UTF8.GetString(node.RawFileBytes);
            if (original.TrimEnd('\0') == pending) pending = original;
            ScriptUpdate[] updates = [new(0, node.FileName, node.RawFileContent, pending)];
            string summary = proposal.Removing
                ? "Remove the solo controller menu and disable its test functions again."
                : "Experimental offline solo menu. Hold Aim + Use for 0.6 seconds. Keep aiming, release Use, then tap Use to cycle or hold it to run. Release Aim to close.\r\n" +
                  "Normal controls still work. " + (local.Length == 0 ? "" : "A patch may override this script.");
            using var review = new ScriptReviewForm(updates, summary + $"\r\n{string.Join("  ·  ", proposal.Commands)}" +
                $"\r\n{source} from {origin}\r\nApply stages one script. Use Save As for a separate test copy.");
            if (review.ShowDialog(this) != DialogResult.OK) return;
            if (!IsWaWPs3Open || !_rawFileNodes.Contains(node))
                throw new InvalidOperationException("The open file changed. Review the scripts again.");
            ApplyScriptUpdates([node], updates);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            MessageBox.Show(this, ex.Message, "Solo Zombies menu", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
