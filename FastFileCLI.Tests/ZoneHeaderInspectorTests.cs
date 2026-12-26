using System.Buffers.Binary;
using System.Text.Json;
using FastFileLib;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

public class ZoneHeaderInspectorTests
{
    [Theory]
    [InlineData(GameVersion.MW2, "Xbox 360", 48)]
    [InlineData(GameVersion.MW2, "PS3", 52)]
    [InlineData(GameVersion.CoD4, "Xbox 360", 52)]
    [InlineData(GameVersion.WaW, "PC", 52)]
    [InlineData(GameVersion.WaW, "Wii", 56)]
    [InlineData(GameVersion.MW2, "PC", 56)]
    public void EachWordIsReadOnceInPlatformByteOrder(GameVersion game, string platform, int header)
    {
        byte[] data = new ZoneBuilder(game, "test", platform).Build();
        bool pc = platform == "PC";
        FastFileConstants.WriteUInt32(data, header - 16, 3, pc);
        if (header == 56) FastFileConstants.WriteUInt32(data, 0x24, 0x12345678, pc);
        var report = ZoneHeaderInspector.Build(data, game, platform == "Xbox 360", pc,
            platform == "Wii", false, data.Length);
        var words = report.Fields.Where(f => f.Severity != ZoneFieldSeverity.Section).ToList();
        Assert.Equal(Enumerable.Range(0, header / 4).Select(i => $"0x{i * 4:X2}"), words.Select(w => w.Offset));
        Assert.Equal(data[..header], report.HeaderBytes.ToArray());
        Assert.Equal(new ZoneByteSection("Zone size", 0, 8), report.Sections[0]);
        Assert.Equal(new ZoneByteSection("Memory blocks", 8, header - 16), report.Sections[1]);
        Assert.Equal(new ZoneByteSection("Asset list", header - 16, header), report.Sections[2]);
        Assert.Equal(new ZoneByteSection("Zone data", header, data.Length), report.Sections[3]);
        foreach (var word in words)
        {
            var stored = report.HeaderBytes.Span.Slice(word.ByteOffset, sizeof(uint));
            uint decoded = pc ? BinaryPrimitives.ReadUInt32LittleEndian(stored) : BinaryPrimitives.ReadUInt32BigEndian(stored);
            Assert.Equal($"0x{decoded:X8}", word.Hex);
        }
        data[header - 16] ^= 0xFF;
        Assert.NotEqual(data[header - 16], report.HeaderBytes.Span[header - 16]);
        Assert.Equal("3", words[^4].Value);
        Assert.Equal("ScriptStringCount", words[^4].Name);
        Assert.Equal(header >= 52, words.Any(w => w.Name == "BlockSizeVertex"));
        Assert.Equal(header == 56, words.Any(w => w.Name == "BlockSizeIndex"));
        if (header == 56) Assert.Equal("0x12345678", words[^5].Hex);
        Assert.Equal(ZoneFieldSeverity.Normal, Field(report, 8).Severity);
    }

    [Fact]
    public void WaWUsesPerFileRequirementsAndSeparatesTrailingBytes()
    {
        byte[] zone = BuildZone();
        // Replace the builder's 64 KiB framing padding with exactly 64 trailing bytes.
        int end = 0x24 + (int)BinaryPrimitives.ReadUInt32BigEndian(zone);
        Array.Resize(ref zone, end + 64);
        var check = WaWPs3Validator.VerifyStructure(zone, out var references);
        Assert.Equal(2, references!.VerifiedAssetCount);
        var report = ZoneHeaderInspector.Build(zone, GameVersion.WaW, false, false, false, false,
            zone.Length, parsedAssetCount: 0, structure: check);
        Assert.Equal(ZoneFieldSeverity.Good, report.OverallSeverity);
        Assert.Contains("64 trailing bytes", Field(report, 0).Status);
        Assert.Contains("spare", Field(report, 8).Status);
        Assert.Contains("Runtime", Field(report, 0x0C).DisplayName);
        Assert.Contains("Delayed images", Field(report, 0x14).DisplayName);
        Assert.Equal("Unused", Field(report, 0x20).Status);
        Assert.Contains("2 of 2", Field(report, 0x2C).Status);
        Assert.Equal("Inline", Field(report, 0x30).Value);
        Assert.Equal("0xFFFFFFFF", Field(report, 0x30).Hex);
        Assert.Equal(new ZoneByteSection("Asset table", 52, 68), report.Sections[3]);
        Assert.Equal(new ZoneByteSection("Asset data", 68, end), report.Sections[4]);
        Assert.Equal(new ZoneByteSection("Trailing bytes", end, zone.Length), report.Sections[5]);
    }

    [Fact]
    public void MappedSectionsCoverOnlyLocatedTablesWhenTheAssetWalkIsIncomplete()
    {
        byte[] data = new byte[76];
        Write(data, 0, 40);
        Write(data, 0x24, 2);
        Write(data, 0x28, uint.MaxValue);
        Write(data, 0x2C, 1);
        Write(data, 0x30, uint.MaxValue);
        Write(data, 0x38, uint.MaxValue);
        data[60] = (byte)'a';
        Write(data, 66, uint.MaxValue);
        var sections = Inspect(data).Sections;
        Assert.Equal(new ZoneByteSection("Script string pointers", 52, 60), sections[3]);
        Assert.Equal(new ZoneByteSection("Script strings", 60, 62), sections[4]);
        Assert.Equal(new ZoneByteSection("Asset table", 62, 70), sections[5]);
        Assert.Equal(new ZoneByteSection("Zone data", 70, data.Length), sections[6]);

        Write(data, 0x24, uint.MaxValue);
        Assert.Equal(new ZoneByteSection("Zone data", 52, data.Length), Inspect(data).Sections[^1]);
    }

    [Fact]
    public void PaddingRequiresZeroBytesUpToTheFramingBoundary()
    {
        byte[] data = BuildZone();
        Assert.Contains("zero padding", Field(Inspect(data), 0).Status);
        Assert.Equal("Zero padding", Inspect(data).Sections[^1].Name);
        data[^1] = 1;
        Assert.Contains("trailing bytes", Field(Inspect(data), 0).Status);
    }

    [Fact]
    public void BlockShortageIsReportedEvenWhenTheAssetWalkFinishes()
    {
        var data = BuildZone();
        Write(data, 8, 1);
        var report = Inspect(data);
        Assert.Equal(ZoneFieldSeverity.Critical, report.OverallSeverity);
        Assert.Equal(ZoneFieldSeverity.Critical, Field(report, 8).Severity);
        Assert.Contains("Short by", Field(report, 8).Status);
        Assert.Equal(ZoneFieldSeverity.Good, Field(report, 0x2C).Severity);
    }

    [Fact]
    public void PartialReadsDoNotVerifyTheWholePoolOrMemoryUsage()
    {
        var data = BuildZone();
        Write(data, 0x34, (uint)FastFileLib.GameDefinitions.CoD5AssetTypePS3.ui_map); // No standalone PS3 loader.
        var report = Inspect(data);
        Assert.Equal(ZoneFieldSeverity.Warning, report.OverallSeverity);
        Assert.Contains("0 of 2", Field(report, 0x2C).Status);
        Assert.Equal("Partial read", Field(report, 8).Status);
        Assert.NotEqual(ZoneFieldSeverity.Good, Field(report, 0).Severity);
    }

    [Fact]
    public void EmptyTablesAcceptNullAndPopulatedTablesRequireInlineMarkers()
    {
        var data = new byte[52];
        Write(data, 0, 16);
        Write(data, 8, 16);
        var empty = Inspect(data);
        Assert.Equal(ZoneFieldSeverity.Good, Field(empty, 0x28).Severity);
        Assert.Equal(ZoneFieldSeverity.Good, Field(empty, 0x30).Severity);
        Assert.Equal("Null", Field(empty, 0x30).Value);
        Write(data, 0x2C, uint.MaxValue);
        var invalid = Inspect(data);
        Assert.Equal(ZoneFieldSeverity.Critical, Field(invalid, 0x2C).Severity);
        Assert.Equal(ZoneFieldSeverity.Critical, Field(invalid, 0x30).Severity);
    }

    [Fact]
    public void ZoneSizeExcludesTheXFileHeaderAndTruncationIsAnError()
    {
        byte[] data = BuildZone();
        Write(data, 0, (uint)data.Length);
        Assert.Equal(ZoneFieldSeverity.Critical, Field(Inspect(data), 0).Severity);
        var shortHeader = Inspect(data[..51]);
        Assert.Empty(shortHeader.Fields);
        Assert.Empty(shortHeader.Sections);
        Assert.True(shortHeader.HeaderBytes.IsEmpty);
        Assert.Equal(ZoneFieldSeverity.Critical, shortHeader.OverallSeverity);
    }

    [Fact]
    public void UnsupportedLayoutDoesNotAdvertiseAnAssumedHeaderSize()
    {
        var report = ZoneHeaderInspector.Build(new byte[64], GameVersion.Ghosts, false, false,
            false, true, 64);
        Assert.Empty(report.Fields);
        Assert.True(report.HeaderBytes.IsEmpty);
        Assert.DoesNotContain("52-byte", report.Headline);
        Assert.Equal(ZoneFieldSeverity.Normal, report.OverallSeverity);
    }

    [Fact]
    public void CliRetainsRawKeysAndIncludesReadableFields()
    {
        using var dir = new TempDir();
        var path = dir.Write("test.ff", FfBuilder.BuildWaWPs3(BuildZone()));
        var result = CliRunner.Run("zoneheader", path, "--json");
        Assert.Equal(0, result.ExitCode);
        using var json = JsonDocument.Parse(result.Stdout);
        var field = json.RootElement.GetProperty("fields").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "AssetsPtr");
        Assert.Equal("Asset table", field.GetProperty("label").GetString());
        Assert.Equal("Inline", field.GetProperty("value").GetString());
        Assert.Equal("0xFFFFFFFF", field.GetProperty("hex").GetString());
    }

    private static byte[] BuildZone() => new ZoneBuilder(GameVersion.WaW, "test")
        .WithBlockSizeTemp(64).WithBlockSizeVertex(0)
        .AddRawFile(new RawFile("test.gsc", "main() {}"u8.ToArray())).Build();

    private static ZoneHeaderReport Inspect(byte[] data) =>
        ZoneHeaderInspector.Build(data, GameVersion.WaW, false, false, false, false, data.Length);

    private static ZoneHeaderField Field(ZoneHeaderReport report, int offset) =>
        report.Fields.Single(field => field.Offset == $"0x{offset:X2}");

    private static void Write(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
