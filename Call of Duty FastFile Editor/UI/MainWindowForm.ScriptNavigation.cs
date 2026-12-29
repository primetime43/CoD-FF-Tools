using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;
using ICSharpCode.TextEditor;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private bool ScriptKey(Keys key)
    {
        if (_activeScript == null) return false;
        if (_suggestions.Visible)
        {
            switch (key)
            {
                case Keys.Escape: _suggestions.Hide(); return true;
                case Keys.Tab:
                case Keys.Enter: AcceptSuggestion(); return true;
                case Keys.Up:
                case Keys.Down:
                case Keys.PageUp:
                case Keys.PageDown:
                    int step = key is Keys.Up or Keys.Down ? 1 : 7;
                    _suggestions.SelectedIndex = Math.Clamp(_suggestions.SelectedIndex +
                        (key is Keys.Up or Keys.PageUp ? -step : step), 0, _suggestions.Items.Count - 1);
                    return true;
            }
        }
        switch (key)
        {
            case Keys.Control | Keys.Space: RunScriptCommand(ScriptCommand.Complete); break;
            case Keys.F7: RunScriptCommand(ScriptCommand.Check); break;
            case Keys.F12: RunScriptCommand(ScriptCommand.Definition); break;
            case Keys.Shift | Keys.F12: RunScriptCommand(ScriptCommand.References); break;
            case Keys.Alt | Keys.Left: ScriptBack(); break;
            case Keys.Escape when _scriptPanel.Visible: _scriptPanel.Hide(); break;
            default: return false;
        }
        return true;
    }

    private void ShowSuggestions(IReadOnlyList<WaWScriptSuggestion> choices, int offset, bool automatic)
    {
        _suggestions.Hide();
        var area = ScriptArea;
        if (choices.Count == 0 || area.SelectionManager.SelectionCollection.Count > 0)
        {
            if (!automatic) _scriptStatus.Text = "No suggestions here";
            return;
        }
        if (automatic && choices.Count == 1 && choices[0].Text.Length == offset - choices[0].Start) return;
        _completionOffset = offset;
        _suggestions.BeginUpdate();
        _suggestions.Items.Clear();
        foreach (var choice in choices) _suggestions.Items.Add(choice);
        _suggestions.SelectedIndex = 0;
        _suggestions.EndUpdate();
        var pos = area.Caret.ScreenPosition;
        int width = Math.Min(area.Width, 520);
        int height = Math.Min(area.Height / 2, Math.Min(9, choices.Count) * _suggestions.ItemHeight + 6);
        int y = pos.Y + area.TextView.FontHeight;
        if (y + height > area.Height) y = pos.Y - height;
        _suggestions.SetBounds(Math.Clamp(pos.X, 0, area.Width - width), Math.Max(0, y), width, height);
        area.Focus();
        _suggestions.BringToFront();
        _suggestions.Show();
    }

    private void AcceptSuggestion()
    {
        if (_suggestions.SelectedItem is not WaWScriptSuggestion choice) return;
        _suggestions.Hide();
        var area = ScriptArea;
        var document = textEditorControlEx1.Document;
        if (area.Caret.Offset != _completionOffset || document.ReadOnly) return;
        int end = _completionOffset;
        while (end < document.TextLength && (char.IsAsciiLetterOrDigit(document.GetCharAt(end)) ||
            document.GetCharAt(end) == '_')) end++;
        area.SelectionManager.ClearSelection();
        document.Replace(choice.Start, end - choice.Start, choice.Text);
        area.Caret.Position = document.OffsetToPosition(choice.Start + choice.Text.Length);
        area.ScrollToCaret();
        area.Focus();
        _scriptDelay.Stop();
        RunScriptCommand(ScriptCommand.Refresh);
    }

    private void ShowScriptResults(string title, IEnumerable<(string Kind, WaWScriptLocation Target, string Text)> results)
    {
        _resultTitle.Text = title + "   ·   Double-click a row to jump";
        _scriptResults.BeginUpdate();
        _scriptResults.Items.Clear();
        foreach (var (kind, target, text) in results)
        {
            var doc = target.Document;
            var row = new ListViewItem([kind, doc.LineAt(target.Offset).ToString(), doc.Name, text])
            {
                Tag = target,
                ToolTipText = $"{doc.Provider ?? "Open FastFile"}\n{text}"
            };
            _scriptResults.Items.Add(row);
        }
        _scriptResults.EndUpdate();
        _scriptPanel.Visible = _scriptResults.Items.Count > 0;
        if (_scriptPanel.Visible)
        {
            _scriptResults.Items[0].Selected = true;
            _scriptResults.Items[0].Focused = true;
        }
    }

    private void GoToScript(WaWScriptLocation location)
    {
        if (location.Document.Provider is { } provider)
        {
            if (ProjectPeers().FirstOrDefault(m => SamePath(m.File.FfFilePath, provider)) is { } peer &&
                peer.Records.RawFileNodes.FirstOrDefault(n => string.Equals(n.FileName.Replace('\\', '/'),
                    location.Document.Name, StringComparison.OrdinalIgnoreCase)) is { } destination)
            {
                SwitchMember(peer);
                if (_member == peer)
                {
                    OpenWorkspacePage(rawFilesPage);
                    SelectScript(destination, location.Offset, location.Length);
                }
                return;
            }
            using var viewer = new Form { Text = $"{location.Document.Name}  ·  {Path.GetFileName(provider)}  (read-only)",
                StartPosition = FormStartPosition.CenterParent, Size = new Size(960, 640) };
            var editor = new TextEditorControlEx { Dock = DockStyle.Fill, SyntaxHighlighting = "C#" };
            viewer.Controls.Add(editor);
            ThemeManager.SetScriptMode(editor, true);
            editor.SetTextAndRefresh(location.Document.Text);
            editor.IsReadOnly = true;
            ThemeManager.ApplyTheme(viewer);
            viewer.Shown += (_, _) => Jump(editor, location.Offset, location.Length);
            viewer.ShowDialog(this);
            return;
        }
        var node = _scripts.FirstOrDefault(p => p.Value == location.Document).Key;
        if (node == null || _activeScript == null) return;
        _scriptHistory.Push((_activeScript, ScriptArea.Caret.Offset));
        _scriptBack.Enabled = true;
        SelectScript(node, location.Offset, location.Length);
    }

    private void ScriptBack()
    {
        if (!_scriptHistory.TryPop(out var item)) return;
        _scriptBack.Enabled = _scriptHistory.Count != 0;
        SelectScript(item.Node, item.Offset, 0);
    }

    private void SelectScript(Models.RawFileNode node, int offset, int length)
    {
        if (node != filesTreeView.SelectedNode?.Tag)
        {
            if (FindTreeNodeByTag(filesTreeView.Nodes, node) == null) rawFilesSearchTextBox.Clear();
            if (FindTreeNodeByTag(filesTreeView.Nodes, node) is not { } target) return;
            target.EnsureVisible();
            filesTreeView.SelectedNode = target;
        }
        if (filesTreeView.SelectedNode?.Tag == node) Jump(textEditorControlEx1, offset, length);
    }

    private static void Jump(TextEditorControlEx editor, int offset, int length)
    {
        var doc = editor.Document;
        offset = Math.Clamp(offset, 0, doc.TextLength);
        var pos = doc.OffsetToPosition(offset);
        var control = editor.ActiveTextAreaControl;
        var area = control.TextArea;
        area.SelectionManager.ClearSelection();
        control.JumpTo(pos.Line, pos.Column);
        area.Caret.Position = pos;
        if (length > 0) area.SelectionManager.SetSelection(pos, doc.OffsetToPosition(Math.Min(offset + length, doc.TextLength)));
        area.ScrollToCaret();
        area.Focus();
    }

    private void BuildScriptSourcesMenu()
    {
        _sources.DropDownItems.Clear();
        _sources.DropDownItems.Add($"Open FastFile · {_scripts.Count} scripts").Enabled = false;
        foreach (var (file, scripts) in _scriptProviders)
        {
            if (ProjectPeers().Any(p => SamePath(p.File.FfFilePath, file)))
            {
                _sources.DropDownItems.Add($"Project · {Path.GetFileName(file)} ({scripts.Length})").Enabled = false;
                continue;
            }
            _sources.DropDownItems.Add($"Remove {Path.GetFileName(file)} ({scripts.Length})", null, (_, _) =>
            {
                _scriptProviders.Remove(file);
                ScriptSourcesChanged();
            }).ToolTipText = file;
        }
        _sources.DropDownItems.Add(new ToolStripSeparator());
        _sources.DropDownItems.Add("Add reference FastFiles…", null, async (_, _) =>
        {
            if (WaWFeatures.Target is not { } target) return;
            using var dialog = new OpenFileDialog
            {
                Multiselect = true,
                Filter = target == Platform.PS3 ? "WaW PS3 FastFiles and zones|*.ff;*.zone" :
                    $"WaW {_openedFastFile.Platform} FastFiles|*.ff"
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var file = _openedFastFile;
            _sources.Enabled = false;
            var failures = new List<string>();
            try
            {
                foreach (string path in dialog.FileNames)
                {
                    if (_members.Any(p => SamePath(p.File.FfFilePath, path))) continue;
                    try
                    {
                        var scripts = await Task.Run(() => WaWScriptDocument.ReadProvider(path, target));
                        if (IsDisposed || file != _openedFastFile) return;
                        if (scripts.Length == 0) failures.Add($"{Path.GetFileName(path)} contains no GSC or CSC scripts.");
                        else _scriptProviders[path] = scripts;
                    }
                    catch (Exception ex) { failures.Add($"{Path.GetFileName(path)}  {ex.Message}"); }
                }
                if (IsDisposed || file != _openedFastFile) return;
                ScriptSourcesChanged();
                if (failures.Count > 0) MessageBox.Show(this, string.Join("\n", failures),
                    "Script sources", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { if (!IsDisposed) _sources.Enabled = true; }
        });
    }

    private void ScriptSourcesChanged()
    {
        CloseAssistant();
        _sources.Text = _scriptProviders.Count == 0 ? "Sources" : $"Sources (+{_scriptProviders.Count})";
        RefreshScriptWorkspace();
    }

    private void RefreshScriptWorkspace()
    {
        _scriptPanel.Hide();
        _suggestions.Hide();
        RunScriptCommand(ScriptCommand.Refresh);
    }
}
