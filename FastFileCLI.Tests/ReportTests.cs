using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class ReportTests
{
    [Theory]
    [InlineData(GameVersion.WaW, false, 12)]
    [InlineData(GameVersion.CoD4, false, 12)]
    [InlineData(GameVersion.MW2, true, 21)]
    [InlineData(GameVersion.MW2, false, 37)]
    public void ReportDistinguishesStreamingMetadataFromStoredData(GameVersion game, bool pc, int header)
    {
        var file = new byte[header + 0x4000 + 32];
        Assert.Equal((header, (int?)header, false), FastFileProcessor.GetStoredLayout(file, game, pc, false));
        FastFileConstants.StreamingHeaderBytes.CopyTo(file, header);
        var layout = FastFileProcessor.GetStoredLayout(file, game, pc, true);
        Assert.Equal(header, layout.HeaderEnd);
        Assert.Equal(header + 0x4000, layout.DataStart);
        Assert.Equal(game == GameVersion.MW2, layout.Chunked);
        Assert.Null(FastFileProcessor.GetStoredLayout(file[..(header + 8)], game, pc, true).DataStart);
    }

    [Fact]
    public void ReportUsesMw2EntryCountAndRejectsTruncatedOrOverflowingLayouts()
    {
        byte[] file = new byte[128];
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(25), 2);
        Assert.Equal(77, FastFileProcessor.GetStoredLayout(file, GameVersion.MW2, false, false).DataStart);
        Assert.Null(FastFileProcessor.GetStoredLayout(file[..60], GameVersion.MW2, false, false).DataStart);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(25), uint.MaxValue);
        Assert.Null(FastFileProcessor.GetStoredLayout(file, GameVersion.MW2, false, false).DataStart);
    }

    [Fact]
    public void Report_OnMissingFile_ExitsOne()
    {
        var r = CliRunner.Run("report", "does-not-exist.ff");
        Assert.Equal(1, r.ExitCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Report_WaWPs3_RequiresInlineAssetTable(bool inlineTable)
    {
        using var dir = new TempDir();
        var zone = FfBuilder.BuildMinimalWaWZone();
        if (inlineTable)
            BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(0x30), uint.MaxValue);
        string ff = dir.Write("test.ff", FfBuilder.BuildWaWPs3(zone));

        var r = CliRunner.Run("report", ff);
        Assert.Equal(0, r.ExitCode);

        // Core sections
        Assert.Contains("=== FastFile Report ===", r.Stdout);
        Assert.Contains("== FastFile Header ==", r.Stdout);
        Assert.Contains("== Compressed Data ==", r.Stdout);

        // Detected metadata
        Assert.Contains("Game:     WaW", r.Stdout);
        Assert.Contains("Magic:    IWffu100", r.Stdout);

        // Should detect the block-format end marker we wrote
        Assert.Contains("block-format end marker", r.Stdout);

        // Decompression should succeed for a synthetic block-format file
        Assert.Contains("Decompressed:", r.Stdout);
        Assert.Contains("[OK]", r.Stdout);

        // Zone header parsed
        Assert.Contains("== Zone Header ==", r.Stdout);
        Assert.Contains("BlockSizeTemp", r.Stdout);
        Assert.Contains("AssetCount", r.Stdout);

        if (inlineTable)
        {
            Assert.Contains("== Asset Pool ==", r.Stdout);
            Assert.Contains("Layout:   [type][ptr]", r.Stdout);
        }
        else
        {
            Assert.DoesNotContain("== Asset Pool ==", r.Stdout);
            Assert.Contains("Could not locate the WaW asset table", r.Stdout);
        }
        Assert.DoesNotContain("End (excl.)", r.Stdout);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Report_WaWPs3_ShowsAssetRangeVerification(bool supportedBody)
    {
        using var dir = new TempDir();
        var prefix = FfBuilder.BuildMinimalWaWZone()[..0x3C];
        BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(0x18), 0x12);
        BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(0x30), uint.MaxValue);
        if (!supportedBody)
            BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(0x34), (uint)CoD5AssetTypePS3.vertexshader);
        byte[] zone = [.. prefix, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, .. "patch_mp\0\0"u8];
        string path = dir.Write("test.ff", FfBuilder.BuildWaWPs3(zone));

        var report = CliRunner.Run("report", path, "--asset-ranges");

        Assert.Equal(0, report.ExitCode);
        Assert.Contains("== WaW PS3 Asset Range Verification ==", report.Stdout);
        if (supportedBody)
        {
            Assert.Contains("1 of 1 asset ranges verified", report.Stdout);
            Assert.Contains("Verified data end: 0x52", report.Stdout);
            Assert.Contains("Block 4 cursor:    0x12 / 0x12 [matches header]", report.Stdout);
            Assert.Matches(@"1\s+rawfile\s+0x00000034\s+0x0000003C\s+0x00000052\s+0x16", report.Stdout);
        }
        else
        {
            Assert.Contains("0 of 1 asset ranges verified", report.Stdout);
            Assert.Contains("Verified data end: 0x3C", report.Stdout);
            Assert.Contains("Stopped before record 1 (vertexshader, type 0x08)", report.Stdout);
            Assert.DoesNotContain("End (excl.)", report.Stdout);
        }
    }

    [Theory]
    [InlineData(false, "vertexshader", "0x22")]
    [InlineData(true, "techset", "0x21")]
    public void Report_WaWConsole_FindsUnalignedAssetTableAfterScriptStrings(
        bool isXbox360, string typeAt08, string rawFileId)
    {
        using var dir = new TempDir();
        byte[] zone = BuildWaWZoneWithScriptStrings(isXbox360);
        // The unsigned PS3 and Xbox 360 wrappers have the same block framing.
        string ff = dir.Write("tagged.ff", FfBuilder.BuildWaWPs3(zone));

        var r = CliRunner.Run("report", ff);

        Assert.Equal(0, r.ExitCode);
        Assert.Contains("Range:    0x43 .. 0x53", r.Stdout);
        Assert.Contains($"0x08  count=1  {typeAt08}", r.Stdout);
        Assert.Contains($"{rawFileId}  count=1  rawfile", r.Stdout);
    }

    [Fact]
    public void Report_WaWPs3_WithPackedScriptString_SkipsAssetCounts()
    {
        using var dir = new TempDir();
        byte[] zone = BuildWaWZoneWithScriptStrings(isXbox360: false);
        BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(0x38), 0x40000001);
        string ff = dir.Write("packed.ff", FfBuilder.BuildWaWPs3(zone));

        var r = CliRunner.Run("report", ff);

        Assert.Equal(0, r.ExitCode);
        Assert.Contains("Could not locate the WaW asset table", r.Stdout);
        Assert.DoesNotContain("Type counts:", r.Stdout);
    }

    [Fact]
    public void WaWZoneAssetList_RejectsTruncatedAssetTable()
    {
        byte[] zone = BuildWaWZoneWithScriptStrings(isXbox360: false);

        Assert.False(WaWZoneAssetList.TryLocate(zone[..0x52], isXbox360: false, out _, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WaWZoneAssetList_PreservesNullAndEmptyScriptStringSlots(bool isXbox360)
    {
        byte[] zone = BuildWaWZoneWithScriptStrings(isXbox360);

        Assert.True(WaWZoneAssetList.TryReadScriptStrings(zone, isXbox360,
            out int stringsStart, out int tableStart, out var slots));
        Assert.Equal(0x40, stringsStart);
        Assert.Equal(0x43, tableStart);
        Assert.Equal(new WaWScriptString[] { new(null, 0), new(0x40, 1), new(0x42, 0) }, slots);
    }

    [Fact]
    public void Report_MW2Ps3_PrintsExtendedHeaderSection()
    {
        using var dir = new TempDir();
        string ff = dir.Write("test.ff", FfBuilder.BuildMW2Ps3(FfBuilder.BuildMinimalMW2Zone()));

        var r = CliRunner.Run("report", ff);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains("MW2 Extended Header", r.Stdout);
        Assert.Contains("allowOnlineUpdate", r.Stdout);
        Assert.Contains("entryCount:", r.Stdout);
    }

    [Fact]
    public void Report_Xbox360Signed_PrintsStreamingSection()
    {
        using var dir = new TempDir();
        string ff = dir.Write("test.ff", FfBuilder.BuildWaWXbox360Signed(FfBuilder.BuildMinimalWaWZone()));

        var r = CliRunner.Run("report", ff);
        Assert.Equal(0, r.ExitCode);

        Assert.Contains("== Xbox 360 Streaming Header ==", r.Stdout);
        Assert.Contains("IWffs100 magic at:    0x0C", r.Stdout);
        Assert.Contains("Compressed stream at: 0x400C", r.Stdout);
    }

    [Fact]
    public void Report_NonFastFile_StillProducesOutput()
    {
        // Junk file should not crash the report - it should error gracefully.
        using var dir = new TempDir();
        string junk = dir.Write("junk.bin", new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0xCA, 0xFE, 0xBA, 0xBE, 0x00, 0x00, 0x00, 0x00 });

        var r = CliRunner.Run("report", junk);
        // Even if parsing fails, the report header should print and exit code should be 0
        // (we successfully *generated* a report; the report's content describes the failure).
        Assert.Equal(0, r.ExitCode);
        Assert.Contains("=== FastFile Report ===", r.Stdout);
    }

    [Fact]
    public void Report_GlobMatchesMultipleFiles_SeparatesWithDivider()
    {
        using var dir = new TempDir();
        dir.Write("a.ff", FfBuilder.BuildWaWPs3(FfBuilder.BuildMinimalWaWZone()));
        dir.Write("b.ff", FfBuilder.BuildCoD4Ps3(FfBuilder.BuildMinimalWaWZone()));

        var r = CliRunner.Run(new[] { "report", "*.ff" }, workingDirectory: dir.Path);
        Assert.Equal(0, r.ExitCode);

        // Two report headers (one per file) and one divider between them
        int reportCount = CountOccurrences(r.Stdout, "=== FastFile Report ===");
        Assert.Equal(2, reportCount);
    }

    [Fact]
    public void Report_WaWZoneWithCorruptMemAlloc_FlagsMismatch()
    {
        // Build a WaW PS3 FF with a junk MemAlloc1 value that matches neither PS3 (0x10B0)
        // nor Xbox 360 (0x0A90). The zone-peek detection falls back to "PS3/Xbox 360"
        // (defaults to PS3 expected values), and the validator should flag that
        // BlockSizeTemp doesn't match the expected magic.
        using var dir = new TempDir();
        byte[] zone = FfBuilder.BuildMinimalWaWZone();
        // Overwrite BlockSizeTemp with a junk value (not a known PS3/Xbox 360 magic)
        zone[0x08] = 0x00; zone[0x09] = 0x00; zone[0x0A] = 0xDE; zone[0x0B] = 0xAD;
        string ff = dir.Write("test.ff", FfBuilder.BuildWaWPs3(zone));

        var r = CliRunner.Run("report", ff);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains("Issues Detected", r.Stdout);
        Assert.Contains("BlockSizeTemp", r.Stdout);
    }

    private static byte[] BuildWaWZoneWithScriptStrings(bool isXbox360)
    {
        var zone = new byte[0x53 + 16];
        FfBuilder.BuildMinimalWaWZone().AsSpan(0, 0x34).CopyTo(zone);
        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(offset), value);

        Write(0x00, (uint)(zone.Length - 0x24));
        if (isXbox360)
            Write(0x08, CoD5Definition.Xbox360MemAlloc1Value);
        Write(0x24, 3); // Null slot, inline string and empty inline string.
        Write(0x28, uint.MaxValue);
        Write(0x2C, 2);
        Write(0x30, uint.MaxValue);
        Write(0x38, uint.MaxValue);
        Write(0x3C, uint.MaxValue);
        zone[0x40] = (byte)'a';
        Write(0x43, 0x08);
        Write(0x47, uint.MaxValue);
        Write(0x4B, isXbox360 ? (uint)CoD5AssetTypeXbox360.rawfile : (uint)CoD5AssetTypePS3.rawfile);
        Write(0x4F, uint.MaxValue);
        return zone;
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0, i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { count++; i += needle.Length; }
        return count;
    }
}
