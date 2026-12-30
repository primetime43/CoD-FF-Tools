namespace FastFileLib;

public sealed record WaWXAnim(ushort FrameCount, float FrameRate, bool Loops, bool HasDelta,
    byte BoneCount, byte NotifyCount, IReadOnlyList<WaWXAnimBone> Bones, IReadOnlyList<WaWXAnimNotify> Notifies)
{
    internal static bool ValidTiming(ushort frames, float rate, float frequency) =>
        frames > 0 && rate > 0 && frequency > 0 && float.IsFinite(rate) && float.IsFinite(frequency) &&
        Math.Abs(frequency - rate / frames) <= frequency * 1e-5f;

    public double? Duration => float.IsFinite(FrameRate) && FrameRate > 0 ? FrameCount / (double)FrameRate : null;
    internal WaWXAnimStreams? Streams { get; init; }
    internal bool UsesBindTranslationOffsets { get; init; }
    internal bool EmptyMotionStreams { get; init; }

    // A timed notetrack can have an inline delta record with both branches null.
    // Keep missing motion data and unresolved notetracks out of this category.
    public bool IsEventOnly => EmptyMotionStreams && BoneCount == 0 && NotifyCount > 0 &&
        Notifies.Count == NotifyCount && Notifies.All(n => n.Frame(FrameCount) != null) &&
        ValidTiming(FrameCount, FrameRate, Frequency);

    internal static bool NoMotionSamples(ReadOnlySpan<byte> header, WaWXAnimStreams streams)
    {
        // Both layouts end in eight bone/sample pointers, notifies and delta.
        // Check the sample counts too, so an absent pointer with a declared size
        // cannot turn a broken track into a timeline.
        bool pc = streams.Pc;
        int sizes = pc ? 0x20 : 0x24;
        return !header.Slice(4, 10).ContainsAnyExcept((byte)0) &&
            !header.Slice(0x12, pc ? 10 : 12).ContainsAnyExcept((byte)0) &&
            !header.Slice(sizes, 8).ContainsAnyExcept((byte)0) &&
            !header[^40..^8].ContainsAnyExcept((byte)0) &&
            !header[^8..^4].ContainsAnyExcept(byte.MaxValue) &&
            (header[0x11] == 0 && !header[^4..].ContainsAnyExcept((byte)0) ||
                !header[^4..].ContainsAnyExcept(byte.MaxValue) &&
                streams.Translation == default && streams.Rotation == default);
    }

    public byte AssetType { get; init; }
    public float Frequency { get; init; }
    public IReadOnlyList<byte> TrackGroupCounts { get; init; } = [];

    /// <summary>Resolve a comma-prefixed reference in one parsed provider, ignoring aliases and other asset types.</summary>
    public static WaWAssetRange? FindDefinition(string reference, IEnumerable<WaWAssetRange> ranges)
    {
        if (reference.Length < 2 || reference[0] != ',' || reference[1] == ',') return null;
        string name = reference[1..];
        WaWAssetRange? match = null;
        foreach (var range in ranges)
        {
            if (range.Animation == null || !string.Equals(name, range.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (match != null) return null;
            match = range;
        }
        return match;
    }

    internal WaWXAnim ResolveNames(Func<ushort, string?> resolve) => this with
    {
        Bones = Array.AsReadOnly(Bones.Select(b => b with { Name = resolve(b.ScriptString) }).ToArray()),
        Notifies = Array.AsReadOnly(Notifies.Select(n => n with { Name = resolve(n.ScriptString) }).ToArray())
    };

    public WaWXAnimPose? DecodePose(byte[] zone, out string? error) => WaWXAnimDecoder.Decode(this, zone, out error);
}

internal readonly record struct WaWXAnimStreams(int Header, int Bytes, int Shorts, int Ints, int RandomShorts,
    int RandomBytes, int RandomInts, int Indices, WaWXAnimRootStream Translation, WaWXAnimRootStream Rotation, bool Pc = false, bool Iw4 = false);

internal readonly record struct WaWXAnimRootStream(int Header, int Indices, int Values, int Count, int Width);

public readonly record struct WaWXAnimBone(ushort ScriptString, string? Name = null);

public readonly record struct WaWXAnimNotify(ushort ScriptString, float NormalizedTime, string? Name = null)
{
    public double? Frame(ushort frameCount) => NormalizedTime is >= 0 and <= 1 ? NormalizedTime * (double)frameCount : null;
}
