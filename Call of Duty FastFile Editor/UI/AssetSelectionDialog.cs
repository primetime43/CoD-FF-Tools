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

        Text = "Choose Asset Tabs";
        titleLabel.Text = "Asset tabs";
        infoLabel.Text = "Choose which tabs to show. The Asset Pool lists all assets.";
        okButton.Text = "Open";
        supportedColumn.Text = "View";
        typeColumn.Width = 244;
        countColumn.Width = 76;
        supportedColumn.Width = 129;
        assetListView.ShowItemToolTips = true;
        assetListView.GridLines = false;
        assetListView.AccessibleName = "Asset tabs";
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = Size;

        var definition = GameDefinitionFactory.GetDefinition(fastFile);
        gameLabel.Text = $"Game: {(fastFile.IsCod5File ? "WaW" : definition.ShortName)}";
        platformLabel.Text = $"Platform: {fastFile.Platform}";
        signedLabel.Text = $"Signed: {(fastFile.FastFileMagic == FastFileLib.FastFileInfo.SignedMagic ? "Yes" : "No")}";
        sizeLabel.Text = $"Size: {FastFileLib.FastFileInfo.FormatFileSize(fastFile.FileLength)}";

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
