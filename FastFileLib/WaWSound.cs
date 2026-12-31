using System.Buffers.Binary;

namespace FastFileLib;

public sealed record WaWSoundAliasList(uint DeclaredCount, uint AliasArrayPointer, IReadOnlyList<WaWSoundAlias> Aliases);

public sealed record WaWSoundAlias(int Offset, string? Name, float VolumeMin, float VolumeMax,
    float PitchMin, float PitchMax, uint Flags, uint FilePointer, WaWSoundFile? File)
{
    public WaWSoundMix Mix => new(VolumeMin, VolumeMax, PitchMin, PitchMax, DistanceMin, DistanceMax, Probability, ReverbSend);

    public WaWSoundAlias WithMix(WaWSoundMix mix) => this with
    {
        VolumeMin = mix.VolumeMin, VolumeMax = mix.VolumeMax, PitchMin = mix.PitchMin, PitchMax = mix.PitchMax,
        DistanceMin = mix.DistanceMin, DistanceMax = mix.DistanceMax, Probability = mix.Probability, ReverbSend = mix.ReverbSend
    };

    internal static WaWSoundAlias Read(ReadOnlySpan<byte> row, Platform platform, int entry, string? name,
        WaWMenuText subtitle, WaWMenuText secondary, WaWMenuText chain, WaWSoundFile? file)
    {
        uint Word(ReadOnlySpan<byte> bytes, int offset) => platform == Platform.PC
            ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..])
            : BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
        float Single(ReadOnlySpan<byte> bytes, int offset) => BitConverter.UInt32BitsToSingle(Word(bytes, offset));

        uint filePointer = Word(row, 0x14);
        var mix = WaWSoundMix.Read(row[WaWSoundMix.Start(platform)..], platform);
        if (platform == Platform.Wii)
        {
            return new(entry, name, mix.VolumeMin, mix.VolumeMax, mix.PitchMin, mix.PitchMax, 0, filePointer, file)
            {
                NamePointer = Word(row, 0), NameHash = Word(row, 4), SubtitleSource = subtitle,
                SecondarySource = secondary, ChainSource = chain, DistanceMin = mix.DistanceMin,
                DistanceMax = mix.DistanceMax, ReverbDistanceMax = Single(row, 0x2C)
            };
        }
        return new WaWSoundAlias(entry, name,
            mix.VolumeMin, mix.VolumeMax, mix.PitchMin, mix.PitchMax,
            Word(row, 0x84), filePointer, file)
        {
            NamePointer = Word(row, 0), SubtitleSource = subtitle, SecondarySource = secondary, ChainSource = chain,
            NameHash = Word(row, 0x04),
            Sequence = Word(row, 0x18),
            DistanceMin = mix.DistanceMin,
            DistanceMax = mix.DistanceMax,
            ReverbDistanceMax = Single(row, 0x34),
            SlavePercentage = Single(row, 0x38),
            Probability = mix.Probability,
            LfePercentage = Single(row, 0x40),
            CenterPercentage = Single(row, 0x44),
            EnvelopeMin = Single(row, 0x48),
            EnvelopeMax = Single(row, 0x4C),
            EnvelopePercentage = Single(row, 0x50),
            PriorityMin = Single(row, 0x54),
            PriorityMax = Single(row, 0x58),
            PriorityThresholdMin = Single(row, 0x5C),
            PriorityThresholdMax = Single(row, 0x60),
            ReverbSend = mix.ReverbSend,
            Word68 = Word(row, 0x68),
            Word6C = Word(row, 0x6C),
            OcclusionLevel = Single(row, 0x70),
            OcclusionWetDry = Single(row, 0x74),
            MoveTime = Word(row, 0x78),
            StartDelay = Word(row, 0x7C),
            SpeakerMap = Word(row, 0x80),
            VolumeFalloffCurve = Word(row, 0x88),
            ReverbFalloffCurve = Word(row, 0x8C),
            VolumeMinFalloffCurve = Word(row, 0x90),
            ReverbMinFalloffCurve = Word(row, 0x94),
            LimitType = Word(row, 0x98),
            Word9C = Word(row, 0x9C),
            EntityLimitCount = Word(row, 0xA0),
            WordA4 = Word(row, 0xA4),
            RandomizeType = Word(row, 0xA8),
            WordAC = Word(row, 0xAC),
            WordB0 = Word(row, 0xB0),
            WordB4 = Word(row, 0xB4),
        };
    }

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
    public Iw4.SoundAliasDetails? Iw4Details { get; init; }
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
    public Iw4.AudioStreamRange? Iw4Stream { get; init; }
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

public sealed record Mw2PcPcmFormat(int Tag, int Channels, int Rate, int BytesPerSecond, int FrameBytes, int Bits)
{
    internal bool Accepts(int size) => Tag == 1 && Channels is 1 or 2 && Bits == 16 &&
        Rate is > 0 and <= 192000 && FrameBytes == Channels * 2 && BytesPerSecond == Rate * FrameBytes &&
        size > 0 && size % FrameBytes == 0;
}

public sealed record WaWLoadedSound(string? Name, uint NamePointer, uint? EmbeddedBytes, int? EmbeddedOffset)
{
    public Mw2PcPcmFormat? Pcm { get; init; }
    public int? HeaderOffset { get; init; }
    public uint DataSize { get; init; }
    public uint BufferPointer { get; init; }
    public uint TablePointer { get; init; }
    public IReadOnlyList<uint> HeaderWords { get; init; } = [];
    public IReadOnlyList<uint> Table { get; init; } = [];
    public int? TableOffset { get; init; }
    public uint TableCount { get; init; }
}
