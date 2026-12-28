using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;
using FastFileLib.GameDefinitions;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly TabPage _renderedMapPage = new("Rendered Map") { Name = "renderedMap" };
    private readonly TabPage _entitiesPage = new("Entities") { Name = "entities" };
    private ToolStripComboBox? _entitySourcePicker;
    private Action<TabPage>? _activateMapTab;
    private Func<WaWAssetRange, bool>? _openMapAsset;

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
        collision_Map_AssetTabPage.Text = "Collision Map";
        Place(_renderedMapPage, worlds.Length > 0);
        Place(collision_Map_AssetTabPage, geometry.Length > 0);
        Place(_entitiesPage, showEntities);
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
                if (_pendingEntityMoves.TryGetValue(data.DataStartOffset, out var pending))
                    foreach (var entity in data.Entities)
                        if (pending.Positions.TryGetValue(entity.SourceOffset - data.DataStartOffset, out var position))
                            entity.Properties["origin"] = position;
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
        CollisionMapPreviewControl? activeGeometry = null;
        WaWGraphicsWorldPreview? preview = null;
        ComboBox? picker = null;
        int selected = 0, revision = _textureRevision;

        _activateMapTab = page =>
        {
            try
            {
                if (page == _renderedMapPage) ShowWorld(selected).RefreshEntities();
                else if (page == collision_Map_AssetTabPage && page.Controls.Count != 0)
                    activeGeometry?.RefreshRenderedMap();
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
        if (mainTabControl.SelectedTab is { Visible: true } active) _activateMapTab(active);

        void LoadCollision()
        {
            var materials = geometry.SelectMany(r => r.CollisionMap!.Value.ReadMaterials(zone.Data)).ToArray();
            var first = sources.Value.FirstOrDefault().Data;
            _clipMapAsset = ClipMapParser.ParseClipMap(zone, _openedFastFile.IsPC, materials, _mapEntsData ?? first);
            var sections = new TabControl { Dock = DockStyle.Fill, Padding = new Point(6, 3) };
            sections.TabPages.Add(BuildCollisionGeometryTab(geometry, zone.Data, (asset, control) =>
            {
                activeGeometry = control;
                int match = Array.FindIndex(maps, m => m.Collision.HasValue && m.ClipPool == asset.PoolOffset);
                if (match >= 0 && maps.Count(m => m.Collision.HasValue && m.ClipPool == asset.PoolOffset) == 1)
                    control.EnableRenderedMap(() => ShowWorld(match).GetBackdropAsync(),
                        (index, camera) => OpenWorld(match).SelectWalkModel?.Invoke(index, camera) == true);
            }, out selectGeometry));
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
                    if (_mapEntsData is not { } source || !entity.TryGetOrigin(out var origin)) return null;
                    int world = preferRendered ? Array.FindIndex(maps, m => m.Offset == source.DataStartOffset) : -1;
                    int clip = Array.FindIndex(geometry, r => r.CollisionMap?.MapEntities?.TextOffset == source.DataStartOffset);
                    if (world < 0 && clip < 0) return null;
                    return () =>
                    {
                        if (world >= 0 && OpenWorld(world).ShowEntity(entity)) return;
                        if (clip < 0) return;
                        mainTabControl.SelectedTab = collision_Map_AssetTabPage;
                        if (collision_Map_AssetTabPage.Controls[0] is TabControl sections) sections.SelectedIndex = 0;
                        selectGeometry?.Invoke(clip).ShowEntity(origin, entity.DisplayName,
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
            mainTabControl.SelectedTab = _renderedMapPage;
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
            var navigation = pair.Game.Navigation;
            if (navigation != null && _pendingNavigationEdits.TryGetValue(navigation.HeaderOffset, out var pending))
                navigation = WaWNavigationLinkEditor.WithEdits(navigation, pending.Links);
            var lights = pair.Common.PrimaryLights?.Select(light => _pendingLightEdits.TryGetValue(light.RecordOffset, out var bytes)
                ? WaWPrimaryLightEditor.ReadPatch(bytes, light) : light).ToArray() ?? [];
            Dictionary<int, WaWPropPose>? placements = null;
            if (IsWaWPs3Open && !_pendingPlacements.TryGetValue(pair.World.PoolOffset, out placements))
                _pendingPlacements[pair.World.PoolOffset] = placements = [];
            if (!_removedPlacements.TryGetValue(pair.World.PoolOffset, out var removedProps))
                _removedPlacements[pair.World.PoolOffset] = removedProps = [];
            var next = new WaWGraphicsWorldPreview(WorldName(pair.World), pair.World.GraphicsWorld!, pair.Collision,
                zone.Data, ranges, source?.Entities ?? [], navigation, lights, lightDefinitions, source != null
                    ? (entity, position) => StageCollisionEntityMove(source, entity, position)
                    : null, StagePrimaryLight, pair.Game.Navigation is { CanEditLinks: true } graph
                    ? (node, link, removed) => StageNavigationLink(graph, node, link, removed) : null,
                placements, removedProps, ClipState, UpdateWaWSaveState) { Dock = DockStyle.Fill };
            int clipIndex = Array.FindIndex(geometry, r => pair.Collision.HasValue && r.PoolOffset == pair.ClipPool);
            if (clipIndex >= 0 && IsWaWPs3Open)
                next.SelectWalkClip = (brush, camera) =>
                {
                    mainTabControl.SelectedTab = collision_Map_AssetTabPage;
                    if (collision_Map_AssetTabPage.Controls[0] is TabControl sections) sections.SelectedIndex = 0;
                    return selectGeometry?.Invoke(clipIndex).SelectWalkClip?.Invoke(brush, camera) == true;
                };
            if (showEntities && source != null)
                next.EntityActivated += entity => SelectMapEntity(sourceIndex, entity);
            selected = index;
            revision = _textureRevision;
            preview?.Dispose();
            preview = next;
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
        mainTabControl.SelectedTab = _entitiesPage;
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
