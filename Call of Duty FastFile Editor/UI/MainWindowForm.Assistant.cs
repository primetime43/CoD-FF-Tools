using System.Text;
using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;
using FastFileLib.AI;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private AssistantSettings _assistantSettings = new();
    private ToolStripButton? _assistantButton;
    private AssistantPanel? _assistant;
    private RawFileNode? _assistantScript;

    private AssistantAccess ScriptAccess => _openedFastFile?.GameVersionEnum switch
    {
        _ when textEditorControlEx1.IsReadOnly => AssistantAccess.ReadOnly,
        _ when IsWaWPs3Open => AssistantAccess.Workspace,
        GameVersion.CoD4 or GameVersion.MW2 or GameVersion.WaW => AssistantAccess.CurrentScript,
        _ => AssistantAccess.ReadOnly
    };

    private void UpdateAssistantToolbar(RawFileNode? node)
    {
        _assistantScript = WaWScriptDocument.IsScript(node?.FileName) ? node : null;
        // The navigation, diagnostics and provider controls still require the PS3 WaW workspace.
        foreach (ToolStripItem item in _scriptBar.Items)
            item.Available = item == _assistantButton || _activeScript != null;
        _scriptBar.Visible = _activeScript != null || (_assistantButton != null && _assistantScript != null);
    }

    private void InitializeAssistant()
    {
        optionsToolStripMenuItem.DropDownItems.Add("Settings…", null, (_, _) =>
        {
            CloseAssistant();
            using var dialog = new AssistantSettingsForm(_assistantSettings);
            if (dialog.ShowDialog(this) == DialogResult.OK) ConfigureAssistant(dialog.Settings);
        });
        ConfigureAssistant(AssistantSettings.Load());
    }

    private void ConfigureAssistant(AssistantSettings settings)
    {
        CloseAssistant();
        _assistantSettings = settings;
        if (_assistantButton != null)
        {
            _scriptBar.Items.Remove(_assistantButton);
            _assistantButton.Dispose();
            _assistantButton = null;
        }
        if (!settings.Enabled)
        {
            UpdateAssistantToolbar(_assistantScript);
            return;
        }
        _assistantButton = new ToolStripButton("Assistant") { ToolTipText = "Ask about or edit scripts" };
        _scriptBar.Items.Insert(_scriptBar.Items.IndexOf(_sources) + 1, _assistantButton);
        UpdateAssistantToolbar(_assistantScript);
        _assistantButton.Click += (_, _) =>
        {
            if (_assistant != null) { CloseAssistant(); return; }
            if (_assistantScript == null || !_assistantSettings.Enabled) return;
            _assistant = new AssistantPanel(settings, ScriptAccess, _rawFileNodes.Count(n => WaWScriptDocument.IsScript(n.FileName)),
                _scriptProviders.Values.Sum(docs => docs.Length),
                (panel, token) => SendAssistantRequest(panel, new AssistantClient(settings.Provider, settings.GetKey()), token),
                CloseAssistant);
            splitContainer1.Panel2.Controls.Add(_assistant);
            splitContainer1.Panel2.Controls.SetChildIndex(_assistant, 1);
            _assistantButton.Checked = true;
        };
    }

    private void CloseAssistant()
    {
        _assistant?.Dispose();
        _assistant = null;
        if (_assistantButton != null) _assistantButton.Checked = false;
    }

    private async Task SendAssistantRequest(AssistantPanel panel, AssistantClient client, CancellationToken token)
    {
        var settings = _assistantSettings;
        if (!settings.Enabled || _assistant != panel || _assistantScript is not { } active || _openedFastFile is not { } session) return;
        var access = ScriptAccess;
        var game = session.GameVersionEnum;
        string platform = session.Platform;
        var nodes = new List<RawFileNode> { active };
        if (panel.Scope == AssistantScope.Workspace)
            nodes.AddRange(_rawFileNodes.Where(n => n != active && WaWScriptDocument.IsScript(n.FileName)));
        ScriptSource Snapshot(RawFileNode node) => new(node.FileName, node.RawFileContent ?? "",
            ReadOnly: access == AssistantAccess.ReadOnly || (node != active && access != AssistantAccess.Workspace),
            Allocation: access == AssistantAccess.CurrentScript && !node.IsCompressed ? node.MaxSize :
                _pendingWaWRawSizes.TryGetValue(node, out int size) ? size : null);
        var originals = nodes.Select(Snapshot).ToArray();
        var sources = originals.ToList();
        if (panel.Scope == AssistantScope.Selection)
        {
            var selections = ScriptArea.SelectionManager.SelectionCollection;
            if (selections.Count != 1 || selections[0].Length == 0 || textEditorControlEx1.Text != originals[0].Text)
                throw new InvalidOperationException("Select one block of script text before sending.");
            sources[0] = originals[0] with { Start = selections[0].Offset, Length = selections[0].Length };
        }
        var providers = panel.IncludeSources ? _scriptProviders.Values.SelectMany(p => p).ToArray() : [];
        sources.AddRange(providers.Select(doc => new ScriptSource(doc.Name, doc.Text, ReadOnly: true)));

        var mode = panel.Mode;
        string prompt = panel.Prompt;
        var reply = await Task.Run(() => client.RunAsync(settings.Model, new ScriptProject(sources, game, platform), prompt, mode, token), token);
        token.ThrowIfCancellationRequested();
        if (_assistant != panel || IsDisposed) return;
        panel.Answer = reply.Message;
        if (reply.Updates.Count == 0 || mode == AssistantMode.Ask || access == AssistantAccess.ReadOnly) return;

        EnsureCurrent();
        if (access == AssistantAccess.CurrentScript || mode == AssistantMode.Review || reply.Diagnostics.Count > 0)
        {
            using var review = new AssistantReviewForm(reply);
            if (review.ShowDialog(this) != DialogResult.OK)
            {
                panel.Answer = "Proposal discarded.\r\n\r\n" + reply.Message;
                return;
            }
            EnsureCurrent();
        }
        ApplyAssistantUpdates(nodes, reply.Updates);
        panel.Answer = (access == AssistantAccess.Workspace
            ? $"Applied {reply.Updates.Count} unsaved script change(s). Review in Changes or undo as one edit."
            : "Updated the current script. Use File → Save to keep your changes.") + "\r\n\r\n" + reply.Message;

        void EnsureCurrent()
        {
            token.ThrowIfCancellationRequested();
            if (!Enabled || _assistant != panel || _assistantSettings != settings || _openedFastFile != session || _assistantScript != active ||
                ScriptAccess != access || filesTreeView.SelectedNode?.Tag != active || mainTabControl.SelectedTab != rawFilesPage ||
                !nodes.Select(Snapshot).SequenceEqual(originals) || nodes.Any(n => !_rawFileNodes.Contains(n)) ||
                panel.IncludeSources && !providers.SequenceEqual(_scriptProviders.Values.SelectMany(p => p)))
                throw new InvalidOperationException("Scripts or context changed. Send the request again to use the latest text.");
        }
    }

    private void ApplyAssistantUpdates(IReadOnlyList<RawFileNode> nodes, IReadOnlyList<ScriptUpdate> updates)
    {
        // Check the whole batch before staging anything. A lossy UTF-8 decode cannot be saved verbatim.
        var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        var originals = new Dictionary<int, string>();
        foreach (var change in updates)
        {
            var node = nodes[change.File];
            if (node.RawFileContent != change.Original)
                throw new InvalidOperationException($"The contents of {change.Name} changed. Send the request again.");
            try { originals.Add(change.File, utf8.GetString(node.RawFileBytes)); }
            catch (DecoderFallbackException)
            {
                throw new InvalidDataException($"Cannot safely edit {change.Name}. Its original bytes contain invalid UTF-8.");
            }
        }
        if (!IsWaWPs3Open)
        {
            // Use the same text-change and undo path as typing in the active editor.
            if (ScriptAccess != AssistantAccess.CurrentScript || updates is not [{ File: 0 } change] ||
                nodes[0] != _assistantScript || textEditorControlEx1.Text != change.Original)
                throw new InvalidOperationException("Only the active script can be edited here.");
            var node = nodes[0];
            string pending = change.Pending.TrimEnd('\0');
            if (pending.Length == 0) throw new InvalidDataException("The editor cannot save an empty script in this format.");
            byte[] bytes = utf8.GetBytes(pending);
            if (node.IsCompressed ? CompressionHelper.CompressZlib(bytes).Length > node.CompressedSize : bytes.Length > node.MaxSize)
                throw new InvalidDataException("The edited script exceeds the available space. Reduce the change or resize the file first.");
            var document = textEditorControlEx1.Document;
            document.Replace(0, document.TextLength, pending);
            textEditorControlEx1.Refresh();
            return;
        }
        foreach (var change in updates)
        {
            var node = nodes[change.File];
            node.RawFileContent = change.Pending;
            node.HasUnsavedChanges = change.Pending != originals[change.File];
        }
        UpdateWaWSaveState();
        if (updates.Any(u => u.File == 0))
        {
            textEditorControlEx1.TextChanged -= textEditorControlEx1_TextChanged;
            try { textEditorControlEx1.SetTextAndRefresh(nodes[0].RawFileContent); }
            finally { textEditorControlEx1.TextChanged += textEditorControlEx1_TextChanged; }
        }
        RefreshScriptWorkspace();
        RefreshSelectionStatus();
    }
}
