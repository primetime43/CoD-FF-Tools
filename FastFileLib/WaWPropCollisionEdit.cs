using System.Numerics;
using static System.Buffers.Binary.BinaryPrimitives;
using static FastFileLib.WaWPropPlacementEdit;

namespace FastFileLib;

/// <summary>Keep the 8-byte sector and XModel header. Replace origin, inverse basis and world bounds.</summary>
internal sealed record WaWPropCollisionEdit(int Pool, int Index, int Offset, byte[] Bytes)
{
    public static WaWPropCollisionEdit? Create(byte[] zone, WaWPropCollision pairs, WaWWorldModel draw, WaWPropPlacementEdit edit)
    {
        if (pairs.Find(edit.Index) is not int index) return null;
        var clip = pairs.Clip;
        var c = clip.CollisionMap!.Value.StaticModels[index];
        int offset = c.Offset;
        if (offset < clip.StartOffset || offset > clip.EndOffset - 0x50 ||
            ReadUInt32BigEndian(zone.AsSpan(offset + 4)) != c.ModelPointer ||
            ReadUInt32BigEndian(zone.AsSpan(draw.InstanceOffset + 0x20)) != c.ModelPointer ||
            !draw.TryReadTransform(zone, out var before) || !WaWPropCollision.Matches(c, before))
            throw new InvalidDataException($"Static collider #{index} no longer matches XModel #{edit.Index}.");

        var pose = edit.Pose;
        float oldScale = ReadSingleBigEndian(zone.AsSpan(draw.InstanceOffset + 0x1C));
        float ratio = pose.Scale / oldScale;
        if (!(ratio > 0) || !float.IsFinite(ratio) || !float.IsFinite(1 / pose.Scale))
            throw new InvalidDataException($"Cannot represent the collision scale for XModel #{edit.Index}.");
        var bytes = zone.AsSpan(offset + 8, 72).ToArray();
        WriteVector(bytes, pose.Position);
        WaWModelBounds bounds = new(c.Minimum, c.Maximum);
        ValidateBounds(bounds, edit.Index);
        if (!edit.Rotated)
        {
            // Preserve the compiler's precise inverse on moves, including sub-quantization angles.
            if (pose.Scale != oldScale)
            {
                WriteVector(bytes.AsSpan(12), c.InverseAxisX / ratio);
                WriteVector(bytes.AsSpan(24), c.InverseAxisY / ratio);
                WriteVector(bytes.AsSpan(36), c.InverseAxisZ / ratio);
            }
            bounds = new(pose.Position + (c.Minimum - c.Origin) * ratio, pose.Position + (c.Maximum - c.Origin) * ratio);
        }
        else
        {
            var rotation = pose.Rotation;
            var inverse = Matrix4x4.Transpose(rotation) * (1 / pose.Scale);
            var x = Vector3.TransformNormal(Vector3.UnitX, inverse);
            var y = Vector3.TransformNormal(Vector3.UnitY, inverse);
            var z = Vector3.TransformNormal(Vector3.UnitZ, inverse);
            WriteVector(bytes.AsSpan(12), x);
            WriteVector(bytes.AsSpan(24), y);
            WriteVector(bytes.AsSpan(36), z);

            // Collision surfaces can be much smaller than the visible mesh.
            var surfaces = draw.Model!.CollisionSurfaces;
            var forward = rotation * pose.Scale;
            if (surfaces.Count == 0)
            {
                // With no local surfaces, conservatively transform the old world box through model space.
                Vector3 Map(Vector3 row) => Vector3.TransformNormal(row, forward);
                bounds = TransformBounds(new(c.Minimum - c.Origin, c.Maximum - c.Origin), pose.Position,
                    Map(c.InverseAxisX), Map(c.InverseAxisY), Map(c.InverseAxisZ));
            }
            else
            {
                var a = Vector3.TransformNormal(Vector3.UnitX, forward);
                var b = Vector3.TransformNormal(Vector3.UnitY, forward);
                var d = Vector3.TransformNormal(Vector3.UnitZ, forward);
                Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
                foreach (var surface in surfaces)
                {
                    ValidateBounds(surface.Bounds, edit.Index);
                    var box = TransformBounds(surface.Bounds, pose.Position, a, b, d);
                    min = Vector3.Min(min, box.Min);
                    max = Vector3.Max(max, box.Max);
                }
                bounds = new(min, max);
            }
        }
        ValidateBounds(bounds, edit.Index);
        WriteVector(bytes.AsSpan(48), bounds.Min);
        WriteVector(bytes.AsSpan(60), bounds.Max);
        return new(clip.PoolOffset, index, offset, bytes);
    }

    public void Verify(byte[] zone, WaWWorldModel draw, IReadOnlyList<WaWAssetRange> ranges)
    {
        var map = ranges.FirstOrDefault(r => r.PoolOffset == Pool).CollisionMap;
        if (map == null || (uint)Index >= map.Value.StaticModels.Count)
            throw new InvalidDataException($"Missing static collider #{Index} in collision map 0x{Pool:X}.");
        var c = map.Value.StaticModels[Index];
        if (c.NextInSector != 0 || c.ModelPointer != ReadUInt32BigEndian(zone.AsSpan(draw.InstanceOffset + 0x20)) ||
            !draw.TryReadTransform(zone, out var transform) || !WaWPropCollision.Matches(c, transform) ||
            !zone.AsSpan(c.Offset + 8, Bytes.Length).SequenceEqual(Bytes))
            throw new InvalidDataException($"Saved static collider #{Index} does not match the XModel placement.");
    }
}
