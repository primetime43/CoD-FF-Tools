using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class FastFileComparisonForm : Form
{
    private const string FastFileFilter = "FastFiles (*.ff;*.ffm)|*.ff;*.ffm|All files (*.*)|*.*";
    private readonly TextBox originalPath = new() { Dock = DockStyle.Fill, AccessibleName = "Original FastFile" };
    private readonly TextBox patchPath = new() { Dock = DockStyle.Fill, AccessibleName = "Patch FastFile" };
    private readonly Button compare = new() { Text = "Compare", AutoSize = true };
    private readonly TextBox search = new() { Width = 240, PlaceholderText = "Filter by name or type", AccessibleName = "Filter assets" };
    private readonly ComboBox filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 142, AccessibleName = "Show assets" };
    private readonly Label summary = new() { Dock = DockStyle.Fill, AutoSize = true };
    private readonly Label detail = new() { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(4) };
    private readonly Button previousChange = new() { Text = "Previous change", AutoSize = true, Enabled = false };
    private readonly Button nextChange = new() { Text = "Next change", AutoSize = true, Enabled = false };
    private readonly DataGridView assetGrid = CreateGrid();
    private readonly DataGridView diffGrid = CreateGrid();
    private IReadOnlyList<FastFileComparisonEntry> entries = [];
    private IReadOnlyList<FastFileComparisonEntry> filtered = [];
    private IReadOnlyList<FastFileDiffLine> lines = [];
    private int[] changeStarts = [];
    private bool loading;
    private int diffRequest;

    public FastFileComparisonForm(string? currentFastFile)
    {
        Text = "Compare FastFiles";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1160, 760);
        MinimumSize = new Size(820, 540);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(8)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        var paths = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, RowCount = 2 };
        paths.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        paths.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        paths.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        AddPath("Original FastFile", originalPath, 0);
        AddPath("Patch FastFile", patchPath, 1);
        layout.Controls.Add(paths, 0, 0);

        var toolbar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = false };
        filter.Items.AddRange(["Patch changes", "All assets", "Base only", "Unchanged"]);
        filter.SelectedIndex = 0;
        toolbar.Controls.AddRange([compare, filter, search]);
        layout.Controls.Add(toolbar, 0, 1);
        layout.Controls.Add(summary, 0, 2);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        split.Panel1.Controls.Add(assetGrid);
        var diffLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        diffLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        diffLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var diffToolbar = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 3 };
        diffToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        diffToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        diffToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        diffToolbar.Controls.Add(detail, 0, 0);
        diffToolbar.Controls.Add(previousChange, 1, 0);
        diffToolbar.Controls.Add(nextChange, 2, 0);
        diffLayout.Controls.Add(diffToolbar, 0, 0);
        diffLayout.Controls.Add(diffGrid, 0, 1);
        split.Panel2.Controls.Add(diffLayout);
        layout.Controls.Add(split, 0, 3);
        Shown += (_, _) => split.SplitterDistance = split.Height / 3;

        assetGrid.Columns.AddRange(Column("Type", 105), Column("Name", fill: true), Column("Status", 155),
            Column("Original bytes", 108), Column("Patch bytes", 100));
        diffGrid.Columns.AddRange(Column("Line", 55), Column("Original", fill: true),
            Column("Line", 55), Column("Patch", fill: true));
        diffGrid.DefaultCellStyle.Font = new Font("Consolas", 10);
        diffGrid.RowTemplate.Height = 20;
        assetGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        assetGrid.CellValueNeeded += ReadAssetCell;
        diffGrid.CellValueNeeded += ReadDiffCell;
        diffGrid.CellFormatting += FormatDiffCell;
        diffGrid.CellDoubleClick += OpenMenuDiff;
        assetGrid.CurrentCellChanged += (_, _) =>
        {
            int request = ++diffRequest;
            PostUi(async () =>
            {
                if (request == diffRequest)
                    await ShowCurrentDiff(request);
            });
        };
        search.TextChanged += (_, _) => UpdateFilter();
        filter.SelectedIndexChanged += (_, _) => UpdateFilter();
        compare.Click += async (_, _) => await LoadComparison();
        previousChange.Click += (_, _) => JumpToChange(forward: false);
        nextChange.Click += (_, _) => JumpToChange(forward: true);
        originalPath.TextChanged += (_, _) => UpdateCompareButton();
        patchPath.TextChanged += (_, _) => UpdateCompareButton();
        AcceptButton = compare;
        if (currentFastFile != null)
            patchPath.Text = currentFastFile;
        detail.Text = "Choose an original FastFile and its patch.";
        UpdateCompareButton();

        void AddPath(string label, TextBox path, int row)
        {
            paths.Controls.Add(new Label { Text = label, Anchor = AnchorStyles.Left, AutoSize = true }, 0, row);
            paths.Controls.Add(path, 1, row);
            var browse = new Button { Text = "Browse…", AccessibleName = $"Browse for {label}", AutoSize = true };
            browse.Click += (_, _) =>
            {
                using var dialog = new OpenFileDialog { Filter = FastFileFilter, Title = $"Choose {label.ToLowerInvariant()}" };
                if (File.Exists(path.Text))
                    dialog.FileName = path.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    path.Text = dialog.FileName;
            };
            paths.Controls.Add(browse, 2, row);
        }
    }

    private async Task LoadComparison()
    {
        if (loading)
            return;
        string original = originalPath.Text.Trim();
        string patch = patchPath.Text.Trim();
        loading = true;
        UpdateCompareButton();
        summary.Text = "Reading FastFiles…";
        try
        {
            var result = await Task.Run(() => FastFileComparison.Compare(original, patch));
            PostUi(() =>
            {
                entries = result.Entries;
                diffGrid.Columns[1].HeaderText = $"Original · {Path.GetFileName(original)}";
                diffGrid.Columns[3].HeaderText = $"Patch · {Path.GetFileName(patch)}";
                summary.Text = $"{entries.Count(e => e.Status == FastFileComparisonStatus.Added):N0} added  ·  " +
                    $"{entries.Count(e => e.Status == FastFileComparisonStatus.Changed):N0} content changes  ·  " +
                    $"{entries.Count(e => e.Status == FastFileComparisonStatus.SerializedDataDiffers):N0} serialized differences  ·  " +
                    $"{entries.Count(e => e.Status == FastFileComparisonStatus.BaseOnly):N0} base only";
                if (result.OriginalCoverage != null)
                    summary.Text += $"  ·  Original: {result.OriginalCoverage}";
                if (result.PatchCoverage != null)
                    summary.Text += $"  ·  Patch: {result.PatchCoverage}";
                FinishLoading();
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            PostUi(() =>
            {
                entries = [];
                summary.Text = ex.Message;
                FinishLoading();
            });
        }

        void FinishLoading()
        {
            loading = false;
            UpdateFilter();
            UpdateCompareButton();
        }
    }

    private void PostUi(Action action)
    {
        if (!IsHandleCreated || IsDisposed)
            return;
        try { BeginInvoke(action); }
        catch (InvalidOperationException) when (!IsHandleCreated || IsDisposed) { }
    }

    private void UpdateCompareButton() => compare.Enabled = !loading &&
        !string.IsNullOrWhiteSpace(originalPath.Text) && !string.IsNullOrWhiteSpace(patchPath.Text);

    private void UpdateFilter()
    {
        string query = search.Text.Trim();
        filtered = entries.Where(entry => filter.SelectedIndex switch
        {
            0 => entry.Status is not (FastFileComparisonStatus.BaseOnly or FastFileComparisonStatus.Unchanged),
            2 => entry.Status == FastFileComparisonStatus.BaseOnly,
            3 => entry.Status == FastFileComparisonStatus.Unchanged,
            _ => true
        }).Where(entry => entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            entry.Type.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        assetGrid.RowCount = 0;
        assetGrid.RowCount = filtered.Count;
        if (filtered.Count == 0)
        {
            diffRequest++;
            SetLines([]);
            detail.Text = "No assets match the current filter.";
        }
        else if (assetGrid.CurrentCell == null)
            assetGrid.CurrentCell = assetGrid.Rows[0].Cells[0];
    }

    private async Task ShowCurrentDiff(int request)
    {
        int index = assetGrid.CurrentCell?.RowIndex ?? -1;
        SetLines([]);
        if (index < 0 || index >= filtered.Count)
            return;

        var entry = filtered[index];
        string heading = $"{entry.Name}  ·  {StatusText(entry.Status)}";
        bool menuPreview = entry.Original?.HasDecodedPreview == true || entry.Patch?.HasDecodedPreview == true;
        bool menuReference = menuPreview && entry.Status is
            (FastFileComparisonStatus.BaseReference or FastFileComparisonStatus.UnresolvedReference);
        detail.Text = heading;
        if (entry.Status is FastFileComparisonStatus.DuplicateName or FastFileComparisonStatus.ContentsUnavailable ||
            !menuReference && entry.Status is (FastFileComparisonStatus.BaseReference or FastFileComparisonStatus.UnresolvedReference))
            return;
        if (!menuPreview && entry.Type is not ("rawfile" or "localize"))
        {
            detail.Text += "  ·  A decoded preview is unavailable for this asset";
            return;
        }
        if (entry.OriginalMenuContext != null)
            heading += "  ·  Original side shows matching menu names";
        else if (menuPreview && !menuReference)
            heading += entry.Type == "menufile" ? "  ·  Menu list entries" : "  ·  Decoded menu fields";
        if (entry.Type == "menufile" && menuPreview)
            heading += "  ·  Double-click a menu for details";
        detail.Text = heading;
        const int maxBytes = 2_000_000;
        if (!menuPreview && (entry.Original?.Bytes.Length > maxBytes || entry.Patch?.Bytes.Length > maxBytes))
        {
            detail.Text += "  ·  Line preview limit is 2 MB per file";
            return;
        }
        var result = await Task.Run(() =>
        {
            string? a = menuReference ? entry.Original?.ReadMenuList() : entry.OriginalMenuContext ?? entry.Original?.ReadText();
            string? b = menuReference ? entry.Patch?.ReadMenuList() : entry.Patch?.ReadText();
            if ((entry.Original != null && a == null) || (entry.Patch != null && b == null))
                return (Diff: (FastFileTextDiffResult?)null, Note: "Binary payload");
            if ((a?.Count(c => c is '\r' or '\n') ?? 0) + (b?.Count(c => c is '\r' or '\n') ?? 0) > 80_000)
                return (Diff: (FastFileTextDiffResult?)null, Note: "Too many lines for the preview");
            var diff = FastFileTextDiff.Compare(a, b, entry.Type == "menufile"
                ? line => ListEntryName(line).ToUpperInvariant() : null);
            string? note = diff.UsedFallback ? "Large change block shown in file order"
                : menuPreview && entry.Status == FastFileComparisonStatus.SerializedDataDiffers
                    ? "Decoded fields match. Other packed data differs."
                : entry.Status == FastFileComparisonStatus.Changed && diff.Lines.All(line => line.Change == FastFileLineChange.Equal)
                    ? "Text lines match. Encoding, line endings, or padding differ." : null;
            return (Diff: (FastFileTextDiffResult?)diff, Note: note);
        });
        PostUi(() =>
        {
            if (request != diffRequest)
                return;
            SetLines(result.Diff?.Lines ?? []);
            if (changeStarts.Length > 0)
                SelectDiffLine(changeStarts[0]);
            if (result.Note != null)
                detail.Text = $"{heading}  ·  {result.Note}";
        });
    }

    private static string ListEntryName(string line)
    {
        int separator = line.IndexOf(" · ", StringComparison.Ordinal);
        return separator < 0 ? line : line[..separator];
    }

    private void OpenMenuDiff(object? sender, DataGridViewCellEventArgs e)
    {
        int selected = assetGrid.CurrentCell?.RowIndex ?? -1;
        if (selected < 0 || selected >= filtered.Count || filtered[selected].Type != "menufile" ||
            e.RowIndex < 0 || e.RowIndex >= lines.Count || e.ColumnIndex < 0)
            return;
        var line = lines[e.RowIndex];
        string? text = e.ColumnIndex < 2 ? line.OriginalText : line.PatchText;
        if (text == null)
            return;
        string name = ListEntryName(text);
        bool Matches(FastFileComparisonEntry entry) => entry.Type == "menu" &&
            entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
        if (!entries.Any(Matches))
            return;
        if (!filtered.Any(Matches))
        {
            filter.SelectedIndex = 1;
            search.Clear();
        }
        int row = Enumerable.Range(0, filtered.Count).First(index => Matches(filtered[index]));
        assetGrid.CurrentCell = assetGrid.Rows[row].Cells[1];
    }

    private void SetLines(IReadOnlyList<FastFileDiffLine> rows)
    {
        lines = rows;
        changeStarts = Enumerable.Range(0, rows.Count).Where(index => rows[index].Change != FastFileLineChange.Equal &&
            (index == 0 || rows[index - 1].Change == FastFileLineChange.Equal)).ToArray();
        previousChange.Enabled = nextChange.Enabled = changeStarts.Length > 0;
        diffGrid.RowCount = rows.Count;
        diffGrid.Invalidate();
    }

    private void JumpToChange(bool forward)
    {
        if (changeStarts.Length == 0)
            return;
        int current = diffGrid.CurrentCell?.RowIndex ?? -1;
        int row = forward
            ? changeStarts.FirstOrDefault(index => index > current, changeStarts[0])
            : changeStarts.LastOrDefault(index => index < current, changeStarts[^1]);
        SelectDiffLine(row);
    }

    private void SelectDiffLine(int row)
    {
        diffGrid.CurrentCell = diffGrid.Rows[row].Cells[1];
        diffGrid.FirstDisplayedScrollingRowIndex = Math.Max(0, row - 2);
    }

    private void ReadAssetCell(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex >= filtered.Count)
            return;
        var entry = filtered[e.RowIndex];
        e.Value = e.ColumnIndex switch
        {
            0 => entry.Type,
            1 => entry.Name,
            2 => StatusText(entry.Status),
            3 => Size(entry.Original),
            4 => Size(entry.Patch),
            _ => null
        };

        static string Size(FastFileComparisonAsset? asset) =>
            asset is { HasContents: true } ? asset.Bytes.Length.ToString("N0") : "—";
    }

    private void ReadDiffCell(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex >= lines.Count)
            return;
        var line = lines[e.RowIndex];
        e.Value = e.ColumnIndex switch
        {
            0 => FormatNumber(line.OriginalNumber, '-'),
            1 => line.OriginalText,
            2 => FormatNumber(line.PatchNumber, '+'),
            3 => line.PatchText,
            _ => null
        };

        string? FormatNumber(int? number, char marker) => number is not int value ? null
            : line.Change == FastFileLineChange.Equal ? value.ToString() : $"{marker}{value}";
    }

    private void FormatDiffCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= lines.Count || e.CellStyle == null)
            return;
        var line = lines[e.RowIndex];
        if (line.Change != FastFileLineChange.Equal)
            e.CellStyle.BackColor = e.ColumnIndex < 2
                ? line.OriginalNumber.HasValue ? ThemeManager.ErrorBackground : ThemeManager.Surface
                : line.PatchNumber.HasValue ? ThemeManager.SuccessBackground : ThemeManager.Surface;
    }

    private static string StatusText(FastFileComparisonStatus status) => status switch
    {
        FastFileComparisonStatus.SerializedDataDiffers => "Serialized bytes differ",
        FastFileComparisonStatus.BaseReference => "References original",
        FastFileComparisonStatus.UnresolvedReference => "Unresolved reference",
        FastFileComparisonStatus.ContentsUnavailable => "Contents unavailable",
        FastFileComparisonStatus.DuplicateName => "Duplicate name",
        FastFileComparisonStatus.BaseOnly => "Base only",
        _ => status.ToString()
    };

    private static DataGridView CreateGrid() => new()
    {
        Dock = DockStyle.Fill, VirtualMode = true, ReadOnly = true,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        MultiSelect = true, RowHeadersVisible = false,
        BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle,
        ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText
    };

    private static DataGridViewTextBoxColumn Column(string title, int width = 100, bool fill = false) => new()
    {
        HeaderText = title, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable,
        AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None
    };
}
