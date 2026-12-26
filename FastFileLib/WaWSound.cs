namespace FastFileLib;

public sealed record WaWSoundAliasList(uint DeclaredCount, uint AliasArrayPointer, IReadOnlyList<WaWSoundAlias> Aliases);

public sealed record WaWSoundAlias(int Offset, string? Name, float VolumeMin, float VolumeMax,
    float PitchMin, float PitchMax, uint Flags, uint FilePointer, WaWSoundFile? File)
{
    internal uint NamePointer { get; init; }
    public WaWMenuText SubtitleSource { get; init; }
    public WaWMenuText SecondarySource { get; init; }
    public WaWMenuText ChainSource { get; init; }
    public string? Subtitle { get; init; }
    public string? SecondaryAlias { get; init; }
    public string? ChainAlias { get; init; }
    public uint NameHash { get; init; }
    public uint Sequence { get; init; }
    public float DistanceMin { get; init; }
    public float DistanceMax { get; init; }
    public float ReverbDistanceMax { get; init; }
    public float SlavePercentage { get; init; }
    public float Probability { get; init; }
    public float LfePercentage { get; init; }
    public float CenterPercentage { get; init; }
    public float EnvelopeMin { get; init; }
    public float EnvelopeMax { get; init; }
    public float EnvelopePercentage { get; init; }
    public float PriorityMin { get; init; }
    public float PriorityMax { get; init; }
    public float PriorityThresholdMin { get; init; }
    public float PriorityThresholdMax { get; init; }
    public float ReverbSend { get; init; }
    public uint Word68 { get; init; }
    public uint Word6C { get; init; }
    public float OcclusionLevel { get; init; }
    public float OcclusionWetDry { get; init; }
    public uint MoveTime { get; init; }
    public uint StartDelay { get; init; }
    public uint SpeakerMap { get; init; }
    public uint VolumeFalloffCurve { get; init; }
    public uint ReverbFalloffCurve { get; init; }
    public uint VolumeMinFalloffCurve { get; init; }
    public uint ReverbMinFalloffCurve { get; init; }
    public uint LimitType { get; init; }
    public uint Word9C { get; init; }
    public uint EntityLimitCount { get; init; }
    public uint WordA4 { get; init; }
    public uint RandomizeType { get; init; }
    public uint WordAC { get; init; }
    public uint WordB0 { get; init; }
    public uint WordB4 { get; init; }
}

public sealed record WaWSoundFile(byte Type, string? Directory, string? Name, uint? EmbeddedBytes)
{
    public bool Exists { get; init; }
    public uint StreamHash { get; init; }
    public uint PrimePointer { get; init; }
    public WaWPrimedSound? Prime { get; init; }
    public WaWLoadedSound? Loaded { get; init; }
    public int? EmbeddedOffset { get; init; }
    internal uint DirectoryPointer { get; init; }
    internal uint NamePointer { get; init; }
    internal uint LoadedSoundPointer { get; init; }
}

public sealed record WaWPrimedSound(uint NamePointer, string? Name, uint BufferPointer, uint Size, int? Offset);

public sealed record WaWLoadedSound(string? Name, uint NamePointer, uint? EmbeddedBytes, int? EmbeddedOffset)
{
    public uint DataSize { get; init; }
    public uint BufferPointer { get; init; }
    public uint TablePointer { get; init; }
    public IReadOnlyList<uint> HeaderWords { get; init; } = [];
    public IReadOnlyList<uint> Table { get; init; } = [];
    public int? TableOffset { get; init; }
    public uint TableCount { get; init; }
}
