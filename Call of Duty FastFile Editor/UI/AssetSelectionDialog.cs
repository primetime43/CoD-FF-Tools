using Call_of_Duty_FastFile_Editor.GameDefinitions;
using Call_of_Duty_FastFile_Editor.Models;

namespace Call_of_Duty_FastFile_Editor.UI;

public partial class AssetSelectionDialog : Form
{
    public IReadOnlySet<string> SelectedTypes { get; private set; } = new HashSet<string>();

    public AssetSelectionDialog(AssetRecordCollection records, FastFile fastFile)
    {
        InitializeComponent();
        string game = fastFile.IsCod5File ? "World at War" : fastFile.IsMW3File ? "MW3" :
            GameDefinitionFactory.GetDefinition(fastFile).ShortName;
        ConfigureLayout(fastFile, game);
        if (fastFile.OpenedFastFileZone.AssetLayout.IsMw2Pc64)
            infoLabel.Text += "    ·    64-bit";
        var total = records.Catalog.Total;
        if (!fastFile.IsMW3File && total.Total > 0)
            infoLabel.Text += $"    ·    {total.Total:N0} pool records    ·    {total.Editable:N0} editable";

        if (fastFile.IsMW3File)
            infoLabel.Text = records.Mw3ReadError is { } error ? $"MW3 PS3 (read only)    ·    {error}" :
                $"MW3 PS3    ·    {total.Total:N0} pool records    ·    {records.RawFileNodes.Count:N0} raw files    ·    Saves to .mw3.zone";

        static string Label(AssetGroupCoverage group) => group.Types.Length > 1 ? "Raw Files and Scripts" :
            group.Types[0] == "tags" ? "Script Strings" : MainWindowForm.AssetTypeFilterLabel(group.Types[0]);
        foreach (var group in AssetGroupCoverage.Read(records, fastFile).OrderBy(Label, StringComparer.OrdinalIgnoreCase))
        {
            string editing = group.Editable == 0 ? "Read-only" :
                group.Editable == group.Total ? $"All {group.Total:N0}" : $"{group.Editable:N0} of {group.Total:N0}";
            string parsing = ParsingStatus(group);
            if (fastFile.IsMW3File && group.Types[0] == "rawfile" && records.RawFileNodes.Count > 0)
            {
                editing = "Zone copy";
                parsing = group.Full == group.Total ? "Fully parsed" : "Text found, pool links unverified";
            }
            var item = new ListViewItem([Label(group), group.Total.ToString("N0"), parsing, editing])
            {
                Tag = group, ToolTipText = $"{Label(group)} · {parsing} · {editing}"
            };
            if (group.HasFooter)
                item.ToolTipText += "\nIncludes one read-only zone footer.";
            if (group.Embedded)
                item.ToolTipText += "\nFound inside other assets. These have no separate Asset Pool records.";
            assetListView.Items.Add(item);
            item.Checked = true;
        }
        UpdateSummary();
    }

    private static string ParsingStatus(AssetGroupCoverage group)
    {
        if (group.Full == group.Total) return "Fully parsed";
        if (group.Partial == group.Total) return "Partially parsed";
        if (group.Unparsed == group.Total) return "Unparsed";
        if (group.References == group.Total) return "References only";
        var parts = new List<string>();
        if (group.Embedded) parts.Add($"{group.Total - group.References:N0} embedded");
        if (group.Full > 0) parts.Add($"{group.Full:N0} full");
        if (group.Partial > 0) parts.Add($"{group.Partial:N0} partial");
        if (group.References > 0) parts.Add($"{group.References:N0} reference" + (group.References == 1 ? "" : "s"));
        if (group.Unparsed > 0) parts.Add($"{group.Unparsed:N0} unparsed");
        return string.Join("  ·  ", parts);
    }

    private void ConfigureLayout(FastFile file, string game)
    {
        SuspendLayout();
        Text = "Asset coverage and selection";
        FormBorderStyle = FormBorderStyle.Sizable;
        ShowInTaskbar = false;
        Padding = new Padding(18);
        MinimumSize = LogicalToDeviceUnits(new Size(650, 430));
        ClientSize = LogicalToDeviceUnits(new Size(720, 555));

        string signature = file.FastFileMagic == FastFileLib.FastFileInfo.SignedMagic ? "Signed" : "Unsigned";
        titleLabel.Text = Path.GetFileName(file.IsFromZoneFile ? file.ZoneFilePath : file.FfFilePath);
        titleLabel.UseMnemonic = false;
        titleLabel.AutoEllipsis = true;
        titleLabel.AutoSize = false;
        titleLabel.Dock = DockStyle.Top;
        titleLabel.Height = titleLabel.Font.Height + 4;
        fileInfoGroupBox.Dispose();
        infoLabel.Text = $"{game}    ·    {file.Platform}    ·    {(file.IsFromZoneFile ? "Zone" : signature)}    ·    {FastFileLib.FastFileInfo.FormatFileSize(file.FileLength)}";
        infoLabel.ForeColor = SystemColors.GrayText;
        infoLabel.Dock = DockStyle.Top;
        infoLabel.AutoSize = false;
        infoLabel.Height = Font.Height + 14;
        var hint = new Label
        {
            Text = "Choose what to show in Asset Explorer. The Asset Pool still lists every record.",
            Dock = DockStyle.Top, Height = Font.Height * 2, UseMnemonic = false
        };

        typeColumn.Text = "Asset group";
        supportedColumn.Text = "Parsing";
        var editingColumn = assetListView.Columns.Add("Editable", LogicalToDeviceUnits(110));
        countColumn.Width = LogicalToDeviceUnits(72);
        countColumn.TextAlign = HorizontalAlignment.Right;
        assetListView.Dock = DockStyle.Fill;
        assetListView.ShowItemToolTips = true;
        assetListView.GridLines = false;
        assetListView.HideSelection = false;
        assetListView.AccessibleName = "Asset groups";
        assetListView.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        assetListView.Resize += (_, _) =>
        {
            int width = assetListView.ClientSize.Width - countColumn.Width - editingColumn.Width - 2;
            typeColumn.Width = Math.Max(LogicalToDeviceUnits(172), width * 41 / 100);
            supportedColumn.Width = Math.Max(LogicalToDeviceUnits(200), width - typeColumn.Width);
        };

        selectAllButton.Text = "Select all";
        selectNoneButton.Text = "Select none";
        foreach (var button in new[] { selectAllButton, selectNoneButton })
        {
            button.AutoSize = true;
            button.MinimumSize = LogicalToDeviceUnits(new Size(86, 29));
            button.Anchor = AnchorStyles.None;
            button.Margin = new Padding(0, 0, 8, 0);
        }
        summaryLabel.Anchor = AnchorStyles.Left;
        summaryLabel.ForeColor = SystemColors.GrayText;
        var selection = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 10) };
        selection.Controls.AddRange([selectAllButton, selectNoneButton, summaryLabel]);
        okButton.Text = "Open";
        var actions = EditorStyle.Actions(okButton, cancelButton);
        var legend = new Label
        {
            Dock = DockStyle.Bottom, Height = Font.Height * 2 + 12, Padding = new Padding(0, 8, 0, 0),
            Text = "Editable counts assets with at least one field or file you can change.\n" +
                "References point to other definitions. Embedded assets are stored inside another asset."
        };
        Controls.AddRange([legend, selection, hint, actions]);
        AcceptButton = okButton;
        CancelButton = cancelButton;
        assetListView.BringToFront();
        selection.SendToBack();
        hint.SendToBack();
        infoLabel.SendToBack();
        titleLabel.SendToBack();
        ResumeLayout(true);
    }

    private void okButton_Click(object sender, EventArgs e)
    {
        SelectedTypes = assetListView.CheckedItems.Cast<ListViewItem>()
            .SelectMany(item => ((AssetGroupCoverage)item.Tag!).Types)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        DialogResult = DialogResult.OK;
    }

    private void cancelButton_Click(object sender, EventArgs e) => DialogResult = DialogResult.Cancel;

    private void selectAllButton_Click(object sender, EventArgs e) => SetAll(true);

    private void selectNoneButton_Click(object sender, EventArgs e) => SetAll(false);

    private void SetAll(bool value)
    {
        foreach (ListViewItem item in assetListView.Items)
            item.Checked = value;
    }

    private void assetListView_ItemCheck(object sender, ItemCheckEventArgs e) => UpdateSummary(e);

    private void UpdateSummary(ItemCheckEventArgs? pending = null)
    {
        int selected = assetListView.Items.Cast<ListViewItem>().Count(item =>
            item.Index == pending?.Index ? pending.NewValue == CheckState.Checked : item.Checked);
        summaryLabel.Text = selected == 0 ? "Asset Pool only" : $"{selected:N0} of {assetListView.Items.Count:N0} groups selected";
    }
}
