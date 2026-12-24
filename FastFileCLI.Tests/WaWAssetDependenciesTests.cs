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

    [Fact]
    public void Validator_DistinguishesMissingProvidersAndComparesExpectedZoneBytes()
    {
        using var dir = new TempDir();
        byte[] input = Build((CoD5AssetTypePS3.techset, Named(0xD4, ",shared")));
        byte[] definition = Build((CoD5AssetTypePS3.techset, Named(0xD4, "shared")));
        string asset = dir.Write("input.zone", input);
        string provider = dir.Write("provider.zone", definition);
        string corrupt = dir.Write("truncated.zone", []);

        var partial = WaWPs3Validator.Validate(asset);
        Assert.Equal(WaWValidationStatus.Incomplete, partial.Status);
        Assert.Equal(WaWDependencyStatus.Unverified, Assert.Single(partial.Dependencies).Status);

        var missing = WaWPs3Validator.Validate(asset, completeLoadSet: true);
        Assert.Equal(WaWValidationStatus.Failed, missing.Status);
        Assert.Equal(WaWDependencyStatus.Missing, Assert.Single(missing.Dependencies).Status);

        var unreadable = WaWPs3Validator.Validate(asset, [corrupt], completeLoadSet: true);
        Assert.Equal(WaWDependencyStatus.Unverified, Assert.Single(unreadable.Dependencies).Status);
        Assert.False(Assert.Single(unreadable.Providers).StructureVerified);

        var resolved = WaWPs3Validator.Validate(asset, [provider], asset, completeLoadSet: true);
        Assert.Equal(WaWValidationStatus.Passed, resolved.Status);
        Assert.True(resolved.MatchesExpectedZone);
        Assert.Equal(WaWDependencyStatus.Resolved, Assert.Single(resolved.Dependencies).Status);

        var mismatch = WaWPs3Validator.Validate(asset, [provider], provider);
        Assert.Equal(WaWValidationStatus.Failed, mismatch.Status);
        Assert.False(mismatch.MatchesExpectedZone);
        Assert.Contains(mismatch.Issues, issue => issue.Code == "zone-mismatch");
    }

    [Fact]
    public void Validator_DoesNotDeclareAnAssetMissingWhenTheInputWalkStoppedEarly()
    {
        using var dir = new TempDir();
        byte[] data = Build((CoD5AssetTypePS3.techset, Named(0xD4, ",shared")),
            (CoD5AssetTypePS3.techset, Named(0xD4, "shared")));
        Write(data, 0x3C, (uint)CoD5AssetTypePS3.packindex);
        var report = WaWPs3Validator.Validate(dir.Write("partial.zone", data), completeLoadSet: true);
        Assert.Equal(WaWValidationStatus.Incomplete, report.Status);
        Assert.Equal(1, report.Structure!.VerifiedAssets);
        Assert.Equal(WaWDependencyStatus.Unverified, Assert.Single(report.Dependencies).Status);
    }

    [Fact]
    public void Validator_ExcludesProvidersWithInvalidPackedPointers()
    {
        using var dir = new TempDir();
        string input = dir.Write("input.zone", Build((CoD5AssetTypePS3.techset, Named(0xD4, ",shared"))));
        byte[] definition = Named(0xD4, "shared");
        Write(definition, 8, 0xE0000001);
        string provider = dir.Write("broken.zone", Build((CoD5AssetTypePS3.techset, definition)));
        var report = WaWPs3Validator.Validate(input, [provider], completeLoadSet: true);
        Assert.Equal(WaWValidationStatus.Incomplete, report.Status);
        Assert.False(Assert.Single(report.Providers).StructureVerified);
        Assert.Equal(WaWDependencyStatus.Unverified, Assert.Single(report.Dependencies).Status);
        Assert.Contains(report.Issues, i => i.SourceFile == provider && i.ZoneOffset == 0x44);
    }

    [Fact]
    public void Validator_SizesDelayedImageReadsPerBlockEvenWhenTheTotalMatches()
    {
        byte[] image = new byte[0x34];
        image[4] = 0x85;
        image[5] = image[0x0D] = image[0x0F] = image[0x11] = image[0x12] = image[0x2B] = 1;
        Write(image, 8, 0x1AAE4);
        Write(image, 0x2C, uint.MaxValue);
        Write(image, 0x30, uint.MaxValue);
        byte[] data = Build((CoD5AssetTypePS3.image, [.. image, .. "test"u8, 0, .. new byte[128]]));
        Write(data, 0x10, 128);
        Assert.Empty(WaWPs3Validator.VerifyStructure(data).Issues);

        Write(data, 0x10, 0);
        Write(data, 0x14, 128);
        var broken = WaWPs3Validator.VerifyStructure(data);
        Assert.Equal(128, broken.StreamedImages!.Block2);
        Assert.All(broken.Issues, i => Assert.Equal("stream-block-allocation", i.Code));
        Assert.Contains(broken.Issues, i => i.Severity == WaWValidationSeverity.Error && i.ZoneOffset == 0x10);
    }

    [Theory]
    [InlineData(0xE0000001u)]
    [InlineData(0x20000001u)]
    [InlineData(0x800000FFu)]
    public void Validator_RejectsOutOfBoundsBlockPointers(uint pointer)
    {
        using var dir = new TempDir();
        byte[] entry = new byte[8];
        Write(entry, 0, pointer);
        Write(entry, 4, uint.MaxValue);
        byte[] zone = Build((CoD5AssetTypePS3.localize, [.. entry, .. "key"u8, 0]));
        var report = WaWPs3Validator.Validate(dir.Write("broken.zone", zone));
        Assert.Equal(WaWValidationStatus.Failed, report.Status);
        Assert.Contains(report.Issues, issue => issue.Code == "pointer-outside-block" && issue.Pointer == pointer);
    }

    [Fact]
    public void Validator_ReportsReadCursorOnTruncatedAsset()
    {
        var zone = Build((CoD5AssetTypePS3.fx, Named(0x24, "effect")));
        Array.Resize(ref zone, 0x3C + 3);
        Write(zone, 0, (uint)zone.Length - 0x24);
        var result = WaWPs3Validator.VerifyStructure(zone);
        Assert.Contains(result.Issues, i => i.Code == "asset-read" && i.ZoneOffset == 0x3C &&
            i.Severity == WaWValidationSeverity.Error && i.Message.Contains("0x3 remaining"));
    }

    private static WaWAssetDependencies Read(params (CoD5AssetTypePS3 Type, byte[] Body)[] assets)
    {
        byte[] payload = Build(assets);
        var zone = WaWStringReferences.Create(payload, false, [], collectAssetRanges: true, collectNamedAssets: true);
        return WaWAssetDependencies.Read(zone);
    }

    private static byte[] Build(params (CoD5AssetTypePS3 Type, byte[] Body)[] assets)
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
        var zone = WaWStringReferences.Create(payload, false, [], collectAssetRanges: true);
        Assert.Equal(assets.Length, zone.VerifiedAssetCount);
        Write(payload, 0, (uint)(payload.Length - 0x24));
        Write(payload, 0x18, (uint)zone.VerifiedEndBlockOffset);
        return payload;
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
