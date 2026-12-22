using FastFileLib;
using static Call_of_Duty_FastFile_Editor.UI.CollisionMapPreviewControl;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWGraphicsWorldPreview : UserControl
{
    public WaWGraphicsWorldPreview(WaWGraphicsWorld world, WaWCollisionMap collision, byte[] zone)
    {
        var mesh = world.ReadMesh(zone);
        if (mesh == null)
        {
            Controls.Add(new Label
            {
                Dock = DockStyle.Fill,
                Text = "No verified render geometry is available for this map.",
                TextAlign = ContentAlignment.MiddleCenter
            });
            return;
        }

        var host = new Panel { Dock = DockStyle.Fill };
        var views = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Viewing angle" };
        views.Items.AddRange(["Top (XY)", "Front (XZ)", "Side (YZ)", "Isometric", "Free orbit"]);
        views.SelectedIndex = 3;
        var fit = new ToolStripButton("Fit");
        var textures = new ToolStripButton("Textures") { CheckOnClick = true, Checked = true };
        var wire = new ToolStripButton("Wireframe") { CheckOnClick = true };
        var props = new ToolStripButton("Props") { CheckOnClick = true, Checked = world.Models.Count > 0, Enabled = world.Models.Count > 0 };
        var toolbar = new ToolStrip(views, fit, new ToolStripSeparator(), textures, wire, props) { GripStyle = ToolStripGripStyle.Hidden };
        var status = new StatusStrip { SizingGrip = false };
        var counts = new ToolStripStatusLabel();
        status.Items.Add(counts);
        status.Items.Add(new ToolStripStatusLabel("Left drag: pan  •  Right drag: orbit  •  Wheel: zoom")
        { Spring = true, TextAlign = ContentAlignment.MiddleRight });
        Controls.Add(host);
        Controls.Add(toolbar);
        Controls.Add(status);

        CollisionPreview? preview = null;
        ModelTextureMapping? mapping = null;
        WaWWorldMesh? propMesh = null;
        var decoded = new Dictionary<WaWModelImage, WaWModelTexture?>();
        var focusBounds = collision.ReadDryMeshBounds(zone);
        LoadGeometry();

        props.CheckedChanged += (_, _) => LoadGeometry();
        views.SelectedIndexChanged += (_, _) =>
        {
            if (views.SelectedIndex is >= 0 and <= 3)
                preview?.SetView(views.SelectedIndex);
            preview?.Focus();
        };
        fit.Click += (_, _) => { preview?.Fit(); preview?.Focus(); };
        wire.CheckedChanged += (_, _) => preview?.SetSurfaceMode(wire.Checked ? SurfaceMode.Wireframe : SurfaceMode.Shaded);
        textures.CheckedChanged += (_, _) => preview?.SetTextures(textures.Checked ? mapping : null);

        void LoadGeometry()
        {
            var positions = mesh.Positions;
            var indices = mesh.Indices;
            var coordinates = mesh.Coordinates;
            var images = mesh.Textures;
            int propCount = 0;
            if (props.Checked)
            {
                propMesh ??= world.ReadPlacedModels(zone);
                positions = [.. mesh.Positions, .. propMesh.Positions];
                indices = [.. mesh.Indices, .. propMesh.Indices.Select(index => index + mesh.Positions.Length)];
                coordinates = [.. mesh.Coordinates, .. propMesh.Coordinates];
                images = [.. mesh.Textures, .. propMesh.Textures];
                propCount = propMesh.InstanceCount;
            }

            var triangleTextures = Array.ConvertAll(images, image =>
            {
                if (image == null)
                    return null;
                if (!decoded.TryGetValue(image, out var texture))
                    decoded.Add(image, texture = image.DecodeBaseMip(zone));
                return texture;
            });
            mapping = triangleTextures.Any(texture => texture != null) ? new ModelTextureMapping(coordinates, triangleTextures) : null;
            textures.Enabled = mapping != null;

            int view = views.SelectedIndex is >= 0 and <= 3 ? views.SelectedIndex : 3;
            views.SelectedIndex = view;
            preview?.Dispose();
            preview = new CollisionPreview(positions, indices, [], focusBounds: focusBounds) { Dock = DockStyle.Fill };
            preview.SetSurfaceMode(wire.Checked ? SurfaceMode.Wireframe : SurfaceMode.Shaded);
            preview.SetTextures(textures.Checked ? mapping : null);
            preview.SetView(view);
            preview.OrbitChanged += (_, _) => views.SelectedIndex = 4;
            host.Controls.Add(preview);
            counts.Text = $"{mesh.SurfaceCount:N0} world surfaces  •  {propCount:N0} props  •  {indices.Length / 3:N0} triangles";
        }
    }
}
