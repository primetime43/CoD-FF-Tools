using System.Buffers.Binary;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

public static class WaWDestructibleEditor
{
    public static bool CanEdit(WaWAssetRange asset) =>
        asset.TypeId == (uint)CoD5AssetTypePS3.destructibledef && asset.Name is { Length: > 0 } name && name[0] != ',' &&
        asset.Destructible is { Pieces.Count: > 0 } d && d.Pieces.Count == d.DeclaredPieceCount;

    public static bool CanEditStage(WaWDestructibleStage stage) =>
        stage.ModelPointer != 0 && stage.BreakHealth is > 0 and <= 1;

    public static WaWValueEdit SetBaseHealth(byte[] zone, WaWAssetRange asset, int piece, int health)
    {
        if (health < 1) throw new InvalidDataException("Base health must be a positive whole number.");
        return Set(zone, asset, piece, null, health);
    }

    public static WaWValueEdit SetBreakHealth(byte[] zone, WaWAssetRange asset, int piece, int stage, float fraction)
    {
        if (fraction is not (> 0 and <= 1))
            throw new InvalidDataException("Enter a remaining health fraction above 0 and at most 1.");
        return Set(zone, asset, piece, stage, BitConverter.SingleToInt32Bits(fraction));
    }

    private static WaWValueEdit Set(byte[] zone, WaWAssetRange asset, int index, int? stage, int word)
    {
        if (!CanEdit(asset) || (uint)index >= asset.Destructible!.Pieces.Count)
            throw new InvalidDataException("Select a local destructible piece.");
        var piece = asset.Destructible.Pieces[index];
        int field = piece.Offset + 0xE4;
        if (stage is int slot)
        {
            if ((uint)slot >= piece.Stages.Count || !CanEditStage(piece.Stages[slot]))
                throw new InvalidDataException("Only active model stages with a positive break threshold can be edited.");
            field = piece.Stages[slot].Offset + 4;
            float fraction = BitConverter.Int32BitsToSingle(word);
            for (int i = 0; i < piece.Stages.Count; i++)
                if (i != slot && CanEditStage(piece.Stages[i]) &&
                    (i < slot ? fraction >= piece.Stages[i].BreakHealth : fraction <= piece.Stages[i].BreakHealth))
                    throw new InvalidDataException("Break thresholds must decrease from one stage to the next.");
        }

        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, word);
        return WaWValueEditor.ApplyBytes(stage.HasValue ? WaWValueKind.BreakHealth : WaWValueKind.BaseHealth,
            zone, field, bytes, (refs, changed) =>
            {
                var current = refs.AssetRanges.FirstOrDefault(r => r.PoolOffset == asset.PoolOffset);
                if (!CanEdit(current) || current.Name != asset.Name || current.StartOffset != asset.StartOffset ||
                    current.EndOffset != asset.EndOffset || current.Destructible!.Pieces.Count != asset.Destructible.Pieces.Count ||
                    field < current.StartOffset || field > current.EndOffset - 4) return false;
                var actual = current.Destructible.Pieces[index];
                if (actual.Offset != piece.Offset || actual.Stages.Count != piece.Stages.Count ||
                    actual.BaseHealth != (changed && stage == null ? word : piece.BaseHealth)) return false;
                for (int i = 0; i < actual.Stages.Count; i++)
                {
                    var original = piece.Stages[i];
                    var next = actual.Stages[i];
                    if (original.Offset != next.Offset || original.ModelPointer != next.ModelPointer ||
                        !next.BreakHealth.Equals(changed && stage == i ? BitConverter.Int32BitsToSingle(word) : original.BreakHealth))
                        return false;
                }
                return true;
            });
    }
}
