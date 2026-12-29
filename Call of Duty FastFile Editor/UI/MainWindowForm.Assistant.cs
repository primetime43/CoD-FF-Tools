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
    private ToolStripMenuItem? _assistantMenu;
    private AssistantPanel? _assistant;
    private RawFileNode? _assistantScript;

    private AssistantAccess ScriptAccess => _openedFastFile?.GameVersionEnum switch
    {
        _ when textEditorControlEx1.IsReadOnly => AssistantAccess.ReadOnly,
        GameVersion.WaW when UsesWaWPendingEdits => AssistantAccess.Workspace,
        GameVersion.CoD4 or GameVersion.MW2 => AssistantAccess.CurrentScript,
        _ => AssistantAccess.ReadOnly
    };

    private int? ScriptAllocation(RawFileNode node)
    {
        if (_pendingWaWRawSizes.TryGetValue(node, out int size)) return size;
        return !node.IsCompressed && !CanResizeWaWRawFile(node) ? node.MaxSize : null;
    }

    private void UpdateAssistantToolbar(RawFileNode? node)
    {
        _assistantScript = WaWScriptDocument.IsScript(node?.FileName) ? node : null;
        // Navigation and diagnostics are available only with an active WaW script.
        foreach (ToolStripItem item in _scriptBar.Items)
            item.Available = item == _assistantButton || _activeScript != null;
        _scriptBar.Visible = _activeScript != null || (_assistantButton != null && _assistantScript != null);
        if (_assistantMenu != null) _assistantMenu.Available = _assistantScript != null;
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
        _assistantMenu?.Dispose();
        _assistantMenu = null;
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
        InstallSelectionActions();
        _scriptBar.Items.Insert(_scriptBar.Items.IndexOf(_sources) + 1, _assistantButton);
        UpdateAssistantToolbar(_assistantScript);
        _assistantButton.Click += (_, _) =>
        {
            if (_assistant != null) { CloseAssistant(); return; }
            OpenAssistant();
        };
    }

    private void OpenAssistant()
    {
        var settings = _assistantSettings;
        if (_assistant != null || _assistantScript == null || !settings.Enabled || _assistantButton == null) return;
        _assistant = new AssistantPanel(settings, ScriptAccess, _rawFileNodes.Count(n => WaWScriptDocument.IsScript(n.FileName)),
            _scriptProviders.Values.Sum(docs => docs.Length), new AssistantChatStore(_openedFastFile.FfFilePath, settings.Provider, settings.LocalPort),
            FollowAssistantLink, (panel, token) => SendAssistantRequest(panel, settings.CreateClient(), token), CloseAssistant);
        splitContainer1.Panel2.Controls.Add(_assistant);
        splitContainer1.Panel2.Controls.SetChildIndex(_assistant, 1);
        _assistantButton.Checked = true;
    }

    private void InstallSelectionActions()
    {
        var menu = textEditorControlEx1.ActiveTextAreaControl.ContextMenuStrip;
        if (menu == null) return;
        var actions = _assistantMenu = new ToolStripMenuItem("Assistant");
        menu.Items.Add(actions);
        void Opening(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            actions.Available = _assistantScript != null && _assistantSettings.Enabled &&
                ScriptArea.SelectionManager.SelectionCollection is [{ Length: > 0 }];
            actions.Enabled = _assistant?.Busy != true;
            foreach (ToolStripItem item in actions.DropDownItems)
                item.Available = item.Text == "Explain" || ScriptAccess != AssistantAccess.ReadOnly;
        }
        menu.Opening += Opening;
        actions.Disposed += (_, _) => menu.Opening -= Opening;
        Add("Explain", "Explain what this selection does and cite the relevant lines.");
        Add("Fix", "Find and fix bugs in this selection. Explain each change.");
        Add("Refactor", "Refactor this selection for readability without changing behavior.");
        Add("Modify", "Modify this selection to ");

        void Add(string name, string prompt) => actions.DropDownItems.Add(name, null, (_, _) =>
        {
            if (_assistant?.Busy == true || _assistantScript == null || !_assistantSettings.Enabled) return;
            if (_assistant?.Prompt.Length > 0 && MessageBox.Show(this, "Replace the current draft with this selection request?",
                "Assistant", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            OpenAssistant();
            _assistant?.PrepareSelection(name, prompt);
        });
    }

    private void FollowAssistantLink(ScriptLink link)
    {
        if (!_assistantSettings.Enabled || _assistantScript == null) return;
        bool Match(string name) => string.Equals(name.Replace('\\', '/'), link.Name.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
        if (link.Companion)
        {
            var docs = _scriptProviders.Values.SelectMany(p => p).Where(d => Match(d.Name)).Take(2).ToArray();
            if (docs.Length == 1 && Locate(docs[0].Text) is { } target)
            {
                GoToScript(new(docs[0], target.Offset, target.Length));
                return;
            }
        }
        else
        {
            var nodes = _rawFileNodes.Where(n => Match(n.FileName)).Take(2).ToArray();
            if (nodes.Length == 1 && Locate(nodes[0].RawFileContent) is { } target)
            {
                if (_activeScript != null && nodes[0] != _activeScript)
                {
                    _scriptHistory.Push((_activeScript, ScriptArea.Caret.Offset));
                    _scriptBack.Enabled = true;
                }
                SelectScript(nodes[0], target.Offset, target.Length);
                OpenAssistant();
                return;
            }
        }
        MessageBox.Show(this, "That script or line is missing or ambiguous in the loaded sources.", "Script reference");

        (int Offset, int Length)? Locate(string text)
        {
            using var reader = new StringReader(text);
            int offset = 0;
            for (int i = 1; reader.ReadLine() is { } line; i++)
            {
                if (i == link.Line) return (offset, line.Length);
                offset += line.Length;
                offset += text.AsSpan(offset).StartsWith("\r\n") ? 2 : 1;
            }
            return null;
        }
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
            Allocation: ScriptAllocation(node));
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
        var history = panel.History;
        var progress = panel.StartReply(active.FileName);
        var project = new ScriptProject(sources, game, platform);
        var reply = await Task.Run(() => client.RunAsync(settings.Model, project, prompt, mode, token, history, progress), token);
        token.ThrowIfCancellationRequested();
        if (_assistant != panel || IsDisposed) return;
        void Finish(string answer) => panel.FinishReply(ScriptChat.Resolve(prompt, answer, project, nodes.Count));
        if (reply.Updates.Count == 0 || mode == AssistantMode.Ask || access == AssistantAccess.ReadOnly)
        {
            Finish(reply.Message);
            return;
        }

        EnsureCurrent();
        if (access == AssistantAccess.CurrentScript || mode == AssistantMode.Review || reply.Diagnostics.Count > 0)
        {
            using var review = new ScriptReviewForm(reply.Updates, string.Join(Environment.NewLine,
                reply.Diagnostics.Prepend(ScriptChat.Resolve(prompt, reply.Message, project, nodes.Count).Answer)));
            if (review.ShowDialog(this) != DialogResult.OK)
            {
                Finish("Proposal discarded.\r\n\r\n" + reply.Message);
                return;
            }
            EnsureCurrent();
        }
        ApplyScriptUpdates(nodes, reply.Updates);
        Finish((access == AssistantAccess.Workspace
            ? $"Applied {reply.Updates.Count} unsaved script change(s). Review in Changes or undo as one edit."
            : "Updated the current script. Use File → Save to keep your changes.") + "\r\n\r\n" + reply.Message);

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

    private void ApplyScriptUpdates(IReadOnlyList<RawFileNode> nodes, IReadOnlyList<ScriptUpdate> updates)
    {
        // Check the whole batch before staging anything. A lossy UTF-8 decode cannot be saved verbatim.
        var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        var originals = new Dictionary<int, string>();
        foreach (var change in updates)
        {
            var node = nodes[change.File];
            if (node.RawFileContent != change.Original)
                throw new InvalidOperationException($"The contents of {change.Name} changed. Review the changes again.");
            if (UsesWaWPendingEdits && ScriptAllocation(node) is int limit && utf8.GetByteCount(change.Pending.AsSpan().TrimEnd('\0')) > limit)
                throw new InvalidDataException($"{change.Name} exceeds its {limit:N0}-byte allocation. Reduce the change or resize the file first.");
            try { originals.Add(change.File, utf8.GetString(node.RawFileBytes)); }
            catch (DecoderFallbackException)
            {
                throw new InvalidDataException($"Cannot safely edit {change.Name}. Its original bytes contain invalid UTF-8.");
            }
        }
        if (!UsesWaWPendingEdits)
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
        if (filesTreeView.SelectedNode?.Tag is RawFileNode active && updates.Any(u => nodes[u.File] == active))
        {
            textEditorControlEx1.TextChanged -= textEditorControlEx1_TextChanged;
            try { textEditorControlEx1.SetTextAndRefresh(active.RawFileContent); }
            finally { textEditorControlEx1.TextChanged += textEditorControlEx1_TextChanged; }
        }
        RefreshScriptWorkspace();
        RefreshSelectionStatus();
    }
}
