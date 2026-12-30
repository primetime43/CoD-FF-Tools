using FastFileLib;
using FastFileLib.Iw4;
using static Call_of_Duty_FastFile_Editor.UI.CollisionMapPreviewControl;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class Iw4ModelViewer : UserControl
{
    public Iw4ModelViewer(Iw4ModelGeometry model, byte[] zone)
    {
        var host = new Panel { Dock = DockStyle.Fill };
        var lod = Picker("Level of detail");
        var surface = Picker("Model surface");
        var mode = new PreviewSurfacePicker();
        var fit = new ToolStripButton("Fit");
        var texture = Picker("Texture preview");
        texture.Items.AddRange(["Color maps", "UV checker", "No textures"]);
        texture.SelectedIndex = 0;
        var checker = new Lazy<WaWModelTexture>(WaWModelTexture.CreateUvChecker);
        Iw4Mesh? current = null;
        var bar = new ToolStrip(lod, surface, mode, texture, fit)
        {
            GripStyle = ToolStripGripStyle.Hidden, LayoutStyle = ToolStripLayoutStyle.Flow
        };
        var counts = new ToolStripStatusLabel();
        var status = new StatusStrip { SizingGrip = false };
        status.Items.Add(counts);
        status.Items.Add(new ToolStripStatusLabel("Left drag to pan  •  Right drag to orbit  •  Wheel to zoom")
            { Spring = true, TextAlign = ContentAlignment.MiddleRight });
        Controls.Add(host);
        Controls.Add(bar);
        Controls.Add(status);
        CollisionPreview? preview = null;
        for (int i = 0; i < model.Lods.Length; i++)
            lod.Items.Add($"LOD {i}" + (model.Lods[i].InferredProvider != null ? " (inferred)" : ""));
        lod.SelectedIndexChanged += (_, _) =>
        {
            surface.Items.Clear();
            surface.Items.Add("All surfaces");
            var selected = model.Lods[lod.SelectedIndex];
            lod.ToolTipText = selected.InferredProvider is { } provider
                ? $"Inferred from {provider.Name} at 0x{provider.GroupOffset:X}"
                : selected.Name;
            surface.DropDownWidth = 440;
            for (int i = 0; i < selected.PreviewSurfaces.Length; i++)
            {
                var part = selected.PreviewSurfaces[i];
                string suffix = !part.HasGeometry ? " (unavailable)" :
                    selected.InferredProvider != null || part.UsesInferredGeometry ? " (inferred)" : "";
                var handle = selected.Materials.ElementAtOrDefault(i);
                string? name = handle?.GetPreviewMaterial().Name;
                if (handle?.InferredProvider != null) suffix += " (inferred material)";
                if (handle?.GetPreviewMaterial().InferredColorMap == true) suffix += " (inferred color map)";
                surface.Items.Add($"Surface {i}{suffix}" + (string.IsNullOrEmpty(name) ? "" : $"  •  {name}"));
            }
            surface.SelectedIndex = 0;
        };
        surface.SelectedIndexChanged += (_, _) => RefreshMesh();
        mode.SelectedIndexChanged += (_, _) =>
        {
            preview?.SetSurfaceMode(mode.Mode);
            texture.Enabled = mode.Mode == SurfaceMode.Shaded && current?.UvRanges.Length > 0;
        };
        texture.SelectedIndexChanged += (_, _) => ApplyTextures();
        fit.Click += (_, _) => preview?.Fit();
        lod.SelectedIndex = Math.Max(0, Array.FindIndex(model.Lods, l => l.AvailableSurfaces > 0));

        void ApplyTextures()
        {
            if (preview == null || current == null) return;
            var triangles = new WaWModelTexture?[current.Indices.Length / 3];
            var decoded = new Dictionary<WaWModelImage, WaWModelTexture?>();
            foreach (var range in current.UvRanges)
            {
                WaWModelTexture? map = null;
                if (texture.SelectedIndex == 1) map = checker.Value;
                else if (texture.SelectedIndex == 0 && range.Material?.GetPreviewMaterial().ColorImage is { } image &&
                         !decoded.TryGetValue(image, out map))
                    decoded[image] = map = image.DecodeBaseMip(zone);
                Array.Fill(triangles, map, range.FirstTriangle, range.TriangleCount);
            }
            preview.SetTextures(triangles.Any(t => t != null)
                ? new ModelTextureMapping(current.TextureCoordinates, triangles) : null);
        }

        void RefreshMesh()
        {
            if (surface.SelectedIndex < 0) return;
            while (host.Controls.Count > 0) host.Controls[0].Dispose();
            preview = null;
            current = null;
            texture.Enabled = false;
            var selected = model.Lods[lod.SelectedIndex];
            var handle = selected.Materials.ElementAtOrDefault(surface.SelectedIndex - 1);
            var material = handle?.GetPreviewMaterial();
            surface.ToolTipText = material == null ? "Model surface" :
                string.IsNullOrEmpty(material.Name) ? $"Material pointer 0x{material.Pointer:X8}" :
                material.Name + (material.ColorName != null ? $" • {material.ColorName}" : "") +
                (material.StreamLevel is { } level ? $" • external {level.Width} × {level.Height}" : "");
            if (material?.InferredColorMap == true) surface.ToolTipText += " • inferred color map";
            if (handle?.InferredProvider is { } provider)
                surface.ToolTipText += $" • inferred 0x{handle.Pointer:X8} → material at 0x{provider.DefinitionOffset:X}";
            counts.Text = $"0x{model.Offset:X}";
            try
            {
                var mesh = selected.ReadMesh(zone, surface.SelectedIndex - 1);
                int total = surface.SelectedIndex == 0 ? selected.SurfaceCount : 1;
                counts.Text += $"  •  {mesh.DecodedSurfaces}/{total} surfaces  •  {mesh.Positions.Length:N0} vertices  •  {mesh.Indices.Length / 3:N0} triangles";
                if (mesh.InferredSurfaces > 0)
                    counts.Text = $"{mesh.InferredSurfaces} inferred  •  {counts.Text}";
                if (mesh.DecodedSurfaces == 0)
                {
                    Message("No matching vertex and index data for this selection.");
                    return;
                }
                preview = new CollisionPreview(mesh.Positions, mesh.Indices, []) { Dock = DockStyle.Fill };
                preview.SetSurfaceMode(mode.Mode);
                current = mesh;
                texture.Enabled = mode.Mode == SurfaceMode.Shaded && mesh.UvRanges.Length > 0;
                counts.Text += $"  •  UV surfaces {mesh.UvRanges.Length}" +
                    (mesh.UvRanges.Any(r => r.Inferred) ? " (includes inferred)" : "") +
                    $"  •  Local maps {mesh.UvRanges.Count(r => r.Material?.GetPreviewMaterial().ColorImage != null)}";
                ApplyTextures();
                host.Controls.Add(preview);
            }
            catch (InvalidDataException ex) { Message(ex.Message); }
        }

        void Message(string text) => host.Controls.Add(new Label
        {
            Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter
        });
    }

    private static ToolStripComboBox Picker(string name) =>
        new() { AccessibleName = name, DropDownStyle = ComboBoxStyle.DropDownList };
}
