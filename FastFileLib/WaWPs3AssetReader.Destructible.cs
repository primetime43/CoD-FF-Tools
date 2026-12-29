using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool Destructible()
    {
        if (!Take(0x14, out int header) ||
            !AssetName(CoD5AssetTypePS3.destructibledef, ReferenceWord(header)) ||
            !ModelPointer(header + 4, out var pristine))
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
                details!.AsReadOnly()) { PristineModel = pristine };
        return true;
    }

    private bool DestructiblePiece(int piece, List<WaWDestructiblePiece>? details)
    {
        const int stageSize = 0x28;
        const int stageCount = 5;
        var stages = details == null ? null : new WaWDestructibleStage[stageCount];
        for (int i = 0; i < stageCount; i++)
        {
            int stage = piece + i * stageSize;
            if (!ModelPointer(stage, out var model) ||
                !EffectPointer(stage + 0x0C, out var effect) ||
                !SoundAliasPointer(ReferenceWord(stage + 0x10), out var sound) ||
                !MenuText(ReferenceWord(stage + 0x14), out var notify) || !MenuText(ReferenceWord(stage + 0x18), out var loop) ||
                !ModelPointer(stage + 0x1C, out var extra1) ||
                !ModelPointer(stage + 0x20, out var extra2) ||
                !ModelPointer(stage + 0x24, out var extra3))
                return false;
            if (stages != null)
                stages[i] = new WaWNativeFields(_zone, false).Stage(stage, model, effect?.Name ?? default,
                    sound, notify, loop, extra1, extra2, extra3);
        }

        if (!MenuText(ReferenceWord(piece + 0xC8), out var name) ||
            !PhysicsConstraintsPointer(piece + 0xE0) ||
            !SoundAliasPointer(ReferenceWord(piece + 0xE8), out var damage) ||
            !EffectPointer(piece + 0xEC, out var burnEffect) ||
            !SoundAliasPointer(ReferenceWord(piece + 0xF0), out var burn))
            return false;

        if (details != null)
        {
            details.Add(new WaWNativeFields(_zone, false).Piece(piece, name, stages!, damage,
                burnEffect?.Name ?? default, burn));
        }
        return true;
    }
}
