using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWEffectDetails : TabControl
{
    private readonly ListView _settings = Table("Emitter settings", ("Section", 120), ("Field", 180),
        ("Value / base", 300), ("Variation", 220));
    private readonly ListView _velocity = Table("Velocity samples", ("Sample", 65), ("Frame", 60),
        ("Velocity", 210), ("Variation", 210), ("Displacement", 210), ("Variation", 210));
    private readonly ListView _appearance = Table("Appearance samples", ("Sample", 65), ("State", 85),
        ("RGBA", 100), ("Rotation delta", 125), ("Total rotation", 125), ("Size", 180), ("Scale", 110));
    private readonly ListView _vertices = Table("Trail vertices", ("Vertex", 70), ("Position", 160), ("Normal", 160), ("Texture coordinate", 150));
    private readonly ListView _indices = Table("Trail indices", ("Index", 75), ("Vertex", 75));
    private readonly Label _trailInfo = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
    private readonly TabPage _motionTab;
    private readonly TabPage _appearanceTab;
    private readonly TabPage _trailTab;

    public WaWEffectDetails(Control references)
    {
        Dock = DockStyle.Fill;
        AddPage("References", references);
        AddPage("Settings", _settings);
        _motionTab = AddPage("Velocity", _velocity);
        _appearanceTab = AddPage("Appearance", _appearance);
        var split = new SplitContainer { Dock = DockStyle.Fill, Width = 920, SplitterDistance = 660 };
        split.Panel1.Controls.Add(_vertices);
        split.Panel2.Controls.Add(_indices);
        _trailTab = AddPage("Trail", split);
        _trailTab.Controls.Add(_trailInfo);

        TabPage AddPage(string title, Control content)
        {
            var page = new TabPage(title);
            page.Controls.Add(content);
            TabPages.Add(page);
            return page;
        }
    }

    public void ShowElement(byte[] zone, WaWEffect effect, WaWEffectElement? element)
    {
        var rows = Settings(effect, element);
        Bind(_settings, rows.Count, i => rows[i]);
        _motionTab.Text = $"Velocity ({element?.VelocityCount ?? 0})";
        _appearanceTab.Text = $"Appearance ({element?.AppearanceCount ?? 0})";
        Bind(_velocity, 2 * (element?.VelocityCount ?? 0), i =>
        {
            var sample = element!.ReadVelocity(zone, i / 2);
            bool local = i % 2 == 0;
            var v = local ? sample.Local : sample.World;
            return [(i / 2).ToString(), local ? "Local" : "World", XYZ(v.Velocity), XYZ(v.VelocityVariation),
                XYZ(v.Displacement), XYZ(v.DisplacementVariation)];
        });
        Bind(_appearance, 2 * (element?.AppearanceCount ?? 0), i =>
        {
            var sample = element!.ReadAppearance(zone, i / 2);
            bool first = i % 2 == 0;
            var state = first ? sample.Base : sample.Variation;
            return [(i / 2).ToString(), first ? "Base" : "Variation", $"0x{state.Rgba:X8}", Number(state.RotationDelta),
                Number(state.RotationTotal), XY(state.Size), Number(state.Scale)];
        });
        var trail = element?.Trail;
        if (trail == null)
            TabPages.Remove(_trailTab);
        else
        {
            if (!TabPages.Contains(_trailTab)) TabPages.Add(_trailTab);
            _trailInfo.Text = $"Scroll {trail.ScrollMilliseconds:N0} ms   •   Repeat distance {trail.RepeatDistance:N0}" +
                $"   •   Split distance {trail.SplitDistance:N0}   •   Zone offset 0x{trail.Offset:X}";
        }
        Bind(_vertices, trail?.VertexCount ?? 0, i =>
        {
            var v = trail!.ReadVertex(zone, i);
            return [i.ToString(), XY(v.Position), XY(v.Normal), Number(v.TexCoord)];
        });
        Bind(_indices, trail?.IndexCount ?? 0, i => [i.ToString(), trail!.ReadIndex(zone, i).ToString()]);
        if (element == null) SelectedIndex = 0;
    }

    private static List<string[]> Settings(WaWEffect effect, WaWEffectElement? e)
    {
        List<string[]> rows =
        [
            ["Effect", "Flags", $"0x{effect.Flags:X8}"],
            ["Effect", "Declared size", $"{effect.TotalSize:N0} bytes"],
            ["Effect", "Loop lifetime", $"{effect.LoopingLife:N0} ms"],
            ["Effect", "Priority", effect.Priority.ToString()]
        ];
        if (e == null) return rows;
        void Range(string section, string name, WaWEffectRange r) => rows.Add([section, name, Number(r.Base), Number(r.Amplitude)]);
        void Axes(string name, WaWEffectAxes axes)
        {
            Range(name, "X", axes.X);
            Range(name, "Y", axes.Y);
            Range(name, "Z", axes.Z);
        }
        Range("Visibility", "Spawn range", e.SpawnRange);
        Range("Visibility", "Fade in", e.FadeIn);
        Range("Visibility", "Fade out", e.FadeOut);
        rows.Add(["Visibility", "Cull radius", Number(e.CullRadius)]);
        Axes("Origin", e.Origin);
        Range("Offset", "Radius", e.OffsetRadius);
        Range("Offset", "Height", e.OffsetHeight);
        Axes("Spawn angles", e.Angles);
        Axes("Angular velocity", e.AngularVelocity);
        Range("Motion", "Initial rotation", e.InitialRotation);
        Range("Motion", "Gravity", e.Gravity);
        rows.Add(["Motion", "Wind influence", Number(e.WindInfluence)]);
        Range("Collision", "Reflection", e.Reflection);
        rows.Add(["Collision", "Minimum", XYZ(e.CollisionMin)]);
        rows.Add(["Collision", "Maximum", XYZ(e.CollisionMax)]);
        rows.Add(["Collision", "Use item clip", e.UseItemClip.ToString()]);
        Range("Emission", "Distance", e.EmissionDistance);
        Range("Emission", "Distance variance", e.EmissionVariance);
        rows.Add(["Rendering", "Sort order", e.SortOrder.ToString()]);
        rows.Add(["Rendering", "Lighting fraction (byte)", e.LightingFraction.ToString()]);
        var atlas = e.Atlas;
        rows.Add(["Atlas", "Behavior", $"0x{atlas.Behavior:X2}"]);
        rows.Add(["Atlas", "Starting index", atlas.Index.ToString()]);
        rows.Add(["Atlas", "Frames per second", atlas.Fps.ToString()]);
        rows.Add(["Atlas", "Loop count", atlas.LoopCount.ToString()]);
        rows.Add(["Atlas", "Column / row bits", $"{atlas.ColumnBits} / {atlas.RowBits}"]);
        rows.Add(["Atlas", "Entries", atlas.EntryCount.ToString()]);
        return rows;
    }

    private static string Number(float value) => value.ToString("G6");
    private static string XY(Vector2 v) => $"{Number(v.X)}, {Number(v.Y)}";
    private static string XYZ(Vector3 v) => $"{Number(v.X)}, {Number(v.Y)}, {Number(v.Z)}";

    private static ListView Table(string title, params (string Name, int Width)[] columns)
    {
        var list = new ListView { AccessibleName = title, Dock = DockStyle.Fill, View = View.Details,
            VirtualMode = true, FullRowSelect = true, GridLines = true, MultiSelect = false };
        foreach (var (name, width) in columns) list.Columns.Add(name, width);
        list.RetrieveVirtualItem += (_, e) =>
        {
            var row = (Func<int, string[]>)list.Tag!;
            e.Item = new ListViewItem(row(e.ItemIndex));
            // WinForms requests every column, even for settings without a variation.
            while (e.Item.SubItems.Count < list.Columns.Count)
                e.Item.SubItems.Add("");
        };
        return list;
    }

    private static void Bind(ListView list, int count, Func<int, string[]> row)
    {
        list.VirtualListSize = 0;
        list.Tag = row;
        list.VirtualListSize = count;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _trailTab.Parent == null) _trailTab.Dispose();
        base.Dispose(disposing);
    }
}
