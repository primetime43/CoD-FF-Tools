using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using FastFileLib.Iw4;
using System.Numerics;
using static Call_of_Duty_FastFile_Editor.UI.CollisionMapPreviewControl;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed record Iw4MapTools(Action<MapEntity, Vector3> Move, Action<MapEntity> Edit,
    Func<WaWPlayerClip, WaWClipState> ClipState, Action<WaWPlayerClip, WaWClipState> StageClip,
    Dictionary<int, WaWPropPose> Placements, Action Changed);

internal sealed class Iw4WorldViewer : UserControl, IMapInspectorHost
{
    public Panel Inspectors { get; } = new() { Dock = DockStyle.Fill, Visible = false };
    public bool HasInspector { get; private set; }
    public event Action? InspectorChanged;
    private CollisionPreview? preview;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != Keys.Escape || preview?.InFirstPerson != true)
            return base.ProcessCmdKey(ref msg, keyData);
        preview.EscapeFirstPerson();
        preview.Focus();
        return true;
    }

    private readonly Action _reloadEdits;
    public void ReloadEdits() => _reloadEdits();
    private readonly Action _refreshMarkers;
    public void RefreshMarkers() => _refreshMarkers();
    private readonly Action<MapEntity> _showEntity;
    public void ShowEntity(MapEntity entity) => _showEntity(entity);
    public event Action<MapEntity>? EntityActivated;

    public Iw4WorldViewer(Iw4WorldGeometry world, byte[] zone, IReadOnlyDictionary<int, Iw4ModelGeometry> models,
        CollisionMap? collision, IReadOnlyList<MapEntity> entities,
        IReadOnlyDictionary<string, WaWLightDefinition> lightDefinitions, Iw4MapTools? edits = null, string? sourceFile = null)
    {
        Text = "MW2 PS3 • Graphics world";
        Size = new Size(1100, 760);
        MapEntity? selected = null;
        var settings = new FirstPersonSettings();
        WaWWalkWorld? walk = null;
        Iw4PropTools? propTools = null;
        var editProps = new ToolStripCheckBox("Edit props") { Available = edits != null };
        var host = new Panel { Dock = DockStyle.Fill };
        var layers = Picker("Geometry", 145);
        layers.Items.AddRange(["World", "World and props", "Props only"]);
        if (world.DynamicCount > 0) layers.Items.AddRange(["World and dynamic", "Dynamic only"]);
        int collisionIndex = world.CollisionCount > 0 ? layers.Items.Add("Static collision LOD") : -1;
        int complete = layers.Items.Add("Complete map");
        var detail = ToolStripCheckBox.HighDetail();
        var overlay = new ToolStripCheckBox("Entities") { Enabled = entities.Count > 0 };
        var markers = entities.Where(e => e.TryGetOrigin(out _)).ToArray();
        var markerList = new MapMarkerInspector(markers, edits) { Visible = false };
        Inspectors.Controls.Add(markerList);
        Disposed += (_, _) => Inspectors.Dispose();
        var spawns = new ToolStripCheckBox("Spawns") { Enabled = markerList.HasSpawns };
        var navigation = new ToolStripCheckBox("Entity links") { Enabled = markerList.HasLinks,
            ToolTipText = "Navigate target and targetname links between positioned entities." };
        var clips = new ToolStripCheckBox("Player clips") { Enabled = collision?.BrushCount > 0,
            ToolTipText = "Inspect player-blocking brushes. Edit verified player flags and shrink player-only boxes." };
        var brushBounds = new ToolStripCheckBox("Brush bounds") { Enabled = collision?.BrushCount > 0 };
        var collisionMesh = WaWCollisionLayer.CreatePicker(collision?.TriangleCount > 0);
        WaWClipInspector? clipInspector = null;
        bool resettingCollision = false;
        var clear = new ToolStripButton("Clear marker") { Available = false };
        var explore = new ToolStripButton("First person") { Enabled = false };
        var movement = new FirstPersonMode(() => preview);
        WalkInspector? walkInspector = null;
        var camera = new ToolStripDropDownButton("Camera") { Available = false };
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
        mode.SelectedIndex = 5;
        Iw4WorldMesh? current = null;
        var fit = new ToolStripButton("Fit");
        var spawnPoints = markers.Where(MapMarkerInspector.IsSpawn)
            .Select(e => { e.TryGetOrigin(out var point); return point; }).ToArray();
        var bounds = spawnPoints.Length >= 8
            ? (Min: spawnPoints.Aggregate(Vector3.Min), Max: spawnPoints.Aggregate(Vector3.Max) + Vector3.UnitZ * 300)
            : FocusBounds(world.PlacementOrigins.ToArray());
        var approximate = new ToolStripCheckBox("Preview colors")
        {
            Checked = true,
            ToolTipText = "Estimate missing colors from material names and sky from reflection probes. Loaded textures take priority."
        };
        var probeSky = new Lazy<WaWMapCube?>(() => Iw4ColorMaps.EstimateSky(world.ReflectionProbes, zone));
        var focus = new ToolStripCheckBox("Focus map") { Checked = bounds.HasValue, Enabled = bounds.HasValue };
        var probes = Picker("Reflection probe", 112);
        probes.Items.Add("All probes");
        for (int i = 0; i < world.ReflectionProbes.Count; i++) probes.Items.Add($"Probe {i}");
        probes.SelectedIndex = 0;
        probes.Enabled = world.ReflectionProbes.Count > 0;
        var inspect = new ToolStripButton("Cubemap…") { Enabled = false };
        var toolbar = new ToolStrip(layers, views, fit, explore, movement, camera, mode, detail, approximate, focus, materials, probes, inspect)
            { GripStyle = ToolStripGripStyle.Hidden, LayoutStyle = ToolStripLayoutStyle.Flow };
        var counts = new ToolStripStatusLabel();
        var status = new StatusStrip();
        status.Items.Add(counts);
        var backend = new ToolStripStatusLabel();
        status.Items.Insert(0, backend);
        var controls = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleRight };
        status.Items.Add(controls);
        status.ShowItemToolTips = true;
        Controls.Add(host);
        var tools = new ToolStrip(new ToolStripLabel("Tools"), editProps, clips, spawns, navigation, collisionMesh, brushBounds, overlay, clear)
            { GripStyle = ToolStripGripStyle.Hidden, LayoutStyle = ToolStripLayoutStyle.Flow };
        Controls.Add(tools);
        Controls.Add(toolbar);
        Controls.Add(status);
        var colors = new Iw4ColorMaps(zone);
        colors.LoadAdjacent(sourceFile);
        var missing = new ToolStripButton();
        const string externalHelp = "This FastFile references textures stored in separate image archives. " +
            "Use Texture folder… to load expanded image streams or matching PNGs.";
        const string otherHelp = "These color images could not be loaded. Their storage location is unconfirmed. " +
            "Use Texture folder… to load matching PNGs.";
        missing.Click += (_, _) =>
        {
            using var dialog = new Form
            {
                Text = missing.Text?.TrimEnd('…') ?? "Missing textures", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(540, 460), MinimumSize = new Size(380, 300),
                MinimizeBox = false, ShowInTaskbar = false
            };
            var external = colors.MissingExternalNames;
            var other = colors.MissingNames.Where(name => !external.Contains(name)).ToArray();
            if (external.Count > 0 && other.Length > 0)
            {
                var tabs = new TabControl { Dock = DockStyle.Fill };
                dialog.Controls.Add(tabs);
                tabs.TabPages.Add($"External references ({external.Count:N0})");
                tabs.TabPages.Add($"Other missing images ({other.Length:N0})");
                AddList(tabs.TabPages[0], externalHelp, external);
                AddList(tabs.TabPages[1], otherHelp, other);
            }
            else AddList(dialog, missing.ToolTipText, colors.MissingNames);
            dialog.ShowDialog(this);

            static void AddList(Control parent, string? help, IEnumerable<string> names)
            {
                parent.Controls.Add(new TextBox
                {
                    Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false,
                    ScrollBars = ScrollBars.Both, Lines = names.Order(StringComparer.OrdinalIgnoreCase).ToArray()
                });
                var label = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), Text = help };
                parent.Controls.Add(label);
                parent.Resize += (_, _) => label.MaximumSize = new Size(parent.ClientSize.Width, 0);
                label.MaximumSize = new Size(parent.ClientSize.Width, 0);
            }
        };
        var effects = new ToolStripCheckBox("Surface detail")
        {
            Checked = true,
            ToolTipText = "Preview layered terrain, normal and specular maps, foliage, glass and water with Direct3D 11"
        };
        var shadows = new ToolStripCheckBox("Shadows")
        {
            Checked = world.Sun != null, ToolTipText = "Preview shadows from the map's sun and shadow caster lists"
        };
        var lights = new WaWLightOverlay(world.Lights, lightDefinitions);
        var showLights = new ToolStripCheckBox("Lights") { Enabled = lights.Count > 0 };
        var (lightPicker, lightDetails) = lights.CreateControls(Font);
        Controls.Add(lightDetails);
        Controls.SetChildIndex(lightDetails, 1);
        var sceneInfo = new ToolStripButton("Scene details…");
        toolbar.Items.Add(colors.FolderButton(() =>
        {
            if (mode.SelectedIndex == 5) ApplyDisplay();
            else mode.SelectedIndex = 5;
        }));
        toolbar.Items.Add(missing);
        sceneInfo.Click += (_, _) => ShowSceneDetails(world, current);
        tools.Items.AddRange(new ToolStripItem[] { effects, shadows, showLights, lightPicker, sceneInfo });
        showLights.CheckedChanged += (_, _) =>
        {
            if (showLights.Checked) editProps.Checked = navigation.Checked = clips.Checked = spawns.Checked = overlay.Checked = false;
            preview?.SetLightOverlay(showLights.Checked ? lights : null);
            RefreshLights();
        };
        lightPicker.SelectedIndexChanged += (_, _) =>
            preview?.SelectLight(lightPicker.SelectedIndex > 0 ? lightPicker.SelectedIndex - 1 : null);
        void RefreshLights()
        {
            bool visible = showLights.Checked && preview is { InFirstPerson: false };
            lightPicker.Available = visible;
            lightPicker.SelectedIndex = lights.SelectedIndex.GetValueOrDefault(-1) + 1;
            lightDetails.Text = visible ? lights.Details : "";
            lightDetails.Visible = lightDetails.Text.Length > 0;
        }
        effects.CheckedChanged += (_, _) => ApplyDisplay();
        shadows.CheckedChanged += (_, _) => ApplyDisplay();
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
        approximate.CheckedChanged += (_, _) => ApplyDisplay();
        detail.CheckedChanged += (_, _) => RefreshMesh();
        void ClearMarker()
        {
            selected = null;
            markerList.Highlight(null);
            clear.Available = false;
            preview?.ClearEntityMarker();
        }
        clear.Click += (_, _) => ClearMarker();

        void UpdateInspector()
        {
            markerList.Visible = overlay.Checked || spawns.Checked || navigation.Checked;
            propTools?.Enable(editProps.Checked);
            if (clipInspector != null) clipInspector.Visible = clips.Checked;
            HasInspector = clips.Checked || overlay.Checked || spawns.Checked || navigation.Checked || editProps.Checked;
            InspectorChanged?.Invoke();
            UpdateCamera();
        }

        void ToggleMarkers(ToolStripCheckBox toggle)
        {
            if (toggle.Checked)
            {
                editProps.Checked = showLights.Checked = clips.Checked = false;
                foreach (var other in new[] { overlay, spawns, navigation })
                    if (other != toggle) other.Checked = false;
                markerList.SetMode(toggle == spawns, toggle == navigation);
            }
            else
            {
                ClearMarker();
                preview?.SetEntityLocations([]);
            }
            UpdateInspector();
        }
        editProps.CheckedChanged += (_, _) =>
        {
            if (editProps.Checked)
            {
                navigation.Checked = showLights.Checked = clips.Checked = spawns.Checked = overlay.Checked = false;
                ClearMarker();
            }
            UpdateInspector();
        };
        navigation.CheckedChanged += (_, _) => ToggleMarkers(navigation);
        overlay.CheckedChanged += (_, _) => ToggleMarkers(overlay);
        spawns.CheckedChanged += (_, _) => ToggleMarkers(spawns);
        markerList.FilterChanged += () =>
        {
            ClearMarker();
            preview?.SetEntityLocations(markerList.Locations, markerList.Edges);
        };
        markerList.Selected += ShowEntity;
        markerList.Activated += entity => EntityActivated?.Invoke(entity);

        void RefreshCollision()
        {
            if (resettingCollision || preview == null || collision == null || collisionMesh.SelectedIndex < 0) return;
            if (preview.CollisionLayer == null && (clips.Checked || brushBounds.Checked || collisionMesh.SelectedIndex > 0))
            {
                if (!collision.TryReadGeometry(zone, out var points, out var triangles, out var boxes))
                {
                    resettingCollision = true;
                    clips.Checked = brushBounds.Checked = false;
                    collisionMesh.SelectedIndex = 0;
                    resettingCollision = false;
                    UpdateInspector();
                    MessageBox.Show(this, "This map's collision geometry could not be read.", "Collision",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                preview.SetBrushBounds(boxes);
                clipInspector?.BindPreview(preview);
                preview.CollisionLayer = new WaWCollisionLayer(zone, collision, points, triangles);
            }
            preview.CollisionLayer?.SetOpacity(collisionMesh.SelectedIndex);
            preview.ShowBrushes(brushBounds.Checked);
            if (clips.Checked && clipInspector == null)
            {
                clipInspector = new WaWClipInspector(collision.ReadPlayerClips(zone), edits?.ClipState ?? (clip => clip.Original),
                    edits == null ? null : (clip, state) =>
                    {
                        edits.StageClip(clip, state);
                        walk = null;
                    }, preview) { Dock = DockStyle.Fill };
                Inspectors.Controls.Add(clipInspector);
                ThemeManager.ApplyTheme(clipInspector);
            }
            preview.SetClips(clips.Checked ? clipInspector : null);
            UpdateInspector();
            preview.Invalidate();
        }
        clips.CheckedChanged += (_, _) =>
        {
            if (clips.Checked)
            {
                editProps.Checked = navigation.Checked = showLights.Checked = overlay.Checked = spawns.Checked = false;
                ClearMarker();
            }
            RefreshCollision();
        };
        brushBounds.CheckedChanged += (_, _) => RefreshCollision();
        collisionMesh.SelectedIndexChanged += (_, _) => RefreshCollision();
        _showEntity = entity =>
        {
            if (!entity.TryGetOrigin(out var point)) return;
            editProps.Checked = clips.Checked = false;
            selected = entity;
            clear.Available = true;
            markerList.Highlight(entity);
            DisplayMarker(entity, point, true);
        };
        _refreshMarkers = () =>
        {
            markerList.RefreshLocations(selected);
            if (overlay.Checked || spawns.Checked || navigation.Checked)
                preview?.SetEntityLocations(markerList.Locations, markerList.Edges);
            if (selected != null && selected.TryGetOrigin(out var point))
                DisplayMarker(selected, point, false);
        };
        void DisplayMarker(MapEntity entity, Vector3 point, bool center) =>
            preview?.ShowEntity(point, entity.DisplayName, edits == null ? null : position =>
            {
                edits.Move(entity, position);
                RefreshMarkers();
            }, center);
        FirstPersonSettings.ConfigureCamera(camera, settings, UpdateCamera, () => preview?.Focus());
        explore.Click += (_, _) =>
        {
            if (preview == null || current == null) return;
            if (preview.InFirstPerson) preview.ExitFirstPerson();
            else
            {
                var extent = bounds ?? MeshBounds(current);
                preview.EnterFirstPerson(new FirstPersonCamera(selected, entities, current.Positions,
                    current.Indices.AsSpan(0, current.FirstPropTriangle * 3), extent, preview.RefreshCamera,
                    settings, collision == null ? null : () => walk ??= world.ReadWalkWorld(zone, collision, models, edits?.ClipState, edits?.Placements)));
            }
            preview.Focus();
        };
        _reloadEdits = () =>
        {
            walk = null;
            RefreshMesh();
        };
        layers.SelectedIndex = complete;

        void UpdateCamera()
        {
            bool flying = preview?.InFirstPerson == true;
            explore.Enabled = preview?.HardwareActive == true && mode.SelectedIndex != 1;
            explore.ToolTipText = explore.Enabled ? "Explore from the marker or player spawn" : "Requires shaded Direct3D 11 rendering";
            explore.Text = flying ? "Exit first person" : "First person";
            fit.Text = flying ? "Reset view" : "Fit";
            camera.Available = flying;
            tools.Visible = !flying;
            markerList.Enabled = !flying;
            camera.Text = $"Camera {settings.Speed}×";
            movement.Sync();
            foreach (ToolStripItem item in new ToolStripItem[] { views, layers, mode, detail, materials, probes, inspect, focus, overlay, effects, shadows, showLights, sceneInfo })
                item.Available = !flying;
            RefreshLights();
            clear.Available = !flying && selected != null;
            counts.Visible = !flying;
            controls.Text = flying ? "Click to look • WASD move • Q/E down/up • Shift fast • Esc release/exit"
                : editProps.Checked ? "Select a prop • Drag handles • Right drag orbit"
                : clips.Checked ? "Select a brush • Drag handles on resizable boxes"
                : edits != null && (overlay.Checked || spawns.Checked || navigation.Checked) ? "Select a marker • Drag to move • Double-click to inspect"
                : "Left drag pan • Right drag orbit • Wheel zoom";
            controls.ToolTipText = movement.ToolTipText = "Walk uses collision triangles and axis-aligned brushes. Sloped brushes and model collision are omitted.";
        }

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
            int triangleCount = mesh.Indices.Length / 3;
            approximate.Enabled = color;
            bool estimate = color && approximate.Checked;
            var diffuse = check || color ? colors.Map(mesh.TextureCoordinates, triangleCount,
                mesh.ColorRanges, check ? checker.Value : null, out textured, estimate) : null;
            missing.Available = color && colors.MissingNames.Count > 0;
            int externalCount = colors.MissingExternalNames.Count;
            int otherCount = colors.MissingNames.Count - externalCount;
            missing.Text = externalCount == 0 ? $"Missing textures ({otherCount:N0})…" :
                otherCount == 0 ? $"Missing external textures ({externalCount:N0})…" :
                $"Missing textures ({externalCount:N0} external, {otherCount:N0} other)…";
            missing.ToolTipText = externalCount > 0 ? externalHelp : otherHelp;
            effects.Enabled = color;
            shadows.Enabled = color && world.Sun != null && mesh.ColorRanges.Any(r => r.CastsShadow);
            var actualSky = color && mesh.Surfaces > 0 ? colors.Cube(world.EmbeddedSky) ?? colors.Sky(world.Sky) : null;
            if (color)
            {
                var sky = actualSky ?? (estimate && mesh.Surfaces > 0 ? probeSky.Value : null);
                diffuse = colors.ApplyWorld(world, mesh, diffuse, sky, effects.Checked, shadows.Enabled && shadows.Checked, estimate);
            }
            propTools?.SetTextures(diffuse);
            preview.SetTextures(diffuse);
            preview.SetBakedLighting(baked ? mapping : null, baked && mesh.PropLighting.Length > 0
                ? new ModelBakedLighting(mesh.FirstPropTriangle, mesh.PropLighting) : null);
            preview.SetSurfaceMode(mode.SelectedIndex == 1 ? SurfaceMode.Wireframe : SurfaceMode.Shaded);
            counts.Text = $"{mesh.Surfaces:N0} surfaces  •  {mesh.Indices.Length / 3:N0} triangles";
            if (baked && mesh.Surfaces > 0) counts.Text += $"  •  {mapped:N0} lightmapped";
            if (check || color)
                counts.Text += $"  •  {textured:N0}/{mesh.ColorRanges.Length:N0} {(check ? "UV" : "textured")}";
            if (mesh.GlassPanes > 0) counts.Text += $"  •  {mesh.GlassPanes:N0} glass panes";
            if (color && colors.Failed > 0) counts.Text += $"  •  {colors.Failed} sources skipped";
            UpdateCamera();
            if (layers.SelectedIndex == complete)
            {
                counts.Text += $"  •  {mesh.Props - mesh.DynamicProps:N0} static  •  {mesh.DynamicProps:N0} dynamic";
                counts.ToolTipText = $"{mesh.InferredProps:N0} inferred placements or meshes • {mesh.GridLitProps:N0} grid-lit";
                if (diffuse?.Environment?.SkyCube != null) counts.Text += actualSky != null ? "  •  Sky" : "  •  Estimated sky";
            }
            else if (layers.SelectedIndex != 0)
            {
                bool collisionLod = layers.SelectedIndex == collisionIndex;
                bool dynamicLayer = world.DynamicCount > 0 && layers.SelectedIndex is 3 or 4;
                int available = dynamicLayer ? world.DynamicCount : collisionLod ? world.CollisionCount : world.PlacementCount;
                string total = dynamicLayer || probes.SelectedIndex == 0 ? $"/{available:N0}" : "";
                string kind = dynamicLayer ? "dynamic models" : collisionLod ? "paired collision LODs" : "static props";
                counts.Text += $"  •  {mesh.Props:N0}{total} {kind} ({mesh.InferredProps:N0} inferred)" +
                    (baked ? $"  •  {mesh.GridLitProps:N0} grid-lit" : "");
            }
        }

        void RefreshMesh()
        {
            preview?.ExitFirstPerson();
            propTools?.Inspector.Dispose();
            propTools = null;
            walkInspector?.Dispose();
            walkInspector = null;
            backend.Text = counts.ToolTipText = string.Empty;
            explore.Enabled = false;
            while (host.Controls.Count > 0) host.Controls[0].Dispose();
            preview = null;
            current = null;
            RefreshLights();
            missing.Available = false;
            counts.Text = "";
            bool collisionLod = layers.SelectedIndex == collisionIndex;
            bool dynamicLayer = world.DynamicCount > 0 && layers.SelectedIndex is 3 or 4;
            bool full = layers.SelectedIndex == complete;
            detail.Enabled = !collisionLod && layers.SelectedIndex != 0;
            materials.Enabled = !collisionLod && !(layers.SelectedIndex == 2 || dynamicLayer && layers.SelectedIndex == 4);
            probes.Enabled = !dynamicLayer && world.ReflectionProbes.Count > 0;
            inspect.Enabled = probes.Enabled && world.ReflectionProbes.ElementAtOrDefault(probes.SelectedIndex - 1).Image != null;
            int probe = dynamicLayer ? -1 : probes.SelectedIndex - 1;
            try
            {
                var mesh = world.ReadMesh(zone, materials.Enabled && materials.SelectedIndex > 0 ? materials.Text : null,
                    layers.SelectedIndex == 0 ? null : models, !materials.Enabled, probe, dynamicLayer, collisionLod, full, detail.Checked && detail.Enabled);
                if (mesh.Indices.Length == 0)
                {
                    Message("No drawable geometry in this selection.");
                    return;
                }
                current = mesh;
                focus.Enabled = bounds.HasValue && !(dynamicLayer && layers.SelectedIndex == 4) && probe < 0 && (!materials.Enabled || materials.SelectedIndex == 0);
                preview = new CollisionPreview(mesh.Positions, mesh.Indices, [],
                    focusBounds: focus.Enabled && focus.Checked ? bounds : null, interactiveRendering: true)
                    { Dock = DockStyle.Fill };
                preview.RendererChanged += name => { backend.Text = name; backend.ToolTipText = preview.RendererFailure; UpdateCamera(); };
                preview.SetLightOverlay(showLights.Checked ? lights : null);
                preview.LightSelectionChanged += (_, _) => RefreshLights();
                if (edits != null && collision != null && mesh.Placements.Count > 0)
                {
                    propTools = new Iw4PropTools(preview, mesh, world.Header, collision, edits with { Changed = () => { walk = null; edits.Changed(); } });
                    Inspectors.Controls.Add(propTools.Inspector);
                    ThemeManager.ApplyTheme(propTools.Inspector);
                }
                editProps.Enabled = propTools != null;
                if (!editProps.Enabled) editProps.Checked = false;
                if (collision != null)
                {
                    walkInspector = new WalkInspector(preview, propTools != null, source =>
                    {
                        if (source.Kind == WaWWalkKind.XModel && propTools != null)
                        {
                            editProps.Checked = true;
                            if (preview.PropScene?.Invoke() is not { } scene) return false;
                            foreach (var prop in scene.Props)
                            {
                                if (prop.ModelIndex != source.Index) continue;
                                preview.SelectProp(scene, prop);
                                preview.Focus();
                                return true;
                            }
                            return false;
                        }
                        if (source.Kind != WaWWalkKind.PlayerClip) return false;
                        clips.Checked = true;
                        return clipInspector?.SelectBrush(source.Index) == true;
                    });
                    toolbar.Items.Insert(toolbar.Items.IndexOf(camera) + 1, walkInspector);
                }
                preview.FirstPersonChanged += UpdateCamera;
                preview.CameraControlsChanged += UpdateCamera;
                preview.SelectEntityLocation = index =>
                {
                    if (markerList.At(index) is not { } marker) return false;
                    ShowEntity(marker);
                    return true;
                };
                preview.ActivateEntityMarker = () => { if (selected != null) EntityActivated?.Invoke(selected); };
                if (overlay.Checked || spawns.Checked || navigation.Checked) preview.SetEntityLocations(markerList.Locations, markerList.Edges);
                RefreshCollision();
                ApplyDisplay();
                if (views.SelectedIndex == 4) views.SelectedIndex = 3;
                preview.SetView(views.SelectedIndex);
                preview.OrbitChanged += (_, _) => views.SelectedIndex = 4;
                host.Controls.Add(preview);
                if (selected != null) ShowEntity(selected);
            }
            catch (InvalidDataException ex) { Message(ex.Message); }
        }

        void Message(string text) => host.Controls.Add(new Label
            { Text = text, TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill });
    }

    private void ShowSceneDetails(Iw4WorldGeometry world, Iw4WorldMesh? mesh)
    {
        using var dialog = new Form
        {
            Text = "Scene details", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(940, 520), MinimizeBox = false, ShowInTaskbar = false
        };
        var tabs = new TabControl { Dock = DockStyle.Fill };
        dialog.Controls.Add(tabs);
        if (mesh != null)
        {
            var materials = mesh.ColorRanges.Select(r => r.Material?.GetPreviewMaterial()).OfType<Iw4SurfaceMaterial>()
                .DistinctBy(m => m.DefinitionOffset).OrderBy(m => m.Name);
            Add("Materials", materials.Select(m => new
            {
                Material = m.Name, m.Technique, Color = m.ColorName, Normal = m.Normal?.ColorName,
                Specular = m.Specular?.ColorName, Layers = string.Join(" · ", m.Layers.Select(l => l?.ColorName ?? "—")),
                InferredImage = m.InferredColorMap || m.Normal?.InferredColorMap == true ||
                    m.Specular?.InferredColorMap == true || m.Layers.Any(l => l?.InferredColorMap == true)
            }));
            dialog.Controls.Add(new Label
            {
                Dock = DockStyle.Top, Height = 52, Padding = new Padding(6),
                Text = $"Selection   •   {mesh.Props:N0} models drawn   •   {mesh.RefinedTransforms:N0} precise collision poses   •   " +
                    $"{mesh.MissingModels:N0} unresolved models   •   {mesh.MissingGeometry:N0} missing meshes   •   {mesh.InvalidTransforms:N0} invalid poses\n" +
                    $"{mesh.ColorRanges.Count(r => r.ExtraLayers > 0):N0} layered ranges   •   " +
                    $"{mesh.ColorRanges.Count(r => r.CastsShadow):N0} shadow caster ranges   •   Sun direction {world.Sun?.Direction}"
            });
        }
        Add("Glass", world.Glass.Select(g => new
        {
            g.Piece.Index, g.Piece.Definition, Material = g.Material?.Name, g.InferredMaterial, g.Piece.Origin,
            g.Piece.Rotation, g.HalfThickness, g.Piece.Radius, Area = g.Piece.TwiceArea / 2, Offset = $"0x{g.Piece.Offset:X}"
        }));
        Add("Cells", world.Cells.Select((c, i) => new { Cell = i, c.Center, c.HalfSize, Trees = c.Tree.Length,
            Portals = c.Portals.Length, Probes = string.Join(", ", c.Probes) }));
        Add("Portals", world.Cells.SelectMany((c, i) => c.Portals.Select(p => new
            { From = i, To = p.Cell, Points = p.Vertices.Length, Polygon = string.Join("  ", p.Vertices) })));
        Add("Cell trees", world.Cells.SelectMany((c, i) => c.Tree.Select((n, j) => new
            { Cell = i, Node = j, n.Center, n.HalfSize, n.Children, n.ChildrenOffset, n.FirstSurface, n.SurfaceCount, Models = n.Models.Length })));
        Add("BSP (inferred)", world.Bsp.Select(n => new { n.Word, n.Plane, n.Front, n.Back, n.Cell }));
        Add("Planes", world.Planes.Select((p, i) => new { Plane = i, p.Normal, p.Distance, p.Type, p.SignBits }));
        dialog.ShowDialog(this);

        void Add<T>(string title, IEnumerable<T> source)
        {
            var rows = source.ToArray();
            if (rows.Length == 0) return;
            var page = new TabPage($"{title} ({rows.Length:N0})");
            page.Controls.Add(new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
                ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText, DataSource = rows
            });
            tabs.TabPages.Add(page);
        }
    }

    private static (Vector3 Min, Vector3 Max) MeshBounds(Iw4WorldMesh mesh)
    {
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (int i in mesh.Indices)
        {
            min = Vector3.Min(min, mesh.Positions[i]);
            max = Vector3.Max(max, mesh.Positions[i]);
        }
        return (min, max);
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
