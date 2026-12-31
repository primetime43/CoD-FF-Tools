using Call_of_Duty_FastFile_Editor.Services;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWImpactEffectsViewerForm : Form
{
    public WaWImpactEffectsViewerForm(WaWAssetRange asset, WaWImpactEffects table,
        IReadOnlyList<WaWAssetRange> assets, WaWSoundPreviewSource soundPreview,
        Action<WaWMaterialDetails, IWin32Window> openMaterial, FastFileLib.Iw4.ImpactTable? iw4 = null)
    {
        string name = asset.Name switch
        {
            "" => "Unnamed impact table",
            null when table.NamePointer == 0 => "No name pointer",
            null => "Unresolved name",
            _ => asset.Name.TrimStart(',')
        };
        Text = $"Impact Effects – {name}";
        Size = new Size(925, 630);
        MinimumSize = new Size(635, 390);
        StartPosition = FormStartPosition.CenterParent;

        var definitions = assets.Where(range => range.Effect != null)
            .ToDictionary(range => range.StartOffset);
        var rows = new ComboBox
        {
            AccessibleName = "Impact row", DropDownStyle = ComboBoxStyle.DropDownList, Width = 180
        };
        var showEmpty = new CheckBox { Text = "Show empty slots", AutoSize = true, Checked = true };
        var open = new Button { Text = "Open Effect", AutoSize = true, Enabled = false };
        var summary = new Label { AutoSize = true, Margin = new Padding(10, 7, 4, 0) };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(5) };
        bar.Controls.AddRange([rows, showEmpty, open, summary]);
        var slots = new ListView
        {
            AccessibleName = "Surface and flesh effect slots", Dock = DockStyle.Fill, View = View.Details,
            GridLines = true, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowItemToolTips = true
        };
        slots.Columns.Add("Surface / flesh slot", 155);
        slots.Columns.Add("Effect", 270);
        slots.Columns.Add("Storage", 130);
        slots.Columns.Add("Pointer", 100);
        slots.Columns.Add("Slot offset", 100);
        slots.Columns.Add("Effect offset", 100);
        string storageInfo = table.NamePointer switch
        {
            0 => "No name pointer",
            uint.MaxValue => "Inline name",
            _ when asset.Name == null => $"Unresolved name pointer 0x{table.NamePointer:X8}",
            _ => $"Shared name at pointer 0x{table.NamePointer:X8}"
        };
        if (asset.Name == "") storageInfo += " (empty string)";
        Controls.Add(slots);
        Controls.Add(new Label
        {
            Dock = DockStyle.Bottom, Height = 27, Padding = new Padding(7, 5, 0, 0),
            Text = $"{storageInfo}  •  Table at 0x{asset.StartOffset:X}"
        });
        Controls.Add(bar);

        rows.Items.AddRange(table.Rows.Select(row => $"Impact row {row.Index}").ToArray());
        rows.SelectedIndexChanged += (_, _) => PopulateSlots();
        showEmpty.CheckedChanged += (_, _) => PopulateSlots();
        slots.SelectedIndexChanged += (_, _) => open.Enabled = SelectedIw4Effect() != null || TryGetDefinition(out _);
        slots.ItemActivate += (_, _) => OpenDefinition();
        open.Click += (_, _) => OpenDefinition();
        if (rows.Items.Count > 0)
            rows.SelectedIndex = 0;
        else
        {
            rows.Enabled = showEmpty.Enabled = false;
            PopulateSlots();
        }
        ThemeManager.ApplyTheme(this);

        void PopulateSlots()
        {
            slots.BeginUpdate();
            try
            {
                slots.Items.Clear();
                open.Enabled = false;
                if (rows.SelectedIndex < 0)
                {
                    summary.Text = asset.Name?.StartsWith(',') == true ? $"Reference to {name}" : "No inline impact rows";
                    return;
                }

                var row = table.Rows[rows.SelectedIndex];
                int used = row.Slots.Count(slot => slot.Pointer != 0);
                summary.Text = $"{used} of {row.Slots.Count} slots used";
                for (int index = 0; index < row.Slots.Count; index++)
                {
                    var slot = row.Slots[index];
                    if (slot.Pointer == 0 && !showEmpty.Checked)
                        continue;

                    string storage = slot.EffectName?.StartsWith(',') == true ? "Named reference" : slot.Pointer switch
                    {
                        0 => "Empty",
                        uint.MaxValue => "Inline",
                        uint.MaxValue - 1 => "Inline alias",
                        _ when slot.EffectOffset.HasValue => "Packed reference",
                        _ => "Unresolved pointer"
                    };
                    var item = new ListViewItem([soundPreview.IsIw4 ? $"Slot {index}" : WaWImpactEffects.SlotLabel(index),
                        slot.EffectName?.TrimStart(',') ?? "—", storage,
                        slot.Pointer == 0 ? "—" : $"0x{slot.Pointer:X8}", $"0x{slot.Offset:X}",
                        slot.EffectOffset is int offset ? $"0x{offset:X}" : "—"])
                    {
                        Tag = slot,
                        ToolTipText = $"Slot {index} in impact row {row.Index}"
                    };
                    slots.Items.Add(item);
                }
            }
            finally
            {
                slots.EndUpdate();
            }
        }

        bool TryGetDefinition(out WaWAssetRange definition)
        {
            definition = default;
            return slots.SelectedItems.Count == 1 &&
                slots.SelectedItems[0].Tag is WaWImpactEffectSlot { EffectOffset: int offset } &&
                definitions.TryGetValue(offset, out definition);
        }

        FastFileLib.Iw4.FxEffectDef? SelectedIw4Effect()
        {
            if (iw4 == null || slots.SelectedItems.Count != 1 ||
                slots.SelectedItems[0].Tag is not WaWImpactEffectSlot slot) return null;
            int index = (slot.Offset - iw4.TableOffset) / 4;
            return (uint)index < iw4.Slots.Count ? iw4.Slots[index].Result : null;
        }

        void OpenDefinition()
        {
            if (SelectedIw4Effect() is { } effect)
            {
                using var viewer = new Iw4AssetInspector(effect);
                viewer.ShowDialog(this);
            }
            else if (TryGetDefinition(out var definition))
            {
                using var viewer = new WaWEffectViewerForm(definition, assets, soundPreview, openMaterial: openMaterial);
                viewer.ShowDialog(this);
            }
        }
    }
}
