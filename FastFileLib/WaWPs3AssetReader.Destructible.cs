using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool Destructible()
    {
        if (!Take(0x14, out int header) ||
            !AssetName(CoD5AssetTypePS3.destructibledef, Word(header)) ||
            !ModelPointer(header + 4))
            return false;

        uint count = Word(header + 8);
        const int pieceSize = 0xF8;
        List<WaWDestructiblePiece>? details = _models != null ? [] : null;
        if (Word(header + 0x0C) != 0)
        {
            if (!Array(count, pieceSize, out int pieces, out int end))
                return false;
            for (int piece = pieces; piece < end; piece += pieceSize)
                if (!DestructiblePiece(piece, details))
                    return false;
        }

        if (_models != null)
            _models.Destructible = new WaWDestructibleDefinition(Word(header + 4), count, Word(header + 0x10),
                details!.AsReadOnly());
        return true;
    }

    private bool DestructiblePiece(int piece, List<WaWDestructiblePiece>? details)
    {
        const int stageSize = 0x28;
        const int stageCount = 5;
        for (int stage = piece; stage < piece + stageSize * stageCount; stage += stageSize)
            if (!ModelPointer(stage) ||
                !EffectPointer(stage + 0x0C) ||
                !SoundAliasPointer(Word(stage + 0x10)) ||
                !Strings(stage, [0x14, 0x18]) ||
                !ModelPointer(stage + 0x1C) ||
                !ModelPointer(stage + 0x20) ||
                !ModelPointer(stage + 0x24))
                return false;

        if (!MenuText(Word(piece + 0xC8), out var name) ||
            !PhysicsConstraintsPointer(AssetPointer(piece + 0xE0, CoD5AssetTypePS3.physconstraints)) ||
            !SoundAliasPointer(Word(piece + 0xE8)) ||
            !EffectPointer(piece + 0xEC) ||
            !SoundAliasPointer(Word(piece + 0xF0)))
            return false;

        if (details != null)
        {
            var stages = new WaWDestructibleStage[stageCount];
            for (int i = 0; i < stages.Length; i++)
            {
                int stage = piece + i * stageSize;
                stages[i] = new WaWDestructibleStage(stage, Word(stage), Word(stage + 0x0C), Word(stage + 0x10),
                    Word(stage + 0x14), Word(stage + 0x18), Word(stage + 0x1C), Word(stage + 0x20), Word(stage + 0x24));
            }
            details.Add(new WaWDestructiblePiece(piece, name, HalfWord(piece + 0xCC), HalfWord(piece + 0xF4),
                unchecked((int)Word(piece + 0xE4)), Word(piece + 0xE0), Word(piece + 0xE8), Word(piece + 0xEC),
                Word(piece + 0xF0), System.Array.AsReadOnly(stages)));
        }
        return true;
    }
}
