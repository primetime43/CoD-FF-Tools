using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWWeaponEditorForm : Form
{
    private const int ValueColumn = 2;
    private const int OriginalColumn = 3;
    private static readonly int[] Overview =
    [
        0x144, 0x148, 0x158, WaWWeaponDefinition.StartingAmmo, WaWWeaponDefinition.MaxAmmo,
        WaWWeaponDefinition.ClipSize, 0x40C, WaWWeaponDefinition.Damage, WaWWeaponDefinition.MinDamage,
        0x42C, WaWWeaponDefinition.MeleeDamage, WaWWeaponDefinition.FireTime, 0x464, 0x46C,
        0x504, 0x510, 0x53C, 0x548, 0x570, 0x5D4, 0x60C, 0x638, 0x64C, 0x7F4, 0x830, 0x83C
    ];

    private readonly byte[] _zone;
    private readonly WaWAssetRange _range;
    private readonly bool _fixedLayout;
    private readonly bool _canApply;
    private bool InlineWeapon => _range.WeaponPlatform is Platform.PC or Platform.Wii;
    private readonly Dictionary<int, string> _changes = [];
    public IEnumerable<int> ChangedFields => _changes.Keys;
    private readonly HashSet<int> _linkedOffsets;
    private sealed record LinkOption(string Name, string Label);
    private readonly Dictionary<int, string[]> _linkChoices;
    private readonly Dictionary<(int Field, string Name), WaWWeaponProvider> _companions = [];
    public IReadOnlyDictionary<int, string?> ChangedLinkSources => _changes.Where(p => _linkedOffsets.Contains(p.Key))
        .ToDictionary(p => p.Key, p => _companions.GetValueOrDefault((p.Key, p.Value))?.SourcePath);
    public IReadOnlyList<WaWAssetRange>? UpdatedFixedRanges { get; private set; }
    public ZoneAssetCatalog? UpdatedCatalog { get; private set; }
    public WaWStringReferences? UpdatedReferences { get; private set; }
    public WaWZoneValidation? UpdatedStructure { get; private set; }
    public WaWWeaponTableEditor Tables { get; }
    public Dictionary<int, byte[]> PreviousValues { get; } = [];
    private readonly ListBox _groups = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly TextBox _search = new() { Dock = DockStyle.Fill, PlaceholderText = "Search all fields, names or offsets" };
    private readonly Label _status = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button _apply = new() { AutoSize = true, Text = "Apply changes", Enabled = false };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
        BackgroundColor = SystemColors.Window, EditMode = DataGridViewEditMode.EditOnEnter,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, GridColor = SystemColors.ControlLight
    };

    public WaWWeaponEditorForm(byte[] zone, WaWAssetRange range, bool advanced, Func<WaWWeaponBrowser> createBrowser,
        IReadOnlyList<WaWAssetRange> ranges, WaWZoneValidation? structure, bool allowFixedEdits = false)
    {
        _zone = zone;
        _range = range;
        _fixedLayout = range.WeaponPlatform != Platform.PS3;
        _canApply = _fixedLayout ? allowFixedEdits && WaWWeaponDefinition.IsLocal(range.Name) : WaWWeaponDefinition.CanEdit(range);
        Tables = new(zone, range, ranges, structure, _canApply);
        _linkChoices = new(WaWWeaponLinkEditor.Choices(zone, range, ranges));
        _linkedOffsets = range.WeaponPreview!.Links().Where(link => link.HeaderOffset.HasValue)
            .Select(link => link.HeaderOffset!.Value).ToHashSet();
        string platform = range.IsXbox360 ? "Xbox 360" : range.WeaponPlatform.ToString();
        Text = $"Weapon  •  {WaWWeaponDefinition.DisplayLabel(range)}  •  World at War {platform}" + (_canApply ? "" : "  •  Read-only");
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(830, 450);
        Size = new Size(1100, 720);

        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 2, RowCount = 2 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 154));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var definition = new TabPage("Definition");
        var preview = new TabPage("Preview & links");
        definition.Controls.Add(panel);
        tabs.TabPages.Add(definition);
        tabs.TabPages.Add(preview);
        WaWWeaponTableViews.AddTabs(tabs, range.WeaponPreview!, Tables, UpdateStatus, () => _apply.Enabled = true);
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (tabs.SelectedTab != preview || preview.Controls.Count > 0) return;
            var browser = createBrowser();
            browser.Dock = DockStyle.Fill;
            preview.Controls.Add(browser);
        };
        Controls.Add(tabs);
        panel.Controls.Add(new Label { Text = $"Header  0x{range.StartOffset:X}", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var add = new Button { AutoSize = true, Text = "Add companion…", Enabled = WaWWeaponDefinition.CanEdit(range) };
        add.Click += async (_, _) =>
        {
            if (!_grid.EndEdit()) return;
            using var dialog = new OpenFileDialog
            {
                Title = "Choose a WaW PS3 file that loads with this weapon",
                Filter = "WaW PS3 FastFiles and zones|*.ff;*.zone"
            };
            if (dialog.ShowDialog(this) == DialogResult.OK) await AddCompanion(dialog.FileName);
        };
        toolbar.Controls.Add(_search, 0, 0);
        toolbar.Controls.Add(add, 1, 0);
        panel.Controls.Add(toolbar, 1, 0);
        panel.Controls.Add(_groups, 0, 1);
        panel.Controls.Add(_grid, 1, 1);
        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 4, Padding = new Padding(6) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var reset = new Button { AutoSize = true, Text = "Reset field" };
        var cancel = new Button { AutoSize = true, Text = "Cancel", DialogResult = DialogResult.Cancel, CausesValidation = false };
        if (_fixedLayout) add.Visible = false;
        if (!_canApply)
        {
            reset.Visible = _apply.Visible = false;
            cancel.Text = "Close";
        }
        footer.Controls.Add(_status);
        footer.Controls.Add(reset);
        footer.Controls.Add(_apply);
        footer.Controls.Add(cancel);
        Controls.Add(footer);
        tabs.SelectedIndexChanged += (_, _) =>
        {
            reset.Visible = _canApply && tabs.SelectedTab == definition;
            UpdateStatus();
        };
        CancelButton = cancel;

        _grid.Columns.Add("Group", "Group");
        _grid.Columns.Add("Field", "Field");
        _grid.Columns.Add("Proposed", "Value");
        _grid.Columns.Add("Original", "Original");
        _grid.Columns.Add("Kind", "Format");
        _grid.Columns.Add("Offset", "Offset");
        int[] widths = [115, 230, 185, 118, 88, 75];
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            column.ReadOnly = column.Index != ValueColumn;
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            column.FillWeight = widths[column.Index];
            column.MinimumWidth = widths[column.Index] * 3 / 4;
        }

        _groups.Items.AddRange(["Overview", "All fields", "Modified", "Reassign links"]);
        if (_fixedLayout && _linkChoices.Count == 0) _groups.Items[3] = "Links";
        foreach (string group in VisibleFields().Select(f => f.Group).Distinct().Order())
            _groups.Items.Add(group);
        _groups.SelectedIndex = advanced ? 1 : 0;
        _groups.SelectedIndexChanged += (_, _) =>
        {
            if (_search.TextLength > 0) _search.Clear();
            else Populate();
        };
        _search.TextChanged += (_, _) => Populate();
        _grid.CellValueChanged += ValueChanged;
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].Tag is not WaWWeaponField field ||
                !_linkedOffsets.Contains(field.Offset)) return;
            tabs.SelectedTab = preview;
            ((WaWWeaponBrowser)preview.Controls[0]).SelectField(field.Offset);
        };
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewComboBoxCell)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            else
                _apply.Enabled = _grid.IsCurrentCellDirty || _changes.Count + Tables.Count > 0;
        };
        reset.Click += (_, _) =>
        {
            if (_grid.CurrentRow is { Tag: WaWWeaponField field } row && !row.Cells[ValueColumn].ReadOnly)
            {
                _grid.CancelEdit();
                row.Cells[ValueColumn].Value = row.Cells[OriginalColumn].Value;
            }
        };
        _apply.Click += (_, _) =>
        {
            if (!_canApply || !_grid.EndEdit() || _changes.Count + Tables.Count == 0) return;
            try
            {
                var shared = Tables.Modified.Where(f => f.Uses.Count > 1).SelectMany(f => f.Uses).Distinct().ToArray();
                if (shared.Length > 0 && MessageBox.Show(this,
                    "These edits affect shared data. Apply to all listed bindings?\r\n\r\n" + string.Join("\r\n", shared),
                    "Shared weapon data", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                PreviousValues.Clear();
                foreach (var field in Tables.Modified)
                    PreviousValues.Add(field.Offset, _zone.AsSpan(field.WriteOffset, field.Size).ToArray());
                if (_fixedLayout)
                {
                    if (_changes.Keys.Any(_linkChoices.ContainsKey) || Tables.Modified.Any(f => !f.Numeric))
                    {
                        UseWaitCursor = true;
                        UpdatedFixedRanges = WaWFixedWeaponLinkEdit.Apply(_zone, _range, _changes, Tables, out var catalog);
                        UpdatedCatalog = catalog;
                        DialogResult = DialogResult.OK;
                    }
                    else if (WaWWeaponDefinition.ApplyFixed(_zone, _range, _changes, Tables, ranges))
                        DialogResult = DialogResult.OK;
                }
                else if (Tables.Count > 0 || _changes.Keys.Any(_linkChoices.ContainsKey))
                {
                    UseWaitCursor = true;
                    var sources = _changes.Where(p => _companions.ContainsKey((p.Key, p.Value)))
                        .ToDictionary(p => p.Key, p => _companions[(p.Key, p.Value)]);
                    UpdatedReferences = WaWWeaponLinkEditor.Apply(_zone, _range, _changes, sources, Tables, out var updated);
                    UpdatedStructure = updated;
                    DialogResult = DialogResult.OK;
                }
                else if (WaWWeaponDefinition.Apply(_zone, _range, _changes))
                    DialogResult = DialogResult.OK;
            }
            catch (InvalidDataException ex)
            {
                MessageBox.Show(this, ex.Message, "Weapon", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { UseWaitCursor = false; }
        };
        Populate();
    }

    private async Task AddCompanion(string path)
    {
        try
        {
            Enabled = false;
            UseWaitCursor = true;
            _status.Text = $"Checking {Path.GetFileName(path)}…";
            var (provider, options) = await Task.Run(() =>
            {
                var source = WaWWeaponProvider.Load(path);
                return (source, source.Choices(_zone, _range));
            });
            if (IsDisposed) return;
            int added = 0;
            foreach (var (field, names) in options)
            {
                var existing = _linkChoices.GetValueOrDefault(field) ?? [];
                var extra = names.Except(existing, StringComparer.OrdinalIgnoreCase).ToArray();
                if (extra.Length == 0) continue;
                foreach (string name in extra) _companions.Add((field, name), provider);
                _linkChoices[field] = [.. existing, .. extra];
                added++;
            }
            _search.Clear();
            _groups.SelectedIndex = 3;
            Populate();
            _status.Text = added == 0
                ? "No new matches. Only private names of the same byte length can use companion definitions."
                : $"{Path.GetFileName(path)} added choices to {added} fields. The game must also load this file.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (IsDisposed) return;
            UpdateStatus();
            MessageBox.Show(this, ex.Message, "Cannot use companion", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            if (!IsDisposed) { UseWaitCursor = false; Enabled = true; }
        }
    }

    private ReadOnlySpan<byte> Header => WaWWeaponDefinition.Header(_zone, _range);

    private IEnumerable<WaWWeaponField> VisibleFields() => WaWWeaponDefinition.Fields.Where(f =>
        !InlineWeapon || f.Editable || f.Offset is 0 or 4 or 8 || _range.WeaponPreview!.FieldNames.ContainsKey(f.Offset));

    private int Read(WaWWeaponField field) => field.ReadBits(Header, _range.WeaponPlatform == Platform.PC);

    private void Populate()
    {
        _grid.EndEdit();
        _grid.SuspendLayout();
        _grid.Rows.Clear();
        string query = _search.Text.Trim();
        var fields = VisibleFields();
        if (query.Length == 0)
            fields = _groups.SelectedIndex switch
            {
                0 => InlineWeapon ? fields.Where(f => Overview.Contains(f.Offset)) : Overview.Select(WaWWeaponDefinition.Field),
                1 => fields,
                2 => fields.Where(f => _changes.ContainsKey(f.Offset)),
                3 => fields.Where(f => _linkedOffsets.Contains(f.Offset)),
                _ => fields.Where(f => f.Group == _groups.Text)
            };
        string? readOnlyReason = _canApply ? null : "Read-only file or external weapon reference";
        var rows = new List<DataGridViewRow>();
        foreach (var field in fields)
        {
            int bits = Read(field);
            string original = field.Format(bits, _range.WeaponPlatform);
            string offset = $"+0x{field.Offset:X3}";
            bool linked = _linkedOffsets.Contains(field.Offset);
            var name = _range.WeaponPreview!.FieldNames.GetValueOrDefault(field.Offset);
            if (linked) name = name?.TrimStart(',');
            if (query.Length != 0 && !$"{field.Group} {field.Name} {offset} {name} {original} {_changes.GetValueOrDefault(field.Offset)}"
                    .Contains(query, StringComparison.OrdinalIgnoreCase)) continue;

            bool known = field.Options == null || (uint)bits < field.Options.Count;
            var targets = _linkChoices.GetValueOrDefault(field.Offset);
            bool editable = _canApply && (_fixedLayout
                ? field.CanEditFixed(_range.WeaponPlatform, bits) || targets != null
                : field.Editable && known || targets != null);
            string format = field.Kind switch
            {
                WaWWeaponKind.Milliseconds => "ms",
                WaWWeaponKind.Count or WaWWeaponKind.Signed => "Integer",
                WaWWeaponKind.ScriptId => "Script ID",
                _ => field.Kind.ToString()
            };
            var row = new DataGridViewRow();
            row.CreateCells(_grid);
            if (editable && targets != null)
            {
                var choice = new DataGridViewComboBoxCell { FlatStyle = FlatStyle.Flat, DropDownWidth = 490, MaxDropDownItems = 18 };
                choice.DisplayMember = nameof(LinkOption.Label);
                choice.ValueMember = nameof(LinkOption.Name);
                choice.DataSource = targets.Prepend(name!).Select(target =>
                    new LinkOption(target, _companions.TryGetValue((field.Offset, target), out var source)
                        ? $"{target}  •  {Path.GetFileName(source.SourcePath)}" : target)).ToArray();
                row.Cells[ValueColumn] = choice;
            }
            else if (editable && field.Options != null)
            {
                var choice = new DataGridViewComboBoxCell { DisplayStyleForCurrentCellOnly = true, FlatStyle = FlatStyle.Flat };
                foreach (string option in field.Options) choice.Items.Add(option);
                row.Cells[ValueColumn] = choice;
            }
            string value = _changes.GetValueOrDefault(field.Offset) ?? name ?? original;
            string raw = field.Size == 2 ? $"0x{bits:X4}" : $"0x{bits:X8}";
            row.SetValues(field.Group, field.Name, value, linked ? name : editable ? original : raw, format, offset);
            row.Tag = field;
            var cell = row.Cells[ValueColumn];
            cell.ReadOnly = !editable;
            cell.ToolTipText = $"Zone 0x{_range.StartOffset + field.Offset:X}  •  {field.Size} bytes  •  " +
                (editable ? "Edit this value" : readOnlyReason ?? $"Read-only  •  {original}");
            if (_fixedLayout && _canApply && field.Editable && !editable)
                cell.ToolTipText += WaWWeaponDefinition.SupportsFixedField(field.Offset, _range.WeaponPlatform)
                    ? "  •  Unexpected stored value"
                    : "  •  Flag encoding unconfirmed for this platform";
            if (linked)
            {
                string reason = _fixedLayout ? editable ? "Choose an earlier binding. Check animation and model compatibility in game" :
                    readOnlyReason ?? "Only packed links with compatible earlier bindings can be changed" :
                    readOnlyReason ?? (targets != null ? "Companion choices show the file the game must load" :
                    bits is -1 or -2 ? "Shared or embedded data is locked. Add a companion for equal-length names" :
                    "No compatible target available at this slot");
                cell.Style.ForeColor = editable ? ThemeManager.Accent : ThemeManager.Muted;
                cell.ToolTipText = $"{name}  •  {original}  •  {reason}. Double-click to preview the current link.";
                row.Cells[OriginalColumn].ToolTipText = $"{name}  •  {raw}";
            }
            else if (!editable) cell.Style.ForeColor = ThemeManager.Muted;
            if (field.Kind == WaWWeaponKind.ScriptId && name != null ||
                !_fixedLayout && _range.WeaponPreview.Materials.ContainsKey(field.Offset))
                cell.ToolTipText += " See Bindings for available replacements.";
            if (_changes.ContainsKey(field.Offset)) cell.Style.BackColor = ThemeManager.WarningBackground;
            rows.Add(row);
        }
        if (rows.Count > 0) _grid.Rows.AddRange(rows.ToArray());
        _grid.ResumeLayout();
        UpdateStatus();
    }

    private void ValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.ColumnIndex != ValueColumn || e.RowIndex < 0) return;
        var row = _grid.Rows[e.RowIndex];
        if (row.Tag is not WaWWeaponField field) return;
        var cell = row.Cells[ValueColumn];
        var value = cell.Value?.ToString() ?? "";
        bool unchanged;
        if (_linkChoices.ContainsKey(field.Offset))
            unchanged = value == row.Cells[OriginalColumn].Value?.ToString();
        else if (!field.Editable) return;
        else if (!field.TryEncode(value, _range.WeaponPlatform, out int bits))
        {
            cell.Value = _changes.GetValueOrDefault(field.Offset) ?? field.Format(Read(field), _range.WeaponPlatform);
            string expected = field.Kind switch
            {
                WaWWeaponKind.Float => "a finite number using a decimal point",
                WaWWeaponKind.Signed => "a whole number",
                _ => "a non-negative whole number"
            };
            MessageBox.Show(this, $"Enter {expected} for {field.Name}. The previous value was kept.", "Invalid value");
            return;
        }
        else unchanged = bits == Read(field);
        if (unchanged) _changes.Remove(field.Offset);
        else _changes[field.Offset] = value;
        cell.Style.BackColor = _changes.ContainsKey(field.Offset) ? ThemeManager.WarningBackground : Color.Empty;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        _apply.Enabled = _changes.Count + Tables.Count > 0;
        if (_fixedLayout)
        {
            _status.Text = !_canApply ? "Read-only. Editing requires a complete file and a resolved local weapon name." :
                $"{_grid.Rows.Count} fields  •  {_changes.Count + Tables.Count} modified  •  Gray values are read-only. Apply, then use File > Save.";
            return;
        }
        if (Tables.Count > 0)
        {
            _status.Text = $"{_changes.Count} definition edits   •   {Tables.Count} table or binding edits   •   Apply, then use File > Save.";
            return;
        }
        string scope = string.IsNullOrWhiteSpace(_search.Text) ? "" : "Search across all groups   •   ";
        _status.Text = _groups.SelectedIndex == 3 && _search.TextLength == 0
            ? $"{_linkChoices.Count} editable links   •   {_changes.Count} modified   •   " +
                (_companions.Count > 0 ? "The game must load the listed companions." : "Add a companion for more choices.")
            : $"{scope}{_grid.Rows.Count} fields   •   {_changes.Count} modified   •   Gray values are read-only. Use File > Save after applying.";
    }
}
