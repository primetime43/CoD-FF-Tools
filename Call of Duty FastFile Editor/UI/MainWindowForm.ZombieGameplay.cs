using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;
using FastFileLib.AI;
using System.Text;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private void PopulateZombieGameplay(RawFileNode[] scripts)
    {
        if (!scripts.Any(n => WaWZombieGameplay.HasSettings(n.FileName, n.RawFileContent))) return;
        // These tables include packed cell references resolved by the asset reader.
        var tables = _stringTables.Select(a => a.WaWTable)
            .Where(t => t?.Name.Equals("mp/zombiemode.csv", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        var table = tables.Length == 1 ? tables[0] : null;
        var view = new WaWZombieGameplayView(scripts, table, (node, offset, length) =>
        {
            OpenWorkspacePage(rawFilesPage);
            SelectScript(node, offset, length);
        }, changes => ReviewGameplay(changes, table));
        _gameplayPage = new TabPage("Zombies Gameplay Editor") { Name = "zombieGameplay" };
        _gameplayPage.Controls.Add(view);
        mainTabControl.TabPages.Insert(mainTabControl.TabPages.IndexOf(assetPoolTabPage), _gameplayPage);
        ThemeManager.ApplyTheme(_gameplayPage);
    }

    private bool ReviewGameplay(IReadOnlyDictionary<WaWZombieSetting, string> changes, WaWStringTable? table)
    {
        var nodes = new List<RawFileNode>();
        var edits = new List<ScriptUpdate>();
        foreach (var group in changes.GroupBy(c => c.Key.File))
        {
            var matches = _rawFileNodes.Where(n => n.FileName.Equals(group.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (!IsWaWPs3Open || matches.Length != 1)
                throw new InvalidOperationException($"Expected one current script named {group.Key}.");
            var node = matches[0];
            string pending = WaWZombieGameplay.Apply(node.RawFileContent, group.ToDictionary(), table);
            if (_pendingWaWRawSizes.TryGetValue(node, out int size) && Encoding.UTF8.GetByteCount(pending.TrimEnd('\0')) > size)
                throw new InvalidDataException($"The requested size for {node.FileName} is too small. Revert the resize first.");
            string original = Encoding.UTF8.GetString(node.RawFileBytes);
            if (pending.TrimEnd('\0') == original.TrimEnd('\0')) pending = original;
            edits.Add(new(nodes.Count, node.FileName, node.RawFileContent, pending));
            nodes.Add(node);
        }
        string summary = $"{changes.Count} gameplay settings in {nodes.Count} scripts. Apply stages the reviewed files in Changes. Use Save As for a test copy." +
            "\r\nA patch can replace a base script. Script defaults may be overridden by other files. Price prompts may still display stock amounts." +
            "\r\n" + string.Join("  ·  ", changes.Select(c => $"{c.Key.Label} → {c.Value}"));
        using var review = new ScriptReviewForm(edits, summary);
        if (review.ShowDialog(this) != DialogResult.OK) return false;
        if (!IsWaWPs3Open || !nodes.All(_rawFileNodes.Contains)) throw new InvalidOperationException("The open file changed.");
        ApplyScriptUpdates(nodes, edits);
        return true;
    }
}
