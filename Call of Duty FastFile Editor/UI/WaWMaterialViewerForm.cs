using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed partial class WaWMaterialViewerForm : Form
{
    private readonly PictureBox _preview = new()
    {
        Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Material texture preview"
    };

    public WaWMaterialViewerForm(WaWMaterialDetails material, WaWMaterialDetails? definition, byte[] zone,
        Action<WaWMaterialDetails, IWin32Window> openTechSet, WaWMaterialEditor? editor = null,
        Action<WaWMaterialEdit>? applied = null)
    {
        var source = definition ?? material;
        string name = material.Name?.TrimStart(',') ?? "Unnamed";
        Text = $"Material – {name}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1050, 660);
        MinimumSize = new Size(650, 420);

        string linkedTechSet = NamedResource(source.TechniqueSetName, Pointer(source.TechniqueSetPointer));
        string location = $"Zone offset 0x{source.Offset:X}";
        if (material.Name?.StartsWith(',') == true)
            location = definition == null ? $"Named reference to {name}" : $"Named reference to {name}  •  {location}";
        var summary = new Label
        {
            AutoSize = true, Margin = new Padding(6, 8, 4, 0), Text = $"{location}  •  TechSet {linkedTechSet}"
        };
        var technique = new Button { Text = "Open TechSet", AutoSize = true, Enabled = source.TechniqueSet != null };
        technique.Click += (_, _) => openTechSet(source, this);
        var export = new Button { Text = "Export material…", AutoSize = true };
        export.Click += async (_, _) => await WaWMaterialExportDialog.ExportAsync(this, zone, [material]);
        var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(5), WrapContents = true };
        header.Controls.AddRange([technique, export, summary]);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var textures = CreateList("Texture bindings", ("Slot", 45), ("Role", 110), ("Image", 195),
            ("Sampler", 72), ("Name hash", 100), ("Resource", 100));
        for (int index = 0; index < source.Textures.Entries.Count; index++)
        {
            var texture = source.Textures.Entries[index];
            string image = NamedResource(texture.ImageName ?? texture.Image?.Name, texture.IsWater ? "Water data" : "—");
            textures.Items.Add(new ListViewItem([index.ToString(), texture.Role, image,
                $"0x{texture.Sampler:X2}", $"0x{texture.NameHash:X8}", Pointer(texture.ResourcePointer)])
            {
                Tag = texture,
                ToolTipText = $"Semantic {texture.Semantic}  •  Name bytes 0x{texture.NameStart:X2} / 0x{texture.NameEnd:X2}" +
                    $"  •  Mature-content byte 0x{texture.MatureContent:X2}"
            });
        }

        var previewStatus = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        var savePng = new Button { Text = "Export texture as PNG…", AutoSize = true, Dock = DockStyle.Bottom, Enabled = false };
        savePng.Click += (_, _) =>
        {
            if (_preview.Image != null && textures.SelectedItems.Count == 1 &&
                textures.SelectedItems[0].Tag is WaWMaterialTexture { Image: not null } texture)
                WaWMaterialExportDialog.ExportTexture(this, _preview.Image, WaWMaterialExporter.TextureFileName(source, texture));
        };
        var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(1000, 550), SplitterDistance = 620 };
        split.Panel1.Controls.Add(textures);
        split.Panel2.Controls.Add(_preview);
        split.Panel2.Controls.Add(savePng);
        split.Panel2.Controls.Add(previewStatus);
        textures.SelectedIndexChanged += (_, _) => SelectTexture();
        AddTab("Textures", source.Textures, split);

        var constants = CreateList("Shader constants", ("Name", 195), ("Name hash", 105), ("X", 150),
            ("Y", 150), ("Z", 150), ("W", 150));
        foreach (var constant in source.Constants.Entries)
            constants.Items.Add(ConstantRow(constant));
        AddTab("Shader constants", source.Constants, editor != null && applied != null && definition == null
            ? ConstantEditor(constants, source, zone, editor, applied) : constants);

        var states = CreateList("Render-state words", ("Slot", 75), ("Storage", 140), ("Word 0", 150), ("Word 1", 150));
        for (int index = 0; index < source.States.Entries.Count; index++)
        {
            var state = source.States.Entries[index];
            states.Items.Add(new ListViewItem([index.ToString(), Pointer(state.Pointer),
                state.Words is { } words ? $"0x{words.Word0:X8}" : "—",
                state.Words is { } bits ? $"0x{bits.Word1:X8}" : "—"]));
        }
        AddTab("Render states", source.States, states);
        if (editor != null)
        {
            var assignments = AssignmentTab(material, zone, editor, applied);
            tabs.TabPages.Add(assignments);
            if (source.Textures.Entries.Count == 0 && source.Constants.Entries.Count == 0)
                tabs.SelectedTab = assignments;
        }

        Controls.Add(tabs);
        Controls.Add(header);
        Shown += (_, _) =>
        {
            if (textures.Items.Count != 0)
            {
                var initial = textures.Items.Cast<ListViewItem>().FirstOrDefault(row =>
                    row.Tag is WaWMaterialTexture { Semantic: 2, Image: not null }) ??
                    textures.Items.Cast<ListViewItem>().FirstOrDefault(row => row.Tag is WaWMaterialTexture { Image: not null }) ??
                    textures.Items[0];
                initial.Selected = true;
                initial.EnsureVisible();
            }
            SelectTexture();
        };
        ThemeManager.ApplyTheme(this);

        void AddTab<T>(string title, WaWMaterialTable<T> table, Control content)
        {
            var tab = new TabPage(title);
            tab.Controls.Add(content);
            tab.Controls.Add(new Label
            {
                Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6),
                Text = $"{table.Entries.Count:N0} of {table.DeclaredCount:N0} entries  •  {Pointer(table.Pointer)}"
            });
            tabs.TabPages.Add(tab);
        }

        void SelectTexture()
        {
            savePng.Enabled = false;
            var old = _preview.Image;
            _preview.Image = null;
            old?.Dispose();
            if (textures.SelectedItems.Count != 1 || textures.SelectedItems[0].Tag is not WaWMaterialTexture texture)
            {
                previewStatus.Text = "No texture selected";
                return;
            }
            if (texture.Image?.DecodeBaseMip(zone) is { } decoded)
            {
                _preview.Image = WaWTextureBitmap.Create(decoded);
                savePng.Enabled = true;
                previewStatus.Text = $"{decoded.Width} × {decoded.Height}  •  {texture.ImageName ?? "Unnamed image"}";
            }
            else
            {
                previewStatus.Text = texture.IsWater ? "Water data" : "Image preview unavailable";
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _replacementPreview.Image?.Dispose();
            _replacementPreview.Image = null;
            var image = _preview.Image;
            _preview.Image = null;
            image?.Dispose();
        }
        base.Dispose(disposing);
    }

    private static string Format(float value) => FormattableString.Invariant($"{value:R}");

    private static string NamedResource(string? name, string fallback) => name is not { Length: > 0 } ? fallback :
        name[0] == ',' ? $"{name[1..]} (reference)" : name;

    private static string Pointer(uint pointer) => pointer switch
    {
        0 => "—",
        uint.MaxValue => "Inline",
        uint.MaxValue - 1 => "Inline alias",
        _ => $"0x{pointer:X8}"
    };

    private static ListView CreateList(string name, params (string Name, int Width)[] columns)
    {
        var list = new ListView
        {
            AccessibleName = name, Dock = DockStyle.Fill, View = View.Details, GridLines = true,
            FullRowSelect = true, MultiSelect = false, HideSelection = false, ShowItemToolTips = true
        };
        foreach (var column in columns)
            list.Columns.Add(column.Name, column.Width);
        return list;
    }
}
