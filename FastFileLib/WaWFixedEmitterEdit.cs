namespace FastFileLib;

/// <summary>An emitter change in a native fixed-layout zone. Child arrays and pointers are never rewritten.</summary>
public sealed record WaWFixedEmitterEdit(int Pool, WaWEffectElement Before, WaWEffectElement After)
{
    public WaWAssetRange Apply(byte[] zone, WaWAssetRange asset)
    {
        var effect = asset.Effect;
        if (asset.PoolOffset != Pool || !WaWEffectEditor.CanEdit(asset) ||
            effect?.NativePlatform is not (Platform.PC or Platform.Wii or Platform.Xbox360) ||
            (uint)Before.Index >= effect.Elements.Count || Before.Index != After.Index ||
            After.Offset != Before.Offset || Before.Group != After.Group || Before.Type != After.Type ||
            !WaWEffectEditor.Matches(effect.Elements[Before.Index], Before) ||
            asset.StartOffset < 0 || asset.EndOffset > zone.Length || Before.Offset < asset.StartOffset + 0x24 ||
            Before.Offset > asset.EndOffset - 0x100)
            throw new InvalidDataException($"Missing or stale emitter at 0x{Before.Offset:X}.");

        bool pc = effect.NativePlatform == Platform.PC;
        int life = asset.StartOffset + WaWEffectEditor.LoopingLifeOffset;
        var original = effect.Elements[Before.Index];
        WaWEffectElement Read() => new WaWNativeFields(zone, pc).Element(original.Offset, original.Index,
            (uint)effect.LoopingCount, (uint)effect.OneShotCount, original.VisualSlotCount, original.VelocityOffset,
            original.AppearanceOffset, original.Trail, original.References);
        if (!WaWEffectEditor.Matches(Read(), original) || (int)FastFileConstants.ReadUInt32(zone, life, pc) != effect.LoopingLife)
            throw new InvalidDataException("The emitter or its loop schedule changed. Reopen the effect.");

        Span<byte> backup = stackalloc byte[WaWEffectEditor.EditableSize + 4];
        var fields = zone.AsSpan(original.Offset, WaWEffectEditor.EditableSize);
        fields.CopyTo(backup);
        zone.AsSpan(life, 4).CopyTo(backup[^4..]);
        try
        {
            WaWEffectEditor.WriteFields(zone, asset, original, After);
            var updated = Read();
            if (!WaWEffectEditor.Matches(updated, After))
                throw new InvalidDataException("The emitter edit could not be verified.");
            var elements = effect.Elements.ToArray();
            elements[original.Index] = updated;
            return asset with { Effect = effect with
            {
                Elements = Array.AsReadOnly(elements),
                LoopingLife = (int)FastFileConstants.ReadUInt32(zone, life, pc)
            } };
        }
        catch
        {
            backup[..^4].CopyTo(fields);
            backup[^4..].CopyTo(zone.AsSpan(life, 4));
            throw;
        }
    }

    internal static void Check(byte[] bytes, Platform platform, IReadOnlyList<WaWAssetRange>? previews,
        IReadOnlyCollection<WaWFixedEmitterEdit>? edits, bool reopened)
    {
        if (edits is not { Count: > 0 }) return;
        if (previews == null || platform is not (Platform.PC or Platform.Wii or Platform.Xbox360))
            throw new InvalidDataException("This platform does not support fixed-layout emitter edits.");
        var effects = previews.Where(r => r.Effect != null).ToDictionary(r => r.PoolOffset);
        var seen = new HashSet<int>();
        foreach (var edit in edits)
        {
            if (!seen.Add(edit.Before.Offset) || !effects.TryGetValue(edit.Pool, out var asset) ||
                !WaWEffectEditor.CanEdit(asset) || asset.Effect!.NativePlatform != platform ||
                (uint)edit.After.Index >= asset.Effect.Elements.Count)
                throw new InvalidDataException($"Missing or duplicate effect emitter at 0x{edit.Before.Offset:X}.");
            if (reopened)
            {
                if (!WaWEffectEditor.Matches(asset.Effect.Elements[edit.After.Index], edit.After))
                    throw new InvalidDataException($"Emitter {edit.After.Index} did not survive reopening.");
            }
            else effects[edit.Pool] = edit.Apply(bytes, asset);
        }
    }
}
