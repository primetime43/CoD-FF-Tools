using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Aligned text with separate old and new line numbers, shared by both comparison windows.</summary>
internal sealed class TextDiffGrid : DataGridView
{
    private readonly Font _codeFont = new("Consolas", 10);
    private int[] _starts = [];
    public IReadOnlyList<FastFileDiffLine> Lines { get; private set; } = [];
    public int ChangeCount => _starts.Length;
    public int Added { get; private set; }
    public int Removed { get; private set; }

    public TextDiffGrid(string rightTitle)
    {
        Dock = DockStyle.Fill;
        AccessibleName = $"Original and {rightTitle} text";
        VirtualMode = ReadOnly = true;
        AllowUserToAddRows = AllowUserToDeleteRows = AllowUserToResizeRows = RowHeadersVisible = false;
        BackgroundColor = SystemColors.Window;
        ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
        DefaultCellStyle.Font = _codeFont;
        DefaultCellStyle.Alignment = DataGridViewContentAlignment.TopLeft;
        RowTemplate.Height = _codeFont.Height + 5;
        ColumnHeadersHeight = 28;
        CellBorderStyle = DataGridViewCellBorderStyle.SingleVertical;
        foreach (string title in new[] { "Original", rightTitle })
        {
            Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "Line", Width = 66, SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = { Alignment = DataGridViewContentAlignment.TopRight, WrapMode = DataGridViewTriState.False }
            });
            Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = title, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                MinimumWidth = 120, SortMode = DataGridViewColumnSortMode.NotSortable
            });
        }
        CellValueNeeded += ReadCell;
        CellFormatting += FormatCell;
        CellPainting += HighlightReplacement;
    }

    public void SetDiff(FastFileTextDiffResult? diff)
    {
        Lines = diff?.Lines ?? [];
        (_starts, Added, Removed) = diff?.Summarize() ?? ([], 0, 0);
        RowCount = Lines.Count;
        Invalidate();
        if (RowCount == 0) return;
        if (AutoSizeRowsMode == DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders)
            AutoResizeRows(AutoSizeRowsMode);
        GoToRow(_starts.FirstOrDefault());
    }

    public void JumpToChange(bool forward)
    {
        if (_starts.Length == 0) return;
        int current = CurrentCell?.RowIndex ?? -1;
        int row = forward
            ? _starts.FirstOrDefault(i => i > current, _starts[0])
            : _starts.LastOrDefault(i => i < current, _starts[^1]);
        GoToRow(row);
    }

    private void GoToRow(int row)
    {
        CurrentCell = Rows[row].Cells[Lines[row].OriginalNumber.HasValue ? 1 : 3];
        ClearSelection();
        if (!IsHandleCreated || Height <= ColumnHeadersHeight) return;
        FirstDisplayedScrollingRowIndex = Math.Max(0, row - Math.Min(5, DisplayedRowCount(false) / 3));
        // A wrapped line can be taller than the viewport.
        if (!Rows[row].Displayed) FirstDisplayedScrollingRowIndex = row;
    }

    private void ReadCell(object? sender, DataGridViewCellValueEventArgs e)
    {
        if ((uint)e.RowIndex >= Lines.Count) return;
        var line = Lines[e.RowIndex];
        bool left = e.ColumnIndex < 2;
        int? number = left ? line.OriginalNumber : line.PatchNumber;
        if (!number.HasValue) return;
        if (e.ColumnIndex is 0 or 2)
        {
            string marker = line.Change == FastFileLineChange.Equal ? " " : left ? "−" : "+";
            e.Value = $"{number} {marker}";
        }
        else
        {
            e.Value = DisplayText(left ? line.OriginalText! : line.PatchText!);
        }
    }

    private static string DisplayText(string text) => text.Replace("\t", "    ").Replace("\0", "\\0");

    private void HighlightReplacement(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if ((uint)e.RowIndex >= Lines.Count || e.ColumnIndex is not (1 or 3) ||
            Lines[e.RowIndex].Change != FastFileLineChange.Changed || SystemInformation.HighContrast ||
            e.State.HasFlag(DataGridViewElementStates.Selected) || e.Graphics == null ||
            e.FormattedValue is not string text || text.Length == 0) return;

        // Let the grid handle wrapping and complex scripts without guessing glyph positions.
        var bounds = e.CellBounds;
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        int WidthOf(string value) => TextRenderer.MeasureText(e.Graphics, value, _codeFont, Size.Empty, flags).Width;
        if (text.Any(c => c > 127) || WidthOf(text) > bounds.Width - 10) return;
        var line = Lines[e.RowIndex];
        string other = DisplayText(e.ColumnIndex == 1 ? line.PatchText! : line.OriginalText!);
        int start = 0, end = text.Length;
        while (start < Math.Min(text.Length, other.Length) && text[start] == other[start]) start++;
        int tail = other.Length;
        while (end > start && tail > start && text[end - 1] == other[tail - 1]) { end--; tail--; }
        if (start == end || (start == 0 && end == text.Length)) return;
        // Include shared letters of the edited token (e.g. the final 'e' of true and false).
        while (start > 0 && char.IsLetterOrDigit(text[start - 1]) && char.IsLetterOrDigit(text[start])) start--;
        while (end < text.Length && char.IsLetterOrDigit(text[end - 1]) && char.IsLetterOrDigit(text[end])) end++;

        e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
        int x = bounds.Left + 3 + WidthOf(text[..start]);
        using var brush = new SolidBrush(Color.FromArgb(70, e.ColumnIndex == 1 ? ThemeManager.Error : ThemeManager.Success));
        e.Graphics.FillRectangle(brush, x, bounds.Top + 1, WidthOf(text[start..end]), _codeFont.Height + 1);
        e.Paint(e.ClipBounds, DataGridViewPaintParts.ContentForeground);
        e.Handled = true;
    }

    private void FormatCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if ((uint)e.RowIndex >= Lines.Count || e.CellStyle == null || SystemInformation.HighContrast) return;
        var line = Lines[e.RowIndex];
        bool left = e.ColumnIndex < 2;
        bool gutter = e.ColumnIndex is 0 or 2;
        if (line.Change == FastFileLineChange.Equal)
        {
            if (gutter) e.CellStyle.ForeColor = ThemeManager.Muted;
            return;
        }
        bool present = (left ? line.OriginalNumber : line.PatchNumber).HasValue;
        e.CellStyle.BackColor = !present ? ThemeManager.Surface
            : left ? ThemeManager.ErrorBackground : ThemeManager.SuccessBackground;
        if (gutter) e.CellStyle.ForeColor = left ? ThemeManager.Error : ThemeManager.Success;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _codeFont.Dispose();
        base.Dispose(disposing);
    }
}
