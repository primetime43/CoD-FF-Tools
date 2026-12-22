namespace FastFileLib;

public sealed record WaWEffect(int LoopingCount, int OneShotCount, int EmissionCount,
    IReadOnlyList<WaWEffectElement> Elements);

public enum WaWEffectElementGroup { Looping, OneShot, Emission }

public readonly record struct WaWEffectTimeRange(int Base, int Amplitude)
{
    public long End => (long)Base + Amplitude;
}

public sealed record WaWEffectElement(int Index, int Offset, WaWEffectElementGroup Group, byte Type,
    byte VisualCount, uint Flags, WaWEffectTimeRange Delay, WaWEffectTimeRange Lifetime,
    int? LoopInterval, int? RepeatCount, IReadOnlyList<WaWEffectReference> References);

public enum WaWEffectReferenceKind { Material, Model, SoundAlias, Effect }

public readonly record struct WaWEffectReference(string Slot, int Offset, WaWEffectReferenceKind Kind,
    uint Pointer, string? Name)
{
    internal uint NamePointer { get; init; }
}
