using System.Numerics;
using FastFileLib.GameDefinitions;
using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileLib;

/// <summary>A fixed-width PS3 graphics-world edit identified by pool slot and draw instance.</summary>
internal sealed record WaWPropPlacementEdit(int Pool, int Index, string? ModelName, WaWPropPose Pose, bool Rotated,
    int TransformOffset, byte[] Transform, int BoundsOffset, byte[]? Bounds)
{
    public WaWPropCollisionEdit? Collision { get; init; }

    public static WaWPropPlacementEdit Create(byte[] zone, WaWAssetRange asset, int index, WaWPropPose pose)
    {
        var instance = RequireInstance(asset, index);
        if (!Finite(pose.Position) || !Finite(pose.Angles) || !(pose.Scale > 0) || !float.IsFinite(pose.Scale * pose.Scale))
            throw new InvalidDataException($"Invalid position, angles or scale for XModel instance {index}.");
        if (asset.EndOffset > zone.Length || !instance.TryReadTransform(zone, out var before))
            throw new InvalidDataException($"Cannot read the original transform for XModel instance {index}.");

        int offset = instance.InstanceOffset + 4;
        var bytes = zone.AsSpan(offset, 28).ToArray();
        WriteVector(bytes, pose.Position);
        bool rotate = pose.Angles != WaWPropPose.ReadAngles(before);
        if (rotate)
        {
            // Preserve the original packed directions on translation and scale-only edits.
            for (int axis = 0; axis < 3; axis++)
                WriteUInt32BigEndian(bytes.AsSpan(12 + axis * 4), Pack(pose.Axis(axis, true)));
        }
        float originalScale = ReadSingleBigEndian(bytes.AsSpan(24));
        WriteSingleBigEndian(bytes.AsSpan(24), pose.Scale);

        byte[]? bounds = null;
        if (instance.BoundsOffset >= 0)
        {
            var old = WaWModelBounds.Read(zone.AsSpan(instance.BoundsOffset));
            ValidateBounds(old, index);
            WaWModelBounds updated;
            if (rotate)
            {
                // Use the quantized axes the game will read. Project all eight local box corners.
                var local = instance.Model!.Bounds;
                ValidateBounds(local, index);
                var x = WaWGraphicsWorld.ReadPackedDirection(bytes.AsSpan(12)) * pose.Scale;
                var y = WaWGraphicsWorld.ReadPackedDirection(bytes.AsSpan(16)) * pose.Scale;
                var z = WaWGraphicsWorld.ReadPackedDirection(bytes.AsSpan(20)) * pose.Scale;
                updated = TransformBounds(local, pose.Position, x, y, z);
            }
            else
            {
                // Retain the compiler's tighter extents when the orientation did not change.
                float ratio = pose.Scale / originalScale;
                updated = new(pose.Position + (old.Min - before.Translation) * ratio,
                    pose.Position + (old.Max - before.Translation) * ratio);
            }
            ValidateBounds(updated, index);
            bounds = new byte[24];
            WriteVector(bounds, updated.Min);
            WriteVector(bounds.AsSpan(12), updated.Max);
        }
        return new(asset.PoolOffset, index, instance.Model!.AssetName, pose, rotate, offset, bytes, instance.BoundsOffset, bounds);
    }

    public void Verify(byte[] zone, WaWAssetRange asset)
    {
        var model = RequireInstance(asset, Index);
        if (model.Model!.AssetName != ModelName || !model.TryReadTransform(zone, out var transform) ||
            transform.Translation != Pose.Position || ReadSingleBigEndian(zone.AsSpan(model.InstanceOffset + 0x1C)) != Pose.Scale ||
            !zone.AsSpan(model.InstanceOffset + 4, Transform.Length).SequenceEqual(Transform) ||
            (Bounds != null && (model.BoundsOffset < 0 || !zone.AsSpan(model.BoundsOffset, 24).SequenceEqual(Bounds))))
            throw new InvalidDataException($"Could not verify saved XModel instance {Index} in graphics world 0x{Pool:X}.");
        if (!Rotated) return;
        // Compare axes rather than Euler angles, which are ambiguous at a vertical pitch.
        for (int i = 0; i < 3; i++)
        {
            var direction = WaWGraphicsWorld.ReadPackedDirection(zone.AsSpan(model.InstanceOffset + 0x10 + 4 * i));
            var error = Vector3.Abs(direction - Pose.Axis(i, true));
            if (error.X > 0.501f / 1023 || error.Y > 0.501f / 1023 || error.Z > 0.501f / 511)
                throw new InvalidDataException($"Saved rotation differs for XModel instance {Index} in graphics world 0x{Pool:X}.");
        }
    }

    private static WaWWorldModel RequireInstance(WaWAssetRange asset, int index)
    {
        if (asset.TypeId != (uint)CoD5AssetTypePS3.gfx_map || asset.GraphicsWorld is not { } world ||
            (uint)index >= world.Models.Count)
            throw new InvalidDataException($"Missing graphics world or XModel instance {index}.");
        var instance = world.Models[index];
        if (instance.Model == null || instance.InstanceOffset < asset.StartOffset || instance.InstanceOffset > asset.EndOffset - 0x3C ||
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

    private static uint Pack(Vector3 axis)
    {
        static uint Signed(float coordinate, int max) =>
            (uint)(int)MathF.Round(Math.Clamp(coordinate, -1, 1) * max) & (uint)(max * 2 + 1);
        return Signed(axis.X, 1023) | (Signed(axis.Y, 1023) << 11) | (Signed(axis.Z, 511) << 22);
    }

    internal static void WriteVector(Span<byte> destination, Vector3 vector)
    {
        WriteSingleBigEndian(destination, vector.X);
        WriteSingleBigEndian(destination[4..], vector.Y);
        WriteSingleBigEndian(destination[8..], vector.Z);
    }
}
