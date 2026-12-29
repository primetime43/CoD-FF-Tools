using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using System.Text.Json;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWDvarView : UserControl
{
    private sealed record Row(WaWDvarUse Use, RawFileNode? File = null, Action? Jump = null);
    private sealed record Variable(string Name, Row[] Rows, string Defaults, string Engine, int Uses);

    private readonly TextBox _filter = new() { Width = 228, PlaceholderText = "Filter by Dvar or source file" };
    private readonly ComboBox _scope = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 155, AccessibleName = "Dvar filter" };
    private readonly Button _catalogButton = new() { Text = "Load catalog…", AutoSize = true };
    private readonly Button _clear = new() { Text = "Clear catalog", AutoSize = true };
    private readonly Label _catalogLabel = new() { AutoSize = true, Padding = new Padding(4, 7, 0, 0) };
    private readonly ListView _names = Table("Dvars");
    private readonly ListView _uses = Table("References");
    private readonly Label _heading = new() { Dock = DockStyle.Top, Height = 34, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 27, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly TextBox _preview = new() { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
    private readonly Button _open = new() { Text = "Open source", AutoSize = true };
    private readonly TextBox _value = new() { Width = 210, AccessibleName = "New value" };
    private readonly Button _review = new() { Text = "Review edit…", AutoSize = true };
    private readonly Label _hint = new() { Dock = DockStyle.Bottom, Height = 28, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly RawFileNode[] _files;
    private readonly Row[] _menus;
    private WaWDvarCatalog? _catalog;
    private (string Name, string Text)[]? _snapshot;
    private Row[] _raw = [];
    private Variable[] _variables = [];
    private int _revision;
    private bool _loading;
    private Row? Current => _uses.SelectedItems.Count > 0 ? _uses.SelectedItems[0].Tag as Row : null;
    private Variable? Selected => _names.SelectedItems.Count > 0 ? _names.SelectedItems[0].Tag as Variable : null;

    public WaWDvarView(RawFileNode[] files, (WaWDvarUse Use, Action Open)[] menus, Action<RawFileNode, WaWDvarUse> open,
        Func<RawFileNode, WaWDvarUse, string, bool> review, WaWDvarCatalog? catalog, Action<WaWDvarCatalog?> setCatalog)
    {
        _files = files;
        _menus = menus.Select(m => new Row(m.Use, Jump: m.Open)).ToArray();
        _catalog = catalog;
        Dock = DockStyle.Fill;
        Padding = new Padding(6);
        _scope.Items.AddRange(["In this file", "Editable values", "File defaults", "Developer blocks", "File + catalog"]);
        _scope.SelectedIndex = 0;
        var tools = Bar(DockStyle.Top);
        tools.Controls.AddRange([_filter, _scope, _catalogButton, _clear, _catalogLabel]);
        _names.Columns.Add("Dvar", 225);
        _names.Columns.Add("Uses", 50);
        _names.Columns.Add("File default", 105);
        _names.Columns.Add("Engine default", 110);
        _uses.Columns.Add("Usage", 132);
        _uses.Columns.Add("Value", 128);
        _uses.Columns.Add("Line", 54);
        _uses.Columns.Add("Source", 315);
        var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(1100, 550), SplitterDistance = 515 };
        split.Panel1.Controls.Add(_names);
        var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            Size = new Size(600, 550), SplitterDistance = 310 };
        split.Panel2.Controls.Add(right);
        right.Panel1.Controls.AddRange([_uses, _heading]);
        var edit = Bar(DockStyle.Bottom);
        edit.Controls.AddRange([_open, new Label { Text = "New value", AutoSize = true, Padding = new Padding(6, 6, 0, 0) }, _value, _review]);
        right.Panel2.Controls.AddRange([_preview, _hint, edit]);
        Controls.AddRange([split, tools, _status]);
        _filter.TextChanged += (_, _) => Filter();
        _scope.SelectedIndexChanged += (_, _) => Filter();
        _names.SelectedIndexChanged += (_, _) => ListUses();
        _uses.SelectedIndexChanged += (_, _) => Preview();
        _uses.DoubleClick += (_, _) => _open.PerformClick();
        _open.Click += (_, _) =>
        {
            if (Current is { File: { } node } row) open(node, row.Use);
            else Current?.Jump?.Invoke();
        };
        _value.TextChanged += (_, _) => _review.Enabled = Current is { Use.Editable: true } row && row.Use.Value != _value.Text;
        _review.Click += (_, _) =>
        {
            if (Current is not { File: { } node, Use.Editable: true } row) return;
            try
            {
                if (review(node, row.Use, _value.Text)) RefreshSources();
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException)
            {
                MessageBox.Show(this, ex.Message, "Dvar edit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        _catalogButton.Click += async (_, _) =>
        {
            using var dialog = new OpenFileDialog { Title = "Select a WaW PS3 SP or MP Dvar registration catalog", Filter = "Dvar catalog|*.json" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            _catalogButton.Enabled = false;
            try
            {
                string path = dialog.FileName;
                var loaded = await Task.Run(() => WaWDvarCatalog.Load(path));
                if (!IsDisposed) ChangeCatalog(loaded);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException)
            {
                if (!IsDisposed) MessageBox.Show(this, ex.Message, "Dvar catalog", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { if (!IsDisposed) _catalogButton.Enabled = true; }
        };
        _clear.Click += (_, _) => ChangeCatalog(null);
        void ChangeCatalog(WaWDvarCatalog? next)
        {
            _catalog = next;
            setCatalog(next);
            GroupRows();
        }
        Load += (_, _) => RefreshSources();
        VisibleChanged += (_, _) => { if (Visible) RefreshSources(); };
    }

    private static FlowLayoutPanel Bar(DockStyle dock) => new() { Dock = dock, Height = 40, AutoScroll = true, WrapContents = false };
    private static ListView Table(string label) => new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        HideSelection = false, MultiSelect = false, ShowItemToolTips = true, AccessibleName = label };

    private async void RefreshSources()
    {
        var snapshot = _files.Select(n => (Name: n.FileName, Text: n.RawFileContent ?? "")).ToArray();
        if (_snapshot != null && snapshot.SequenceEqual(_snapshot)) return;
        _snapshot = snapshot;
        _loading = true;
        int revision = ++_revision;
        _status.Text = "Reading Dvar references…";
        _names.Enabled = _uses.Enabled = _review.Enabled = _open.Enabled = _value.Enabled = false;
        try
        {
            var rows = await Task.Run(() =>
            {
                var result = new List<Row>();
                for (int i = 0; i < snapshot.Length && revision == Volatile.Read(ref _revision); i++)
                    foreach (var use in WaWDvars.Read(snapshot[i].Name, snapshot[i].Text))
                        result.Add(new Row(use, _files[i]));
                return result.ToArray();
            });
            if (IsDisposed || revision != _revision) return;
            _raw = rows;
            _loading = false;
            _names.Enabled = _uses.Enabled = true;
            GroupRows();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
        {
            if (IsDisposed || revision != _revision) return;
            _snapshot = null;
            _status.Text = $"Could not read Dvars. {ex.Message}";
        }
    }

    private static string Display(string? value) => value switch { null => "—", "" => "\"\"", _ => value };
    private static string Summary(IEnumerable<Row> rows)
    {
        var values = rows.Select(r => r.Use.Value).OfType<string>().Distinct().Take(2).ToArray();
        return values.Length > 1 ? "Multiple" : Display(values.FirstOrDefault());
    }

    private void GroupRows()
    {
        _clear.Enabled = _catalog != null;
        _catalogLabel.Text = _catalog == null ? "Optional SP or MP registration JSON" : $"{_catalog.Target}  ·  {_catalog.Program}";
        _variables = _raw.Concat(_menus).Concat((_catalog?.Registrations ?? []).Select(u => new Row(u)))
            .GroupBy(r => r.Use.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new Variable(g.Key, g.OrderByDescending(r => r.Use.Editable).ThenBy(r => r.Use.Line).ToArray(),
                Summary(g.Where(r => r.Use.IsDefault && !r.Use.Disabled)), Summary(g.Where(r => r.Use.Offset < 0 && r.Jump == null)),
                g.Count(r => r.File != null || r.Jump != null))).ToArray();
        Filter();
    }

    private void Filter()
    {
        if (_loading) return;
        string? selected = Selected?.Name;
        var use = Current;
        string search = _filter.Text.Trim();
        _names.BeginUpdate();
        _names.Items.Clear();
        ListViewItem? match = null;
        foreach (var v in _variables)
        {
            if (_scope.SelectedIndex != 4 && v.Uses == 0 ||
                _scope.SelectedIndex == 1 && !v.Rows.Any(r => r.Use.Editable) ||
                _scope.SelectedIndex == 2 && !v.Rows.Any(r => r.Use.IsDefault && !r.Use.Disabled) ||
                _scope.SelectedIndex == 3 && !v.Rows.Any(r => r.Use.Disabled)) continue;
            if (!v.Name.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                !v.Rows.Any(r => r.Use.File.Contains(search, StringComparison.OrdinalIgnoreCase))) continue;
            var item = new ListViewItem(new[] { v.Name, v.Uses.ToString("N0"), v.Defaults, v.Engine })
                { Tag = v, ToolTipText = v.Name };
            _names.Items.Add(item);
            if (v.Name == selected) match = item;
        }
        _names.EndUpdate();
        if (_names.Items.Count > 0)
        {
            match ??= _names.Items[0];
            match.Selected = true;
            match.EnsureVisible();
            if (use?.File != null)
                foreach (ListViewItem item in _uses.Items)
                    if (item.Tag is Row r && r.File == use.File && r.Use.Offset == use.Use.Offset)
                    {
                        item.Selected = true;
                        item.EnsureVisible();
                        break;
                    }
        }
        else ListUses();
        _status.Text = $"{_names.Items.Count:N0} Dvars shown  ·  {_raw.Length + _menus.Length:N0} file references  ·  " +
            "File defaults come from declarations, fallbacks and sliders. A dash means unknown. Values can change at runtime.";
    }

    private void ListUses()
    {
        _uses.BeginUpdate();
        _uses.Items.Clear();
        var variable = Selected;
        _heading.Text = variable?.Name ?? "No matching Dvars";
        foreach (var row in variable?.Rows ?? [])
        {
            var use = row.Use;
            var item = new ListViewItem(new[] { (use.Disabled ? "Dev · " : "") + use.Kind, Display(use.Value),
                use.Line > 0 ? use.Line.ToString() : "—", use.File }) { Tag = row, ToolTipText = use.Context };
            _uses.Items.Add(item);
        }
        _uses.EndUpdate();
        if (_uses.Items.Count > 0) _uses.Items[0].Selected = true;
        else Preview();
    }

    private void Preview()
    {
        var row = Current;
        var use = row?.Use;
        _open.Enabled = !_loading && (row?.File != null || row?.Jump != null);
        _value.Enabled = !_loading && use?.Editable == true;
        _value.Text = _value.Enabled ? use!.Value : "";
        _review.Enabled = false;
        _hint.Text = use == null ? "" : use.Disabled ? "Developer section. This code is normally skipped."
            : use.Editable ? "Edit this occurrence only. Enter the value without quotes."
            : "Read-only reference. Only direct literal assignments can be edited here.";
        string range = use?.Minimum != null && use.Maximum != null ? $"  ·  Range {use.Minimum} to {use.Maximum}" : "";
        string type = use?.Type == null ? "" : $"  ·  {use.Type}";
        _preview.Text = use == null ? "" : $"{use.Kind}{type}  ·  {Display(use.Value)}{range}\r\n{use.File}\r\n\r\n{use.Context.ReplaceLineEndings()}";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Interlocked.Increment(ref _revision);
        base.Dispose(disposing);
    }
}
