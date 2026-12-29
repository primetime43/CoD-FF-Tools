using System.Numerics;
using FastFileLib;
using static Call_of_Duty_FastFile_Editor.UI.CollisionMapPreviewControl;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWModelViewerForm : Form
{
    public WaWModelViewerForm(WaWAssetRange asset, WaWModel model, byte[] zone,
        Action<WaWMaterialDetails, IWin32Window> openMaterial)
    {
        Text = $"XModel – {(string.IsNullOrEmpty(asset.Name) ? $"0x{asset.StartOffset:X}" : asset.Name)}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1050, 730);
        MinimumSize = new Size(650, 420);
        Controls.Add(new WaWModelViewer(asset, model, zone, openMaterial) { Dock = DockStyle.Fill });
        ThemeManager.ApplyTheme(this);
    }
}

internal sealed class WaWModelViewer : UserControl
{
    public WaWModelViewer(WaWAssetRange asset, WaWModel model, byte[] zone,
        Action<WaWMaterialDetails, IWin32Window> openMaterial)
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
        // Some Wii models store only secondary or lower-detail geometry in the file.
        int available = 0;
        if (model.InlinePlatform == Platform.Wii)
        {
            available = Array.FindIndex(lods, lod => model.Surfaces.Skip(lod.FirstSurface).Take(lod.SurfaceCount)
                .Any(surface => surface.DisplayListOffset.HasValue && surface.HasMeshData));
            if (available < 0)
                available = Array.FindIndex(lods, lod => model.Surfaces.Skip(lod.FirstSurface).Take(lod.SurfaceCount)
                    .Any(surface => surface.HasMeshData));
        }
        lodPicker.SelectedIndex = Math.Max(0, available);

        var views = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Viewing angle" };
        views.Items.AddRange(["Top (XY)", "Front (XZ)", "Side (YZ)", "Isometric", "Free orbit"]);
        views.SelectedIndex = 3;
        var fit = new ToolStripButton("Fit");
        var display = new PreviewSurfacePicker();
        var textures = new ToolStripCheckBox("Textures") { Checked = true };
        var skeleton = new ToolStripCheckBox("Bones")
        {
            Enabled = bones.Any(bone => bone.Position.HasValue),
            Checked = model.Surfaces.Count == 0 && bones.Any(bone => bone.Position.HasValue)
        };
        var export = new ToolStripButton("Export GLB…");
        var toolbar = new ToolStrip(lodPicker, surfacePicker, views, fit, display, textures, skeleton, new ToolStripSeparator(), export)
        { GripStyle = ToolStripGripStyle.Hidden, LayoutStyle = ToolStripLayoutStyle.Flow };
        var status = new StatusStrip { SizingGrip = false };
        var counts = new ToolStripStatusLabel();
        status.Items.Add(counts);
        status.Items.Add(new ToolStripStatusLabel("Left drag: pan  •  Right drag: orbit  •  Wheel: zoom")
        { Spring = true, TextAlign = ContentAlignment.MiddleRight });
        previewTab.Controls.Add(host);
        previewTab.Controls.Add(toolbar);
        previewTab.Controls.Add(status);

        CollisionPreview? preview = null;
        ModelTextureMapping? mapping = null;
        var decodedImages = new Dictionary<WaWModelImage, WaWModelTexture?>();
        WaWModelMesh? selection = null;
        UpdateSurfacePicker();
        export.Click += async (_, _) =>
        {
            if (selection is not { CanExport: true } mesh || FindForm() is not { } owner) return;
            var lod = SelectedLod();
            string suffix = lods.Length > 0 ? $"_lod{lod.Index}" : "";
            if (surfacePicker.SelectedIndex > 0)
                suffix += $"_surface{lod.FirstSurface + surfacePicker.SelectedIndex - 1}";
            string name = string.IsNullOrEmpty(asset.Name) ? $"XModel_{asset.StartOffset:X}" : asset.Name.TrimStart(',');
            await ExportAsync(owner, mesh, name, suffix, bones.Length > 0 && model.InlinePlatform == null);
        };
        lodPicker.ComboBox.SelectionChangeCommitted += (_, _) => UpdateSurfacePicker();
        surfacePicker.ComboBox.SelectionChangeCommitted += (_, _) => LoadPreview();
        views.SelectedIndexChanged += (_, _) =>
        {
            if (views.SelectedIndex is >= 0 and <= 3)
                preview?.SetView(views.SelectedIndex);
            preview?.Focus();
        };
        display.SelectedIndexChanged += (_, _) => ApplyDisplayMode();
        textures.CheckedChanged += (_, _) => preview?.SetTextures(textures.Checked ? mapping : null);
        skeleton.CheckedChanged += (_, _) => preview?.ShowSkeleton(skeleton.Checked);
        fit.Click += (_, _) => { preview?.Fit(); preview?.Focus(); };

        var surfacesTab = new TabPage("Surfaces");
        var surfaces = CreateList(("Surface", 65), ("LOD", 45), ("Material", 240), ("Color map", 215),
            ("Vertices", 70), ("Triangles", 75), ("Position offset", 105), ("Index offset", 105));
        if (model.InlinePlatform == Platform.Wii)
            surfaces.Columns.Add("Draw commands", 115);
        for (int i = 0; i < model.Surfaces.Count; i++)
        {
            var surface = model.Surfaces[i];
            string lod = string.Join(", ", lods.Where(l => i >= l.FirstSurface && i < l.FirstSurface + l.SurfaceCount).Select(l => l.Index));
            var material = i < model.Materials.Count ? model.Materials[i] : default;
            surfaces.Items.Add(new ListViewItem([
                i.ToString(), lod, DisplayMaterial(material), material.ColorImage?.Name ?? "—",
                surface.VertexCount.ToString("N0"), surface.DisplayTriangleCount.ToString("N0"),
                DisplayOffset(surface.PositionOffset), DisplayOffset(surface.IndexOffset)
            ]));
            if (model.InlinePlatform == Platform.Wii)
                surfaces.Items[i].SubItems.Add(DisplayOffset(surface.DisplayListOffset ?? -1));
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
        var inspectMaterial = new Button { Text = "Open Material", AutoSize = true, Enabled = false };
        var surfaceTools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        surfaceTools.Controls.Add(inspectMaterial);
        surfaces.SelectedIndexChanged += (_, _) => inspectMaterial.Enabled = SelectedMaterial() != null;
        inspectMaterial.Click += (_, _) =>
        {
            if (SelectedMaterial() is { } material)
                openMaterial(material, FindForm() ?? (IWin32Window)this);
        };
        surfacesTab.Controls.Add(surfaces);
        surfaceTools.Visible = model.InlinePlatform == null || model.Materials.Any(m => m.Details != null);
        surfacesTab.Controls.Add(surfaceTools);
        WaWMaterialDetails? SelectedMaterial() => surfaces.SelectedIndices.Count == 1 &&
            surfaces.SelectedIndices[0] < model.Materials.Count ? model.Materials[surfaces.SelectedIndices[0]].Details : null;
        tabs.TabPages.Add(surfacesTab);

        var bonesTab = new TabPage("Bones");
        var boneList = CreateList(("Bone", 55), ("Name", 180), ("Parent", 75), ("Script string", 90), ("Class", 55),
            ("Bind position", 190), ("Bind rotation (XYZW)", 230), ("Local translation", 190), ("Local rotation (XYZW)", 230),
            ("Minimum", 190), ("Maximum", 190), ("Offset", 190), ("Radius²", 90));
        foreach (var bone in bones)
        {
            string parent = bone.Index < model.RootCount ? "Root" : bone.Parent?.ToString() ?? "Unavailable";
            boneList.Items.Add(new ListViewItem([bone.Index.ToString(), bone.GetDisplayName(model.RootCount), parent,
                bone.ScriptStringId?.ToString() ?? "—", bone.Classification?.ToString() ?? "—",
                XYZ(bone.Position), Rotation(bone.BindRotation), XYZ(bone.LocalTranslation), Rotation(bone.LocalRotation),
                XYZ(bone.Info?.Bounds.Min), XYZ(bone.Info?.Bounds.Max), XYZ(bone.Info?.Offset),
                bone.Info?.RadiusSquared.ToString("0.###") ?? "—"]));
        }
        bonesTab.Controls.Add(boneList);
        tabs.TabPages.Add(bonesTab);
        if (model.InlinePlatform is null or Platform.PC && model.Surfaces.Count > 0)
            tabs.TabPages.Add(VertexTab(model, zone));
        if (model.CollisionSurfaces.Count > 0 || model.InlinePlatform == null &&
            (model.BoneCount > 0 || model.Surfaces.Count > 0 || model.PhysicsGeometry != null || model.CollisionGeometry != null))
            tabs.TabPages.Add(CollisionTab(model, bones));

        Controls.Add(tabs);

        WaWModelLod SelectedLod() => lods.Length > 0 ? lods[lodPicker.SelectedIndex] : new WaWModelLod(0, 0, 0, model.Surfaces.Count);

        void ApplyDisplayMode()
        {
            textures.Enabled = display.Mode == SurfaceMode.Shaded && mapping != null;
            preview?.SetSurfaceMode(display.Mode);
        }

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
            var mesh = new WaWModelMesh(model, zone, first, count, decodedImages);
            selection = mesh;
            export.Enabled = mesh.CanExport;
            export.ToolTipText = !mesh.CanExport
                ? "Select a surface with complete mesh data. References require the defining FastFile."
                : "Save the selected LOD or surface with available textures and skinning.";

            int viewIndex = views.SelectedIndex is >= 0 and <= 3 ? views.SelectedIndex : 3;
            preview?.Dispose();
            preview = new CollisionPreview(mesh.Positions, mesh.Indices, [], bones) { Dock = DockStyle.Fill };
            mapping = mesh.TriangleTextures == null ? null : new ModelTextureMapping(mesh.TextureCoordinates!, mesh.TriangleTextures);
            ApplyDisplayMode();
            preview.SetTextures(textures.Checked ? mapping : null);
            preview.ShowSkeleton(skeleton.Checked);
            preview.SetView(viewIndex);
            host.Controls.Add(preview);
            preview.OrbitChanged += (_, _) => views.SelectedIndex = 4;
            views.SelectedIndex = viewIndex;

            counts.Text = model.Surfaces.Count == 0 && model.BoneCount == 0 && asset.Name?.StartsWith(',') == true
                ? "Asset reference. Open its definition to preview the model."
                : mesh.SurfaceCount == 0 && model.InlinePlatform != null
                    ? "No readable mesh for this selection. Check the other levels of detail."
                : $"{mesh.SurfaceCount} / {count} surfaces  •  {mesh.Indices.Length / 3:N0} triangles  •  {bones.Length} bones";
            if (model.InlinePlatform != null && mesh.SurfaceCount > 0)
                counts.Text += model.InlinePlatform == Platform.Wii && model.Surfaces.Skip(first).Take(count)
                    .Any(s => s.HasMeshData && s.DisplayListOffset == null)
                    ? "  •  Includes secondary geometry" : "  •  Bind pose";
        }
    }

    private static async Task ExportAsync(Form owner, WaWModelMesh mesh, string name, string suffix, bool hasBones)
    {
        string leaf = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        var invalid = Path.GetInvalidFileNameChars();
        string stem = new(leaf.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        using var dialog = new SaveFileDialog
        {
            Title = "Export XModel", Filter = "Binary glTF (*.glb)|*.glb", DefaultExt = "glb",
            FileName = stem + suffix + ".glb"
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;
        string path = dialog.FileName;
        owner.Enabled = false;
        owner.UseWaitCursor = true;
        string message;
        bool success = false;
        try
        {
            int joints = await Task.Run(() => AssetExportFile.Save(path, ".glb",
                output => mesh.WriteGlb(output, name, WaWTextureBitmap.EncodePng)));
            string rig = joints > 0 ? $"{joints} bones" : "Static mesh";
            message = $"Saved {Path.GetFileName(path)}\n{mesh.Indices.Length / 3:N0} triangles  •  {rig}\n" +
                $"{mesh.TexturedSurfaces} of {mesh.SurfaceCount} surfaces include a color texture.";
            if (joints == 0 && hasBones)
                message += "\nThe bind pose or vertex weights were incomplete.";
            success = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or
            UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {
            message = ex.Message;
        }
        finally
        {
            if (!owner.IsDisposed)
            {
                owner.Enabled = true;
                owner.UseWaitCursor = false;
            }
        }
        if (!owner.IsDisposed)
            MessageBox.Show(owner, message, "Export XModel", MessageBoxButtons.OK,
                success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private static string XYZ(Vector3? value) => value is Vector3 p ? $"{p.X:0.###}, {p.Y:0.###}, {p.Z:0.###}" : "—";
    private static string Rotation(Quaternion? value) => value is Quaternion q
        ? $"{q.X:0.####}, {q.Y:0.####}, {q.Z:0.####}, {q.W:0.####}" : "—";

    private static TabPage VertexTab(WaWModel model, byte[] zone)
    {
        var tab = new TabPage("Vertices");
        var picker = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Vertex surface" };
        var list = CreateList(("Vertex", 65), ("Position", 185), ("UV", 130), ("Normal", 170), ("Tangent", 170),
            ("Color word", 100), ("Position +0x0C", 115));
        list.VirtualMode = true;
        list.RetrieveVirtualItem += (_, e) =>
        {
            string index = e.ItemIndex.ToString();
            e.Item = model.Surfaces[picker.SelectedIndex].TryReadVertex(zone, e.ItemIndex, out var v)
                ? new ListViewItem([index, XYZ(v.Position), $"{v.UV.X:0.####}, {v.UV.Y:0.####}", XYZ(v.Normal),
                    XYZ(v.Tangent), $"0x{v.Color:X8}", $"0x{v.PositionWord0C:X8}"])
                : new ListViewItem([index, "Buffer unavailable", "", "", "", "", ""]);
        };
        for (int i = 0; i < model.Surfaces.Count; i++)
            picker.Items.Add($"Surface {i}  •  {model.Surfaces[i].VertexCount:N0} vertices");
        picker.SelectedIndexChanged += (_, _) =>
        {
            list.VirtualListSize = 0;
            list.VirtualListSize = model.Surfaces[picker.SelectedIndex].VertexCount;
        };
        picker.SelectedIndex = 0;
        tab.Controls.Add(list);
        tab.Controls.Add(picker);
        return tab;
    }

    private static TabPage CollisionTab(WaWModel model, WaWModelBone[] bones)
    {
        var tab = new TabPage("Collision");
        var summary = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6),
            Text = $"Bounds   {XYZ(model.Bounds.Min)}   to   {XYZ(model.Bounds.Max)}\n" +
                $"Radius   {model.Radius:0.###}     •     Collision LOD   {(model.CollisionLod < 0 ? "—" : model.CollisionLod)}" +
                $"     •     Contents   0x{model.Contents:X8}"
        };
        var list = CreateList(("Source", 135), ("Bone / type", 155), ("Minimum", 175), ("Maximum", 175),
            ("Contents", 95), ("Flags", 95), ("Brush offset", 100), ("Sides incl. axial", 110), ("Vertices", 75),
            ("Edge bytes", 85), ("Origin", 175), ("Half lengths", 175), ("Center of mass", 175));
        string BoneName(int index) => (uint)index < bones.Length
            ? $"{index}  {bones[index].GetDisplayName(model.RootCount)}" : index.ToString();
        foreach (var c in model.CollisionSurfaces)
            list.Items.Add(new ListViewItem(["Collision surface", BoneName(c.Bone), XYZ(c.Bounds.Min), XYZ(c.Bounds.Max),
                $"0x{c.Contents:X8}", $"0x{c.SurfaceFlags:X8}"]));
        AddGeometry("Physics", model.PhysicsGeometry);
        AddGeometry("Collision", model.CollisionGeometry);
        if (list.Items.Count == 0)
            list.Items.Add(new ListViewItem("No collision shapes"));
        var groups = CreateList(("Surface", 65), ("Bone", 175), ("Vertices", 75), ("First triangle", 100),
            ("Triangles", 80), ("Nodes", 70), ("Leaves", 70), ("Tree offset", 100), ("Translation", 180), ("Scale", 180));
        for (int i = 0; i < model.Surfaces.Count; i++)
        foreach (var group in model.Surfaces[i].RigidGroups)
        {
            var tree = group.Tree;
            groups.Items.Add(new ListViewItem([i.ToString(), group.Bone is int index ? BoneName(index) : "—",
                group.VertexCount.ToString(), group.FirstTriangle.ToString(), group.TriangleCount.ToString(),
                tree?.NodeCount.ToString() ?? "—", tree?.LeafCount.ToString() ?? "—",
                tree != null ? DisplayOffset(tree.Offset) : group.TreePointer == 0 ? "—" : "Unresolved",
                XYZ(tree?.Translation), XYZ(tree?.Scale)]));
        }
        if (groups.Items.Count > 0)
        {
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            split.Panel1.Controls.Add(list);
            split.Panel2.Controls.Add(groups);
            split.Panel2.Controls.Add(new Label { Text = "Rigid groups and collision trees", Dock = DockStyle.Top, Padding = new Padding(4) });
            tab.Controls.Add(split);
        }
        else
        {
            groups.Dispose();
            tab.Controls.Add(list);
        }
        tab.Controls.Add(summary);
        return tab;

        void AddGeometry(string source, WaWGeometryList? geometry)
        {
            if (geometry == null) return;
            foreach (var g in geometry.Entries)
            {
                var b = g.Brush;
                string offset = b != null ? DisplayOffset(b.Offset) : g.BrushPointer == 0 ? "—" : "Unresolved";
                list.Items.Add(new ListViewItem([source, $"Type {g.Type}", XYZ(b?.Bounds.Min), XYZ(b?.Bounds.Max),
                    b == null ? "—" : $"0x{b.Contents:X8}", "—", offset,
                    b == null ? "—" : (b.Sides.Count + b.AxialSides.Count).ToString(),
                    b?.Vertices.Count.ToString() ?? "—", b?.EdgeCount.ToString() ?? "—",
                    XYZ(g.Origin), XYZ(g.HalfLengths), XYZ(geometry.CenterOfMass)]));
            }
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
