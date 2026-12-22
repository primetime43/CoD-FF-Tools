using System.Buffers.Binary;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWEffectTests
{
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
