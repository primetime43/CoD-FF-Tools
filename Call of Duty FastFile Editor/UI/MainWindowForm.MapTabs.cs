using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;
using FastFileLib.GameDefinitions;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly TabPage _mapEditorPage = new("Map Editor") { Name = "mapEditor" };
    private readonly TabControl _mapSections = new() { Dock = DockStyle.Fill, Padding = new Point(8, 4) };
    private readonly TabPage _renderedMapPage = new("Scene") { Name = "renderedMap" };
    private readonly TabPage _entitiesPage = new("Entities") { Name = "entities" };
    private ToolStripComboBox? _entitySourcePicker;
    private Action<TabPage>? _activateMapTab;
    private Action? _refreshMapEdits;

    private void RefreshMapEdits() => _refreshMapEdits?.Invoke();
    private Func<WaWAssetRange, bool>? _openMapAsset;
    private Func<IEnumerable<(MapEntity Entity, Action? Show)>>? _mapTargets;
    private Func<IEnumerable<MapEntsData>>? _wallSources;

    private void OpenMapPage(TabPage page)
    {
        if (_mapSections.TabPages.Contains(page))
        {
            _mapSections.SelectedTab = page;
            mainTabControl.SelectedTab = _mapEditorPage;
        }
        else mainTabControl.SelectedTab = page;
        _activateMapTab?.Invoke(page);
    }

    private void PrepareMapTabs()
    {
        ClearMapViews();
        var zone = _openedFastFile.OpenedFastFileZone;
        var ranges = _processResult?.WaWAssetRanges ?? [];
        var collisions = ranges.Where(r => r.CollisionMap.HasValue).ToArray();
        var geometry = collisions.Where(r => ShowAssetType("col_map") ||
            ShowAssetType(r.TypeId == (uint)CoD5AssetTypePS3.col_map_mp ? "col_map_mp" : "col_map_sp")).ToArray();
        var worlds = ranges.Where(r => ShowAssetType("gfx_map") &&
            r.GraphicsWorld is { VertexCount: > 0, IndexCount: > 0, Surfaces.Count: > 0 }).ToArray();
        var bodies = ranges.Select(r => (r.Name, Body: r.CollisionMap?.MapEntities ?? r.MapEntities))
            .Where(s => s.Body is { TextLength: > 0 }).DistinctBy(s => s.Body!.Value.HeaderOffset).ToArray();
        bool showEntities = bodies.Length > 0 && (ShowAssetType("map_ents") || geometry.Any(r => r.CollisionMap?.MapEntities != null));

        // Insert ahead of the asset inspectors, keeping Raw Files first when present.
        int slot = mainTabControl.TabPages.Contains(rawFilesPage) ? 1 : 0;
        bool workspace = worlds.Length > 0;
        collision_Map_AssetTabPage.Text = "Collision Data";
        _entitiesPage.Text = workspace ? "Entity browser" : "Entities";
        Place(_mapEditorPage, workspace);
        Place(collision_Map_AssetTabPage, !workspace && geometry.Length > 0);
        Place(_entitiesPage, !workspace && showEntities);
        if (workspace)
        {
            _mapSections.TabPages.Add(_renderedMapPage);
            if (showEntities) _mapSections.TabPages.Add(_entitiesPage);
            if (geometry.Length > 0) _mapSections.TabPages.Add(collision_Map_AssetTabPage);
            ThemeManager.ApplyTheme(_mapEditorPage);
        }
        if (worlds.Length == 0 && geometry.Length == 0 && !showEntities) return;

        void Place(TabPage page, bool visible)
        {
            var pages = mainTabControl.TabPages;
            if (!visible || pages.IndexOf(page) != slot)
            {
                pages.Remove(page);
                if (visible) pages.Insert(slot, page);
            }
            if (visible) slot++;
        }

        // Both maps and the tree share the same editable entity instances.
        var sources = new Lazy<(string? Name, MapEntsData Data)[]>(() =>
        {
            var parsed = bodies.Select(s => (s.Name, Data: ClipMapParser.ParseVerifiedMapEnts(zone.Data, s.Body!.Value)))
                .Where(s => s.Data != null).ToArray();
            foreach (var (_, data) in parsed)
            {
                RestoreDoorCosts(data);
                if (_pendingEntityMoves.TryGetValue(data.DataStartOffset, out var pending))
                    foreach (var entity in data.Entities)
                        if (pending.Positions.TryGetValue(entity.SourceOffset - data.DataStartOffset, out var position))
                            entity.Properties["origin"] = position;
            }
            _mapEntsData = parsed.FirstOrDefault().Data;
            return parsed;
        });

        var maps = worlds.Select(world =>
        {
            var collision = MatchMapAsset(collisions, world.Name);
            string? name = collision.Name ?? world.Name;
            var game = MatchMapAsset(ranges.Where(r => r.Navigation != null && (!collision.CollisionMap.HasValue ||
                r.TypeId == (uint)(collision.TypeId == (uint)CoD5AssetTypePS3.col_map_mp
                    ? CoD5AssetTypePS3.game_map_mp : CoD5AssetTypePS3.game_map_sp))), name);
            var common = MatchMapAsset(ranges.Where(r => r.PrimaryLights != null), name);
            var body = collision.CollisionMap?.MapEntities ?? MatchMapAsset(ranges.Where(r => r.MapEntities.HasValue), name).MapEntities;
            return (World: world, Collision: collision.CollisionMap, ClipPool: collision.PoolOffset,
                Game: game, Common: common, Offset: body?.TextOffset);
        }).ToArray();

        Func<int, CollisionMapPreviewControl>? selectGeometry = null;
        WaWGraphicsWorldPreview? preview = null;
        ComboBox? picker = null;
        int selected = 0, revision = _textureRevision;

        if (showEntities || workspace) _mapTargets = MapTargets;
        if (showEntities || workspace) _wallSources = () => sources.Value.Select(s => s.Data);
        IEnumerable<(MapEntity Entity, Action? Show)> MapTargets()
        {
            foreach (var (_, source) in sources.Value)
            {
                int world = Array.FindIndex(maps, m => m.Offset == source.DataStartOffset);
                foreach (var entity in source.Entities)
                    yield return (entity, world >= 0 && entity.TryGetOrigin(out _) ?
                        () => OpenWorld(world).ShowEntity(entity) : null);
            }
        }

        WaWNavigationGraph? CurrentNavigation(WaWAssetRange game) =>
            game.Navigation is { } graph && _pendingNavigationEdits.TryGetValue(graph.HeaderOffset, out var pending)
                ? WaWNavigationLinkEditor.WithEdits(graph, pending.Links) : game.Navigation;

        WaWPrimaryLight[] CurrentLights(WaWAssetRange common) =>
            common.PrimaryLights?.Select(light => _pendingLightEdits.TryGetValue(light.RecordOffset, out var bytes)
                ? WaWPrimaryLightEditor.ReadPatch(bytes, light) : light).ToArray() ?? [];

        _refreshMapEdits = () =>
        {
            if (sources.IsValueCreated)
                foreach (var (_, source) in sources.Value)
                {
                    RestoreDoorCosts(source);
                    _pendingEntityMoves.TryGetValue(source.DataStartOffset, out var pending);
                    foreach (var entity in source.Entities)
                        if (entity.OriginalOrigin != null)
                            entity.Properties["origin"] = pending.Positions?.GetValueOrDefault(entity.SourceOffset - source.DataStartOffset)
                                ?? entity.OriginalOrigin;
                }
            if (_collisionSearchTextBox != null) PopulateCollisionEntityTree(_collisionSearchTextBox.Text);
            if (preview != null && !preview.IsDisposed)
                preview.RefreshEdits(CurrentNavigation(maps[selected].Game), CurrentLights(maps[selected].Common));
            _refreshCollisionEdits?.Invoke();
        };

        _activateMapTab = page =>
        {
            try
            {
                if (page == _renderedMapPage) ShowWorld(selected).RefreshEntities();
                else if (page.Controls.Count == 0)
                {
                    if (page == collision_Map_AssetTabPage) LoadCollision();
                    else if (page == _entitiesPage) LoadEntities();
                }
            }
            catch (Exception ex)
            {
                while (page.Controls.Count > 0) page.Controls[0].Dispose();
                page.Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                    Text = $"Could not load {page.Text}. {ex.Message}" });
            }
        };
        _openMapAsset = asset =>
        {
            int index = Array.FindIndex(maps, m => m.World.PoolOffset == asset.PoolOffset ||
                m.Game.Navigation != null && m.Game.PoolOffset == asset.PoolOffset ||
                m.Common.PrimaryLights != null && m.Common.PoolOffset == asset.PoolOffset);
            if (index < 0) return false;
            OpenWorld(index).ShowOverlay(asset.Navigation != null, asset.PrimaryLights != null);
            return true;
        };
        if (mainTabControl.SelectedTab is { Visible: true } active)
            _activateMapTab(active == _mapEditorPage ? _renderedMapPage : active);

        void LoadCollision()
        {
            var materials = geometry.SelectMany(r => r.CollisionMap!.Value.ReadMaterials(zone.Data)).ToArray();
            var first = sources.Value.FirstOrDefault().Data;
            _clipMapAsset = ClipMapParser.ParseClipMap(zone, _openedFastFile.IsPC, materials, _mapEntsData ?? first);
            var sections = new TabControl { Dock = DockStyle.Fill, Padding = new Point(6, 3) };
            sections.TabPages.Add(BuildCollisionGeometryTab(geometry, zone.Data, out selectGeometry));
            if (_clipMapAsset.Materials.Count > 0)
            {
                var materialsTab = new TabPage("Materials");
                BuildMaterialsTabUI(materialsTab);
                sections.TabPages.Add(materialsTab);
                PopulateCollisionMaterialsList();
            }
            var summary = new TabPage("Summary");
            BuildSummaryTabUI(summary);
            sections.TabPages.Add(summary);
            collision_Map_AssetTabPage.Controls.Add(sections);
            ThemeManager.ApplyTheme(sections);
        }

        void LoadEntities()
        {
            if (sources.Value.Length == 0)
            {
                _entitiesPage.Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                    Text = "No readable map entities." });
                return;
            }
            if (geometry.Length > 0 || maps.Length > 0)
                _getCollisionEntityMapAction = (entity, preferRendered) =>
                {
                    if (_mapEntsData is not { } source || !entity.TryGetOrigin(out _)) return null;
                    int world = preferRendered ? Array.FindIndex(maps, m => m.Offset == source.DataStartOffset) : -1;
                    int clip = Array.FindIndex(geometry, r => r.CollisionMap?.MapEntities?.TextOffset == source.DataStartOffset);
                    if (world < 0 && clip < 0) return null;
                    return () =>
                    {
                        if (world >= 0 && OpenWorld(world).ShowEntity(entity)) return;
                        if (clip < 0) return;
                        OpenMapPage(collision_Map_AssetTabPage);
                        if (collision_Map_AssetTabPage.Controls[0] is TabControl sections) sections.SelectedIndex = 0;
                        selectGeometry?.Invoke(clip).ShowEntity(entity,
                            position => StageCollisionEntityMove(source, entity, position));
                    };
                };
            BuildEntitiesTabUI(_entitiesPage, sources.Value, maps.Length > 0, geometry.Length > 0);
            PopulateCollisionEntityTree();
            ThemeManager.ApplyTheme(_entitiesPage);
        }

        WaWGraphicsWorldPreview OpenWorld(int index)
        {
            var view = ShowWorld(index);
            OpenMapPage(_renderedMapPage);
            return view;
        }

        WaWGraphicsWorldPreview ShowWorld(int index)
        {
            if (preview != null && selected == index && revision == _textureRevision) return preview;
            if (picker == null && maps.Length > 1)
            {
                picker = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Rendered map" };
                foreach (var map in maps) picker.Items.Add(WorldName(map.World));
                picker.SelectedIndex = index;
                picker.SelectedIndexChanged += (_, _) =>
                {
                    if (picker.SelectedIndex >= 0) ShowWorld(picker.SelectedIndex);
                };
                _renderedMapPage.Controls.Add(picker);
            }
            var pair = maps[index];
            int sourceIndex = Array.FindIndex(sources.Value, s => s.Data.DataStartOffset == pair.Offset);
            var source = sourceIndex >= 0 ? sources.Value[sourceIndex].Data : null;
            var lightDefinitions = ranges.Where(r => r.LightDefinition.HasValue && r.Name != null)
                .GroupBy(r => r.Name!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().LightDefinition!.Value, StringComparer.OrdinalIgnoreCase);
            var navigation = CurrentNavigation(pair.Game);
            var lights = CurrentLights(pair.Common);
            Dictionary<int, WaWPropPose>? placements = null;
            if (IsWaWPs3Open && !_pendingPlacements.TryGetValue(pair.World.PoolOffset, out placements))
                _pendingPlacements[pair.World.PoolOffset] = placements = [];
            if (!_removedPlacements.TryGetValue(pair.World.PoolOffset, out var removedProps))
                _removedPlacements[pair.World.PoolOffset] = removedProps = [];
            bool hasGeometry = pair.Collision.HasValue && geometry.Any(r => r.PoolOffset == pair.ClipPool);
            var next = new WaWGraphicsWorldPreview(WorldName(pair.World), pair.World.GraphicsWorld!, pair.Collision,
                zone.Data, ranges, source?.Entities ?? [], navigation, lights, lightDefinitions, source != null
                    ? (entity, position) => StageCollisionEntityMove(source, entity, position)
                    : null, StagePrimaryLight, pair.Game.Navigation is { CanEditLinks: true } graph
                    ? (node, link, removed) => StageNavigationLink(graph, node, link, removed) : null,
                placements, removedProps, ClipState, hasGeometry && IsWaWPs3Open ? StagePlayerClip : null,
                UpdateWaWSaveState, ProjectPeers().Select(p => (p.File.OpenedFastFileZone.Data, p.Records.WaWAssetRanges)).ToArray())
                { Dock = DockStyle.Fill };
            (string File, string Text)[] Scripts() => _rawFileNodes.Where(n => n.FileName.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase))
                .Select(n => (n.FileName, n.RawFileContent)).ToArray();
            if (IsWaWPs3Open && source != null && source.Entities.Any(e => WaWZombieDoor.IsDoor(e.Properties)))
                next.EnableDoors(Scripts, (door, cost) => StageDoorCost(source, door, cost));
            if (IsWaWPs3Open && source != null && source.Entities.Any(e => WaWZombieSpawns.IsSpawn(e.Properties)))
                next.EnableSpawns(Scripts, (file, offset) =>
                {
                    var node = _rawFileNodes.FirstOrDefault(n => n.FileName == file);
                    if (node == null || !mainTabControl.TabPages.Contains(rawFilesPage)) return;
                    OpenWorkspacePage(rawFilesPage);
                    SelectScript(node, offset, 0);
                });
            if (showEntities && source != null)
                next.EntityActivated += entity => SelectMapEntity(sourceIndex, entity);
            selected = index;
            revision = _textureRevision;
            preview?.Dispose();
            preview = next;
            _propertyHost.Controls.Add(next.Inspectors);
            ThemeManager.ApplyTheme(next.Inspectors);
            next.InspectorChanged += () =>
            {
                if (next.HasInspector && next.Visible) _rightPane.Reveal();
                QueueWorkspace();
            };
            QueueWorkspace();
            _renderedMapPage.Controls.Add(preview);
            preview.BringToFront();
            ThemeManager.ApplyTheme(_renderedMapPage);
            if (picker != null) picker.SelectedIndex = index;
            return preview;
        }
    }

    private static string WorldName(WaWAssetRange world) =>
        string.IsNullOrWhiteSpace(world.Name) ? $"Graphics world at 0x{world.StartOffset:X}" : world.Name;

    private static WaWAssetRange MatchMapAsset(IEnumerable<WaWAssetRange> assets, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return default;
        // Some worlds store a bare map name, others store the full BSP path.
        var stem = Path.GetFileNameWithoutExtension(name);
        WaWAssetRange match = default;
        int count = 0;
        foreach (var asset in assets)
        {
            if (string.Equals(name, asset.Name, StringComparison.OrdinalIgnoreCase)) return asset;
            if (!string.Equals(stem, Path.GetFileNameWithoutExtension(asset.Name), StringComparison.OrdinalIgnoreCase)) continue;
            match = asset;
            count++;
        }
        return count == 1 ? match : default;
    }

    private void SelectMapEntity(int source, MapEntity entity)
    {
        OpenMapPage(_entitiesPage);
        if (_collisionEntityTreeView == null) return;
        if (_entitySourcePicker != null) _entitySourcePicker.SelectedIndex = source;
        TreeNode? Find() => _collisionEntityTreeView.Nodes.Cast<TreeNode>().SelectMany(group => group.Nodes.Cast<TreeNode>())
            .FirstOrDefault(node => ReferenceEquals(node.Tag, entity));
        var node = Find();
        if (node == null && _collisionSearchTextBox.TextLength > 0)
        {
            _collisionSearchTextBox.Clear();
            node = Find();
        }
        if (node == null) return;
        _collisionEntityTreeView.SelectedNode = node;
        node.EnsureVisible();
        _collisionEntityTreeView.Focus();
    }
}
