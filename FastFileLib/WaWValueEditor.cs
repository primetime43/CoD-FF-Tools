using System.Buffers.Binary;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

public sealed record WaWValueEdit(WaWZoneValidation Structure, WaWStringReferences References, int Offset, int Size);

/// <summary>Fixed-size changes to locally stored WaW PS3 sound variants and physics presets.</summary>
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
        var expected = original with
        {
            VolumeMin = edit.VolumeMin, VolumeMax = edit.VolumeMax, PitchMin = edit.PitchMin, PitchMax = edit.PitchMax,
            DistanceMin = edit.DistanceMin, DistanceMax = edit.DistanceMax, Probability = edit.Probability,
            ReverbSend = edit.ReverbSend
        };
        if (expected != edit)
            throw new InvalidDataException("Only the selected variant's mix and distance settings can be changed.");
        Range("Volume", original.VolumeMin, original.VolumeMax, edit.VolumeMin, edit.VolumeMax, 1);
        Range("Pitch", original.PitchMin, original.PitchMax, edit.PitchMin, edit.PitchMax, float.MaxValue, positive: true);
        Range("Distance", original.DistanceMin, original.DistanceMax, edit.DistanceMin, edit.DistanceMax, float.MaxValue);
        Fraction("Probability", original.Probability, edit.Probability);
        Fraction("Reverb send", original.ReverbSend, edit.ReverbSend);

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

        return Apply(zone, original.Offset, original with { File = null }, expected with { File = null }, Find,
            (0x1C, edit.VolumeMin), (0x20, edit.VolumeMax), (0x24, edit.PitchMin), (0x28, edit.PitchMax),
            (0x2C, edit.DistanceMin), (0x30, edit.DistanceMax), (0x3C, edit.Probability), (0x64, edit.ReverbSend));
    }

    public static WaWValueEdit SetPreset(byte[] zone, WaWPhysicsPreset original, WaWPhysicsPreset edit)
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
        WaWPhysicsPreset Find(WaWStringReferences refs) => refs.AssetRanges
            .SelectMany(a => a.PhysicsAssets ?? []).OfType<WaWPhysicsPreset>()
            .FirstOrDefault(p => p.Offset == original.Offset && CanEdit(p))
            ?? throw new InvalidDataException("The physics preset is no longer available in this zone.");
        return Apply(zone, original.Offset, original, edit, Find, (8, edit.Mass), (12, edit.Bounce),
            (16, edit.Friction), (20, edit.BulletForceScale), (24, edit.ExplosiveForceScale),
            (32, edit.PiecesSpreadFraction), (36, edit.PiecesUpwardVelocity), (44, edit.GravityScale));
    }

    private static void Fraction(string label, float before, float value)
    {
        if (before != value && value is < 0 or > 1)
            throw new InvalidDataException($"{label} must be between 0 and 1.");
    }

    private static void Range(string label, float oldMin, float oldMax, float min, float max, float limit, bool positive = false)
    {
        if (min == oldMin && max == oldMax) return;
        if (min < 0 || positive && min == 0 || max < min || max > limit)
            throw new InvalidDataException($"{label} needs an ordered minimum and maximum " +
                (positive ? "above zero." : limit == 1 ? "between 0 and 1." : "at or above zero."));
    }

    private static WaWValueEdit Apply<T>(byte[] zone, int start, T original, T edit, Func<WaWStringReferences, T> find,
        params (int Field, float Value)[] fields) where T : IEquatable<T>
    {
        if (fields.Any(f => !float.IsFinite(f.Value))) throw new InvalidDataException("Enter finite numbers.");
        if (original.Equals(edit)) throw new InvalidDataException("Change a value before applying.");
        var before = WaWPs3Validator.VerifyStructure(zone, out var refs);
        if (refs == null || before.Issues.Any(i => i.Severity != WaWValidationSeverity.Warning) || !original.Equals(find(refs)))
            throw new InvalidDataException("The zone is invalid or the selected settings have changed. Reopen the asset.");
        byte[] staged = (byte[])zone.Clone();
        foreach (var (field, value) in fields)
            BinaryPrimitives.WriteSingleBigEndian(staged.AsSpan(start + field), value);
        var after = WaWPs3Validator.VerifyStructure(staged, out var updated);
        if (updated == null || after.Issues.Any(i => i.Severity != WaWValidationSeverity.Warning) ||
            updated.AssetRanges.Count != refs.AssetRanges.Count || !edit.Equals(find(updated)))
            throw new InvalidDataException("Could not verify the updated settings. No changes were applied.");
        int offset = start + fields[0].Field;
        int size = fields[^1].Field - fields[0].Field + sizeof(float);
        staged.AsSpan(offset, size).CopyTo(zone.AsSpan(offset));
        return new(after, updated, offset, size);
    }
}
