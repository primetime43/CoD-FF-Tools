using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWMaterialTests
{
    [Fact]
    public void ReadsTexturesConstantsAndRenderStatesAndResolvesSharedTables()
    {
        var bytes = BuildZone();
        var zone = WaWStringReferences.Create(bytes, false, [], collectAssetRanges: true, collectNamedAssets: true);
        Assert.Equal(2, zone.VerifiedAssetCount);
        Assert.Equal(bytes.Length, zone.VerifiedEndOffset);

        var first = Assert.IsType<WaWMaterialDetails>(zone.AssetRanges[0].Material?.Details);
        var second = Assert.IsType<WaWMaterialDetails>(zone.AssetRanges[1].Material?.Details);
        Assert.Equal("first", first.Name);
        Assert.Equal("second", second.Name);
        Assert.Equal(",testtech", first.TechniqueSetName);
        Assert.Same(first.TechniqueSet, second.TechniqueSet);
        Assert.Equal(",testtech", second.TechniqueSetName);
        var texture = Assert.Single(second.Textures.Entries);
        Assert.Equal("Color map", texture.Role);
        Assert.Equal(0x12345678u, texture.NameHash);
        Assert.Equal(",image", texture.ImageName);
        var constant = Assert.Single(second.Constants.Entries);
        Assert.Equal("colorTint", constant.Name);
        Assert.Equal(0.5f, constant.Value.Y);
        var state = Assert.Single(second.States.Entries);
        Assert.Equal(new WaWMaterialStateWords(0x10203040, 0x50607080), state.Words);
        var references = WaWAssetDependencies.Read(zone).ExternalReferences;
        Assert.Equal(4, references.Count);
        Assert.Contains(references, reference => reference.SourceAssetIndex == 1 &&
            reference.Target == new WaWAssetKey(CoD5AssetTypePS3.techset, "testtech"));
        Assert.Contains(references, reference => reference.SourceAssetIndex == 1 &&
            reference.Target == new WaWAssetKey(CoD5AssetTypePS3.image, "image"));
    }

    [Fact]
    public void DoesNotPublishDetailForAnIncompleteStateTable()
    {
        var bytes = BuildZone();
        int cutoff = bytes.Length - 0xD0 - "second\0"u8.Length - 1;
        var zone = WaWStringReferences.Create(bytes[..cutoff], false, [], collectAssetRanges: true);
        Assert.Empty(zone.AssetRanges);
        Assert.Equal(0x44, zone.VerifiedEndOffset);
    }

    private static byte[] BuildZone()
    {
        var prefix = new byte[0x44];
        Write(prefix, 0x18, 0x4000);
        Write(prefix, 0x2C, 2);
        Write(prefix, 0x30, uint.MaxValue);
        for (int offset = 0x34; offset < prefix.Length; offset += 8)
        {
            Write(prefix, offset, (uint)CoD5AssetTypePS3.material);
            Write(prefix, offset + 4, uint.MaxValue);
        }

        var first = new byte[0xD0];
        Write(first, 0, uint.MaxValue);
        first[0x4B] = first[0x4C] = first[0x4D] = 1;
        Write(first, 0xBC, uint.MaxValue - 1);
        Write(first, 0xC0, uint.MaxValue);
        Write(first, 0xC4, uint.MaxValue);
        Write(first, 0xC8, uint.MaxValue);

        var techSet = new byte[0xD4];
        Write(techSet, 0, uint.MaxValue);
        var texture = new byte[0x10];
        Write(texture, 0, 0x12345678);
        texture[7] = 2;
        Write(texture, 0x0C, uint.MaxValue);
        var image = new byte[0x34];
        Write(image, 0x30, uint.MaxValue);
        var constant = new byte[0x20];
        "colorTint"u8.CopyTo(constant.AsSpan(4));
        Write(constant, 0x14, BitConverter.SingleToUInt32Bits(0.5f));
        byte[] state = [0xFF, 0xFF, 0xFF, 0xFE, 0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0x80];

        var second = (byte[])first.Clone();
        // Verified block starts for the TechSet alias (24), texture table (40), constants (64) and states (96).
        Write(second, 0xBC, 0x80000019);
        Write(second, 0xC0, 0x80000029);
        Write(second, 0xC4, 0x80000041);
        Write(second, 0xC8, 0x80000061);
        return [.. prefix, .. first, .. "first\0"u8, .. techSet, .. ",testtech\0"u8, .. texture,
            .. image, .. ",image\0"u8, .. constant, .. state, .. second, .. "second\0"u8];
    }

    private static void Write(byte[] bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
}
