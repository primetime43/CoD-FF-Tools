using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private sealed class ProjectMember(FastFile file, AssetRecordCollection records, string fingerprint)
    {
        public FastFile File { get; } = file;
        public AssetRecordCollection Records = records;
        public string Name => Path.GetFileName(File.FfFilePath);
        public string Fingerprint { get; } = fingerprint;
        public List<EditState> History = [new()];
        public int Index;
        public EditState Current => History[Index];
        public EditState Saved = new();
        public string? View;
        public RawFileNode? Selection;
        public int Caret;
        public WaWScriptDocument[]? Scripts;
        public Dictionary<string, WaWScriptDocument[]> ManualSources = new(StringComparer.OrdinalIgnoreCase);
        public bool Temporary;
        public override string ToString() => Name;

        public void Release()
        {
            if (!Temporary) return;
            try { System.IO.File.Delete(File.ZoneFilePath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private readonly List<ProjectMember> _members = [];
    private ProjectMember? _member;
    private string? _projectPath;
    private bool _membershipChanged;
    private IEnumerable<ProjectMember> ProjectPeers() => _members.Where(m => m != _member);

    private WaWXAnimModelSource[] CompanionModels() => ProjectPeers().Select(m =>
            new WaWXAnimModelSource(m.File.FfFilePath, m.File.OpenedFastFileZone.Data, m.Records.WaWAssetRanges))
        .Concat(_animationModelSources.Where(s => s.Target == WaWFeatures.Target && !_members.Any(m => SamePath(s.Path, m.File.FfFilePath))))
        .ToArray();

    private static ProjectMember LoadMember(string path, WaWModFile? edits, IReadOnlyDictionary<string, string> sources)
    {
        string temp = Path.Combine(Path.GetTempPath(), $"ffproject-{Guid.NewGuid():N}.zone");
        try
        {
            var file = new FastFile(path, temp);
            if (!file.IsValid || !file.IsCod5File || file.Platform != "PS3" ||
                !Path.GetExtension(path).Equals(".ff", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Projects support World at War PS3 FastFiles (.ff).");
            if (!FastFileProcessor.TryDecompress(path, temp, out _, out string? error))
                throw new InvalidDataException(error ?? "Decompression failed.");
            string hash = WaWModProject.Fingerprint(temp);
            edits?.CheckOriginal(hash);
            file.LoadZone();
            var member = new ProjectMember(file, ParseAssetRecords(file), hash) { Temporary = true };
            if (edits != null)
            {
                var changes = ImportEdits(member, edits, sources);
                if (changes.Differences(member.Current).Count != 0)
                {
                    member.History.Add(changes);
                    member.Index++;
                }
                member.Saved = member.Current;
            }
            return member;
        }
        catch (Exception ex)
        {
            File.Delete(temp);
            throw new InvalidDataException($"{Path.GetFileName(path)} — {ex.Message}", ex);
        }
    }

    private void RememberActiveMember()
    {
        if (_member == null) return;
        var edits = CaptureEdits(null);
        if (edits.Differences(_member.Current).Contains(ChangeArea.RawFile)) _member.Scripts = null;
        _member.Records = _processResult;
        _member.History = [.. _history];
        _member.Index = _historyIndex;
        _member.History[_historyIndex] = edits;
        _member.View = mainTabControl.SelectedTab?.Text;
        _member.Selection = filesTreeView.SelectedNode?.Tag as RawFileNode;
        _member.Caret = ScriptArea.Caret.Offset;
        _member.ManualSources = _scriptProviders.Where(p => !_members.Any(m => SamePath(m.File.FfFilePath, p.Key)))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
    }

    private void BindMember(ProjectMember next)
    {
        _restoring = true;
        try
        {
            _openedFastFile = null!;
            ResetAllViews(keepRecords: true);
            _member = next;
            _openedFastFile = next.File;
            _selectedAssetTypes = null;
            ApplyAssetRecords(next.Records);
            _history.Clear();
            _history.AddRange(next.History);
            _historyIndex = next.Index;
            var empty = new EditState();
            RestoreState(empty, next.Current, next.Current.Differences(empty), valuesInZone: true);
            foreach (var (path, docs) in next.ManualSources) _scriptProviders[path] = docs;
            foreach (var peer in ProjectPeers())
            {
                peer.Scripts ??= peer.Records.RawFileNodes.Where(n => WaWScriptDocument.IsScript(n.FileName))
                    .Select(n => new WaWScriptDocument(n.FileName, n.RawFileContent ?? "", peer.File.FfFilePath)).ToArray();
                if (peer.Scripts.Length > 0) _scriptProviders[peer.File.FfFilePath] = peer.Scripts;
            }
            if (_scriptProviders.Count != 0) ScriptSourcesChanged();
            rawFilesSearchTextBox?.Clear();
            LoadZoneDataToUI();
            EnableUI_Elements();
            UIManager.UpdateLoadedFileNameStatusStrip(loadedFileNameStatusLabel, next.File);
            if (next.Selection is { } raw)
            {
                filesTreeView.SelectedNode = FindTreeNodeByTag(filesTreeView.Nodes, raw);
                if (_activeScript == raw) Jump(textEditorControlEx1, next.Caret, 0);
            }
            if (next.View == null && mainTabControl.TabPages.Contains(rawFilesPage))
                mainTabControl.SelectedTab = rawFilesPage;
            else if (mainTabControl.TabPages.Cast<TabPage>().FirstOrDefault(t => t.Text == next.View) is { } tab)
                mainTabControl.SelectedTab = tab;
            UpdateWaWSaveState();
            UpdateProjectBar();
        }
        finally { _restoring = false; }
    }

    private void SwitchMember(ProjectMember next)
    {
        if (_member == next || _isLoading) return;
        if (_menuPropsGrid?.EndEdit() == false) { UpdateProjectBar(); return; }
        var previous = _member;
        RememberActiveMember();
        try { BindMember(next); }
        catch (Exception ex)
        {
            if (previous != null) BindMember(previous);
            ProjectError(ex);
        }
    }

    private bool ProjectDirty => _membershipChanged || _members.Any(m =>
        (m == _member ? _history[_historyIndex] : m.Current).Differences(m.Saved).Count != 0);

    private bool SaveProject(bool saveAs = false)
    {
        if (_member == null || _menuPropsGrid?.EndEdit() == false) return false;
        string? path = _projectPath;
        if (saveAs || path == null)
        {
            using var dialog = new SaveFileDialog
            {
                Filter = "FastFile mod project|*.ffmod", DefaultExt = "ffmod", Title = "Save mod project",
                FileName = Path.GetFileName(path ?? Path.ChangeExtension(_member.Name, ".ffmod"))
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return false;
            path = dialog.FileName;
        }
        try
        {
            RememberActiveMember();
            var project = new WaWModProject(WaWModProject.CurrentVersion, _member.Name, _members.Select(ExportEdits).ToArray());
            project.Save(path);
            _projectPath = path;
            foreach (var member in _members) member.Saved = member.Current;
            _membershipChanged = false;
            _typingTarget = null;
            UpdateProjectBar();
            return true;
        }
        catch (Exception ex) { ProjectError(ex); return false; }
    }

    private bool ConfirmProjectClose()
    {
        if (_menuPropsGrid?.EndEdit() == false) return false;
        if (!ProjectDirty) return true;
        var choice = MessageBox.Show(this, "Save changes across all FastFiles to a mod project before closing? Your original FastFiles will stay unchanged.",
            "Unsaved project", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return choice == DialogResult.No || choice == DialogResult.Yes && SaveProject();
    }

    private void ReleaseProject()
    {
        foreach (var member in _members)
            if (member.Temporary) member.Release();
            else DeleteWorkingZone(member.File);
        _member = null;
        _members.Clear();
        _projectPath = null;
        _membershipChanged = false;
    }
}
