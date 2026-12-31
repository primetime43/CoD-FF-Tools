using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly Dictionary<int, WaWPropPose> _iw4Placements = [];
    private bool CanEditIw4Map => IsMw2Ps3Open && _processResult?.Iw4Worlds.Count == 1 &&
        _processResult.Iw4Collisions.Count == 1 && _processResult.Iw4Collisions.Values.Single() is
            { CompleteReplay: true, Type: FastFileLib.Iw4.XAssetType.ColMapMp, NamePtr.Kind: FastFileLib.Iw4.PointerKind.Offset } map &&
        map.NamePtr.Raw == _processResult.Iw4Worlds.Values.Single().NamePointer;

    private bool HasIw4MapChanges => IsMw2Ps3Open && HasPendingMapEdits;
    private bool _iw4MapMarkedDirty;

    private void MapEditChanged()
    {
        if (!IsMw2Ps3Open) { UpdateWaWSaveState(); return; }
        if (HasPendingMapEdits && !_hasUnsavedChanges)
        {
            _iw4MapMarkedDirty = _hasUnsavedChanges = true;
            if (!Text.EndsWith('*')) Text += "*";
        }
        else if (!HasPendingMapEdits && _iw4MapMarkedDirty)
        {
            if (_directZoneValueEdits == 0 && !_mw2LocalizedTextChanged && !_localizeNeedsRebuild &&
                _rawFileNodes?.Any(node => node.HasUnsavedChanges) != true)
            {
                _hasUnsavedChanges = false;
                Text = Text.TrimEnd('*');
            }
            _iw4MapMarkedDirty = false;
        }
        QueueWorkspace();
    }

    private readonly Dictionary<int, byte[]> _pendingLightEdits = new();
    private readonly Dictionary<int, Dictionary<int, WaWPropPose>> _pendingPlacements = [];
    private readonly Dictionary<int, HashSet<int>> _removedPlacements = [];
    private readonly Dictionary<int, (WaWPlayerClip Brush, WaWClipState State)> _pendingClips = [];
    private readonly Dictionary<int, (WaWNavigationGraph Graph, Dictionary<(int Node, int Link), bool> Links)> _pendingNavigationEdits = new();

    private sealed record DoorEdit(MapEntsData Source, WaWZombieDoor Door, int Cost);
    private readonly Dictionary<(int Offset, string Target), DoorEdit> _pendingDoorCosts = [];

    private bool HasPendingMapEdits => _iw4Placements.Count > 0 || _pendingEntityMoves.Count > 0 || _pendingLightEdits.Count > 0 || _pendingClips.Count > 0 ||
        _pendingNavigationEdits.Count > 0 || _pendingPlacements.Values.Any(edits => edits.Count != 0) || HasOtherMapEdits;
    private bool HasOtherMapEdits => _pendingDoorCosts.Count > 0 ||
        _removedPlacements.Values.Any(indices => indices.Count != 0);

    private bool CanEditPlayerClips(int pool) => IsWaWPs3Open ||
        WaWFeatures.Target is Platform.PC or Platform.Wii && UsesWaWPendingEdits &&
        _assetCatalog.Entries.Any(e => e.PoolOffset == pool && e.Editable && e.Body?.HasPlayerClips == true);

    private WaWFixedClipEdit FixedClipEdit(WaWPlayerClip brush, WaWClipState state)
    {
        var owner = _assetCatalog.Entries.FirstOrDefault(e => e.Body is { HasPlayerClips: true } body &&
            brush.Offset >= body.StartOffset && brush.Offset < body.EndOffset);
        if (owner == null || !owner.Editable)
            throw new InvalidDataException($"Brush #{brush.Index} is no longer editable.");
        return new(owner.PoolOffset, brush, state);
    }

    private void ClearPendingMapEdits()
    {
        _iw4MapMarkedDirty = false;
        _iw4Placements.Clear();
        _pendingEntityMoves.Clear();
        _pendingDoorCosts.Clear();
        _pendingLightEdits.Clear();
        _pendingPlacements.Clear();
        _removedPlacements.Clear();
        _pendingClips.Clear();
        _pendingNavigationEdits.Clear();
    }

    private ZoneAssetEntry? FixedEntityOwner(MapEntsData source) =>
        WaWFeatures.Target is Platform.PC or Platform.Wii && UsesWaWPendingEdits
            ? _assetCatalog.Entries.FirstOrDefault(e => e.Editable && e.Body?.InlineEntities is { } body &&
                body.HeaderOffset + 8 == source.SizeOffset && body.TextOffset == source.DataStartOffset &&
                body.TextLength == source.DataSize)
            : null;

    private bool CanMoveEntities(MapEntsData source) => IsWaWPs3Open || FixedEntityOwner(source) != null ||
        CanEditIw4Map && _processResult.Iw4Collisions.Values.Single().EntityTextOffset == source.DataStartOffset;

    private WaWFixedEntityEdit FixedEntityEdit(MapEntsData source, IReadOnlyDictionary<int, string> positions)
    {
        var owner = FixedEntityOwner(source) ?? throw new InvalidDataException("This entity text is read-only.");
        return new(owner.PoolOffset, owner.Body!.InlineEntities!.Value, source.RawText, positions);
    }

    private void EditEntityOrigin(MapEntsData source, MapEntity entity)
    {
        if (!CanMoveEntities(source) || !entity.TryGetOrigin(out var point)) return;
        using var dialog = new WaWValueEditDialog($"Move entity – {entity.DisplayName}",
            "Set the world position. All moves must fit the existing entity text allocation.",
            [("X", point.X), ("Y", point.Y), ("Z", point.Z)],
            values => StageCollisionEntityMove(source, entity, new(values[0], values[1], values[2])));
        if (dialog.ShowDialog(this) == DialogResult.OK) RefreshMapEdits();
    }

    private static byte[] PatchEntities(byte[] zone, MapEntsData source, IReadOnlyDictionary<int, string> positions,
        IEnumerable<DoorEdit> edits)
    {
        int offset = source.DataStartOffset;
        var original = zone.AsSpan(offset, source.DataSize);
        if (!string.Equals(System.Text.Encoding.Latin1.GetString(original).TrimEnd('\0'), source.RawText, StringComparison.Ordinal))
            throw new InvalidDataException("The entity text changed after the map was opened. Reopen the FastFile.");
        var costs = new Dictionary<int, int>();
        foreach (var edit in edits.Where(e => e.Source.DataStartOffset == offset))
        {
            if (edit.Source.RawText != source.RawText || edit.Door.ReadOnlyReason != null)
                throw new InvalidDataException($"Cannot change the cost of {edit.Door.Target}.");
            foreach (int i in edit.Door.Triggers)
                costs.Add(source.Entities[i].SourceOffset - offset, edit.Cost);
        }
        return WaWMapEntityOriginEditor.Replace(original, positions, costs);
    }

    private void StageDoorCost(MapEntsData source, WaWZombieDoor door, int? cost)
    {
        if (!IsWaWPs3Open || _wallSources == null || !_wallSources().Contains(source) || door.ReadOnlyReason != null)
            throw new InvalidOperationException("Reopen the map to edit this door.");
        var key = (source.DataStartOffset, door.Target);
        if (cost is int value && !door.Triggers.All(i => int.TryParse(source.Entities[i].OriginalZombieCost, out int original) && original == value))
        {
            var edit = new DoorEdit(source, door, value);
            var positions = _pendingEntityMoves.GetValueOrDefault(source.DataStartOffset).Positions ?? new();
            PatchEntities(_openedFastFile.OpenedFastFileZone.Data, source, positions,
                _pendingDoorCosts.Where(p => p.Key != key).Select(p => p.Value).Append(edit));
            _pendingDoorCosts[key] = edit;
        }
        else _pendingDoorCosts.Remove(key);
        UpdateWaWSaveState();
        RefreshMapEdits();
    }

    private void RestoreDoorCosts(MapEntsData source)
    {
        foreach (var entity in source.Entities)
            if (entity.OriginalZombieCost != null)
                entity.Properties["zombie_cost"] = entity.OriginalZombieCost;
        foreach (var edit in _pendingDoorCosts.Values.Where(e => e.Source.DataStartOffset == source.DataStartOffset))
            foreach (int i in edit.Door.Triggers)
                source.Entities[i].Properties["zombie_cost"] = edit.Cost.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private WaWClipState ClipState(WaWPlayerClip brush) =>
        _pendingClips.TryGetValue(brush.Offset, out var edit) ? edit.State : brush.Original;

    private IEnumerable<PendingChange> PendingMapChanges()
    {
        var ranges = _processResult.WaWAssetRanges;
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        foreach (var (index, pose) in _iw4Placements)
        {
            var graphics = _processResult.Iw4Worlds.Values.Single().Header;
            var model = graphics.Placements[index];
            var original = model.Pose!.Value;
            yield return new(ChangeArea.Map, "Placement", $"#{index}  {model.Model.Result?.GetDisplayName}",
                graphics.StaticModelOffset + index * 44, () => ChangeComparison.Different(
                    ("Position", original.Position, pose.Position), ("Pitch, yaw, roll", original.Angles, pose.Angles),
                    ("Scale", original.Scale, pose.Scale)), () => _iw4Placements.Remove(index));
        }
        foreach (var (key, edit) in _pendingDoorCosts)
        {
            var triggers = edit.Door.Triggers;
            yield return new(ChangeArea.Map, "Door cost", key.Target, edit.Source.Entities[triggers[0]].SourceOffset,
                () => triggers.Select(i => new ChangeDetail($"Trigger #{i}", edit.Source.Entities[i].OriginalZombieCost!, edit.Cost.ToString())),
                () => _pendingDoorCosts.Remove(key));
        }
        foreach (var (offset, pending) in _pendingEntityMoves)
        {
            foreach (var entity in pending.Source.Entities)
            {
                int key = entity.SourceOffset - offset;
                if (!pending.Positions.TryGetValue(key, out var position)) continue;
                yield return new(ChangeArea.Map, "Entity", entity.DisplayName, entity.SourceOffset,
                    () => [new("Origin", entity.OriginalOrigin ?? "", position)], () =>
                    {
                        pending.Positions.Remove(key);
                        if (pending.Positions.Count == 0) _pendingEntityMoves.Remove(offset);
                    });
            }
        }
        foreach (var (offset, patch) in _pendingLightEdits)
        {
            var original = ranges.SelectMany(a => a.PrimaryLights ?? []).First(l => l.RecordOffset == offset);
            var current = WaWPrimaryLightEditor.ReadPatch(patch, original);
            yield return new(ChangeArea.Map, "Light", $"#{original.Index}  {original.DefinitionName ?? WaWLightOverlay.TypeName(original.Type)}", offset,
                () => ChangeComparison.Different(
                    ("Color", original.Color, current.Color), ("Direction", original.Direction, current.Direction),
                    ("Position", original.Origin, current.Origin), ("Radius", original.Radius, current.Radius),
                    ("Inner cosine", original.InnerCosine, current.InnerCosine), ("Outer cosine", original.OuterCosine, current.OuterCosine)),
                () => _pendingLightEdits.Remove(offset));
        }
        foreach (var (offset, (brush, state)) in _pendingClips)
            yield return new(ChangeArea.Map, "Player clip", $"#{brush.Index}  {brush.Material}", offset,
                () => ChangeComparison.Different(("Blocks players", brush.Original.BlocksPlayers, state.BlocksPlayers),
                    ("Minimum", brush.Original.Minimum, state.Minimum), ("Maximum", brush.Original.Maximum, state.Maximum)),
                () => _pendingClips.Remove(offset));
        foreach (var (offset, pending) in _pendingNavigationEdits)
            foreach (var (key, removed) in pending.Links)
            {
                var link = pending.Graph.Nodes[key.Node].Links[key.Link];
                yield return new(ChangeArea.Map, "Navigation", $"Node {key.Node} → {link.TargetIndex}  ·  link {key.Link}", link.Offset,
                    () => [new("Path", link.IsRemoved ? "Removed" : "Active", removed ? "Removed" : "Active")], () =>
                    {
                        pending.Links.Remove(key);
                        if (pending.Links.Count == 0) _pendingNavigationEdits.Remove(offset);
                    });
            }
        foreach (int pool in _pendingPlacements.Keys.Union(_removedPlacements.Keys))
        {
            var world = ranges.First(r => r.PoolOffset == pool).GraphicsWorld!;
            var moves = _pendingPlacements.GetValueOrDefault(pool);
            var removed = _removedPlacements.GetValueOrDefault(pool);
            foreach (int index in (moves?.Keys.AsEnumerable() ?? []).Union(removed ?? []))
            {
                var model = world.Models[index];
                string name = $"#{index}  {model.Model?.AssetName}";
                if (removed?.Contains(index) == true)
                    yield return new(ChangeArea.Map, "Removal", name, model.InstanceOffset,
                        () => [new("Model and collision", "Present", "Removed")], () => removed.Remove(index));
                if (moves == null || !moves.TryGetValue(index, out var pose)) continue;
                model.TryReadTransform(zone, out var matrix);
                model.TryReadPose(zone, out var angles, out float scale);
                yield return new(ChangeArea.Map, "Placement", name + (removed?.Contains(index) == true ? " (hidden by removal)" : ""),
                    model.InstanceOffset, () => ChangeComparison.Different(("Position", matrix.Translation, pose.Position),
                        ("Pitch, yaw, roll", angles, pose.Angles), ("Scale", scale, pose.Scale)), () => moves.Remove(index));
            }
        }
    }

    private void StagePlayerClip(WaWPlayerClip brush, WaWClipState state)
    {
        brush.Validate(state);
        if (state == brush.Original) _pendingClips.Remove(brush.Offset);
        else _pendingClips[brush.Offset] = (brush, state);
        MapEditChanged();
    }

    private bool CanEditLights(int pool) => IsWaWPs3Open ||
        WaWFeatures.Target is Platform.PC or Platform.Wii && UsesWaWPendingEdits &&
        _assetCatalog.Entries.Any(e => e.PoolOffset == pool && e.TypeName == "com_map" && e.Editable);

    private WaWPrimaryLight StagePrimaryLight(WaWPrimaryLight light, WaWPrimaryLight updated)
    {
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        var originalBytes = zone.AsSpan(light.RecordOffset, 0x48);
        var original = WaWPrimaryLightEditor.ReadPatch(originalBytes, light);
        byte[] patch = WaWPrimaryLightEditor.CreatePatch(zone, original, updated);
        if (_pendingLightEdits.TryGetValue(light.RecordOffset, out var prior) && prior.AsSpan().SequenceEqual(patch))
            return WaWPrimaryLightEditor.ReadPatch(prior, light);
        if (originalBytes.SequenceEqual(patch))
            _pendingLightEdits.Remove(light.RecordOffset);
        else
            _pendingLightEdits[light.RecordOffset] = patch;
        UpdateWaWSaveState();
        return WaWPrimaryLightEditor.ReadPatch(patch, light);
    }

    private bool CanEditNavigation(WaWAssetRange asset) => asset.Navigation is { CanEditLinks: true } &&
        (IsWaWPs3Open || WaWFeatures.Target is Platform.PC or Platform.Wii && UsesWaWPendingEdits &&
            _assetCatalog.Entries.Any(e => e.PoolOffset == asset.PoolOffset && e.Editable));

    private WaWNavigationGraph StageNavigationLink(WaWNavigationGraph graph, int node, int link, bool removed)
    {
        var key = (node, link);
        int offset = graph.HeaderOffset;
        var changes = _pendingNavigationEdits.TryGetValue(offset, out var pending)
            ? new Dictionary<(int, int), bool>(pending.Links) : new();
        if (graph.Nodes[node].Links[link].IsRemoved == removed)
            changes.Remove(key);
        else
            changes[key] = removed;
        _ = WaWNavigationLinkEditor.CreatePatch(_openedFastFile.OpenedFastFileZone.Data, graph, changes);
        if (changes.Count == 0)
            _pendingNavigationEdits.Remove(offset);
        else
            _pendingNavigationEdits[offset] = (graph, changes);
        UpdateWaWSaveState();
        return WaWNavigationLinkEditor.WithEdits(graph, changes);
    }

}
