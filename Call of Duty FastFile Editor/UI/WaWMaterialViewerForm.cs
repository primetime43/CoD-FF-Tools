using FastFileLib;
using System.Numerics;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed partial class WaWMaterialViewerForm : Form
{
    public WaWMaterialViewerForm(WaWMaterialDetails material, WaWMaterialDetails? definition, byte[] zone,
        Action<WaWMaterialDetails, IWin32Window> openTechSet, WaWMaterialEditor? editor = null,
        Action<WaWMaterialEdit>? applied = null, Action<WaWImageReplacement>? replaceImage = null, WaWPcTextureSet? external = null,
        Action<int, WaWMaterialConstant, Vector4>? applyFixed = null,
        Action<int, WaWSamplerState>? applySampler = null, Action<int, int, int>? applySettings = null,
        Action<WaWFixedMaterialAssignment>? applyAssignment = null)
    {
        var source = definition ?? material;
        if (definition == null && applied is { } onApplied)
            applied = edit =>
            {
                material = source = edit.References.AssetRanges.SelectMany(a => a.MaterialDetails ?? [])
                    .Single(m => m.Offset == material.Offset);
                onApplied(edit);
            };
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
        var export = new Button { Text = "Export material…", AutoSize = true };
        export.Click += async (_, _) => await WaWMaterialExportDialog.ExportAsync(this, zone, [material], external: external);
        var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(5), WrapContents = true };
        if (material.NativePlatform == Platform.Xbox360)
        {
            summary.Text = $"Xbox 360  •  Named reference to {name}  •  Zone offset 0x{material.Offset:X}";
            export.Text = "Export reference…";
            header.Controls.AddRange([export, summary]);
            var note = new Label
            {
                Dock = DockStyle.Top, Padding = new Padding(8), AutoSize = true,
                Text = editor == null ? "Assignment details are unavailable in this view." :
                    "This file stores reference names only. Shader settings and textures require the external material definition."
            };
            if (editor != null && applyAssignment != null &&
                editor.Assignments(material.Offset).Any(link => editor.Replacements(link).Any()))
            {
                var referenceTabs = new TabControl { Dock = DockStyle.Fill };
                referenceTabs.TabPages.Add(AssignmentTab(material, zone, editor, null, applyAssignment));
                Controls.Add(referenceTabs);
            }
            else if (editor != null)
            {
                var assignments = AssignmentList();
                PopulateAssignments(assignments, material, editor);
                Controls.Add(assignments);
            }
            Controls.Add(note);
            Controls.Add(header);
            return;
        }
        var technique = new Button { Text = "Open TechSet", AutoSize = true, Enabled = source.TechniqueSet != null };
        technique.Click += (_, _) => openTechSet(source, this);
        header.Controls.AddRange([technique, export, summary]);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var textures = CreateList("Texture bindings", ("Slot", 45), ("Role", 110), ("Image", 195),
            ("Sampling", 265), ("Name hash", 100), ("Resource", 100));
        for (int index = 0; index < source.Textures.Entries.Count; index++)
        {
            var texture = source.Textures.Entries[index];
            string image = NamedResource(texture.ImageName ?? texture.Image?.Name, texture.IsWater ? "Water data" : "—");
            textures.Items.Add(new ListViewItem([index.ToString(), texture.Role, image,
                Sampling(texture.Sampling), $"0x{texture.NameHash:X8}", Pointer(texture.ResourcePointer)])
            {
                Tag = texture,
                ToolTipText = $"Semantic {texture.Semantic}  •  Name bytes 0x{texture.NameStart:X2} / 0x{texture.NameEnd:X2}" +
                    $"  •  Mature-content byte 0x{texture.MatureContent:X2}"
            });
        }

        var preview = new WaWImagePreview(zone, definition == null ? replaceImage : null);
        var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(1000, 550), SplitterDistance = 620 };
        split.Panel1.Controls.Add(textures);
        split.Panel2.Controls.Add(preview);
        textures.SelectedIndexChanged += (_, _) => SelectTexture();
        Control texturePanel = split;
        if (definition == null && applySampler != null)
            texturePanel = SamplerEditor(split, textures, t => WaWFixedRenderingEdit.CanEditSampler(source, t),
                (index, _, value) => { applySampler(index, value); return source.Textures.Entries[index]; }, true);
        else if (definition == null && editor != null && applied != null)
        {
            var current = editor;
            texturePanel = SamplerEditor(split, textures, t => current.CanEditSampler(source, t), (index, texture, value) =>
            {
                var result = TryApply(() => WaWMaterialEditor.SetSampler(zone, source, texture, value), applied);
                if (result == null) return null;
                current = new WaWMaterialEditor(result.Structure, result.References.AssetRanges);
                return source.Textures.Entries[index];
            });
        }
        AddTab("Textures", source.Textures, texturePanel);

        var constants = CreateList("Shader constants", ("Name", 195), ("Name hash", 105), ("X", 150),
            ("Y", 150), ("Z", 150), ("W", 150));
        foreach (var constant in source.Constants.Entries)
            constants.Items.Add(ConstantRow(constant));
        Control constantPanel = constants;
        if (definition == null && applyFixed != null)
            constantPanel = ConstantEditor(constants, c => WaWMaterialConstant.IsFinite(c.Value), applyFixed);
        else if (definition == null && editor != null && applied != null)
        {
            var current = editor;
            constantPanel = ConstantEditor(constants, c => current.CanEdit(source, c), (_, c, value) =>
            {
                var result = WaWMaterialEditor.SetConstant(zone, source, c, value);
                applied(result);
                current = new WaWMaterialEditor(result.Structure, result.References.AssetRanges);
            });
        }
        AddTab("Shader constants", source.Constants, constantPanel);

        AddTab("Render states", source.States, RenderStates(source, zone, editor != null && definition == null ? applied : null, definition == null ? applySettings : null));
        if (editor != null)
        {
            var assignments = AssignmentTab(material, zone, editor, applied, applyAssignment);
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
                    row.Tag is WaWMaterialTexture { Image.HasPixels: true } t &&
                    (t.NativePlatform == Platform.PS3 ? t.Semantic == 2 : t.NameHash == 0xA0AB1041)) ??
                    textures.Items.Cast<ListViewItem>().FirstOrDefault(row => row.Tag is WaWMaterialTexture { Image.HasPixels: true }) ??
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
            if (textures.SelectedItems.Count == 1 && textures.SelectedItems[0].Tag is WaWMaterialTexture texture)
                preview.ShowImage(texture.Image, texture.IsWater ? "Water data" : "Image data unavailable");
            else
                preview.ShowImage(null, "No texture selected");
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _replacementPreview.Image?.Dispose();
            _replacementPreview.Image = null;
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
