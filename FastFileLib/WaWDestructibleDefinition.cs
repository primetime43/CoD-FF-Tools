namespace FastFileLib;

public sealed record WaWDestructibleDefinition(uint PristineModelPointer, uint DeclaredPieceCount, uint HeaderWord,
    IReadOnlyList<WaWDestructiblePiece> Pieces)
{
    public bool ClientOnly => HeaderWord != 0;
    public WaWModel? PristineModel { get; init; }
}

public sealed record WaWDestructiblePiece(int Offset, WaWMenuText Name, ushort TagId, ushort SecondaryTagId,
    int BaseHealth, uint ConstraintsPointer, uint PrimarySoundPointer, uint EffectPointer, uint SecondarySoundPointer,
    IReadOnlyList<WaWDestructibleStage> Stages)
{
    public byte ParentPiece { get; init; }
    public float ParentDamagePercent { get; init; }
    public float BulletDamageScale { get; init; }
    public float ExplosiveDamageScale { get; init; }
    public float EntityDamageTransfer { get; init; }
    public WaWMenuText DamageSound { get; init; }
    public WaWMenuText BurnSound { get; init; }
    public WaWMenuText BurnEffect { get; init; }
}

public readonly record struct WaWDestructibleStage(int Offset, uint ModelPointer, uint EffectPointer, uint SoundPointer,
    uint TextPointer, uint SecondaryTextPointer, uint ExtraModel1Pointer, uint ExtraModel2Pointer, uint ExtraModel3Pointer)
{
    public float BreakHealth { get; init; }
    public uint Flags { get; init; }
    public WaWMenuText BreakSound { get; init; }
    public WaWMenuText BreakNotify { get; init; }
    public WaWMenuText LoopSound { get; init; }
    public WaWMenuText BreakEffect { get; init; }
    public WaWModel? Model { get; init; }
    public IReadOnlyList<WaWModel?> ExtraModels { get; init; } = [];
}
