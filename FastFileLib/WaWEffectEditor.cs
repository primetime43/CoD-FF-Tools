using System.Buffers.Binary;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>Fixed-width timing, spawn and motion edits to local PS3 FxElemDef records.</summary>
public static class WaWEffectEditor
{
    // Editable fields end at wind influence. Referenced materials and images have their own edits.
    public const int EditableSize = 0xB4;
    public const int LoopingLifeOffset = 0x0C;
    public static (byte[] Zone, WaWStringReferences References) ReadCompanion(string path) =>
        WaWPs3Validator.ReadProvider(path);

    public static bool CanEdit(WaWAssetRange asset) =>
        asset.TypeId == (uint)CoD5AssetTypePS3.fx && asset.Name is { Length: > 0 } name &&
        name[0] != ',' && asset.Effect is { Elements.Count: > 0 };

    public static WaWStringReferences Apply(byte[] zone, WaWAssetRange asset, WaWEffectElement edit)
    {
        if (!CanEdit(asset) || (uint)edit.Index >= asset.Effect!.Elements.Count)
            throw new InvalidDataException("Select an emitter from a local WaW PS3 effect.");
        var before = Read(zone);
        var current = Find(before);
        var effect = current.Effect!;
        var original = effect.Elements[edit.Index];
        if (!Matches(original, asset.Effect.Elements[edit.Index]) || edit.Offset != original.Offset ||
            edit.Group != original.Group || edit.Type != original.Type)
            throw new InvalidDataException("The emitter has changed. Reopen the effect before editing.");

        byte[] staged = (byte[])zone.Clone();
        int offset = original.Offset;
        if (edit.CullRadius != original.CullRadius)
        {
            if (!float.IsFinite(edit.CullRadius) || edit.CullRadius < 0)
                throw new InvalidDataException("Cull radius must be finite and nonnegative.");
            BinaryPrimitives.WriteSingleBigEndian(staged.AsSpan(offset + 0x24), edit.CullRadius);
        }
        WriteMotion(0x38, original.Origin.X, edit.Origin.X);
        WriteMotion(0x40, original.Origin.Y, edit.Origin.Y);
        WriteMotion(0x48, original.Origin.Z, edit.Origin.Z);
        WriteMotion(0x50, original.OffsetRadius, edit.OffsetRadius);
        WriteMotion(0x58, original.OffsetHeight, edit.OffsetHeight);
        WriteMotion(0x90, original.InitialRotation, edit.InitialRotation);
        WriteMotion(0x98, original.Gravity, edit.Gravity);
        if (!original.WindInfluence.Equals(edit.WindInfluence))
        {
            if (!float.IsFinite(edit.WindInfluence))
                throw new InvalidDataException("Wind influence must be finite.");
            BinaryPrimitives.WriteSingleBigEndian(staged.AsSpan(offset + 0xB0), edit.WindInfluence);
        }
        if (edit.Delay != original.Delay) WriteRange(0x28, edit.Delay, 0, "delay");
        if (edit.Lifetime != original.Lifetime) WriteRange(0x30, edit.Lifetime, 1, "lifetime");
        if (edit.SpawnCount != original.SpawnCount || edit.SpawnVariation != original.SpawnVariation)
        {
            if (original.Group != WaWEffectElementGroup.OneShot || edit.SpawnCount < 0 || edit.SpawnVariation < 0 ||
                (long)edit.SpawnCount + edit.SpawnVariation is < 1 or > 1024)
                throw new InvalidDataException("One-shot count and variation must be nonnegative with a total of 1–1,024.");
            Write(offset + 4, edit.SpawnCount);
            Write(offset + 8, edit.SpawnVariation);
        }
        if (edit.LoopInterval != original.LoopInterval || edit.RepeatCount != original.RepeatCount)
        {
            if (original.Group != WaWEffectElementGroup.Looping || edit.LoopInterval is not > 0 || edit.RepeatCount is not > 0)
                throw new InvalidDataException("Loop interval and count must both be positive.");
            // The effect header tracks the last scheduled loop across all looping emitters.
            int duration = asset.StartOffset + LoopingLifeOffset;
            var loops = effect.Elements.Take(effect.LoopingCount).ToArray();
            if (loops.Any(e => e.RepeatCount is not > 0 || e.RepeatCount == int.MaxValue || e.LoopInterval is not > 0) ||
                BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(duration)) != loops.Max(LastSpawn))
                throw new InvalidDataException("Only verified finite loop schedules can be changed.");
            loops[edit.Index] = edit;
            long last = loops.Max(LastSpawn);
            if (last >= int.MaxValue || edit.RepeatCount == int.MaxValue)
                throw new InvalidDataException("The loop duration exceeds the supported range.");
            Write(duration, (int)last);
            Write(offset + 4, edit.LoopInterval.Value);
            Write(offset + 8, edit.RepeatCount.Value);
        }
        var after = Read(staged);
        if (!Matches(Find(after).Effect!.Elements[edit.Index], edit) || before.AssetRanges.Count != after.AssetRanges.Count)
            throw new InvalidDataException("The staged effect did not match the requested edit.");
        staged.AsSpan(asset.StartOffset, asset.EndOffset - asset.StartOffset).CopyTo(zone.AsSpan(asset.StartOffset));
        return after;

        WaWAssetRange Find(WaWStringReferences references)
        {
            var range = references.AssetRanges.FirstOrDefault(a => a.PoolOffset == asset.PoolOffset);
            if (!CanEdit(range) || range.Name != asset.Name || range.StartOffset != asset.StartOffset ||
                range.EndOffset != asset.EndOffset || range.Effect!.Elements.Count != asset.Effect.Elements.Count)
                throw new InvalidDataException("The selected effect no longer matches this zone.");
            return range;
        }

        void WriteMotion(int field, WaWEffectRange old, WaWEffectRange value)
        {
            if (old == value) return;
            if (!float.IsFinite(value.Base) || !float.IsFinite(value.Base + value.Amplitude))
                throw new InvalidDataException("Enter finite motion ranges.");
            BinaryPrimitives.WriteSingleBigEndian(staged.AsSpan(offset + field), value.Base);
            BinaryPrimitives.WriteSingleBigEndian(staged.AsSpan(offset + field + 4), value.Amplitude);
        }

        void WriteRange(int field, WaWEffectTimeRange range, int minimum, string label)
        {
            if (range.Base < minimum || range.Amplitude < 0 || range.End >= int.MaxValue)
                throw new InvalidDataException($"Enter a {label} of at least {minimum} ms and a nonnegative variation within the 32-bit range.");
            Write(offset + field, range.Base);
            Write(offset + field + 4, range.Amplitude);
        }
        void Write(int position, int value) => BinaryPrimitives.WriteInt32BigEndian(staged.AsSpan(position), value);
    }

    private static long LastSpawn(WaWEffectElement e) => (long)e.LoopInterval!.Value * (e.RepeatCount!.Value - 1);

    private static bool Matches(WaWEffectElement a, WaWEffectElement b) =>
        a.Offset == b.Offset && a.Group == b.Group && a.Type == b.Type &&
        a.Origin == b.Origin && a.Gravity == b.Gravity && a.CullRadius.Equals(b.CullRadius) &&
        a.OffsetRadius == b.OffsetRadius && a.OffsetHeight == b.OffsetHeight &&
        a.InitialRotation == b.InitialRotation && a.WindInfluence.Equals(b.WindInfluence) &&
        a.Delay == b.Delay && a.Lifetime == b.Lifetime && a.LoopInterval == b.LoopInterval &&
        a.RepeatCount == b.RepeatCount && a.SpawnCount == b.SpawnCount && a.SpawnVariation == b.SpawnVariation;

    private static WaWStringReferences Read(byte[] zone)
    {
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        if (structure.Issues.FirstOrDefault(i => i.Severity != WaWValidationSeverity.Warning) is { } issue)
            throw new InvalidDataException(issue.Message);
        return references ?? throw new InvalidDataException("A verified WaW PS3 zone is required.");
    }
}
