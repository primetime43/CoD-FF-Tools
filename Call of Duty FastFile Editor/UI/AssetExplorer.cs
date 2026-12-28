using System.Drawing;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class AssetExplorer : Panel
{
    internal sealed record Entry(string Group, string Name, TabPage Page)
    {
        public override string ToString() => Name;
    }

    private readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "Filter assets…", AccessibleName = "Filter assets" };
    private readonly ListBox _rows = new()
    {
        Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false,
        BorderStyle = BorderStyle.None, AccessibleName = "Asset views"
    };
    private readonly HashSet<string> _collapsed = [];
    private Entry[] _entries = [];
    private readonly Font _heading;
    private readonly Font _icons;
    private TabPage? _active;
    public event Action<TabPage>? Open;

    public AssetExplorer()
    {
        Dock = DockStyle.Fill;
        Padding = new Padding(8, 9, 8, 5);
        _heading = new Font(Font, FontStyle.Bold);
        _icons = new Font("Segoe MDL2 Assets", 11);
        _rows.ItemHeight = Font.Height + LogicalToDeviceUnits(12);
        Controls.Add(_rows);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(8) });
        Controls.Add(EditorStyle.SearchField(_search));
        _rows.DrawItem += DrawRow;
        _rows.MouseClick += (_, e) => Activate(_rows.IndexFromPoint(e.Location));
        _rows.KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Enter or Keys.Space)
            {
                e.SuppressKeyPress = true;
                Activate(_rows.SelectedIndex);
            }
        };
        _search.TextChanged += (_, _) => Populate();
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) _search.Clear();
            else if (e.KeyCode is Keys.Enter or Keys.Down)
            {
                int index = _rows.Items.Cast<object>().TakeWhile(x => x is not Entry).Count();
                if (index < _rows.Items.Count)
                {
                    if (e.KeyCode == Keys.Enter) Activate(index);
                    else { _rows.Focus(); _rows.SelectedIndex = index; }
                }
            }
            else return;
            e.SuppressKeyPress = true;
        };
    }

    public void SetEntries(Entry[] entries)
    {
        if (_entries.SequenceEqual(entries)) return;
        _entries = entries;
        if (entries.Length == 0) { _collapsed.Clear(); _search.Clear(); }
        Populate();
    }

    public void Highlight(TabPage? page)
    {
        _active = page;
        _rows.SelectedItem = _entries.FirstOrDefault(e => e.Page == page);
        _rows.Invalidate();
    }

    private void Populate()
    {
        _rows.BeginUpdate();
        _rows.Items.Clear();
        string filter = _search.Text.Trim();
        foreach (var group in _entries.Where(e => e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            e.Group.Contains(filter, StringComparison.OrdinalIgnoreCase)).GroupBy(e => e.Group))
        {
            _rows.Items.Add(group.Key);
            if (!_collapsed.Contains(group.Key) || filter.Length > 0)
                foreach (var entry in group) _rows.Items.Add(entry);
        }
        if (_rows.Items.Count == 0) _rows.Items.Add(_entries.Length == 0 ? "Open a file to see assets" : "No matching views");
        Highlight(_active);
        _rows.EndUpdate();
    }

    private void Activate(int index)
    {
        if (index < 0 || index >= _rows.Items.Count) return;
        if (_rows.Items[index] is Entry entry) Open?.Invoke(entry.Page);
        else if (_rows.Items[index] is string group && _entries.Any(e => e.Group == group) && _search.Text.Trim().Length == 0)
        {
            if (!_collapsed.Add(group)) _collapsed.Remove(group);
            Populate();
            _rows.SelectedItem = group;
        }
    }

    private void DrawRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _rows.Items.Count) return;
        object row = _rows.Items[e.Index];
        var entry = row as Entry;
        bool active = entry != null && entry.Page == _active;
        bool heading = row is string name && _entries.Any(x => x.Group == name);
        Color foreground = active ? SystemColors.HighlightText : heading ? ThemeManager.Muted : ThemeManager.Text;
        using var brush = new SolidBrush(active ? ThemeManager.Selection : _rows.BackColor);
        e.Graphics.FillRectangle(brush, e.Bounds);
        if (heading && e.Index > 0)
        {
            using var line = new Pen(ThemeManager.Border);
            e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Top, e.Bounds.Right, e.Bounds.Top);
        }
        if (active)
        {
            using var accent = new SolidBrush(ThemeManager.IsDark ? ThemeManager.Accent : SystemColors.HighlightText);
            e.Graphics.FillRectangle(accent, e.Bounds.Left, e.Bounds.Top, LogicalToDeviceUnits(3), e.Bounds.Height);
        }
        int iconX = LogicalToDeviceUnits(heading ? 4 : 19);
        int labelX = iconX + LogicalToDeviceUnits(heading ? 19 : 27);
        if (heading || entry != null)
        {
            string icon = entry == null ? (_collapsed.Contains((string)row) && _search.Text.Trim().Length == 0 ? "\uE76C" : "\uE70D")
                : Glyph(entry.Name);
            TextRenderer.DrawText(e.Graphics, icon, _icons, new Rectangle(iconX, e.Bounds.Y, labelX - iconX, e.Bounds.Height),
                active || heading ? foreground : IconColor(entry!.Name), TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        else labelX = 6;
        var rect = e.Bounds;
        rect.X += labelX;
        rect.Width -= labelX;
        TextRenderer.DrawText(e.Graphics, row.ToString(), heading ? _heading : Font, rect, foreground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
    }

    private static Color IconColor(string name) => name switch
    {
        "Images" or "Materials" => ThemeManager.Success,
        "Effects" or "Light Definitions" or "Impact Effects" => ThemeManager.Warning,
        "Map Editor" or "Collision Data" or "XModels" or "XAnims" => ThemeManager.Accent,
        _ => ThemeManager.Text
    };

    internal static string Glyph(string name) => name switch
    {
        "Map Editor" => "\uE707", "Collision Data" => "\uE809", "XModels" => "\uF158",
        "Entities" or "XAnims" => "\uE805", "Sounds" => "\uE767", "Effects" => "\uE945",
        "Images" => "\uE91B", "Materials" => "\uE81E", "TechSets" => "\uE713",
        "Localize" => "\uE775", "Weapons" => "\uE1D2", "Graph" => "\uE8D4",
        "Asset Pool" => "\uE8B7", "Zone Header" => "\uE950", "Light Definitions" => "\uE706",
        "Menus" => "\uE700", "Tags" => "\uE8EC", "String Tables" => "\uE80A",
        _ => "\uE7C3"
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _heading.Dispose(); _icons.Dispose(); }
        base.Dispose(disposing);
    }
}
