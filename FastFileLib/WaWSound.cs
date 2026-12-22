namespace FastFileLib;

public sealed record WaWSoundAliasList(uint DeclaredCount, uint AliasArrayPointer, IReadOnlyList<WaWSoundAlias> Aliases);

public sealed record WaWSoundAlias(int Offset, string? Name, float VolumeMin, float VolumeMax,
    float PitchMin, float PitchMax, uint Flags, uint FilePointer, WaWSoundFile? File)
{
    internal uint NamePointer { get; init; }
}

public sealed record WaWSoundFile(byte Type, string? Directory, string? Name, uint? EmbeddedBytes)
{
    public int? EmbeddedOffset { get; init; }
    internal uint DirectoryPointer { get; init; }
    internal uint NamePointer { get; init; }
    internal uint LoadedSoundPointer { get; init; }
}

internal sealed record WaWLoadedSound(string? Name, uint NamePointer, uint? EmbeddedBytes, int? EmbeddedOffset);
