namespace FastFileLib;

public sealed record WaWXAnim(ushort FrameCount, float FrameRate, bool Loops, bool HasDelta,
    byte BoneCount, byte NotifyCount, IReadOnlyList<WaWXAnimBone> Bones, IReadOnlyList<WaWXAnimNotify> Notifies)
{
    public double? Duration => float.IsFinite(FrameRate) && FrameRate > 0 ? FrameCount / (double)FrameRate : null;
    internal WaWXAnimStreams? Streams { get; init; }
    internal bool UsesBindTranslationOffsets { get; init; }
    public byte AssetType { get; init; }
    public float Frequency { get; init; }
    public IReadOnlyList<byte> TrackGroupCounts { get; init; } = [];

    public WaWXAnimPose? DecodePose(byte[] zone, out string? error) => WaWXAnimDecoder.Decode(this, zone, out error);
}

internal readonly record struct WaWXAnimStreams(int Header, int Bytes, int Shorts, int Ints, int RandomShorts,
    int RandomBytes, int RandomInts, int Indices, WaWXAnimRootStream Translation, WaWXAnimRootStream Rotation);

internal readonly record struct WaWXAnimRootStream(int Header, int Indices, int Values, int Count, int Width);

public readonly record struct WaWXAnimBone(ushort ScriptString, string? Name = null);

public readonly record struct WaWXAnimNotify(ushort ScriptString, float NormalizedTime, string? Name = null)
{
    public double? Frame(ushort frameCount) => NormalizedTime is >= 0 and <= 1 ? NormalizedTime * (double)frameCount : null;
}
