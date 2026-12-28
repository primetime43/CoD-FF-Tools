using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Map-local preview state. The source scene remains available for export and exact resets.</summary>
internal sealed class WaWPropEdits(Vector3[] source)
{
    private readonly Dictionary<int, WaWPropPose> _changes = [];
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
        _index = prop.ModelIndex;
        _range = range;
        Original = new(prop.Origin, angles, scale);
        Current = _changes.GetValueOrDefault(_index, Original);
    }

    public void Apply(WaWPropPose pose)
    {
        if (Current == null || pose == Current) return;
        _preview ??= (Vector3[])source.Clone();
        var slice = _range.Start.._range.End;
        pose.TransformFrom(Original, source.AsSpan(slice), _preview.AsSpan(slice));
        Current = pose;
        if (pose == Original) _changes.Remove(_index);
        else _changes[_index] = pose;
    }

    public void UpdateBrushes(Vector3[] positions, int worldVertexCount)
    {
        // Brush updates only replace world vertices. Keep the edited prop suffix intact.
        source = positions;
        if (_preview != null) positions.AsSpan(0, worldVertexCount).CopyTo(_preview);
    }
}
