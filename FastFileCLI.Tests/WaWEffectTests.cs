using System.Buffers.Binary;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWEffectTests
{
    private static byte[] SpriteZone(bool loop = false)
    {
        var zone = new byte[0x64 + 0x100 + 2 * 0x60 + 2 * 0x30];
        WriteWord(zone, 0, (uint)zone.Length - 0x24);
        WriteWord(zone, 8, 0x10B0);
        WriteWord(zone, 0x18, 556);
        WriteWord(zone, 0x2C, 1);
        WriteWord(zone, 0x30, uint.MaxValue);
        WriteWord(zone, 0x34, 0x1C);
        WriteWord(zone, 0x38, uint.MaxValue);
        WriteWord(zone, 0x3C, uint.MaxValue);
        WriteWord(zone, 0x48, loop ? 80u : 0);
        WriteWord(zone, loop ? 0x4C : 0x50, 1);
        WriteWord(zone, 0x5C, uint.MaxValue);
        "fx1\0"u8.CopyTo(zone.AsSpan(0x60));
        const int p = 0x64;
        WriteWord(zone, p + 4, loop ? 40u : 1);
        WriteWord(zone, p + 8, loop ? 3u : 0);
        WriteWord(zone, p + 0x28, 10);
        WriteWord(zone, p + 0x30, 100);
        zone[p + 0xB5] = zone[p + 0xB6] = zone[p + 0xB7] = 1;
        WriteWord(zone, p + 0xB8, uint.MaxValue);
        WriteWord(zone, p + 0xBC, uint.MaxValue);
        const int velocity = p + 0x100, appearance = velocity + 0xC0;
        BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(velocity + 0x60 + 24), 0.1f);
        for (int i = 0; i < 2; i++)
        {
            int sample = appearance + i * 0x30;
            WriteWord(zone, sample, i == 0 ? 0xFF0000FF : 0x0000FFFF);
            WriteWord(zone, sample + 24, i == 0 ? 0xFF0000FF : 0x0000FFFF);
            BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(sample + 12), 2 + 4 * i);
            BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(sample + 16), 1);
        }
        return zone;
    }

    private static WaWAssetRange Read(byte[] zone)
    {
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        Assert.DoesNotContain(structure.Issues, i => i.Severity != WaWValidationSeverity.Warning);
        return Assert.Single(references!.AssetRanges);
    }

    [Fact]
    public void SamplesSerializedDisplacementColorAndSizeAtAnyTime()
    {
        var zone = SpriteZone();
        var elements = Read(zone).Effect!.Elements;
        var clip = new WaWEffectPlayback(zone, elements);
        Assert.Equal(110, clip.Duration);
        Assert.Empty(clip.Sample(9));
        var particle = Assert.Single(clip.Sample(60));
        Assert.Equal(5f, particle.Position.X, 3);
        Assert.Equal(4f, particle.Radius.X);
        Assert.Equal(0.5f, particle.Color.X);
        Assert.Equal(0.5f, particle.Color.Z);
        Assert.Empty(clip.Sample(110));
        Assert.Equal(particle, Assert.Single(clip.Sample(60)));
        Assert.Empty(new WaWEffectPlayback(zone, [elements[0] with { Group = WaWEffectElementGroup.Emission }]).Sample(60));
    }

    [Fact]
    public void BurstEditsSurviveFastFileSaveAndStaleEditsAreRejected()
    {
        using var dir = new TempDir();
        var zone = SpriteZone();
        var asset = Read(zone);
        var plan = new WaWPs3SavePlan(dir.Write("original.zone", zone),
            WaWPs3Validator.VerifyStructure(zone).Catalog, new Dictionary<int, byte[]>());
        var edit = asset.Effect!.Elements[0] with { Delay = new(20, 0), Lifetime = new(200, 10), SpawnCount = 3 };
        WaWEffectEditor.Apply(zone, asset, edit);
        var updated = zone.ToArray();
        Assert.Throws<InvalidDataException>(() => WaWEffectEditor.Apply(zone, asset, edit));
        Assert.Equal(updated, zone);
        plan.ExpectBytes(asset.StartOffset, zone.AsSpan(asset.StartOffset));
        string output = Path.Combine(dir.Path, "result.ff");
        WaWPs3VerifiedSave.Save(zone, Path.Combine(dir.Path, "result.zone"), output, plan);
        var (saved, references) = WaWEffectEditor.ReadCompanion(output);
        Assert.Equal(updated, saved);
        var elements = Assert.Single(references.AssetRanges).Effect!.Elements;
        Assert.Equal(edit.Lifetime, elements[0].Lifetime);
        Assert.Equal(3, new WaWEffectPlayback(saved, elements).Sample(30).Count());
    }

    [Fact]
    public void LoopEditRecomputesLastSpawnAndRejectsOverflowWithoutPartialWrites()
    {
        var zone = SpriteZone(loop: true);
        var asset = Read(zone);
        var edit = asset.Effect!.Elements[0] with { LoopInterval = 35, RepeatCount = 4 };
        WaWEffectEditor.Apply(zone, asset, edit);
        Assert.Equal(105, BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(0x48)));
        var original = zone.ToArray();
        foreach (var invalid in new[] { edit with { Lifetime = new(0, 0) }, edit with { Delay = new(1, -1) },
                     edit with { LoopInterval = int.MaxValue, Delay = new(5, 0) }, edit with { Offset = 0 } })
        {
            Assert.Throws<InvalidDataException>(() => WaWEffectEditor.Apply(zone, Read(zone), invalid));
            Assert.Equal(original, zone);
        }
    }

    [Fact]
    public void Reader_CollectsEmitterGroupsTimingAndSharedNames()
    {
        var prefix = new byte[0x3C];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 1);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x1C);
        WriteWord(prefix, 0x38, uint.MaxValue);
        var header = new byte[0x24];
        WriteWord(header, 0, uint.MaxValue);
        WriteWord(header, 0x10, 1);
        WriteWord(header, 0x14, 1);
        WriteWord(header, 0x18, 1);
        WriteWord(header, 0x20, uint.MaxValue);
        var elements = new byte[3 * 0x100];
        WriteWord(elements, 0, 0x01000000);
        WriteWord(elements, 4, 40);
        WriteWord(elements, 8, 3);
        WriteWord(elements, 0x28, 16);
        WriteWord(elements, 0x2C, 8);
        WriteWord(elements, 0x30, 120);
        WriteWord(elements, 0x34, 30);
        elements[0xB4] = 9;
        elements[0xB5] = 1;
        WriteWord(elements, 0xC0, uint.MaxValue);
        WriteWord(elements, 0xDC, uint.MaxValue);
        elements[0x1B4] = 11;
        elements[0x1B5] = 1;
        // Block 4 contains eight pool bytes, the padded effect name, three elements, then "alias\0".
        WriteWord(elements, 0x1C0, 0x8000031B);
        WriteWord(elements, 0x2E4, 0x80000ABC);
        byte[] zone = [.. prefix, .. header, .. "fx/parent\0"u8, .. elements, .. "alias\0fx/child\0"u8];

        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        Assert.Equal("fx/parent", range.Name);
        Assert.Equal(zone.Length, range.EndOffset);
        var effect = Assert.IsType<WaWEffect>(range.Effect);
        Assert.Equal((1, 1, 1), (effect.LoopingCount, effect.OneShotCount, effect.EmissionCount));
        Assert.Collection(effect.Elements,
            loop =>
            {
                Assert.Equal(WaWEffectElementGroup.Looping, loop.Group);
                Assert.Equal(40, loop.LoopInterval);
                Assert.Equal(3, loop.RepeatCount);
                Assert.Equal(0x01000000u, loop.Flags);
                Assert.Equal(new WaWEffectTimeRange(16, 8), loop.Delay);
                Assert.Equal(150, loop.Lifetime.End);
                Assert.Equal(WaWEffectReferenceKind.SoundAlias, loop.References[0].Kind);
                Assert.Equal("alias", loop.References[0].Name);
                Assert.Equal("fx/child", loop.References[1].Name);
            },
            oneShot =>
            {
                Assert.Equal(WaWEffectElementGroup.OneShot, oneShot.Group);
                Assert.Null(oneShot.LoopInterval);
                var runner = Assert.Single(oneShot.References);
                Assert.Equal(WaWEffectReferenceKind.Effect, runner.Kind);
                Assert.Equal("fx/child", runner.Name);
                Assert.Equal(oneShot.Offset + 0xC0, runner.Offset);
            },
            emission =>
            {
                Assert.Equal(WaWEffectElementGroup.Emission, emission.Group);
                var unresolved = Assert.Single(emission.References);
                Assert.Equal(0x80000ABCu, unresolved.Pointer);
                Assert.Null(unresolved.Name);
            });
        Assert.Empty(WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true).AssetRanges);
    }

    [Fact]
    public void Reader_ResolvesVisualSlotsAcrossScalarAndArrayReferences()
    {
        var prefix = new byte[0x3C];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 1);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x1C);
        WriteWord(prefix, 0x38, uint.MaxValue);
        var header = new byte[0x24];
        WriteWord(header, 0, uint.MaxValue);
        WriteWord(header, 0x14, 3);
        WriteWord(header, 0x20, uint.MaxValue);
        var elements = new byte[3 * 0x100];
        elements[0xB5] = 1;
        elements[0x1B5] = 2;
        elements[0x2B4] = 10;
        elements[0x2B5] = 1;
        WriteWord(elements, 0xC0, uint.MaxValue);
        WriteWord(elements, 0x1C0, uint.MaxValue);
        WriteWord(elements, 0x2C0, uint.MaxValue);
        var material = new byte[0xD0];
        WriteWord(material, 0, uint.MaxValue);
        var arrays = new byte[16];
        WriteWord(arrays, 0, 0x80000325); // Forward reference to the next visual slot.
        WriteWord(arrays, 4, 0x800000D5); // Scalar material slot in the first element.
        WriteWord(arrays, 8, 0x80000329); // Cyclic reference to this decal slot.
        WriteWord(arrays, 12, 0x80000321); // First visual slot in the previous array.
        byte[] zone = [.. prefix, .. header, .. "fx/resource\0"u8, .. elements, .. material, .. "m/shared\0"u8, .. arrays];

        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        var effect = Assert.IsType<WaWEffect>(range.Effect);
        Assert.Equal(zone.Length, range.EndOffset);
        Assert.Equal("m/shared", Assert.Single(effect.Elements[0].References).Name);
        Assert.Equal(2, effect.Elements[1].References.Count);
        Assert.All(effect.Elements[1].References, visual => Assert.Equal("m/shared", visual.Name));
        Assert.Collection(effect.Elements[2].References,
            cyclic => Assert.Null(cyclic.Name),
            shared => Assert.Equal("m/shared", shared.Name));
    }

    private static void WriteWord(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
