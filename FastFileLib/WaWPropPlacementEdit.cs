using System.Numerics;
using FastFileLib.GameDefinitions;
using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileLib;

/// <summary>A fixed-width graphics-world edit identified by pool slot and draw instance.</summary>
internal sealed record WaWPropPlacementEdit(int Pool, int Index, string? ModelName, WaWPropPose Pose, bool Rotated,
    int TransformOffset, byte[] Transform, int BoundsOffset, byte[]? Bounds)
{
    public WaWPropCollisionEdit? Collision { get; init; }

    public static WaWPropPlacementEdit Create(byte[] zone, WaWAssetRange asset, int index, WaWPropPose pose)
    {
        var instance = RequireInstance(asset, index);
        if (!Finite(pose.Position) || !Finite(pose.Angles) || !(pose.Scale > 0) || !float.IsFinite(pose.Scale * pose.Scale))
            throw new InvalidDataException($"Invalid position, angles or scale for XModel instance {index}.");
        if (asset.EndOffset > zone.Length || !instance.TryReadTransform(zone, out var before, out float oldScale))
            throw new InvalidDataException($"Cannot read the original transform for XModel instance {index}.");

        bool pc = instance.InlinePlatform == Platform.PC;
        bool wii = instance.InlinePlatform == Platform.Wii;
        bool rotate = pose.Angles != WaWPropPose.ReadAngles(before);
        float ratio = pose.Scale / oldScale;
        if (!(ratio > 0) || !float.IsFinite(ratio) || !float.IsFinite(1 / pose.Scale))
            throw new InvalidDataException($"Invalid scale for XModel #{index}.");

        // PC and Wii use a 52-byte float transform. PS3 packs the axes into three words.
        var bytes = zone.AsSpan(instance.TransformOffset, pc || wii ? 52 : 28).ToArray();
        WriteVector(bytes.AsSpan(wii ? 36 : 0), pose.Position, pc);
        if (pc) WriteSingleLittleEndian(bytes.AsSpan(48), pose.Scale);
        else WriteSingleBigEndian(bytes.AsSpan(wii ? 48 : 24), pose.Scale);
        if (rotate || wii && oldScale != pose.Scale)
        {
            // Keep original directions on moves. Only Wii bakes scale into the basis.
            for (int axis = 0; axis < 3; axis++)
            {
                var direction = rotate ? pose.Axis(axis, true) * (wii ? pose.Scale : 1)
                    : Vector3.TransformNormal(pose.Axis(axis, false), before) * ratio;
                if (pc || wii) WriteVector(bytes.AsSpan((pc ? 12 : 0) + axis * 12), direction, pc);
                else WriteUInt32BigEndian(bytes.AsSpan(12 + axis * 4), Pack(direction));
            }
        }

        byte[]? bounds = null;
        if (instance.BoundsOffset >= 0)
        {
            var box = zone.AsSpan(instance.BoundsOffset, 24);
            WaWModelBounds old = new(WaWCollisionMap.ReadVector(box, pc), WaWCollisionMap.ReadVector(box[12..], pc));
            ValidateBounds(old, index);
            WaWModelBounds updated;
            if (rotate)
            {
                var local = instance.Model!.Bounds;
                ValidateBounds(local, index);
                if ((pc || wii) && local.Min == local.Max)
                    throw new InvalidDataException($"No local bounds for XModel #{index}.");
                // Use the quantized axes for PS3 and the full float basis for PC and Wii.
                Vector3 Axis(int i) => (pc || wii ? pose.Axis(i, true) :
                    WaWGraphicsWorld.ReadPackedDirection(bytes.AsSpan(12 + 4 * i))) * pose.Scale;
                updated = TransformBounds(local, pose.Position, Axis(0), Axis(1), Axis(2));
            }
            else
            {
                // Retain the compiler's tighter extents when the orientation did not change.
                updated = new(pose.Position + (old.Min - before.Translation) * ratio,
                    pose.Position + (old.Max - before.Translation) * ratio);
            }
            ValidateBounds(updated, index);
            bounds = new byte[24];
            WriteVector(bounds, updated.Min, pc);
            WriteVector(bounds.AsSpan(12), updated.Max, pc);
        }
        return new(asset.PoolOffset, index, instance.Model!.AssetName, pose, rotate,
            instance.TransformOffset, bytes, instance.BoundsOffset, bounds);
    }

    public void Verify(byte[] zone, WaWAssetRange asset)
    {
        var model = RequireInstance(asset, Index);
        if (model.Model!.AssetName != ModelName || !model.TryReadTransform(zone, out var transform, out float scale) ||
            transform.Translation != Pose.Position || scale != Pose.Scale ||
            !zone.AsSpan(model.TransformOffset, Transform.Length).SequenceEqual(Transform) ||
            (Bounds != null && (model.BoundsOffset < 0 || !zone.AsSpan(model.BoundsOffset, 24).SequenceEqual(Bounds))))
            throw new InvalidDataException($"Could not verify saved XModel instance {Index} in graphics world 0x{Pool:X}.");
        if (!Rotated) return;
        // Compare axes rather than Euler angles, which are ambiguous at a vertical pitch.
        for (int i = 0; i < 3; i++)
        {
            if (model.InlinePlatform != null)
            {
                var axis = Vector3.TransformNormal(Pose.Axis(i, false), transform) / scale;
                if (Vector3.Distance(axis, Pose.Axis(i, true)) > 0.00001f)
                    throw new InvalidDataException($"Saved rotation differs for XModel #{Index}.");
                continue;
            }
            var direction = WaWGraphicsWorld.ReadPackedDirection(zone.AsSpan(model.InstanceOffset + 0x10 + 4 * i));
            var error = Vector3.Abs(direction - Pose.Axis(i, true));
            if (error.X > 0.501f / 1023 || error.Y > 0.501f / 1023 || error.Z > 0.501f / 511)
                throw new InvalidDataException($"Saved rotation differs for XModel instance {Index} in graphics world 0x{Pool:X}.");
        }
    }

    private static WaWWorldModel RequireInstance(WaWAssetRange asset, int index)
    {
        if (asset.GraphicsWorld is not { } world ||
            asset.TypeId != (world.GeometryOnly ? (uint)CoD5AssetTypePC.gfx_map : (uint)CoD5AssetTypePS3.gfx_map) ||
            (uint)index >= world.Models.Count)
            throw new InvalidDataException($"Missing graphics world or XModel instance {index}.");
        var instance = world.Models[index];
        if (instance.Model == null || instance.InstanceOffset < asset.StartOffset || instance.InstanceOffset > asset.EndOffset - instance.RecordSize ||
            instance.BoundsOffset >= 0 && (instance.BoundsOffset < asset.StartOffset || instance.BoundsOffset > asset.EndOffset - 0x1C))
            throw new InvalidDataException($"Invalid XModel instance {index} in graphics world 0x{asset.PoolOffset:X}.");
        return instance;
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.LengthSquared());

    internal static WaWModelBounds TransformBounds(WaWModelBounds local, Vector3 position, Vector3 x, Vector3 y, Vector3 z)
    {
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        for (int corner = 0; corner < 8; corner++)
        {
            var point = position + x * ((corner & 1) == 0 ? local.Min.X : local.Max.X)
                + y * ((corner & 2) == 0 ? local.Min.Y : local.Max.Y)
                + z * ((corner & 4) == 0 ? local.Min.Z : local.Max.Z);
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }
        return new(min, max);
    }

    internal static void ValidateBounds(WaWModelBounds bounds, int index)
    {
        if (!Finite(bounds.Min) || !Finite(bounds.Max) || Vector3.Min(bounds.Min, bounds.Max) != bounds.Min)
            throw new InvalidDataException($"Invalid bounds for XModel instance {index}.");
    }

    internal static uint Pack(Vector3 axis)
    {
        static uint Signed(float coordinate, int max) =>
            (uint)(int)MathF.Round(Math.Clamp(coordinate, -1, 1) * max) & (uint)(max * 2 + 1);
        return Signed(axis.X, 1023) | (Signed(axis.Y, 1023) << 11) | (Signed(axis.Z, 511) << 22);
    }

    internal static void WriteVector(Span<byte> destination, Vector3 vector, bool pc = false)
    {
        if (pc)
        {
            WriteSingleLittleEndian(destination, vector.X);
            WriteSingleLittleEndian(destination[4..], vector.Y);
            WriteSingleLittleEndian(destination[8..], vector.Z);
            return;
        }
        WriteSingleBigEndian(destination, vector.X);
        WriteSingleBigEndian(destination[4..], vector.Y);
        WriteSingleBigEndian(destination[8..], vector.Z);
    }
}
