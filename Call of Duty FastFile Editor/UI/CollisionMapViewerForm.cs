using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Numerics;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class CollisionMapViewerForm : Form
{
    public CollisionMapViewerForm(WaWAssetRange asset, byte[] zone)
        : this(asset.CollisionMap.GetValueOrDefault(), zone, asset.Name ?? $"0x{asset.StartOffset:X}") { }

    public CollisionMapViewerForm(ICollisionMapPreview map, byte[] zone, string name)
        : this(map, zone, name, null) { }

    public CollisionMapViewerForm(ICollisionMapPreview map, byte[] zone, string name, MapEntity? entity)
    {
        Text = $"Collision Data – {name}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1050, 730);
        MinimumSize = new Size(640, 400);

        var preview = new CollisionMapPreviewControl(map, zone, entity) { Dock = DockStyle.Fill };
        Controls.Add(preview);
        Shown += (_, _) =>
        {
            if (entity != null) preview.ShowEntity(entity, null);
            else preview.FocusViewport();
        };
    }
}

internal sealed class CollisionMapPreviewControl : UserControl
{
    internal enum SurfaceMode { MaterialColors, Shaded, Wireframe, Hidden }

    private static readonly Color[] MaterialPalette =
    [
        Color.FromArgb(219, 162, 99), Color.FromArgb(124, 182, 165), Color.FromArgb(166, 148, 207),
        Color.FromArgb(207, 129, 116), Color.FromArgb(116, 165, 209), Color.FromArgb(174, 182, 115),
        Color.FromArgb(208, 153, 185), Color.FromArgb(127, 181, 203), Color.FromArgb(179, 160, 132),
        Color.FromArgb(222, 181, 124), Color.FromArgb(154, 182, 151), Color.FromArgb(173, 160, 196)
    ];

    private readonly CollisionPreview _preview;
    private Action? _refreshMarker;
    private readonly ToolStrip _toolbar;
    private readonly ToolStripButton _clearEntityMarker = new("Clear marker") { Visible = false };
    private readonly ToolStripStatusLabel _controlsHint = new()
    {
        Spring = true, TextAlign = ContentAlignment.MiddleRight
    };
    private const string CameraControls = "Left drag: pan  •  Right drag: orbit  •  Wheel: zoom  •  Arrows: X/Y";

    public CollisionMapPreviewControl(WaWAssetRange asset, byte[] zone)
        : this(asset.CollisionMap.GetValueOrDefault(), zone) { }

    public CollisionMapPreviewControl(ICollisionMapPreview map, byte[] zone, MapEntity? entity = null)
    {
        bool hasGeometry = map.TryReadGeometry(zone, out var vertices, out var storedIndices, out var brushes);
        int[] indices = Array.ConvertAll(storedIndices, index => (int)index);
        int[] assignments = map.ReadTriangleMaterialIndices(zone);
        var materials = map.ReadMaterials(zone);
        int[] choices = assignments.Where(index => index >= 0 && index < materials.Length).Distinct()
            .OrderBy(index => materials[index].Name, StringComparer.OrdinalIgnoreCase).ToArray();
        bool hasMaterialColors = assignments.Length == indices.Length / 3 && choices.Length > 0;
        var preview = new CollisionPreview(vertices, indices, brushes) { Dock = DockStyle.Fill };
        _preview = preview;
        var views = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Viewing angle" };
        views.Items.AddRange(["Top (XY)", "Front (XZ)", "Side (YZ)", "Isometric", "Free orbit"]);
        views.SelectedIndex = 3;
        views.SelectedIndexChanged += (_, _) =>
        {
            if (views.SelectedIndex is >= 0 and <= 3)
                preview.SetView(views.SelectedIndex);
            preview.Focus();
        };
        preview.OrbitChanged += (_, _) => views.SelectedIndex = 4;
        var fit = new ToolStripButton("Fit");
        fit.Click += (_, _) => { preview.Fit(); preview.Focus(); };
        var surface = new ToolStripComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Collision surface view", Enabled = indices.Length > 0
        };
        if (hasMaterialColors)
            surface.Items.Add("Material colors");
        surface.Items.AddRange(["Shaded geometry", "Wireframe", "Hide triangles"]);
        surface.SelectedIndex = indices.Length == 0 ? surface.Items.Count - 1 : 0;
        SurfaceMode CurrentSurfaceMode() => (SurfaceMode)(surface.SelectedIndex + (hasMaterialColors ? 0 : 1));
        preview.SetSurfaceMode(CurrentSurfaceMode());
        surface.SelectedIndexChanged += (_, _) => { preview.SetSurfaceMode(CurrentSurfaceMode()); preview.Focus(); };
        var bounds = new ToolStripCheckBox("Brush bounds")
        {
            Checked = indices.Length == 0, Enabled = brushes.Length > 0
        };
        if (map is not FastFileLib.Iw4.CollisionMap)
            bounds.CheckedChanged += (_, _) => preview.ShowBrushes(bounds.Checked);
        preview.ShowBrushes(bounds.Checked);
        preview.Fit();
        var toolbar = _toolbar = new ToolStrip(views, fit, new ToolStripSeparator(), surface, bounds)
        { GripStyle = ToolStripGripStyle.Hidden, LayoutStyle = ToolStripLayoutStyle.Flow };
        if (map is FastFileLib.Iw4.CollisionMap collision)
        {
            var boxes = collision.StaticInstances.Where(m => m.HasBounds)
                .Select(m => (m.Center - m.HalfSize, m.Center + m.HalfSize)).ToArray();
            var models = new ToolStripCheckBox($"Static bounds ({boxes.Length:N0})");
            if (boxes.Length > 0) toolbar.Items.Add(models);
            var trigger = new ToolStripCheckBox("Trigger bounds");
            var hulls = new List<(Vector3, Vector3)>();
            if (entity != null && entity.TryGetOrigin(out var origin) &&
                !entity.Properties.ContainsKey("angles") && !entity.Properties.ContainsKey("angle") &&
                collision.FindTrigger(entity.Properties.GetValueOrDefault("model")) is { } model)
            {
                for (int i = 0; i < model.HullCount; i++)
                {
                    var hull = collision.Hulls[model.FirstHull + i];
                    var center = origin + hull.Center;
                    var half = hull.HalfSize;
                    if (float.IsFinite(center.LengthSquared()) && float.IsFinite(half.LengthSquared()) &&
                        half.X >= 0 && half.Y >= 0 && half.Z >= 0) hulls.Add((center - half, center + half));
                }
                if (hulls.Count > 0)
                {
                    trigger.Text = $"Trigger bounds ({hulls.Count})";
                    trigger.Checked = true;
                    toolbar.Items.Add(trigger);
                    trigger.CheckedChanged += (_, _) => UpdateBounds();
                    UpdateBounds();
                }
            }
            bounds.CheckedChanged += (_, _) => UpdateBounds();
            models.CheckedChanged += (_, _) => UpdateBounds();

            void UpdateBounds()
            {
                var selected = new List<(Vector3, Vector3)>();
                if (bounds.Checked) selected.AddRange(brushes);
                if (models.Checked) selected.AddRange(boxes);
                if (trigger.Checked) selected.AddRange(hulls);
                preview.SetBrushBounds(selected.ToArray());
                preview.ShowBrushes(selected.Count > 0);
            }
        }
        var status = new StatusStrip { SizingGrip = false };
        var counts = new ToolStripStatusLabel(hasGeometry
            ? $"{map.TriangleCount:N0} triangles  •  {map.BrushCount:N0} brushes  •  {map.StaticModelCount:N0} static models"
            : "Geometry could not be read from the zone.");
        status.Items.Add(counts);
        _controlsHint.Text = CameraControls;
        status.Items.Add(_controlsHint);

        if (hasMaterialColors)
        {
            int[] palette = materials.Select(material => ColorForMaterial(material.Name).ToArgb()).ToArray();
            int[] triangleColors = Array.ConvertAll(assignments, index => (uint)index < palette.Length ? palette[index] : 0);
            var picker = new ToolStripComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Collision material",
                AutoSize = false, Width = 260, DropDownWidth = 400, MaxDropDownItems = 20
            };
            picker.Items.Add("All materials");
            foreach (int index in choices)
                picker.Items.Add($"{materials[index].Name} [{index}]");
            picker.SelectedIndex = 0;
            bool hasWater = choices.Any(index => materials[index].IsWater);
            var water = new ToolStripCheckBox("Water")
            {
                ToolTipText = "Show water collision surfaces",
                Visible = hasWater
            };
            toolbar.Items.Add(new ToolStripSeparator());
            toolbar.Items.Add(new ToolStripLabel("Collision material"));
            toolbar.Items.Add(picker);
            toolbar.Items.Add(water);
            string totals = counts.Text ?? string.Empty;
            picker.SelectedIndexChanged += (_, _) => ApplyMaterialFilter();
            water.CheckedChanged += (_, _) => ApplyMaterialFilter();
            ApplyMaterialFilter();

            void ApplyMaterialFilter()
            {
                int material = picker.SelectedIndex > 0 ? choices[picker.SelectedIndex - 1] : -1;
                bool hideWater = hasWater && !water.Checked;
                if (material < 0 && !hideWater)
                {
                    preview.SetTriangles(indices, triangleColors, refit: true);
                    counts.Text = totals;
                    return;
                }

                bool Include(int index) => material >= 0 ? index == material :
                    index < 0 || index >= materials.Length || !materials[index].IsWater;
                var selectedColors = new int[assignments.Count(Include)];
                var selected = new int[selectedColors.Length * 3];
                int next = 0;
                for (int triangle = 0; triangle < assignments.Length; triangle++)
                {
                    if (!Include(assignments[triangle]))
                        continue;
                    indices.AsSpan(triangle * 3, 3).CopyTo(selected.AsSpan(next));
                    selectedColors[next / 3] = triangleColors[triangle];
                    next += 3;
                }
                if (CurrentSurfaceMode() == SurfaceMode.Hidden)
                    surface.SelectedIndex = 0;
                preview.SetTriangles(selected, selectedColors, refit: true);
                string filter = material >= 0 ? materials[material].Name : "Water hidden";
                counts.Text = $"{selected.Length / 3:N0} of {map.TriangleCount:N0} triangles  •  {filter}";
            }
        }

        _clearEntityMarker.Click += (_, _) =>
        {
            preview.ClearEntityMarker();
            _refreshMarker = null;
            _clearEntityMarker.Visible = false;
            _controlsHint.Text = CameraControls;
            FocusViewport();
        };
        toolbar.Items.Add(_clearEntityMarker);
        Controls.Add(preview);
        Controls.Add(toolbar);
        Controls.Add(status);
    }

    public void FocusViewport() => _preview.Focus();

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && (_preview.Clips?.Dragging == true || _preview.InFirstPerson))
        {
            _preview.EscapeFirstPerson();
            _preview.Focus();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    public void EnablePlayerClips(WaWCollisionMap map, byte[] zone, Func<WaWPlayerClip, WaWClipState> read,
        Action<WaWPlayerClip, WaWClipState> stage)
    {
        if (map.BrushCount == 0 || !_preview.HasBrushes) return;
        var toggle = new ToolStripCheckBox("Player clips") { ToolTipText = "Inspect and change invisible barriers that block players" };
        _toolbar.Items.Add(toggle);
        var clips = _preview.BindPlayerClips(zone, map, read);
        WaWClipInspector? inspector = null;
        toggle.CheckedChanged += (_, _) =>
        {
            if (inspector == null)
            {
                inspector = new WaWClipInspector(clips.Value, read, stage, _preview);
                Controls.Add(inspector);
                Controls.SetChildIndex(inspector, 1);
                ThemeManager.ApplyTheme(inspector);
            }
            if (!toggle.Checked) _preview.SuspendCamera();
            inspector.Visible = toggle.Checked;
            _preview.SetClips(toggle.Checked ? inspector : null);
            FocusViewport();
            _preview.Invalidate();
        };
    }

    public void RefreshEdits()
    {
        _preview.RefreshClips();
        _refreshMarker?.Invoke();
    }

    public void ShowEntity(MapEntity entity, Action<Vector3>? moveEntity)
    {
        if (!entity.TryGetOrigin(out var position)) return;
        _preview.ShowEntity(position, entity.DisplayName, moveEntity);
        _refreshMarker = () =>
        {
            if (entity.TryGetOrigin(out var current))
                _preview.ShowEntity(current, entity.DisplayName, moveEntity, center: false);
        };
        _clearEntityMarker.Visible = true;
        _controlsHint.Text = moveEntity == null ? "Read-only marker  •  Right drag to orbit  •  Wheel to zoom"
            : "Drag marker to move  •  File → Save to keep changes  •  Right drag: orbit  •  Wheel: zoom";
        FocusViewport();
    }

    internal static Color ColorForMaterial(string name)
    {
        uint value = 0;
        foreach (char character in name)
            value = unchecked(value * 31 + char.ToUpperInvariant(character));
        return MaterialPalette[value % MaterialPalette.Length];
    }

    internal sealed class CollisionPreview : Control
    {
        private const int MarkerRadius = 8;
        private Vector3[] _vertices;
        private int[] _indices;
        private int[] _triangleColors = [];
        private (Vector3 Minimum, Vector3 Maximum)[] _brushes;
        private CollisionSurfaceRenderer _surface;
        private readonly GpuPreviewRenderer _gpu = new();
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public WaWCollisionLayer? CollisionLayer { get; set; }
        private string? _backend;
        public event Action<string>? RendererChanged;
        public string? RendererFailure => _gpu.Failure;
        public bool HardwareActive => _backend != null && RendererFailure == null;
        private FirstPersonCamera? _firstPerson;
        private bool _showShadows = true, _showFog = true, _animateWater;
        private float _waterTime;
        public bool InFirstPerson => _firstPerson != null;
        public FirstPersonCamera? FirstPerson => _firstPerson;
        public string MovementHint => (_firstPerson?.Walking == true
            ? "  •  WASD walk  •  Player collision on" : "  •  WASD fly  •  Q / E down / up") +
            "  •  Wheel speed  •  Shift faster  •  Home reset";
        public event Action? FirstPersonChanged;
        public event Action? CameraControlsChanged;
        public event Action? WalkHitChanged;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Func<WaWMapScene>? PropScene { get; set; }
        public event Action<WaWPropPlacement?>? PropSelected;
        public WaWPropGizmo Gizmo { get; } = new();
        public PreviewHighlight SelectedRange => _highlight;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public WaWCollisionTriangle[] PropCollision { get; set; } = [];
        private float DpiScale => DeviceDpi / 96f;
        private bool _positionsChanged;
        private PreviewHighlight _highlight;
        public bool HasSelectedProp => _highlight.End > _highlight.Start;
        private readonly System.Windows.Forms.Timer _lookTimer = new() { Interval = 15 };
        private Point _returnCursor, _lookCenter;
        public bool MouseLook => _lookTimer.Enabled;
        private readonly System.Windows.Forms.Timer _cameraSettleTimer = new() { Interval = 120 };
        private readonly bool _asyncSoftware;
        private CollisionSurfaceRenderer? _interactiveSurface;
        private Vector3[] _projected;
        private (Vector2 Minimum, Vector2 Maximum)[] _projectedBrushes;
        private (Vector2 Minimum, Vector2 Maximum) _meshBounds;
        private (Vector2 Minimum, Vector2 Maximum) _brushBounds;
        private Vector2 _center;
        private Vector2 _extent = Vector2.One;
        private float _zoom = 1;
        private Vector2 _pan;
        private Point _dragPoint;
        private MouseButtons _dragButton;
        private bool _cameraDragging;
        private bool _projectionDirty;
        private SurfaceMode _surfaceMode;
        private float _yaw;
        private float _pitch;
        private Vector3 _right;
        private Vector3 _down;
        private Vector3 _depth;
        private float _pivotDepth;
        private float _meshDepth;
        private float _brushDepth;
        private bool _showBrushes;
        private (Vector3 Position, string Name)? _entityMarker;
        private Action<Vector3>? _moveEntity;
        private (Point Mouse, Vector3 Position)? _entityDragStart;
        private readonly WaWModelBone[] _bones;
        private readonly (Vector3 Min, Vector3 Max)? _focusBounds;
        private bool _showSkeleton;
        private ModelTextureMapping? _textures;
        private ModelTextureMapping? _lightmaps;
        private ModelBakedLighting? _modelLighting;
        private Vector3[] _entityLocations = [];
        private WaWNavigationOverlay? _navigation;
        private WaWLightOverlay? _lights;

        public event EventHandler? OrbitChanged;
        public event EventHandler? NavigationSelectionChanged;
        public event EventHandler? LightSelectionChanged;

        public CollisionPreview(Vector3[] vertices, int[] indices, (Vector3 Minimum, Vector3 Maximum)[] brushes,
            WaWModelBone[]? bones = null, (Vector3 Min, Vector3 Max)? focusBounds = null, bool interactiveRendering = false)
        {
            _vertices = vertices;
            _indices = indices;
            _brushes = brushes;
            _bones = bones ?? [];
            _focusBounds = focusBounds;
            _surface = new CollisionSurfaceRenderer(vertices.Length, highQuality: interactiveRendering);
            _projected = new Vector3[vertices.Length];
            _projectedBrushes = new (Vector2, Vector2)[brushes.Length];
            _asyncSoftware = interactiveRendering;
            _lookTimer.Tick += (_, _) => PollMouseLook();
            _cameraSettleTimer.Tick += (_, _) =>
            {
                _cameraSettleTimer.Stop();
                Invalidate();
            };
            DoubleBuffered = true;
            ResizeRedraw = true;
            TabStop = true;
            SetView(3);
        }

        public void SetSurfaceMode(SurfaceMode mode) { _surfaceMode = mode; Invalidate(); }
        private Action? _refreshBounds;
        public Lazy<IReadOnlyList<WaWPlayerClip>> BindPlayerClips(byte[] zone, WaWCollisionMap map,
            Func<WaWPlayerClip, WaWClipState> read)
        {
            var clips = new Lazy<IReadOnlyList<WaWPlayerClip>>(() => WaWPlayerClip.Read(zone, map));
            // The other section can resize a clip while only brush bounds are visible here.
            _refreshBounds = () =>
            {
                foreach (var clip in clips.Value) UpdateBrushBounds(clip.Index, read(clip));
            };
            VisibleChanged += (_, _) => { if (Visible && _showBrushes) _refreshBounds(); };
            if (_showBrushes) _refreshBounds();
            return clips;
        }

        public void RefreshClips()
        {
            if (Clips != null) Clips.ReloadClips();
            else if (_showBrushes) _refreshBounds?.Invoke();
            Invalidate();
        }

        public void ShowBrushes(bool value)
        {
            _showBrushes = value;
            if (value) _refreshBounds?.Invoke();
            Invalidate();
        }
        public void SetBrushBounds((Vector3 Minimum, Vector3 Maximum)[] brushes)
        {
            _brushes = brushes;
            _projectedBrushes = new (Vector2, Vector2)[brushes.Length];
            _projectionDirty = true;
        }
        public bool HasBrushes => _brushes.Length != 0;
        public void UpdateBrushBounds(int index, WaWClipState state)
        {
            if (_brushes[index] == (state.Minimum, state.Maximum)) return;
            _brushes[index] = (state.Minimum, state.Maximum);
            _projectionDirty = true;
        }
        public WaWClipInspector? Clips { get; private set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public WaWSpawnInspector? Spawns { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public WaWDoorInspector? Doors { get; set; }

        public void SetClips(WaWClipInspector? inspector)
        {
            Clips = inspector;
            if (InFirstPerson) CameraControlsChanged?.Invoke();
        }

        public void FocusClip(WaWClipState state)
        {
            Focus();
            if (_firstPerson != null)
            {
                _firstPerson.FocusClip(state, ClientSize);
                return;
            }
            var center = Project((state.Minimum + state.Maximum) * 0.5f);
            _center = Plane(center);
            _pivotDepth = center.Z;
            _pan = Vector2.Zero;
            float size = Math.Max(1, Vector3.Distance(state.Minimum, state.Maximum));
            _zoom = Math.Clamp(0.5f * Math.Min(Width, Height) * _zoom / (ViewScale * size), 0.1f, 32f);
            Invalidate();
        }
        public void ShowSkeleton(bool value) { _showSkeleton = value; Invalidate(); }
        public void SetTextures(ModelTextureMapping? textures) { _textures = textures; Invalidate(); }
        public void SetBakedLighting(ModelTextureMapping? lightmaps, ModelBakedLighting? modelLighting)
        {
            _lightmaps = lightmaps;
            _modelLighting = modelLighting;
            Invalidate();
        }
        private (Vector3 From, Vector3 To)[] _entityLinks = [];
        public void SetEntityLocations(Vector3[] locations, (Vector3, Vector3)[]? links = null)
        {
            _entityLocations = locations;
            _entityLinks = links ?? [];
            Invalidate();
        }
        public void SetNavigationOverlay(WaWNavigationOverlay? navigation) { _navigation = navigation; Invalidate(); }
        public void SetLightOverlay(WaWLightOverlay? lights) { _lights = lights; Invalidate(); }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Func<int, bool>? SelectEntityLocation { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Action? ActivateEntityMarker { get; set; }

        public void ShowEntity(Vector3 position, string name, Action<Vector3>? moveEntity, bool center = true)
        {
            if (center) CenterOn(position);
            FinishEntityDrag(commit: false);
            _entityMarker = (position, name);
            _moveEntity = moveEntity;
            Invalidate();
        }

        public void CenterOn(Vector3 position)
        {
            ExitFirstPerson();
            Vector3 projected = Project(position);
            _center = Plane(projected);
            _pivotDepth = projected.Z;
            _pan = Vector2.Zero;
            Invalidate();
        }

        public void ClearEntityMarker()
        {
            FinishEntityDrag(commit: false);
            _entityMarker = null;
            _moveEntity = null;
            Cursor = Cursors.Default;
            Invalidate();
        }

        // A different display LOD changes both buffer sizes. Keep the camera and overlays.
        public void ReplaceGeometry(Vector3[] positions, int[] indices)
        {
            if (positions.Length != _vertices.Length)
            {
                var projected = new Vector3[positions.Length];
                var surface = new CollisionSurfaceRenderer(positions.Length, highQuality: _asyncSoftware);
                _surface.Dispose();
                _interactiveSurface?.Dispose();
                _interactiveSurface = null;
                _surface = surface;
                _projected = projected;
                _vertices = positions;
            }
            SetPositions(positions);
            SetTriangles(indices, [], refit: false);
        }

        public void SetPositions(Vector3[] positions)
        {
            if (positions.Length != _vertices.Length) throw new ArgumentException("Vertex count changed.", nameof(positions));
            _vertices = positions;
            _positionsChanged = true;
            _projectionDirty = true;
            _surface.InvalidateProjection();
            _interactiveSurface?.InvalidateProjection();
            Invalidate();
        }

        public void SetTriangles(int[] indices, int[] colors, bool refit = true)
        {
            _indices = indices;
            _triangleColors = colors;
            if (refit) Fit();
            else Invalidate();
        }

        public void EnterFirstPerson(FirstPersonCamera camera)
        {
            FinishEntityDrag(commit: false);
            ReleaseMouseLook();
            _firstPerson?.Dispose();
            _firstPerson = camera;
            camera.ModeChanged += () => CameraControlsChanged?.Invoke();
            camera.HitChanged += () => WalkHitChanged?.Invoke();
            Cursor = Cursors.Hand;
            FirstPersonChanged?.Invoke();
            Focus();
            Invalidate();
        }

        public void ExitFirstPerson()
        {
            if (_firstPerson == null) return;
            ReleaseMouseLook();
            _firstPerson.Dispose();
            _firstPerson = null;
            _dragButton = MouseButtons.None;
            _cameraDragging = false;
            Capture = false;
            Cursor = Cursors.Default;
            FirstPersonChanged?.Invoke();
            Invalidate();
        }

        private void StartMouseLook()
        {
            if (!Focused || !Visible || !InFirstPerson || MouseLook || FindForm() != Form.ActiveForm) return;
            var bounds = RectangleToScreen(ClientRectangle);
            bounds.Intersect(Screen.FromControl(this).Bounds);
            if (bounds.Width < 2 || bounds.Height < 2) return;
            _returnCursor = Cursor.Position;
            _lookCenter = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            Cursor.Position = _lookCenter;
            Cursor.Hide();
            _lookTimer.Start();
            CameraControlsChanged?.Invoke();
        }

        // Sample once per tick so queued mouse moves from re-centering never turn the camera.
        private void PollMouseLook()
        {
            if (!Focused || !Visible || FindForm() != Form.ActiveForm || !ClientRectangle.Contains(PointToClient(_lookCenter)))
            {
                SuspendCamera();
                return;
            }
            var point = Cursor.Position;
            if (point == _lookCenter) return;
            Cursor.Position = _lookCenter;
            _firstPerson?.Look(new Vector2(point.X - _lookCenter.X, point.Y - _lookCenter.Y));
        }

        private void ReleaseMouseLook(bool restorePosition = true)
        {
            if (!MouseLook) return;
            _lookTimer.Stop();
            Cursor.Show();
            if (restorePosition && Focused && Visible && FindForm() == Form.ActiveForm)
                Cursor.Position = _returnCursor;
            if (!Disposing) CameraControlsChanged?.Invoke();
        }

        public void SuspendCamera()
        {
            CancelPropDrag();
            CancelClipDrag();
            if (_firstPerson == null) return;
            ReleaseMouseLook(restorePosition: false);
            _firstPerson.Stop();
            _dragButton = MouseButtons.None;
            _cameraDragging = false;
            Capture = false;
        }

        private void CancelClipDrag()
        {
            if (Clips?.Dragging != true) return;
            Clips.FinishDrag(cancel: true);
            Capture = false;
            Cursor = Cursors.Default;
        }

        public void EscapeFirstPerson()
        {
            if (Clips?.Dragging == true) CancelClipDrag();
            else if (MouseLook) ReleaseMouseLook();
            else ExitFirstPerson();
        }

        public void RefreshCamera()
        {
            DeferFullResolution();
            Invalidate();
        }

        public void Fit()
        {
            if (_firstPerson != null)
            {
                _firstPerson.Reset();
                return;
            }
            Vector2 min = new(float.PositiveInfinity);
            Vector2 max = new(float.NegativeInfinity);
            bool hasMesh = _surfaceMode != SurfaceMode.Hidden && _indices.Length > 0;
            UpdateProjectedGeometry();
            if (hasMesh)
            {
                UpdateMeshBounds();
                min = _meshBounds.Minimum;
                max = _meshBounds.Maximum;
            }
            if (_showBrushes && _brushes.Length > 0)
            {
                min = Vector2.Min(min, _brushBounds.Minimum);
                max = Vector2.Max(max, _brushBounds.Maximum);
            }
            if (!hasMesh && _showSkeleton)
            {
                foreach (var bone in _bones)
                {
                    if (bone.Position is not { } position)
                        continue;
                    Vector2 projected = Plane(Project(position));
                    min = Vector2.Min(min, projected);
                    max = Vector2.Max(max, projected);
                }
            }
            float focusDepth = hasMesh ? _meshDepth : _brushDepth;
            if (_focusBounds is { } bounds && (!IsFinite(min) || !IsFinite(max)))
            {
                min = new Vector2(float.PositiveInfinity);
                max = new Vector2(float.NegativeInfinity);
                for (int corner = 0; corner < 8; corner++)
                {
                    var point = Plane(Project(new Vector3((corner & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                        (corner & 2) == 0 ? bounds.Min.Y : bounds.Max.Y, (corner & 4) == 0 ? bounds.Min.Z : bounds.Max.Z)));
                    min = Vector2.Min(min, point);
                    max = Vector2.Max(max, point);
                }
                focusDepth = Project(bounds.Min / 2 + bounds.Max / 2).Z;
            }
            Vector2 size = max - min;
            if (IsFinite(size))
            {
                _center = min / 2 + max / 2;
                _extent = Vector2.Max(_focusBounds != null ? size * 1.05f : size, Vector2.One);
                _pivotDepth = focusDepth;
            }
            _zoom = 1;
            _pan = Vector2.Zero;
            Invalidate();
        }

        public void SetView(int view)
        {
            (_yaw, _pitch) = view switch
            {
                0 => (-MathF.PI / 2, MathF.PI / 2),
                1 => (-MathF.PI / 2, 0),
                2 => (0, 0),
                _ => (-MathF.PI / 4, MathF.Asin(1 / MathF.Sqrt(3)))
            };
            UpdateProjection();
            Fit();
        }

        private void UpdateProjection()
        {
            var (sinYaw, cosYaw) = MathF.SinCos(_yaw);
            var (sinPitch, cosPitch) = MathF.SinCos(_pitch);
            if (_yaw == -MathF.PI / 2)
                cosYaw = 0;
            if (MathF.Abs(_pitch) == MathF.PI / 2)
                cosPitch = 0;
            _right = new Vector3(-sinYaw, cosYaw, 0);
            _down = new Vector3(cosYaw * sinPitch, sinYaw * sinPitch, -cosPitch);
            _depth = new Vector3(cosYaw * cosPitch, sinYaw * cosPitch, sinPitch);
            _projectionDirty = true;
            _surface.InvalidateProjection();
            _interactiveSurface?.InvalidateProjection();
        }

        private void UpdateProjectedGeometry()
        {
            if (!_projectionDirty)
                return;
            _projectionDirty = false;
            var min = new Vector2(float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity);
            float near = float.NegativeInfinity, far = float.PositiveInfinity;
            for (int i = 0; i < _vertices.Length; i++)
                _projected[i] = Project(_vertices[i]);

            for (int i = 0; i < _brushes.Length; i++)
            {
                var (low, high) = _brushes[i];
                if (!(low.X <= high.X && low.Y <= high.Y && low.Z <= high.Z))
                    continue;
                var boundsMin = new Vector2(float.PositiveInfinity);
                var boundsMax = new Vector2(float.NegativeInfinity);
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 projected = Project(new Vector3((corner & 1) == 0 ? low.X : high.X,
                        (corner & 2) == 0 ? low.Y : high.Y, (corner & 4) == 0 ? low.Z : high.Z));
                    Vector2 point = Plane(projected);
                    boundsMin = Vector2.Min(boundsMin, point);
                    boundsMax = Vector2.Max(boundsMax, point);
                    if (float.IsFinite(projected.Z))
                    {
                        near = Math.Max(near, projected.Z);
                        far = Math.Min(far, projected.Z);
                    }
                }
                _projectedBrushes[i] = (boundsMin, boundsMax);
                Include(boundsMin);
                Include(boundsMax);
            }

            _brushBounds = (min, max);
            _brushDepth = near >= far ? near / 2 + far / 2 : 0;

            void Include(Vector2 point)
            {
                if (!IsFinite(point))
                    return;
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
        }

        private void UpdateMeshBounds()
        {
            Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
            float near = float.NegativeInfinity, far = float.PositiveInfinity;
            // Fit the projected terrain itself. Ignore distant scenery outside the
            // playable area, allowing some room for props and shoreline.
            Vector2 lower = new(float.NegativeInfinity), upper = new(float.PositiveInfinity);
            if (_focusBounds is { } bounds)
            {
                Vector2 margin = Plane(bounds.Max - bounds.Min) * 0.1f;
                lower = Plane(bounds.Min) - margin;
                upper = Plane(bounds.Max) + margin;
            }
            foreach (int index in _indices)
            {
                if (index >= _projected.Length || !IsFinite(Plane(_projected[index])))
                    continue;
                if (_focusBounds != null && (_vertices[index].X < lower.X || _vertices[index].X > upper.X ||
                    _vertices[index].Y < lower.Y || _vertices[index].Y > upper.Y))
                    continue;
                Vector2 point = Plane(_projected[index]);
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
                float z = _projected[index].Z;
                if (float.IsFinite(z))
                {
                    near = Math.Max(near, z);
                    far = Math.Min(far, z);
                }
            }
            _meshBounds = (min, max);
            _meshDepth = near >= far ? near / 2 + far / 2 : 0;
        }

        private float ViewScale => Math.Min(Math.Max(1, Width - 32) / _extent.X,
            Math.Max(1, Height - 32) / _extent.Y) * _zoom;

        private bool UseInteractiveResolution => _cameraDragging || Gizmo.Dragging || _cameraSettleTimer.Enabled;

        public void SetMapEffects(bool shadows, bool fog, bool animateWater, float waterTime)
        {
            _showShadows = shadows;
            _showFog = fog;
            _animateWater = animateWater;
            _waterTime = waterTime;
            Invalidate();
        }

        private PreviewCamera Camera(bool moving) =>
            _firstPerson?.View(ClientSize, moving) ?? new PreviewCamera(ClientSize, _center, new Vector2(Width, Height) / 2 + _pan,
                ViewScale, _right, _down, _depth, moving);

        public void ClearProp()
        {
            CancelPropDrag();
            _highlight = default;
            PropSelected?.Invoke(null);
            Invalidate();
        }

        private void CancelPropDrag()
        {
            if (!Gizmo.Dragging) return;
            Gizmo.Finish(cancel: true);
            Cursor = Cursors.Cross;
            Capture = false;
            Invalidate();
        }

        public void EscapeProp()
        {
            if (Gizmo.Dragging) CancelPropDrag();
            else ClearProp();
        }

        public void SelectProp(WaWMapScene scene, WaWPropPlacement placement)
        {
            CancelPropDrag();
            _highlight = WaWPropEdits.VertexRange(scene, placement);
            PropSelected?.Invoke(placement);
            Invalidate();
        }

        private bool PickProp(Point point, WaWMapScene scene)
        {
            if (!ReferenceEquals(scene.Positions, _vertices)) scene = scene with { Positions = _vertices };
            var camera = Camera(false);
            bool textured = _textures != null && _surfaceMode != SurfaceMode.Wireframe;
            var environment = HardwareActive ? _textures?.Environment : null;
            var prop = scene.PickProp(camera.Ray(point), out var grab, textured, environment);
            if (prop is not { } placement) return false;
            SelectProp(scene, placement);
            return Gizmo.Rotate || Gizmo.BeginSurface(point, camera, scene, placement, grab, textured, environment);
        }

        private Bitmap? RenderGpu(int[] colors, PreviewCamera camera, PreviewHighlight highlight = default)
        {
            var image = _gpu.Render(new PreviewMesh(_vertices, _indices, colors, _textures, _lightmaps, _modelLighting),
                camera with { Shadows = _showShadows, Fog = _showFog, WaterTime = _waterTime, Highlight = highlight },
                animated: _positionsChanged);
            _positionsChanged = false;
            return image;
        }

        public Action<Stream> CaptureOriginalView(Vector3[] positions)
        {
            if (ReferenceEquals(positions, _vertices)) return CaptureShadedView();
            var preview = _vertices;
            try
            {
                SetPositions(positions);
                return CaptureShadedView();
            }
            finally { SetPositions(preview); }
        }

        // Keep Direct3D on the control thread. Only pass a private copy to the PNG encoder.
        public Action<Stream> CaptureShadedView()
        {
            if (RenderGpu([], Camera(false)) is { } rendered)
            {
                var copy = (Bitmap)rendered.Clone();
                return stream =>
                {
                    using (copy) copy.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                };
            }
            if (InFirstPerson)
                throw new InvalidOperationException("The first-person view requires Direct3D 11.");
            UpdateProjectedGeometry();
            var vertices = (Vector3[])_projected.Clone();
            var indices = _indices;
            var size = ClientSize;
            var center = _center;
            var origin = new Vector2(Width, Height) / 2 + _pan;
            float scale = ViewScale;
            var textures = _textures;
            var lightmaps = _lightmaps;
            var lighting = _modelLighting;
            return stream =>
            {
                using var image = new Bitmap(size.Width, size.Height);
                using var renderer = new CollisionSurfaceRenderer(vertices.Length, highQuality: true);
                using (var graphics = Graphics.FromImage(image))
                    renderer.Draw(graphics, vertices, indices, [], size, center, origin, scale,
                        textures, lightmaps, lighting, interactive: false);
                image.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            };
        }

        protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(CollisionSurfaceRenderer.Background);

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_indices.Length == 0 && _brushes.Length == 0 && _entityMarker == null && !_showSkeleton)
            {
                TextRenderer.DrawText(e.Graphics, "No geometry to display", Font, ClientRectangle, Color.Gainsboro,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            Vector2 origin = new Vector2(Width, Height) / 2 + _pan;
            float scale = ViewScale;
            bool interactive = UseInteractiveResolution;
            if (_showBrushes || _surfaceMode == SurfaceMode.Wireframe) UpdateProjectedGeometry();
            Vector2 Screen(Vector2 point) => (point - _center) * scale + origin;
            bool Visible(Vector2 min, Vector2 max) => max.X >= 0 && min.X <= Width && max.Y >= 0 && min.Y <= Height;

            if (_surfaceMode is SurfaceMode.MaterialColors or SurfaceMode.Shaded && _indices.Length > 0)
            {
                int[] colors = _surfaceMode == SurfaceMode.MaterialColors ? _triangleColors : [];
                var highlight = PropCollision.Length == 0 ? _highlight : default;
                var rendered = RenderGpu(colors, Camera(interactive || _animateWater), highlight);
                if (rendered == null && InFirstPerson) ExitFirstPerson();
                string backend = rendered != null ? "GPU · Direct3D 11" : "CPU · Software";
                if (_backend != backend)
                {
                    _backend = backend;
                    RendererChanged?.Invoke(backend);
                }
                if (rendered != null)
                    CollisionSurfaceRenderer.DrawImage(e.Graphics, rendered, ClientSize, 1);
                else
                {
                    UpdateProjectedGeometry();
                    if ((_asyncSoftware && interactive) || !_surface.Draw(e.Graphics, _projected, _indices, colors,
                        ClientSize, _center, origin, scale, _textures, _lightmaps, _modelLighting, false, _asyncSoftware ? Invalidate : null, highlight))
                    {
                        _interactiveSurface ??= new CollisionSurfaceRenderer(_vertices.Length);
                        _interactiveSurface.Draw(e.Graphics, _projected, _indices, colors, ClientSize, _center,
                            origin, scale, _textures, _lightmaps, _modelLighting, true, highlight: highlight);
                    }
                }
            }
            else if (_surfaceMode == SurfaceMode.Wireframe)
            {
                using var path = new GraphicsPath();
                using var selected = new GraphicsPath();
                using var pen = new Pen(Color.FromArgb(116, 151, 186));
                for (int i = 0; i < _indices.Length; i += 3)
                {
                    int a = _indices[i], b = _indices[i + 1], c = _indices[i + 2];
                    if (a >= _projected.Length || b >= _projected.Length || c >= _projected.Length)
                        continue;
                    Vector2 pa = Screen(Plane(_projected[a])), pb = Screen(Plane(_projected[b])), pc = Screen(Plane(_projected[c]));
                    if (!IsFinite(pa) || !IsFinite(pb) || !IsFinite(pc) ||
                        !Visible(Vector2.Min(pa, Vector2.Min(pb, pc)), Vector2.Max(pa, Vector2.Max(pb, pc))))
                        continue;
                    var target = _highlight.Contains(a) ? selected : path;
                    target.StartFigure();
                    target.AddLine(pa.X, pa.Y, pb.X, pb.Y);
                    target.AddLine(pb.X, pb.Y, pc.X, pc.Y);
                    target.CloseFigure();
                }
                if (path.PointCount > 0)
                    e.Graphics.DrawPath(pen, path);
                if (selected.PointCount > 0)
                    e.Graphics.DrawPath(Pens.Gold, selected);
            }

            CollisionLayer?.Draw(e.Graphics, Camera(interactive));
            Spawns?.Draw(e.Graphics, Camera(false), DpiScale);
            Doors?.Draw(e.Graphics, Camera(false), DpiScale);
            if (HasSelectedProp && PropCollision.Length > 0)
                PropCollisionOverlay.Draw(e.Graphics, Camera(false), PropCollision, DpiScale);
            if (HasSelectedProp && !MouseLook) Gizmo.Draw(e.Graphics, Camera(false), DpiScale, Font);
            // Brush boxes, axes and entity markers use the overview projection.
            if (InFirstPerson)
            {
                Clips?.Draw(e.Graphics, Camera(false), DpiScale);
                if (_firstPerson?.Hit is { Source: not null } hit)
                    PropCollisionOverlay.Draw(e.Graphics, Camera(false), hit.Triangle is { } t ? [t] : [], DpiScale, hit);
                return;
            }
            if (_showBrushes)
            {
                using var pen = new Pen(Color.FromArgb(164, 233, 164, 75));
                foreach (var (min, max) in _projectedBrushes)
                {
                    Vector2 low = Screen(min), high = Screen(max);
                    Vector2 size = high - low;
                    if (IsFinite(low) && IsFinite(high) && size.X > 0 && size.Y > 0 && Visible(low, high))
                        e.Graphics.DrawRectangle(pen, low.X, low.Y, size.X, size.Y);
                }
            }

            Clips?.Draw(e.Graphics, Camera(false), DpiScale);
            DrawAxes(e.Graphics);
            if (_showSkeleton)
            {
                using var pen = new Pen(Color.Gold, 1.5f);
                foreach (var bone in _bones)
                {
                    if (bone.Position is not { } position)
                        continue;
                    Vector2 child = Screen(Plane(Project(position)));
                    if (!IsFinite(child))
                        continue;
                    if (bone.Parent is int parent && _bones[parent].Position is { } parentPosition)
                    {
                        Vector2 root = Screen(Plane(Project(parentPosition)));
                        if (IsFinite(root))
                            e.Graphics.DrawLine(pen, child.X, child.Y, root.X, root.Y);
                    }
                    e.Graphics.FillEllipse(Brushes.Gold, child.X - 3, child.Y - 3, 6, 6);
                }
            }
            if (_entityLocations.Length > 0)
            {
                if (_entityLinks.Length > 0)
                {
                    using var link = new Pen(Color.Gold, 1.5f) { EndCap = LineCap.ArrowAnchor };
                    foreach (var edge in _entityLinks)
                    {
                        var a = Screen(Plane(Project(edge.From)));
                        var b = Screen(Plane(Project(edge.To)));
                        if (IsFinite(a) && IsFinite(b) && a != b) e.Graphics.DrawLine(link, a.X, a.Y, b.X, b.Y);
                    }
                }
                const int radius = 3;
                using var dots = new GraphicsPath();
                foreach (Vector3 location in _entityLocations)
                {
                    Vector2 point = Screen(Plane(Project(location)));
                    if (IsFinite(point) && point.X >= -radius && point.X <= Width + radius &&
                        point.Y >= -radius && point.Y <= Height + radius)
                    {
                        dots.StartFigure();
                        dots.AddEllipse(point.X - radius, point.Y - radius, radius * 2, radius * 2);
                    }
                }
                if (dots.PointCount > 0)
                {
                    dots.FillMode = FillMode.Winding;
                    using var outline = new Pen(Color.FromArgb(28, 33, 40));
                    e.Graphics.FillPath(Brushes.LightSkyBlue, dots);
                    e.Graphics.DrawPath(outline, dots);
                }
            }
            _navigation?.Draw(e.Graphics, ClientSize, position => Screen(Plane(Project(position))));
            _lights?.Draw(e.Graphics, ClientSize, position => Screen(Plane(Project(position))));
            if (_entityMarker is { } marker)
                DrawEntityMarker(e.Graphics, Screen(Plane(Project(marker.Position))), marker.Name);
        }

        private void DrawEntityMarker(Graphics graphics, Vector2 point, string name)
        {
            if (!IsFinite(point) || !ClientRectangle.Contains(Point.Round(new PointF(point.X, point.Y))))
                return;

            var circle = new RectangleF(point.X - MarkerRadius, point.Y - MarkerRadius, MarkerRadius * 2, MarkerRadius * 2);
            using var background = new SolidBrush(Color.FromArgb(235, 24, 28, 34));
            using var outline = new Pen(Color.FromArgb(255, 213, 79), 2);
            graphics.FillEllipse(background, circle);
            graphics.DrawEllipse(outline, circle);
            graphics.DrawLine(outline, point.X - 3, point.Y, point.X + 3, point.Y);
            graphics.DrawLine(outline, point.X, point.Y - 3, point.X, point.Y + 3);

            const int horizontalPadding = 6;
            const int verticalPadding = 4;
            const int gap = 5;
            var availableText = new SizeF(Width - 2 * horizontalPadding, Height - 2 * verticalPadding);
            if (availableText.Width <= 0 || availableText.Height <= 0)
                return;

            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            SizeF size = graphics.MeasureString(name, Font, availableText, format);
            int width = Math.Min((int)Math.Ceiling(size.Width) + 2 * horizontalPadding, Width);
            int height = Math.Min((int)Math.Ceiling(size.Height) + 2 * verticalPadding, Height);
            int y = (int)point.Y + MarkerRadius + gap;
            if (y + height > Height)
                y = (int)point.Y - MarkerRadius - gap - height;
            var label = new Rectangle(Math.Clamp((int)point.X - width / 2, 0, Width - width),
                Math.Clamp(y, 0, Height - height), width, height);
            graphics.FillRectangle(background, label);
            label.Inflate(-horizontalPadding, -verticalPadding);
            graphics.DrawString(name, Font, Brushes.White, label, format);
        }

        private void DrawAxes(Graphics graphics)
        {
            Vector2 origin = new(44, Height - 44);
            using var background = new SolidBrush(Color.FromArgb(180, CollisionSurfaceRenderer.Background));
            graphics.FillEllipse(background, origin.X - 36, origin.Y - 36, 72, 72);
            DrawAxis(Vector3.UnitX, "X", Color.LightCoral);
            DrawAxis(Vector3.UnitY, "Y", Color.LightGreen);
            DrawAxis(Vector3.UnitZ, "Z", Color.LightSkyBlue);

            void DrawAxis(Vector3 axis, string name, Color color)
            {
                Vector2 direction = Plane(Project(axis));
                if (direction.LengthSquared() < 0.04f)
                    return;
                Vector2 end = origin + direction * 24;
                using var pen = new Pen(color, 2);
                graphics.DrawLine(pen, origin.X, origin.Y, end.X, end.Y);
                Vector2 label = end + Vector2.Normalize(direction) * 8;
                TextRenderer.DrawText(graphics, name, Font, new Rectangle((int)label.X - 8, (int)label.Y - 8, 16, 16),
                    color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Gizmo.Dragging || Clips?.Dragging == true) return;
            if (MouseLook)
            {
                ReleaseMouseLook();
                return;
            }
            if (_dragButton == MouseButtons.None && (e.Button is MouseButtons.Left or MouseButtons.Right))
            {
                Focus();
                if (e.Button == MouseButtons.Left && (InFirstPerson || !HitEntityMarker(e.Location)) &&
                    (Spawns?.Pick(e.Location, Camera(false), DpiScale) == true ||
                     Doors?.Pick(e.Location, Camera(false), DpiScale) == true)) return;
                if (e.Button == MouseButtons.Left && (Clips?.BeginDrag(e.Location) == true ||
                    PropScene != null && (HasSelectedProp && Gizmo.Begin(e.Location, Camera(false), DpiScale) ||
                     !Gizmo.Rotate && PickProp(e.Location, PropScene()))))
                {
                    _firstPerson?.Stop();
                    Cursor = Cursors.SizeAll;
                    Capture = true;
                    Invalidate();
                    return;
                }
                if (PropScene == null && !InFirstPerson && e.Button == MouseButtons.Left)
                {
                    bool hit = HitEntityMarker(e.Location);
                    if (hit && e.Clicks == 2 && ActivateEntityMarker != null)
                    {
                        ActivateEntityMarker();
                        return;
                    }
                    if (!hit && _lights?.HitTest(e.Location, ProjectToScreen) is int light)
                    {
                        SelectLight(light);
                        return;
                    }
                    if (!hit && _navigation?.HitTest(e.Location, ProjectToScreen) is int node)
                    {
                        SelectNavigationNode(node);
                        return;
                    }
                    if (!hit && FindEntityLocation(e.Location) is int index)
                        hit = SelectEntityLocation?.Invoke(index) == true;
                    if (hit && _moveEntity != null && _entityMarker is { } marker)
                        _entityDragStart = (e.Location, marker.Position);
                }
                _dragPoint = e.Location;
                _dragButton = e.Button;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Clips?.Dragging == true)
            {
                Clips.DragTo(e.Location);
                return;
            }
            if (Gizmo.Dragging)
            {
                Gizmo.Move(e.Location);
                return;
            }
            if (!Capture || _dragButton == MouseButtons.None)
            {
                if (Clips != null && !MouseLook)
                {
                    Cursor = Clips.Hover(e.Location) ? Cursors.SizeAll : Cursors.Cross;
                    return;
                }
                if (PropScene != null && !MouseLook)
                {
                    Cursor = HasSelectedProp && Gizmo.Hover(e.Location, Camera(false), DpiScale) ? Cursors.Hand : Cursors.Cross;
                    return;
                }
                if (InFirstPerson) return;
                Cursor = HitEntityMarker(e.Location) ? Cursors.SizeAll :
                    _lights?.HitTest(e.Location, ProjectToScreen) != null ||
                        _navigation?.HitTest(e.Location, ProjectToScreen) != null ? Cursors.Hand :
                    FindEntityLocation(e.Location).HasValue ? Cursors.SizeAll : Cursors.Default;
                return;
            }
            if (_entityDragStart != null)
            {
                MoveEntityMarker(e.Location);
                return;
            }
            Vector2 delta = new(e.X - _dragPoint.X, e.Y - _dragPoint.Y);
            if ((PropScene != null || Clips != null || InFirstPerson && _dragButton == MouseButtons.Left) && !_cameraDragging &&
                Math.Abs(delta.X) < SystemInformation.DragSize.Width / 2 &&
                Math.Abs(delta.Y) < SystemInformation.DragSize.Height / 2) return;
            _dragPoint = e.Location;
            if (delta == Vector2.Zero)
                return;
            _cameraDragging = true;
            if (_firstPerson != null)
            {
                _firstPerson.Look(delta);
                return;
            }
            if (_dragButton == MouseButtons.Right)
                Orbit(delta);
            else
                _pan += delta;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (Clips?.Dragging == true && e.Button == MouseButtons.Left)
            {
                Clips.DragTo(e.Location);
                Clips.FinishDrag(cancel: false);
                Capture = false;
                Cursor = Cursors.Cross;
                return;
            }
            if (Gizmo.Dragging && e.Button == MouseButtons.Left)
            {
                Gizmo.Move(e.Location);
                Gizmo.Finish(cancel: false);
                Cursor = Cursors.Cross;
                Capture = false;
                Invalidate();
                return;
            }
            if (e.Button == _dragButton)
            {
                if (_entityDragStart != null)
                {
                    MoveEntityMarker(e.Location);
                    FinishEntityDrag(commit: true);
                }
                else
                {
                    bool click = !_cameraDragging && ClientRectangle.Contains(e.Location);
                    _dragButton = MouseButtons.None;
                    Capture = false;
                    if (click && Clips != null && e.Button == MouseButtons.Left)
                        Clips.Pick(e.Location);
                    else if (click && PropScene != null && e.Button == MouseButtons.Left)
                    {
                        if (!Gizmo.Rotate || !PickProp(e.Location, PropScene())) ClearProp();
                    }
                    else if (click && InFirstPerson && (e.Button == MouseButtons.Left || PropScene != null || Clips != null)) StartMouseLook();
                }
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
            {
                CancelPropDrag();
                CancelClipDrag();
                FinishEntityDrag(commit: false);
                _dragButton = MouseButtons.None;
                if (_cameraDragging)
                {
                    _cameraDragging = false;
                    Invalidate();
                }
            }
        }

        private bool HitEntityMarker(Point mouse)
        {
            if (_moveEntity == null || _entityMarker is not { } marker)
                return false;
            Vector2 point = EntityScreenPosition(Project(marker.Position), ViewScale);
            return Vector2.DistanceSquared(point, new Vector2(mouse.X, mouse.Y)) <= MarkerRadius * MarkerRadius;
        }

        private Vector2 EntityScreenPosition(Vector3 projected, float scale) =>
            (Plane(projected) - _center) * scale + new Vector2(Width, Height) / 2 + _pan;

        private Vector3 ProjectToScreen(Vector3 position)
        {
            Vector3 projected = Project(position);
            return new Vector3(EntityScreenPosition(projected, ViewScale), projected.Z);
        }

        private void SelectNavigationNode(int? index)
        {
            if (_navigation == null || _navigation.SelectedIndex == index)
                return;
            _navigation.SelectedIndex = index;
            if (index.HasValue)
                SelectLight(null);
            NavigationSelectionChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }

        public void SelectLight(int? index)
        {
            if (_lights == null || _lights.SelectedIndex == index)
                return;
            _lights.SelectedIndex = index;
            if (index.HasValue)
                SelectNavigationNode(null);
            LightSelectionChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }

        private int? FindEntityLocation(Point mouse)
        {
            if (SelectEntityLocation == null || _entityLocations.Length == 0)
                return null;

            const int hitRadius = 6;
            Vector2 cursor = new(mouse.X, mouse.Y);
            float scale = ViewScale;
            float bestDistance = hitRadius * hitRadius;
            float bestDepth = float.NegativeInfinity;
            int? bestIndex = null;
            for (int index = 0; index < _entityLocations.Length; index++)
            {
                Vector3 projected = Project(_entityLocations[index]);
                float distance = Vector2.DistanceSquared(EntityScreenPosition(projected, scale), cursor);
                if (distance < bestDistance || (distance == bestDistance && projected.Z > bestDepth))
                {
                    bestIndex = index;
                    bestDistance = distance;
                    bestDepth = projected.Z;
                }
            }
            return bestIndex;
        }

        private void MoveEntityMarker(Point mouse)
        {
            if (_entityDragStart is not { } start || _entityMarker is not { } marker)
                return;
            Vector2 delta = new Vector2(mouse.X - start.Mouse.X, mouse.Y - start.Mouse.Y) / ViewScale;
            Vector3 position = start.Position + (_right * delta.X + _down * delta.Y);
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                return;
            _entityMarker = (position, marker.Name);
            Cursor = Cursors.SizeAll;
            Invalidate();
        }

        private void FinishEntityDrag(bool commit)
        {
            if (_entityDragStart is not { } start || _entityMarker is not { } marker)
                return;
            _entityDragStart = null;
            _dragButton = MouseButtons.None;
            Capture = false;
            if (!commit)
                _entityMarker = (start.Position, marker.Name);
            else if (marker.Position != start.Position)
            {
                try { _moveEntity?.Invoke(marker.Position); }
                catch (InvalidDataException error)
                {
                    _entityMarker = (start.Position, marker.Name);
                    MessageBox.Show(this, error.Message, "Cannot move entity", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            Invalidate();
        }

        private void Orbit(Vector2 delta)
        {
            Vector2 current = _center - _pan / ViewScale;
            Vector3 pivot = _right * current.X + _down * current.Y + _depth * _pivotDepth;
            _yaw = MathF.IEEERemainder(_yaw + delta.X * 0.008f, 2 * MathF.PI);
            _pitch = Math.Clamp(_pitch + delta.Y * 0.008f, -MathF.PI / 2, MathF.PI / 2);
            UpdateProjection();
            Vector3 projectedPivot = Project(pivot);
            _center = Plane(projectedPivot);
            _pivotDepth = projectedPivot.Z;
            _pan = Vector2.Zero;
            OrbitChanged?.Invoke(this, EventArgs.Empty);
        }

        protected override bool IsInputKey(Keys keyData) =>
            (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home ||
            ((InFirstPerson || Clips?.Dragging == true || HasSelectedProp || _entityDragStart != null || _navigation?.SelectedIndex != null || _lights?.SelectedIndex != null) &&
                (keyData & Keys.KeyCode) == Keys.Escape) ||
            base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;
            if (e.KeyCode == Keys.Escape && Clips?.Dragging == true)
            {
                CancelClipDrag();
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Escape && HasSelectedProp && !MouseLook)
            {
                EscapeProp();
                e.Handled = true;
                return;
            }
            if (Gizmo.Dragging || Clips?.Dragging == true) return;
            if (_firstPerson != null)
            {
                if (e.Control || e.Alt)
                {
                    ReleaseMouseLook();
                    return;
                }
                if (e.KeyCode == Keys.Escape) EscapeFirstPerson();
                else if (e.KeyCode == Keys.Home) _firstPerson.Reset();
                else if (!_firstPerson.Press(e.KeyCode)) return;
                e.Handled = true;
                return;
            }
            if (_entityDragStart != null)
            {
                if (e.KeyCode == Keys.Escape)
                    FinishEntityDrag(commit: false);
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Escape && (_lights?.SelectedIndex != null || _navigation?.SelectedIndex != null))
            {
                SelectLight(null);
                SelectNavigationNode(null);
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Home)
            {
                Fit();
                e.Handled = true;
                return;
            }

            Vector3 direction = e.KeyCode switch
            {
                Keys.Left or Keys.A => -Vector3.UnitX,
                Keys.Right or Keys.D => Vector3.UnitX,
                Keys.Down or Keys.S => -Vector3.UnitY,
                Keys.Up or Keys.W => Vector3.UnitY,
                _ => Vector3.Zero
            };
            if (direction == Vector3.Zero || e.Control || e.Alt)
                return;
            float step = e.Shift ? 108 : 36;
            Vector3 projected = Project(direction);
            _pan -= Plane(projected) * step;
            _pivotDepth += projected.Z * step / ViewScale;
            e.Handled = true;
            DeferFullResolution();
            Invalidate();
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            _firstPerson?.Release(e.KeyCode);
            base.OnKeyUp(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            SuspendCamera();
            base.OnLostFocus(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (Gizmo.Dragging || Clips?.Dragging == true) return;
            if (_firstPerson != null)
            {
                if (_firstPerson.ScrollSpeed(e.Delta)) CameraControlsChanged?.Invoke();
                if (e is HandledMouseEventArgs handled) handled.Handled = true;
                return;
            }
            if (_entityDragStart != null)
                return;
            float zoom = Math.Clamp(_zoom * MathF.Pow(1.2f, e.Delta / 120f), 0.1f, 32f);
            if (zoom == _zoom)
                return;
            Vector2 cursor = new Vector2(e.X, e.Y) - new Vector2(Width, Height) / 2;
            _pan = cursor - (cursor - _pan) * (zoom / _zoom);
            _zoom = zoom;
            DeferFullResolution();
            Invalidate();
        }

        private void DeferFullResolution()
        {
            _cameraSettleTimer.Stop();
            _cameraSettleTimer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseMouseLook(restorePosition: false);
                _lookTimer.Dispose();
                _firstPerson?.Dispose();
                _gpu.Dispose();
                CollisionLayer?.Dispose();
                _surface.Dispose();
                _interactiveSurface?.Dispose();
                _cameraSettleTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        private Vector3 Project(Vector3 point) => new(Vector3.Dot(point, _right), Vector3.Dot(point, _down), Vector3.Dot(point, _depth));

        private static Vector2 Plane(Vector3 point) => new(point.X, point.Y);
        private static bool IsFinite(Vector2 point) => float.IsFinite(point.X) && float.IsFinite(point.Y);
    }
}
