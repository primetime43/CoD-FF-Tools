using System.Drawing.Drawing2D;
using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWLightOverlay
{
    private readonly WaWPrimaryLight[] _lights;
    private readonly IReadOnlyDictionary<string, WaWLightDefinition> _definitions;

    public WaWLightOverlay(IEnumerable<WaWPrimaryLight> lights, IReadOnlyDictionary<string, WaWLightDefinition> definitions)
    {
        _lights = lights.Where(light => light.Type != 0).ToArray();
        _definitions = definitions;
    }

    public int? SelectedIndex { get; set; }
    public int Count => _lights.Length;
    public WaWPrimaryLight this[int index] => _lights[index];
    public void Update(int index, WaWPrimaryLight light) => _lights[index] = light;

    public (ToolStripComboBox Picker, TextBox Details) CreateControls(Font font)
    {
        var lightPicker = new ToolStripComboBox
        {
            AccessibleName = "Primary light",
            DropDownStyle = ComboBoxStyle.DropDownList,
            AutoSize = false,
            Width = 190,
            DropDownWidth = 230,
            Available = false
        };
        lightPicker.Items.Add("Select a light");
        for (int i = 0; i < Count; i++)
            lightPicker.Items.Add(Label(i));
        lightPicker.SelectedIndex = 0;
        var lightDetails = new TextBox
        {
            AccessibleName = "Primary light details",
            Dock = DockStyle.Bottom,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Height = 6 * font.Height + 4,
            Visible = false
        };
        return (lightPicker, lightDetails);
    }

    public string Label(int index)
    {
        var light = _lights[index];
        return light.DefinitionName is { Length: > 0 } name
            ? $"{light.Index} · {name}" + (light.InferredDefinitionName ? " (inferred)" : "")
            : $"{light.Index} · {TypeName(light.Type)}";
    }

    public static string DefinitionLabel(WaWPrimaryLight light) => light.InferredDefinitionName
        ? $"{light.DefinitionName} (inferred from 0x{light.DefinitionNamePointer:X8})"
        : light.DefinitionName ?? (light.DefinitionNamePointer == 0 ? "—" : $"Unresolved (0x{light.DefinitionNamePointer:X8})");

    public string Details
    {
        get
        {
            if (SelectedIndex is not int index)
                return "";
            var light = _lights[index];
            string name = DefinitionLabel(light);
            var lines = new List<string> { $"Light {light.Index}    {TypeName(light.Type)}    ·    Definition {name}" };
            if (light.HasPosition)
                lines.Add(FormattableString.Invariant($"Position {FormatVector(light.Origin)}    Range {light.Radius:G6} units"));
            lines.Add($"Linear RGB {FormatVector(light.Color)}    ·    Stored direction {FormatVector(light.Direction)}");
            if (light.Type == 2 && light.InnerCosine is >= -1 and <= 1 && light.OuterCosine is >= -1 and <= 1)
                lines.Add(FormattableString.Invariant($"Cone half-angles    Inner {Degrees(light.InnerCosine):0.##}°    Outer {Degrees(light.OuterCosine):0.##}°"));
            if (light.DefinitionName is { } definitionName && _definitions.TryGetValue(definitionName, out var definition))
            {
                string image = definition.AttenuationName ?? (definition.AttenuationPointer == 0
                    ? "—" : $"Unresolved (0x{definition.AttenuationPointer:X8})");
                if (image.StartsWith(','))
                    image = image[1..] + " (external reference)";
                lines.Add($"Attenuation {image}    ·    Sampler 0x{definition.SamplerState:X2}    ·    Lightmap lookup start {definition.LightmapLookupStart}");
            }
            return string.Join(Environment.NewLine, lines);
        }
    }

    public int? HitTest(Point mouse, Func<Vector3, Vector3> projectToScreen)
    {
        Vector2 cursor = new(mouse.X, mouse.Y);
        float distance = 7 * 7, depth = float.NegativeInfinity;
        int? hit = null;
        for (int i = 0; i < _lights.Length; i++)
        {
            if (!_lights[i].HasPosition)
                continue;
            Vector3 projected = projectToScreen(_lights[i].Origin);
            float candidate = Vector2.DistanceSquared(new Vector2(projected.X, projected.Y), cursor);
            if (candidate < distance || (candidate == distance && projected.Z > depth))
            {
                hit = i;
                distance = candidate;
                depth = projected.Z;
            }
        }
        return hit;
    }

    public void Draw(Graphics graphics, Size size, Func<Vector3, Vector2> projectToScreen)
    {
        if (SelectedIndex is int selected && _lights[selected] is { HasPosition: true } light)
            DrawRange(graphics, light, projectToScreen);

        for (int i = 0; i < _lights.Length; i++)
        {
            if (!_lights[i].HasPosition)
                continue;
            Vector2 point = projectToScreen(_lights[i].Origin);
            if (!(point.X >= -8 && point.X <= size.Width + 8 && point.Y >= -8 && point.Y <= size.Height + 8))
                continue;
            float radius = SelectedIndex == i ? 7 : 4;
            using var brush = new SolidBrush(MarkerColor(_lights[i].Color));
            var rect = new RectangleF(point.X - radius, point.Y - radius, radius * 2, radius * 2);
            graphics.FillEllipse(brush, rect);
            graphics.DrawEllipse(SelectedIndex == i ? Pens.White : Pens.Black, rect);
        }
    }

    private static void DrawRange(Graphics graphics, WaWPrimaryLight light, Func<Vector3, Vector2> project)
    {
        using var pen = new Pen(Color.FromArgb(220, MarkerColor(light.Color)), 1.3f);
        if (light.Type == 3)
        {
            DrawRing(graphics, pen, light.Origin, Vector3.UnitX * light.Radius, Vector3.UnitY * light.Radius, project);
            DrawRing(graphics, pen, light.Origin, Vector3.UnitX * light.Radius, Vector3.UnitZ * light.Radius, project);
            DrawRing(graphics, pen, light.Origin, Vector3.UnitY * light.Radius, Vector3.UnitZ * light.Radius, project);
            return;
        }

        float directionLength = light.Direction.LengthSquared();
        if (!(directionLength is > 0 and < float.PositiveInfinity) || light.OuterCosine is < 0 or > 1 ||
            !float.IsFinite(light.OuterCosine))
            return;
        Vector3 axis = -Vector3.Normalize(light.Direction);
        Vector3 right = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitY));
        Vector3 up = Vector3.Cross(axis, right);
        float rimRadius = light.Radius * MathF.Sqrt(1 - light.OuterCosine * light.OuterCosine);
        Vector3 rimCenter = light.Origin + axis * (light.Radius * light.OuterCosine);
        Vector2 origin = project(light.Origin);
        DrawRing(graphics, pen, rimCenter, right * rimRadius, up * rimRadius, project);
        foreach (Vector3 rim in new[] { right, -right, up, -up })
        {
            Vector2 point = project(rimCenter + rim * rimRadius);
            graphics.DrawLine(pen, origin.X, origin.Y, point.X, point.Y);
        }
    }

    private static void DrawRing(Graphics graphics, Pen pen, Vector3 center, Vector3 a, Vector3 b, Func<Vector3, Vector2> project)
    {
        const int segments = 32;
        var ring = new PointF[segments];
        for (int i = 0; i < segments; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / segments);
            Vector2 point = project(center + a * cos + b * sin);
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
                return;
            ring[i] = new PointF(point.X, point.Y);
        }
        graphics.DrawPolygon(pen, ring);
    }

    private static Color MarkerColor(Vector3 rgb)
    {
        float peak = MathF.Max(rgb.X, MathF.Max(rgb.Y, rgb.Z));
        if (!(peak is > 0 and < float.PositiveInfinity))
            return Color.LightYellow;
        int Channel(float value) => 64 + (int)(191 * MathF.Sqrt(Math.Clamp(value / peak, 0, 1)));
        return Color.FromArgb(Channel(rgb.X), Channel(rgb.Y), Channel(rgb.Z));
    }

    private static float Degrees(float cosine) => MathF.Acos(cosine) * (180 / MathF.PI);
    internal static string TypeName(byte type) => type switch
    {
        1 => "Directional",
        2 => "Spotlight",
        3 => "Point light",
        _ => $"Type {type}"
    };
    private static string FormatVector(Vector3 vector) =>
        FormattableString.Invariant($"({vector.X:G6}, {vector.Y:G6}, {vector.Z:G6})");
}
