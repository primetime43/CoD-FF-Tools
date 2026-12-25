using Call_of_Duty_FastFile_Editor.Services;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWSoundDriverView : UserControl
{
    public WaWSoundDriverView(WaWSoundDriverGlobals settings)
    {
        Dock = DockStyle.Fill;
        var group = new ComboBox
        {
            AccessibleName = "Sound driver table", Width = 180, DropDownStyle = ComboBoxStyle.DropDownList
        };
        group.Items.AddRange(["Reverb presets", "Mixer buses", "Volume curves", "Speaker maps", "Master effects"]);
        var unnamed = new CheckBox { Text = "Show unnamed slots", AutoSize = true, Margin = new Padding(8, 6, 8, 0) };
        var summary = new Label { AutoSize = true, Margin = new Padding(6, 7, 0, 0) };
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        toolbar.Controls.AddRange([group, unnamed, summary]);

        var split = new SplitContainer { Dock = DockStyle.Fill, Width = 840, SplitterDistance = 340 };
        var slots = List("Sound driver slots", ("Slot", 54), ("Name", 176), ("Zone offset", 92));
        var details = List("Setting values", ("Property", 200), ("Value", 300));
        split.Panel1.Controls.Add(slots);
        split.Panel2.Controls.Add(details);
        Controls.Add(split);
        Controls.Add(toolbar);
        group.SelectedIndexChanged += (_, _) => Populate();
        unnamed.CheckedChanged += (_, _) => Populate();
        slots.SelectedIndexChanged += (_, _) =>
        {
            details.Items.Clear();
            if (slots.SelectedItems.Count == 1 && slots.SelectedItems[0].Tag is WaWSoundSetting row)
                ShowValues(details, row);
        };
        group.SelectedIndex = 0;

        void Populate()
        {
            IReadOnlyList<WaWSoundSetting> rows = group.SelectedIndex switch
            {
                0 => settings.ReverbPatches,
                1 => settings.Buses,
                2 => settings.Curves,
                3 => settings.SpeakerMaps,
                _ => settings.MasterEffects
            };
            details.Items.Clear();
            slots.BeginUpdate();
            slots.Items.Clear();
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (!unnamed.Checked && row.Name.Length == 0) continue;
                slots.Items.Add(new ListViewItem([i.ToString(), row.Name.Length == 0 ? "Unnamed" : row.Name,
                    $"0x{row.Offset:X}"]) { Tag = row });
            }
            slots.EndUpdate();
            summary.Text = $"{rows.Count(r => r.Name.Length > 0)} named  •  {rows.Count} slots";
            if (slots.Items.Count > 0) slots.Items[0].Selected = true;
        }
    }

    private static ListView List(string label, params (string Name, int Width)[] columns)
    {
        var list = new ListView
        {
            AccessibleName = label, Dock = DockStyle.Fill, View = View.Details,
            FullRowSelect = true, MultiSelect = false, GridLines = true, HideSelection = false
        };
        foreach (var (name, width) in columns) list.Columns.Add(name, width);
        return list;
    }

    private static void ShowValues(ListView list, WaWSoundSetting row)
    {
        void Add(string key, object value) => list.Items.Add(new ListViewItem([key, value.ToString() ?? ""]));
        static string Flag(int value) => value switch { 0 => "No", 1 => "Yes", _ => value.ToString() };

        switch (row)
        {
            case WaWReverbPatch r:
                Add("Room", r.Room);
                Add("Room HF", r.RoomHF);
                Add("Room rolloff", r.RoomRolloff);
                Add("Decay time (s)", r.DecayTime);
                Add("Decay HF ratio", r.DecayHFRatio);
                Add("Reflections", r.Reflections);
                Add("Reflections delay (s)", r.ReflectionsDelay);
                Add("Reverb", r.Reverb);
                Add("Reverb delay (s)", r.ReverbDelay);
                Add("Diffusion", r.Diffusion);
                Add("Density", r.Density);
                Add("HF reference (Hz)", r.HFReference);
                break;
            case WaWSoundBus b:
                Add("Volume modifier", b.VolumeModifier);
                Add("Max voices", b.MaxVoices);
                Add("Restricted", Flag(b.Restricted));
                Add("Pausable", Flag(b.Pausable));
                Add("Stop on death", Flag(b.StopOnDeath));
                Add("Music", Flag(b.IsMusic));
                Add("Category ID", b.Category);
                Add("Voice limit type ID", b.VoiceLimitType);
                break;
            case WaWSoundCurve c:
                Add("Point count", c.Points.Count);
                for (int i = 0; i < c.Points.Count; i++)
                    Add($"Point {i}", $"X = {c.Points[i].X}     Y = {c.Points[i].Y}");
                break;
            case WaWSpeakerMapSet s:
                for (int i = 0; i < s.Maps.Count; i++)
                {
                    var map = s.Maps[i];
                    Add($"Route {i}", $"{map.Inputs} inputs → {map.Outputs} outputs");
                    for (int input = 0; input < map.Inputs && map.Outputs > 0; input++)
                        Add($"    Input {input} gains", string.Join("  ", map.Gains.Skip(input * map.Outputs).Take(map.Outputs)));
                }
                break;
            case WaWMasterEffect m:
                Add("Master ring modulation", m.MasterRingMod);
                Add("Reverb ring modulation", m.ReverbRingMod);
                Add("Low-pass ratio", m.LowPassRatio);
                Add("Low-pass gain (dB)", m.LowPassDb);
                Add("High-pass ratio", m.HighPassRatio);
                Add("High-pass gain (dB)", m.HighPassDb);
                break;
        }
        list.Columns[1].Width = -1;
        list.Columns[1].Width = Math.Max(150, list.Columns[1].Width);
    }

    public static Form CreateDialog(WaWAssetRange asset, WaWSoundDriverGlobals settings)
    {
        var form = new Form
        {
            Text = $"Sound Driver Globals – {asset.Name ?? $"0x{asset.StartOffset:X}"}",
            StartPosition = FormStartPosition.CenterParent, Size = new Size(900, 600), MinimumSize = new Size(650, 350)
        };
        form.Controls.Add(new WaWSoundDriverView(settings));
        ThemeManager.ApplyTheme(form);
        return form;
    }
}
