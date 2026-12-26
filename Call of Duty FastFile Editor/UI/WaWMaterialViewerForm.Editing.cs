using System.Globalization;
using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed partial class WaWMaterialViewerForm
{
    private readonly PictureBox _replacementPreview = new()
    {
        Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Replacement texture"
    };

    private sealed record Choice(WaWMaterialDetails Material)
    {
        public override string ToString() => $"{Material.Name}  ·  0x{Material.Offset:X}";
    }

    private TabPage AssignmentTab(WaWMaterialDetails material, byte[] zone, WaWMaterialEditor editor,
        Action<WaWMaterialEdit>? applied)
    {
        var tab = new TabPage();
        var list = CreateList("Material assignments", ("Type", 85), ("Used by", 240),
            ("Slot", 140), ("Zone offset", 95), ("Storage", 110));
        var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(1000, 500), SplitterDistance = 690 };
        split.Panel1.Controls.Add(list);
        var caption = new Label { Dock = DockStyle.Top, Padding = new Padding(6), AutoSize = true };
        split.Panel2.Controls.Add(_replacementPreview);
        split.Panel2.Controls.Add(caption);
        var status = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        var choices = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = 340, DropDownWidth = 520,
            AccessibleName = "Replacement material", Enabled = false
        };
        var replace = new Button { AutoSize = true, Text = "Replace assignment", Enabled = false };
        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(3) };
        bar.Controls.AddRange([new Label { Text = "Replace with", AutoSize = true, Margin = new Padding(3, 7, 6, 3) },
            choices, replace]);
        tab.Controls.Add(split);
        tab.Controls.Add(bar);
        tab.Controls.Add(status);
        choices.SelectedIndexChanged += (_, _) => Preview();
        list.SelectedIndexChanged += (_, _) => SelectLink();
        replace.Click += (_, _) =>
        {
            if (applied == null || choices.SelectedItem is not Choice target ||
                list.SelectedItems.Count != 1 || list.SelectedItems[0].Tag is not WaWMaterialLink link) return;
            if (TryApply(() => WaWMaterialEditor.Reassign(zone, link, target.Material), applied) is not { } result)
                return;
            editor = new WaWMaterialEditor(result.Structure, result.References.AssetRanges);
            Reload();
            status.Text = $"Replaced the assignment at 0x{link.FieldOffset:X} with {target.Material.Name}. Save the FastFile to keep it.";
        };
        Reload();
        return tab;

        void Reload()
        {
            list.Items.Clear();
            foreach (var link in editor.Assignments(material.Offset))
            {
                var asset = editor.Assets[link.AssetIndex];
                list.Items.Add(new ListViewItem([((CoD5AssetTypePS3)asset.TypeId).ToString(),
                    asset.Name ?? $"Asset #{link.AssetIndex + 1}", SlotName(asset, link), $"0x{link.FieldOffset:X}",
                    Pointer(link.Pointer)]) { Tag = link, ToolTipText = editor.ReadOnlyReason(link) ?? "Packed material link" });
            }
            tab.Text = $"Assignments ({list.Items.Count:N0})";
            SelectLink();
        }

        void SelectLink()
        {
            choices.Items.Clear();
            choices.Enabled = false;
            Preview();
            if (list.SelectedItems.Count != 1 || list.SelectedItems[0].Tag is not WaWMaterialLink link)
            {
                status.Text = list.Items.Count == 0 ? "No direct assignments in this zone." :
                    "Select an assignment to see compatible materials loaded earlier in this zone.";
                return;
            }
            if (applied == null)
            {
                status.Text = "Open the Materials tab in a verified zone to edit assignments.";
                return;
            }
            if (editor.ReadOnlyReason(link) is { } reason)
            {
                status.Text = $"Read-only  ·  {reason}";
                return;
            }
            choices.Items.AddRange(editor.Replacements(link).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(m => new Choice(m)).ToArray());
            choices.Enabled = choices.Items.Count > 0;
            status.Text = choices.Enabled
                ? "Choose a replacement with the same TechSet and texture slots. Only the selected pointer will change."
                : "No earlier local material matches this TechSet and texture layout.";
        }

        void Preview()
        {
            var old = _replacementPreview.Image;
            _replacementPreview.Image = null;
            old?.Dispose();
            replace.Enabled = choices.SelectedItem is Choice;
            caption.Text = "Replacement preview";
            if (choices.SelectedItem is not Choice choice) return;
            var image = choice.Material.Textures.Entries.OrderByDescending(t => t.Semantic == 2)
                .FirstOrDefault(t => t.Image != null).Image;
            if (image?.DecodeBaseMip(zone) is { } decoded)
            {
                _replacementPreview.Image = WaWTextureBitmap.Create(decoded);
                caption.Text = $"{decoded.Width} × {decoded.Height}  ·  {image.Name}";
            }
            else caption.Text = "No local texture preview";
        }
    }

    private static string SlotName(WaWAssetRange asset, WaWMaterialLink link)
    {
        if (asset.Model is { MaterialTableOffset: >= 0 } model)
        {
            int offset = link.FieldOffset - model.MaterialTableOffset;
            if (offset >= 0 && offset < model.Materials.Count * 4)
                return $"Surface {offset / 4}";
        }
        if (asset.Effect != null)
            foreach (var emitter in asset.Effect.Elements)
                foreach (var reference in emitter.References)
                    if (reference.Offset == link.FieldOffset)
                        return $"Emitter {emitter.Index} · {reference.Slot}";
        if (asset.WeaponPreview != null)
            foreach (var reference in asset.WeaponPreview.Links())
                if (reference.HeaderOffset == link.FieldOffset - asset.StartOffset)
                    return reference.Slot;
        return $"+0x{link.FieldOffset - asset.StartOffset:X}";
    }

    private static ListViewItem ConstantRow(WaWMaterialConstant c) =>
        new([c.Name, $"0x{c.NameHash:X8}", Format(c.Value.X), Format(c.Value.Y), Format(c.Value.Z), Format(c.Value.W)])
        { Tag = c, ToolTipText = $"Zone offset 0x{c.ValueOffset:X}" };

    private Control ConstantEditor(ListView list, WaWMaterialDetails material, byte[] zone,
        WaWMaterialEditor editor, Action<WaWMaterialEdit> applied)
    {
        var panel = new Panel { Dock = DockStyle.Fill };
        var status = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6),
            Text = "Select a constant to edit its four components for all uses of this material." };
        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(3) };
        var fields = "XYZW".Select(c => new TextBox { Width = 105, AccessibleName = c.ToString(), Enabled = false }).ToArray();
        foreach (var field in fields)
        {
            bar.Controls.Add(new Label { Text = field.AccessibleName, AutoSize = true, Margin = new Padding(6, 7, 2, 3) });
            bar.Controls.Add(field);
        }
        var apply = new Button { AutoSize = true, Text = "Apply values", Enabled = false };
        bar.Controls.Add(apply);
        panel.Controls.Add(list);
        panel.Controls.Add(bar);
        panel.Controls.Add(status);
        list.SelectedIndexChanged += (_, _) =>
        {
            apply.Enabled = false;
            foreach (var field in fields) field.Enabled = false;
            if (list.SelectedItems.Count != 1 || list.SelectedItems[0].Tag is not WaWMaterialConstant c)
            {
                foreach (var field in fields) field.Clear();
                status.Text = "Select a constant to edit its four components for all uses of this material.";
                return;
            }
            apply.Enabled = editor.CanEdit(material, c);
            status.Text = apply.Enabled ? $"Changes to {c.Name} affect all uses of this material." :
                "Read-only  ·  This constant is shared with another material or has no local definition.";
            for (int i = 0; i < fields.Length; i++)
            {
                fields[i].Text = Format(c.Value[i]);
                fields[i].Enabled = apply.Enabled;
            }
        };
        apply.Click += (_, _) =>
        {
            if (list.SelectedItems.Count != 1 || list.SelectedItems[0].Tag is not WaWMaterialConstant c) return;
            Vector4 value = default;
            for (int i = 0; i < fields.Length; i++)
            {
                if (!float.TryParse(fields[i].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) || !float.IsFinite(v))
                {
                    status.Text = $"Enter a finite number for {fields[i].AccessibleName}. Use a decimal point.";
                    fields[i].Focus();
                    return;
                }
                value[i] = v;
            }
            if (value == c.Value) return;
            int index = list.SelectedIndices[0];
            if (TryApply(() => WaWMaterialEditor.SetConstant(zone, material, c, value), applied) is not { } result) return;
            editor = new WaWMaterialEditor(result.Structure, result.References.AssetRanges);
            material = editor.Assets.SelectMany(a => a.MaterialDetails ?? []).Single(m => m.Offset == material.Offset);
            list.Items[index] = ConstantRow(material.Constants.Entries[index]);
            list.Items[index].Selected = true;
            status.Text = $"Updated {c.Name}. Save the FastFile to keep this change.";
        };
        return panel;
    }

    private Control SamplerEditor(Control split, ListView textures, WaWMaterialDetails material,
        byte[] zone, WaWMaterialEditor editor, Action<WaWMaterialEdit> applied)
    {
        var panel = new Panel { Dock = DockStyle.Fill };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(4) };
        var filter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Texture filter",
            DataSource = Enum.GetValues<WaWTextureFilter>(), Width = 126 };
        var mip = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Mip filter",
            DataSource = Enum.GetValues<WaWMipFilter>(), Width = 100 };
        var u = new CheckBox { AutoSize = true, Text = "Clamp U" };
        var v = new CheckBox { AutoSize = true, Text = "Clamp V" };
        var w = new CheckBox { AutoSize = true, Text = "Clamp W" };
        var apply = new Button { AutoSize = true, Text = "Apply sampling", Enabled = false };
        var status = new Label { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6) };
        bar.Controls.AddRange([new Label { AutoSize = true, Text = "Filter", Anchor = AnchorStyles.Left }, filter,
            new Label { AutoSize = true, Text = "Mip filter", Anchor = AnchorStyles.Left }, mip, u, v, w, apply]);
        panel.Controls.AddRange([split, bar, status]);
        WaWMaterialTexture? selected = null;
        WaWSamplerState Read() => WaWSamplerState.Create((WaWTextureFilter)filter.SelectedItem!,
            (WaWMipFilter)mip.SelectedItem!, u.Checked, v.Checked, w.Checked);
        void Changed(object? sender, EventArgs args) => apply.Enabled = selected is { } t &&
            filter.SelectedItem != null && mip.SelectedItem != null && Read() != t.Sampling;
        filter.SelectedIndexChanged += Changed;
        mip.SelectedIndexChanged += Changed;
        u.CheckedChanged += Changed;
        v.CheckedChanged += Changed;
        w.CheckedChanged += Changed;
        textures.SelectedIndexChanged += (_, _) =>
        {
            selected = null;
            bar.Enabled = apply.Enabled = false;
            status.Text = "Select a texture binding.";
            if (textures.SelectedItems.Count != 1 || textures.SelectedItems[0].Tag is not WaWMaterialTexture texture) return;
            var state = texture.Sampling;
            filter.SelectedItem = state.Filter;
            mip.SelectedItem = state.MipFilter;
            u.Checked = state.ClampU;
            v.Checked = state.ClampV;
            w.Checked = state.ClampW;
            if (!editor.CanEditSampler(material, texture))
            {
                status.Text = "Read-only binding. Only private texture tables with known filters can be edited.";
                return;
            }
            selected = texture;
            bar.Enabled = true;
            status.Text = "Unchecked axes wrap. Sampling affects in-game rendering. The preview shows the source image.";
        };
        apply.Click += (_, _) =>
        {
            if (selected is not { } texture) return;
            var row = textures.SelectedItems[0];
            if (TryApply(() => WaWMaterialEditor.SetSampler(zone, material, texture, Read()), applied) is not { } result)
                return;
            editor = new WaWMaterialEditor(result.Structure, result.References.AssetRanges);
            material = editor.Assets.SelectMany(a => a.MaterialDetails ?? []).Single(m => m.Offset == material.Offset);
            var updated = material.Textures.Entries[row.Index];
            row.Tag = updated;
            selected = updated;
            row.SubItems[3].Text = Sampling(updated.Sampling);
            apply.Enabled = false;
            status.Text = "Sampling updated. Use File > Save to keep the changes.";
        };
        return panel;
    }

    private WaWMaterialEdit? TryApply(Func<WaWMaterialEdit> edit, Action<WaWMaterialEdit> applied)
    {
        try
        {
            var result = edit();
            applied(result);
            return result;
        }
        catch (InvalidDataException ex)
        {
            MessageBox.Show(this, ex.Message, "Material edit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
    }
}
