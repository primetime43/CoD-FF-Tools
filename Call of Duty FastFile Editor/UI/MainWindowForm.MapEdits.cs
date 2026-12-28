using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly Dictionary<int, byte[]> _pendingLightEdits = new();
    private readonly Dictionary<int, Dictionary<int, WaWPropPose>> _pendingPlacements = [];
    private readonly Dictionary<int, HashSet<int>> _removedPlacements = [];
    private readonly Dictionary<int, (WaWPlayerClip Brush, WaWClipState State)> _pendingClips = [];
    private readonly Dictionary<int, (WaWNavigationGraph Graph, Dictionary<(int Node, int Link), bool> Links)> _pendingNavigationEdits = new();

    private bool HasPendingMapEdits => _pendingEntityMoves.Count > 0 || _pendingLightEdits.Count > 0 ||
        _pendingNavigationEdits.Count > 0 || _pendingPlacements.Values.Any(edits => edits.Count != 0) ||
        _removedPlacements.Values.Any(indices => indices.Count != 0) || _pendingClips.Count != 0;

    private void ClearPendingMapEdits()
    {
        _pendingEntityMoves.Clear();
        _pendingLightEdits.Clear();
        _pendingPlacements.Clear();
        _removedPlacements.Clear();
        _pendingClips.Clear();
        _pendingNavigationEdits.Clear();
    }

    private WaWClipState ClipState(WaWPlayerClip brush) =>
        _pendingClips.TryGetValue(brush.Offset, out var edit) ? edit.State : brush.Original;

    private IEnumerable<PendingChange> PendingMapChanges()
    {
        var ranges = _processResult.WaWAssetRanges;
        var zone = _openedFastFile.OpenedFastFileZone.Data;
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
            yield return new(ChangeArea.Map, "Light", $"#{original.Index}  {original.DefinitionName}", offset,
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
        UpdateWaWSaveState();
    }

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
