using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal enum ChangeArea { RawFile, Allocation, Localize, Map, Value, Menu, StringTable }
internal sealed record ChangeDetail(string Field, string Original, string Pending);
internal sealed record FileComparison(string Original, string Pending, string Note = "");
internal sealed record PendingChange(ChangeArea Area, string Type, string Name, int Offset,
    Func<IEnumerable<ChangeDetail>> Compare, Action Revert)
{
    public Func<FileComparison>? ReadFile { get; }
    public Action<string>? ReplaceText { get; init; }

    public PendingChange(ChangeArea area, string type, string name, int offset, Func<FileComparison> readFile, Action revert)
        : this(area, type, name, offset, () => Array.Empty<ChangeDetail>(), revert) => ReadFile = readFile;
}

internal sealed class ChangesInspectorForm : Form
{
    private readonly DataGridView _changes = Grid("Pending changes");
    private readonly DataGridView _details = Grid("Original and pending values");
    private readonly TextDiffGrid _diff = new("Pending")
    {
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        DefaultCellStyle = { WrapMode = DataGridViewTriState.True },
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders
    };
    private readonly Label _summary = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button _previous = new() { Text = "Previous change", AutoSize = true };
    private readonly Button _next = new() { Text = "Next change", AutoSize = true };
    private readonly Button _restoreLines = new() { Text = "Revert selected lines", AutoSize = true, Enabled = false };
    private readonly TextBox _search = new() { PlaceholderText = "Filter by name, type or offset", Dock = DockStyle.Fill };
    private readonly Label _count = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button _revert = new() { Text = "Revert checked", AutoSize = true, Enabled = false };
    private readonly HashSet<PendingChange> _checked = [];
    public IReadOnlyCollection<PendingChange> SelectedChanges => _checked;

    public ChangesInspectorForm(IReadOnlyList<PendingChange> pending)
    {
        var changes = pending.ToList();
        Text = "Changes inspector";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1200, 740);
        MinimumSize = new Size(690, 400);
        Padding = new Padding(12);
        ShowInTaskbar = false;
        MinimizeBox = false;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);
        layout.Controls.Add(_search, 0, 0);
        var split = new SplitContainer
        {
            Orientation = Orientation.Horizontal, Height = 500, FixedPanel = FixedPanel.Panel1,
            Panel1MinSize = 58, Panel2MinSize = 120, Dock = DockStyle.Fill
        };
        layout.Controls.Add(split, 0, 1);
        split.Panel1.Controls.Add(_changes);
        split.Panel2.Controls.Add(_details);
        var fileView = new Panel { Dock = DockStyle.Fill, Visible = false };
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, RowCount = 1 };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.Controls.Add(_summary, 0, 0);
        toolbar.Controls.Add(_previous, 1, 0);
        toolbar.Controls.Add(_next, 2, 0);
        toolbar.Controls.Add(_restoreLines, 3, 0);
        _previous.Click += (_, _) => _diff.JumpToChange(false);
        _next.Click += (_, _) => _diff.JumpToChange(true);
        fileView.Controls.Add(_diff);
        fileView.Controls.Add(toolbar);
        split.Panel2.Controls.Add(fileView);
        layout.Controls.Add(new Label { AutoSize = true, Text =
            "Select changed lines to revert just those lines. Check a row above to revert the entire edit. Ctrl+Z in the editor undoes a revert." }, 0, 2);
        var footer = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Dock = DockStyle.Fill, Margin = Padding.Empty };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.Controls.Add(footer, 0, 3);
        var cancel = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        CancelButton = cancel;
        footer.Controls.Add(_count, 0, 0);
        footer.Controls.Add(_revert, 1, 0);
        footer.Controls.Add(cancel, 2, 0);
        _changes.ReadOnly = false;
        _changes.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Revert", Width = 65 });
        Column(_changes, "Type", 145);
        Column(_changes, "Asset or field", 0);
        Column(_changes, "Zone offset", 115);
        Column(_details, "Field or line", 155);
        Column(_details, "Original", 0);
        Column(_details, "Pending", 0);
        _details.VirtualMode = true;
        _details.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _details.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders;
        ChangeDetail[] details = [];
        _details.CellValueNeeded += (_, e) =>
        {
            if ((uint)e.RowIndex >= details.Length) return;
            var row = details[e.RowIndex];
            e.Value = e.ColumnIndex switch { 0 => row.Field, 1 => row.Original, _ => row.Pending };
        };
        _details.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex != 2 || e.CellStyle == null || SystemInformation.HighContrast) return;
            e.CellStyle.BackColor = ThemeManager.IsDark ? Color.FromArgb(32, 62, 55) : Color.FromArgb(228, 247, 237);
        };
        _changes.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_changes.IsCurrentCellDirty) _changes.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _changes.CellValueChanged += (_, e) =>
        {
            if (e.ColumnIndex != 0 || e.RowIndex < 0 || _changes.Rows[e.RowIndex].Tag is not PendingChange change) return;
            if (_changes.Rows[e.RowIndex].Cells[0].Value is true) _checked.Add(change);
            else _checked.Remove(change);
            Count();
        };
        PendingChange? displayed = null;
        bool filtering = false;
        void ShowSelection()
        {
            if (filtering) return;
            var change = _changes.SelectedRows.Cast<DataGridViewRow>().FirstOrDefault()?.Tag as PendingChange;
            if (ReferenceEquals(change, displayed)) return;
            displayed = change;
            fileView.Visible = change?.ReadFile != null;
            _details.Visible = change?.ReadFile == null;
            if (change?.ReadFile != null)
            {
                _restoreLines.Visible = change.ReplaceText != null;
                ShowFile(change.ReadFile());
                return;
            }
            _diff.SetDiff(null);
            details = change?.Compare().ToArray() ?? [];
            _details.RowCount = details.Length;
            if (details.Length > 0 && _details.IsHandleCreated)
            {
                _details.FirstDisplayedScrollingRowIndex = 0;
                _details.AutoResizeRows(DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders);
            }
            _details.ClearSelection();
            _details.Invalidate();
        }
        _changes.SelectionChanged += (_, _) => ShowSelection();
        HashSet<int> SelectedLines() => _diff.SelectedRows.Cast<DataGridViewRow>()
            .Select(row => row.Index).Where(i => (uint)i < _diff.Lines.Count &&
                _diff.Lines[i].Change != FastFileLineChange.Equal).ToHashSet();
        _diff.SelectionChanged += (_, _) =>
        {
            int count = displayed?.ReplaceText == null ? 0 : SelectedLines().Count;
            _restoreLines.Enabled = count > 0;
            _restoreLines.Text = count == 0 ? "Revert selected lines" : $"Revert {count:N0} selected {(count == 1 ? "line" : "lines")}";
        };
        _restoreLines.Click += (_, _) =>
        {
            var change = displayed;
            if (change?.ReplaceText == null || change.ReadFile == null) return;
            var rows = SelectedLines();
            if (rows.Count == 0) return;
            var file = change.ReadFile();
            try
            {
                string text = FastFileTextDiff.RevertLines(file.Original, file.Pending, rows);
                change.ReplaceText(text);
                _checked.Remove(change);
                if (text == file.Original)
                {
                    changes.Remove(change);
                    Filter();
                }
                else
                {
                    _changes.CurrentRow!.Cells[0].Value = false;
                    ShowFile(change.ReadFile());
                    if (_diff.RowCount > 0) _diff.GoToRow(Math.Min(rows.Min(), _diff.RowCount - 1));
                }
            }
            catch (InvalidDataException ex)
            {
                MessageBox.Show(this, ex.Message, "Revert selected lines", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        _revert.Click += (_, _) =>
        {
            if (_checked.Count > 0 && MessageBox.Show(this,
                $"Revert {_checked.Count:N0} checked {(_checked.Count == 1 ? "edit" : "edits")}, including any hidden by the filter? This restores the entire checked items.",
                "Revert changes", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                DialogResult = DialogResult.OK;
        };
        _search.TextChanged += (_, _) => Filter();
        ThemeManager.ApplyTheme(this);
        Load += (_, _) =>
        {
            int height = _changes.ColumnHeadersHeight + Math.Clamp(changes.Count, 1, 5) * _changes.RowTemplate.Height + 3;
            split.SplitterDistance = Math.Min(height, split.Height - split.Panel2MinSize - split.SplitterWidth);
            Filter();
        };

        void Count()
        {
            _count.Text = $"{_changes.RowCount:N0} of {changes.Count:N0} pending {(changes.Count == 1 ? "edit" : "edits")}   ·   {_checked.Count:N0} checked";
            _revert.Enabled = _checked.Count != 0;
        }

        void Filter()
        {
            filtering = true;
            _changes.Rows.Clear();
            foreach (var change in changes)
            {
                string address = $"0x{change.Offset:X}";
                if (!$"{change.Type} {change.Name} {address}".Contains(_search.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                int index = _changes.Rows.Add(_checked.Contains(change), change.Type, change.Name, address);
                _changes.Rows[index].Tag = change;
            }
            if (_changes.RowCount > 0)
            {
                _changes.ClearSelection();
                _changes.CurrentCell = _changes.Rows[0].Cells[2];
                _changes.Rows[0].Selected = true;
            }
            filtering = false;
            ShowSelection();
            Count();
        }
    }

    private void ShowFile(FileComparison file)
    {
        string original = file.Original.TrimEnd('\0');
        string pending = file.Pending.TrimEnd('\0');
        var diff = FastFileTextDiff.Compare(original, pending);
        _diff.SetDiff(diff);
        _previous.Enabled = _next.Enabled = _diff.ChangeCount > 0;
        var notes = new List<string>
        {
            $"+{_diff.Added:N0} added   −{_diff.Removed:N0} removed",
            $"{_diff.ChangeCount:N0} {(_diff.ChangeCount == 1 ? "changed block" : "changed blocks")}"
        };
        if (diff.UsedFallback) notes.Add("Large change block shown in file order");
        if (_diff.ChangeCount == 0 && original != pending) notes.Add("Line endings differ");
        int oldPadding = file.Original.Length - original.Length, newPadding = file.Pending.Length - pending.Length;
        if (oldPadding != newPadding) notes.Add($"Trailing zero bytes {oldPadding:N0} → {newPadding:N0}");
        if (file.Note.Length > 0) notes.Add(file.Note);
        _summary.Text = string.Join("   ·   ", notes);
    }

    private static DataGridView Grid(string name) => new()
    {
        AccessibleName = name, Dock = DockStyle.Fill, ReadOnly = true,
        BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle,
        GridColor = SystemColors.ControlLight, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        ColumnHeadersHeight = 30, RowTemplate = { Height = 26 },
        MultiSelect = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText
    };

    private static void Column(DataGridView grid, string name, int width) =>
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = name, ReadOnly = true, MinimumWidth = Math.Max(60, width),
            AutoSizeMode = width == 0 ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
}
