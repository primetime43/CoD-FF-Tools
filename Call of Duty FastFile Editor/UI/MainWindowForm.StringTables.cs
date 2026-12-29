using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly Dictionary<(int Pool, int Index), WaWStringTableEdit> _pendingCells = [];

    private Action<int, string?>? TableEditor(StringTable model)
    {
        if (!UsesWaWPendingEdits || model.WaWPool is not int pool || model.WaWTable is not { } table ||
            table.Name.StartsWith(',') || table.Cells.Any(c => c.IsUnresolved) ||
            (IsWaWPs3Open
                ? _processResult?.WaWStructure is not { } structure ||
                    structure.Issues.Any(issue => issue.Severity != WaWValidationSeverity.Warning)
                : !_assetCatalog.Entries.Any(e => e.PoolOffset == pool && e.Editable))) return null;

        return (index, value) =>
        {
            var original = table.Cells[index].Value;
            if (value == null || value == original) _pendingCells.Remove((pool, index));
            else
            {
                var edit = new WaWStringTableEdit(pool, index, original, value);
                if (!model.FixedCellSize) WaWStringTableEditor.Validate(table, edit);
                else WaWFixedLayoutSave.ValidateCell(table, edit);
                _pendingCells[(pool, index)] = edit;
            }
            RefreshTableEdits();
            UpdateWaWSaveState();
        };
    }

    private void RefreshTableEdits(bool reloading = false)
    {
        if (_stringTables == null) return;
        var changes = _pendingCells.Values.ToLookup(c => c.Pool);
        foreach (var model in _stringTables)
        {
            if (model.WaWPool is not int pool || model.WaWTable is not { } source) continue;
            model.PendingTable = null;
            if (!changes.Contains(pool)) continue;
            var cells = source.Cells.ToArray();
            foreach (var change in changes[pool])
                cells[change.Index] = cells[change.Index] with { Value = change.Text };
            model.PendingTable = source with { Cells = cells };
        }
        if (reloading) return;
        _stringTablePreview?.RefreshCells();
        _gameplayPage?.Controls.OfType<WaWZombieGameplayView>().FirstOrDefault()?.UpdateTable(GameplayTable());
    }
}
