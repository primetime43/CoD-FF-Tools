using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWDestructibleTests
{
    [Fact]
    public void ReadsContiguousPiecesAndFixupsBeforeAdvancingToTheNextAsset()
    {
        var (zone, followingAsset) = BuildZone();
        var parsed = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true, collectNamedAssets: true);

        Assert.Equal(2, parsed.VerifiedAssetCount);
        var asset = parsed.AssetRanges[0];
        Assert.Equal("breakable", asset.Name);
        Assert.Equal(followingAsset, asset.EndOffset);
        Assert.Equal(followingAsset, parsed.AssetRanges[1].StartOffset);
        Assert.Equal("after", parsed.AssetRanges[1].Name);
        Assert.Equal(zone.Length, parsed.VerifiedEndOffset);

        var definition = Assert.IsType<WaWDestructibleDefinition>(asset.Destructible);
        Assert.Equal(2u, definition.DeclaredPieceCount);
        var first = definition.Pieces[0];
        var second = definition.Pieces[1];
        Assert.Equal(0xF8, second.Offset - first.Offset);
        Assert.Equal("glass", parsed.ReadMenuText(first.Name));
        Assert.Equal(3, first.TagId);
        Assert.Equal(27, first.BaseHealth);
        Assert.True(definition.ClientOnly);
        Assert.Equal(255, first.ParentPiece);
        Assert.Equal(2.5f, first.ExplosiveDamageScale);
        Assert.Equal(.75f, first.Stages[0].BreakHealth);
        Assert.Equal(0x81u, first.Stages[0].Flags);
        Assert.Equal("stage text", parsed.ReadMenuText(first.Stages[0].BreakNotify));
        Assert.Equal("break_first", parsed.ReadMenuText(first.Stages[0].BreakSound));
        Assert.Equal("break_last", parsed.ReadMenuText(second.Stages[4].BreakSound));
        Assert.Equal(5, first.Stages.Count);
        Assert.Equal(uint.MaxValue, first.Stages[0].EffectPointer);
        Assert.Equal(second.Offset + 4 * 0x28, second.Stages[4].Offset);
        Assert.Equal(uint.MaxValue, second.Stages[4].SoundPointer);

        var dependencies = WaWAssetDependencies.Read(parsed).ExternalReferences;
        Assert.Contains(dependencies, reference => reference.Target == new WaWAssetKey(CoD5AssetTypePS3.xmodel, "model"));
        Assert.Contains(dependencies, reference => reference.Target == new WaWAssetKey(CoD5AssetTypePS3.fx, "spark"));
        Assert.Contains(dependencies, reference => reference.Target == new WaWAssetKey(CoD5AssetTypePS3.sound, "break_last"));
    }

    [Fact]
    public void DoesNotPublishAnAssetWithATruncatedNestedSoundName()
    {
        var (zone, followingAsset) = BuildZone();
        var parsed = WaWStringReferences.Create(zone[..(followingAsset - 1)], false, [], collectAssetRanges: true);

        Assert.Empty(parsed.AssetRanges);
        Assert.Equal(0x44, parsed.VerifiedEndOffset);
    }

    private static (byte[] Zone, int FollowingAsset) BuildZone()
    {
        var prefix = new byte[0x44];
        Write(prefix, 0x18, 0x4000);
        Write(prefix, 0x2C, 2);
        Write(prefix, 0x30, uint.MaxValue);
        Write(prefix, 0x34, (uint)CoD5AssetTypePS3.destructibledef);
        Write(prefix, 0x38, uint.MaxValue);
        Write(prefix, 0x3C, (uint)CoD5AssetTypePS3.localize);
        Write(prefix, 0x40, uint.MaxValue);

        var header = new byte[0x14];
        Write(header, 0, uint.MaxValue);
        Write(header, 8, 2);
        Write(header, 0x0C, uint.MaxValue);
        Write(header, 0x10, 1);
        var first = new byte[0xF8];
        Write(first, 4, BitConverter.SingleToUInt32Bits(.75f));
        Write(first, 8, 0x81);
        first[0xCE] = 255;
        Write(first, 0xD8, BitConverter.SingleToUInt32Bits(2.5f));
        Write(first, 0, uint.MaxValue - 1);
        Write(first, 0x0C, uint.MaxValue);
        Write(first, 0x10, uint.MaxValue);
        Write(first, 0x14, uint.MaxValue);
        Write(first, 0xC8, uint.MaxValue);
        BinaryPrimitives.WriteUInt16BigEndian(first.AsSpan(0xCC), 3);
        Write(first, 0xE4, 27);
        var second = new byte[0xF8];
        Write(second, 4 * 0x28 + 0x10, uint.MaxValue);

        var model = new byte[0xD4];
        Write(model, 0, uint.MaxValue);
        var effect = new byte[0x24];
        Write(effect, 0, uint.MaxValue);
        byte[] namePointer = [0xFF, 0xFF, 0xFF, 0xFF];
        byte[] destructible = [.. prefix, .. header, .. "breakable\0"u8, .. first, .. second,
            .. model, .. ",model\0"u8, .. effect, .. ",spark\0"u8, .. namePointer, .. "break_first\0"u8,
            .. "stage text\0"u8, .. "glass\0"u8, .. namePointer, .. "break_last\0"u8];
        return ([.. destructible, .. namePointer, .. namePointer, .. "text\0after\0"u8], destructible.Length);
    }

    private static void Write(byte[] buffer, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset), value);
}
