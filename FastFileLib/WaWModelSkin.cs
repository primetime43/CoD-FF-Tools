using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

internal readonly record struct WaWModelSkin(int BlendOffset, ushort One, ushort Two, ushort Three, ushort Four,
    int RigidOffset, int RigidCount, bool LittleEndian = false)
{
    internal const int BoneStride = 64;

    public bool TryRead(ReadOnlySpan<byte> zone, int vertices, int bones, out WaWVertexSkin[] weights)
    {
        const int rigidStride = 12;
        bool pc = LittleEndian;
        ushort Half(ReadOnlySpan<byte> data) => pc ? BinaryPrimitives.ReadUInt16LittleEndian(data) :
            BinaryPrimitives.ReadUInt16BigEndian(data);
        weights = [];
        if (vertices <= 0 || bones <= 0)
            return false;
        var result = new WaWVertexSkin[vertices];
        int vertex = 0;
        if (RigidCount != 0)
        {
            if (!WaWModel.Contains(zone, RigidOffset, RigidCount, rigidStride))
                return false;
            for (int i = 0; i < RigidCount; i++)
            {
                var record = zone[(RigidOffset + i * rigidStride)..];
                int bone = ReadBone(record), count = Half(record[2..]);
                if (bone < 0 || count > vertices - vertex)
                    return false;
                result.AsSpan(vertex, count).Fill(new WaWVertexSkin(bone, 0, 0, 0, Vector4.UnitX));
                vertex += count;
            }
        }

        int blendWords = One + Two * 3 + Three * 5 + Four * 7;
        if (One + Two + Three + Four != vertices - vertex)
        {
            if (bones != 1 || vertex != 0 || blendWords != 0)
                return false;
            result.AsSpan().Fill(new WaWVertexSkin(0, 0, 0, 0, Vector4.UnitX));
        }
        if (blendWords > 0)
        {
            if (!WaWModel.Contains(zone, BlendOffset, blendWords, 2))
                return false;
            var blend = zone.Slice(BlendOffset, blendWords * 2);
            ReadOnlySpan<int> groups = [One, Two, Three, Four];
            Span<int> joints = stackalloc int[4];
            Span<float> factors = stackalloc float[4];
            int word = 0;
            for (int size = 1; size <= 4; size++)
            for (int i = 0; i < groups[size - 1]; i++)
            {
                joints.Clear();
                factors.Clear();
                int remaining = ushort.MaxValue;
                for (int j = 0; j < size; j++)
                {
                    int bone = ReadBone(blend[(word++ * 2)..]);
                    if (bone < 0)
                        return false;
                    joints[j] = bone;
                    if (j == 0)
                        continue;
                    ushort value = Half(blend[(word++ * 2)..]);
                    remaining -= value;
                    factors[j] = value / (float)ushort.MaxValue;
                }
                if (remaining < 0)
                    return false;
                factors[0] = remaining / (float)ushort.MaxValue;
                result[vertex++] = new WaWVertexSkin(joints[0], joints[1], joints[2], joints[3], new Vector4(factors));
            }
        }
        weights = result;
        return true;

        int ReadBone(ReadOnlySpan<byte> entry)
        {
            ushort offset = Half(entry);
            return offset % BoneStride == 0 && offset / BoneStride < bones ? offset / BoneStride : -1;
        }
    }
}

public readonly record struct WaWVertexSkin(int Bone0, int Bone1, int Bone2, int Bone3, Vector4 Weights)
{
    public Vector3 Transform(Vector3 vertex, ReadOnlySpan<Matrix4x4> transforms)
    {
        Vector3 result = Vector3.Transform(vertex, transforms[Bone0]) * Weights.X;
        if (Weights.Y > 0) result += Vector3.Transform(vertex, transforms[Bone1]) * Weights.Y;
        if (Weights.Z > 0) result += Vector3.Transform(vertex, transforms[Bone2]) * Weights.Z;
        if (Weights.W > 0) result += Vector3.Transform(vertex, transforms[Bone3]) * Weights.W;
        return result;
    }
}
