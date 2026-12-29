using System.Buffers.Binary;
using System.Numerics;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

public enum WaWValueKind { Asset, Sound, PhysicsPreset, Animation, PhysicsConstraint, Shader, BaseHealth, BreakHealth, EffectCurves }

public sealed record WaWValueEdit(WaWZoneValidation Structure, WaWStringReferences References, int Offset, int Size)
{
    public WaWValueKind Kind { get; init; }
    public byte[] OriginalBytes { get; init; } = [];
}

/// <summary>Fixed-size numeric changes to locally stored WaW PS3 definitions.</summary>
public static class WaWValueEditor
{
    public static bool CanEdit(WaWPhysicsPreset preset) =>
        preset.Name.Value is { Length: > 0 } name && name[0] != ',';

    public static bool CanEdit(WaWAssetRange asset) =>
        asset.TypeId == (uint)CoD5AssetTypePS3.sound && asset.Name is { Length: > 0 } name && name[0] != ',' &&
        asset.Sound is { AliasArrayPointer: uint.MaxValue, Aliases.Count: > 0 } sound &&
        sound.Aliases.Count == sound.DeclaredCount;

    public static WaWValueEdit SetSound(byte[] zone, WaWAssetRange asset, int index, WaWSoundAlias edit)
    {
        if (!CanEdit(asset) || (uint)index >= asset.Sound!.Aliases.Count)
            throw new InvalidDataException("Select a variant from a local sound alias list.");
        var original = asset.Sound.Aliases[index];
        var expected = original.WithMix(edit.Mix);
        if (expected != edit)
            throw new InvalidDataException("Only the selected variant's mix and distance settings can be changed.");
        ValidateMix(edit.Mix, original.Mix);

        WaWSoundAlias Find(WaWStringReferences refs)
        {
            var current = refs.AssetRanges.FirstOrDefault(a => a.PoolOffset == asset.PoolOffset);
            if (!CanEdit(current) || current.Name != asset.Name || current.StartOffset != asset.StartOffset ||
                current.EndOffset != asset.EndOffset || current.Sound!.Aliases.Count != asset.Sound.Aliases.Count)
                throw new InvalidDataException("The sound list has changed. Reopen it before editing.");
            var alias = current.Sound.Aliases[index];
            if (alias.Offset != original.Offset || alias.Offset < current.StartOffset || alias.Offset > current.EndOffset - 0xB8 ||
                refs.AssetRanges.Any(a => a.PoolOffset != current.PoolOffset &&
                    a.Sound?.Aliases.Any(other => other.Offset == alias.Offset) == true))
                throw new InvalidDataException("The variant is shared or no longer belongs to this sound list.");
            // Re-reading the zone creates new objects for the audio payload and its word table.
            return alias with { File = null };
        }

        return Apply(WaWValueKind.Sound, zone, original.Offset, original with { File = null }, expected with { File = null }, Find,
            (0x1C, edit.VolumeMin), (0x20, edit.VolumeMax), (0x24, edit.PitchMin), (0x28, edit.PitchMax),
            (0x2C, edit.DistanceMin), (0x30, edit.DistanceMax), (0x3C, edit.Probability), (0x64, edit.ReverbSend));
    }

    public static WaWValueEdit SetPreset(byte[] zone, WaWPhysicsPreset original, WaWPhysicsPreset edit)
    {
        var fields = PresetFields(original, edit);
        WaWPhysicsPreset Find(WaWStringReferences refs) => refs.AssetRanges
            .SelectMany(a => a.PhysicsAssets ?? []).OfType<WaWPhysicsPreset>()
            .FirstOrDefault(p => p.Offset == original.Offset && CanEdit(p))
            ?? throw new InvalidDataException("The physics preset is no longer available in this zone.");
        return Apply(WaWValueKind.PhysicsPreset, zone, original.Offset, original, edit, Find, fields);
    }

    internal static (int Field, float Value)[] PresetFields(WaWPhysicsPreset original, WaWPhysicsPreset edit)
    {
        if (!CanEdit(original) || edit != (original with
            {
                Mass = edit.Mass, Bounce = edit.Bounce, Friction = edit.Friction, BulletForceScale = edit.BulletForceScale,
                ExplosiveForceScale = edit.ExplosiveForceScale, PiecesSpreadFraction = edit.PiecesSpreadFraction,
                PiecesUpwardVelocity = edit.PiecesUpwardVelocity, GravityScale = edit.GravityScale
            }))
            throw new InvalidDataException("Select a local physics preset and edit only its numeric settings.");
        if (edit.Mass < 0 || edit.Friction < 0 || edit.Bounce < 0)
            throw new InvalidDataException("Mass, friction and bounce cannot be negative.");
        Fraction("Piece spread", original.PiecesSpreadFraction, edit.PiecesSpreadFraction);
        return [(8, edit.Mass), (12, edit.Bounce),
            (16, edit.Friction), (20, edit.BulletForceScale), (24, edit.ExplosiveForceScale),
            (32, edit.PiecesSpreadFraction), (36, edit.PiecesUpwardVelocity), (44, edit.GravityScale)];
    }

    public static bool CanEditTiming(WaWAssetRange asset) =>
        !asset.IsXbox360 && asset.TypeId == (uint)CoD5AssetTypePS3.xanim && asset.Name is { Length: > 0 } name && name[0] != ',' &&
        asset.Animation is { } clip && WaWXAnim.ValidTiming(clip.FrameCount, clip.FrameRate, clip.Frequency);

    public static WaWValueEdit SetFrameRate(byte[] zone, WaWAssetRange asset, float rate)
    {
        if (!CanEditTiming(asset))
            throw new InvalidDataException("Select a local animation with a verified frame rate and frequency.");
        var original = asset.Animation!;
        float frequency = rate / original.FrameCount;
        if (!float.IsFinite(rate) || frequency <= 0 || !float.IsFinite(original.FrameCount / rate))
            throw new InvalidDataException("Enter a positive frame rate with a finite duration.");

        (float, float) Find(WaWStringReferences refs)
        {
            var current = refs.AssetRanges.FirstOrDefault(r => r.PoolOffset == asset.PoolOffset);
            if (!CanEditTiming(current) || current.StartOffset != asset.StartOffset || current.Name != asset.Name ||
                current.EndOffset != asset.EndOffset || current.Animation!.FrameCount != original.FrameCount)
                throw new InvalidDataException("The selected animation has changed. Reopen the clip.");
            return (current.Animation.FrameRate, current.Animation.Frequency);
        }

        return Apply(WaWValueKind.Animation, zone, asset.StartOffset, (original.FrameRate, original.Frequency), (rate, frequency), Find,
            (0x2C, rate), (0x30, frequency));
    }

    public static bool CanEditConstraints(WaWPhysicsConstraints definition) =>
        definition.Name.Value is { Length: > 0 } name && name[0] != ',' &&
        definition.DeclaredCount > 0 && definition.DeclaredCount <= definition.Slots.Count;

    public static WaWValueEdit SetConstraint(byte[] zone, WaWPhysicsConstraints definition, int index,
        float distance, float damping, float power, float spinScale, float minAngle, float maxAngle)
    {
        if (!CanEditConstraints(definition) || (uint)index >= definition.DeclaredCount)
            throw new InvalidDataException("Select an active constraint from a local definition.");
        // A fresh parse constructs new image and material detail objects for the same binding.
        static WaWPhysicsConstraint Snapshot(WaWPhysicsConstraint slot) =>
            slot with { Material = new(slot.Material.Pointer, slot.Material.Name) };
        var original = Snapshot(definition.Slots[index]);
        var expected = original with
        {
            Distance = distance, Damping = damping, Power = power, SpinScale = spinScale,
            MinimumAngle = minAngle, MaximumAngle = maxAngle
        };
        WaWPhysicsConstraint Find(WaWStringReferences refs)
        {
            var current = refs.AssetRanges.SelectMany(a => a.PhysicsAssets ?? []).OfType<WaWPhysicsConstraints>()
                .FirstOrDefault(c => c.Offset == definition.Offset && c.Name == definition.Name);
            if (current == null || !CanEditConstraints(current) || current.DeclaredCount != definition.DeclaredCount)
                throw new InvalidDataException("The selected constraint has changed. Reopen the definition.");
            return Snapshot(current.Slots[index]);
        }
        return Apply(WaWValueKind.PhysicsConstraint, zone, original.Offset, original, expected, Find,
            ConstraintFields(original, expected));
    }

    internal static (int Field, float Value)[] ConstraintFields(WaWPhysicsConstraint original, WaWPhysicsConstraint edit)
    {
        if (edit.Distance != original.Distance && edit.Distance < 0 || edit.Damping != original.Damping && edit.Damping < 0)
            throw new InvalidDataException("Distance and damping cannot be negative.");
        if ((edit.MinimumAngle != original.MinimumAngle || edit.MaximumAngle != original.MaximumAngle) &&
            edit.MinimumAngle > edit.MaximumAngle)
            throw new InvalidDataException("Minimum angle cannot exceed maximum angle.");
        return [(0x68, edit.Distance), (0x6C, edit.Damping), (0x70, edit.Power),
            (0x80, edit.SpinScale), (0x84, edit.MinimumAngle), (0x88, edit.MaximumAngle)];
    }

    public static WaWValueEdit SetShaderLiteral(byte[] zone, WaWShaderArgument argument, Vector4 value)
    {
        if (argument.Type is not (1 or 7) || argument.LiteralOffset is not int offset || argument.Literal is not { } original)
            throw new InvalidDataException("Select a resolved vertex or pixel literal.");
        Vector4 Find(WaWStringReferences refs)
        {
            var bindings = WaWTechniqueReferences.EnumerateSets(refs).SelectMany(s => s.Techniques)
                .SelectMany(t => t.Passes).SelectMany(p => p.Arguments).Where(a => a.LiteralOffset == offset).ToArray();
            var current = bindings.FirstOrDefault(a => a.Offset == argument.Offset);
            if (current.Literal is not { } vector || current != (argument with { Literal = vector }) ||
                bindings.Count(a => a.Value == uint.MaxValue) != 1 || bindings.Any(a => a.Literal != vector))
                throw new InvalidDataException("The selected shader literal or one of its bindings has changed.");
            return vector;
        }
        return Apply(WaWValueKind.Shader, zone, offset, original, value, Find, (0, value.X), (4, value.Y), (8, value.Z), (12, value.W));
    }

    internal static void ValidateMix(WaWSoundMix edit, WaWSoundMix? original = null)
    {
        if (!float.IsFinite(edit.VolumeMin) || !float.IsFinite(edit.VolumeMax) ||
            !float.IsFinite(edit.PitchMin) || !float.IsFinite(edit.PitchMax) ||
            !float.IsFinite(edit.DistanceMin) || !float.IsFinite(edit.DistanceMax) ||
            !float.IsFinite(edit.Probability) || !float.IsFinite(edit.ReverbSend))
            throw new InvalidDataException("Enter finite numbers.");
        Range("Volume", original?.VolumeMin, original?.VolumeMax, edit.VolumeMin, edit.VolumeMax, 1);
        Range("Pitch", original?.PitchMin, original?.PitchMax, edit.PitchMin, edit.PitchMax, float.MaxValue, positive: true);
        Range("Distance", original?.DistanceMin, original?.DistanceMax, edit.DistanceMin, edit.DistanceMax, float.MaxValue);
        Fraction("Probability", original?.Probability, edit.Probability);
        Fraction("Reverb send", original?.ReverbSend, edit.ReverbSend);
    }

    private static void Fraction(string label, float? before, float value)
    {
        if (before != value && value is < 0 or > 1)
            throw new InvalidDataException($"{label} must be between 0 and 1.");
    }

    private static void Range(string label, float? oldMin, float? oldMax, float min, float max, float limit, bool positive = false)
    {
        if (min == oldMin && max == oldMax) return;
        if (min < 0 || positive && min == 0 || max < min || max > limit)
            throw new InvalidDataException($"{label} needs an ordered minimum and maximum " +
                (positive ? "above zero." : limit == 1 ? "between 0 and 1." : "at or above zero."));
    }

    private static WaWValueEdit Apply<T>(WaWValueKind kind, byte[] zone, int start, T original, T edit, Func<WaWStringReferences, T> find,
        params (int Field, float Value)[] fields) where T : IEquatable<T>
    {
        if (fields.Any(f => !float.IsFinite(f.Value))) throw new InvalidDataException("Enter finite numbers.");
        if (original.Equals(edit)) throw new InvalidDataException("Change a value before applying.");
        int offset = start + fields[0].Field;
        int size = fields[^1].Field - fields[0].Field + sizeof(float);
        if (offset < 0 || offset > zone.Length - size) throw new InvalidDataException("Invalid field range.");
        var bytes = zone.AsSpan(offset, size).ToArray();
        foreach (var (field, value) in fields)
            BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(start + field - offset), value);
        return ApplyBytes(kind, zone, offset, bytes, (refs, changed) => (changed ? edit : original).Equals(find(refs)));
    }

    internal static WaWValueEdit ApplyBytes(WaWValueKind kind, byte[] zone, int offset, byte[] bytes,
        Func<WaWStringReferences, bool, bool> matches)
    {
        int size = bytes.Length;
        var before = WaWPs3Validator.VerifyStructure(zone, out var refs);
        if (offset < 0 || offset > zone.Length - size || refs == null ||
            before.Issues.Any(i => i.Severity != WaWValidationSeverity.Warning) || !matches(refs, false))
            throw new InvalidDataException("The zone is invalid or the selected settings have changed. Reopen the asset.");
        if (zone.AsSpan(offset, size).SequenceEqual(bytes)) throw new InvalidDataException("Change a value before applying.");
        byte[] staged = (byte[])zone.Clone();
        bytes.CopyTo(staged, offset);
        var after = WaWPs3Validator.VerifyStructure(staged, out var updated);
        if (updated == null || after.Issues.Any(i => i.Severity != WaWValidationSeverity.Warning) ||
            updated.AssetRanges.Count != refs.AssetRanges.Count || !matches(updated, true))
            throw new InvalidDataException("Could not verify the updated settings. No changes were applied.");
        var result = new WaWValueEdit(after, updated, offset, size) { Kind = kind, OriginalBytes = zone.AsSpan(offset, size).ToArray() };
        staged.AsSpan(offset, size).CopyTo(zone.AsSpan(offset));
        return result;
    }
}
