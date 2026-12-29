namespace FastFileLib;

internal readonly ref partial struct WaWNativeFields
{
    internal WaWDestructibleStage Stage(int stage, WaWModel? model, WaWMenuText effect, WaWMenuText sound,
        WaWMenuText notify, WaWMenuText loop, WaWModel? extra1, WaWModel? extra2, WaWModel? extra3) =>
        new WaWDestructibleStage(stage, Word(stage), Word(stage + 0x0C), Word(stage + 0x10),
            Word(stage + 0x14), Word(stage + 0x18), Word(stage + 0x1C), Word(stage + 0x20), Word(stage + 0x24))
        {
            BreakHealth = Single(stage + 4), Flags = Word(stage + 8),
            Model = model, ExtraModels = [extra1, extra2, extra3], BreakEffect = effect,
            BreakSound = sound, BreakNotify = notify, LoopSound = loop
        };

    internal WaWDestructiblePiece Piece(int piece, WaWMenuText name, WaWDestructibleStage[] stages,
        WaWMenuText damage, WaWMenuText burnEffect, WaWMenuText burn) =>
        new WaWDestructiblePiece(piece, name, HalfWord(piece + 0xCC), HalfWord(piece + 0xF4),
            unchecked((int)Word(piece + 0xE4)), Word(piece + 0xE0), Word(piece + 0xE8), Word(piece + 0xEC),
            Word(piece + 0xF0), System.Array.AsReadOnly(stages))
        {
            ParentPiece = zone[piece + 0xCE], ParentDamagePercent = Single(piece + 0xD0),
            BulletDamageScale = Single(piece + 0xD4), ExplosiveDamageScale = Single(piece + 0xD8),
            EntityDamageTransfer = Single(piece + 0xDC), DamageSound = damage, BurnSound = burn,
            BurnEffect = burnEffect
        };
}

public sealed record WaWDestructibleDefinition(uint PristineModelPointer, uint DeclaredPieceCount, uint HeaderWord,
    IReadOnlyList<WaWDestructiblePiece> Pieces)
{
    public Platform NativePlatform { get; init; } = Platform.PS3;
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
