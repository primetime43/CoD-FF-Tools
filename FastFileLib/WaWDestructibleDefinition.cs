namespace FastFileLib;

public sealed record WaWDestructibleDefinition(uint PristineModelPointer, uint DeclaredPieceCount, uint HeaderWord,
    IReadOnlyList<WaWDestructiblePiece> Pieces);

public sealed record WaWDestructiblePiece(int Offset, WaWMenuText Name, ushort TagId, ushort SecondaryTagId,
    int BaseHealth, uint ConstraintsPointer, uint PrimarySoundPointer, uint EffectPointer, uint SecondarySoundPointer,
    IReadOnlyList<WaWDestructibleStage> Stages);

public readonly record struct WaWDestructibleStage(int Offset, uint ModelPointer, uint EffectPointer, uint SoundPointer,
    uint TextPointer, uint SecondaryTextPointer, uint ExtraModel1Pointer, uint ExtraModel2Pointer, uint ExtraModel3Pointer);
