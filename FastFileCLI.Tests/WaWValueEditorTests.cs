using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWValueEditorTests
{
    private static byte[] Zone()
    {
        // Two aliases with no audio payload, followed by one physics preset.
        byte[] zone = [.. new byte[0x44 + 12], .. "sfx\0"u8, .. new byte[2 * 0xB8 + 0x30], .. "box\0"u8];
        void Word(int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(offset), value);
        Word(0, (uint)zone.Length - 0x24);
        Word(8, 0x10B0);
        Word(0x18, 16 + 4 + 2 * 0xB8 + 4);
        Word(0x2C, 2);
        Word(0x30, uint.MaxValue);
        Word(0x34, (uint)CoD5AssetTypePS3.sound);
        Word(0x38, uint.MaxValue);
        Word(0x3C, (uint)CoD5AssetTypePS3.physpreset);
        Word(0x40, uint.MaxValue);
        Word(0x44, uint.MaxValue);
        Word(0x48, uint.MaxValue);
        Word(0x4C, 2);
        Word(0x54 + 2 * 0xB8, uint.MaxValue);
        return zone;
    }

    [Fact]
    public void RevertingAnAliasPreservesOtherPendingValues()
    {
        var zone = Zone();
        var original = zone.ToArray();
        WaWPs3Validator.VerifyStructure(zone, out var refs);
        var sound = refs!.AssetRanges[0];
        var alias = sound.Sound!.Aliases[1];
        var first = WaWValueEditor.SetSound(zone, sound, 1, alias with { Probability = .75f });
        var preset = Assert.IsType<WaWPhysicsPreset>(first.References.AssetRanges[1].TopLevelPhysics);
        var second = WaWValueEditor.SetPreset(zone, preset, preset with { Mass = 3f });
        Assert.Equal(WaWValueKind.Sound, first.Kind);
        Assert.Equal(WaWValueKind.PhysicsPreset, second.Kind);
        first.OriginalBytes.CopyTo(zone, first.Offset);
        WaWPs3Validator.VerifyStructure(zone, out var reverted);
        Assert.Equal(alias, reverted!.AssetRanges[0].Sound!.Aliases[1]);
        Assert.Equal(preset with { Mass = 3f }, reverted.AssetRanges[1].TopLevelPhysics);
        second.OriginalBytes.CopyTo(zone, second.Offset);
        Assert.Equal(original, zone);
    }

    [Fact]
    public void SelectedAliasAndPresetSurviveVerifiedSaveTogether()
    {
        using var dir = new TempDir();
        var zone = Zone();
        var structure = WaWPs3Validator.VerifyStructure(zone, out var refs);
        Assert.DoesNotContain(structure.Issues, i => i.Severity != WaWValidationSeverity.Warning);
        var plan = new WaWPs3SavePlan(dir.Write("original.zone", zone), structure.Catalog, new Dictionary<int, byte[]>());
        var asset = refs!.AssetRanges[0];
        var alias = asset.Sound!.Aliases[1] with
        {
            VolumeMin = .25f, VolumeMax = .8f, PitchMin = .9f, PitchMax = 1.1f,
            DistanceMin = 2, DistanceMax = 35, Probability = .5f, ReverbSend = .15f
        };
        var first = WaWValueEditor.SetSound(zone, asset, 1, alias);
        plan.ExpectBytes(first.Offset, zone.AsSpan(first.Offset, first.Size));
        var preset = Assert.IsType<WaWPhysicsPreset>(first.References.AssetRanges[1].TopLevelPhysics);
        var changed = preset with
        {
            Mass = 2, Bounce = .4f, Friction = 1.5f, GravityScale = .85f, BulletForceScale = 10,
            ExplosiveForceScale = 11, PiecesSpreadFraction = .5f, PiecesUpwardVelocity = 20
        };
        var second = WaWValueEditor.SetPreset(zone, preset, changed);
        plan.ExpectBytes(second.Offset, zone.AsSpan(second.Offset, second.Size));
        string output = Path.Combine(dir.Path, "result.ff");
        WaWPs3VerifiedSave.Save(zone, Path.Combine(dir.Path, "result.zone"), output, plan);
        var (saved, read) = WaWEffectEditor.ReadCompanion(output);
        Assert.Equal(zone, saved);
        Assert.Equal(asset.Sound.Aliases[0], read.AssetRanges[0].Sound!.Aliases[0]);
        Assert.Equal(alias, read.AssetRanges[0].Sound!.Aliases[1]);
        Assert.Equal(changed, read.AssetRanges[1].TopLevelPhysics);
    }

    [Fact]
    public void InvalidOrStaleChangesLeaveTheZoneUntouched()
    {
        var zone = Zone();
        WaWPs3Validator.VerifyStructure(zone, out var refs);
        var asset = refs!.AssetRanges[0];
        var alias = asset.Sound!.Aliases[1];
        var preset = Assert.IsType<WaWPhysicsPreset>(refs.AssetRanges[1].TopLevelPhysics);
        var original = zone.ToArray();
        foreach (var invalid in new[] { alias with { VolumeMin = 1 }, alias with { PitchMin = -1 },
            alias with { DistanceMax = -1 }, alias with { Probability = 2 }, alias with { Flags = 1 } })
            Assert.Throws<InvalidDataException>(() => WaWValueEditor.SetSound(zone, asset, 1, invalid));
        foreach (var invalid in new[] { preset with { Mass = -1 }, preset with { GravityScale = float.PositiveInfinity },
            preset with { PiecesSpreadFraction = 2 }, preset with { FlagsWord = 1 } })
            Assert.Throws<InvalidDataException>(() => WaWValueEditor.SetPreset(zone, preset, invalid));
        Assert.Equal(original, zone);
        WaWValueEditor.SetSound(zone, asset, 1, alias with { Probability = .4f });
        WaWValueEditor.SetPreset(zone, preset, preset with { Mass = 4 });
        var updated = zone.ToArray();
        Assert.Throws<InvalidDataException>(() => WaWValueEditor.SetSound(zone, asset, 1, alias with { Probability = 1 }));
        Assert.Throws<InvalidDataException>(() => WaWValueEditor.SetPreset(zone, preset, preset with { Mass = 6 }));
        Assert.Equal(updated, zone);
    }
}
