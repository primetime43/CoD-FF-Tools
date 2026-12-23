using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWAssetDependenciesTests
{
    [Fact]
    public void MatchesNamesByAssetTypeAndReadsNestedTechSets()
    {
        var active = Read(
            (CoD5AssetTypePS3.techset, Named(0xD4, ",shared")),
            (CoD5AssetTypePS3.techset, Named(0xD4, ",local")),
            (CoD5AssetTypePS3.techset, Named(0xD4, "LOCAL")),
            (CoD5AssetTypePS3.fx, Named(0x24, "shared")));
        var reference = Assert.Single(active.ExternalReferences);
        Assert.Equal(new WaWAssetKey(CoD5AssetTypePS3.techset, "shared"), reference.Target);
        Assert.Equal(0, reference.SourceAssetIndex);

        byte[] material = Named(0xD0, "provider");
        Write(material, 0xBC, uint.MaxValue);
        var provider = Read((CoD5AssetTypePS3.material, [.. material, .. Named(0xD4, "SHARED")]));
        Assert.True(provider.Defines(reference.Target));
        Assert.Empty(provider.ExternalReferences);

        var aliasOnly = Read((CoD5AssetTypePS3.techset, Named(0xD4, ",shared")));
        Assert.False(aliasOnly.Defines(reference.Target));
    }

    private static WaWAssetDependencies Read(params (CoD5AssetTypePS3 Type, byte[] Body)[] assets)
    {
        var header = new byte[0x34 + assets.Length * 8];
        Write(header, 0x18, 0x10000);
        Write(header, 0x2C, (uint)assets.Length);
        Write(header, 0x30, uint.MaxValue);
        for (int i = 0; i < assets.Length; i++)
        {
            Write(header, 0x34 + i * 8, (uint)assets[i].Type);
            Write(header, 0x38 + i * 8, uint.MaxValue);
        }
        byte[] payload = [.. header, .. assets.SelectMany(asset => asset.Body)];
        var zone = WaWStringReferences.Create(payload, false, [], collectAssetRanges: true, collectNamedAssets: true);
        Assert.Equal(assets.Length, zone.VerifiedAssetCount);
        return WaWAssetDependencies.Read(zone);
    }

    private static byte[] Named(int size, string name)
    {
        var header = new byte[size];
        Write(header, 0, uint.MaxValue);
        return [.. header, .. System.Text.Encoding.Latin1.GetBytes(name), 0];
    }

    private static void Write(byte[] buffer, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset), value);
}
