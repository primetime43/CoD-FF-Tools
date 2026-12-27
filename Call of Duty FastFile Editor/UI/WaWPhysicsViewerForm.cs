using System.Globalization;
using System.Text;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWPhysicsViewerForm : Form
{
    public WaWPhysicsViewerForm(WaWPhysicsAsset asset, byte[] zone,
        Func<WaWPhysicsPreset, WaWPhysicsPreset, WaWPhysicsPreset>? apply = null,
        Action<WaWValueEdit>? applied = null)
    {
        string type = asset is WaWPhysicsPreset ? "Physics Preset" : "Physics Constraints";
        Text = $"{type} – {asset.Name.Value?.TrimStart(',') ?? "Unnamed"}";
        Size = new Size(870, 570);
        MinimumSize = new Size(550, 380);
        StartPosition = FormStartPosition.CenterParent;

        var details = CreateList("Properties", ("Property", 230), ("Value", 300));
        string summary = $"Zone offset 0x{asset.Offset:X}";
        if (asset.Name.Value is { Length: > 1 } name && name[0] == ',')
        {
            AddProperty(details, "Reference target", name[1..]);
            Controls.Add(details);
        }
        else if (asset is WaWPhysicsPreset preset)
        {
            ShowPreset(details, preset);
            Controls.Add(details);
            if (apply != null && WaWValueEditor.CanEdit(preset))
            {
                var edit = new Button { Text = "Edit preset…", AutoSize = true };
                var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
                footer.Controls.Add(edit);
                Controls.Add(footer);
                edit.Click += (_, _) =>
                {
                    using var dialog = new WaWValueEditDialog(Text, "Changes affect every object using this preset.",
                    [
                        ("Mass", preset.Mass), ("Bounce", preset.Bounce), ("Friction", preset.Friction),
                        ("Bullet force scale", preset.BulletForceScale), ("Explosive force scale", preset.ExplosiveForceScale),
                        ("Piece spread (0–1)", preset.PiecesSpreadFraction), ("Piece upward velocity", preset.PiecesUpwardVelocity),
                        ("Gravity scale", preset.GravityScale)
                    ], v => preset = apply(preset, preset with
                    {
                        Mass = v[0], Bounce = v[1], Friction = v[2], BulletForceScale = v[3], ExplosiveForceScale = v[4],
                        PiecesSpreadFraction = v[5], PiecesUpwardVelocity = v[6], GravityScale = v[7]
                    }));
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    details.Items.Clear();
                    ShowPreset(details, preset);
                };
            }
        }
        else if (asset is WaWPhysicsConstraints constraints)
        {
            summary = $"{constraints.DeclaredCount:N0} active constraints  •  {constraints.Slots.Count:N0} stored slots  •  {summary}";
            Controls.Add(CreateConstraintsView(details, constraints, zone, applied));
        }
        Controls.Add(new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), Text = summary });
        ThemeManager.ApplyTheme(this);
    }

    private static void ShowPreset(ListView details, WaWPhysicsPreset preset)
    {
        AddProperty(details, "Type", preset.Type);
        AddProperty(details, "Mass", preset.Mass);
        AddProperty(details, "Bounce", preset.Bounce);
        AddProperty(details, "Friction", preset.Friction);
        AddProperty(details, "Bullet force scale", preset.BulletForceScale);
        AddProperty(details, "Explosive force scale", preset.ExplosiveForceScale);
        AddProperty(details, "Sound alias prefix", TextValue(preset.SoundAliasPrefix));
        AddProperty(details, "Piece spread fraction", preset.PiecesSpreadFraction);
        AddProperty(details, "Piece upward velocity", preset.PiecesUpwardVelocity);
        AddProperty(details, "Word +0x28", $"0x{preset.FlagsWord:X8}");
        AddProperty(details, "Gravity scale", preset.GravityScale);
    }

    private SplitContainer CreateConstraintsView(ListView details, WaWPhysicsConstraints definition, byte[] zone,
        Action<WaWValueEdit>? applied)
    {
        WaWZoneAssetList.TryReadScriptStrings(zone, false, out _, out _, out var tags);
        int activeCount = (int)Math.Min(definition.DeclaredCount, (uint)definition.Slots.Count);
        var slots = CreateList("Constraint slots", ("Slot", 65), ("Tag", 155), ("Type", 65),
            ("First endpoint", 180), ("Second endpoint", 180), ("Zone offset", 100));
        var unused = new CheckBox
        {
            Text = "Show unused slots", Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 4, 0, 4),
            Visible = activeCount < definition.Slots.Count
        };
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            Size = new Size(820, 490), SplitterDistance = 205
        };
        split.Panel1.Controls.Add(slots);
        var edit = new Button { Text = "Edit constraint…", AutoSize = true, Enabled = false,
            Visible = applied != null && WaWValueEditor.CanEditConstraints(definition) };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        bar.Controls.AddRange([edit, unused]);
        split.Panel1.Controls.Add(bar);
        edit.Click += (_, _) =>
        {
            if (applied == null || slots.SelectedIndices.Count != 1) return;
            int index = slots.SelectedIndices[0];
            var s = definition.Slots[index];
            using var dialog = new WaWValueEditDialog($"Constraint {index + 1} – {definition.Name.Value}",
                "Uses the stored game units. Changes affect every object using this constraint.",
                [("Distance", s.Distance), ("Damping", s.Damping), ("Power", s.Power),
                 ("Spin scale", s.SpinScale), ("Minimum angle", s.MinimumAngle), ("Maximum angle", s.MaximumAngle)],
                v =>
                {
                    var result = WaWValueEditor.SetConstraint(zone, definition, index, v[0], v[1], v[2], v[3], v[4], v[5]);
                    applied(result);
                    definition = result.References.AssetRanges.SelectMany(a => a.PhysicsAssets ?? [])
                        .OfType<WaWPhysicsConstraints>().First(c => c.Offset == definition.Offset);
                });
            if (dialog.ShowDialog(this) == DialogResult.OK) SelectSlot();
        };
        split.Panel2.Controls.Add(details);
        slots.SelectedIndexChanged += (_, _) => SelectSlot();
        unused.CheckedChanged += (_, _) => PopulateSlots();
        Shown += (_, _) =>
        {
            if (slots.Items.Count > 0 && slots.SelectedItems.Count == 0)
                slots.Items[0].Selected = true;
            SelectSlot();
        };
        PopulateSlots();
        return split;

        void PopulateSlots()
        {
            int selected = slots.SelectedIndices.Count == 1 ? slots.SelectedIndices[0] : 0;
            int count = unused.Checked ? definition.Slots.Count : activeCount;
            slots.BeginUpdate();
            slots.Items.Clear();
            for (int i = 0; i < count; i++)
            {
                var slot = definition.Slots[i];
                var row = new ListViewItem([(i + 1).ToString(), Tag(slot.TagId), slot.Type.ToString(),
                    Endpoint(slot.First), Endpoint(slot.Second), $"0x{slot.Offset:X}"]);
                if (i >= activeCount)
                {
                    row.ForeColor = SystemColors.GrayText;
                    row.ToolTipText = "Unused slot";
                }
                slots.Items.Add(row);
            }
            if (count > 0 && slots.IsHandleCreated)
                slots.Items[Math.Min(selected, count - 1)].Selected = true;
            slots.EndUpdate();
            SelectSlot();
        }

        void SelectSlot()
        {
            edit.Enabled = slots.SelectedIndices.Count == 1 && slots.SelectedIndices[0] < activeCount;
            details.Items.Clear();
            if (slots.SelectedIndices.Count != 1)
                return;

            int index = slots.SelectedIndices[0];
            var slot = definition.Slots[index];
            AddProperty(details, "Slot status", index < activeCount ? "Active" : "Unused");
            AddProperty(details, "Distance", slot.Distance);
            AddProperty(details, "Damping", slot.Damping);
            AddProperty(details, "Power", slot.Power);
            AddProperty(details, "Spin scale", slot.SpinScale);
            AddProperty(details, "Minimum angle", slot.MinimumAngle);
            AddProperty(details, "Maximum angle", slot.MaximumAngle);
            AddProperty(details, "Constraint tag", Tag(slot.TagId));
            AddProperty(details, "Constraint type", slot.Type);
            AddProperty(details, "First endpoint type", slot.First.Type);
            AddProperty(details, "First endpoint tag", Tag(slot.First.TagId));
            AddProperty(details, "First endpoint name", TextValue(slot.First.Name));
            AddProperty(details, "Second endpoint type", slot.Second.Type);
            AddProperty(details, "Second endpoint tag", Tag(slot.Second.TagId));
            AddProperty(details, "Second endpoint name", TextValue(slot.Second.Name));
            AddProperty(details, "Minimum health", slot.MinimumHealth);
            AddProperty(details, "Maximum health", slot.MaximumHealth);
            AddProperty(details, "Material", slot.Material.Name ?? Pointer(slot.Material.Pointer));
        }

        string Endpoint(WaWPhysicsEndpoint endpoint) => endpoint.Name.Value is { Length: > 0 } name ? name : Tag(endpoint.TagId);

        string Tag(ushort id) => id < tags.Length && tags[id] is { Offset: int offset, Length: > 0 } text
            ? $"{Encoding.Latin1.GetString(zone, offset, text.Length)} ({id})"
            : id.ToString();
    }

    private static string TextValue(WaWPhysicsText text) => text.Value ?? Pointer(text.Pointer);
    private static string Pointer(uint pointer) => pointer switch
    {
        0 => "—",
        uint.MaxValue => "Inline",
        uint.MaxValue - 1 => "Inline alias",
        _ => $"0x{pointer:X8}"
    };

    private static void AddProperty(ListView grid, string label, object value)
    {
        string text = value is float number ? number.ToString("R", CultureInfo.InvariantCulture) : value.ToString() ?? "";
        grid.Items.Add(new ListViewItem([label, text]));
    }

    private static ListView CreateList(string name, params (string Name, int Width)[] columns)
    {
        var list = new ListView
        {
            AccessibleName = name, Dock = DockStyle.Fill, View = View.Details, GridLines = true, FullRowSelect = true,
            HideSelection = false, MultiSelect = false, ShowItemToolTips = true
        };
        foreach (var column in columns)
            list.Columns.Add(column.Name, column.Width);
        return list;
    }
}
