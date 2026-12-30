using FastFileLib;

namespace FastFileConverterGUI;

public partial class Form1
{
    private readonly GroupBox _baseGroup = new()
    {
        Text = "Target base FastFile (optional)", AutoSize = true, Dock = DockStyle.Fill,
        Padding = new Padding(10), Visible = false
    };
    private readonly TextBox _basePath = new() { ReadOnly = true, Dock = DockStyle.Fill };
    private readonly TextBox _referencePaths = new() { ReadOnly = true, Dock = DockStyle.Fill,
        PlaceholderText = "Optional · WaW FastFiles with scripts or controls, or a target function profile (.json)" };
    private string[] _referenceFiles = [];

    private GroupBox CreateBasePanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 3 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var browse = new Button { Text = "Browse…", AutoSize = true };
        var clear = new Button { Text = "Clear", AutoSize = true, Enabled = false };
        var note = new Label
        {
            AutoSize = true, Text = "For mod menus, choose the matching target patch (ideally clean) and review the scripts."
        };
        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Title = "Choose a matching target FastFile", Filter = "FastFiles|*.ff" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var analysis = FastFileConverter.Analyze(dialog.FileName);
            if (!analysis.IsValid || analysis.GameVersion != GameVersion.WaW ||
                !_targetPlatformCombo.Items.Contains(analysis.DetectedPlatform) ||
                dialog.FileName.Equals(_inputPathTextBox.Text, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "Choose a separate World at War FastFile from the target platform.",
                    "Invalid base", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _targetPlatformCombo.SelectedItem = analysis.DetectedPlatform;
            _basePath.Text = dialog.FileName;
        };
        clear.Click += (_, _) => _basePath.Clear();
        _basePath.TextChanged += (_, _) =>
        {
            clear.Enabled = _basePath.TextLength > 0;
            _targetPlatformCombo.Enabled = !clear.Enabled;
        };
        panel.Controls.Add(_basePath, 0, 0);
        panel.Controls.Add(browse, 1, 0);
        panel.Controls.Add(clear, 2, 0);
        panel.Controls.Add(note, 0, 1);
        panel.SetColumnSpan(note, 3);
        var add = new Button { Text = "Add references…", AutoSize = true };
        var reset = new Button { Text = "Clear", AutoSize = true, Enabled = false };
        add.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Add read-only references for compatibility checks", Multiselect = true,
                Filter = "WaW FastFiles and target function profiles|*.ff;*.json|FastFiles|*.ff|Function profiles|*.json"
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            _referenceFiles = _referenceFiles.Concat(dialog.FileNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            _referencePaths.Text = string.Join("  ·  ", _referenceFiles.Select(Path.GetFileName));
        };
        _referencePaths.TextChanged += (_, _) =>
        {
            reset.Enabled = _referencePaths.TextLength > 0;
            if (!reset.Enabled) _referenceFiles = [];
        };
        reset.Click += (_, _) => _referencePaths.Clear();
        panel.Controls.Add(_referencePaths, 0, 2);
        panel.Controls.Add(add, 1, 2);
        panel.Controls.Add(reset, 2, 2);
        _baseGroup.Controls.Add(panel);
        return _baseGroup;
    }

    private sealed record SettingRow(string Asset, string Group, string Field, string Before, string After,
        Action<bool> Select, string? Hint = null)
    {
        internal bool Checked { get; set; }
    }

    private bool ReviewImports(WaWImportReview review)
    {
        using var dialog = new Form
        {
            Text = "Review imports into target copy", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(790, 540), MinimumSize = new Size(680, 440), Padding = new Padding(10)
        };
        bool mismatch = review.TargetZone == null ||
            !string.Equals(review.SourceZone, review.TargetZone, StringComparison.OrdinalIgnoreCase);
        var summary = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 3, 4, 10),
            Text = $"Source  {review.SourceZone ?? Path.GetFileName(_inputPathTextBox.Text)}    →    " +
                   $"Base  {review.TargetZone ?? Path.GetFileName(_basePath.Text)}    ·    {review.TargetRecords:N0} base records\n" +
                   $"{review.Identical:N0} match on supported values. Unchecked items keep the target version. Scripts are copied unchanged.\n" +
                   (mismatch ? "Zone names differ or are missing. Check the base before selecting changes." :
                       "Differences can include platform defaults. The converter cannot identify which changes are mods.")
        };
        var tabs = new TabControl { Dock = DockStyle.Fill, Multiline = true };
        var changes = new TabPage($"Changes ({review.Changes.Count:N0})");
        var list = new ListView
        {
            Dock = DockStyle.Fill, CheckBoxes = true, View = View.Details, FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, HideSelection = false
        };
        list.Columns.Add("Import", 110);
        list.Columns.Add("Type", 110);
        list.Columns.Add("Name", 510);
        list.BeginUpdate();
        foreach (var change in review.Changes)
            list.Items.Add(new ListViewItem([change.Type switch
            {
                "xmodel" => "Vertices only",
                "image" => "Pixels only",
                _ => change.IsNew ? "Add" : "Replace"
            }, change.Type, change.Name])
                { Checked = !mismatch && change.Selected, Tag = change });
        list.EndUpdate();
        changes.Controls.Add(list);
        changes.Tag = list;
        var excluded = new TabPage($"Excluded source items ({review.Excluded.Count:N0})");
        var details = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
        details.Items.AddRange(review.Excluded.ToArray());
        excluded.Controls.Add(details);
        tabs.TabPages.Add(changes);
        using var compatibility = new CompatibilityPage();
        using var functions = new CompatibilityPage(functions: true);
        WaWConversionAnalysis? report = null;
        static bool CheckFile(WaWImportItem c) => c.IsScript ||
            c.Type == "rawfile" && c.Name.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase);
        bool checkScripts = review.BaseOnlyScripts.Count > 0 || review.Changes.Any(CheckFile);
        if (checkScripts) tabs.TabPages.AddRange([compatibility, functions]);
        bool reviewed = false;
        using var baseScripts = new TabPage($"Base-only scripts ({review.BaseOnlyScripts.Count:N0})");
        var paths = new ListView
        {
            Dock = DockStyle.Fill, CheckBoxes = true, View = View.Details, FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, HideSelection = false
        };
        paths.Columns.Add("Remove from copy", 350);
        paths.Columns.Add("Incoming script that references this file", 390);
        foreach (var script in review.BaseOnlyScripts)
            paths.Items.Add(new ListViewItem([script.Name, script.ReferencedBy ?? "No direct reference found"]) { Tag = script });
        var caution = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 6, 0, 6),
            Text = "Check only scripts you want to remove from the copy. This also selects all incoming GSC and CSC changes.\n" +
                   "Keep dependencies unless another FastFile supplies them. Dynamic calls and external scripts can be missed."
        };
        baseScripts.Controls.AddRange([paths, caution]);
        if (paths.Items.Count > 0) tabs.TabPages.Add(baseScripts);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(0, 6, 0, 0) };
        var all = new Button { Text = "Select all", AutoSize = true };
        var none = new Button { Text = "Select none", AutoSize = true };
        var build = new Button { AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        bool updating = false;
        bool NeedsReview() => checkScripts && !reviewed && (paths.CheckedItems.Count > 0 ||
            list.CheckedItems.Cast<ListViewItem>().Any(row => CheckFile((WaWImportItem)row.Tag!)));
        void UpdateCount()
        {
            if (updating) return;
            int count = list.CheckedItems.Count + review.WeaponSettings.Count(s => s.Selected) +
                review.MenuSettings.Count(s => s.Selected) + paths.CheckedItems.Count;
            build.Text = count == 1 ? "Build copy with 1 change" : $"Build copy with {count:N0} changes";
            if (paths.CheckedItems.Count > 0)
                build.Text += paths.CheckedItems.Count == 1 ? " (1 removal)" : $" ({paths.CheckedItems.Count:N0} removals)";
            if (checkScripts && report == null)
            {
                compatibility.Text = "Compatibility";
                functions.Text = "Function evidence";
            }
            if (NeedsReview())
            {
                build.Text = "Review compatibility…";
            }
            build.Enabled = count > 0;
            bool filtered = tabs.SelectedTab != changes;
            all.Text = filtered ? "Select visible" : "Select all";
            none.Text = filtered ? "Clear visible" : "Select none";
            all.Enabled = none.Enabled = tabs.SelectedTab?.Tag is ListView { Items.Count: > 0 };
        }
        void CheckRows(Func<ListViewItem, bool> select)
        {
            if (tabs.SelectedTab?.Tag is not ListView active) return;
            updating = true;
            active.BeginUpdate();
            foreach (ListViewItem item in active.Items) item.Checked = select(item);
            active.EndUpdate();
            updating = false;
            UpdateCount();
        }
        TabPage? AddSettings(string title, string asset, int matched, SettingRow[] rows, bool menus)
        {
            if (matched == 0) return null;
            var page = new TabPage($"{title} ({rows.Length:N0})");
            var filter = new TextBox
            {
                Dock = DockStyle.Top, Enabled = rows.Length > 0,
                PlaceholderText = menus ? "Filter by menu, control, field, text or action…" : "Filter by weapon, group or setting…"
            };
            var guidance = new Label
            {
                Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2, 6, 2, 6),
                Text = $"{matched:N0} {asset.ToLowerInvariant()}s matched. " + (rows.Length == 0
                    ? "No compatible differences. See Excluded source items for skipped fields."
                    : menus ? "Checked values replace the base. Actions and localization keys copy verbatim. Verify dependencies."
                    : "Check changes to import. Filtering keeps previous selections. Differences may be platform defaults.")
            };
            var fields = new ListView
            {
                Dock = DockStyle.Fill, CheckBoxes = true, View = View.Details, FullRowSelect = true,
                HeaderStyle = ColumnHeaderStyle.Nonclickable, HideSelection = false, ShowItemToolTips = true
            };
            fields.Columns.Add(asset, 205);
            fields.Columns.Add(menus ? "Control" : "Group", menus ? 135 : 110);
            fields.Columns.Add("Setting", menus ? 120 : 225);
            fields.Columns.Add("Base", menus ? 140 : 100);
            fields.Columns.Add("Source", menus ? 140 : 100);
            page.Tag = fields;
            page.Controls.AddRange([fields, filter, guidance]);
            if (menus && rows.Length > 0)
            {
                var detail = new TextBox
                {
                    Dock = DockStyle.Bottom, Height = 116, Multiline = true, ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical, PlaceholderText = "Select a row to compare the full values."
                };
                page.Controls.Add(detail);
                fields.SelectedIndexChanged += (_, _) =>
                {
                    detail.Text = fields.SelectedItems.Count > 0 && fields.SelectedItems[0].Tag is SettingRow row
                        ? $"Base\r\n{row.Before}\r\n\r\nSource\r\n{row.After}" : "";
                };
            }
            tabs.TabPages.Add(page);
            void FilterSettings()
            {
                updating = true;
                fields.BeginUpdate();
                fields.Items.Clear();
                string query = filter.Text.Trim();
                foreach (var row in rows)
                {
                    string label = $"{row.Asset} · {row.Group} · {row.Field}";
                    if (!label.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !row.Before.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !row.After.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                    fields.Items.Add(new ListViewItem([row.Asset, row.Group, row.Field, row.Before, row.After])
                    {
                        Tag = row, Checked = row.Checked, ToolTipText = row.Hint ?? label
                    });
                }
                fields.EndUpdate();
                updating = false;
                UpdateCount();
            }
            fields.ItemChecked += (_, e) =>
            {
                var row = (SettingRow)e.Item.Tag!;
                row.Checked = e.Item.Checked;
                row.Select(row.Checked);
                UpdateCount();
            };
            filter.TextChanged += (_, _) => FilterSettings();
            FilterSettings();
            return page;
        }

        var weapons = AddSettings("Weapon settings", "Weapon", review.MatchedWeapons,
            review.WeaponSettings.Select(s => new SettingRow(s.Weapon, s.Field.Group, s.Field.Name,
                s.OriginalValue, s.SourceValue, value => s.Selected = value,
                $"{s.Field.Name} (+0x{s.Field.Offset:X}) · {s.OriginalValue} → {s.SourceValue}")).ToArray(), false);
        var menus = AddSettings("Menu settings", "Menu", review.MatchedMenus,
            review.MenuSettings.Select(s => new SettingRow(s.Menu, s.Item, s.Field,
                s.OriginalValue, s.SourceValue, value => s.Selected = value)).ToArray(), true);
        tabs.TabPages.Add(excluded);
        if (review.Changes.Count == 0)
            tabs.SelectedTab = review.WeaponSettings.Count > 0 ? weapons : review.MenuSettings.Count > 0 ? menus : baseScripts;
        paths.ItemChecked += (_, e) =>
        {
            report = null;
            reviewed = false;
            if (e.Item.Checked)
                foreach (ListViewItem row in list.Items)
                    if (row.Tag is WaWImportItem { IsScript: true }) row.Checked = true;
            UpdateCount();
        };
        list.ItemChecked += (_, e) =>
        {
            report = null;
            reviewed = false;
            if (!e.Item.Checked && e.Item.Tag is WaWImportItem { IsScript: true } && paths.CheckedItems.Count > 0)
                foreach (ListViewItem path in paths.Items) path.Checked = false;
            UpdateCount();
        };
        if (review.Changes.Any(c => c.IsScript))
        {
            var scriptsOnly = new Button { Text = "Select GSC and CSC only on this tab", AutoSize = true };
            scriptsOnly.Click += (_, _) => CheckRows(row => row.Tag is WaWImportItem { IsScript: true });
            var scripts = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            scripts.Controls.Add(scriptsOnly);
            scripts.Controls.Add(new Label
            {
                AutoSize = true, Padding = new Padding(0, 7, 0, 0),
                Text = "For mod menus, also check for required text, tables and configs."
            });
            changes.Controls.Add(scripts);
        }
        void ReadSelection()
        {
            foreach (ListViewItem row in paths.Items) ((WaWBaseScript)row.Tag!).Remove = row.Checked;
            foreach (ListViewItem row in list.Items) ((WaWImportItem)row.Tag!).Selected = row.Checked;
        }
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (tabs.SelectedTab == compatibility || tabs.SelectedTab == functions)
            {
                if (report == null)
                {
                    ReadSelection();
                    report = review.AnalyzeCompatibility();
                    compatibility.ShowFindings(report.Findings);
                    functions.ShowFindings(report.Functions);
                }
                if (tabs.SelectedTab == compatibility) reviewed = true;
            }
            UpdateCount();
        };
        build.Click += (_, _) =>
        {
            ReadSelection();
            if (NeedsReview())
            {
                tabs.SelectedTab = compatibility;
                return;
            }
            dialog.DialogResult = DialogResult.OK;
        };
        all.Click += (_, _) => CheckRows(_ => true);
        none.Click += (_, _) => CheckRows(_ => false);
        buttons.Controls.AddRange([all, none, build, cancel]);
        dialog.Controls.AddRange([tabs, buttons, summary]);
        dialog.CancelButton = cancel;
        UpdateCount();
        return dialog.ShowDialog(this) == DialogResult.OK;
    }
}
