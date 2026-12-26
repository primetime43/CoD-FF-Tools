using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWPrimaryLightTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CommonWorldLightsResolveInlineAndSharedDefinitions(bool referenceOnly)
    {
        byte[] prefix = new byte[0x44];
        Word(prefix, 0x18, 0x1000);
        Word(prefix, 0x2C, 2);
        Word(prefix, 0x30, uint.MaxValue);
        Word(prefix, 0x34, (uint)CoD5AssetTypePS3.com_map);
        Word(prefix, 0x38, uint.MaxValue);
        Word(prefix, 0x3C, (uint)CoD5AssetTypePS3.lightdef);
        Word(prefix, 0x40, uint.MaxValue);

        byte[] world = new byte[0x40];
        Word(world, 0, uint.MaxValue);
        Word(world, 8, 2);
        Word(world, 0x0C, uint.MaxValue);
        byte[] spot = new byte[0x48];
        spot[0] = 2;
        spot[1] = 1;
        spot[2] = 9;
        spot[3] = 0xFE;
        Float(spot, 0x40, 2.5f);
        Float(spot, 0x08, 2);
        Float(spot, 0x0C, 1);
        Float(spot, 0x10, 0.5f);
        Float(spot, 0x1C, 1);
        Float(spot, 0x20, -100);
        Float(spot, 0x24, 50);
        Float(spot, 0x28, 120);
        Float(spot, 0x2C, 400);
        Float(spot, 0x30, 0.5f);
        Float(spot, 0x34, 1);
        Word(spot, 0x44, uint.MaxValue);
        byte[] point = (byte[])spot.Clone();
        point[0] = 3;
        const uint sharedName = 0x800000A5; // Asset list + "map\0" + two 0x48-byte light records.
        Word(point, 0x44, sharedName);

        byte[] definition = new byte[0x10];
        Word(definition, 0, sharedName);
        Word(definition, 4, uint.MaxValue);
        definition[8] = 0x62;
        Word(definition, 0x0C, 19);
        byte[] image = new byte[0x34];
        image[4] = 0x81;
        image[5] = 1;
        Word(image, 8, 0x01A9FF);
        Word(image, 0x0C, 0x00010001);
        image[0x11] = 1;
        Word(image, 0x14, 1);
        Word(image, 0x2C, uint.MaxValue);
        Word(image, 0x30, uint.MaxValue);
        if (referenceOnly)
            Word(image, 0x2C, 0);
        byte[] imageName = referenceOnly ? ",falloff\0"u8.ToArray() : "falloff\0"u8.ToArray();
        byte[] zone = [.. prefix, .. world, .. "map\0"u8, .. spot, .. point, .. "fixture\0"u8,
            .. definition, .. image, .. imageName, .. new byte[referenceOnly ? 0 : 128]];

        var ranges = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges;
        Assert.Equal(2, ranges.Count);
        Assert.Equal(zone.Length, ranges[1].EndOffset);
        var lights = Assert.IsAssignableFrom<IReadOnlyList<WaWPrimaryLight>>(ranges[0].PrimaryLights);
        Assert.Equal(2, lights.Count);
        Assert.All(lights, light => Assert.Equal("fixture", light.DefinitionName));
        Assert.Equal((byte)2, lights[0].Type);
        Assert.True(lights[0].CanUseShadowMap);
        Assert.Equal(9, lights[0].Exponent);
        Assert.Equal(-2, lights[0].Priority);
        Assert.Equal(2.5f, lights[0].TranslationLimit);
        Assert.Equal(Vector3.UnitZ, lights[0].Direction);
        Assert.Equal(new Vector3(2, 1, 0.5f), lights[0].Color);
        Assert.Equal(new Vector3(-100, 50, 120), lights[0].Origin);
        Assert.Equal(400f, lights[0].Radius);
        Assert.Equal(0.5f, lights[0].OuterCosine);
        Assert.Equal(1f, lights[0].InnerCosine);
        Assert.Equal((byte)3, lights[1].Type);
        Assert.Equal("fixture", ranges[1].Name);
        var lightDef = Assert.IsType<WaWLightDefinition>(ranges[1].LightDefinition);
        Assert.Equal(referenceOnly ? ",falloff" : "falloff", lightDef.AttenuationName);
        Assert.Equal(!referenceOnly, lightDef.AttenuationImage != null);
        Assert.Equal((byte)0x62, lightDef.SamplerState);
        Assert.Equal(19, lightDef.LightmapLookupStart);

        var update = lights[0] with { Color = new Vector3(4, 2, 1), Direction = -2 * Vector3.UnitY, Radius = 800 };
        WaWPrimaryLightEditor.CreatePatch(zone, lights[0], update).CopyTo(zone, lights[0].RecordOffset);
        var reopened = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges;
        Assert.Equal(ranges[1].EndOffset, reopened[1].EndOffset);
        var edited = reopened[0].PrimaryLights![0];
        Assert.Equal(update.Color, edited.Color);
        Assert.Equal(-Vector3.UnitY, edited.Direction);
        Assert.Equal(800f, edited.Radius);
        Assert.Equal(lights[1], reopened[0].PrimaryLights![1]);
    }

    private static void Word(byte[] buffer, int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset), value);
    private static void Float(byte[] buffer, int offset, float value) => BinaryPrimitives.WriteSingleBigEndian(buffer.AsSpan(offset), value);
}
