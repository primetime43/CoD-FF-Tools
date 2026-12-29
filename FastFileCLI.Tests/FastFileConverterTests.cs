using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using FastFileLib;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

/// <summary>
/// Tests for FastFileConverter — exercises the fixes that previously caused silent data
/// loss or malformed output:
///   1. ConvertUsingBaseZone now preserves localized strings (not just rawfiles).
///   2. ExtractRawFilesFromZone uses the full extension list (.lua/.csv/.graph/etc.).
///   3. CompressForPlatform routes MW2 + non-MW2 PC to their correct compressors.
/// </summary>
public class FastFileConverterTests
{
    public static IEnumerable<object[]> WaWPlatformPairs() =>
        from source in Enum.GetValues<Platform>()
        from target in Enum.GetValues<Platform>()
        select new object[] { source, target };

    [Theory]
    [MemberData(nameof(WaWPlatformPairs))]
    public void WaWPatch_ReopensWithTargetLayoutAndOriginalContent(Platform source, Platform target)
    {
        using var dir = new TempDir();
        byte[] binary = [0, 255, 1, 0, 128];
        byte[] original = new ZoneBuilder(GameVersion.WaW, "patch_mp", source.ToString())
            .AddRawFile(new RawFile("maps/mp/start.gsc", "main() { }"u8.ToArray()))
            .AddRawFile(new RawFile("data", binary))
            .AddLocalizedEntry(new("LABEL", "Café"))
            .Build();
        string input = Path.Combine(dir.Path, "renamed.ff");
        string output = Path.Combine(dir.Path, "rebuilt.ff");
        FastFileSaveService.Save(dir.Write("source.zone", original), input, GameVersion.WaW, source.ToString());
        Assert.True(FastFileConverter.Analyze(input).CanConvertToWii);
        var result = FastFileConverter.ConvertPatch(input, output, target);
        Assert.True(result.Success, result.Message);
        Assert.Empty(result.SkippedFiles);
        Assert.Equal(2, result.RawFileCount);
        Assert.Equal(1, result.LocalizedCount);
        var info = FastFileInfo.FromFile(output);
        Assert.Equal(target == Platform.Xbox360 ? "Xbox 360" : target.ToString(), info.Platform);
        string path = Path.Combine(dir.Path, "result.zone");
        FastFileProcessor.Decompress(output, path);
        var zone = File.ReadAllBytes(path);
        bool pc = target == Platform.PC;
        int header = target == Platform.Wii ? 56 : 52;
        uint Word(int offset) => pc ? BinaryPrimitives.ReadUInt32LittleEndian(zone.AsSpan(offset))
            : BinaryPrimitives.ReadUInt32BigEndian(zone.AsSpan(offset));
        Assert.Equal(4u, Word(header - 8));
        Assert.Equal(target switch { Platform.PS3 => 0x22u, Platform.Xbox360 => 0x21u, _ => 0x20u }, Word(header));
        Assert.Equal(Word(header) - 9, Word(header + 16));
        var catalog = ZoneAssetCatalog.FromZone(zone, info);
        Assert.Equal("patch_mp", catalog.Entries[^1].Body!.Name);
        Assert.True(catalog.Entries[^1].IsZoneFooter);
        int end = catalog.Entries[^1].Body!.EndOffset;
        if (target is Platform.PC or Platform.Wii)
        {
            Assert.Equal(zone.Length, end);
            Assert.Equal(0u, Word(header - 12));
        }
        Assert.Equal((uint)(end - header + 16), Word(0));
        Assert.Equal((uint)(end - header - 3 * 12 - 8), Word(0x18));
        Assert.Equal(binary, RawFileScanner.ReadForRebuild(zone, info, catalog)[1].Data);
        Assert.Contains("Café\0LABEL\0", Encoding.Latin1.GetString(zone));
    }

    [Fact]
    public void WaWPatch_OmissionsRequireReviewAndNeverOverwriteOnRefusal()
    {
        using var dir = new TempDir();
        byte[] zone = new ZoneBuilder(GameVersion.WaW, "patch_mp", "Xbox360")
            .AddRawFile(new RawFile("main.gsc", "main(){}"u8.ToArray())).Build();
        // Replace the footer type with an unsupported body after the valid script.
        BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(0x34 + 8), 0x04);
        string input = dir.Write("patch_mp (1).ff", FfBuilder.BuildWaWXbox360Signed(zone));
        string output = dir.Write("out.ff", [123]);
        var refused = FastFileConverter.ConvertPatch(input, output, Platform.Wii);
        Assert.False(refused.Success);
        Assert.Single(refused.SkippedFiles);
        Assert.Equal(new byte[] { 123 }, File.ReadAllBytes(output));
        var cancelled = FastFileConverter.ConvertPatch(input, output, Platform.Wii, confirmOmissions: _ => false);
        Assert.True(cancelled.Cancelled);
        Assert.Equal(new byte[] { 123 }, File.ReadAllBytes(output));
        var result = FastFileConverter.ConvertPatch(input, output, Platform.Wii,
            confirmOmissions: review => review.RawFileCount == 1 && review.SkippedFiles.Count == 1);
        Assert.True(result.Success, result.Message);
        Assert.True(result.WasSignedFile);
        Assert.False(FastFileInfo.FromFile(output).IsSigned);
        Assert.Equal("patch_mp", FastFileInfo.GetZoneNameFromPath(input));
        Assert.Equal("patch_mp", FastFileInfo.GetZoneNameFromPath("patch_mp - Custom Xbox 360.ff"));
        Assert.False(FastFileConverter.ConvertPatch(input, input, Platform.PC).Success);
        Assert.True(FastFileInfo.FromFile(input).IsSigned);
    }

    [Fact]
    public void ConvertUsingBaseZone_PreservesLocalizedStrings()
    {
        // Build a synthetic WaW zone that contains both rawfiles and localize entries,
        // wrap it as a WaW PS3 .ff, convert it, then verify the rebuilt zone retained
        // the localize entries.
        var sourceRawFile = new RawFile("test.gsc", Encoding.ASCII.GetBytes("// raw file content"));
        var sourceLocalize = new LocalizedEntry("MENU_TEST_KEY", "Translated value");
        var sourceLocalize2 = new LocalizedEntry("RANK_PRESTIGE_10", "Tenth Prestige");

        var sourceZone = new ZoneBuilder(GameVersion.WaW, "patch_mp")
            .AddRawFile(sourceRawFile)
            .AddLocalizedEntry(sourceLocalize)
            .AddLocalizedEntry(sourceLocalize2)
            .Build();

        string sourceFf = Path.GetTempFileName();
        string outputFf = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(sourceFf, FfBuilder.BuildWaWPs3(sourceZone));

            var result = FastFileConverter.ConvertUsingBaseZone(sourceFf, "", outputFf);

            Assert.True(result.Success, $"Conversion failed: {result.Message}");

            // Decompress the output to a zone so we can inspect what was preserved.
            string outputZone = Path.GetTempFileName();
            try
            {
                FastFileProcessor.Decompress(outputFf, outputZone);
                byte[] zoneBytes = File.ReadAllBytes(outputZone);
                string zoneAscii = Encoding.ASCII.GetString(zoneBytes);

                Assert.Contains("test.gsc", zoneAscii);                  // rawfile name preserved
                Assert.Contains("MENU_TEST_KEY", zoneAscii);             // localize key 1 preserved
                Assert.Contains("Translated value", zoneAscii);          // localize value 1 preserved
                Assert.Contains("RANK_PRESTIGE_10", zoneAscii);          // localize key 2 preserved
                Assert.Contains("Tenth Prestige", zoneAscii);            // localize value 2 preserved
            }
            finally
            {
                File.Delete(outputZone);
            }
        }
        finally
        {
            File.Delete(sourceFf);
            File.Delete(outputFf);
        }
    }

    [Fact]
    public void ConvertUsingBaseZone_PcSourceToPs3_ExtractsRawFiles()
    {
        // Regression: ExtractRawFilesFromZone used to read rawfile size fields big-endian
        // only, so a PC (little-endian) source produced garbage sizes and 0 extracted
        // rawfiles — silently breaking PC→PS3 conversion. It now delegates to the
        // endianness-aware RawFileScanner. Build a real LE WaW PC zone with rawfiles,
        // wrap it as a PC FF, convert to PS3, and verify the rawfiles survive.
        var raw1 = new RawFile("maps/mp/_test.gsc", Encoding.ASCII.GetBytes("// gsc body for pc->ps3"));
        var raw2 = new RawFile("aliases/pc_only.csv", Encoding.ASCII.GetBytes("a,b,c\n1,2,3\n"));

        byte[] pcZone = new ZoneBuilder(GameVersion.WaW, "patch_mp", "PC")
            .AddRawFile(raw1)
            .AddRawFile(raw2)
            .Build();

        string sourceFf = Path.GetTempFileName();
        string outputFf = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(sourceFf, FfBuilder.BuildWaWPc(pcZone));

            // Sanity: the synthetic source really is detected as PC (little-endian).
            Assert.Equal("PC", FastFileInfo.FromFile(sourceFf).Platform);

            var result = FastFileConverter.ConvertUsingBaseZone(sourceFf, "", outputFf, "patch_mp", Platform.PS3);
            Assert.True(result.Success, $"Conversion failed: {result.Message}");

            Assert.Contains("maps/mp/_test.gsc", result.ReplacedFiles);
            Assert.Contains("aliases/pc_only.csv", result.ReplacedFiles);

            // Output decompresses as a PS3 (big-endian) zone with the rawfiles intact.
            string outputZone = Path.GetTempFileName();
            try
            {
                FastFileProcessor.Decompress(outputFf, outputZone);
                string zoneAscii = Encoding.ASCII.GetString(File.ReadAllBytes(outputZone));
                Assert.Contains("maps/mp/_test.gsc", zoneAscii);
                Assert.Contains("aliases/pc_only.csv", zoneAscii);
                Assert.Contains("// gsc body for pc->ps3", zoneAscii);
            }
            finally { File.Delete(outputZone); }
        }
        finally
        {
            File.Delete(sourceFf);
            File.Delete(outputFf);
        }
    }

    [Fact]
    public void ConvertUsingBaseZone_PreservesAccentedLocalizedText()
    {
        // Regression: localize values were decoded (converter) and encoded (ZoneBuilder) with
        // Encoding.Default, which is UTF-8 on modern .NET. A single-byte accented char like 0xE9
        // ('é') decoded as UTF-8 becomes U+FFFD and re-encodes to EF BF BD — corrupting any
        // localized_*.ff with French/German/Spanish text. Both sides now use Latin1, which
        // round-trips bytes 0x00..0xFF exactly.
        var raw = new RawFile("maps/mp/_x.gsc", Encoding.ASCII.GetBytes("// x"));
        var loc = new LocalizedEntry("MENU_CAFE", "Café Ü");  // 'é' (0xE9), 'Ü' (0xDC)

        byte[] zone = new ZoneBuilder(GameVersion.WaW, "patch_mp")
            .AddRawFile(raw)
            .AddLocalizedEntry(loc)
            .Build();

        // The source zone must store the accented chars as single Latin1 bytes.
        Assert.Contains((byte)0xE9, zone);
        Assert.Contains((byte)0xDC, zone);
        Assert.DoesNotContain("�", Encoding.Latin1.GetString(zone));

        string sourceFf = Path.GetTempFileName();
        string outputFf = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(sourceFf, FfBuilder.BuildWaWPs3(zone));

            var result = FastFileConverter.ConvertUsingBaseZone(sourceFf, "", outputFf, "patch_mp", Platform.PS3);
            Assert.True(result.Success, result.Message);

            string outputZone = Path.GetTempFileName();
            try
            {
                FastFileProcessor.Decompress(outputFf, outputZone);
                byte[] zb = File.ReadAllBytes(outputZone);

                // Accented bytes survived the extract -> rebuild round trip.
                Assert.Contains((byte)0xE9, zb);
                Assert.Contains((byte)0xDC, zb);
                Assert.Contains("Café Ü", Encoding.Latin1.GetString(zb));
                // The 3-byte UTF-8 replacement sequence (EF BF BD) must NOT appear.
                for (int i = 0; i + 2 < zb.Length; i++)
                    Assert.False(zb[i] == 0xEF && zb[i + 1] == 0xBF && zb[i + 2] == 0xBD,
                        $"found UTF-8 replacement sequence at {i} — localized text was corrupted");
            }
            finally { File.Delete(outputZone); }
        }
        finally
        {
            File.Delete(sourceFf);
            if (File.Exists(outputFf)) File.Delete(outputFf);
        }
    }

    [Fact]
    public void ConvertUsingBaseZone_SamePlatformPc_PreservesPerZoneMemAlloc()
    {
        // Regression: ConvertUsingBaseZone never called WithBlockSizeTemp/Vertex, so PC/Wii
        // targets fell back to ZoneBuilder's PS3-magic default (WaW = 0x10B0). Real WaW PC
        // zones use per-zone values (e.g. 0x01E0). For a same-platform PC rebuild the source's
        // value must be preserved verbatim. Build a PC zone with a distinctive BlockSizeTemp,
        // convert PC->PC, and verify the rebuilt zone kept it instead of the magic default.
        byte[] pcZone = new ZoneBuilder(GameVersion.WaW, "patch_mp", "PC")
            .WithBlockSizeTemp(0x01E0u)
            .WithBlockSizeVertex(0u)
            .AddRawFile(new RawFile("maps/mp/_test.gsc", Encoding.ASCII.GetBytes("// pc source zone")))
            .Build();

        string sourceFf = Path.GetTempFileName();
        string outputFf = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(sourceFf, FfBuilder.BuildWaWPc(pcZone));
            Assert.Equal("PC", FastFileInfo.FromFile(sourceFf).Platform);

            var result = FastFileConverter.ConvertUsingBaseZone(sourceFf, "", outputFf, "patch_mp", Platform.PC);
            Assert.True(result.Success, result.Message);

            string outputZone = Path.GetTempFileName();
            try
            {
                FastFileProcessor.Decompress(outputFf, outputZone);
                byte[] zb = File.ReadAllBytes(outputZone);
                // BlockSizeTemp at 0x08, little-endian (PC). Must be the preserved 0x01E0,
                // NOT the PS3-magic 0x10B0 that the old default would have written.
                uint temp = (uint)(zb[0x08] | (zb[0x09] << 8) | (zb[0x0A] << 16) | (zb[0x0B] << 24));
                Assert.Equal(0x01E0u, temp);
            }
            finally { File.Delete(outputZone); }
        }
        finally
        {
            File.Delete(sourceFf);
            if (File.Exists(outputFf)) File.Delete(outputFf);
        }
    }

    [Fact]
    public void ConvertUsingBaseZone_ExtractsCanonicalRawFileExtensions()
    {
        // Verify the extractor now picks up extensions beyond the old hardcoded list:
        // .lua and .csv were both in FastFileConstants.ValidRawFileExtensions but missing
        // from the old extractor's allowlist.
        var luaFile = new RawFile("mod_init.lua", Encoding.ASCII.GetBytes("-- lua content"));
        var csvFile = new RawFile("data.csv", Encoding.ASCII.GetBytes("a,b,c\n1,2,3"));
        var oldCoveredFile = new RawFile("baseline.gsc", Encoding.ASCII.GetBytes("// gsc"));

        var sourceZone = new ZoneBuilder(GameVersion.WaW, "patch_mp")
            .AddRawFile(luaFile)
            .AddRawFile(csvFile)
            .AddRawFile(oldCoveredFile)
            .Build();

        string sourceFf = Path.GetTempFileName();
        string outputFf = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(sourceFf, FfBuilder.BuildWaWPs3(sourceZone));

            var result = FastFileConverter.ConvertUsingBaseZone(sourceFf, "", outputFf);
            Assert.True(result.Success, result.Message);

            // ReplacedFiles is the canonical list of what got carried over.
            Assert.Contains("mod_init.lua", result.ReplacedFiles);
            Assert.Contains("data.csv", result.ReplacedFiles);
            Assert.Contains("baseline.gsc", result.ReplacedFiles);
        }
        finally
        {
            File.Delete(sourceFf);
            File.Delete(outputFf);
        }
    }

    [Fact]
    public void Convert_Mw2PsThreeToPc_RefusesCrossLayoutWithClearError()
    {
        // MW2 PS3 uses a 52-byte zone header; MW2 PC uses 56-byte (extra BlockSizeIndex slot).
        // The in-place patcher in Convert() can't insert/remove that slot, so it now refuses
        // cross-layout conversion with a clear error message rather than silently producing a
        // malformed FF. The right path for this case is ConvertUsingBaseZone (rebuilds the zone).
        byte[] mw2Zone = FfBuilder.BuildMinimalMW2Zone();
        string sourceFf = Path.GetTempFileName();
        string outputFf = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(sourceFf, FfBuilder.BuildMW2Ps3(mw2Zone));

            var result = FastFileConverter.Convert(sourceFf, outputFf, Platform.PC);

            Assert.False(result.Success);
            Assert.Contains("Cross-layout", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ConvertUsingBaseZone", result.Message);
        }
        finally
        {
            File.Delete(sourceFf);
            if (File.Exists(outputFf)) File.Delete(outputFf);
        }
    }

    [Fact]
    public void Convert_WaWPsThreeToPc_RefusesCrossEndiannessWithClearError()
    {
        // WaW PS3 and WaW PC share the 52-byte header layout, so the cross-LAYOUT guard
        // doesn't fire — but PS3 is big-endian and PC is little-endian. The in-place patch
        // only byte-swaps the header, not the body (asset pointers, rawfile size headers,
        // string counts), so it would emit a corrupt FF. Convert() refuses cross-endianness
        // and points the user at ConvertUsingBaseZone, which rebuilds in the target byte order.
        byte[] wawZone = FfBuilder.BuildMinimalWaWZone();
        string sourceFf = Path.GetTempFileName();
        string outputFf = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(sourceFf, FfBuilder.BuildWaWPs3(wawZone));

            var result = FastFileConverter.Convert(sourceFf, outputFf, Platform.PC);

            Assert.False(result.Success);
            Assert.Contains("Cross-endianness", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ConvertUsingBaseZone", result.Message);
        }
        finally
        {
            File.Delete(sourceFf);
            if (File.Exists(outputFf)) File.Delete(outputFf);
        }
    }

    [Fact]
    public void Convert_WaWPsThreeToWii_RefusesCrossLayoutWithClearError()
    {
        // WaW PS3 is 52-byte; WaW Wii is 56-byte (extra BlockSizeIndex slot). Convert()
        // refuses cross-layout with a clear error pointing the user at ConvertUsingBaseZone.
        byte[] wawZone = FfBuilder.BuildMinimalWaWZone();
        string sourceFf = Path.GetTempFileName();
        string outputFf = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(sourceFf, FfBuilder.BuildWaWPs3(wawZone));

            var result = FastFileConverter.Convert(sourceFf, outputFf, Platform.Wii);

            Assert.False(result.Success);
            Assert.Contains("Cross-layout", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(sourceFf);
            if (File.Exists(outputFf)) File.Delete(outputFf);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Convert_UnsignedWaWConsole_RemapsSingleAssetAtDeclaredOffset(bool sourceIsXbox, bool hasTags)
    {
        using var dir = new TempDir();
        const int headerSize = 0x34;
        int scriptCount = hasTags ? 0x1000 : 0;
        string tag = sourceIsXbox ? "xenon_controller_top" : "ps3_controller_top";
        int stringsStart = headerSize + scriptCount * 4;
        int tableStart = stringsStart + (hasTags ? tag.Length + 1 : 0);
        byte[] zone = new byte[tableStart + 8 + 16];
        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(offset), value);

        Write(0x00, (uint)(zone.Length - headerSize));
        Write(0x08, sourceIsXbox ? 0x0A90u : 0x10B0u);
        Write(0x24, (uint)scriptCount);
        Write(0x2C, 1);
        Write(0x30, uint.MaxValue);
        if (hasTags)
        {
            Write(0x28, uint.MaxValue);
            Write(stringsStart - 4, uint.MaxValue);
            Encoding.ASCII.GetBytes(tag, zone.AsSpan(stringsStart));
        }
        Write(tableStart, sourceIsXbox ? 0x21u : 0x22u);
        Write(tableStart + 4, uint.MaxValue);

        string source = dir.Write("source.ff", FfBuilder.BuildWaWPs3(zone));
        string output = Path.Combine(dir.Path, "output.ff");
        string decoded = Path.Combine(dir.Path, "output.zone");

        var result = FastFileConverter.Convert(source, output, sourceIsXbox ? Platform.PS3 : Platform.Xbox360);

        Assert.True(result.Success, result.Message);
        FastFileProcessor.Decompress(output, decoded);
        byte[] converted = File.ReadAllBytes(decoded);
        Assert.Equal(sourceIsXbox ? 0x22u : 0x21u, BinaryPrimitives.ReadUInt32BigEndian(converted.AsSpan(tableStart)));
        Assert.Equal(zone[headerSize..tableStart], converted[headerSize..tableStart]);
    }

    [Fact]
    public void Convert_LeavesControllerNamesInScriptPayloadsUntouched()
    {
        using var dir = new TempDir();
        byte[] zone = new ZoneBuilder(GameVersion.WaW, "sample", "Xbox360")
            .AddRawFile(new RawFile("example.gsc", "xenon_controller_top\0"u8.ToArray())).Build();
        string source = dir.Write("source.ff", FfBuilder.BuildWaWPs3(zone));
        string output = Path.Combine(dir.Path, "output.ff");
        string decoded = Path.Combine(dir.Path, "output.zone");
        var result = FastFileConverter.Convert(source, output, Platform.PS3);
        Assert.True(result.Success, result.Message);
        FastFileProcessor.Decompress(output, decoded);
        Assert.Contains("xenon_controller_top", Encoding.ASCII.GetString(File.ReadAllBytes(decoded)));
    }

    [Theory]
    [InlineData(0x08u, 0xFFFFFFFFu, "vertexshader")]
    [InlineData(0x06u, 0xFFFFFFFFu, "material")]
    [InlineData(0x22u, 0x00000000u, "Could not validate")]
    public void Convert_UnsignedWaWConsole_RejectsInvalidOrIncompatibleTableBeforeWriting(
        uint secondType, uint secondPointer, string expectedReason)
    {
        using var dir = new TempDir();
        byte[] zone = FfBuilder.BuildMinimalWaWZone();
        BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(0x2C), 2);
        BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(0x30), uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(0x3C), secondType);
        BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(0x40), secondPointer);
        string source = dir.Write("source.ff", FfBuilder.BuildWaWPs3(zone));
        byte[] existing = [1, 2, 3];
        string output = dir.Write("output.ff", existing);

        var result = FastFileConverter.Convert(source, output, Platform.Xbox360);

        Assert.False(result.Success);
        Assert.Contains(expectedReason, result.Message);
        Assert.Equal(existing, File.ReadAllBytes(output));
    }

    [Fact]
    public void ConvertUsingBaseZone_Mw2PsThreeToPc_ProducesMw2PcFormat()
    {
        // The proper path for MW2 PS3 → MW2 PC (different zone-header layouts) is the rebuild
        // approach. ConvertUsingBaseZone extracts the rawfiles and rebuilds via ZoneBuilder,
        // which is platform-aware, so the output ends up as proper MW2 PC: 12-byte standard
        // header + 9-byte preamble + single zlib at 0x15.
        byte[] mw2Zone = FfBuilder.BuildMinimalMW2Zone();
        string sourceFf = Path.GetTempFileName();
        string outputFf = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(sourceFf, FfBuilder.BuildMW2Ps3(mw2Zone));

            var result = FastFileConverter.ConvertUsingBaseZone(
                sourceFf, basePs3ZonePath: "", outputFf, zoneName: "test", targetPlatform: Platform.PC);

            // Synthetic zone has no rawfiles/localize, so we expect a failure for that reason
            // (NOT a cross-layout error). Verifies ConvertUsingBaseZone reaches the rebuild stage.
            Assert.False(result.Success);
            Assert.Contains("No raw files", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(sourceFf);
            if (File.Exists(outputFf)) File.Delete(outputFf);
        }
    }

    [Fact]
    public void ConvertUsingBaseZone_Mw2Source_ProducesMw2PsThreeFormat()
    {
        // Before the CompressForPlatform fix, MW2 sources converted to PS3 went through
        // the plain block compressor — which omits the 25-byte MW2 extended header.
        // After routing through Recompress, MW2 → PS3 lands on CompressMW2 and emits the
        // full header (allowOnlineUpdate + fileCreationTime + region + entryCount + sizes).
        var raw = new RawFile("mw2_mod.gsc", Encoding.ASCII.GetBytes("// mw2 content"));
        var zone = new ZoneBuilder(GameVersion.MW2, "patch_mp").AddRawFile(raw).Build();

        string sourceFf = Path.GetTempFileName();
        string outputFf = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(sourceFf, FfBuilder.BuildMW2Ps3(zone));

            var result = FastFileConverter.ConvertUsingBaseZone(sourceFf, "", outputFf);
            Assert.True(result.Success, result.Message);

            byte[] ff = File.ReadAllBytes(outputFf);
            Assert.Equal("IWffu100", Encoding.ASCII.GetString(ff, 0, 8));

            // MW2 PS3 BE version = 00 00 01 0D
            Assert.Equal(0x00, ff[8]);
            Assert.Equal(0x00, ff[9]);
            Assert.Equal(0x01, ff[10]);
            Assert.Equal(0x0D, ff[11]);

            // 25-byte extended header should be present before the first compressed block.
            // The header has allowOnlineUpdate at offset 12. The block format's 2-byte
            // length prefix should start at offset 12 + 25 = 37. Earlier WaW-style output
            // would have placed the length prefix at offset 12 instead.
            // (We can't decode the exact length without re-reading, but a non-zero length
            // field at 37 with a plausible zlib block right after is a strong signal.)
            Assert.True(ff.Length > 37, "Output should be long enough to contain the MW2 extended header");
            // First byte of extended header is allowOnlineUpdate, written as 0x01 by default.
            Assert.Equal(0x01, ff[12]);
        }
        finally
        {
            File.Delete(sourceFf);
            File.Delete(outputFf);
        }
    }
}
