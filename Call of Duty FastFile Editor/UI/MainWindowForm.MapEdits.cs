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
