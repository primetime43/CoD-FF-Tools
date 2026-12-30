using FastFileLib;

namespace FastFileConverterGUI;

internal sealed class CompatibilityPage : TabPage
{
    private readonly TextBox _filter = new()
    {
        Dock = DockStyle.Top, PlaceholderText = "Filter by category, file, control or asset…"
    };
    private readonly ComboBox _categories = new()
    {
        Dock = DockStyle.Left, Width = 155, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Compatibility category"
    };
    private string[] _names = [];
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, MultiSelect = false, ShowItemToolTips = true
    };
    private readonly TextBox _detail = new()
    {
        Dock = DockStyle.Bottom, Height = 82, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical
    };
    private IReadOnlyList<WaWConversionFinding> _findings = [];

    private readonly bool _functions;
    private readonly string _caption;

    internal CompatibilityPage(bool functions = false) : base(functions ? "Function evidence" : "Compatibility")
    {
        _functions = functions;
        _caption = Text;
        if (functions) _filter.PlaceholderText = "Filter by function, script or evidence…";
        _list.Columns.Add(functions ? "Evidence" : "Check", functions ? 134 : 92);
        _list.Columns.Add("File", 212);
        _list.Columns.Add("Line", 54);
        _list.Columns.Add(functions ? "Function and context" : "Finding", 400);
        var filters = new Panel { Dock = DockStyle.Top, Height = _categories.PreferredHeight + 5 };
        filters.Controls.AddRange([_filter, _categories]);
        Controls.AddRange([_list, _detail, filters, new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(3, 6, 3, 6),
            Text = functions ? "Select a function to see its source. Each row shows the first matching use in a script.\n" +
                "Observed calls need verification. Unknown means there is too little evidence to decide." :
                "Review the selected scripts and configs before building. Code and controls are copied unchanged.\n" +
                "Other FastFiles may supply unresolved items. Shared button names can work on both consoles."
        }]);
        _filter.TextChanged += (_, _) => Filter();
        _categories.SelectedIndexChanged += (_, _) => Filter();
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_list.SelectedItems.Count > 0 && _list.SelectedItems[0].Tag is WaWConversionFinding row)
                ShowDetail(row);
        };
    }

    private void ShowDetail(WaWConversionFinding row) =>
        _detail.Text = $"{row.File}  ·  Line {row.Line}\r\n{row.Detail}\r\n{row.Advice}";

    internal void ShowFindings(IReadOnlyList<WaWConversionFinding> findings)
    {
        _findings = findings;
        Text = $"{_caption} ({findings.Count:N0})";
        _categories.Items.Clear();
        _filter.Clear();
        var groups = findings.GroupBy(f => f.Category).OrderBy(g => g.Key).ToArray();
        _names = groups.Select(g => g.Key).ToArray();
        _categories.Items.Add($"All {(_functions ? "functions" : "checks")} ({findings.Count:N0})");
        foreach (var group in groups) _categories.Items.Add($"{group.Key} ({group.Count():N0})");
        _categories.SelectedIndex = 0;
    }

    private void Filter()
    {
        if (_categories.SelectedIndex < 0) return;
        string filter = _filter.Text.Trim();
        _list.BeginUpdate();
        _list.Items.Clear();
        _detail.Text = _findings.Count > 0 ? "No matching entries." :
            _functions ? "No function calls found in selected scripts." : "No issues found by these static checks.";
        foreach (var row in _findings)
        {
            if (_categories.SelectedIndex > 0 && row.Category != _names[_categories.SelectedIndex - 1]) continue;
            if (filter.Length > 0 && !row.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            _list.Items.Add(new ListViewItem([row.Category, row.File, row.Line.ToString(), row.Detail])
                { Tag = row, ToolTipText = row.Advice });
        }
        _list.EndUpdate();
        if (_list.Items.Count > 0)
        {
            _list.Items[0].Selected = true;
            ShowDetail((WaWConversionFinding)_list.Items[0].Tag!);
        }
    }
}
