using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWSoundDriverGlobalsTests
{
    private const int Start = 0x34 + 16;

    [Fact]
    public void ReadsAllFiveFixedTablesAndContinuesAfterTheInlineName()
    {
        byte[] zone = Build();
        var result = WaWPs3Validator.VerifyStructure(zone, out var refs);
        Assert.Empty(result.Issues);
        var range = refs!.AssetRanges[0];
        Assert.Equal("singleton", range.Name);
        Assert.Equal(AssetParseLevel.Full, result.Catalog.Entries[0].Level);
        Assert.False(result.Catalog.Entries[0].Editable);
        Assert.Equal(Start + 0x5C04 + 10, range.EndOffset);
        Assert.Equal(range.EndOffset, refs.AssetRanges[1].StartOffset);
        Assert.Equal("KEY", refs.AssetRanges[1].Name);

        var settings = Assert.IsType<WaWSoundDriverGlobals>(range.SoundDriverGlobals);
        Assert.Equal(64, settings.ReverbPatches.Count);
        Assert.Equal("room", settings.ReverbPatches[0].Name);
        Assert.Equal(-1000f, settings.ReverbPatches[0].Room);
        Assert.Equal(5000f, settings.ReverbPatches[^1].HFReference);
        Assert.Equal(64, settings.Buses.Count);
        Assert.Equal(new string('a', 32), settings.Buses[0].Name);
        Assert.Equal(70, settings.Buses[0].MaxVoices);
        Assert.Equal(32, settings.Curves.Count);
        Assert.Equal(0.5f, Assert.Single(settings.Curves[0].Points).Y);
        Assert.Equal(32, settings.SpeakerMaps.Count);
        var route = settings.SpeakerMaps[0].Maps[3];
        Assert.Equal(2, route.Inputs);
        Assert.Equal(6, route.Outputs);
        Assert.Equal(0.25f, route.Gains[11]);
        Assert.Equal(16, settings.MasterEffects.Count);
        Assert.Equal("", settings.MasterEffects[^1].Name);
        Assert.Equal(-2f, settings.MasterEffects[^1].HighPassDb);
        Assert.Null(refs.AssetRanges[1].SoundDriverGlobals);
    }

    [Theory]
    [InlineData(0x2424, 9)]
    [InlineData(0x2424, -1)]
    [InlineData(0x30A4, 3)] // 3 inputs × 6 outputs would exceed the 16 stored gains.
    [InlineData(0x30A4, -1)]
    public void RejectsCountsThatExceedTheFixedArrays(int offset, int count)
    {
        byte[] zone = Build();
        Word(zone, Start + offset, unchecked((uint)count));
        var result = WaWPs3Validator.VerifyStructure(zone, out var refs);
        Assert.Empty(refs!.AssetRanges);
        Assert.Equal(0, result.VerifiedAssets);
        Assert.Contains(result.Issues, issue => issue.Code == "asset-read" && issue.ZoneOffset == Start + offset);
    }

    [Fact]
    public void TruncatedHeaderDoesNotPublishSettings()
    {
        var zone = Build()[..(Start + 0x5C03)];
        var refs = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
        Assert.Empty(refs.AssetRanges);
    }

    private static byte[] Build()
    {
        byte[] zone = [.. new byte[Start + 0x5C04], .. "singleton\0"u8,
            255, 255, 255, 255, 255, 255, 255, 255, .. "test\0KEY\0"u8];
        Word(zone, 0, (uint)zone.Length - 0x24);
        Word(zone, 8, 0x5C14); // XAssetList followed by the temporary driver header.
        Word(zone, 0x18, 16 + 10 + 9);
        Word(zone, 0x2C, 2);
        Word(zone, 0x30, uint.MaxValue);
        Word(zone, 0x34, (uint)CoD5AssetTypePS3.snddriverglobals);
        Word(zone, 0x38, uint.MaxValue);
        Word(zone, 0x3C, (uint)CoD5AssetTypePS3.localize);
        Word(zone, 0x40, uint.MaxValue);
        Word(zone, Start, uint.MaxValue);
        "room"u8.CopyTo(zone.AsSpan(Start + 4));
        Word(zone, Start + 0x24, 0xC47A0000);
        Word(zone, Start + 0x1400, 0x459C4000);
        zone.AsSpan(Start + 0x1404, 32).Fill((byte)'a');
        Word(zone, Start + 0x1428, 70);
        Word(zone, Start + 0x2424, 1);
        Word(zone, Start + 0x242C, 0x3F000000);
        Word(zone, Start + 0x30A4, 1);
        Word(zone, Start + 0x30A8, 6);
        const int route = Start + 0x30A4 + 3 * 0x48;
        Word(zone, route, 2);
        Word(zone, route + 4, 6);
        Word(zone, route + 8 + 11 * 4, 0x3E800000);
        Word(zone, Start + 0x5C00, 0xC0000000);
        return zone;
    }

    private static void Word(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
