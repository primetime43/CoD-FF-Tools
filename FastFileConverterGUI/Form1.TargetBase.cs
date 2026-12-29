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

    private GroupBox CreateBasePanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 2 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var browse = new Button { Text = "Browse…", AutoSize = true };
        var clear = new Button { Text = "Clear", AutoSize = true, Enabled = false };
        var note = new Label
        {
            AutoSize = true, Text = "Choose the matching target file to keep its native assets and review individual weapon settings."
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
        _baseGroup.Controls.Add(panel);
        return _baseGroup;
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
        var tabs = new TabControl { Dock = DockStyle.Fill };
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
            list.Items.Add(new ListViewItem([change.IsNew ? "Add" : "Replace", change.Type, change.Name])
                { Checked = !mismatch, Tag = change });
        list.EndUpdate();
        changes.Controls.Add(list);
        using var weapons = new TabPage($"Weapon settings ({review.WeaponSettings.Count:N0})");
        var filter = new TextBox { Dock = DockStyle.Top, Enabled = review.WeaponSettings.Count > 0, PlaceholderText = "Filter by weapon, group or setting…" };
        var guidance = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2, 6, 2, 6),
            Text = $"{review.MatchedWeapons:N0} weapons matched. " + (review.WeaponSettings.Count == 0
                ? "No compatible setting differences. See Excluded source items for skipped fields."
                : "Check changes to import. Filtering keeps previous selections. Differences may be platform defaults.")
        };
        var fields = new ListView
        {
            Dock = DockStyle.Fill, CheckBoxes = true, View = View.Details, FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, HideSelection = false, ShowItemToolTips = true
        };
        fields.Columns.Add("Weapon", 205);
        fields.Columns.Add("Group", 110);
        fields.Columns.Add("Setting", 225);
        fields.Columns.Add("Base", 100);
        fields.Columns.Add("Source", 100);
        weapons.Controls.AddRange([fields, filter, guidance]);
        var excluded = new TabPage($"Excluded source items ({review.Excluded.Count:N0})");
        var details = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
        details.Items.AddRange(review.Excluded.ToArray());
        excluded.Controls.Add(details);
        tabs.TabPages.Add(changes);
        if (review.MatchedWeapons > 0) tabs.TabPages.Add(weapons);
        tabs.TabPages.Add(excluded);
        if (review.Changes.Count == 0) tabs.SelectedTab = weapons;
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(0, 6, 0, 0) };
        var all = new Button { Text = "Select all", AutoSize = true };
        var none = new Button { Text = "Select none", AutoSize = true };
        var build = new Button { DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        bool updating = false;
        void UpdateCount()
        {
            if (updating) return;
            int count = list.CheckedItems.Count + review.WeaponSettings.Count(s => s.Selected);
            build.Text = count == 1 ? "Build copy with 1 change" : $"Build copy with {count:N0} changes";
            build.Enabled = count > 0;
            bool weaponTab = tabs.SelectedTab == weapons;
            all.Text = weaponTab ? "Select visible" : "Select all";
            none.Text = weaponTab ? "Clear visible" : "Select none";
            all.Enabled = none.Enabled = weaponTab ? fields.Items.Count > 0 : tabs.SelectedTab == changes;
        }
        void CheckAll(bool value)
        {
            updating = true;
            var active = tabs.SelectedTab == weapons ? fields : list;
            active.BeginUpdate();
            foreach (ListViewItem item in active.Items) item.Checked = value;
            active.EndUpdate();
            updating = false;
            UpdateCount();
        }
        void FilterSettings()
        {
            updating = true;
            fields.BeginUpdate();
            fields.Items.Clear();
            string query = filter.Text.Trim();
            foreach (var setting in review.WeaponSettings)
            {
                var field = setting.Field;
                string label = $"{setting.Weapon} · {field.Group} · {field.Name}";
                if (!label.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                fields.Items.Add(new ListViewItem([setting.Weapon, field.Group, field.Name,
                    setting.OriginalValue, setting.SourceValue])
                {
                    Tag = setting, Checked = setting.Selected,
                    ToolTipText = $"{label} (+0x{field.Offset:X}) · {setting.OriginalValue} → {setting.SourceValue}"
                });
            }
            fields.EndUpdate();
            updating = false;
            UpdateCount();
        }
        fields.ItemChecked += (_, e) =>
        {
            ((WaWWeaponSetting)e.Item.Tag!).Selected = e.Item.Checked;
            UpdateCount();
        };
        filter.TextChanged += (_, _) => FilterSettings();
        FilterSettings();
        list.ItemChecked += (_, _) => UpdateCount();
        tabs.SelectedIndexChanged += (_, _) => UpdateCount();
        all.Click += (_, _) => CheckAll(true);
        none.Click += (_, _) => CheckAll(false);
        buttons.Controls.AddRange([all, none, build, cancel]);
        dialog.Controls.AddRange([tabs, buttons, summary]);
        dialog.CancelButton = cancel;
        UpdateCount();
        if (dialog.ShowDialog(this) != DialogResult.OK) return false;
        foreach (ListViewItem row in list.Items) ((WaWImportItem)row.Tag!).Selected = row.Checked;
        return true;
    }
}
