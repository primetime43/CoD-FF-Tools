using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

public static class WaWPrimaryLightEditor
{
    public static byte[] CreatePatch(ReadOnlySpan<byte> zone, WaWPrimaryLight original, WaWPrimaryLight updated)
    {
        if (!WaWModel.Contains(zone, original.RecordOffset, 1, 0x48) || original.Type is < 1 or > 3 ||
            zone[original.RecordOffset] != original.Type)
            throw new InvalidDataException("The light record is unavailable.");
        if (!Finite(updated.Color) || updated.Color.X < 0 || updated.Color.Y < 0 || updated.Color.Z < 0)
            throw new InvalidDataException("RGB values must be finite and nonnegative.");
        var direction = updated.Direction;
        if (original.Type is 1 or 2 && direction != original.Direction)
        {
            float length = direction.Length();
            if (!float.IsFinite(length) || length <= 0)
                throw new InvalidDataException("Enter a finite, nonzero direction.");
            direction /= length;
        }
        if (original.Type is 2 or 3 && (!Finite(updated.Origin) || !float.IsFinite(updated.Radius) || updated.Radius <= 0))
            throw new InvalidDataException("Enter a finite position and a positive radius.");
        if (original.Type == 2 && (!(updated.OuterCosine is >= 0 and <= 1 && updated.InnerCosine is >= 0 and <= 1) ||
            updated.InnerCosine < updated.OuterCosine))
            throw new InvalidDataException("Enter cone half-angles between 0° and 90°, with the inner angle no greater than the outer angle.");

        byte[] patch = zone.Slice(original.RecordOffset, 0x48).ToArray();
        WriteVector(patch, 0x08, updated.Color);
        if (original.Type is 1 or 2)
            WriteVector(patch, 0x14, direction);
        if (original.Type is 2 or 3)
        {
            WriteVector(patch, 0x20, updated.Origin);
            Write(patch, 0x2C, updated.Radius);
        }
        if (original.Type == 2)
        {
            Write(patch, 0x30, updated.OuterCosine);
            Write(patch, 0x34, updated.InnerCosine);
            if (updated.OuterCosine != original.OuterCosine)
            {
                float expanded = BinaryPrimitives.ReadSingleBigEndian(patch.AsSpan(0x38));
                Write(patch, 0x38, expanded == original.OuterCosine || !float.IsFinite(expanded)
                    ? updated.OuterCosine : Math.Min(expanded, updated.OuterCosine));
            }
        }
        return patch;
    }

    public static WaWPrimaryLight ReadPatch(ReadOnlySpan<byte> patch, WaWPrimaryLight original) => original with
    {
        Color = WaWGraphicsWorld.ReadVector(patch[0x08..]),
        Direction = WaWGraphicsWorld.ReadVector(patch[0x14..]),
        Origin = WaWGraphicsWorld.ReadVector(patch[0x20..]),
        Radius = BinaryPrimitives.ReadSingleBigEndian(patch[0x2C..]),
        OuterCosine = BinaryPrimitives.ReadSingleBigEndian(patch[0x30..]),
        InnerCosine = BinaryPrimitives.ReadSingleBigEndian(patch[0x34..])
    };

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static void WriteVector(byte[] patch, int offset, Vector3 value)
    {
        Write(patch, offset, value.X);
        Write(patch, offset + 4, value.Y);
        Write(patch, offset + 8, value.Z);
    }

    private static void Write(byte[] patch, int offset, float value) =>
        BinaryPrimitives.WriteSingleBigEndian(patch.AsSpan(offset), value);
}
