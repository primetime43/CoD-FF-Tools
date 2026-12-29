namespace FastFileLib;

/// <summary>Snapshot one PC or Wii draw and its matching collision before a fixed-layout save.</summary>
public sealed class WaWFixedPlacementEdit
{
    private readonly int _pool, _index, _offset, _bounds, _collider;
    private readonly byte[] _original, _box, _collision;
    private readonly string? _name;
    private readonly WaWPropPose _pose;

    public WaWFixedPlacementEdit(byte[] zone, WaWAssetRange asset, int index, WaWPropPose pose, WaWPropCollision pairs)
    {
        if (asset.GraphicsWorld is not { GeometryOnly: true } world || (uint)index >= world.Models.Count ||
            world.Models[index] is not { Model: not null, BoundsOffset: >= 0 } draw || !pairs.BelongsTo(world))
            throw new InvalidDataException($"Missing native XModel placement #{index}.");
        if (draw.InstanceOffset < 0 || draw.InstanceOffset > zone.Length - draw.RecordSize ||
            draw.BoundsOffset > zone.Length - 28 ||
            FastFileConstants.ReadUInt32(zone, draw.PointerOffset, draw.InlinePlatform == Platform.PC) is < 0x80000001 or > 0x8FFFFFFF)
            throw new InvalidDataException($"Missing bounds or shared model reference for XModel #{index}.");
        _pool = asset.PoolOffset;
        _index = index;
        _offset = draw.InstanceOffset;
        _bounds = draw.BoundsOffset;
        _name = draw.Model.AssetName;
        _pose = pose;
        _original = zone.AsSpan(_offset, draw.RecordSize).ToArray();
        _box = zone.AsSpan(_bounds, 28).ToArray();
        _collider = pairs.ColliderOffset(index);
        _collision = _collider < 0 ? [] : zone.AsSpan(_collider, 80).ToArray();
    }

    internal static List<WaWPropPlacementEdit> Apply(byte[] source, byte[] data, Platform platform,
        IReadOnlyCollection<WaWFixedPlacementEdit>? placements, List<WaWAssetRange>? ranges)
    {
        List<WaWPropPlacementEdit> results = [];
        if (placements is not { Count: > 0 }) return results;
        if (platform is not (Platform.PC or Platform.Wii) || ranges == null)
            throw new InvalidDataException("This platform has no native placement writer.");
        var seen = new HashSet<int>();
        foreach (var group in placements.GroupBy(e => e._pool))
        {
            var asset = ranges.FirstOrDefault(r => r.PoolOffset == group.Key);
            var world = asset.GraphicsWorld ?? throw new InvalidDataException($"Missing graphics world at 0x{group.Key:X}.");
            var pairs = new WaWPropCollision(source, ranges, world);
            foreach (var request in group)
            {
                int index = request._index;
                if ((uint)index >= world.Models.Count || !seen.Add(request._offset))
                    throw new InvalidDataException($"Missing or duplicate XModel #{index}.");
                var draw = world.Models[index];
                int collider = pairs.ColliderOffset(index);
                if (draw.InlinePlatform != platform || draw.Model?.AssetName != request._name ||
                    draw.InstanceOffset != request._offset || draw.BoundsOffset != request._bounds ||
                    !source.AsSpan(draw.InstanceOffset, draw.RecordSize).SequenceEqual(request._original) ||
                    !source.AsSpan(draw.BoundsOffset, 28).SequenceEqual(request._box) || collider != request._collider ||
                    collider >= 0 && !source.AsSpan(collider, 80).SequenceEqual(request._collision))
                    throw new InvalidDataException($"XModel #{index} or its static collision changed since selection.");
                var edit = WaWPropPlacementEdit.Create(source, asset, index, request._pose);
                var collision = WaWPropCollisionEdit.Create(source, pairs, draw, edit);
                edit.Transform.CopyTo(data, edit.TransformOffset);
                edit.Bounds!.CopyTo(data, edit.BoundsOffset);
                if (collision != null) collision.Bytes.CopyTo(data, collision.Offset + 8);
                results.Add(edit with { Collision = collision });
            }
        }
        return results;
    }

    internal static void Verify(byte[] zone, List<WaWPropPlacementEdit> edits, List<WaWAssetRange>? ranges)
    {
        if (edits.Count == 0) return;
        if (ranges == null) throw new InvalidDataException("Missing placement records on reopen.");
        foreach (var group in edits.GroupBy(e => e.Pool))
        {
            var asset = ranges.FirstOrDefault(r => r.PoolOffset == group.Key);
            var world = asset.GraphicsWorld ?? throw new InvalidDataException("Saved graphics world is missing.");
            var pairs = new WaWPropCollision(zone, ranges, world);
            foreach (var edit in group)
            {
                edit.Verify(zone, asset);
                if (pairs.Find(edit.Index) != edit.Collision?.Index)
                    throw new InvalidDataException($"Saved XModel #{edit.Index} changed collision ownership.");
                edit.Collision?.Verify(zone, world.Models[edit.Index], ranges);
            }
        }
    }
}
