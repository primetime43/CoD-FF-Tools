using System.Numerics;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using static Call_of_Duty_FastFile_Editor.UI.CollisionMapPreviewControl;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWGraphicsWorldPreview : UserControl
{
    private readonly IReadOnlyList<MapEntity> _entities;
    private readonly Action<MapEntity, Vector3>? _moveEntity;
    private readonly ToolStripCheckBox _entityOverlay = new("Entities");
    private readonly ToolStripCheckBox _showSpawns = new("Zombie spawns")
    {
        Available = false, ToolTipText = "Inspect zombie spawn points, zone bounds and activation rules."
    };
    private Func<(string File, string Text)[]>? _spawnScripts;
    private Action<string, int>? _openSpawnScript;
    private readonly ToolStripCheckBox _showDoors = new("Doors and barriers")
    {
        Available = false, ToolTipText = "Inspect door and barrier triggers and edit purchase prices."
    };
    private Action<WaWZombieDoor, int?>? _stageDoor;

    public void EnableDoors(Func<(string File, string Text)[]> scripts, Action<WaWZombieDoor, int?> stage)
    {
        _spawnScripts = scripts;
        _stageDoor = stage;
        _showDoors.Available = true;
    }

    public void EnableSpawns(Func<(string File, string Text)[]> scripts, Action<string, int> open)
    {
        _spawnScripts = scripts;
        _openSpawnScript = open;
        _showSpawns.Available = true;
    }
    private readonly ToolStripCheckBox _editMode = new("Edit props")
    {
        ToolTipText = "Drag a prop across surfaces or drag an arrow along one axis."
    };
    private readonly ToolStripCheckBox _playerClips = new("Player clips")
    {
        ToolTipText = "Select, resize and test invisible player barriers in the scene."
    };
    private readonly ToolStripComboBox _entityClass = new()
    {
        AccessibleName = "Entity class",
        ToolTipText = "Filter entity markers by class",
        DropDownStyle = ComboBoxStyle.DropDownList,
        AutoSize = false,
        Width = 190,
        DropDownWidth = 270
    };
    private readonly ToolStripButton _clearMarker = new("Clear marker") { Visible = false };
    private readonly List<MapEntity> _visibleEntities = new();
    private CollisionPreview? _preview;
    private Action? _refreshBrushes;
    private Action<WaWNavigationGraph?, WaWPrimaryLight[]>? _refreshEdits;
    private (WaWNavigationGraph? Graph, WaWPrimaryLight[] Lights)? _editsWhileLoading;

    public void RefreshEdits(WaWNavigationGraph? navigation, WaWPrimaryLight[] lights)
    {
        if (_refreshEdits == null) _editsWhileLoading = (navigation, lights);
        else _refreshEdits(navigation, lights);
    }
    private bool _unavailable;
    private readonly CancellationTokenSource _loading = new();
    private readonly System.Windows.Forms.Timer _waterTimer = new() { Interval = 50 };
    private (MapEntity Entity, Vector3 Position)? _selectedEntity;

    private readonly ToolStripCheckBox _showLights = new("Lights");
    private readonly ToolStripCheckBox _showNavigation = new("Navigation") { ToolTipText = "Show AI path nodes and links" };
    public event Action<MapEntity>? EntityActivated;
    public Panel Inspectors { get; } = new() { Dock = DockStyle.Fill, Visible = false };
    public bool HasInspector => _editMode.Checked || _playerClips.Checked || _showSpawns.Checked || _showDoors.Checked;
    public event Action? InspectorChanged;

    public void ShowOverlay(bool navigation, bool lights)
    {
        if (!navigation && !lights) return;
        _showDoors.Checked = _showSpawns.Checked = false;
        _editMode.Checked = false;
        _playerClips.Checked = false;
        _preview?.ExitFirstPerson();
        if (navigation && _showNavigation.Available) _showNavigation.Checked = true;
        if (lights && _showLights.Available) _showLights.Checked = true;
    }

    public WaWGraphicsWorldPreview(string mapName, WaWGraphicsWorld world, WaWCollisionMap? collision, byte[] zone,
        IReadOnlyList<WaWAssetRange> ranges, IReadOnlyList<MapEntity> entities, WaWNavigationGraph? navigation, IReadOnlyList<WaWPrimaryLight> primaryLights,
        IReadOnlyDictionary<string, WaWLightDefinition> lightDefinitions, Action<MapEntity, Vector3>? moveEntity,
        Func<WaWPrimaryLight, WaWPrimaryLight, WaWPrimaryLight>? editLight,
        Func<int, int, bool, WaWNavigationGraph>? editLink,
        Dictionary<int, WaWPropPose>? placements, HashSet<int> removedProps, Func<WaWPlayerClip, WaWClipState> clipState,
        Action<WaWPlayerClip, WaWClipState>? stageClip, Action updateSaveState,
        (byte[] Zone, IReadOnlyList<WaWAssetRange> Ranges)[] providers)
    {
        _entities = entities;
        _moveEntity = moveEntity;
        var host = new Panel { Dock = DockStyle.Fill };
        var inspector = new WaWPropInspector(placements != null, !world.GeometryOnly);
        inspector.Dock = DockStyle.Fill;
        Inspectors.Controls.Add(inspector);
        var views = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Viewing angle" };
        views.Items.AddRange(["Top (XY)", "Front (XZ)", "Side (YZ)", "Isometric", "Free orbit"]);
        views.SelectedIndex = 3;
        var fit = new ToolStripButton("Fit");
        var firstPerson = new ToolStripButton("First person") { Enabled = false };
        var settings = new FirstPersonSettings();
        var camera = new ToolStripDropDownButton("Camera") { Available = false,
            ToolTipText = "Change movement speed, mouse sensitivity and flight direction." };
        var overlayDivider = new ToolStripSeparator();
        var display = new PreviewSurfacePicker();
        var textures = new ToolStripMenuItem("Textures") { Checked = true };
        var detail = new ToolStripMenuItem("Surface detail")
        {
            Checked = true,
            ToolTipText = "Use available normal maps, specular maps and reflection probes on the GPU."
        };
        var bakedLighting = new ToolStripMenuItem("Baked lighting");
        var shadows = new ToolStripMenuItem("Sun shadows") { Available = false, Checked = true,
            ToolTipText = "Preview shadows from the map’s sun, shadow geometry and placed models." };
        var fog = new ToolStripMenuItem("Fog") { Available = false, Checked = true };
        var animate = new ToolStripMenuItem("Animate water") { Available = false,
            ToolTipText = "Play the water material’s scrolling textures. Turn off to pause at full quality." };
        var elapsed = new System.Diagnostics.Stopwatch();
        var water = new ToolStripMenuItem("Water")
        {
            Available = false, Checked = true,
            ToolTipText = "Show water with its material colors. Surface detail adds available reflections. Included in PNG only."
        };
        var props = new ToolStripMenuItem("Props") { Checked = world.Models.Count > 0, Enabled = world.Models.Count > 0 };
        var routes = navigation?.Nodes.Any(node => node.HasPosition) == true ? new WaWNavigationOverlay(navigation) : null;
        _showNavigation.Available = routes != null;
        var linkPicker = new ToolStripComboBox
        {
            AccessibleName = "Outgoing navigation link", DropDownStyle = ComboBoxStyle.DropDownList,
            AutoSize = false, Width = 150, Available = false
        };
        var linkAction = new ToolStripButton("Remove link") { Available = false };
        var lights = new WaWLightOverlay(primaryLights, lightDefinitions);
        _showLights.Available = lights.Count > 0;
        var editLightButton = new ToolStripButton("Edit light…") { Available = false };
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
        for (int i = 0; i < lights.Count; i++)
            lightPicker.Items.Add(lights.Label(i));
        lightPicker.SelectedIndex = 0;
        var lightDetails = new TextBox
        {
            AccessibleName = "Primary light details",
            Dock = DockStyle.Bottom,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Height = 6 * Font.Height + 4,
            Visible = false
        };
        host.Controls.Add(lightDetails);
        _entityClass.Items.Add("All entities");
        foreach (string name in _entities.Where(entity => entity.TryGetOrigin(out _)).Select(entity => entity.ClassName)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
            _entityClass.Items.Add(name);
        _entityClass.SelectedIndex = 0;
        _entityClass.Enabled = _entityOverlay.Enabled = _entityClass.Items.Count > 1;
        var export = new ToolStripDropDownButton("Export");
        var loadTextures = new ToolStripButton("Load textures…") { Available = false };
        var saveScene = export.DropDownItems.Add(world.GeometryOnly ? "Decoded map (.glb)…" : "Full 3D map (.glb)…");
        saveScene.ToolTipText = world.GeometryOnly ? "Includes decoded surfaces and available props, even when hidden. Includes available color textures without baked lighting."
            : "Includes all decoded textures, baked lighting and props, even when hidden.";
        var savePicture = export.DropDownItems.Add("Shaded view (.png)…");
        savePicture.ToolTipText = "Save the current camera view at full resolution without editor markers.";
        var movement = new FirstPersonMode(() => _preview);
        var layers = new ToolStripDropDownButton("Layers");
        foreach (var layer in new[] { textures, detail, bakedLighting, shadows, props, water, animate, fog })
        {
            layer.CheckOnClick = true;
            layers.DropDownItems.Add(layer);
            layer.CheckedChanged += (_, _) =>
            {
                if (_preview?.InFirstPerson == true) _preview.Focus();
            };
        }
        fit.SetGlyph("\uE740");
        firstPerson.SetGlyph("\uE7B3");
        layers.SetGlyph("\uE81E");
        export.SetGlyph("\uEDE1");
        int? renderedSurfaces = null;
        var groups = new ToolStripButton($"Surface groups ({world.SurfaceGroups.Count:N0})…")
        {
            Available = world.SurfaceGroups.Count > 0,
            ToolTipText = "See which world surfaces rendered and which groups have no resolved draw data."
        };
        groups.Click += (_, _) =>
        {
            using var dialog = SurfaceGroupDialog(world, renderedSurfaces);
            dialog.ShowDialog(this);
        };
        var highDetail = ToolStripCheckBox.HighDetail();
        bool hasDetail = world.Models.Any(m => m.Model?.Lods.Count > 1);
        highDetail.Enabled = hasDetail;
        var toolbar = new ToolStrip(views, fit, firstPerson, movement, camera, new ToolStripSeparator(), display,
            highDetail, layers, new ToolStripSeparator(), export, loadTextures, groups)
        { GripStyle = ToolStripGripStyle.Hidden, LayoutStyle = ToolStripLayoutStyle.Flow };
        bool hasCollision = world.GeometryOnly || stageClip != null && collision?.Data != null;
        _playerClips.Available = stageClip != null && collision is { BrushCount: > 0 } && hasCollision;
        var mesh = new ToolStripComboBox
        {
            AccessibleName = "Collision overlay", DropDownStyle = ComboBoxStyle.DropDownList,
            AutoSize = false, Width = 132, Available = hasCollision && collision?.TriangleCount > 0,
            ToolTipText = "Blend material-colored collision triangles over the scene."
        };
        int[] amounts = [0, 15, 35, 60, 85];
        foreach (int amount in amounts) mesh.Items.Add(amount == 0 ? "Collision mesh off" : $"Collision {amount}%");
        mesh.SelectedIndex = 0;
        var brushBounds = new ToolStripCheckBox("Brush bounds") { Available = hasCollision && collision?.BrushCount > 0 };
        var tools = new ToolStrip(new ToolStripLabel("Tools"), _editMode, _playerClips, _showSpawns, _showDoors, mesh, brushBounds,
            overlayDivider, _entityOverlay, _showLights, _showNavigation, _entityClass, _clearMarker, lightPicker,
            editLightButton, linkPicker, linkAction)
        {
            AccessibleName = "Map tools", Enabled = false, GripStyle = ToolStripGripStyle.Hidden,
            LayoutStyle = ToolStripLayoutStyle.Flow
        };
        toolbar.Padding = tools.Padding = new Padding(5, 4, 5, 4);
        _entityClass.Available = false;
        var status = new StatusStrip { SizingGrip = false, ShowItemToolTips = true };
        var backend = new ToolStripStatusLabel { BorderSides = ToolStripStatusLabelBorderSides.Right };
        status.Items.Add(backend);
        var counts = new ToolStripStatusLabel();
        status.Items.Add(counts);
        var controls = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleRight };
        status.Items.Add(controls);
        Controls.Add(host);
        Controls.Add(tools);
        Controls.Add(toolbar);
        Controls.Add(status);

        ModelTextureMapping? mapping = null;
        ModelTextureMapping? lightmapMapping = null;
        ModelBakedLighting? modelLighting = null;
        string geometryCounts = "";
        string walkCoverage = "";
        FirstPersonSettings.ConfigureCamera(camera, settings, UpdateControls, () => _preview?.Focus());
        var loading = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Text = "Preparing map geometry and textures…"
        };
        host.Controls.Add(loading);
        toolbar.Enabled = false;
        views.SelectedIndexChanged += (_, _) =>
        {
            if (views.SelectedIndex is >= 0 and <= 3)
                _preview?.SetView(views.SelectedIndex);
            _preview?.Focus();
        };
        fit.Click += (_, _) => { _preview?.Fit(); _preview?.Focus(); };
        display.SelectedIndexChanged += (_, _) => ApplyDisplayMode();
        textures.CheckedChanged += (_, _) => ApplyTextures();
        detail.CheckedChanged += (_, _) => ApplyTextures();
        water.CheckedChanged += (_, _) => ApplyTextures();
        bakedLighting.CheckedChanged += (_, _) => ApplyLighting();
        animate.CheckedChanged += (_, _) => UpdateEffects();
        fog.CheckedChanged += (_, _) => UpdateEffects();
        shadows.CheckedChanged += (_, _) => UpdateEffects();
        // WinForms can hide a TabPage without firing VisibleChanged on its children.
        Control? owner = null;
        ParentChanged += (_, _) =>
        {
            if (owner != null) owner.VisibleChanged -= VisibilityChanged;
            owner = Parent;
            if (owner != null) owner.VisibleChanged += VisibilityChanged;
            UpdateEffects();
        };
        Disposed += (_, _) =>
        {
            if (owner != null) owner.VisibleChanged -= VisibilityChanged;
        };
        void VisibilityChanged(object? sender, EventArgs e)
        {
            if (!Visible)
            {
                _preview?.SuspendCamera();
                _preview?.FirstPerson?.ClearHit();
            }
            UpdateEffects();
        }
        _waterTimer.Tick += (_, _) => ApplyEffects();
        _showNavigation.CheckedChanged += (_, _) =>
        {
            if (_showNavigation.Checked) _showDoors.Checked = _showSpawns.Checked = _playerClips.Checked = _editMode.Checked = false;
            _preview?.SetNavigationOverlay(_showNavigation.Checked ? routes : null);
            RefreshNavigationDetails();
        };
        linkPicker.SelectedIndexChanged += (_, _) => UpdateLinkAction();
        linkAction.Click += (_, _) =>
        {
            if (editLink == null || navigation == null || routes?.SelectedIndex is not int node || linkPicker.SelectedIndex < 1)
                return;
            int link = linkPicker.SelectedIndex - 1;
            try
            {
                navigation = editLink(node, link, !navigation.Nodes[node].Links[link].IsRemoved);
                routes = new WaWNavigationOverlay(navigation) { SelectedIndex = node };
                _preview?.SetNavigationOverlay(routes);
                RefreshNavigationDetails(link + 1);
            }
            catch (InvalidDataException ex)
            {
                MessageBox.Show(this, ex.Message, "Edit navigation link", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        _showLights.CheckedChanged += (_, _) =>
        {
            if (_showLights.Checked) _showDoors.Checked = _showSpawns.Checked = _playerClips.Checked = _editMode.Checked = false;
            _preview?.SetLightOverlay(_showLights.Checked ? lights : null);
            lightPicker.Available = _showLights.Checked;
            RefreshLightDetails();
        };
        lightPicker.SelectedIndexChanged += (_, _) =>
            _preview?.SelectLight(lightPicker.SelectedIndex > 0 ? lightPicker.SelectedIndex - 1 : null);
        editLightButton.Click += (_, _) =>
        {
            if (editLight == null || lights.SelectedIndex is not int index)
                return;
            using var dialog = new WaWLightEditDialog(lights[index], editLight);
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                lights.Update(index, dialog.EditedLight);
                if (dialog.EditedLight.Type == 1 && mapping?.Environment is { } current)
                {
                    mapping = mapping with { Environment = current.WithSun(dialog.EditedLight) };
                    ApplyTextures();
                }
                RefreshLightDetails();
                _preview?.Invalidate();
            }
        };
        _entityOverlay.CheckedChanged += (_, _) =>
        {
            if (_entityOverlay.Checked) _showDoors.Checked = _showSpawns.Checked = _playerClips.Checked = _editMode.Checked = false;
            _entityClass.Available = _entityOverlay.Checked;
            RefreshEntities();
        };
        _entityClass.SelectedIndexChanged += (_, _) =>
        {
            if (_selectedEntity is { } selected && !MatchesEntityClass(selected.Entity))
                ClearEntity();
            if (_entityOverlay.Checked)
                RefreshEntities();
            else
                _entityOverlay.Checked = true;
        };
        _clearMarker.Click += (_, _) =>
        {
            ClearEntity();
            _preview?.Focus();
        };

        void UpdateControls()
        {
            movement.Sync();
            string propHint = inspector.Rotate ? "Click to select  •  Drag a ring to rotate" : "Drag prop on surfaces  •  Drag arrow along axis";
            if (_preview?.InFirstPerson == true)
            {
                counts.Text = _preview.MouseLook ? "Mouse look" : "First person";
                if (_preview.FirstPerson?.Walking == true) counts.Text += walkCoverage;
                camera.Text = $"Camera {settings.Speed}×";
                controls.Text = (_preview.MouseLook ? "Click or Esc to release" :
                    _playerClips.Checked ? "Click wall  •  Drag handles  •  Right click to look" :
                    _showDoors.Checked ? "Click a door or marker  •  Right click to look" :
                    _editMode.Checked ? propHint + "  •  Right click to look around" : "Click to look around  •  Drag or arrows to turn") +
                    _preview.MovementHint +
                    (_preview.MouseLook ? "" : _preview.HasSelectedProp ? "  •  Esc clear" : "  •  Esc exit");
                controls.ToolTipText = _preview.FirstPerson?.Walking == true
                    ? world.GeometryOnly
                        ? "Walk tests terrain, static brushes, player clips and verified model collision. Some objects may be passable."
                        : "Walk tests static collision and player clips. Switch to Fly to cross gaps or change height."
                    : "Space also moves up and C moves down. Use Camera for sensitivity and flight direction.";
                return;
            }
            controls.ToolTipText = "";
            if (_showDoors.Checked)
            {
                counts.Text = "Doors and barriers";
                controls.Text = "Click a door or marker to inspect it  •  Double-click a linked entity to focus";
                return;
            }
            if (_showSpawns.Checked)
            {
                counts.Text = "Zombie spawns";
                controls.Text = "Click a marker for its zone  •  Double-click a rule to open its source  •  Use Move to edit an origin";
                return;
            }
            if (_playerClips.Checked)
            {
                counts.Text = "Player clips";
                controls.Text = "Click a barrier  •  Drag a face handle to resize  •  Drag elsewhere to pan  •  Right drag to orbit";
                return;
            }
            if (_editMode.Checked)
            {
                counts.Text = placements != null ? "XModel placements" : "XModel preview";
                controls.Text = propHint + "  •  Esc cancel or clear  •  Drag elsewhere to pan  •  Right drag orbit";
                return;
            }
            counts.Text = _showNavigation.Checked && (routes?.SelectedIndex.HasValue == true || !_showLights.Checked)
                ? routes?.Status
                : _showLights.Checked ? $"{lights.Count} primary lights  •  Click a light or choose it from the list" : geometryCounts;
            controls.Text = _showLights.Checked && lights.SelectedIndex.HasValue
                ? "Esc: clear light"
                : _showNavigation.Checked && routes?.SelectedIndex.HasValue == true
                ? "Orange arrows: one-way  •  Esc: clear node"
                : (_entityOverlay.Checked || _selectedEntity.HasValue ? _moveEntity == null ? "Read-only markers  •  " : "Drag marker: move entity  •  " : "") +
                    "Left drag: pan  •  Right drag: orbit  •  Wheel: zoom";
        }

        void RefreshLightDetails()
        {
            lightPicker.SelectedIndex = lights.SelectedIndex.GetValueOrDefault(-1) + 1;
            lightDetails.Text = _showLights.Checked ? lights.Details : "";
            if (world.GeometryOnly && lightDetails.Text.Length > 0)
                lightDetails.Text += Environment.NewLine + "The overlay shows stored light settings. Scene lighting stays unchanged.";
            lightDetails.Visible = lightDetails.Text.Length > 0;
            editLightButton.Available = editLight != null && _showLights.Checked && lights.SelectedIndex is int index && lights[index].Type is >= 1 and <= 3;
            UpdateControls();
        }

        void RefreshNavigationDetails(int selection = 0)
        {
            linkPicker.Items.Clear();
            if (_showNavigation.Checked && navigation != null && routes?.SelectedIndex is int node && editLink != null)
            {
                foreach (var link in navigation.Nodes[node].Links)
                {
                    if (linkPicker.Items.Count == 0)
                        linkPicker.Items.Add("Choose outgoing link");
                    linkPicker.Items.Add(link.IsRemoved ? $"Node {link.TargetIndex} (removed)" : $"Node {link.TargetIndex}");
                }
            }
            linkPicker.Available = linkPicker.Items.Count > 0;
            if (linkPicker.Items.Count > 0)
                linkPicker.SelectedIndex = Math.Min(selection, linkPicker.Items.Count - 1);
            UpdateLinkAction();
            UpdateControls();
        }

        void UpdateLinkAction()
        {
            linkAction.Available = linkPicker.Available;
            linkAction.Enabled = linkPicker.SelectedIndex > 0;
            linkAction.Text = navigation != null && routes?.SelectedIndex is int node && linkPicker.SelectedIndex > 0 &&
                navigation.Nodes[node].Links[linkPicker.SelectedIndex - 1].IsRemoved ? "Restore link" : "Remove link";
        }

        void ApplyTextures()
        {
            water.Enabled = display.Mode == SurfaceMode.Shaded && textures.Checked;
            detail.Enabled = display.Mode == SurfaceMode.Shaded && textures.Checked && _preview?.HardwareActive == true;
            var active = textures.Checked ? mapping : null;
            if (!detail.Checked && active != null) active = active with { SurfaceDetail = false };
            if (!water.Checked && active?.Layers is { } layers)
                active = active with { Layers = layers with { Water = [] } };
            _preview?.SetTextures(active);
            UpdateEffects();
        }

        void UpdateEffects()
        {
            if (_preview == null || _preview.IsDisposed || _loading.IsCancellationRequested) return;
            bool enabled = display.Mode == SurfaceMode.Shaded && textures.Checked && _preview.HardwareActive;
            shadows.Enabled = fog.Enabled = enabled;
            animate.Enabled = enabled && water.Checked && detail.Checked;
            bool play = Visible && _preview.InFirstPerson && animate.Available && animate.Enabled && animate.Checked;
            _waterTimer.Enabled = play;
            if (play) elapsed.Start();
            else elapsed.Stop();
            ApplyEffects();
        }

        void ApplyEffects() => _preview?.SetMapEffects(shadows.Checked, fog.Checked, _waterTimer.Enabled,
            _preview.InFirstPerson ? (float)elapsed.Elapsed.TotalSeconds : 0);

        void UpdateFirstPersonButton()
        {
            firstPerson.Enabled = display.Mode == SurfaceMode.Shaded && _preview?.HardwareActive == true;
            firstPerson.ToolTipText = firstPerson.Enabled
                ? _preview?.InFirstPerson == true ? "Return to the previous overview (Esc)"
                    : collision?.SupportsWalking != true ? "Fly through the scene. The camera passes through player clips and walls."
                    : "Explore from the selected entity or a player spawn. Choose Walk to test collision or Fly to pass through walls."
                : "First person requires Shaded mode and Direct3D 11.";
        }

        void ApplyDisplayMode()
        {
            bool shaded = display.Mode == SurfaceMode.Shaded;
            UpdateFirstPersonButton();
            backend.Visible = shaded;
            textures.Enabled = shaded && mapping != null;
            ApplyTextures();
            bakedLighting.Enabled = shaded && (lightmapMapping != null || modelLighting != null);
            _preview?.SetSurfaceMode(display.Mode);
        }

        void ApplyLighting() => _preview?.SetBakedLighting(bakedLighting.Checked ? lightmapMapping : null,
            bakedLighting.Checked ? modelLighting : null);

        Dictionary<int, Matrix4x4> ReadBrushTransforms() =>
            WaWMapEntities.BrushTransforms(_entities.Select(entity => entity.Properties));

        var textureFiles = new List<string>();
        Task<(WaWMapScene? Data, (Vector3 Min, Vector3 Max)? Bounds, WaWMapEnvironment? Environment)> BuildSceneAsync(
            Dictionary<int, Matrix4x4> transforms, bool high, CancellationToken token) =>
            Task.Run(() =>
            {
                var scene = WaWMapScene.Read(world, zone, token, transforms, high ? true : null)?.WithImages(zone, ranges, token);
                foreach (var provider in providers)
                {
                    if (world.GeometryOnly || scene == null || scene.MissingTextures.Count == 0) break;
                    scene = scene.WithImages(provider.Zone, provider.Ranges, token);
                }
                if (scene != null && scene.MissingTextures.Count > 0 && textureFiles.Count > 0)
                    scene = LoadTextures(scene, textureFiles.ToArray(), token);
                var extra = scene == null || world.GeometryOnly ? null :
                    WaWMapEnvironment.Read(world, scene, zone, ranges, primaryLights, token);
                return (scene, collision?.ReadDryMeshBounds(zone), extra);
            }, token);

        async Task LoadGeometryAsync(CancellationToken token)
        {
            try
            {
                var transforms = ReadBrushTransforms();
                var (data, bounds, environment) = await BuildSceneAsync(transforms, highDetail.Checked, token);
                if (token.IsCancellationRequested) return;
                if (data == null)
                {
                    _unavailable = true;
                    loading.Text = "No verified render geometry is available for this map.";
                    return;
                }

                ShowMap(data, bounds, environment, transforms);
                loading.Dispose();
                toolbar.Enabled = tools.Enabled = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    _unavailable = true;
                    _preview?.Dispose();
                    _preview = null;
                    loading.Text = $"Could not prepare this map. {ex.Message}";
                }
            }
        }

        void ShowMap(WaWMapScene data, (Vector3 Min, Vector3 Max)? bounds, WaWMapEnvironment? environment,
            Dictionary<int, Matrix4x4> transforms)
        {
            renderedSurfaces = data.SurfaceCount;
            water.Available = data.Layers?.Water.Length > 0;
            shadows.Available = environment is { Sun: not null } &&
                (environment.ShadowIndices.Length > 0 || environment.ShadowCasters.Contains(true));
            if (environment?.Fog is { } fogSettings)
                fog.ToolTipText = $"Map script fog starts at {fogSettings.Start:N0} units. Half distance {fogSettings.HalfDistance:N0} units.";
            bool hasFlow = environment?.Water.Any(m => m?.Water is { } flow && m.Normal != null &&
                (flow.Scroll0 != Vector2.Zero || flow.Scroll1 != Vector2.Zero || flow.Scroll2 != Vector2.Zero)) == true;
            void BindMaps()
            {
                mapping = data.Textures.Any(t => t != null) || water.Available || environment?.Sky != null || environment?.SkyCube != null
                    ? new(data.Coordinates, data.Textures, data.Layers, environment) : null;
                lightmapMapping = data.Lightmaps.Any(t => t != null) ? new(data.LightmapCoordinates, data.Lightmaps) : null;
                modelLighting = data.PropLighting.Any(c => c != 0) ? new(data.WorldIndices.Length / 3, data.PropLighting) : null;
            }
            BindMaps();
            bakedLighting.Checked = lightmapMapping != null || world.HasLightGrid;
            int view = views.SelectedIndex is >= 0 and <= 3 ? views.SelectedIndex : 3;
            views.SelectedIndex = view;
            var changes = placements ?? [];
            var edits = new WaWPropEdits(data.Positions, changes, removedProps);
            int? selectedProp = null;
            WaWPropCollision? pairs = null;
            WaWWalkWorld? walkWorld = null;
            WaWWalkWorld WalkWorld()
            {
                if (walkWorld != null) return walkWorld;
                if (!world.GeometryOnly || collision?.StaticModels.Count > 0)
                    pairs ??= new WaWPropCollision(zone, ranges, world);
                var map = collision!.Value;
                walkWorld = WaWWalkWorld.Read(zone, map, pairs, changes, removedProps, clipState);
                if (world.GeometryOnly && map.StaticModelCount > 0)
                    walkCoverage = $"  •  Prop collision {walkWorld.DecodedPropCount:N0}/{map.StaticModelCount:N0}";
                return walkWorld;
            }
            edits.Restore(data, world, zone);
            inspector.ShowRemoved(removedProps, world);
            _preview = new CollisionPreview(edits.Positions, data.AllIndices, [], focusBounds: bounds, interactiveRendering: true)
            { Dock = DockStyle.Fill };
            props.Enabled = data.Props.Count > 0;
            if (!props.Enabled) props.Checked = false;
            _editMode.Available = props.Enabled && (!world.GeometryOnly || placements != null);
            var gizmo = _preview.Gizmo;
            Lazy<IReadOnlyList<WaWPlayerClip>>? clips = null;
            WaWClipInspector? clipInspector = null;
            bool PrepareCollision()
            {
                if (_preview.CollisionLayer != null) return true;
                if (collision is not { } map || !map.TryReadGeometry(zone, out var points, out var triangles, out var brushes))
                {
                    MessageBox.Show(this, "This map's collision geometry could not be read.", "Collision",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                _preview.SetBrushBounds(brushes);
                if (_playerClips.Available) clips = _preview.BindPlayerClips(zone, map, clipState);
                _preview.CollisionLayer = new WaWCollisionLayer(zone, map, points, triangles);
                return true;
            }
            mesh.SelectedIndexChanged += (_, _) =>
            {
                if (mesh.SelectedIndex < 0) return;
                if (mesh.SelectedIndex > 0 && !PrepareCollision()) { mesh.SelectedIndex = 0; return; }
                if (_preview.CollisionLayer != null) _preview.CollisionLayer.Opacity = amounts[mesh.SelectedIndex] / 100f;
                _preview.Invalidate();
                _preview.Focus();
            };
            brushBounds.CheckedChanged += (_, _) =>
            {
                if (brushBounds.Checked && !PrepareCollision()) { brushBounds.Checked = false; return; }
                _preview.ShowBrushes(brushBounds.Checked);
                _preview.Focus();
            };
            WaWDoorInspector? doors = null;
            _showDoors.CheckedChanged += (_, _) =>
            {
                _preview.SuspendCamera();
                ClearEntity();
                if (_showDoors.Checked)
                {
                    _showSpawns.Checked = _playerClips.Checked = _editMode.Checked = _showLights.Checked =
                        _showNavigation.Checked = _entityOverlay.Checked = false;
                    if (doors == null)
                    {
                        doors = new WaWDoorInspector(_entities, _stageDoor!, _preview.CenterOn, _preview.Invalidate,
                            ray => data.PickBrush(ray, world, zone, props.Checked, display.Mode == SurfaceMode.Shaded && textures.Checked,
                                mapping?.Environment)) { Dock = DockStyle.Fill };
                        Inspectors.Controls.Add(doors);
                        ThemeManager.ApplyTheme(doors);
                    }
                    doors.BringToFront();
                    doors.LoadPrompts(_spawnScripts!());
                    doors.Reload();
                }
                if (doors != null) doors.Visible = _showDoors.Checked;
                _preview.Doors = _showDoors.Checked ? doors : null;
                InspectorChanged?.Invoke();
                UpdateControls();
                _preview.Invalidate();
            };
            WaWSpawnInspector? spawns = null;
            _showSpawns.CheckedChanged += (_, _) =>
            {
                _preview.SuspendCamera();
                ClearEntity();
                if (_showSpawns.Checked)
                {
                    _showDoors.Checked = false;
                    _playerClips.Checked = _editMode.Checked = _showLights.Checked = _showNavigation.Checked = _entityOverlay.Checked = false;
                    if (spawns == null)
                    {
                        spawns = new WaWSpawnInspector(_entities, collision, zone, _spawnScripts!, _openSpawnScript!,
                            _preview.CenterOn, e => ShowEntity(e), ClearEntity, _preview.Invalidate) { Dock = DockStyle.Fill };
                        Inspectors.Controls.Add(spawns);
                        ThemeManager.ApplyTheme(spawns);
                    }
                    spawns.BringToFront();
                    spawns.Reload();
                }
                if (spawns != null) spawns.Visible = _showSpawns.Checked;
                _preview.Spawns = _showSpawns.Checked ? spawns : null;
                InspectorChanged?.Invoke();
                UpdateControls();
                _preview.Invalidate();
            };
            _playerClips.CheckedChanged += (_, _) =>
            {
                _preview.SuspendCamera();
                if (_playerClips.Checked)
                {
                    if (!PrepareCollision()) { _playerClips.Checked = false; return; }
                    _showDoors.Checked = _showSpawns.Checked = false;
                    _editMode.Checked = _showLights.Checked = _showNavigation.Checked = _entityOverlay.Checked = false;
                    ClearEntity();
                    if (clipInspector == null)
                    {
                        clipInspector = new WaWClipInspector(clips!.Value, clipState, stageClip!, _preview);
                        clipInspector.Dock = DockStyle.Fill;
                        Inspectors.Controls.Add(clipInspector);
                        ThemeManager.ApplyTheme(clipInspector);
                    }
                }
                if (clipInspector != null) clipInspector.Visible = _playerClips.Checked;
                InspectorChanged?.Invoke();
                _preview.SetClips(_playerClips.Checked ? clipInspector : null);
                _preview.Invalidate();
                _preview.Focus();
                UpdateControls();
            };
            toolbar.Items.Insert(toolbar.Items.IndexOf(camera) + 1, new WalkInspector(_preview, _editMode.Available, source =>
            {
                int index = source.Index;
                if (source.Kind == WaWWalkKind.PlayerClip)
                {
                    if (!_playerClips.Available) return false;
                    _playerClips.Checked = true;
                    return clipInspector?.SelectBrush(index) == true;
                }
                if (!_editMode.Available || removedProps.Contains(index)) return false;
                foreach (var prop in data.Props)
                {
                    if (prop.ModelIndex != index) continue;
                    display.SelectedIndex = 0;
                    _editMode.Checked = true;
                    inspector.ShowCollision.Checked = true;
                    _preview.SelectProp(data, prop);
                    _preview.Focus();
                    return true;
                }
                return false;
            }));
            void UpdateCollision()
            {
                var mesh = selectedProp is int index && !removedProps.Contains(index) && pairs != null
                    ? pairs.ReadMesh(zone, index, edits.Current) : [];
                inspector.ShowCollision.Enabled = mesh.Length > 0;
                _preview.PropCollision = inspector.ShowCollision.Checked ? mesh : [];
                _preview.Invalidate();
            }
            inspector.ShowCollision.CheckedChanged += (_, _) => UpdateCollision();
            inspector.SettingsChanged += () =>
            {
                gizmo.Rotate = inspector.Rotate;
                gizmo.Local = inspector.Local;
                gizmo.Step = inspector.Step;
                UpdateControls();
                _preview.Invalidate();
            };
            void PreviewPose(WaWPropPose pose)
            {
                edits.Preview(pose);
                gizmo.Pose = edits.Current;
                inspector.ShowPose(pose);
                UpdateCollision();
                _preview.SetPositions(edits.Positions);
            }
            void CommitPose()
            {
                edits.Commit();
                walkWorld = null;
                _preview.FirstPerson?.ClearHit();
                if (placements != null) updateSaveState();
            }
            void ApplyPose(WaWPropPose pose)
            {
                PreviewPose(pose);
                CommitPose();
            }
            gizmo.Changed += PreviewPose;
            gizmo.Committed += CommitPose;
            inspector.Edited += ApplyPose;
            inspector.ResetRequested += () => ApplyPose(edits.Original);
            _editMode.CheckedChanged += (_, _) =>
            {
                if (_editMode.Checked)
                {
                    _showDoors.Checked = _showSpawns.Checked = false;
                    _playerClips.Checked = false;
                    props.Checked = true;
                    _showLights.Checked = _showNavigation.Checked = _entityOverlay.Checked = false;
                    ClearEntity();
                }
                _preview.PropScene = _editMode.Checked ? () => data : null;
                inspector.Visible = _editMode.Checked;
                InspectorChanged?.Invoke();
                _preview.ClearProp();
                _preview.Focus();
            };
            inspector.CopyRequested += index =>
            {
                if (removedProps.Contains(index)) return;
                var copy = data.Props.First(p => p.ModelIndex == index);
                _preview.SelectProp(data, copy);
                _preview.Focus();
            };
            _preview.PropSelected += selection =>
            {
                selectedProp = selection?.ModelIndex;
                edits.Select(selection, _preview.SelectedRange, world, zone);
                gizmo.Pose = edits.Current;
                inspector.Inspect(selection, world, edits.Current);
                if (selectedProp is int index)
                {
                    try
                    {
                        pairs ??= new WaWPropCollision(zone, ranges, world);
                        if (placements != null)
                        {
                            int? collider = pairs.Find(index);
                            if (pairs.Copies(index) is { Count: > 1 } copies)
                                inspector.ShowCopies(index, copies.Where(i => !removedProps.Contains(i) &&
                                    data.Props.Any(p => p.ModelIndex == i)).ToArray());
                            inspector.SetCollision(collider, collider.HasValue
                                ? world.GeometryOnly ? null : WaWPropRemoval.BlockReason(zone, ranges, world, index, removedProps, pairs)
                                : "No matching static collider. Only the visible model will change.");
                        }
                    }
                    catch (InvalidDataException error)
                    {
                        if (placements != null)
                        {
                            gizmo.Pose = null;
                            inspector.SetCollision(null, error.Message, blocked: true);
                        }
                    }
                }
                UpdateCollision();
                UpdateControls();
            };
            inspector.RemoveRequested += () =>
            {
                if (world.GeometryOnly || selectedProp is not int index || !removedProps.Add(index)) return;
                edits.Hide();
                RefreshRemovals();
            };
            inspector.RestoreRequested += index =>
            {
                if (!removedProps.Remove(index)) return;
                var prop = data.Props.First(p => p.ModelIndex == index);
                edits.Select(prop, WaWPropEdits.VertexRange(data, prop), world, zone);
                if (edits.Current is { } pose) edits.Preview(pose);
                RefreshRemovals();
            };
            void RefreshRemovals()
            {
                walkWorld = null;
                _preview.FirstPerson?.ClearHit();
                _preview.ClearProp();
                _preview.SetPositions(edits.Positions);
                inspector.ShowRemoved(removedProps, world);
                UpdateCounts();
                updateSaveState();
            }
            _refreshEdits = (graph, updatedLights) =>
            {
                navigation = graph;
                if (routes != null && graph != null)
                {
                    routes = new WaWNavigationOverlay(graph) { SelectedIndex = routes.SelectedIndex };
                    if (_showNavigation.Checked) _preview.SetNavigationOverlay(routes);
                    RefreshNavigationDetails(Math.Max(0, linkPicker.SelectedIndex));
                }
                int lightIndex = 0;
                foreach (var light in updatedLights.Where(l => l.Type != 0))
                {
                    if (light.Type == 1 && light != lights[lightIndex] && mapping?.Environment is { } current)
                    {
                        mapping = mapping with { Environment = current.WithSun(light) };
                        ApplyTextures();
                    }
                    lights.Update(lightIndex++, light);
                }
                RefreshLightDetails();
                walkWorld = null;
                _preview.FirstPerson?.ClearHit();
                _preview.RefreshClips();
                RefreshEntities();
                edits = new WaWPropEdits(data.Positions, changes, removedProps);
                edits.Restore(data, world, zone);
                _preview.SetPositions(edits.Positions);
                inspector.ShowRemoved(removedProps, world);
                if (selectedProp is int index)
                {
                    if (removedProps.Contains(index)) _preview.ClearProp();
                    else _preview.SelectProp(data, data.Props.First(p => p.ModelIndex == index));
                }
                UpdateCounts();
            };
            _refreshBrushes = () =>
            {
                var current = ReadBrushTransforms();
                var updated = world.UpdateBrushes(zone, data, transforms, current);
                transforms = current;
                if (ReferenceEquals(data, updated)) return;
                data = updated;
                edits.UpdateBrushes(data.Positions, world.VertexCount);
                _preview.SetPositions(edits.Positions);
            };
            _preview.RendererChanged += name =>
            {
                backend.Text = name;
                detail.Enabled = display.Mode == SurfaceMode.Shaded && textures.Checked && _preview.HardwareActive;
                backend.ToolTipText = _preview.RendererFailure ?? "Hardware acceleration is active for shaded surfaces.";
                UpdateEffects();
                UpdateFirstPersonButton();
            };
            var overviewTools = new List<ToolStripItem>();
            _preview.CameraControlsChanged += UpdateControls;
            _preview.FirstPersonChanged += () =>
            {
                bool exploring = _preview.InFirstPerson;
                camera.Available = exploring;
                fog.Available = exploring && environment?.Fog != null;
                animate.Available = exploring && hasFlow;
                UpdateEffects();
                firstPerson.Text = exploring ? "Exit first person" : "First person";
                fit.Text = exploring ? "Reset view" : "Fit";
                if (exploring)
                {
                    overviewTools.AddRange(tools.Items.Cast<ToolStripItem>().SkipWhile(item => item != overlayDivider)
                        .Where(item => item.Available));
                    if (brushBounds.Available) overviewTools.Add(brushBounds);
                    overviewTools.AddRange([views, display, highDetail]);
                }
                foreach (var tool in overviewTools) tool.Available = !exploring;
                if (!exploring)
                {
                    overviewTools.Clear();
                    _entityClass.Available = _entityOverlay.Checked;
                    _clearMarker.Available = _selectedEntity.HasValue;
                    lightPicker.Available = _showLights.Checked;
                    RefreshLightDetails();
                    RefreshNavigationDetails(Math.Max(0, linkPicker.SelectedIndex));
                }
                lightDetails.Visible = !exploring && _showLights.Checked && lightDetails.Text.Length > 0;
                UpdateFirstPersonButton();
                UpdateControls();
            };
            firstPerson.Click += (_, _) =>
            {
                if (_preview.InFirstPerson)
                    _preview.ExitFirstPerson();
                else
                    _preview.EnterFirstPerson(new FirstPersonCamera(_selectedEntity?.Entity, _entities, data,
                        bounds ?? TerrainBounds(data), _preview.RefreshCamera, settings, collision?.SupportsWalking == true ? WalkWorld : null));
                _preview.Focus();
            };
            ApplyDisplayMode();
            ApplyLighting();
            _preview.SetView(view);
            bool switching = false;
            highDetail.CheckedChanged += async (_, _) =>
            {
                if (switching) return;
                switching = true;
                var token = _loading.Token;
                toolbar.Enabled = tools.Enabled = Inspectors.Enabled = host.Enabled = false;
                counts.Text = "Updating model detail…";
                try
                {
                    var nextTransforms = ReadBrushTransforms();
                    var (next, _, extra) = await BuildSceneAsync(nextTransforms, highDetail.Checked, token);
                    if (token.IsCancellationRequested) return;
                    if (next == null) throw new InvalidDataException("No render geometry available.");
                    var nextEdits = new WaWPropEdits(next.Positions, changes, removedProps);
                    nextEdits.Restore(next, world, zone);
                    int? selection = selectedProp;
                    _preview.ClearProp();
                    _preview.ReplaceGeometry(nextEdits.Positions, props.Checked ? next.AllIndices : next.WorldIndices);
                    data = next;
                    edits = nextEdits;
                    transforms = nextTransforms;
                    environment = extra != null && mapping?.Environment?.Sun is { } sun ? extra.WithSun(sun) : extra;
                    BindMaps();
                    ApplyDisplayMode();
                    ApplyLighting();
                    RefreshMissing();
                    if (selection.HasValue)
                        foreach (var prop in data.Props)
                            if (prop.ModelIndex == selection) { _preview.SelectProp(data, prop); break; }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) return;
                    highDetail.Checked = !highDetail.Checked;
                    MessageBox.Show(this, ex.Message, "Could not change model detail", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally
                {
                    if (!token.IsCancellationRequested)
                    {
                        switching = false;
                        toolbar.Enabled = tools.Enabled = Inspectors.Enabled = host.Enabled = true;
                        UpdateCounts();
                    }
                }
            };
            saveScene.Click += async (_, _) => await ExportAsync(data, asImage: false);
            savePicture.Click += async (_, _) => await ExportAsync(data, asImage: true);
            RefreshMissing();
            loadTextures.Click += async (_, _) =>
            {
                using var dialog = new OpenFileDialog
                {
                    Title = "Choose WaW PS3 files containing the missing color textures",
                    Filter = "WaW PS3 FastFiles and zones|*.ff;*.zone", Multiselect = true
                };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var paths = dialog.FileNames;
                var token = _loading.Token;
                highDetail.Enabled = false;
                export.Enabled = loadTextures.Enabled = false;
                loadTextures.Text = "Loading textures…";
                try
                {
                    var before = data;
                    var updated = await Task.Run(() => LoadTextures(before, paths, token), token);
                    if (token.IsCancellationRequested) return;
                    if (updated != before)
                    {
                        textureFiles.AddRange(paths);
                        data = updated with { Positions = data.Positions };
                        mapping = new(data.Coordinates, data.Textures, data.Layers, mapping?.Environment ?? environment);
                        ApplyDisplayMode();
                    }
                    if (data.MissingTextures.Count > 0)
                        MessageBox.Show(this, "Still missing the following color images\n" + string.Join("\n", data.MissingNames),
                            "Map textures", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                        MessageBox.Show(this, ex.Message, "Could not load textures", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally
                {
                    if (!token.IsCancellationRequested)
                    {
                        highDetail.Enabled = props.Checked && hasDetail;
                        export.Enabled = loadTextures.Enabled = true;
                        RefreshMissing();
                    }
                }
            };

            void RefreshMissing()
            {
                string[] missing = data.MissingNames;
                loadTextures.Available = !world.GeometryOnly && missing.Length > 0;
                loadTextures.Text = $"Load textures ({missing.Length} missing)…";
                loadTextures.ToolTipText = "Choose additional FastFiles for these color images\n" + string.Join("\n", missing);
            }
            _preview.OrbitChanged += (_, _) => views.SelectedIndex = 4;
            _preview.SetNavigationOverlay(_showNavigation.Checked ? routes : null);
            _preview.NavigationSelectionChanged += (_, _) => RefreshNavigationDetails();
            _preview.SetLightOverlay(_showLights.Checked ? lights : null);
            _preview.LightSelectionChanged += (_, _) => RefreshLightDetails();
            if (_entities.Count > 0)
            {
                _preview.SelectEntityLocation = index => ShowEntity(_visibleEntities[index], center: false);
                _preview.ActivateEntityMarker = () =>
                {
                    if (_selectedEntity is { } selected) EntityActivated?.Invoke(selected.Entity);
                };
            }
            host.Controls.Add(_preview);
            _preview.BringToFront();
            if (_selectedEntity is { } selected)
                ShowEntity(selected.Entity);
            if (_editsWhileLoading is { } pending)
            {
                _editsWhileLoading = null;
                _refreshEdits(pending.Graph, pending.Lights);
            }
            else RefreshEntities();
            props.CheckedChanged += (_, _) =>
            {
                highDetail.Enabled = props.Checked && hasDetail && export.Enabled;
                if (!props.Checked) _editMode.Checked = false;
                _preview.SetTriangles(props.Checked ? data.AllIndices : data.WorldIndices, [], refit: false);
                UpdateCounts();
            };
            UpdateCounts();

            void UpdateCounts()
            {
                int propCount = props.Checked ? data.Props.Count - removedProps.Count : 0;
                int triangles = (props.Checked ? data.AllIndices : data.WorldIndices).Length / 3;
                if (props.Checked && removedProps.Count > 0)
                    triangles -= data.Props.Where(p => removedProps.Contains(p.ModelIndex)).Sum(p => p.TriangleCount);
                geometryCounts = world.GeometryOnly
                    ? $"{data.Textures.Take(triangles).Count(t => t != null):N0} triangles with color maps  •  {data.SurfaceCount:N0}/{world.Surfaces.Count:N0} world surfaces  •  {propCount:N0}/{world.Models.Count:N0} props  •  {triangles:N0} triangles"
                    : $"{data.SurfaceCount:N0} world surfaces  •  {propCount:N0} props  •  {triangles:N0} triangles";
                UpdateControls();
            }
        }

        async Task ExportAsync(WaWMapScene data, bool asImage)
        {
            if (_preview == null || !export.Enabled) return;
            string extension = asImage ? ".png" : ".glb";
            var invalid = Path.GetInvalidFileNameChars();
            string stem = Path.GetFileNameWithoutExtension(mapName);
            using var dialog = new SaveFileDialog
            {
                Title = asImage ? "Export Shaded View" : world.GeometryOnly ? "Export Decoded Map" : "Export Full 3D Map",
                Filter = asImage ? "PNG image (*.png)|*.png" : "Binary glTF (*.glb)|*.glb",
                DefaultExt = extension[1..],
                FileName = string.Concat(stem.Select(c => invalid.Contains(c) ? '_' : c)) + extension
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            string path = dialog.FileName;
            var token = _loading.Token;
            highDetail.Enabled = false;
            export.Enabled = false;
            loadTextures.Enabled = false;
            export.Text = "Exporting…";
            try
            {
                var picture = asImage ? _preview.CaptureOriginalView(data.Positions) : null;
                var sources = Enumerable.Range(0, lights.Count).Select(i => lights[i]).ToArray();
                string result = await Task.Run(() => AssetExportFile.Save(path, extension, stream =>
                {
                    if (picture != null)
                    {
                        picture(stream);
                        token.ThrowIfCancellationRequested();
                        return "Saved the shaded view without editor markers.";
                    }
                    var report = WaWMapGlb.Write(stream, stem, data, sources, WaWTextureBitmap.EncodePng, token);
                    token.ThrowIfCancellationRequested();
                    if (world.GeometryOnly)
                        return $"Saved {report.Triangles:N0} triangles from {data.SurfaceCount:N0}/{world.Surfaces.Count:N0} world surfaces " +
                            $"and {report.Props:N0}/{world.Models.Count:N0} props with {report.Textures:N0} color textures. Baked lighting is unavailable.";
                    return $"{report.Triangles:N0} triangles  •  {report.Props:N0} props\n" +
                        $"{report.Textures:N0} color textures  •  {report.Lightmaps:N0} lightmaps\n" +
                        (data.MissingTextures.Count > 0 ? $"Missing color images · {string.Join(", ", data.MissingNames)}\n" : "") +
                        $"{report.TexturedTriangles:N0} textured triangles  •  {report.LitTriangles:N0} with baked lighting\n\n" +
                        "Standard viewers use vertex lighting. Full lightmaps and primary light data are embedded for custom importers.";
                }), token);
                if (!token.IsCancellationRequested)
                    MessageBox.Show(this, $"{Path.GetFileName(path)}\n{result}", "Map exported", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    MessageBox.Show(this, ex.Message, "Map export failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    highDetail.Enabled = props.Checked && hasDetail;
                    export.Text = "Export";
                    loadTextures.Enabled = true;
                    export.Enabled = true;
                }
            }
        }

        _entityOverlay.CheckedChanged += (_, _) => UpdateControls();
        _clearMarker.VisibleChanged += (_, _) => UpdateControls();
        UpdateControls();
        _ = LoadGeometryAsync(_loading.Token);
    }

    private static WaWMapScene LoadTextures(WaWMapScene scene, string[] paths, CancellationToken token)
    {
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            var (bytes, error) = WaWDependencyFiles.TryReadPs3Zone(path);
            if (bytes == null) throw new InvalidDataException($"{Path.GetFileName(path)} · {error}");
            var source = WaWStringReferences.Create(bytes, false, [], collectAssetRanges: true);
            scene = scene.WithImages(bytes, source.AssetRanges, token);
            if (scene.MissingTextures.Count == 0) break;
        }
        return scene;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && _preview is { HasSelectedProp: true, MouseLook: false })
        {
            _preview.EscapeProp();
            _preview.Focus();
            return true;
        }
        if (keyData == Keys.Escape && _preview != null && (_preview.InFirstPerson || _preview.Clips?.Dragging == true))
        {
            _preview.EscapeFirstPerson();
            _preview.Focus();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_loading.IsCancellationRequested)
        {
            _loading.Cancel();
            _waterTimer.Dispose();
            Inspectors.Dispose();
            _loading.Dispose();
        }
        base.Dispose(disposing);
    }

    private static (Vector3 Min, Vector3 Max) TerrainBounds(WaWMapScene scene)
    {
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (int i in scene.WorldIndices)
        {
            min = Vector3.Min(min, scene.Positions[i]);
            max = Vector3.Max(max, scene.Positions[i]);
        }
        return (min, max);
    }

    public bool ShowEntity(MapEntity entity, bool center = true)
    {
        if (_unavailable || !entity.TryGetOrigin(out var position))
            return false;

        _editMode.Checked = false;
        _playerClips.Checked = false;
        _selectedEntity = (entity, position);
        if (_preview == null) return true; // Center the marker once the map finishes loading.
        _preview.ShowEntity(position, entity.DisplayName, _moveEntity == null ? null : moved =>
        {
            _moveEntity(entity, moved);
            _selectedEntity = (entity, moved);
            RefreshEntities();
        }, center);
        _clearMarker.Visible = true;
        _preview.Focus();
        return true;
    }

    public void RefreshEntities()
    {
        if (_preview == null)
            return;
        _refreshBrushes?.Invoke();
        _preview.Spawns?.Reload();
        _preview.Doors?.Reload();
        _visibleEntities.Clear();
        var positions = new List<Vector3>();
        if (_entityOverlay.Checked)
            foreach (var entity in _entities)
                if (MatchesEntityClass(entity) && entity.TryGetOrigin(out var position))
                {
                    _visibleEntities.Add(entity);
                    positions.Add(position);
                }
        _preview.SetEntityLocations(positions.ToArray());

        if (_selectedEntity is { } selected)
        {
            if (!selected.Entity.TryGetOrigin(out var position))
                ClearEntity();
            else if (position != selected.Position)
                ShowEntity(selected.Entity, center: false);
        }
    }

    private static Form SurfaceGroupDialog(WaWGraphicsWorld world, int? renderedSurfaces)
    {
        var dialog = new Form
        {
            Text = "Wii surface groups", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(800, 460), MinimizeBox = false, ShowInTaskbar = false
        };
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.AllCells,
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
        };
        grid.Columns.Add("Group", "Group name");
        grid.Columns.Add("Count", "Surfaces");
        grid.Columns.Add("Size", "Declared bytes");
        grid.Columns.Add("Ids", "Surface indices");
        grid.Columns["Ids"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        foreach (var group in world.SurfaceGroups)
            grid.Rows.Add(group.Name, group.SurfaceCount, group.ByteCount,
                group.SurfaceIndices.Count == group.SurfaceCount ? string.Join(", ", group.SurfaceIndices) : "Unavailable");

        var coverage = world.WiiSurfaceCoverage();
        string details = "";
        if (coverage is { } counts)
        {
            string rendered = renderedSurfaces is int n
                ? $"{n:N0} of {counts.StaticDraws:N0} static surfaces rendered"
                : $"{counts.StaticDraws:N0} static surfaces with draw data";
            details = $"{world.Surfaces.Count:N0} world surfaces  •  {rendered}  •  {counts.LocalDraws:N0} local draws need transforms\n" +
                $"{counts.GroupedWithoutDraw:N0} grouped surfaces without draw data  •  {counts.Unresolved:N0} other unresolved surfaces\n\n";
        }
        var summary = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = details + $"{world.SurfaceGroups.Count:N0} groups  •  {world.SurfaceGroups.Sum(g => (long)g.SurfaceCount):N0} surface references  •  Ctrl+C copies selected rows."
        };
        dialog.Controls.Add(grid);
        dialog.Controls.Add(summary);
        ThemeManager.ApplyTheme(dialog);
        return dialog;
    }

    private bool MatchesEntityClass(MapEntity entity) => _entityClass.SelectedIndex <= 0 ||
        string.Equals(entity.ClassName, _entityClass.SelectedItem as string, StringComparison.OrdinalIgnoreCase);

    private void ClearEntity()
    {
        _selectedEntity = null;
        _preview?.ClearEntityMarker();
        _clearMarker.Visible = false;
    }
}
