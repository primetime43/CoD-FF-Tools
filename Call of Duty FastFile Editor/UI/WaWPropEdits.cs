using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Map-local preview state. The source scene remains available for export and exact resets.</summary>
internal sealed class WaWPropEdits(Vector3[] source, Dictionary<int, WaWPropPose> changes, HashSet<int> removed)
{
    private Vector3[]? _preview;
    private int _index;
    private PreviewHighlight _range;

    public Vector3[] Positions => _preview ?? source;
    public WaWPropPose Original { get; private set; }
    public WaWPropPose? Current { get; private set; }

    public void Select(WaWPropPlacement? selection, PreviewHighlight range, WaWGraphicsWorld world, byte[] zone)
    {
        Current = null;
        if (selection is not { } prop || !world.Models[prop.ModelIndex].TryReadPose(zone, out var angles, out float scale))
            return;
        Select(prop.ModelIndex, range, new(prop.Origin, angles, scale));
    }

    public void Select(int index, PreviewHighlight range, WaWPropPose original)
    {
        _index = index;
        _range = range;
        Original = original;
        Current = changes.GetValueOrDefault(_index, Original);
    }

    public void Restore(WaWMapScene scene, WaWGraphicsWorld world, byte[] zone)
    {
        if (changes.Count == 0 && removed.Count == 0) return;
        foreach (var prop in scene.Props)
        {
            if (!removed.Contains(prop.ModelIndex) && !changes.ContainsKey(prop.ModelIndex)) continue;
            Select(prop, VertexRange(scene, prop), world, zone);
            if (removed.Contains(prop.ModelIndex)) Hide();
            else if (Current is { } pose) Preview(pose);
        }
        Current = null;
    }

    // Degenerate triangles cannot render or be picked. Keep the source and any
    // pending pose intact so restoring before Save recreates the previous view.
    public void Hide()
    {
        _preview ??= (Vector3[])source.Clone();
        _preview.AsSpan(_range.Start.._range.End).Fill(Original.Position);
    }

    // Each instance owns contiguous vertices. This survives GPU material batching and LOD changes.
    public static PreviewHighlight VertexRange(WaWMapScene scene, WaWPropPlacement prop)
    {
        int start = scene.WorldIndices.Length + prop.FirstTriangle * 3;
        int low = int.MaxValue, high = 0;
        foreach (int vertex in scene.AllIndices.AsSpan(start, prop.TriangleCount * 3))
        {
            low = Math.Min(low, vertex);
            high = Math.Max(high, vertex);
        }
        return new(low, high + 1);
    }

    public void Preview(WaWPropPose pose)
    {
        if (Current == null) return;
        _preview ??= (Vector3[])source.Clone();
        var slice = _range.Start.._range.End;
        pose.TransformFrom(Original, source.AsSpan(slice), _preview.AsSpan(slice));
        Current = pose;
    }

    public void Commit()
    {
        if (Current is not { } pose) return;
        if (pose == Original) changes.Remove(_index);
        else changes[_index] = pose;
    }

    public void UpdateBrushes(Vector3[] positions, int worldVertexCount)
    {
        // Brush updates only replace world vertices. Keep the edited prop suffix intact.
        source = positions;
        if (_preview != null) positions.AsSpan(0, worldVertexCount).CopyTo(_preview);
    }
}
