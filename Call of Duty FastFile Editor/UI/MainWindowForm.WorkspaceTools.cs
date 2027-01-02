using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly Panel _toolHost = new() { Dock = DockStyle.Bottom, Visible = false };
    private readonly ToolStripButton _changesTool = new("Changes");
    private readonly ListView _changeRows = new()
    {
        View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true, MultiSelect = false,
        AccessibleName = "Pending changes", BorderStyle = BorderStyle.None
    };
    private readonly Label _changeHint = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
    private readonly TextBox _validation = new()
    {
        Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill, AccessibleName = "Zone header checks"
    };
    private readonly RichTextBox _propertyText = new()
    {
        ReadOnly = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, DetectUrls = false,
        AccessibleName = "Selection details", ScrollBars = RichTextBoxScrollBars.Vertical
    };
    private Control? _selectionSource;
    private (string Type, string Name, int Offset)[] _displayedChanges = [];

    private void InitializeWorkspaceTools(Panel center, ToolStripMenuItem validate)
    {
        var tools = new ToolStrip { Dock = DockStyle.Bottom, GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4, 3, 4, 3) };
        var splitter = new Splitter { Dock = DockStyle.Bottom, Height = 5, MinSize = 95, MinExtra = 150, Visible = false };
        _toolHost.Height = LogicalToDeviceUnits(200);
        center.Controls.Add(splitter);
        center.Controls.Add(_toolHost);
        center.Controls.Add(tools);
        _changeRows.Columns.Add("Type", LogicalToDeviceUnits(145));
        _changeRows.Columns.Add("Asset or field", LogicalToDeviceUnits(375));
        _changeRows.Columns.Add("Zone offset", LogicalToDeviceUnits(110));
        _changeRows.DoubleClick += (_, _) => ReviewChanges();
        var changes = new Panel { Dock = DockStyle.Fill };
        changes.Controls.Add(_changeRows);
        changes.Controls.Add(_changeHint);
        var checks = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        checks.Controls.Add(_validation);
        var actions = new ToolStrip { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden };
        actions.Items.Add("View zone header", null, (_, _) => OpenWorkspacePage(zoneFileTabPage));
        actions.Items.Add("Validate FastFile…", null, (_, _) => validate.PerformClick());
        checks.Controls.Add(actions);
        var collapse = new ToolStripButton { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Expand panel", AccessibleName = "Toggle panel" };
        collapse.SetGlyph("\uE70E");
        ToolStripButton? current = null, last = null;
        foreach (var (button, panel) in new (ToolStripButton, Control)[] {
            (_changesTool, changes), (new("Validation"), checks), (new("Logs"), new FastFileLib.WinForms.LogsTabPage { Dock = DockStyle.Fill }) })
        {
            panel.Visible = false;
            _toolHost.Controls.Add(panel);
            button.Padding = new Padding(9, 4, 9, 4);
            button.SetGlyph(panel == changes ? "\uE8FD" : panel == checks ? "\uE930" : "\uE9F9");
            tools.Items.Add(button);
            button.Click += (_, _) =>
            {
                if (current != null) current.Checked = false;
                current = current == button ? null : button;
                last = button;
                foreach (Control child in _toolHost.Controls) child.Visible = current != null && child == panel;
                splitter.Visible = _toolHost.Visible = button.Checked = current != null;
                collapse.SetGlyph(current == null ? "\uE70E" : "\uE70D");
                collapse.ToolTipText = current == null ? "Expand panel" : "Collapse panel";
                UpdateWorkspaceTools();
            };
            viewToolStripMenuItem.DropDownItems.Add(button.Text, null, (_, _) => button.PerformClick());
        }
        collapse.Click += (_, _) => (last ?? _changesTool).PerformClick();
        tools.Items.Add(collapse);
    }

    private WeakReference<FastFile>? _checkedFile;
    private string? _checkedPath, _checkedOriginal, _bootStatus;

    private bool HasBootCheck => _checkedFile != null && _checkedFile.TryGetTarget(out var file) &&
        ReferenceEquals(file, _openedFastFile);

    private string? SavedOriginal(string? path) =>
        HasBootCheck && path == _checkedPath ? _checkedOriginal : null;

    private async void StartBootCheck(string path, string? original = null)
    {
        if (WaWFeatures.Target is not (Platform.PS3 or Platform.Xbox360)) return;
        var platform = WaWFeatures.Target;
        var check = _checkedFile = new WeakReference<FastFile>(_openedFastFile);
        _checkedPath = path;
        _checkedOriginal = File.Exists(original) ? original :
            path.EndsWith(".ff", StringComparison.OrdinalIgnoreCase) && File.Exists(path + ".bak") ? path + ".bak" : null;
        string? baseline = _checkedOriginal;
        string? saved = _saveState.Text;
        _bootStatus = "Checking saved file…";
        string message, badge;
        try
        {
            var result = await Task.Run(() => WaWBootDiagnostics.Validate(path, original: baseline, target: platform));
            message = result.Boot!.Brief().ReplaceLineEndings(Environment.NewLine);
            badge = result.Status switch
            {
                WaWValidationStatus.Failed => "Boot check failed",
                _ when result.Boot.Findings.FirstOrDefault()?.Evidence == WaWBootEvidence.LikelyCause => "Possible startup issue",
                WaWValidationStatus.Incomplete => "Boot checks incomplete",
                _ => "Offline checks passed"
            };
        }
        catch (Exception ex)
        {
            badge = "Boot check unavailable";
            message = ex.Message;
        }
        if (IsDisposed || Disposing || _checkedFile != check || !HasBootCheck) return;
        _bootStatus = $"Saved {Path.GetFileName(path)}    ·    {message}\r\nTools → Validate FastFile for details.";
        if (_saveState.Text == saved && !_hasUnsavedChanges)
            _saveState.Text += $" · {badge} (Validation)";
        UpdateWorkspaceTools();
    }

    private void UpdateWorkspaceTools()
    {
        bool loaded = mainTabControl.Visible;
        bool staged = loaded && UsesWaWPendingEdits;
        _quickSave.Enabled = loaded && saveFastFileToolStripMenuItem.Enabled;
        _quickUndo.Enabled = staged && (_historyIndex > 0 || _menuPropsGrid?.IsCurrentCellDirty == true);
        _quickRedo.Enabled = staged && _historyIndex + 1 < _history.Count;
        var state = _history[_historyIndex];
        int count = staged ? state.Raw.Count + state.Sizes.Count + state.Localized.Count + state.Cells.Count + state.Menus.Count +
            state.Values.Count + state.Clips.Count + state.Entities.Count + state.DoorCosts.Count + state.Links.Count + state.Lights.Count +
            state.Removed.Count + state.Poses.Count : 0;
        if (loaded && HasPendingRawEdits) count = _rawFileNodes.Count(n => n.HasUnsavedChanges);
        if (loaded && HasIw4MapChanges)
            count = _iw4Placements.Count + _pendingClips.Count + _pendingEntityMoves.Values.Sum(e => e.Positions.Count);
        string badge = count == 0 ? "" : $"  ({count:N0})";
        _changesTool.Text = "Changes" + badge;
        _quickReview.Text = "Review changes" + badge;
        _quickReview.Enabled = loaded && (HasIw4MapChanges || HasPendingRawEdits) || staged && (count > 0 || _menuPropsGrid?.IsCurrentCellDirty == true);
        if (_validation.Visible)
        {
            _validation.Text = !loaded || _zoneHeader == null ? "Open a file to see zone header checks." :
                (HasBootCheck ? _bootStatus + "\r\n\r\n" : "") +
                "Loaded zone header    ·    " + _zoneHealth.Text + "\r\n" + _zoneHeader.Headline +
                "\r\n\r\nValidate FastFile checks the saved file on disk. Pending changes are excluded.\r\n" +
                string.Join("\r\n", _zoneHeader.Fields.Where(f => f.Severity is ZoneFieldSeverity.Warning or ZoneFieldSeverity.Critical)
                    .Select(f => $"{f.DisplayName}    {f.Status}"));
        }
        if (!_changesTool.Checked)
        {
            if (_displayedChanges.Length > 0)
            {
                _changeRows.Items.Clear();
                _displayedChanges = [];
            }
            return;
        }
        var rows = count == 0 ? [] : PendingChanges().Select(c => (c.Type, c.Name, c.Offset)).ToArray();
        _changeHint.Text = loaded && CanEditIw4Map ? "No staged map changes" : loaded && !staged && !UsesRawFileOnlyEdits ? "Change review requires a supported World at War zone with verified asset ranges." : "No staged changes";
        _changeRows.Visible = rows.Length > 0;
        _changeHint.Visible = rows.Length == 0;
        if (_displayedChanges.SequenceEqual(rows)) return;
        _displayedChanges = rows;
        _changeRows.BeginUpdate();
        try
        {
            _changeRows.Items.Clear();
            foreach (var change in rows)
                _changeRows.Items.Add(new ListViewItem(new[] { change.Type, change.Name, $"0x{change.Offset:X}" }));
        }
        finally { _changeRows.EndUpdate(); }
    }

    private void UpdateWorkspaceProperties(TabPage? active, RawFileNode? raw)
    {
        var preview = active == _renderedMapPage ? active.Controls.OfType<IMapInspectorHost>().FirstOrDefault() : null;
        foreach (var inspector in _propertyHost.Controls.OfType<Panel>())
            inspector.Visible = inspector == preview?.Inspectors && preview.HasInspector;
        _propertyText.Visible = preview?.HasInspector != true;
        WatchSelection(active);
        if (preview?.HasInspector == true) return;

        var fields = new List<(string Name, string? Value)>();
        string title = active?.Text ?? "Properties";
        if (raw != null)
        {
            title = Path.GetFileName(raw.FileName);
            fields.Add(("Raw file", raw.FileName));
            fields.Add(("Zone offset", $"0x{raw.StartOfFileHeader:X}"));
            if (raw.RawFileBytes != null) fields.Add(("Original size", $"{raw.RawFileBytes.Length:N0} bytes"));
            fields.Add(("Current", selectedFileCurrentSizeStatusLabel.Text));
            fields.Add(("Storage", selectedFileMaxSizeStatusLabel.Text));
            fields.Add(("Status", raw.HasUnsavedChanges ? "Modified" : "Unchanged"));
        }
        else if (_selectionSource is ListView list && list.SelectedItems.Count > 0)
        {
            var item = list.SelectedItems[0];
            for (int i = 0; i < Math.Min(list.Columns.Count, item.SubItems.Count); i++)
                fields.Add((list.Columns[i].Text, item.SubItems[i].Text));
        }
        else if (_selectionSource is DataGridView grid && grid.CurrentRow is { } row)
        {
            foreach (DataGridViewCell cell in row.Cells)
                if (cell.Visible) fields.Add((grid.Columns[cell.ColumnIndex].HeaderText, cell.FormattedValue?.ToString()));
        }
        else if (_selectionSource is TreeView tree && tree.SelectedNode != null)
            fields.Add(("Selection", tree.SelectedNode.FullPath));
        else if (active == _renderedMapPage)
            fields.Add(("Scene", preview is Iw4WorldViewer
                ? "Use Spawns to move a marker, Player clips to inspect barriers, or Edit props to place a model. Entity links shows target connections."
                : "Enable Edit props or Player clips to inspect and edit a placement or barrier."));
        else if (active == rawFilesPage)
            fields.Add(("Raw files", "Select a file to inspect its size and storage."));
        if (mainTabControl.Visible && _openedFastFile != null)
        {
            fields.Add(("Source", Path.GetFileName(_openedFastFile.IsFromZoneFile ? _openedFastFile.ZoneFilePath : _openedFastFile.FfFilePath)));
            fields.Add(("Zone", _zoneHeader?.Headline));
        }
        else fields.Add(("Selection", "Open a file to inspect its assets."));

        _propertyText.Clear();
        using var bold = new Font(_propertyText.Font, FontStyle.Bold);
        void Write(string text, Font font, Color color)
        {
            _propertyText.SelectionFont = font;
            _propertyText.SelectionColor = color;
            _propertyText.SelectionIndent = _propertyText.SelectionRightIndent = LogicalToDeviceUnits(12);
            _propertyText.AppendText(text);
        }
        Write("\n" + title + "\n\n", bold, ThemeManager.Accent);
        foreach (var (name, value) in fields)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            Write(name + "\n", bold, ThemeManager.Muted);
            Write((value.Length > 1000 ? value[..1000] + "…" : value) + "\n\n", _propertyText.Font, ThemeManager.Text);
        }
        _propertyText.Select(0, 0);
        _propertyText.ScrollToCaret();
    }

    private void WatchSelection(TabPage? active)
    {
        // Only subscribe to the active view. Discard subscriptions when dynamic assets are rebuilt.
        static Control? Find(Control root)
        {
            if (root is ListView or TreeView or DataGridView) return root;
            foreach (Control child in root.Controls)
                if (child.Visible && Find(child) is { } found) return found;
            return null;
        }
        Control? source = active == null || active == _renderedMapPage || active == rawFilesPage ? null : Find(active);
        if (_selectionSource == source) return;
        if (_selectionSource is ListView oldList) oldList.SelectedIndexChanged -= SelectionChanged;
        if (_selectionSource is TreeView oldTree) oldTree.AfterSelect -= SelectionChanged;
        if (_selectionSource is DataGridView oldGrid) oldGrid.SelectionChanged -= SelectionChanged;
        _selectionSource = source;
        if (source is ListView list) list.SelectedIndexChanged += SelectionChanged;
        if (source is TreeView tree) tree.AfterSelect += SelectionChanged;
        if (source is DataGridView grid) grid.SelectionChanged += SelectionChanged;
    }

    private void SelectionChanged(object? sender, EventArgs e) => QueueWorkspace();
}
