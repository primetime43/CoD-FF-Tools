using System.Text;
using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    // Only staged edits are retained. Byte patches and strings are replaced, never modified in place.
    // The zone, parsed assets, UI controls and rendered meshes are not copied into history.
    private sealed record EditState
    {
        public Dictionary<RawFileNode, string> Raw = [];
        public Dictionary<RawFileNode, int> Sizes = [];
        public Dictionary<LocalizedEntry, string> Localized = [];
        public Dictionary<(int Pool, int Index), WaWStringTableEdit> Cells = [];
        public Dictionary<int, (string Original, string Text)> Menus = [];
        public Dictionary<int, ValueChange> Values = [];
        public Dictionary<(int Pool, int Field), string> Providers = [];
        public Dictionary<int, byte[]> Lights = [];
        public Dictionary<int, (WaWPlayerClip Brush, WaWClipState State)> Clips = [];
        public Dictionary<(int Offset, int Key), (MapEntsData Source, string Position)> Entities = [];
        public Dictionary<(int Offset, string Target), DoorEdit> DoorCosts = [];
        public Dictionary<(int Offset, int Node, int Link), (WaWNavigationGraph Graph, bool Removed)> Links = [];
        public Dictionary<(int Pool, int Index), WaWPropPose> Poses = [];
        public HashSet<(int Pool, int Index)> Removed = [];

        public HashSet<ChangeArea> Differences(EditState other)
        {
            HashSet<ChangeArea> areas = [];
            if (!Same(Raw, other.Raw)) areas.Add(ChangeArea.RawFile);
            if (!Same(Sizes, other.Sizes)) areas.Add(ChangeArea.Allocation);
            if (!Same(Localized, other.Localized)) areas.Add(ChangeArea.Localize);
            if (!Same(Cells, other.Cells)) areas.Add(ChangeArea.StringTable);
            if (!Same(Menus, other.Menus)) areas.Add(ChangeArea.Menu);
            if (!Same(Values, other.Values) || !Same(Providers, other.Providers)) areas.Add(ChangeArea.Value);
            if (!Same(Lights, other.Lights) || !Same(Clips, other.Clips) || !Same(Entities, other.Entities) ||
                !Same(DoorCosts, other.DoorCosts) || !Same(Links, other.Links) || !Same(Poses, other.Poses) || !Removed.SetEquals(other.Removed))
                areas.Add(ChangeArea.Map);
            return areas;

            static bool Same<K, V>(Dictionary<K, V> left, Dictionary<K, V> right) where K : notnull =>
                ReferenceEquals(left, right) || left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var value) &&
                    EqualityComparer<V>.Default.Equals(pair.Value, value));
        }

        // Charge unique payloads only, so editing a script after a texture replacement stays inexpensive.
        public long RetainedBytes(HashSet<object> seen)
        {
            long size = 0;
            if (seen.Add(Values))
                foreach (var patch in Values.Values)
                {
                    if (seen.Add(patch.Current)) size += patch.Current.Length;
                    if (seen.Add(patch.Original)) size += patch.Original.Length;
                }
            if (seen.Add(Raw)) Count(Raw.Values);
            if (seen.Add(Localized)) Count(Localized.Values);
            if (seen.Add(Cells)) Count(Cells.Values.Select(c => c.Text));
            if (seen.Add(Menus)) Count(Menus.Values.Select(m => m.Text));
            return size;

            void Count(IEnumerable<string> texts)
            {
                foreach (var text in texts)
                    if (seen.Add(text)) size += text.Length * 2L;
            }
        }
    }

    private EditState CaptureEdits(object? typing)
    {
        // Each keystroke only changes a single document. Share the other immutable snapshots.
        var current = _history[_historyIndex];
        if (typing is RawFileNode file)
        {
            var raw = new Dictionary<RawFileNode, string>(current.Raw);
            if (file.HasUnsavedChanges) raw[file] = file.RawFileContent;
            else raw.Remove(file);
            return current with { Raw = raw };
        }
        var state = new EditState
        {
            Raw = _rawFileNodes.Where(f => f.HasUnsavedChanges).ToDictionary(f => f, f => f.RawFileContent),
            Sizes = new(_pendingWaWRawSizes),
            Localized = _pendingWaWLocalize.ToDictionary(e => e, e => e.LocalizedText),
            Cells = new(_pendingCells),
            Values = new(_pendingWaWValues), Providers = new(_pendingWaWProviders),
            Lights = new(_pendingLightEdits), Clips = new(_pendingClips), DoorCosts = new(_pendingDoorCosts)
        };
        foreach (var (menu, original) in _originalMenuText)
            if (menu.HasUnsavedChanges) state.Menus[menu.StartOffset] = (original, menu.StringContent);
        foreach (var (offset, edit) in _pendingEntityMoves)
            foreach (var (key, position) in edit.Positions)
                state.Entities[(offset, key)] = (edit.Source, position);
        foreach (var (offset, edit) in _pendingNavigationEdits)
            foreach (var (key, removed) in edit.Links)
                state.Links[(offset, key.Node, key.Link)] = (edit.Graph, removed);
        foreach (var (pool, moves) in _pendingPlacements)
            foreach (var (index, pose) in moves) state.Poses[(pool, index)] = pose;
        foreach (var (pool, removed) in _removedPlacements)
            foreach (int index in removed) state.Removed.Add((pool, index));
        return state;
    }

    private readonly List<EditState> _history = [new()];
    private int _historyIndex;
    private bool _restoring;
    private object? _typingTarget;
    private long _lastTyping;

    private void InitializeEditHistory()
    {
        var undo = new ToolStripMenuItem("Undo") { ShortcutKeyDisplayString = "Ctrl+Z" };
        var redo = new ToolStripMenuItem("Redo") { ShortcutKeyDisplayString = "Ctrl+Y" };
        var separator = new ToolStripSeparator();
        editToolStripMenuItem.DropDownItems.Insert(0, separator);
        editToolStripMenuItem.DropDownItems.Insert(0, redo);
        editToolStripMenuItem.DropDownItems.Insert(0, undo);
        editToolStripMenuItem.DropDownOpening += (_, _) =>
        {
            undo.Visible = redo.Visible = separator.Visible = UsesWaWPendingEdits;
            undo.Enabled = _historyIndex > 0 || _menuPropsGrid?.IsCurrentCellDirty == true;
            redo.Enabled = _historyIndex + 1 < _history.Count;
        };
        undo.Click += (_, _) => MoveHistory(-1);
        redo.Click += (_, _) => MoveHistory(1);
        ScriptArea.DoProcessDialogKey += HistoryKey;
        menuFilesTextEditor.ActiveTextAreaControl.TextArea.DoProcessDialogKey += HistoryKey;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!_isLoading && mainTabControl.Visible)
        {
            if (keyData == (Keys.Control | Keys.W)) { _documents.CloseActive(); return true; }
            if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab))
            {
                _documents.Cycle((keyData & Keys.Shift) == 0 ? 1 : -1);
                return true;
            }
        }
        // Let search boxes and in-progress numeric/grid edits use native text undo.
        if (Control.FromHandle(msg.HWnd) is not TextBoxBase && HistoryKey(keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private bool HistoryKey(Keys key)
    {
        if (!UsesWaWPendingEdits || !mainTabControl.Visible || !mainTabControl.Enabled) return false;
        if (key == (Keys.Control | Keys.Z)) MoveHistory(-1);
        else if (key == (Keys.Control | Keys.Y) || key == (Keys.Control | Keys.Shift | Keys.Z)) MoveHistory(1);
        else return false;
        return true;
    }

    private void ResetEditHistory()
    {
        _history.Clear();
        _history.Add(new());
        _historyIndex = 0;
        _typingTarget = null;
    }

    private void RecordPendingEdit(object? typing)
    {
        if (_restoring) return;
        var next = CaptureEdits(typing);
        if (next.Differences(_history[_historyIndex]).Count == 0) return;
        long now = Environment.TickCount64;
        bool merge = _historyIndex > 0 && typing != null && ReferenceEquals(_typingTarget, typing) && now - _lastTyping < 750;
        _typingTarget = typing;
        _lastTyping = now;
        _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        if (merge)
        {
            if (next.Differences(_history[_historyIndex - 1]).Count == 0)
            {
                _history.RemoveAt(_historyIndex--);
                _typingTarget = null;
            }
            else _history[_historyIndex] = next;
        }
        else _history.Add(next);

        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        long bytes = 0;
        for (int i = _history.Count - 1; i >= 0; i--)
        {
            bytes += _history[i].RetainedBytes(seen);
            if (_history.Count - i <= 101 && (bytes <= 64L * 1024 * 1024 || i >= _history.Count - 2)) continue;
            _history.RemoveRange(0, i + 1);
            break;
        }
        _historyIndex = _history.Count - 1;
    }

    private void MoveHistory(int direction)
    {
        if (_restoring || !UsesWaWPendingEdits || _menuPropsGrid?.EndEdit() == false) return;
        int index = _historyIndex + direction;
        if ((uint)index >= _history.Count) return;
        _typingTarget = null;
        _restoring = true;
        try
        {
            var current = _history[_historyIndex];
            var target = _history[index];
            var areas = current.Differences(target);
            UseWaitCursor = areas.Contains(ChangeArea.Value);
            var raw = filesTreeView.SelectedNode?.Tag as RawFileNode;
            int caret = ScriptArea.Caret.Offset;
            bool focused = textEditorControlEx1.ContainsFocus;
            var parsed = RestoreState(current, target, areas);
            _historyIndex = index;
            RefreshEditedAssets(parsed, areas);
            if (focused && raw != null && ReferenceEquals(filesTreeView.SelectedNode?.Tag, raw))
                Jump(textEditorControlEx1, caret, 0);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, direction < 0 ? "Undo" : "Redo", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _restoring = false;
            UseWaitCursor = false;
            if (_member != null) UpdateProjectBar();
        }
    }

    private AssetRecordCollection? RestoreState(EditState current, EditState target, HashSet<ChangeArea> areas, bool valuesInZone = false)
    {
        // Validate changed byte ranges and reparse before altering any staged data.
        AssetRecordCollection? parsed = null;
        if (areas.Contains(ChangeArea.Value))
        {
            var patches = current.Values.Keys.Union(target.Values.Keys)
                .Where(offset => !ReferenceEquals(current.Values.GetValueOrDefault(offset), target.Values.GetValueOrDefault(offset)))
                .ToDictionary(offset => offset, offset => target.Values.GetValueOrDefault(offset));
            if (!valuesInZone && patches.Count > 0) parsed = RestoreValues(patches);
            Replace(_pendingWaWValues, target.Values);
            Replace(_pendingWaWProviders, target.Providers);
        }
        if (areas.Contains(ChangeArea.Allocation)) Replace(_pendingWaWRawSizes, target.Sizes);
        if (areas.Contains(ChangeArea.StringTable)) Replace(_pendingCells, target.Cells);
        if (areas.Contains(ChangeArea.RawFile))
            foreach (var file in current.Raw.Keys.Union(target.Raw.Keys))
            {
                file.HasUnsavedChanges = target.Raw.TryGetValue(file, out var text);
                file.RawFileContent = text ?? Encoding.UTF8.GetString(file.RawFileBytes);
            }
        if (areas.Contains(ChangeArea.Localize))
        {
            _pendingWaWLocalize.Clear();
            foreach (var entry in current.Localized.Keys.Union(target.Localized.Keys))
            {
                if (target.Localized.TryGetValue(entry, out var text)) _pendingWaWLocalize.Add(entry);
                entry.LocalizedText = text ?? OriginalLocalizedText(entry);
            }
        }
        if (areas.Contains(ChangeArea.Menu))
        {
            _originalMenuText.Clear();
            foreach (var menu in _menuLists.SelectMany(list => list.Menus))
            {
                if (target.Menus.TryGetValue(menu.StartOffset, out var edit))
                {
                    _originalMenuText[menu] = edit.Original;
                    menu.StringContent = edit.Text;
                    menu.HasUnsavedChanges = true;
                }
                else if (current.Menus.TryGetValue(menu.StartOffset, out var prior))
                {
                    menu.StringContent = prior.Original;
                    menu.HasUnsavedChanges = false;
                }
            }
        }
        if (areas.Contains(ChangeArea.Map))
        {
            Replace(_pendingLightEdits, target.Lights);
            Replace(_pendingClips, target.Clips);
            Replace(_pendingDoorCosts, target.DoorCosts);
            _pendingEntityMoves.Clear();
            foreach (var (key, edit) in target.Entities)
            {
                _pendingEntityMoves.TryAdd(key.Offset, (edit.Source, new()));
                _pendingEntityMoves[key.Offset].Positions[key.Key] = edit.Position;
            }
            _pendingNavigationEdits.Clear();
            foreach (var (key, edit) in target.Links)
            {
                _pendingNavigationEdits.TryAdd(key.Offset, (edit.Graph, new()));
                _pendingNavigationEdits[key.Offset].Links[(key.Node, key.Link)] = edit.Removed;
            }
            // The scene holds these per-world collections, so restore them in place.
            foreach (var poses in _pendingPlacements.Values) poses.Clear();
            foreach (var removed in _removedPlacements.Values) removed.Clear();
            foreach (var (key, pose) in target.Poses)
            {
                _pendingPlacements.TryAdd(key.Pool, []);
                _pendingPlacements[key.Pool][key.Index] = pose;
            }
            foreach (var (pool, index) in target.Removed)
            {
                _removedPlacements.TryAdd(pool, []);
                _removedPlacements[pool].Add(index);
            }
        }
        return parsed;

        static void Replace<K, V>(Dictionary<K, V> live, Dictionary<K, V> saved) where K : notnull
        {
            live.Clear();
            foreach (var entry in saved) live.Add(entry.Key, entry.Value);
        }
    }
}
