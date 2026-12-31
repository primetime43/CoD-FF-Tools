using System.Numerics;
using static System.Buffers.Binary.BinaryPrimitives;
using static FastFileLib.WaWPropPlacementEdit;

namespace FastFileLib.Iw4;

/// <summary>Fixed-width edits to a paired PS3 multiplayer graphics and collision world.</summary>
public static class Iw4MapEditor
{
    public static byte[] Prepare(byte[] zone, IReadOnlyDictionary<int, string> origins,
        IReadOnlyDictionary<int, WaWClipState> clips, IReadOnlyDictionary<int, WaWPropPose> placements)
    {
        var (world, map, ranges) = Read(zone);
        var data = (byte[])zone.Clone();
        if (origins.Count > 0)
        {
            if (map.EntityTextOffset < 0 || map.EntityTextLength < 1)
                throw new InvalidDataException("Missing inline entity text.");
            var text = zone.AsSpan(map.EntityTextOffset, map.EntityTextLength + 1);
            WaWMapEntityOriginEditor.Replace(text, origins).CopyTo(data, map.EntityTextOffset);
        }
        var brushes = map.ReadPlayerClips(zone).ToDictionary(c => c.Offset);
        foreach (var (offset, state) in clips)
        {
            if (!brushes.TryGetValue(offset, out var brush) || brush.IsReadOnly)
                throw new InvalidDataException($"Unverified player clip at 0x{offset:X}.");
            brush.Validate(state);
            if (state.BlocksPlayers != brush.Original.BlocksPlayers)
            {
                var flags = data.AsSpan(map.BoundsOffset + map.BrushCount * 24 + brush.Index * 4, 4);
                WriteUInt32BigEndian(flags, ReadUInt32BigEndian(flags) ^ WaWPlayerClip.Player);
            }
            if (state.Minimum == brush.Original.Minimum && state.Maximum == brush.Original.Maximum) continue;
            var bounds = data.AsSpan(map.BoundsOffset + brush.Index * 24, 24);
            WriteVector(bounds, (state.Minimum + state.Maximum) * 0.5f);
            WriteVector(bounds[12..], (state.Maximum - state.Minimum) * 0.5f);
        }
        foreach (var (index, pose) in placements)
        {
            if ((uint)index >= world.Placements.Length || world.InstanceOffset < 0)
                throw new InvalidDataException($"Invalid static placement #{index}.");
            WritePlacement(data, world, map, index, pose);
        }

        var (updated, collision, after) = Read(data);
        if (!after.SequenceEqual(ranges) || collision.EntityTextOffset != map.EntityTextOffset ||
            collision.BoundsOffset != map.BoundsOffset || updated.StaticModelOffset != world.StaticModelOffset ||
            updated.InstanceOffset != world.InstanceOffset)
            throw new InvalidDataException("Map edit changed a serialized table or asset boundary.");
        var saved = collision.ReadPlayerClips(data).ToDictionary(c => c.Offset);
        foreach (var (offset, expected) in clips)
        {
            if (!saved.TryGetValue(offset, out var clip) || clip.IsReadOnly ||
                clip.Original.BlocksPlayers != expected.BlocksPlayers ||
                Vector3.Distance(clip.Original.Minimum, expected.Minimum) > 0.01f ||
                Vector3.Distance(clip.Original.Maximum, expected.Maximum) > 0.01f)
                throw new InvalidDataException($"Could not verify player clip at 0x{offset:X}.");
        }
        if (updated.Placements.Length != world.Placements.Length) throw new InvalidDataException("Changed placement count.");
        for (int i = 0; i < world.Placements.Length; i++)
        {
            var row = updated.Placements[i];
            if (row.Collider?.Offset != world.Placements[i].Collider?.Offset ||
                placements.TryGetValue(i, out var pose) && (row.Transform == null || row.Origin != pose.Position ||
                    row.Scale != pose.Scale || row.Model.Result?.Offset != world.Placements[i].Model.Result?.Offset))
                throw new InvalidDataException($"Placement #{i} lost its transform or collision pairing. Check for overlapping origins.");
        }
        return data;
    }

    private static (GfxWorldHeader, CollisionMap, (int, XAssetType, int?, int?)[]) Read(byte[] data)
    {
        var walk = new Iw4ZoneReader(data).Read();
        var assets = walk.AssetList.Assets;
        var bodies = assets.Select(a => a.XAssetPtr?.Result).ToArray();
        if (!walk.ReachedPayloadEnd || walk.Allocations.ReplayedLargeBytes == null ||
            bodies.OfType<GfxWorld>().ToArray() is not [var graphics] ||
            bodies.OfType<CollisionMap>().ToArray() is not [var map] ||
            map.Type != XAssetType.ColMapMp || map.NamePtr.Kind != PointerKind.Offset || map.NamePtr.Raw != graphics.Header.Name.Raw)
            throw new InvalidDataException(walk.Error ?? "Map editing requires a complete MW2 PS3 walk and one paired world.");
        return (graphics.Header, map, assets.Select(a =>
            (a.PoolOffset, a.Type, a.XAssetPtr?.SourceOffset, a.XAssetPtr?.SourceLength)).ToArray());
    }

    public static bool CanPlace(WorldPlacement row, CollisionMap map) =>
        row.Pose.HasValue && row.Model.Result != null && row.Instance.HasValue &&
        (row.Collider.HasValue || !map.StaticInstances.Any(c => c.Origin == row.Origin));

    private static void WritePlacement(byte[] data, GfxWorldHeader world, CollisionMap map, int index, WaWPropPose pose)
    {
        var row = world.Placements[index];
        if (!CanPlace(row, map) || row.Pose is not { } old || row.Instance is not { } instance ||
            !(pose.Scale > 0) || !float.IsFinite(1 / pose.Scale) || !float.IsFinite(pose.Scale * pose.Scale) ||
            !float.IsFinite(pose.Position.LengthSquared()) || !float.IsFinite(pose.Angles.LengthSquared()))
            throw new InvalidDataException($"Invalid or ambiguous static placement #{index}.");
        var transform = data.AsSpan(world.StaticModelOffset + index * 44, 28);
        WriteVector(transform, pose.Position);
        bool rotate = old.Angles != pose.Angles;
        if (rotate)
            for (int i = 0; i < 3; i++) WriteUInt32BigEndian(transform[(12 + i * 4)..], Pack(pose.Axis(i, true)));
        WriteSingleBigEndian(transform[24..], pose.Scale);

        float ratio = pose.Scale / old.Scale;
        var change = rotate ? Matrix4x4.Transpose(old.Rotation) * pose.Rotation : Matrix4x4.Identity;
        Vector3 Move(Vector3 p) => pose.Position + Vector3.TransformNormal(p - old.Position, change) * ratio;
        // Transform the stored box conservatively. The collision and draw bounds can differ.
        void Bounds(int offset, Vector3 center, Vector3 half)
        {
            var size = (Vector3.Abs(Vector3.TransformNormal(Vector3.UnitX, change)) * half.X +
                Vector3.Abs(Vector3.TransformNormal(Vector3.UnitY, change)) * half.Y +
                Vector3.Abs(Vector3.TransformNormal(Vector3.UnitZ, change)) * half.Z) * ratio;
            var moved = Move(center);
            if (!float.IsFinite(moved.LengthSquared()) || !float.IsFinite(size.LengthSquared()) ||
                size.X < 0 || size.Y < 0 || size.Z < 0)
                throw new InvalidDataException($"Invalid bounds for placement #{index}.");
            WriteVector(data.AsSpan(offset), moved);
            WriteVector(data.AsSpan(offset + 12), size);
        }
        int instanceOffset = world.InstanceOffset + index * 36;
        Bounds(instanceOffset, instance.Center, instance.HalfSize);
        var reference = Move(instance.ReferencePoint);
        if (!float.IsFinite(reference.LengthSquared())) throw new InvalidDataException($"Invalid reference point for placement #{index}.");
        WriteVector(data.AsSpan(instanceOffset + 24), reference);
        if (row.Collider is not { } collider) return;
        WriteVector(data.AsSpan(collider.Offset + 4), pose.Position);
        if (rotate || pose.Scale != old.Scale)
        {
            var inverse = Matrix4x4.Transpose(pose.Rotation);
            for (int axis = 0; axis < 3; axis++)
            {
                var vector = data.AsSpan(collider.Offset + 16 + axis * 12, 12);
                WriteVector(vector, rotate ? Vector3.TransformNormal(pose.Axis(axis, false), inverse) / pose.Scale :
                    WaWGraphicsWorld.ReadVector(vector) / ratio);
            }
        }
        Bounds(collider.Offset + 52, collider.Center, collider.HalfSize);
    }
}
