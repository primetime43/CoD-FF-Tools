using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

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

    private WaWNavigationGraph? CurrentNavigation(WaWAssetRange game) =>
        game.Navigation is { } graph && _pendingNavigationEdits.TryGetValue(graph.HeaderOffset, out var pending)
            ? WaWNavigationLinkEditor.WithEdits(graph, pending.Links) : game.Navigation;

    private WaWPrimaryLight[] CurrentLights(WaWAssetRange common) =>
        common.PrimaryLights?.Select(light => _pendingLightEdits.TryGetValue(light.RecordOffset, out var bytes)
            ? WaWPrimaryLightEditor.ReadPatch(bytes, light) : light).ToArray() ?? [];

    private static Dictionary<string, WaWLightDefinition> LightDefinitions(IEnumerable<WaWAssetRange> ranges) =>
        ranges.Where(r => r.LightDefinition.HasValue && !string.IsNullOrEmpty(r.Name))
            .GroupBy(r => r.Name!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().LightDefinition!.Value, StringComparer.OrdinalIgnoreCase);

    // A common world can be opened without selecting or decoding its graphics world.
    private Form CreatePrimaryLightViewer(WaWAssetRange asset)
    {
        var definitions = _processResult?.Iw4Previews.ContainsKey(asset.PoolOffset) == true
            ? LightDefinitions(_processResult.Iw4Previews.Values)
            : LightDefinitions(_processResult?.WaWAssetRanges ?? []);
        var lights = new WaWLightOverlay(CurrentLights(asset), definitions);
        var dialog = new Form
        {
            Text = $"Primary lights – {asset.Name}", StartPosition = FormStartPosition.CenterParent,
            Size = new Size(810, 510), MinimumSize = new Size(560, 340)
        };
        var list = CreateAssetList(("Slot", 55), ("Type", 110), ("Definition", 235), ("Range", 95), ("Zone offset", 130));
        list.AccessibleName = "Primary lights";
        var details = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "Light details", Dock = DockStyle.Bottom, Height = 120 };
        var edit = new Button { Text = "Edit light…", AutoSize = true, Enabled = false, Visible = CanEditLights(asset.PoolOffset) };
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        bar.Controls.AddRange([close, edit]);
        dialog.Controls.AddRange([list, details, bar]);
        dialog.CancelButton = close;
        for (int i = 0; i < lights.Count; i++)
        {
            var light = lights[i];
            list.Items.Add(new ListViewItem([light.Index.ToString(), WaWLightOverlay.TypeName(light.Type),
                WaWLightOverlay.DefinitionLabel(light),
                light.HasPosition ? light.Radius.ToString("G") : "—", $"0x{light.RecordOffset:X}"]));
        }
        list.SelectedIndexChanged += (_, _) =>
        {
            lights.SelectedIndex = list.SelectedIndices.Count == 1 ? list.SelectedIndices[0] : null;
            details.Text = lights.Details;
            edit.Enabled = lights.SelectedIndex is int i && lights[i].Type is >= 1 and <= 3;
        };
        edit.Click += (_, _) =>
        {
            if (lights.SelectedIndex is not int i || !CanEditLights(asset.PoolOffset)) return;
            using var editor = new WaWLightEditDialog(lights[i], StagePrimaryLight);
            if (editor.ShowDialog(dialog) != DialogResult.OK) return;
            lights.Update(i, editor.EditedLight);
            details.Text = lights.Details;
            if (lights[i].HasPosition) list.Items[i].SubItems[3].Text = lights[i].Radius.ToString("G");
            RefreshMapEdits();
        };
        list.DoubleClick += (_, _) => edit.PerformClick();
        dialog.Shown += (_, _) =>
        {
            if (list.Items.Count > 0) list.Items[0].Selected = true;
            else details.Text = "No active primary lights in this map.";
        };
        ThemeManager.ApplyTheme(dialog);
        return dialog;
    }

    private void PrepareMapTabs()
    {
        ClearMapViews();
        var zone = _openedFastFile.OpenedFastFileZone;
        IReadOnlyList<WaWAssetRange> ranges = IsReadOnlyMw2Pc64 && _processResult != null
            ? _processResult.Iw4Previews.Values.ToArray() : _processResult?.WaWAssetRanges ?? [];
        var collisions = ranges.Where(r => r.CollisionMap.HasValue).ToArray();
        var geometry = collisions.Where(r => ShowAssetType("col_map") ||
            ShowAssetType(ZoneAssetCatalog.TypeName(r.TypeId, GameVersion.WaW, false, _openedFastFile.IsPC, _openedFastFile.IsWii))).ToArray();
        var worlds = ranges.Where(r => ShowAssetType("gfx_map") &&
            r.GraphicsWorld is { HasGeometry: true }).ToArray();
        var bodies = ranges.Select(r => (r.Name, Body: r.CollisionMap?.MapEntities ?? r.MapEntities))
            .Where(s => s.Body is { TextLength: > 0 }).DistinctBy(s => s.Body!.Value.HeaderOffset).ToArray();
        bool showEntities = bodies.Length > 0 && (ShowAssetType("map_ents") ||
            IsReadOnlyMw2Pc64 && ShowAssetType("col_map_sp") || geometry.Any(r => r.CollisionMap?.MapEntities != null));

        var iw4 = _processResult?.Iw4Collisions.Values.Where(m => m.EntityTextLength > 0 &&
            (ShowAssetType("map_ents") || ShowAssetType("col_map_mp"))).ToArray() ?? [];
        var iw4Entities = iw4.Select(m => m.Entities!).Concat((_processResult?.Iw4Entities ?? [])
            .Where(m => ShowAssetType(m.Type == FastFileLib.Iw4.XAssetType.AddonMapEnts ? "addon_map_ents" : "map_ents")))
            .DistinctBy(m => m.Offset).ToArray();
        showEntities |= iw4Entities.Length > 0;

        // Insert ahead of the asset inspectors, keeping Raw Files first when present.
        int slot = mainTabControl.TabPages.Contains(rawFilesPage) ? 1 : 0;
        var iw4World = _processResult?.Iw4Worlds.Count == 1 && ShowAssetType("gfx_map")
            ? _processResult.Iw4Worlds.Values.Single() : null;
        var paired = iw4World is { NamePointer: > 0 } && _processResult?.Iw4Collisions.Count == 1
            ? _processResult.Iw4Collisions.Values.SingleOrDefault(m => m.NamePtr.Raw == iw4World.NamePointer) : null;
        bool showIw4Collision = paired != null && ShowAssetType("col_map_mp");
        bool workspace = worlds.Length > 0 || iw4World != null;
        collision_Map_AssetTabPage.Text = "Collision Data";
        _entitiesPage.Text = workspace ? "Entity browser" : "Entities";
        Place(_mapEditorPage, workspace);
        Place(collision_Map_AssetTabPage, !workspace && geometry.Length > 0);
        Place(_entitiesPage, !workspace && showEntities);
        if (workspace)
        {
            _mapSections.TabPages.Add(_renderedMapPage);
            if (showEntities) _mapSections.TabPages.Add(_entitiesPage);
            if (geometry.Length > 0 || showIw4Collision) _mapSections.TabPages.Add(collision_Map_AssetTabPage);
            ThemeManager.ApplyTheme(_mapEditorPage);
        }
        if (!workspace && geometry.Length == 0 && !showEntities) return;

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
            var parsed = bodies.Select(s => (s.Name, Data: ClipMapParser.ParseVerifiedMapEnts(zone.Data, s.Body!.Value, IsReadOnlyMw2Pc64)))
                .Concat(iw4Entities.Select(m => (Name: m.GetDisplayName, Data: ClipMapParser.ParseVerifiedMapEnts(zone.Data, m))))
                .Where(s => s.Data != null).Select(s => (s.Name, Data: s.Data!)).ToArray();
            foreach (var (_, data) in parsed)
            {
                if (data.IsReadOnly && !CanMoveEntities(data)) continue;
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
            string TypeOf(WaWAssetRange asset) => ZoneAssetCatalog.TypeName(asset.TypeId, _openedFastFile.GameVersionEnum,
                _openedFastFile.IsXbox360, _openedFastFile.IsPC, _openedFastFile.IsWii);
            string? gameType = !collision.CollisionMap.HasValue ? null :
                TypeOf(collision) == "col_map_mp" ? "game_map_mp" : "game_map_sp";
            WaWAssetRange MatchWorld(IEnumerable<WaWAssetRange> candidates)
            {
                if (IsReadOnlyMw2Pc64 && world.UnresolvedNamePointer is uint pointer)
                {
                    var matches = candidates.Where(r => r.UnresolvedNamePointer == pointer).Take(2).ToArray();
                    if (matches.Length == 1) return matches[0];
                }
                return MatchMapAsset(candidates, name);
            }
            var game = MatchWorld(ranges.Where(r => r.Navigation != null && ShowAssetType(TypeOf(r)) &&
                (gameType == null || TypeOf(r) == gameType)));
            var common = MatchMapAsset(ranges.Where(r => ShowAssetType("com_map") && r.PrimaryLights != null), name);
            var body = collision.CollisionMap?.MapEntities ?? MatchWorld(ranges.Where(r => r.MapEntities.HasValue)).MapEntities;
            return (World: world, Collision: collision.CollisionMap, ClipPool: collision.PoolOffset,
                Game: game, Common: common, Offset: body?.TextOffset);
        }).ToArray();

        Func<int, CollisionMapPreviewControl>? selectGeometry = null;
        Iw4WorldViewer? scene = null;
        CollisionMapPreviewControl? iw4Geometry = null;
        WaWGraphicsWorldPreview? preview = null;
        ComboBox? picker = null;
        int selected = 0, revision = _textureRevision;

        if (showEntities || workspace) _mapTargets = MapTargets;
        if (iw4Entities.Length == 0 && (showEntities || workspace)) _wallSources = () => sources.Value.Select(s => s.Data);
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

        _refreshMapEdits = () =>
        {
            if (sources.IsValueCreated)
                foreach (var (_, source) in sources.Value)
                {
                    if (source.IsReadOnly && !CanMoveEntities(source)) continue;
                    RestoreDoorCosts(source);
                    _pendingEntityMoves.TryGetValue(source.DataStartOffset, out var pending);
                    foreach (var entity in source.Entities)
                        if (entity.OriginalOrigin != null)
                            entity.Properties["origin"] = pending.Positions?.GetValueOrDefault(entity.SourceOffset - source.DataStartOffset)
                                ?? entity.OriginalOrigin;
                }
            scene?.RefreshMarkers();
            if (_collisionSearchTextBox != null) PopulateCollisionEntityTree(_collisionSearchTextBox.Text);
            if (preview != null && !preview.IsDisposed)
                preview.RefreshEdits(CurrentNavigation(maps[selected].Game), CurrentLights(maps[selected].Common));
            _refreshCollisionEdits?.Invoke();
        };

        void AttachInspectors<T>(T viewer) where T : Control, IMapInspectorHost
        {
            _propertyHost.Controls.Add(viewer.Inspectors);
            ThemeManager.ApplyTheme(viewer.Inspectors);
            viewer.InspectorChanged += () =>
            {
                if (viewer.HasInspector && viewer.Visible) _rightPane.Reveal();
                QueueWorkspace();
            };
            QueueWorkspace();
        }

        _activateMapTab = page =>
        {
            try
            {
                if (page == _renderedMapPage && iw4World != null)
                {
                    if (scene != null) return;
                    int source = Array.FindIndex(sources.Value, s => s.Data.DataStartOffset == paired?.EntityTextOffset);
                    scene = new Iw4WorldViewer(iw4World, zone.Data, _processResult!.Iw4Models, paired,
                        source >= 0 ? sources.Value[source].Data.Entities : [],
                        LightDefinitions(_processResult.Iw4Previews.Values),
                        CanEditIw4Map && paired != null && source >= 0 ? new Iw4MapTools(
                            (entity, position) => StageCollisionEntityMove(sources.Value[source].Data, entity, position),
                            entity => EditEntityOrigin(sources.Value[source].Data, entity), ClipState, StagePlayerClip,
                            _iw4Placements, MapEditChanged) : null, _openedFastFile?.FfFilePath) { Dock = DockStyle.Fill };
                    if (source >= 0) scene.EntityActivated += entity => SelectMapEntity(source, entity);
                    AttachInspectors(scene);
                    _renderedMapPage.Controls.Add(scene);
                    ThemeManager.ApplyTheme(scene);
                }
                else if (page == _renderedMapPage) ShowWorld(selected).RefreshEntities();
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
            if (IsReadOnlyMw2Pc64 && showEntities && asset.MapEntities.HasValue)
            {
                OpenMapPage(_entitiesPage);
                return true;
            }
            if (asset.Navigation is { } graph && !graph.Nodes.Any(n => n.HasPosition)) return false;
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
            if (showIw4Collision && paired != null)
            {
                iw4Geometry = new CollisionMapPreviewControl(paired, zone.Data) { Dock = DockStyle.Fill };
                collision_Map_AssetTabPage.Controls.Add(iw4Geometry);
                ThemeManager.ApplyTheme(iw4Geometry);
                return;
            }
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
            if (geometry.Length > 0 || maps.Length > 0 || iw4.Length > 0)
                _getCollisionEntityMapAction = (entity, preferRendered) =>
                {
                    if (_mapEntsData is not { } source || !entity.TryGetOrigin(out _)) return null;
                    if (source.IsReadOnly)
                    {
                        var collision = iw4.FirstOrDefault(m => m.EntityTextOffset == source.DataStartOffset);
                        if (collision == null) return null;
                        if (collision == paired && preferRendered)
                            return () => { OpenMapPage(_renderedMapPage); scene?.ShowEntity(entity); };
                        if (collision == paired && showIw4Collision)
                            return () => { OpenMapPage(collision_Map_AssetTabPage); iw4Geometry?.ShowEntity(entity, CanMoveEntities(source) ?
                                position => { StageCollisionEntityMove(source, entity, position); scene?.RefreshMarkers(); } : null); };
                        return () =>
                        {
                            using var viewer = new CollisionMapViewerForm(collision, zone.Data, entity.DisplayName, entity);
                            ThemeManager.ApplyTheme(viewer);
                            viewer.ShowDialog(this);
                        };
                    }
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
                            CanMoveEntities(source) ? position => StageCollisionEntityMove(source, entity, position) : null);
                    };
                };
            BuildEntitiesTabUI(_entitiesPage, sources.Value, maps.Length > 0 || paired != null, geometry.Length > 0 || iw4.Length > 0);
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
            var lightDefinitions = LightDefinitions(ranges);
            var navigation = CurrentNavigation(pair.Game);
            var lights = CurrentLights(pair.Common);
            Dictionary<int, WaWPropPose>? placements = null;
            bool canPlace = IsWaWPs3Open || WaWFeatures.Target is Platform.PC or Platform.Wii &&
                UsesWaWPendingEdits && pair.Collision.HasValue && _assetCatalog.Entries.Any(e =>
                    e.PoolOffset == pair.World.PoolOffset && e.Editable && e.TypeName == "gfx_map");
            if (canPlace && !_pendingPlacements.TryGetValue(pair.World.PoolOffset, out placements))
                _pendingPlacements[pair.World.PoolOffset] = placements = [];
            if (!_removedPlacements.TryGetValue(pair.World.PoolOffset, out var removedProps))
                _removedPlacements[pair.World.PoolOffset] = removedProps = [];
            bool hasGeometry = pair.Collision.HasValue && geometry.Any(r => r.PoolOffset == pair.ClipPool);
            var next = new WaWGraphicsWorldPreview(WorldName(pair.World), pair.World.GraphicsWorld!, pair.Collision,
                zone.Data, ranges, source?.Entities ?? [], navigation, lights, lightDefinitions, source != null && CanMoveEntities(source)
                    ? (entity, position) => StageCollisionEntityMove(source, entity, position)
                    : null, CanEditLights(pair.Common.PoolOffset) ? StagePrimaryLight : null, CanEditNavigation(pair.Game) && pair.Game.Navigation is { } graph
                    ? (node, link, removed) => StageNavigationLink(graph, node, link, removed) : null,
                placements, removedProps, ClipState, hasGeometry && CanEditPlayerClips(pair.ClipPool) ? StagePlayerClip : null,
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
            AttachInspectors(next);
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
