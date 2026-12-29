using System.IO.Compression;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

/// <summary>Set WAW_PC_SAMPLES to include local World at War PC files in round-trip checks.</summary>
public class PcWaWRoundTripTests
{
    private static string? SampleDir => Environment.GetEnvironmentVariable("WAW_PC_SAMPLES");

    public static IEnumerable<object[]> Samples()
    {
        // Emit a sentinel row when samples are absent so xUnit doesn't fail the Theory
        // with "no data found". The test body handles the sentinel by skipping the assert.
        string? directory = SampleDir;
        if (string.IsNullOrWhiteSpace(directory))
        {
            yield return new object[] { "(no samples available)", "" };
            yield break;
        }
        bool anyEmitted = false;
        foreach (var name in new[]
        {
            "default.ff",
            "mp_makin_day_load.ff",
            "patch.ff",
            "patch_mp (1).ff",
            "credits.ff",
            "intro_pac.ff",
            "outro.ff",
        })
        {
            string path = Path.Combine(directory, name);
            if (File.Exists(path))
            {
                anyEmitted = true;
                yield return new object[] { name, path };
            }
        }
        if (!anyEmitted)
            throw new InvalidOperationException("WAW_PC_SAMPLES contains none of the expected FastFiles.");
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void PcWaW_RoundTrip_PreservesZoneBytes(string sampleName, string samplePath)
    {
        if (string.IsNullOrEmpty(samplePath))
            return; // No samples on this machine; treat as skipped.

        Assert.Equal(sampleName, Path.GetFileName(samplePath));

        // 1. Decompress original
        byte[] originalFf = File.ReadAllBytes(samplePath);
        byte[] originalZone = DecompressPcFf(originalFf);

        // 2. Verify the header looks like what we expect
        Assert.Equal((byte)'I', originalFf[0]);
        Assert.Equal((byte)'W', originalFf[1]);
        Assert.Equal(0x83, originalFf[8]);   // version LE byte 0
        Assert.Equal(0x01, originalFf[9]);   // version LE byte 1
        Assert.Equal(0x78, originalFf[12]);  // zlib CMF byte

        // 3. Recompile via our PC compile path
        var compiler = new Compiler(GameVersion.WaW, "PC");
        byte[] recompressedFf = compiler.Compile(originalZone);

        // 4. Verify our output also has the PC header layout
        Assert.Equal((byte)'I', recompressedFf[0]);
        Assert.Equal(0x83, recompressedFf[8]);
        Assert.Equal(0x01, recompressedFf[9]);
        Assert.Equal(0x78, recompressedFf[12]);  // zlib starts at byte 12

        // 5. Decompress our re-emitted FF
        byte[] roundTrippedZone = DecompressPcFf(recompressedFf);

        // 6. Zones must match byte-for-byte
        Assert.Equal(originalZone.Length, roundTrippedZone.Length);
        Assert.Equal(originalZone, roundTrippedZone);
    }

    [Fact]
    public void LocalizedMapModelsResolveSharedVertexAndSkinBuffers()
    {
        if (string.IsNullOrWhiteSpace(SampleDir)) return;
        string input = Path.Combine(SampleDir, "localized_mp_castle.ff");
        if (!File.Exists(input)) return;
        byte[] zone = DecompressPcFf(File.ReadAllBytes(input));
        var assets = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.PC);
        var models = assets.Where(asset => asset.Model != null).Select(asset => asset.Model!).ToArray();
        Assert.Equal(70, models.Length);
        int surfaces = 0;
        foreach (var model in models)
        foreach (var surface in model.Surfaces)
        {
            Assert.True(surface.TryReadMesh(zone, out var vertices, out _));
            Assert.True(surface.TryReadSkin(zone, model.BoneCount, out var skin));
            Assert.Equal(vertices.Length, skin.Length);
            Assert.Equal(surface.PositionOffset + 16, surface.SecondaryVertexOffset);
            surfaces++;
        }
        Assert.Equal(940, surfaces);
    }

    [Theory]
    [InlineData("nazi_zombie_factory_patch.ff", 50, 1)]
    [InlineData("nazi_zombie_asylum_patch.ff", 19, 0)]
    [InlineData("patch.ff", 23, 3)]
    [InlineData("credits.ff", 13, 0)]
    [InlineData("intro_pac.ff", 1, 0)]
    [InlineData("outro.ff", 1, 0)]
    public void MixedZoneResizeRestoresEveryByte(string name, int expectedFiles, int expectedTables)
    {
        if (string.IsNullOrWhiteSpace(SampleDir)) return;
        string input = Path.Combine(SampleDir, name);
        if (!File.Exists(input)) return;
        using var dir = new TempDir();
        string zone = Path.Combine(dir.Path, "working.zone");
        string output = Path.Combine(dir.Path, "copy.ff");
        byte[] original = DecompressPcFf(File.ReadAllBytes(input));

        byte[] Resize(byte[] source, int direction)
        {
            var catalog = ZoneAssetCatalog.FromZone(source, GameVersion.WaW, false, true, false);
            Assert.Equal(expectedTables, catalog.ResolvedTables.Count);
            Assert.DoesNotContain(catalog.ResolvedTables.Values.SelectMany(t => t.Cells), c => c.IsUnresolved);
            var files = RawFileScanner.ReadVerified(source, catalog, GameVersion.WaW, true, includeFooter: false);
            Assert.Equal(expectedFiles, files.Count);
            var sizes = new Dictionary<int, int>();
            foreach (var file in files)
            {
                Assert.True(catalog.CanResizeRawFile(file.HeaderOffset));
                sizes.Add(file.HeaderOffset, file.DataSize + direction * (1 + sizes.Count % 17));
            }
            WaWFixedLayoutSave.Save(source, Platform.PC, zone, output, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], original: input, rawAllocations: sizes);
            return DecompressPcFf(File.ReadAllBytes(output));
        }

        var expanded = Resize(original, 1);
        Assert.True(expanded.Length > original.Length);
        Assert.Equal(original, Resize(expanded, -1));
    }

    [Fact]
    public void PcWaW_CompilerEmitsCorrectVersionBytes()
    {
        // Even without sample files, we can verify the compiler emits the right
        // PC version layout. Use a 1-byte zone to keep the output small.
        var compiler = new Compiler(GameVersion.WaW, "PC");
        byte[] ff = compiler.Compile(new byte[] { 0x00 });

        Assert.True(ff.Length >= 12);
        Assert.Equal("IWffu100", System.Text.Encoding.ASCII.GetString(ff, 0, 8));
        Assert.Equal(0x83, ff[8]);    // LE version byte 0
        Assert.Equal(0x01, ff[9]);
        Assert.Equal(0x00, ff[10]);
        Assert.Equal(0x00, ff[11]);
        Assert.Equal(0x78, ff[12]);   // zlib header CMF
    }

    [Fact]
    public void PcWaW_CompilerEmitsNoBlockEndMarker()
    {
        // PC WaW has no 00 01 end marker like the block format does.
        var compiler = new Compiler(GameVersion.WaW, "PC");
        byte[] ff = compiler.Compile(new byte[100]);

        // Last byte should be part of the zlib trailer (Adler-32 checksum), not 0x01.
        // A simple sanity check: the file should decompress cleanly without a trailing
        // 00 01 (which would be invalid trailing bytes for the zlib decompressor).
        byte[] zone = DecompressPcFf(ff);
        Assert.Equal(100, zone.Length);
    }

    /// <summary>
    /// Decompresses a PC-format FF: skip the 12-byte header, treat the rest as a
    /// single zlib stream.
    /// </summary>
    private static byte[] DecompressPcFf(byte[] ff)
    {
        using var input = new MemoryStream(ff, 12, ff.Length - 12);
        using var output = new MemoryStream();
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        zlib.CopyTo(output);
        return output.ToArray();
    }
}
