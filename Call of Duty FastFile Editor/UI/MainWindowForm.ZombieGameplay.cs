using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;
using FastFileLib.AI;
using System.Text;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private WaWStringTable? GameplayTable()
    {
        var tables = _stringTables.Select(a => a.CurrentTable)
            .Where(t => t?.Name.Equals("mp/zombiemode.csv", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        return tables.Length == 1 ? tables[0] : null;
    }

    private void PopulateZombieGameplay(RawFileNode[] scripts)
    {
        bool zombies = scripts.Any(n => WaWZombieGameplay.HasSettings(n.FileName, n.RawFileContent));
        if (!zombies && !scripts.Any(n => WaWZombieGameplay.HasAssignments(n.FileName, n.RawFileContent))) return;
        var view = new WaWZombieGameplayView(scripts, GameplayTable(), (node, offset, length) =>
        {
            OpenWorkspacePage(rawFilesPage);
            SelectScript(node, offset, length);
        }, changes => ReviewGameplay(changes, GameplayTable()));
        if (zombies && _wallSources != null) view.EnableWallBuys(() => OpenWallBuys(view));
        _gameplayPage = new TabPage(zombies ? "Zombies Gameplay Editor" : "Gameplay variables") { Name = "zombieGameplay" };
        _gameplayPage.Controls.Add(view);
        mainTabControl.TabPages.Insert(mainTabControl.TabPages.IndexOf(assetPoolTabPage), _gameplayPage);
        ThemeManager.ApplyTheme(_gameplayPage);
    }

    private void OpenWallBuys(WaWZombieGameplayView view)
    {
        if (!IsWaWPs3Open || _wallSources == null || _mapTargets == null) return;
        using var dialog = new WaWWallBuyForm(_wallSources(), _mapTargets(), (source, moved) =>
        {
            if (!IsWaWPs3Open || !_wallSources().Contains(source)) throw new InvalidOperationException("Reopen the wall buy list.");
            var positions = _pendingEntityMoves.TryGetValue(source.DataStartOffset, out var pending)
                ? new Dictionary<int, string>(pending.Positions) : new();
            foreach (var (index, point) in moved)
            {
                var entity = source.Entities[index];
                int offset = entity.SourceOffset - source.DataStartOffset;
                if (PendingOrigin(entity, point) is { } value) positions[offset] = value;
                else positions.Remove(offset);
            }
            // Validate the entire combined text patch before changing any live entities or history.
            PatchEntities(_openedFastFile.OpenedFastFileZone.Data, source, positions, _pendingDoorCosts.Values);
            foreach (var (index, point) in moved) SetPendingOrigin(source, source.Entities[index], point);
            UpdateWaWSaveState();
            RefreshMapEdits();
        });
        ThemeManager.ApplyTheme(dialog);
        dialog.ShowDialog(this);
        if (dialog.WeaponFilter != null) view.FindWeapon(dialog.WeaponFilter);
        dialog.Jump?.Invoke();
    }

    private bool ReviewGameplay(IReadOnlyDictionary<WaWZombieSetting, string> changes, WaWStringTable? table)
    {
        var nodes = new List<RawFileNode>();
        var edits = new List<ScriptUpdate>();
        foreach (var group in changes.GroupBy(c => c.Key.File))
        {
            var matches = _rawFileNodes.Where(n => n.FileName.Equals(group.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (!UsesWaWPendingEdits || matches.Length != 1)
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
            (changes.Keys.Any(s => s.AssignmentFunction != null) ?
                "\r\nEach script assignment changes only the selected line. Other writes can reset the value during play." : "") +
            "\r\nA patch can replace a base script. Script defaults may be overridden by other files. Price prompts may still display stock amounts." +
            (changes.Keys.Any(s => s.Group is "Box pool" or "Box limits") ?
                "\r\nKeep enough choices for a full team. Held weapons and other runtime limits can leave a small pool empty." : "") +
            "\r\n" + string.Join("  ·  ", changes.Select(c => c.Key.AssignmentFunction is { } fn ?
                $"{c.Key.Label} in {fn}() at line {c.Key.Line} → {c.Value}" : $"{c.Key.Group} / {c.Key.Label} → {c.Value}"));
        using var review = new ScriptReviewForm(edits, summary);
        if (review.ShowDialog(this) != DialogResult.OK) return false;
        if (!UsesWaWPendingEdits || !nodes.All(_rawFileNodes.Contains)) throw new InvalidOperationException("The open file changed.");
        ApplyScriptUpdates(nodes, edits);
        return true;
    }
}
