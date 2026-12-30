using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWXAnimTransform(Quaternion? Rotation, Vector3? Translation);

public sealed class WaWXAnimPose
{
    private readonly WaWXAnimTrack<Quaternion>?[] rotations;
    private readonly WaWXAnimTrack<Vector3>?[] translations;
    private readonly WaWXAnimTrack<Vector3>? rootTranslation;
    private readonly WaWXAnimTrack<Quaternion>? rootRotation;

    internal WaWXAnimPose(WaWXAnimTrack<Quaternion>?[] rotations, WaWXAnimTrack<Vector3>?[] translations,
        WaWXAnimTrack<Vector3>? rootTranslation, WaWXAnimTrack<Quaternion>? rootRotation)
    {
        this.rotations = rotations;
        this.translations = translations;
        this.rootTranslation = rootTranslation;
        this.rootRotation = rootRotation;
    }

    public bool HasRootMotion => rootTranslation != null || rootRotation != null;
    public ReadOnlySpan<ushort> RootTranslationFrames => rootTranslation?.Frames;
    public WaWXAnimTransform SampleBone(int bone, float frame) =>
        new(rotations[bone]?.Sample(frame, Quaternion.Slerp), translations[bone]?.Sample(frame, Vector3.Lerp));
    public WaWXAnimTransform SampleRoot(float frame) =>
        new(rootRotation?.Sample(frame, Quaternion.Slerp), rootTranslation?.Sample(frame, Vector3.Lerp));
}

internal sealed record WaWXAnimTrack<T>(ushort[] Frames, T[] Keys) where T : struct
{
    public T Sample(float frame, Func<T, T, float, T> interpolate)
    {
        if (Keys.Length == 1 || frame <= Frames[0])
            return Keys[0];
        if (frame >= Frames[^1])
            return Keys[^1];
        int next = Array.BinarySearch(Frames, (ushort)Math.Ceiling(frame));
        if (next < 0)
            next = ~next;
        int first = next - 1;
        float fraction = (frame - Frames[first]) / (Frames[next] - Frames[first]);
        return interpolate(Keys[first], Keys[next], fraction);
    }
}

internal static class WaWXAnimDecoder
{
    public static WaWXAnimPose? Decode(WaWXAnim clip, byte[] zone, out string? error)
    {
        error = null;
        if (clip.Streams is not { } streams || clip.Bones.Count != clip.BoneCount)
        {
            error = "The animation has no resolved bone tracks.";
            return null;
        }
        try
        {
            var pose = ReadPose(clip, zone, streams);
            if (clip.BoneCount == 0 && !pose.HasRootMotion)
            {
                error = clip.IsEventOnly ? "This animation contains only timed events. There is no pose to display." :
                    clip.HasDelta ? "The clip declares root motion but has no readable movement data." :
                    "This clip has no bone or root motion tracks.";
                return null;
            }
            return pose;
        }
        catch (InvalidDataException ex)
        {
            error = ex.Message;
            return null;
        }
        catch (ArgumentOutOfRangeException)
        {
            error = "The animation data lies outside the supplied zone.";
            return null;
        }
    }

    private static WaWXAnimPose ReadPose(WaWXAnim clip, ReadOnlySpan<byte> zone, WaWXAnimStreams streams)
    {
        bool pc = streams.Pc;
        var header = zone.Slice(streams.Header, pc || streams.Iw4 ? 0x58 : 0x5C);
        var groups = header.Slice(streams.Iw4 ? 0x11 : 0x12, pc ? 9 : 11);
        var counts = new Cursor(header[4..], pc);
        var bytes = new Cursor(Slice(zone, streams.Bytes, counts.Half(), 1), pc, "byte");
        var shorts = new Cursor(Slice(zone, streams.Shorts, counts.Half(), 2), pc, "short");
        var ints = new Cursor(Slice(zone, streams.Ints, counts.Half(), 4), pc, "integer");
        var sizes = new Cursor(header[(pc || streams.Iw4 ? 0x20 : 0x24)..], pc);
        var randomShorts = new Cursor(Slice(zone, streams.RandomShorts, sizes.Word(), 2), pc, "short sample");
        var randomBytes = new Cursor(Slice(zone, streams.RandomBytes, counts.Half(), 1), pc, "byte sample");
        var randomInts = new Cursor(Slice(zone, streams.RandomInts, counts.Half(), 4), pc, "integer sample");
        var indices = new Cursor(Slice(zone, streams.Indices, sizes.Word(), clip.FrameCount > 255 ? 2 : 1), pc, "index");

        var rotations = new WaWXAnimTrack<Quaternion>?[clip.BoneCount];
        int bone = groups[0];
        if (bone > rotations.Length)
            throw new InvalidDataException("The rotation group count exceeds the bone count.");
        for (int i = 0; i < bone; i++)
            rotations[i] = new([], [Quaternion.Identity]);
        int animatedGroups = pc ? 2 : 3;
        for (int group = 1; group <= 2 * animatedGroups; group++)
        {
            int width = pc ? (group % 2 == 1 ? 2 : 4) : group switch { 1 or 4 => 2, 2 or 5 => 4, _ => 3 };
            for (int track = 0; track < groups[group]; track++)
            {
                if (bone >= rotations.Length)
                    throw new InvalidDataException("The rotation tracks exceed the bone count.");
                if (group <= animatedGroups)
                {
                    int count = shorts.Half() + 1;
                    var frames = ReadFrames(clip.FrameCount, count, ref bytes, ref shorts, ref indices);
                    var keys = new Quaternion[count];
                    for (int i = 0; i < count; i++)
                        keys[i] = pc ? ReadPcRotation(ref randomShorts, width) :
                            group == 2 ? ReadBoneRotation(ref randomInts, width) :
                            ReadBoneRotation(ref randomShorts, width);
                    rotations[bone++] = new(frames, keys);
                }
                else
                {
                    Quaternion rotation = pc ? ReadPcRotation(ref shorts, width) :
                        group == 5 ? ReadBoneRotation(ref ints, width) : ReadBoneRotation(ref shorts, width);
                    rotations[bone++] = new([], [rotation]);
                }
            }
        }
        if (bone != rotations.Length)
            throw new InvalidDataException("The rotation tracks do not cover the bones.");

        var translations = new WaWXAnimTrack<Vector3>?[clip.BoneCount];
        var visited = new bool[clip.BoneCount];
        // Both formats end with byte, short, constant and omitted translations.
        var translationGroups = groups[^4..];
        for (int group = 0; group < translationGroups.Length; group++)
        for (int track = 0; track < translationGroups[group]; track++)
        {
            bone = bytes.Byte();
            if (bone >= visited.Length || visited[bone])
                throw new InvalidDataException("A translation points to an invalid or repeated bone.");
            visited[bone] = true;
            if (group == 3)
                continue;
            if (group == 2)
            {
                translations[bone] = new([], [ints.Vector()]);
                continue;
            }
            int count = shorts.Half() + 1;
            Vector3 min = ints.Vector(), step = ints.Vector();
            var frames = ReadFrames(clip.FrameCount, count, ref bytes, ref shorts, ref indices);
            var keys = new Vector3[count];
            ref var cursor = ref (group == 0 ? ref randomBytes : ref randomShorts);
            for (int i = 0; i < count; i++)
                keys[i] = ReadTranslation(ref cursor, group == 0 ? 1 : 2, min, step);
            translations[bone] = new(frames, keys);
        }
        if (Array.IndexOf(visited, false) >= 0)
            throw new InvalidDataException("The translation tracks do not cover the bones.");

        if ((pc || streams.Iw4) && !(bytes.Empty && shorts.Empty && ints.Empty && randomShorts.Empty &&
            randomBytes.Empty && randomInts.Empty && indices.Empty))
            throw new InvalidDataException("The animation tracks do not account for every declared sample.");

        return new WaWXAnimPose(rotations, translations,
            ReadRootTranslation(clip.FrameCount, zone, streams.Translation, pc),
            ReadRootRotation(clip.FrameCount, zone, streams.Rotation, pc));
    }

    private static ushort[] ReadFrames(ushort frameCount, int count, ref Cursor bytes, ref Cursor shorts, ref Cursor indices)
    {
        if (frameCount <= 255)
            return ReadIndices(frameCount, count, 1, ref bytes);
        if (count <= 64)
            return ReadIndices(frameCount, count, 2, ref shorts);
        shorts.Skip(((count - 2) / 256 + 2) * 2);
        return ReadIndices(frameCount, count, 2, ref indices);
    }

    private static ushort[] ReadIndices(ushort frameCount, int count, int width, ref Cursor cursor)
    {
        if (count > frameCount + 1)
            throw new InvalidDataException($"The track has {count} samples for a {frameCount}-frame clip.");
        var frames = new ushort[count];
        for (int i = 0; i < frames.Length; i++)
        {
            ushort frame = width == 1 ? cursor.Byte() : cursor.Half();
            if (frame > frameCount || i > 0 && frame <= frames[i - 1])
                throw new InvalidDataException($"Invalid frame {frame} at key {i} of {count} (clip length {frameCount}).");
            frames[i] = frame;
        }
        return frames;
    }

    // PC stores signed short components directly, with X and Y omitted for planar keys.
    private static Quaternion ReadPcRotation(ref Cursor cursor, int width) =>
        Normalize(new Quaternion(width == 4 ? (short)cursor.Half() : 0, width == 4 ? (short)cursor.Half() : 0,
            (short)cursor.Half(), (short)cursor.Half()));

    private static Quaternion ReadBoneRotation(ref Cursor cursor, int width)
    {
        if (width == 2)
        {
            ushort word = cursor.Half();
            float z = SignedField(word, 14) / 8191f;
            var rotation = (word & 0x4000) == 0 ? new Quaternion(0, 0, z, 1) : new Quaternion(0, 0, 1, z);
            return Quaternion.Normalize((word & 0x8000) == 0 ? rotation : Quaternion.Negate(rotation));
        }

        if (width == 4)
        {
            uint word = cursor.Word();
            return NormalizeRatios(SignedField(word, 9) / 255f, SignedField(word >> 9, 10) / 511f,
                SignedField(word >> 19, 10) / 511f, (int)(word >> 29) & 3, (word & 0x80000000) != 0);
        }

        ulong packed = ((ulong)cursor.Word() << 16) | cursor.Half();
        return NormalizeRatios(SignedField(packed, 15) / 16383f, SignedField(packed >> 15, 15) / 16383f,
            SignedField(packed >> 30, 15) / 16383f, (int)(packed >> 45) & 3, (packed & (1UL << 47)) != 0);
    }

    private static int SignedField(ulong word, int bits)
    {
        int sign = 1 << (bits - 1);
        return (((int)word & (2 * sign - 1)) ^ sign) - sign;
    }

    private static Quaternion NormalizeRatios(float a, float b, float c, int shift, bool negative)
    {
        // The three signed fields are ratios to the implicit fourth component.
        ReadOnlySpan<float> ratio = [a, b, c, 1f];
        float scale = (negative ? -1f : 1f) / MathF.Sqrt(a * a + b * b + c * c + 1);
        return new Quaternion(ratio[shift] * scale, ratio[(shift + 1) & 3] * scale,
            ratio[(shift + 2) & 3] * scale, ratio[(shift + 3) & 3] * scale);
    }

    private static Quaternion Normalize(Quaternion q) =>
        q.LengthSquared() > 0 ? Quaternion.Normalize(q) : Quaternion.Identity;

    private static Vector3 ReadTranslation(ref Cursor cursor, int width, Vector3 min, Vector3 step)
    {
        var value = width == 1 ? new Vector3(cursor.Byte(), cursor.Byte(), cursor.Byte())
            : new Vector3(cursor.Half(), cursor.Half(), cursor.Half());
        var result = min + step * value;
        if (!float.IsFinite(result.X) || !float.IsFinite(result.Y) || !float.IsFinite(result.Z))
            throw new InvalidDataException("A decoded translation is not finite.");
        return result;
    }

    private static WaWXAnimTrack<Vector3>? ReadRootTranslation(ushort frames, ReadOnlySpan<byte> zone, WaWXAnimRootStream stream, bool pc)
    {
        if (stream.Count == 0)
            return null;
        if (stream.Values < 0)
            throw new InvalidDataException("The root translation track is missing its samples.");
        var info = new Cursor(zone[stream.Header..], pc);
        var min = info.Vector();
        if (stream.Indices == 0)
            return new([], [min]);
        var step = info.Vector();
        var cursor = new Cursor(zone[stream.Values..], pc);
        var keys = new Vector3[stream.Count];
        for (int i = 0; i < keys.Length; i++)
            keys[i] = ReadTranslation(ref cursor, stream.Width, min, step);
        return new(ReadRootIndices(frames, zone, stream, pc), keys);
    }

    private static WaWXAnimTrack<Quaternion>? ReadRootRotation(ushort frames, ReadOnlySpan<byte> zone, WaWXAnimRootStream stream, bool pc)
    {
        if (stream.Count == 0)
            return null;
        if (stream.Values < 0)
            throw new InvalidDataException("The root rotation track is missing its samples.");
        var cursor = new Cursor(zone[stream.Values..], pc);
        var keys = new Quaternion[stream.Count];
        for (int i = 0; i < keys.Length; i++)
            keys[i] = Normalize(new Quaternion(0, 0, (short)cursor.Half(), (short)cursor.Half()));
        return new(stream.Indices == 0 ? [] : ReadRootIndices(frames, zone, stream, pc), keys);
    }

    private static ushort[] ReadRootIndices(ushort frames, ReadOnlySpan<byte> zone, WaWXAnimRootStream stream, bool pc)
    {
        var indices = new Cursor(zone[stream.Indices..], pc);
        return ReadIndices(frames, stream.Count, frames > 255 ? 2 : 1, ref indices);
    }

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> zone, int start, uint count, int stride)
    {
        if (count == 0)
            return [];
        if (start < 0 || start > zone.Length || count > (zone.Length - start) / stride)
            throw new InvalidDataException("The animation stream lies outside the zone.");
        return zone.Slice(start, (int)count * stride);
    }

    private ref struct Cursor(ReadOnlySpan<byte> data, bool pc, string stream = "root motion")
    {
        private ReadOnlySpan<byte> remaining = data;

        public bool Empty => remaining.IsEmpty;
        public void Skip(int count) => Take(count);
        public byte Byte() => Take(1)[0];
        public ushort Half() => pc ? BinaryPrimitives.ReadUInt16LittleEndian(Take(2)) : BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        public uint Word() => pc ? BinaryPrimitives.ReadUInt32LittleEndian(Take(4)) : BinaryPrimitives.ReadUInt32BigEndian(Take(4));
        private float Float()
        {
            float value = BitConverter.UInt32BitsToSingle(Word());
            return float.IsFinite(value) ? value : throw new InvalidDataException("A translation component is not finite.");
        }
        public Vector3 Vector() => new(Float(), Float(), Float());

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count > remaining.Length)
                throw new InvalidDataException($"The {stream} stream ends before all of its samples.");
            var result = remaining[..count];
            remaining = remaining[count..];
            return result;
        }
    }
}
