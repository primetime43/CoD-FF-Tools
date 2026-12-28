using System.Numerics;

namespace FastFileLib;

/// <summary>A graphics world placement in world units, pitch/yaw/roll degrees and uniform scale.</summary>
public readonly record struct WaWPropPose(Vector3 Position, Vector3 Angles, float Scale)
{
    private const float Radians = MathF.PI / 180;

    public Matrix4x4 Rotation =>
        Matrix4x4.CreateRotationX(Angles.Z * Radians) *
        Matrix4x4.CreateRotationY(Angles.X * Radians) *
        Matrix4x4.CreateRotationZ(Angles.Y * Radians);

    internal static Vector3 ReadAngles(Matrix4x4 matrix)
    {
        // X forward, Z up. At a vertical pitch, yaw and roll share one axis.
        float horizontal = new Vector2(matrix.M11, matrix.M12).Length();
        bool vertical = horizontal <= 1e-6f * MathF.Abs(matrix.M13);
        float pitch = MathF.Atan2(-matrix.M13, horizontal);
        float yaw = vertical ? MathF.Atan2(-matrix.M21, matrix.M22) : MathF.Atan2(matrix.M12, matrix.M11);
        float roll = vertical ? 0 : MathF.Atan2(matrix.M23, matrix.M33);
        return new Vector3(pitch, yaw, roll) / Radians;
    }

    public Vector3 Axis(int index, bool local)
    {
        var axis = index switch
        {
            0 => Vector3.UnitX, 1 => Vector3.UnitY, 2 => Vector3.UnitZ,
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };
        return local ? Vector3.TransformNormal(axis, Rotation) : axis;
    }

    /// <summary>Apply a drag relative to its initial pose. A step of zero disables snapping.</summary>
    public WaWPropPose Drag(int axis, bool local, bool rotate, float delta, float step)
    {
        delta = Snap(delta, step);
        if (delta == 0) return this;
        var direction = Axis(axis, local);
        if (!rotate) return this with { Position = Position + direction * delta };
        var rotation = Rotation * Matrix4x4.CreateFromAxisAngle(direction, delta * Radians);
        return this with { Angles = ReadAngles(rotation) };
    }

    internal static float Snap(float delta, float step) =>
        step > 0 ? MathF.Round(delta / step, MidpointRounding.AwayFromZero) * step : delta;

    // Start with the original placed mesh every time, preserving packed-axis rounding and avoiding drift.
    public void TransformFrom(WaWPropPose original, ReadOnlySpan<Vector3> source, Span<Vector3> destination)
    {
        if (source.Length != destination.Length) throw new ArgumentException("Vertex counts differ.");
        if (this == original)
        {
            source.CopyTo(destination);
            return;
        }
        var change = Angles == original.Angles ? Matrix4x4.Identity : Matrix4x4.Transpose(original.Rotation) * Rotation;
        change *= Scale / original.Scale;
        for (int i = 0; i < source.Length; i++)
            destination[i] = Position + Vector3.TransformNormal(source[i] - original.Position, change);
    }
}
