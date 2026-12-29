using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWZombieGameplayView : UserControl
{
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, RowHeadersVisible = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, AccessibleName = "Zombies gameplay settings"
    };
    private readonly Button _review = new() { Text = "Review edits…", AutoSize = true };
    private readonly Button _open = new() { Text = "Open source", AutoSize = true };
    private readonly Button _clear = new() { Text = "Clear drafts", AutoSize = true };
    private readonly Label _status = new() { AutoSize = true, Padding = new Padding(6, 7, 0, 0) };
    private readonly TextBox _details = new() { Dock = DockStyle.Bottom, ReadOnly = true, Multiline = true,
        Height = 108, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox _filter = new() { Width = 216, PlaceholderText = "Find a setting, function or script" };
    private readonly ComboBox _category = new() { Width = 155, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Gameplay category" };
    private readonly Button _walls = new() { Text = "Wall buys…", AutoSize = true, Visible = false };
    private string[] _weapons = [];
    private WaWZombieSetting[] _settings = [];

    public void EnableWallBuys(Action open)
    {
        _walls.Visible = true;
        _walls.Click += (_, _) => open();
    }

    public void FindWeapon(string weapon)
    {
        _category.SelectedIndex = 0;
        _filter.Text = weapon;
        var price = _grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r =>
            r.Tag is WaWZombieSetting setting && setting.Key == "cost:" + weapon);
        if (price != null) _grid.CurrentCell = price.Cells[4];
    }
    private readonly ListView _uses = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        HideSelection = false, MultiSelect = false, ShowItemToolTips = true, AccessibleName = "Variable references" };
    private readonly Label _usageTitle = new() { Dock = DockStyle.Top, Height = 25, AutoEllipsis = true };
    private ILookup<string, WaWZombieUse>? _index;
    private readonly RawFileNode[] _files;
    private WaWStringTable? _table;
    private string[]? _snapshot;
    private bool _loading;
    private int _revision;
    private WaWZombieSetting? Selected => _grid.CurrentRow?.Tag as WaWZombieSetting;

    public WaWZombieGameplayView(RawFileNode[] files, WaWStringTable? table, Action<RawFileNode, int, int> open,
        Func<IReadOnlyDictionary<WaWZombieSetting, string>, bool> review)
    {
        _files = files;
        _table = table;
        Dock = DockStyle.Fill;
        Padding = new Padding(8);
        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoScroll = true, WrapContents = false, Height = 40 };
        tools.Controls.AddRange([_category, _filter, _walls, _review, _clear, _open, _status]);
        var help = new Label { Dock = DockStyle.Top, Height = 32, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
            Text = "Edit New value, then review your drafts. Level variables and arrays show individual assignments, including runtime resets." };
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            Size = new Size(1100, 620), SplitterDistance = 455 };
        var lower = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(1100, 160), SplitterDistance = 470 };
        _details.Dock = DockStyle.Fill;
        _uses.Columns.Add("Access", 92);
        _uses.Columns.Add("Script", 186);
        _uses.Columns.Add("Line", 52);
        _uses.Columns.Add("Function", 165);
        _uses.Columns.Add("Code", 460);
        lower.Panel1.Controls.Add(_details);
        lower.Panel2.Controls.AddRange([_uses, _usageTitle]);
        split.Panel1.Controls.Add(_grid);
        split.Panel2.Controls.Add(lower);
        Controls.AddRange([split, help, tools]);

        void Column(string name, int weight, bool editable = false) => _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = name, Name = name, FillWeight = weight, MinimumWidth = Math.Min(weight, 120), ReadOnly = !editable,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        Column("Category", 120);
        Column("Setting", 235);
        Column("Value", 95);
        Column("Source", 135);
        Column("New value", 110, true);
        Column("Type", 90);
        Column("Script", 230);
        _grid.RowTemplate.Height = 27;
        _grid.ColumnHeadersHeight = 32;
        _grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex == 4 && e.RowIndex >= 0 && e.CellStyle != null && !_grid.Rows[e.RowIndex].Cells[4].ReadOnly)
                e.CellStyle.BackColor = string.IsNullOrWhiteSpace(e.Value?.ToString()) ? ThemeManager.InfoBackground : ThemeManager.SuccessBackground;
        };
        // SelectionChanged runs before CurrentRow has switched to the new setting.
        _grid.CurrentCellChanged += (_, _) => ShowDetails();
        _grid.CellValueChanged += (_, e) => { if (e.ColumnIndex == 4 && !_loading) Status(); };
        _grid.CellClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == 4 && Selected?.Editable == true) _grid.BeginEdit(true); };
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewComboBoxCell)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _filter.TextChanged += (_, _) => { if (!_loading) Filter(); };
        _category.SelectedIndexChanged += (_, _) => { if (!_loading) Filter(); };
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex != 4) _open.PerformClick(); };
        _open.Click += (_, _) =>
        {
            if (Selected is { } s) open(_files.Single(n => n.FileName == s.File), s.Offset,
                (s.Value?.Length ?? 0) + (s.AssignmentFunction != null && s.Kind == WaWZombieValueKind.Text ? 2 : 0));
        };
        _uses.ItemActivate += (_, _) =>
        {
            if (_uses.SelectedItems.Count == 1 && _uses.SelectedItems[0].Tag is WaWZombieUse use)
                open(_files.Single(n => n.FileName == use.File), use.Offset, use.Length);
        };
        _clear.Click += (_, _) =>
        {
            _grid.CancelEdit();
            foreach (DataGridViewRow row in _grid.Rows)
                if (!row.Cells[4].ReadOnly) row.Cells[4].Value = null;
        };
        _review.Click += (_, _) =>
        {
            if (!_grid.EndEdit()) return;
            var changes = Drafts();
            if (changes.Count == 0)
            {
                if (_grid.CurrentRow is not { Tag: WaWZombieSetting { Editable: true } } row) return;
                _grid.CurrentCell = row.Cells[4];
                _grid.BeginEdit(true);
                return;
            }
            try
            {
                WaWZombieGameplay.ValidateSelection(_settings, changes);
                if (review(changes)) RefreshSettings();
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or ArgumentException)
            {
                MessageBox.Show(this, ex.Message, "Zombies gameplay", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        Load += (_, _) => RefreshSettings();
        VisibleChanged += (_, _) => { if (Visible) RefreshSettings(); };
    }

    private Dictionary<WaWZombieSetting, string> Drafts()
    {
        var result = new Dictionary<WaWZombieSetting, string>();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Tag is not WaWZombieSetting { Editable: true } setting || row.Cells[4].Value is not string value || value == "") continue;
            if (setting.Kind == WaWZombieValueKind.Text)
            {
                if (value == "\"\"") value = "";
            }
            else if ((value = value.Trim()).Length == 0) continue;
            if (setting.PinsValue || setting.Value != value) result.Add(setting, value);
        }
        return result;
    }

    internal void UpdateTable(WaWStringTable? table)
    {
        if (ReferenceEquals(table, _table)) return;
        _table = table;
        _snapshot = null;
        if (Visible || _loading) RefreshSettings();
    }

    private async void RefreshSettings()
    {
        if (Disposing || IsDisposed) return;
        var texts = _files.Select(n => n.RawFileContent).ToArray();
        var table = _table;
        if (_snapshot != null && texts.SequenceEqual(_snapshot)) return;
        var drafts = Drafts();
        var selected = Selected;
        _snapshot = texts;
        int revision = ++_revision;
        _loading = true;
        _walls.Enabled = _review.Enabled = _clear.Enabled = _grid.Enabled = _open.Enabled = false;
        _status.Text = "Reading gameplay scripts…";
        var names = _files.Select(n => n.FileName).ToArray();
        try
        {
            var duplicates = names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var scripts = await Task.Run(() => names.Select((file, i) =>
                duplicates.Contains(file) || revision != Volatile.Read(ref _revision)
                    ? new WaWZombieScript([], [], true) : WaWZombieGameplay.Inspect(file, texts[i], table, includeAssignments: true)).ToArray());
            if (IsDisposed || Disposing || revision != _revision) return;
            _index = scripts.SelectMany(s => s.Uses).ToLookup(u => u.ReferenceId ?? u.Variable);
            var all = scripts.SelectMany(s => s.Settings).ToArray();
            _weapons = WaWZombieGameplay.StartingWeapons(all);
            _settings = WaWZombieGameplay.ForMap(all);
            var category = _category.SelectedItem;
            _category.Items.Clear();
            _category.Items.Add("All settings");
            _category.Items.AddRange(_settings.Select(s => s.Group).Distinct().Order().ToArray());
            _category.SelectedIndex = category == null ? 0 : Math.Max(0, _category.Items.IndexOf(category));
            _grid.Rows.Clear();
            DataGridViewRow? previous = null;
            foreach (var group in _settings.GroupBy(s => s.Group).OrderBy(g => g.First().AssignmentFunction != null))
            foreach (var setting in group)
            {
                var (value, origin) = Current(setting);
                var row = _grid.Rows[_grid.Rows.Add(setting.Group, setting.Label, value == "" ? "\"\"" : value, origin,
                    null, setting.Kind.ToString(), $"{Path.GetFileName(setting.File)}  ·  {setting.Line}")];
                row.Tag = setting;
                row.Cells[1].ToolTipText = setting.AssignmentFunction == null ? setting.Key : setting.Label;
                row.Cells[3].ToolTipText = origin;
                if (!setting.Editable)
                {
                    row.Cells[4].ReadOnly = true;
                    row.Cells[4].Value = "Read only";
                }
                else
                {
                    if (setting.Kind == WaWZombieValueKind.Boolean)
                        row.Cells[4] = new DataGridViewComboBoxCell { Items = { "", "true", "false" }, FlatStyle = FlatStyle.Flat };
                    if (setting.Group == "Loadout")
                    {
                        var choices = new DataGridViewComboBoxCell { FlatStyle = FlatStyle.Flat, DropDownWidth = 300 };
                        choices.Items.Add("");
                        choices.Items.AddRange(_weapons);
                        row.Cells[4] = choices;
                    }
                    if (drafts.TryGetValue(setting, out string? draft) && (setting.Group != "Loadout" || _weapons.Contains(draft)))
                        row.Cells[4].Value = draft == "" ? "\"\"" : draft;
                }
                if (selected?.File == setting.File && selected.Key == setting.Key && selected.Declaration == setting.Declaration) previous = row;
            }
            if (previous != null) _grid.CurrentCell = previous.Cells[4];
            _walls.Enabled = true;
            _grid.Enabled = _review.Enabled = _clear.Enabled = _grid.RowCount > 0;
            _loading = false;
            _skipped = scripts.Count(s => s.Invalid);
            Filter();
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or ArgumentException)
        {
            if (IsDisposed || Disposing || revision != _revision) return;
            _snapshot = null;
            _status.Text = "Unable to load settings. " + ex.Message;
        }
    }

    private (string Value, string Origin) Current(WaWZombieSetting s)
    {
        if (s.Origin != null) return (s.Value ?? (s.Origin == "Automatic" ? "Half, rounded up" : "Unknown"), s.Origin);
        if (s.Group == "Loadout" && s.Value == null) return ("Existing inventory", "Round start");
        if (s.Value == null) return ("Map / entity", "Dynamic");
        if (!s.Editable) return (s.Value, "Script");
        if (!s.Fallback) return (s.Value, "Script");
        var cell = WaWZombieGameplay.TableValue(_table, s.Key);
        if (cell is { IsUnresolved: true }) return ("Unknown", "CSV reference");
        if (cell?.Value is { Length: > 0 } value) return (value, "Local CSV");
        return (s.Value, "Script fallback");
    }

    private int _skipped;
    private void Status() => _status.Text = $"{_grid.Rows.GetRowCount(DataGridViewElementStates.Visible)} of {_grid.RowCount} settings  ·  {Drafts().Count} drafts" +
        (_skipped == 0 ? "" : $"  ·  {_skipped} invalid or duplicate scripts skipped");

    private void Filter()
    {
        string query = _filter.Text.Trim();
        bool Matches(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
        foreach (DataGridViewRow row in _grid.Rows)
            if (row.Tag is WaWZombieSetting s)
                row.Visible = (_category.SelectedIndex <= 0 || s.Group == _category.Text) &&
                    (Matches(s.Key) || Matches(s.Label) || Matches(s.Group) || Matches(s.File) ||
                     s.AssignmentFunction is { } function && Matches(function));
        if (_grid.CurrentRow is not { Visible: true } && _grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Visible) is { } first)
            _grid.CurrentCell = first.Cells[1];
        Status();
        ShowDetails();
    }

    private void ShowDetails()
    {
        if (_loading || Disposing || IsDisposed || _uses.Disposing || _uses.IsDisposed) return;
        _open.Enabled = Selected != null;
        _uses.Items.Clear();
        _usageTitle.Text = "";
        if (Selected is not { } s)
        {
            _details.Text = _grid.RowCount > 0 ? "No matching settings." : "Check the gameplay scripts for syntax errors or duplicate definitions.";
            return;
        }
        if (s.Variable != null && _index != null)
        {
            var references = _index[s.ReferenceId ?? s.Variable];
            foreach (var use in references)
                _uses.Items.Add(new ListViewItem(new[] { use.Access, Path.GetFileName(use.File), use.Line.ToString(), use.Function, use.Source })
                    { Tag = use, ToolTipText = $"{use.File}\n{use.Source}" });
            int writes = references.Count(u => u.Access != "Read");
            _usageTitle.Text = $"References {_uses.Items.Count}  ·  Writes and declarations {writes}  ·  Double-click to open";
        }
        else if (s.Weapon != null)
        {
            foreach (var other in _settings.Where(x => x.Weapon == s.Weapon))
            {
                var use = new WaWZombieUse(other.File, other.Label, "", other.Group, other.Offset, other.Line, other.Source);
                _uses.Items.Add(new ListViewItem(new[] { other.Group, Path.GetFileName(other.File), other.Line.ToString(), other.Label, other.Source })
                    { Tag = use, ToolTipText = other.Source });
            }
            _usageTitle.Text = "Related weapon settings  ·  Double-click to open";
        }
        else _usageTitle.Text = "No literal variable name to trace";
        string range = !s.Editable ? "Read only" : s.Kind switch
        {
            WaWZombieValueKind.Boolean => "Select true or false",
            WaWZombieValueKind.Text when s.Group == "Loadout" => "Select a map weapon",
            WaWZombieValueKind.Text => "Enter unquoted text or \"\" to clear",
            _ => $"{s.Kind}" + (s.Minimum == int.MinValue ? "" : $"  ·  Minimum {s.Minimum}") +
                (s.Maximum == int.MaxValue ? "" : $"  ·  Maximum {s.Maximum}")
        };
        string note = s.PinsValue ? "\r\nEdits assign the result after the mp/zombiemode.csv lookup." :
            s.Fallback && s.Editable ? "\r\nEdits change the call argument. A CSV entry or later assignment can override it." : "";
        if (s.Divisor != null) note += $"\r\nThe value is divided by {s.Divisor} in the standard helper.";
        _details.Text = $"{s.Variable ?? s.Label}  ·  {range}\r\n{s.Description}{note}\r\n{s.File}  ·  Line {s.Line}\r\n{s.Source}";
    }
}
