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
    private (MapEntity Entity, Vector3 Position)? _selectedEntity;

    public WaWGraphicsWorldPreview(WaWGraphicsWorld world, WaWCollisionMap collision, byte[] zone,
        IReadOnlyList<MapEntity> entities, WaWNavigationGraph? navigation, IReadOnlyList<WaWPrimaryLight> primaryLights,
        IReadOnlyDictionary<string, WaWLightDefinition> lightDefinitions, Action<MapEntity, Vector3>? moveEntity,
        Func<WaWPrimaryLight, WaWPrimaryLight, WaWPrimaryLight> editLight,
        Func<int, int, bool, WaWNavigationGraph>? editLink)
    {
        _entities = entities;
        _moveEntity = moveEntity;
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
        var display = new PreviewSurfacePicker();
        var textures = new ToolStripCheckBox("Textures") { Checked = true };
        var bakedLighting = new ToolStripCheckBox("Baked lighting");
        var props = new ToolStripCheckBox("Props") { Checked = world.Models.Count > 0, Enabled = world.Models.Count > 0 };
        var routes = navigation?.Nodes.Any(node => node.HasPosition) == true ? new WaWNavigationOverlay(navigation) : null;
        var showNavigation = new ToolStripCheckBox("Navigation")
        {
            Available = routes != null,
            ToolTipText = "Show AI path nodes and links"
        };
        var linkPicker = new ToolStripComboBox
        {
            AccessibleName = "Outgoing navigation link", DropDownStyle = ComboBoxStyle.DropDownList,
            AutoSize = false, Width = 150, Available = false
        };
        var linkAction = new ToolStripButton("Remove link") { Available = false };
        var lights = new WaWLightOverlay(primaryLights, lightDefinitions);
        var showLights = new ToolStripCheckBox("Lights") { Available = lights.Count > 0 };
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
        var toolbar = new ToolStrip(views, fit, new ToolStripSeparator(), display, textures, bakedLighting, props,
            new ToolStripSeparator(), showNavigation, linkPicker, linkAction, _entityOverlay, _entityClass,
            _clearMarker, showLights, lightPicker, editLightButton)
        { GripStyle = ToolStripGripStyle.Hidden, LayoutStyle = ToolStripLayoutStyle.Flow };
        var status = new StatusStrip { SizingGrip = false };
        var counts = new ToolStripStatusLabel();
        status.Items.Add(counts);
        var controls = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleRight };
        status.Items.Add(controls);
        Controls.Add(host);
        Controls.Add(toolbar);
        Controls.Add(status);

        ModelTextureMapping? mapping = null;
        var lightmapTextures = world.Lightmaps.Select(atlas => atlas.DecodePreview(zone)).ToArray();
        var triangleLightmaps = Array.ConvertAll(mesh.LightmapIndices, index => index >= 0 ? lightmapTextures[index] : null);
        var lightmapMapping = triangleLightmaps.Any(texture => texture != null)
            ? new ModelTextureMapping(mesh.LightmapCoordinates, triangleLightmaps) : null;
        bakedLighting.Checked = lightmapMapping != null || world.HasLightGrid;
        ModelBakedLighting? modelLighting = null;
        WaWWorldMesh? propMesh = null;
        string geometryCounts = "";
        var decoded = new Dictionary<WaWModelImage, WaWModelTexture?>();
        var focusBounds = collision.ReadDryMeshBounds(zone);
        LoadGeometry();

        props.CheckedChanged += (_, _) => LoadGeometry();
        views.SelectedIndexChanged += (_, _) =>
        {
            if (views.SelectedIndex is >= 0 and <= 3)
                _preview?.SetView(views.SelectedIndex);
            _preview?.Focus();
        };
        fit.Click += (_, _) => { _preview?.Fit(); _preview?.Focus(); };
        display.SelectedIndexChanged += (_, _) => ApplyDisplayMode();
        textures.CheckedChanged += (_, _) => _preview?.SetTextures(textures.Checked ? mapping : null);
        bakedLighting.CheckedChanged += (_, _) => ApplyLighting();
        showNavigation.CheckedChanged += (_, _) =>
        {
            _preview?.SetNavigationOverlay(showNavigation.Checked ? routes : null);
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
        showLights.CheckedChanged += (_, _) =>
        {
            _preview?.SetLightOverlay(showLights.Checked ? lights : null);
            lightPicker.Available = showLights.Checked;
            RefreshLightDetails();
        };
        lightPicker.SelectedIndexChanged += (_, _) =>
            _preview?.SelectLight(lightPicker.SelectedIndex > 0 ? lightPicker.SelectedIndex - 1 : null);
        editLightButton.Click += (_, _) =>
        {
            if (lights.SelectedIndex is not int index)
                return;
            using var dialog = new WaWLightEditDialog(lights[index], editLight);
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                lights.Update(index, dialog.EditedLight);
                RefreshLightDetails();
                _preview?.Invalidate();
            }
        };
        _entityOverlay.CheckedChanged += (_, _) => RefreshEntities();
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
            counts.Text = showNavigation.Checked && (routes?.SelectedIndex.HasValue == true || !showLights.Checked)
                ? routes?.Status
                : showLights.Checked ? $"{lights.Count} primary lights  •  Click a light or choose it from the list" : geometryCounts;
            controls.Text = showLights.Checked && lights.SelectedIndex.HasValue
                ? "Esc: clear light"
                : showNavigation.Checked && routes?.SelectedIndex.HasValue == true
                ? "Orange arrows: one-way  •  Esc: clear node"
                : (_entityOverlay.Checked || _selectedEntity.HasValue ? "Drag marker: move entity  •  " : "") +
                    "Left drag: pan  •  Right drag: orbit  •  Wheel: zoom";
        }

        void RefreshLightDetails()
        {
            lightPicker.SelectedIndex = lights.SelectedIndex.GetValueOrDefault(-1) + 1;
            lightDetails.Text = showLights.Checked ? lights.Details : "";
            lightDetails.Visible = lightDetails.Text.Length > 0;
            editLightButton.Available = showLights.Checked && lights.SelectedIndex is int index && lights[index].Type is >= 1 and <= 3;
            UpdateControls();
        }

        void RefreshNavigationDetails(int selection = 0)
        {
            linkPicker.Items.Clear();
            if (showNavigation.Checked && navigation != null && routes?.SelectedIndex is int node && editLink != null)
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

        void ApplyDisplayMode()
        {
            bool shaded = display.Mode == SurfaceMode.Shaded;
            textures.Enabled = shaded && mapping != null;
            bakedLighting.Enabled = shaded && (lightmapMapping != null || modelLighting != null);
            _preview?.SetSurfaceMode(display.Mode);
        }

        void ApplyLighting() => _preview?.SetBakedLighting(bakedLighting.Checked ? lightmapMapping : null,
            bakedLighting.Checked ? modelLighting : null);

        void LoadGeometry()
        {
            var positions = mesh.Positions;
            var indices = mesh.Indices;
            var coordinates = mesh.Coordinates;
            var images = mesh.Textures;
            int propCount = 0;
            modelLighting = null;
            if (props.Checked)
            {
                propMesh ??= world.ReadPlacedModels(zone);
                positions = [.. mesh.Positions, .. propMesh.Positions];
                indices = [.. mesh.Indices, .. propMesh.Indices.Select(index => index + mesh.Positions.Length)];
                coordinates = [.. mesh.Coordinates, .. propMesh.Coordinates];
                images = [.. mesh.Textures, .. propMesh.Textures];
                propCount = propMesh.InstanceCount;
                if (propMesh.BakedTriangleLighting.Any(color => color != 0))
                    modelLighting = new ModelBakedLighting(mesh.Indices.Length / 3, propMesh.BakedTriangleLighting);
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

            int view = views.SelectedIndex is >= 0 and <= 3 ? views.SelectedIndex : 3;
            views.SelectedIndex = view;
            _preview?.Dispose();
            _preview = new CollisionPreview(positions, indices, [], focusBounds: focusBounds, interactiveRendering: true)
            { Dock = DockStyle.Fill };
            ApplyDisplayMode();
            _preview.SetTextures(textures.Checked ? mapping : null);
            ApplyLighting();
            _preview.SetView(view);
            _preview.OrbitChanged += (_, _) => views.SelectedIndex = 4;
            _preview.SetNavigationOverlay(showNavigation.Checked ? routes : null);
            _preview.NavigationSelectionChanged += (_, _) => RefreshNavigationDetails();
            _preview.SetLightOverlay(showLights.Checked ? lights : null);
            _preview.LightSelectionChanged += (_, _) => RefreshLightDetails();
            if (_moveEntity != null)
                _preview.SelectEntityLocation = index => ShowEntity(_visibleEntities[index], center: false);
            host.Controls.Add(_preview);
            _preview.BringToFront();
            if (_selectedEntity is { } selected)
                ShowEntity(selected.Entity);
            RefreshEntities();
            geometryCounts = $"{mesh.SurfaceCount:N0} world surfaces  •  {propCount:N0} props  •  {indices.Length / 3:N0} triangles";
            UpdateControls();
        }

        _entityOverlay.CheckedChanged += (_, _) => UpdateControls();
        _clearMarker.VisibleChanged += (_, _) => UpdateControls();
        UpdateControls();
    }

    public bool ShowEntity(MapEntity entity, bool center = true)
    {
        if (_preview == null || _moveEntity == null || !entity.TryGetOrigin(out var position))
            return false;

        _selectedEntity = (entity, position);
        _preview.ShowEntity(position, entity.DisplayName, moved =>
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

    private bool MatchesEntityClass(MapEntity entity) => _entityClass.SelectedIndex <= 0 ||
        string.Equals(entity.ClassName, _entityClass.SelectedItem as string, StringComparison.OrdinalIgnoreCase);

    private void ClearEntity()
    {
        _selectedEntity = null;
        _preview?.ClearEntityMarker();
        _clearMarker.Visible = false;
    }
}
