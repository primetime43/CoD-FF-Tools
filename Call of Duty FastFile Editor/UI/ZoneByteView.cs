using FastFileLib;
using Call_of_Duty_FastFile_Editor.UI;

namespace Call_of_Duty_FastFile_Editor;

/// <summary>Paint only visible rows, using the same byte positions for outlines and hit testing.</summary>
internal sealed class ZoneByteView : Control
{
    private const int Columns = 16;
    private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                                          TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
    private static readonly Color[] Palette =
    [
        Color.RoyalBlue, Color.Teal, Color.DarkGoldenrod, Color.SlateBlue, Color.DarkCyan,
        Color.IndianRed, Color.SteelBlue, Color.OliveDrab, Color.DarkOrchid, Color.DimGray
    ];
    private static readonly string[] Hex = Enumerable.Range(0, 256).Select(i => i.ToString("X2")).ToArray();
    private static readonly string[] Ascii = Enumerable.Range(0, 256).Select(i => i is >= 32 and <= 126 ? ((char)i).ToString() : ".").ToArray();
    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right };
    private readonly byte[] _data;
    private readonly IReadOnlyList<ZoneByteSection> _sections;
    private int _anchor, _caret;
    private bool _dragAscii;
    public int SelectionStart => Math.Min(_anchor, _caret);
    public int SelectionLength => _data.Length == 0 ? 0 : Math.Abs(_caret - _anchor) + 1;
    private int LineHeight => Font.Height + LogicalToDeviceUnits(5);
    private int VisibleRows => Math.Max(1, ClientSize.Height / LineHeight - 1);
    private int LastPage => Math.Max(0, _scroll.Maximum - _scroll.LargeChange + 1);

    public event Action? SelectionChanged;

    public ZoneByteView(byte[] data, IReadOnlyList<ZoneByteSection> sections)
    {
        _data = data;
        _sections = sections;
        DoubleBuffered = ResizeRedraw = true;
        BackColor = SystemColors.Window;
        AccessibleName = "Decompressed zone bytes";
        _scroll.Maximum = (data.Length - 1) / Columns;
        _scroll.ValueChanged += (_, _) => Invalidate();
        Controls.Add(_scroll);
    }

    // Use the displayed characters for binary bytes as embedded NULs truncate clipboard text.
    public string SelectedAscii() => string.Create(SelectionLength, SelectionStart, (chars, start) =>
    {
        for (int i = 0; i < chars.Length; i++) chars[i] = Ascii[_data[start + i]][0];
    });

    public static Color Tint(int index)
    {
        if (SystemInformation.HighContrast) return SystemColors.Window;
        var color = Palette[index % Palette.Length];
        if (ThemeManager.IsDark)
        {
            int scale = index < 3 ? 5 : 9;
            return Color.FromArgb(25 + color.R / scale, 31 + color.G / scale, 40 + color.B / scale);
        }
        // Keep long stretches of data close to paper white so the bytes remain legible.
        int Lighten(int channel) => 255 - (255 - channel) / (index < 3 ? 6 : 13);
        return Color.FromArgb(Lighten(color.R), Lighten(color.G), Lighten(color.B));
    }

    public void SelectRange(int start, int length)
    {
        if (start < 0 || length <= 0 || length > _data.Length - start) return;
        _anchor = start;
        _caret = start + length - 1;
        _scroll.Value = Math.Clamp(start / Columns - 3, 0, LastPage);
        SelectionChanged?.Invoke();
        Invalidate();
    }

    private void MoveCaret(int offset, bool extend)
    {
        if (!extend) _anchor = offset;
        _caret = offset;
        int row = offset / Columns;
        if (row < _scroll.Value) _scroll.Value = row;
        if (row >= _scroll.Value + VisibleRows)
            _scroll.Value = Math.Min(LastPage, row - VisibleRows + 1);
        SelectionChanged?.Invoke();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        _scroll.LargeChange = VisibleRows;
        _scroll.Value = Math.Min(_scroll.Value, LastPage);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int lines = SystemInformation.MouseWheelScrollLines;
        _scroll.Value = Math.Clamp(_scroll.Value - e.Delta / 120 * (lines < 0 ? VisibleRows : lines), 0, LastPage);
        base.OnMouseWheel(e);
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down ||
        base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_data.Length == 0) return;
        int step = VisibleRows * Columns;
        long? next = e.KeyCode switch
        {
            Keys.Left => (long)_caret - 1,
            Keys.Right => (long)_caret + 1,
            Keys.Up => (long)_caret - Columns,
            Keys.Down => (long)_caret + Columns,
            Keys.PageUp => (long)_caret - step,
            Keys.PageDown => (long)_caret + step,
            Keys.Home => 0,
            Keys.End => _data.Length - 1,
            _ => null
        };
        if (next.HasValue)
        {
            MoveCaret((int)Math.Clamp(next.Value, 0, _data.Length - 1), e.Shift);
            e.Handled = true;
        }
    }

    // Ten character positions for the address, three per hex byte and one per ASCII byte.
    private int X(int column, bool ascii)
    {
        int units = ascii ? 59 + column : 10 + column * 3;
        return units * (ClientSize.Width - _scroll.Width) / 76;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        _dragAscii = e.X >= X(0, true);
        int offset = HitTest(e.Location);
        Capture = offset >= 0;
        if (Capture) MoveCaret(offset, ModifierKeys.HasFlag(Keys.Shift));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Capture || e.Button != MouseButtons.Left) return;
        int offset = HitTest(e.Location);
        if (offset >= 0 && offset != _caret) MoveCaret(offset, extend: true);
    }

    private int HitTest(Point point)
    {
        int row = point.Y / LineHeight - 1;
        if (row < 0) return -1;
        for (int i = 0; i < Columns; i++)
        {
            if (point.X < X(i, _dragAscii) || point.X >= X(i + 1, _dragAscii)) continue;
            long offset = ((long)_scroll.Value + row) * Columns + i;
            return offset < _data.Length ? (int)offset : -1;
        }
        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int height = LineHeight;
        Color ink = ThemeManager.Text;
        void TextAt(string text, int x, int right, int y, Color color) =>
            TextRenderer.DrawText(g, text, Font, new Rectangle(x, y, right - x, height), color, Flags);

        using var header = new SolidBrush(ThemeManager.Surface);
        using var highlight = new SolidBrush(ThemeManager.Selection);
        g.FillRectangle(header, 0, 0, Width, height);
        TextAt("Offset", 0, X(0, false), 0, ink);
        TextAt("ASCII", X(0, true), X(Columns, true), 0, ink);
        for (int i = 0; i < Columns; i++)
            TextAt(Hex[i], X(i, false), X(i + 1, false), 0, ink);

        for (int y = height, line = _scroll.Value; y < Height && line <= _scroll.Maximum; y += height, line++)
        {
            int start = line * Columns;
            if (start >= _data.Length) break;
            int count = Math.Min(Columns, _data.Length - start);
            TextAt(start.ToString("X8"), 0, X(0, false), y, ThemeManager.Muted);
            for (int index = 0; index < _sections.Count; index++)
            {
                var section = _sections[index];
                int left = Math.Max(0, section.Start - start);
                int right = Math.Min(count, section.End - start);
                if (left >= right) continue;
                using var fill = new SolidBrush(Tint(index));
                using var edge = new Pen(SystemInformation.HighContrast ? ink : Palette[index % Palette.Length]);
                PaintRange(false);
                PaintRange(true);

                void PaintRange(bool ascii)
                {
                    int x = X(left, ascii), last = X(right, ascii) - 1;
                    g.FillRectangle(fill, x, y, last - x + 1, height);
                    int first = Math.Max(left, SelectionStart - start);
                    int after = Math.Min(right, SelectionStart + SelectionLength - start);
                    if (first < after)
                        g.FillRectangle(highlight, X(first, ascii), y, X(after, ascii) - X(first, ascii), height);

                    // Trace the perimeter across wrapped rows, including partial first and last lines.
                    int bottom = y + height - 1;
                    g.DrawLine(edge, x, y, x, bottom);
                    g.DrawLine(edge, last, y, last, bottom);
                    int topEnd = Math.Min(right, section.Start - start + Columns);
                    int bottomStart = Math.Max(left, section.End - start - Columns);
                    if (topEnd > left) g.DrawLine(edge, x, y, X(topEnd, ascii) - 1, y);
                    if (bottomStart < right) g.DrawLine(edge, X(bottomStart, ascii), bottom, last, bottom);
                }
            }
            for (int i = 0; i < count; i++)
            {
                int offset = start + i;
                Color color = offset >= SelectionStart && offset < SelectionStart + SelectionLength ? SystemColors.HighlightText : ink;
                TextAt(Hex[_data[offset]], X(i, false), X(i + 1, false), y, color);
                TextAt(Ascii[_data[offset]], X(i, true), X(i + 1, true), y, color);
            }
        }
    }
}
