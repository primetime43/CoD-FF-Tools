using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWDiscoveryView : UserControl
{
    private sealed record Entry(RawFileNode Node, WaWDiscovery Item);
    private sealed record Target(string Label, Action? Show)
    {
        public override string ToString() => Label;
    }

    private readonly TextBox _filter = new() { Width = 240, PlaceholderText = "Filter by name, file or target" };
    private readonly ListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true };
    private readonly TextBox _source = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        WordWrap = false, ScrollBars = ScrollBars.Both, MaxLength = 0 };
    private readonly ListBox _targets = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 28, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _jump = new() { Text = "Open source", Enabled = false, AutoSize = true };
    private readonly Button _show = new() { Text = "Show on map", Enabled = false, AutoSize = true };
    private readonly Button _solo = new() { Text = "Solo menu…", AutoSize = true, Visible = false };
    private readonly ComboBox _evidence = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 152, AccessibleName = "Discovery type" };
    private Entry[] _hooks = [];
    private bool _checkingMenu;
    private Entry? Hook => Current?.Item.MenuSource != null ? Current : _hooks.Length == 1 ? _hooks[0] : null;
    private readonly RawFileNode[] _files;
    private readonly bool _eggs;
    private readonly Func<IEnumerable<(MapEntity Entity, Action? Show)>> _entities;
    private Entry[] _entries = [];
    private (string Name, string Text)[]? _snapshot;
    private int _revision;
    private Entry? Current => _list.SelectedItems.Count == 1 ? (Entry?)_list.SelectedItems[0].Tag : null;

    public WaWDiscoveryView(RawFileNode[] files, bool eggs, Action<RawFileNode, WaWDiscovery> jump,
        Func<IEnumerable<(MapEntity Entity, Action? Show)>> entities, Func<RawFileNode, string, Task>? menu)
    {
        _files = files;
        _eggs = eggs;
        _entities = entities;
        Dock = DockStyle.Fill;
        Padding = new Padding(6);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, WrapContents = false, AutoScroll = true };
        bar.Controls.AddRange([_filter, _evidence, _jump]);
        if (eggs) bar.Controls.Add(_show);
        if (menu != null)
        {
            bar.Controls.Add(_solo);
            _solo.Click += async (_, _) =>
            {
                if (_checkingMenu || Hook is not { } hook) return;
                _checkingMenu = true;
                _solo.Enabled = false;
                try { await menu(hook.Node, hook.Item.MenuSource!); }
                finally
                {
                    _checkingMenu = false;
                    if (!IsDisposed) { _solo.Enabled = Hook != null; RefreshEntries(); }
                }
            };
        }
        _list.Columns.Add(eggs ? "Sequence" : "Name", eggs ? 232 : 307);
        _list.Columns.Add(eggs ? "Evidence" : "Type", 160);
        _list.Columns.Add("Line", 60);
        _list.Columns.Add("Raw file", 315);
        var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(900, 520),
            Orientation = Orientation.Horizontal, SplitterDistance = eggs ? 178 : 233 };
        split.Panel1.Controls.Add(_list);
        if (eggs)
        {
            var details = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(900, 300), SplitterDistance = 340 };
            details.Panel1.Controls.Add(_targets);
            details.Panel1.Controls.Add(Title("Script targets  ·  Double-click to locate"));
            details.Panel2.Controls.Add(_source);
            details.Panel2.Controls.Add(Title("Calls and activation logic"));
            split.Panel2.Controls.Add(details);
        }
        else split.Panel2.Controls.Add(_source);
        Controls.AddRange([split, bar, _status]);
        _list.SelectedIndexChanged += (_, _) => Preview();
        _list.DoubleClick += (_, _) => _jump.PerformClick();
        _jump.Click += (_, _) => { if (Current is { } entry) jump(entry.Node, entry.Item); };
        _targets.SelectedIndexChanged += (_, _) => _show.Enabled = _targets.SelectedItem is Target { Show: not null };
        _targets.DoubleClick += (_, _) => _show.PerformClick();
        _show.Click += (_, _) => (_targets.SelectedItem as Target)?.Show?.Invoke();
        _filter.TextChanged += (_, _) => Filter();
        _evidence.SelectedIndexChanged += (_, _) => Filter();
        VisibleChanged += (_, _) => { if (Visible) RefreshEntries(); };
        Load += (_, _) => RefreshEntries();
        static Label Title(string text) => new() { Dock = DockStyle.Top, Height = 26, Text = text, TextAlign = ContentAlignment.MiddleLeft };
    }

    private async void RefreshEntries()
    {
        var snapshot = _files.Select(n => (Name: n.FileName, Text: n.RawFileContent ?? "")).ToArray();
        if (_snapshot != null && snapshot.SequenceEqual(_snapshot))
        {
            if (_eggs) Preview();
            return;
        }
        _snapshot = snapshot;
        int revision = ++_revision;
        _hooks = [];
        _solo.Visible = false;
        _entries = [];
        Filter();
        _status.Text = "Reading script locations…";
        try
        {
            var results = await Task.Run(() =>
            {
                if (_eggs)
                {
                    var scripts = new List<WaWScriptDocument>();
                    foreach (var (path, source) in snapshot)
                    {
                        if (revision != Volatile.Read(ref _revision)) return Array.Empty<Entry>();
                        scripts.Add(new(path, source));
                    }
                    var nodes = scripts.Select((doc, index) => (doc, index)).ToDictionary(x => x.doc, x => _files[x.index]);
                    return WaWEasterEggs.FindWithSource(scripts).Select(x => new Entry(nodes[x.Document], x.Item)).ToArray();
                }
                var entries = new List<Entry>();
                for (int i = 0; i < snapshot.Length; i++)
                {
                    if (revision != Volatile.Read(ref _revision)) break;
                    var (name, text) = snapshot[i];
                    var items = WaWDeveloperContent.Read(name, text);
                    entries.AddRange(items.Select(x => new Entry(_files[i], x)));
                }
                return entries.ToArray();
            });
            if (IsDisposed || revision != _revision) return;
            _entries = results;
            _hooks = results.Where(r => r.Item.MenuSource != null).ToArray();
            _solo.Visible = _hooks.Length > 0;
            string? previous = _evidence.SelectedItem as string;
            _evidence.Items.Clear();
            _evidence.Items.Add(_eggs ? "All evidence" : "All types");
            _evidence.Items.AddRange(results.Select(r => r.Item.Kind).Distinct().Order().ToArray());
            _evidence.SelectedIndex = previous != null && _evidence.Items.Contains(previous) ? _evidence.Items.IndexOf(previous) : 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
        {
            if (IsDisposed || revision != _revision) return;
            _snapshot = null;
            _status.Text = $"Could not read scripts. {ex.Message}";
        }
    }

    private void Filter()
    {
        string query = _filter.Text.Trim();
        bool Match(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var entry in _entries)
        {
            var d = entry.Item;
            if (_evidence.SelectedIndex > 0 && d.Kind != (string?)_evidence.SelectedItem) continue;
            if (!Match(d.Name) && !Match(d.Kind) && !Match(d.File) && !d.Targets.Any(Match) &&
                (!_eggs || !Match(d.Name.Replace(' ', '_')))) continue;
            var row = new ListViewItem(d.Name) { Tag = entry, ToolTipText = $"{d.Name}  ·  {d.File}  L{d.Line}" };
            row.SubItems.Add(d.Kind);
            row.SubItems.Add(d.Line.ToString());
            row.SubItems.Add(d.File);
            _list.Items.Add(row);
        }
        _list.EndUpdate();
        if (_list.Items.Count > 0) _list.Items[0].Selected = true;
        else Preview();
        _status.Text = $"{_list.Items.Count:N0} of {_entries.Length:N0} entries  ·  " + (_eggs
            ? "Possible Easter eggs. Ordinary gameplay can use the same triggers. Map jumps require an entity origin and a loaded graphics world."
            : _hooks.Length > 1 ? "Select a Disabled initialization to check its solo menu compatibility."
            : "Developer blocks are skipped in normal script parsing. Open source to edit the current raw file.");
    }

    private void Preview()
    {
        var item = Current?.Item;
        _solo.Enabled = !_checkingMenu && Hook != null;
        _jump.Enabled = item != null;
        _source.Text = item?.Source.TrimEnd('\0').ReplaceLineEndings() ?? "";
        if (!_eggs) return;
        _show.Enabled = false;
        _targets.Items.Clear();
        if (item == null) return;
        if (item.Targets.Count == 0)
        {
            _targets.Items.Add("No direct named targets in this function.");
            return;
        }
        var entities = _entities().ToLookup(x => x.Entity.Properties.GetValueOrDefault("targetname"), StringComparer.OrdinalIgnoreCase);
        foreach (string name in item.Targets)
        {
            if (!entities.Contains(name)) _targets.Items.Add(new Target($"{name}  ·  unresolved", null));
            foreach (var (entity, show) in entities[name])
            {
                string position = entity.TryGetOrigin(out _) ? entity.Properties["origin"] : "no origin";
                _targets.Items.Add(new Target($"{name}  ·  {entity.ClassName}  ·  {position}", show));
            }
        }
        _targets.SelectedIndex = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Interlocked.Increment(ref _revision);
            if (!_eggs) { _show.Dispose(); _targets.Dispose(); }
            if (_solo.Parent == null) _solo.Dispose();
        }
        base.Dispose(disposing);
    }
}
