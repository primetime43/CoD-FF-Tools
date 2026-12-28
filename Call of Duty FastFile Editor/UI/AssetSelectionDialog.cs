using Call_of_Duty_FastFile_Editor.GameDefinitions;
using Call_of_Duty_FastFile_Editor.Models;

namespace Call_of_Duty_FastFile_Editor.UI;

public partial class AssetSelectionDialog : Form
{
    internal static readonly string[] GhostsRawFileTypes = ["rawfile", "scriptfile", "luafile"];
    private sealed record AssetChoice(string Label, string[] Types, int? Count, string View);

    public IReadOnlySet<string> SelectedTypes { get; private set; } = new HashSet<string>();

    public AssetSelectionDialog(IReadOnlyList<ZoneAssetRecord>? records, FastFile fastFile, int tagCount = 0)
    {
        InitializeComponent();

        var definition = GameDefinitionFactory.GetDefinition(fastFile);
        ConfigureLayout(fastFile, fastFile.IsCod5File ? "World at War" : definition.ShortName);
        var groups = (records ?? []).GroupBy(record => FastFileLib.ZoneAssetCatalog.TypeName(
            (uint)Services.AssetRecordProcessor.GetAssetTypeValue(fastFile, record), fastFile.GameVersionEnum,
            fastFile.IsXbox360, fastFile.IsPC, fastFile.IsWii), StringComparer.OrdinalIgnoreCase).ToArray();
        var choices = new List<AssetChoice>();
        bool wawPs3 = fastFile.IsCod5File && fastFile.Platform == "PS3";
        if (fastFile.IsGhostsFile)
        {
            int rawCount = groups.Where(group => GhostsRawFileTypes.Contains(group.Key, StringComparer.OrdinalIgnoreCase))
                .Sum(group => group.Count());
            if (rawCount > 0)
                choices.Add(new AssetChoice("Raw Files and Scripts", GhostsRawFileTypes, rawCount, "Viewer"));
        }

        foreach (var group in groups)
        {
            string type = group.Key.ToLowerInvariant();
            if (fastFile.IsGhostsFile && GhostsRawFileTypes.Contains(type))
                continue;

            bool hasViewer = definition.IsSupportedAssetTypeName(type) ||
                wawPs3 && type is ("fx" or "impactfx" or "sound" or "snddriverglobals" or "xmodel" or "menu" or "map_ents" or "physpreset" or "physconstraints" or "font" or "image"
                    or "xmodelpieces" or "loaded_sound" or "packindex" or "vertexshader" or "pixelshader" or "gfx_map");
            choices.Add(new AssetChoice(MainWindowForm.AssetTypeFilterLabel(type), [type], group.Count(),
                hasViewer ? "Viewer" : "Asset list"));
        }
        if (wawPs3)
        {
            foreach (string type in new[] { "physpreset", "physconstraints", "material", "image" })
                if (!groups.Any(group => string.Equals(group.Key, type, StringComparison.OrdinalIgnoreCase)))
                    choices.Add(new AssetChoice(MainWindowForm.AssetTypeFilterLabel(type), [type], null, "Viewer"));
        }
        if (tagCount > 0)
            choices.Add(new AssetChoice("Script Strings", ["tags"], tagCount, "Viewer"));

        foreach (var choice in choices.OrderBy(choice => choice.View == "Asset list")
                     .ThenBy(choice => choice.Label, StringComparer.OrdinalIgnoreCase))
        {
            var item = new ListViewItem(choice.Label) { Tag = choice, ToolTipText = string.Join(", ", choice.Types) };
            item.SubItems.Add(choice.Count?.ToString("N0") ?? "—");
            if (wawPs3 && choice.Types[0] is ("physpreset" or "physconstraints" or "material" or "image"))
                item.ToolTipText = "Includes inline definitions found while parsing asset bodies.";
            item.SubItems.Add(choice.View);
            assetListView.Items.Add(item);
            item.Checked = true;
        }
        UpdateSummary();
    }

    private void ConfigureLayout(FastFile file, string game)
    {
        SuspendLayout();
        Text = "Choose asset views";
        FormBorderStyle = FormBorderStyle.Sizable;
        ShowInTaskbar = false;
        Padding = new Padding(18);
        MinimumSize = LogicalToDeviceUnits(new Size(535, 430));
        ClientSize = LogicalToDeviceUnits(new Size(590, 545));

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
            Text = "Choose what appears in Asset Explorer. The Asset Pool still lists every asset.",
            Dock = DockStyle.Top, Height = Font.Height * 2, UseMnemonic = false
        };

        typeColumn.Text = "Asset group";
        supportedColumn.Text = "View";
        countColumn.Width = LogicalToDeviceUnits(96);
        supportedColumn.Width = LogicalToDeviceUnits(118);
        assetListView.Dock = DockStyle.Fill;
        assetListView.ShowItemToolTips = true;
        assetListView.GridLines = false;
        assetListView.HideSelection = false;
        assetListView.AccessibleName = "Asset groups";
        assetListView.Resize += (_, _) => typeColumn.Width = Math.Max(LogicalToDeviceUnits(155),
            assetListView.ClientSize.Width - countColumn.Width - supportedColumn.Width - SystemInformation.VerticalScrollBarWidth - 2);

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
        Controls.AddRange([selection, hint, actions]);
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
            .SelectMany(item => ((AssetChoice)item.Tag!).Types).ToHashSet(StringComparer.OrdinalIgnoreCase);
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
        summaryLabel.Text = selected == 0 ? "Asset Pool only" : $"{selected:N0} of {assetListView.Items.Count:N0} asset groups selected";
    }
}
