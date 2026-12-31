using FastFileLib;
using FastFileLib.Iw4;
using System.Numerics;
using static Call_of_Duty_FastFile_Editor.UI.CollisionMapPreviewControl;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class Iw4WorldViewer : Form
{
    public Iw4WorldViewer(Iw4WorldGeometry world, byte[] zone, IReadOnlyDictionary<int, Iw4ModelGeometry> models)
    {
        Text = "MW2 PS3 • Graphics world";
        Size = new Size(1100, 760);
        StartPosition = FormStartPosition.CenterParent;
        var host = new Panel { Dock = DockStyle.Fill };
        var layers = Picker("Geometry", 145);
        layers.Items.AddRange(["World", "World and props", "Props only"]);
        if (world.DynamicCount > 0) layers.Items.AddRange(["World and dynamic", "Dynamic only"]);
        int collisionIndex = world.CollisionCount > 0 ? layers.Items.Add("Static collision LOD") : -1;
        var materials = Picker("World material", 295);
        materials.DropDownWidth = 480;
        materials.Items.Add("All materials except sky");
        foreach (var name in world.Materials) materials.Items.Add(name);
        materials.SelectedIndex = 0;
        var views = Picker("Camera", 120);
        views.Items.AddRange(["Top", "Front", "Side", "Isometric", "Free orbit"]);
        views.SelectedIndex = 3;
        var mode = Picker("Display mode", 130);
        mode.Items.AddRange(["Shaded", "Wireframe", "Baked lighting", "UV checker", "Color maps", "Lit color maps"]);
        var atlases = world.Atlases.Select(pair => new Lazy<WaWModelTexture?>(() => pair.DecodePreview(zone))).ToArray();
        var checker = new Lazy<WaWModelTexture>(WaWModelTexture.CreateUvChecker);
        mode.SelectedIndex = atlases.Length > 0 || world.HasLightGrid ? 2 : 0;
        Iw4WorldMesh? current = null;
        var fit = new ToolStripButton("Fit");
        var bounds = FocusBounds(world.PlacementOrigins.ToArray());
        var focus = new ToolStripCheckBox("Focus props") { Checked = bounds.HasValue, Enabled = bounds.HasValue };
        var probes = Picker("Reflection probe", 112);
        probes.Items.Add("All probes");
        for (int i = 0; i < world.ReflectionProbes.Count; i++) probes.Items.Add($"Probe {i}");
        probes.SelectedIndex = 0;
        probes.Enabled = world.ReflectionProbes.Count > 0;
        var inspect = new ToolStripButton("Cubemap…") { Enabled = false };
        var toolbar = new ToolStrip(layers, materials, views, mode, focus, fit, probes, inspect)
            { GripStyle = ToolStripGripStyle.Hidden, LayoutStyle = ToolStripLayoutStyle.Flow };
        var counts = new ToolStripStatusLabel();
        var status = new StatusStrip();
        status.Items.Add(counts);
        status.Items.Add(new ToolStripStatusLabel("Left drag to pan  •  Right drag to orbit  •  Wheel to zoom")
            { Spring = true, TextAlign = ContentAlignment.MiddleRight });
        Controls.Add(host);
        Controls.Add(toolbar);
        Controls.Add(status);
        CollisionPreview? preview = null;
        var colors = new Iw4ColorMaps(zone);
        toolbar.Items.Add(colors.FolderButton(() =>
        {
            if (mode.SelectedIndex == 5) ApplyDisplay();
            else mode.SelectedIndex = 5;
        }));
        probes.SelectedIndexChanged += (_, _) =>
        {
            var probe = world.ReflectionProbes.ElementAtOrDefault(probes.SelectedIndex - 1);
            inspect.Enabled = probe.Image != null;
            probes.ToolTipText = probe.Image == null ? "Filter world surfaces and props by reflection probe" :
                $"{probe.Image.Name}  •  Origin {probe.Origin}";
            RefreshMesh();
        };
        inspect.Click += (_, _) =>
        {
            if (world.ReflectionProbes.ElementAtOrDefault(probes.SelectedIndex - 1).Image is not { } cube) return;
            using var viewer = WaWImagePreview.CreateViewer(cube, zone);
            viewer.ShowDialog(this);
        };
        focus.CheckedChanged += (_, _) => RefreshMesh();
        layers.SelectedIndexChanged += (_, _) => RefreshMesh();
        materials.SelectedIndexChanged += (_, _) => RefreshMesh();
        views.SelectedIndexChanged += (_, _) =>
        {
            if (views.SelectedIndex is >= 0 and <= 3) preview?.SetView(views.SelectedIndex);
        };
        mode.SelectedIndexChanged += (_, _) => ApplyDisplay();
        fit.Click += (_, _) => preview?.Fit();
        layers.SelectedIndex = 0;

        void ApplyDisplay()
        {
            if (preview == null || current == null) return;
            var mesh = current;
            bool baked = mode.SelectedIndex is 2 or 5;
            bool color = mode.SelectedIndex is 4 or 5;
            bool check = mode.SelectedIndex == 3;
            ModelTextureMapping? mapping = null;
            int mapped = 0;
            if (baked && mesh.LayerRanges.Length > 0)
            {
                var triangles = new WaWModelTexture?[mesh.Indices.Length / 3];
                foreach (var range in mesh.LayerRanges)
                {
                    var texture = range.LightmapIndex >= 0 ? atlases[range.LightmapIndex].Value : null;
                    if (texture == null) continue;
                    Array.Fill(triangles, texture, range.FirstTriangle, range.TriangleCount);
                    mapped++;
                }
                if (mapped > 0)
                    mapping = new ModelTextureMapping(mesh.LightmapCoordinates, triangles);
            }
            int textured = 0;
            preview.SetTextures(check || color ? colors.Map(mesh.TextureCoordinates, mesh.Indices.Length / 3,
                mesh.ColorRanges, check ? checker.Value : null, out textured) : null);
            preview.SetBakedLighting(baked ? mapping : null, baked && mesh.PropLighting.Length > 0
                ? new ModelBakedLighting(mesh.FirstPropTriangle, mesh.PropLighting) : null);
            preview.SetSurfaceMode(mode.SelectedIndex == 1 ? SurfaceMode.Wireframe : SurfaceMode.Shaded);
            counts.Text = $"{mesh.Surfaces:N0} surfaces  •  {mesh.Indices.Length / 3:N0} triangles";
            if (baked && mesh.Surfaces > 0) counts.Text += $"  •  {mapped:N0} lightmapped";
            if (check || color) counts.Text += $"  •  {textured:N0}/{mesh.ColorRanges.Length:N0} {(check ? "UV" : "textured")} surfaces";
            if (color && colors.Failed > 0) counts.Text += $"  •  {colors.Failed} sources skipped";
            if (layers.SelectedIndex != 0)
            {
                bool collision = layers.SelectedIndex == collisionIndex;
                bool dynamicLayer = !collision && layers.SelectedIndex >= 3;
                int available = dynamicLayer ? world.DynamicCount : collision ? world.CollisionCount : world.PlacementCount;
                string total = dynamicLayer || probes.SelectedIndex == 0 ? $"/{available:N0}" : "";
                string kind = dynamicLayer ? "dynamic models" : collision ? "paired collision LODs" : "low-detail props";
                counts.Text += $"  •  {mesh.Props:N0}{total} {kind} ({mesh.InferredProps:N0} inferred)" +
                    (baked ? $"  •  {mesh.GridLitProps:N0} grid-lit" : "");
            }
        }

        void RefreshMesh()
        {
            while (host.Controls.Count > 0) host.Controls[0].Dispose();
            preview = null;
            current = null;
            counts.Text = "";
            bool collision = layers.SelectedIndex == collisionIndex;
            bool dynamicLayer = !collision && layers.SelectedIndex >= 3;
            materials.Enabled = !collision && layers.SelectedIndex is not (2 or 4);
            probes.Enabled = !dynamicLayer && world.ReflectionProbes.Count > 0;
            inspect.Enabled = probes.Enabled && world.ReflectionProbes.ElementAtOrDefault(probes.SelectedIndex - 1).Image != null;
            int probe = dynamicLayer ? -1 : probes.SelectedIndex - 1;
            try
            {
                var mesh = world.ReadMesh(zone, materials.SelectedIndex > 0 ? materials.Text : null,
                    layers.SelectedIndex == 0 ? null : models, !materials.Enabled, probe, dynamicLayer, collision);
                if (mesh.Indices.Length == 0)
                {
                    Message("No drawable geometry in this selection.");
                    return;
                }
                current = mesh;
                focus.Enabled = bounds.HasValue && (collision || layers.SelectedIndex != 4) && probe < 0 && (!materials.Enabled || materials.SelectedIndex == 0);
                preview = new CollisionPreview(mesh.Positions, mesh.Indices, [],
                    focusBounds: focus.Enabled && focus.Checked ? bounds : null, interactiveRendering: true)
                    { Dock = DockStyle.Fill };
                ApplyDisplay();
                if (views.SelectedIndex == 4) views.SelectedIndex = 3;
                preview.SetView(views.SelectedIndex);
                preview.OrbitChanged += (_, _) => views.SelectedIndex = 4;
                host.Controls.Add(preview);
            }
            catch (InvalidDataException ex) { Message(ex.Message); }
        }

        void Message(string text) => host.Controls.Add(new Label
            { Text = text, TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill });
    }

    // Distant scenery dominates the full map extent. Center the initial camera on the
    // concentration of placements without clipping any triangles or inferring gameplay bounds.
    private static (Vector3 Min, Vector3 Max)? FocusBounds(Vector3[] points)
    {
        if (points.Length < 8) return null;
        float Median(Func<Vector3, float> value) => points.Select(value).Order().ElementAt(points.Length / 2);
        var center = new Vector3(Median(p => p.X), Median(p => p.Y), Median(p => p.Z));
        float radius = 2.5f * Math.Max(Median(p => Math.Abs(p.X - center.X)), Median(p => Math.Abs(p.Y - center.Y)));
        if (!float.IsFinite(radius) || radius <= 0) return null;
        var extent = new Vector3(radius);
        return (center - extent, center + extent);
    }

    private static ToolStripComboBox Picker(string name, int width) =>
        new() { AccessibleName = name, AutoSize = false, Width = width, DropDownStyle = ComboBoxStyle.DropDownList };
}
