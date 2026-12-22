using System.Numerics;
using FastFileLib;
using static Call_of_Duty_FastFile_Editor.UI.CollisionMapPreviewControl;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWModelViewerForm : Form
{
    public WaWModelViewerForm(WaWAssetRange asset, WaWModel model, byte[] zone)
    {
        Text = $"XModel – {asset.Name ?? $"0x{asset.StartOffset:X}"}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1050, 730);
        MinimumSize = new Size(650, 420);
        Controls.Add(new WaWModelViewer(asset, model, zone) { Dock = DockStyle.Fill });
        ThemeManager.ApplyTheme(this);
    }
}

internal sealed class WaWModelViewer : UserControl
{
    public WaWModelViewer(WaWAssetRange asset, WaWModel model, byte[] zone)
    {
        var bones = model.ReadBones(zone);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var previewTab = new TabPage("Preview");
        tabs.TabPages.Add(previewTab);
        var host = new Panel { Dock = DockStyle.Fill };
        var lodPicker = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Level of detail" };
        var surfacePicker = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Model surface" };
        var lods = model.Lods.ToArray();
        if (lods.Length == 0)
            lodPicker.Items.Add("All surfaces");
        else
            foreach (var lod in lods)
                lodPicker.Items.Add($"LOD {lod.Index} ({lod.SurfaceCount} surfaces)");
        lodPicker.SelectedIndex = 0;

        var views = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Viewing angle" };
        views.Items.AddRange(["Top (XY)", "Front (XZ)", "Side (YZ)", "Isometric", "Free orbit"]);
        views.SelectedIndex = 3;
        var fit = new ToolStripButton("Fit");
        var wire = new ToolStripButton("Wireframe") { CheckOnClick = true };
        var skeleton = new ToolStripButton("Bones")
        {
            CheckOnClick = true,
            Enabled = bones.Any(bone => bone.Position.HasValue),
            Checked = model.Surfaces.Count == 0 && bones.Any(bone => bone.Position.HasValue)
        };
        var toolbar = new ToolStrip(lodPicker, surfacePicker, views, fit, wire, skeleton) { GripStyle = ToolStripGripStyle.Hidden };
        var status = new StatusStrip { SizingGrip = false };
        var counts = new ToolStripStatusLabel();
        status.Items.Add(counts);
        status.Items.Add(new ToolStripStatusLabel("Left drag: pan  •  Right drag: orbit  •  Wheel: zoom")
        { Spring = true, TextAlign = ContentAlignment.MiddleRight });
        previewTab.Controls.Add(host);
        previewTab.Controls.Add(toolbar);
        previewTab.Controls.Add(status);

        CollisionPreview? preview = null;
        UpdateSurfacePicker();
        lodPicker.ComboBox.SelectionChangeCommitted += (_, _) => UpdateSurfacePicker();
        surfacePicker.ComboBox.SelectionChangeCommitted += (_, _) => LoadPreview();
        views.SelectedIndexChanged += (_, _) =>
        {
            if (views.SelectedIndex is >= 0 and <= 3)
                preview?.SetView(views.SelectedIndex);
            preview?.Focus();
        };
        wire.CheckedChanged += (_, _) => preview?.SetSurfaceMode(wire.Checked ? SurfaceMode.Wireframe : SurfaceMode.Shaded);
        skeleton.CheckedChanged += (_, _) => preview?.ShowSkeleton(skeleton.Checked);
        fit.Click += (_, _) => { preview?.Fit(); preview?.Focus(); };

        var surfacesTab = new TabPage("Surfaces");
        var surfaces = CreateList(("Surface", 70), ("LOD", 55), ("Material", 400),
            ("Vertices", 85), ("Triangles", 85), ("Position offset", 105), ("Index offset", 105));
        for (int i = 0; i < model.Surfaces.Count; i++)
        {
            var surface = model.Surfaces[i];
            string lod = string.Join(", ", lods.Where(l => i >= l.FirstSurface && i < l.FirstSurface + l.SurfaceCount).Select(l => l.Index));
            string material = i < model.Materials.Count ? DisplayMaterial(model.Materials[i]) : "—";
            surfaces.Items.Add(new ListViewItem([
                i.ToString(), lod, material, surface.VertexCount.ToString("N0"), surface.TriangleCount.ToString("N0"),
                DisplayOffset(surface.PositionOffset), DisplayOffset(surface.IndexOffset)
            ]));
        }
        surfaces.DoubleClick += (_, _) =>
        {
            if (surfaces.SelectedIndices.Count != 1)
                return;
            int selected = surfaces.SelectedIndices[0];
            int lodIndex = Array.FindIndex(lods, l => selected >= l.FirstSurface && selected < l.FirstSurface + l.SurfaceCount);
            if (lodIndex < 0 && lods.Length > 0)
                return;
            lodPicker.SelectedIndex = Math.Max(lodIndex, 0);
            tabs.SelectedTab = previewTab;
            UpdateSurfacePicker(selected);
            preview?.Focus();
        };
        surfacesTab.Controls.Add(surfaces);
        tabs.TabPages.Add(surfacesTab);

        var bonesTab = new TabPage("Bones");
        var boneList = CreateList(("Bone", 70), ("Name", 280), ("Parent", 85), ("Script string", 90), ("Bind position", 255));
        foreach (var bone in bones)
        {
            string parent = bone.Index < model.RootCount ? "Root" : bone.Parent?.ToString() ?? "Unavailable";
            string position = bone.Position is Vector3 p ? $"{p.X:0.###}, {p.Y:0.###}, {p.Z:0.###}" : "—";
            boneList.Items.Add(new ListViewItem([bone.Index.ToString(), bone.Name ?? "—", parent,
                bone.ScriptStringId?.ToString() ?? "—", position]));
        }
        bonesTab.Controls.Add(boneList);
        tabs.TabPages.Add(bonesTab);

        Controls.Add(tabs);

        WaWModelLod SelectedLod() => lods.Length > 0 ? lods[lodPicker.SelectedIndex] : new WaWModelLod(0, 0, 0, model.Surfaces.Count);

        void UpdateSurfacePicker(int? selected = null)
        {
            var lod = SelectedLod();
            surfacePicker.Items.Clear();
            surfacePicker.Items.Add("All surfaces");
            for (int i = lod.FirstSurface; i < lod.FirstSurface + lod.SurfaceCount; i++)
                surfacePicker.Items.Add($"Surface {i}");
            surfacePicker.Enabled = lod.SurfaceCount > 0;
            surfacePicker.SelectedIndex = selected.HasValue ? selected.Value - lod.FirstSurface + 1 : 0;
            LoadPreview();
        }

        void LoadPreview()
        {
            var lod = SelectedLod();
            int first = surfacePicker.SelectedIndex > 0 ? lod.FirstSurface + surfacePicker.SelectedIndex - 1 : lod.FirstSurface;
            int count = surfacePicker.SelectedIndex > 0 ? 1 : lod.SurfaceCount;
            var positions = new List<Vector3>();
            var indices = new List<int>();
            int visibleSurfaces = 0;
            for (int i = first; i < first + count; i++)
            {
                if (!model.Surfaces[i].TryReadMesh(zone, out var vertices, out var triangles))
                    continue;
                int start = positions.Count;
                positions.AddRange(vertices);
                foreach (ushort index in triangles)
                    indices.Add(start + index);
                visibleSurfaces++;
            }

            int viewIndex = views.SelectedIndex is >= 0 and <= 3 ? views.SelectedIndex : 3;
            preview?.Dispose();
            preview = new CollisionPreview(positions.ToArray(), indices.ToArray(), [], bones) { Dock = DockStyle.Fill };
            preview.SetSurfaceMode(wire.Checked ? SurfaceMode.Wireframe : SurfaceMode.Shaded);
            preview.ShowSkeleton(skeleton.Checked);
            preview.SetView(viewIndex);
            host.Controls.Add(preview);
            preview.OrbitChanged += (_, _) => views.SelectedIndex = 4;
            views.SelectedIndex = viewIndex;

            counts.Text = model.Surfaces.Count == 0 && model.BoneCount == 0 && asset.Name?.StartsWith(',') == true
                ? "Asset reference. Open its definition to preview the model."
                : $"{visibleSurfaces} / {count} surfaces  •  {indices.Count / 3:N0} triangles  •  {bones.Length} bones";
        }
    }

    private static string DisplayMaterial(WaWModelMaterial material) => material.Name ??
        (material.Pointer == 0 ? "—" : $"Reference 0x{material.Pointer:X8}");

    private static string DisplayOffset(int offset) => offset < 0 ? "—" : $"0x{offset:X}";

    private static ListView CreateList(params (string Name, int Width)[] columns)
    {
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
        foreach (var (name, width) in columns)
            list.Columns.Add(name, width);
        return list;
    }
}
