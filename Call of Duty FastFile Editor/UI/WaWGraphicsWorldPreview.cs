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
    private bool _unavailable;
    private readonly CancellationTokenSource _loading = new();
    private (MapEntity Entity, Vector3 Position)? _selectedEntity;

    public WaWGraphicsWorldPreview(WaWGraphicsWorld world, WaWCollisionMap collision, byte[] zone,
        IReadOnlyList<MapEntity> entities, WaWNavigationGraph? navigation, IReadOnlyList<WaWPrimaryLight> primaryLights,
        IReadOnlyDictionary<string, WaWLightDefinition> lightDefinitions, Action<MapEntity, Vector3>? moveEntity,
        Func<WaWPrimaryLight, WaWPrimaryLight, WaWPrimaryLight> editLight,
        Func<int, int, bool, WaWNavigationGraph>? editLink)
    {
        _entities = entities;
        _moveEntity = moveEntity;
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
        ModelTextureMapping? lightmapMapping = null;
        ModelBakedLighting? modelLighting = null;
        string geometryCounts = "";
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

        async Task LoadGeometryAsync(CancellationToken token)
        {
            try
            {
                var data = await Task.Run(() => PrepareMap(world, collision, zone, token), token);
                if (token.IsCancellationRequested) return;
                if (data == null)
                {
                    _unavailable = true;
                    loading.Text = "No verified render geometry is available for this map.";
                    return;
                }

                ShowMap(data);
                loading.Dispose();
                toolbar.Enabled = true;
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

        void ShowMap(PreparedMap data)
        {
            mapping = data.Textures;
            lightmapMapping = data.Lightmaps;
            modelLighting = data.Lighting;
            bakedLighting.Checked = lightmapMapping != null || world.HasLightGrid;
            int view = views.SelectedIndex is >= 0 and <= 3 ? views.SelectedIndex : 3;
            views.SelectedIndex = view;
            _preview = new CollisionPreview(data.Positions, data.AllIndices, [], focusBounds: data.Bounds, interactiveRendering: true)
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
            props.CheckedChanged += (_, _) =>
            {
                _preview.SetTriangles(props.Checked ? data.AllIndices : data.WorldIndices, [], refit: false);
                UpdateCounts();
            };
            UpdateCounts();

            void UpdateCounts()
            {
                int propCount = props.Checked ? data.PropCount : 0;
                int triangles = (props.Checked ? data.AllIndices : data.WorldIndices).Length / 3;
                geometryCounts = $"{data.SurfaceCount:N0} world surfaces  •  {propCount:N0} props  •  {triangles:N0} triangles";
                UpdateControls();
            }
        }

        _entityOverlay.CheckedChanged += (_, _) => UpdateControls();
        _clearMarker.VisibleChanged += (_, _) => UpdateControls();
        UpdateControls();
        _ = LoadGeometryAsync(_loading.Token);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_loading.IsCancellationRequested)
        {
            _loading.Cancel();
            _loading.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed record PreparedMap(Vector3[] Positions, int[] WorldIndices, int[] AllIndices,
        ModelTextureMapping? Textures, ModelTextureMapping? Lightmaps, ModelBakedLighting? Lighting,
        (Vector3 Min, Vector3 Max)? Bounds, int SurfaceCount, int PropCount);

    private static PreparedMap? PrepareMap(WaWGraphicsWorld world, WaWCollisionMap collision, byte[] zone,
        CancellationToken token)
    {
        var mesh = world.ReadMesh(zone, token);
        if (mesh == null) return null;
        var bounds = collision.ReadDryMeshBounds(zone);
        var atlases = world.Lightmaps.Select(atlas =>
        {
            token.ThrowIfCancellationRequested();
            return atlas.DecodePreview(zone);
        }).ToArray();
        var lightmaps = Array.ConvertAll(mesh.LightmapIndices, index => index >= 0 ? atlases[index] : null);
        var positions = mesh.Positions;
        var coordinates = mesh.Coordinates;
        var indices = mesh.Indices;
        ModelBakedLighting? lighting = null;
        var props = world.ReadPlacedModels(zone, token);
        if (props.Indices.Length > 0)
        {
            // World triangles stay first so the same UVs, lights and textures work with props hidden.
            positions = [.. mesh.Positions, .. props.Positions];
            coordinates = [.. mesh.Coordinates, .. props.Coordinates];
            indices = new int[mesh.Indices.Length + props.Indices.Length];
            mesh.Indices.CopyTo(indices, 0);
            for (int i = 0; i < props.Indices.Length; i++)
                indices[mesh.Indices.Length + i] = props.Indices[i] + mesh.Positions.Length;
            if (props.BakedTriangleLighting.Any(color => color != 0))
                lighting = new ModelBakedLighting(mesh.Indices.Length / 3, props.BakedTriangleLighting);
        }

        var decoded = new Dictionary<WaWModelImage, WaWModelTexture?>();
        var textures = new WaWModelTexture?[indices.Length / 3];
        Decode(mesh.Textures, 0);
        Decode(props.Textures, mesh.Indices.Length / 3);
        return new PreparedMap(positions, mesh.Indices, indices,
            textures.Any(t => t != null) ? new ModelTextureMapping(coordinates, textures) : null,
            lightmaps.Any(t => t != null) ? new ModelTextureMapping(mesh.LightmapCoordinates, lightmaps) : null,
            lighting, bounds, mesh.SurfaceCount, props.InstanceCount);

        void Decode(WaWModelImage?[] images, int start)
        {
            for (int i = 0; i < images.Length; i++)
            {
                if (images[i] is not { } image) continue;
                if (!decoded.TryGetValue(image, out var texture))
                {
                    token.ThrowIfCancellationRequested();
                    decoded.Add(image, texture = image.DecodeBaseMip(zone));
                }
                textures[start + i] = texture;
            }
        }
    }

    public bool ShowEntity(MapEntity entity, bool center = true)
    {
        if (_unavailable || _moveEntity == null || !entity.TryGetOrigin(out var position))
            return false;

        _selectedEntity = (entity, position);
        if (_preview == null) return true; // Center the marker once the map finishes loading.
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
