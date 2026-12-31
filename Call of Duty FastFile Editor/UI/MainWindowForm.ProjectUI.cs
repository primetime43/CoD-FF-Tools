using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly ToolStrip _projectBar = new() { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden,
        Padding = new Padding(6, 4, 6, 4), Visible = false };
    private readonly ToolStripLabel _projectName = new();
    private readonly ToolStripComboBox _filePicker = new() { DropDownStyle = ComboBoxStyle.DropDownList,
        AutoSize = false, Width = 240, DropDownWidth = 380, AccessibleName = "Active project FastFile" };
    private readonly ToolStripLabel _fileCount = new();

    private readonly ToolStripMenuItem _projectMenu = new("Project");
    private readonly ToolStripMenuItem _saveProjectAs = new("Save project as…");

    private void InitializeModProjects()
    {
        var menu = _projectMenu;
        menuStripTopToolbar.Items.Insert(1, menu);
        var start = menu.DropDownItems.Add("New mod project…", null, async (_, _) =>
        {
            if (_openedFastFile == null) await ChooseMembers();
            else await AddMembers([]);
        });
        menu.DropDownItems.Add("Open mod project…", null, async (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "FastFile mod project|*.ffmod", Title = "Open mod project" };
            if (picker.ShowDialog(this) == DialogResult.OK) await OpenProject(picker.FileName);
        });
        var add = menu.DropDownItems.Add("Add FastFiles…", null, async (_, _) => await ChooseMembers());
        int firstAction = menu.DropDownItems.Count;
        menu.DropDownItems.Add(new ToolStripSeparator());
        _saveProjectAs.Click += (_, _) => SaveProject(true);
        menu.DropDownItems.Add(_saveProjectAs);
        menu.DropDownItems.Add("Build changed FastFiles…", null, async (_, _) => await BuildProject());
        menu.DropDownItems.Add(new ToolStripSeparator());
        var remove = menu.DropDownItems.Add("Remove active FastFile…", null, (_, _) => RemoveMember());
        menu.DropDownOpening += (_, _) =>
        {
            start.Available = _member == null;
            add.Available = _openedFastFile != null;
            start.Text = _member == null && _openedFastFile != null ? "Start project with current FastFile" : "New mod project…";
            for (int i = firstAction; i < menu.DropDownItems.Count; i++) menu.DropDownItems[i].Available = _member != null;
            remove.Enabled = _members.Count > 1;
        };

        _workspace.Controls.Add(_projectBar);
        _projectBar.SendToBack();
        _projectBar.Items.AddRange(new ToolStripItem[] { _projectName, new ToolStripSeparator(), _filePicker,
            new ToolStripButton("Add FastFiles…", null, async (_, _) => await ChooseMembers()),
            new ToolStripSeparator(), new ToolStripButton("Build changed files…", null, async (_, _) => await BuildProject())
            { ToolTipText = "Write verified copies of all modified FastFiles to a separate folder" }, _fileCount });
        _filePicker.ComboBox.SelectionChangeCommitted += (_, _) =>
        {
            if (_filePicker.SelectedItem is ProjectMember next) SwitchMember(next);
        };
        Disposed += (_, _) => ReleaseProject();
    }

    // Move the original commands so their shortcuts and enabled state follow the active document.
    private void UpdateProjectCommands(bool active)
    {
        var project = _projectMenu.DropDownItems;
        if (project.Contains(saveFastFileToolStripMenuItem) == active) return;
        if (active)
        {
            project.Insert(project.IndexOf(_saveProjectAs), saveFastFileToolStripMenuItem);
            project.Insert(project.IndexOf(_saveProjectAs) + 1, saveFastFileAsToolStripMenuItem);
            project.Add(toolStripMenuItem1);
        }
        else
        {
            var file = fileToolStripMenuItem.DropDownItems;
            file.Insert(file.IndexOf(toolStripSeparator4), saveFastFileToolStripMenuItem);
            file.Insert(file.IndexOf(toolStripSeparator4), saveFastFileAsToolStripMenuItem);
            file.Insert(file.IndexOf(exitToolStripMenuItem), toolStripMenuItem1);
        }
    }

    private void UpdateProjectBar()
    {
        bool active = _member != null;
        UpdateProjectCommands(active);
        _projectBar.Visible = active;
        _quickSave.Text = active ? "Save project" : "Save";
        _quickSave.ToolTipText = active ? "Save all project edits (Ctrl+S). Original FastFiles stay unchanged." : "Save (Ctrl+S)";
        saveFastFileToolStripMenuItem.Text = active ? "Save project" : "Save FastFile";
        saveFastFileToolStripMenuItem.ToolTipText = _quickSave.ToolTipText;
        saveFastFileAsToolStripMenuItem.Text = active ? "Build active FastFile…" : "Save FastFile As...";
        toolStripMenuItem1.Text = active ? "Close project" : "Close FastFile";
        toolStripMenuItem1.ToolTipText = active ? "Close the current project" : "Close the currently opened FastFile";
        if (!_filePicker.Items.Cast<ProjectMember>().SequenceEqual(_members))
        {
            _filePicker.Items.Clear();
            _filePicker.Items.AddRange(_members.ToArray());
        }
        if (_member == null) return;
        _filePicker.SelectedItem = _member;
        _filePicker.ToolTipText = _member.File.FfFilePath;
        _projectName.ToolTipText = _projectPath ?? "Use Ctrl+S to save this project.";
        _projectName.Text = Path.GetFileName(_projectPath) ?? "New project";
        bool dirty = ProjectDirty;
        _fileCount.Text = $"  {_members.Count} {(_members.Count == 1 ? "file" : "files")}  ·  {(dirty ? "Unsaved changes" : "Project saved")}";
        this.SetProgramTitle($"{_projectName.Text}  /  {_member.Name}");
        if (dirty) Text += "*";
    }

    private void ProjectError(Exception ex) =>
        MessageBox.Show(this, ex.Message, "Mod project", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private async Task ChooseMembers()
    {
        using var dialog = new OpenFileDialog { Multiselect = true, Filter = "World at War PS3 FastFiles|*.ff",
            Title = "Choose one or more FastFiles for the mod project" };
        if (dialog.ShowDialog(this) == DialogResult.OK) await AddMembers(dialog.FileNames);
    }

    private async Task AddMembers(string[] paths)
    {
        if (_isLoading || _menuPropsGrid?.EndEdit() == false) return;
        if (_openedFastFile != null && (!IsWaWPs3Open || _openedFastFile.IsFromZoneFile || _processResult == null ||
            !_openedFastFile.FfFilePath.EndsWith(".ff", StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, "Close the current file first. Mod projects use World at War PS3 .ff files.", "Mod project");
            return;
        }
        var pending = new List<ProjectMember>();
        try
        {
            var known = _members.Select(m => m.File.FfFilePath).ToList();
            if (_openedFastFile != null && _member == null) known.Add(_openedFastFile.FfFilePath);
            var additions = paths.Except(known, StringComparer.OrdinalIgnoreCase).ToArray();
            CheckNames(known.Concat(additions));
            if (additions.Length == 0 && _member != null)
            {
                if (paths.Length > 0) SwitchMember(_members.First(m => SamePath(m.File.FfFilePath, paths[0])));
                return;
            }
            ShowLoading("Preparing project…");
            foreach (string path in additions)
            {
                _loadingLabel.Text = $"Opening {Path.GetFileName(path)}…";
                pending.Add(await Task.Run(() => LoadMember(path, null, new Dictionary<string, string>())));
            }
            if (_openedFastFile != null && _member == null)
            {
                var current = _openedFastFile;
                string hash = await Task.Run(() => WaWModProject.Fingerprint(current.ZoneFilePath));
                _member = new(current, _processResult, hash);
                _members.Add(_member);
            }
            RememberActiveMember();
            _members.AddRange(pending);
            pending.Clear();
            _membershipChanged = true;
            BindMember(_member ?? _members.First());
            foreach (string path in additions) RememberOpenedFile(path);
        }
        catch (Exception ex) { ProjectError(ex); }
        finally
        {
            foreach (var entry in pending) entry.Release();
            if (_isLoading) HideLoading();
        }
    }

    private static void CheckNames(IEnumerable<string> paths)
    {
        var duplicate = paths.GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null) throw new InvalidDataException($"Two files are named {duplicate.Key}. Choose one version per project.");
    }

    private async Task OpenProject(string path)
    {
        if (_isLoading) return;
        // Saving over the project being reopened must happen before reading its contents.
        if (_member != null && !ConfirmProjectClose()) return;
        var pending = new List<ProjectMember>();
        try
        {
            ShowLoading("Reading project…");
            var project = await Task.Run(() => WaWModProject.Read(path));
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var names = project.Files.Select(f => f.Name).Concat(project.Files.SelectMany(f => f.Values)
                .Select(p => p.Provider).OfType<string>()).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
            {
                string? source = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, name);
                if (!File.Exists(source))
                    source = _recentFiles.Paths.FirstOrDefault(p => Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase) && File.Exists(p));
                if (source == null)
                {
                    source = LocateOriginal(name);
                    if (source == null) return;
                }
                paths.Add(name, source);
            }
            foreach (var file in project.Files)
            {
                _loadingLabel.Text = $"Checking {file.Name}…";
                while (true)
                {
                    try
                    {
                        pending.Add(await Task.Run(() => LoadMember(paths[file.Name], file, paths)));
                        break;
                    }
                    catch (InvalidDataException ex) when (ex.InnerException is InvalidDataException)
                    {
                        if (MessageBox.Show(this, ex.Message + "\n\nLocate a different original?", "Open project",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                        var alternate = LocateOriginal(file.Name);
                        if (alternate == null) return;
                        paths[file.Name] = alternate;
                    }
                }
            }
            HideLoading();
            if (_member != null) ReleaseProject();
            else if (_openedFastFile != null)
            {
                SaveCloseFastFileAndCleanUp(true);
                if (_openedFastFile != null) return;
            }
            _members.AddRange(pending);
            pending.Clear();
            _projectPath = path;
            BindMember(_members.First(m => m.Name.Equals(project.Active, StringComparison.OrdinalIgnoreCase)));
            foreach (var member in _members) RememberOpenedFile(member.File.FfFilePath);
        }
        catch (Exception ex) { ProjectError(ex); }
        finally
        {
            foreach (var member in pending) member.Release();
            if (_isLoading) HideLoading();
        }
    }

    private string? LocateOriginal(string name)
    {
        using var dialog = new OpenFileDialog { Title = $"Locate original {name}", FileName = name,
            Filter = "World at War PS3 files|*.ff;*.zone" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return null;
        if (!string.Equals(Path.GetFileName(dialog.FileName), name, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected a file named {name}.");
        return dialog.FileName;
    }

    private async Task BuildProject()
    {
        if (_member == null || _menuPropsGrid?.EndEdit() == false) return;
        RememberActiveMember();
        var changed = _members.Where(m => m.Current.Differences(new()).Count > 0).ToArray();
        if (changed.Length == 0)
        {
            MessageBox.Show(this, "There are no changes to build.", "Build project");
            return;
        }
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose a destination for a new folder of verified FastFiles.", UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string folder = Path.Combine(dialog.SelectedPath, (Path.GetFileNameWithoutExtension(_projectPath) ?? "Mod") + " build");
        try
        {
            ShowLoading("Building project…");
            var progress = new Progress<string>(name => _loadingLabel.Text = $"Building and verifying {name}…");
            await Task.Run(() => BuildProjectTo(folder, changed, progress));
            MessageBox.Show(this, $"Built and verified {changed.Length} FastFile(s).\n{folder}", "Build complete");
        }
        catch (Exception ex) { ProjectError(ex); }
        finally { HideLoading(); }
    }

    private static void BuildProjectTo(string folder, ProjectMember[] changed, IProgress<string>? progress)
    {
        string staging = folder + $".{Guid.NewGuid():N}.tmp";
        try
        {
            if (Directory.Exists(folder) || File.Exists(folder))
                throw new IOException($"The output already exists. Move it or choose a different destination.\n{folder}");
            Directory.CreateDirectory(staging);
            foreach (var member in changed)
            {
                progress?.Report(member.Name);
                try { BuildMember(member, Path.Combine(staging, member.Name)); }
                catch (Exception ex) { throw new InvalidDataException($"{member.Name} — {ex.Message}", ex); }
            }
            Directory.Move(staging, folder);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                foreach (var member in changed) File.Delete(Path.Combine(staging, member.Name));
                Directory.Delete(staging);
            }
        }
    }

    private void RemoveMember()
    {
        if (_member == null || _members.Count < 2 || _menuPropsGrid?.EndEdit() == false) return;
        var old = _member;
        if (MessageBox.Show(this, $"Remove {old.Name} and discard its project edits? The original file stays on disk.",
            "Remove FastFile", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        _members.Remove(old);
        _membershipChanged = true;
        BindMember(_members[0]);
        if (old.Temporary) old.Release();
        else DeleteWorkingZone(old.File);
    }
}
