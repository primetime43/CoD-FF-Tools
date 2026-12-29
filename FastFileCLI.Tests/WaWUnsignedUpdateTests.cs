using System.IO.Compression;
using FastFileLib;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWUnsignedUpdateTests
{
    [Fact]
    public void Update_ReportsXbox360FramingAndDecompressesExactBytes()
    {
        using var dir = new TempDir();
        byte[] zone = BuildZone();
        string ff = dir.Write("update.ff", BuildUpdate(zone));
        string output = Path.Combine(dir.Path, "update.zone");

        var info = FastFileInfo.FromFile(ff);
        Assert.Equal("Xbox 360", info.Platform);
        Assert.True(info.IsWaWXbox360SingleStream);
        var report = CliRunner.Run("report", ff);
        Assert.Equal(0, report.ExitCode);
        Assert.Contains("Single zlib stream (WaW Xbox 360 update)", report.Stdout);
        Assert.Contains("Stream start:  0xC", report.Stdout);
        Assert.Contains("0x21", report.Stdout);
        Assert.Contains("rawfile", report.Stdout);
        Assert.DoesNotContain("block-format end marker", report.Stdout);

        var decompressed = CliRunner.Run("decompress", ff, output);
        Assert.Equal(0, decompressed.ExitCode);
        Assert.Equal(zone, File.ReadAllBytes(output));

        var list = CliRunner.Run("list", ff);
        Assert.Equal(0, list.ExitCode);
        Assert.Contains("playlists.info", list.Stdout);
    }

    [Fact]
    public void Update_RejectsTruncatedZlibTrailer()
    {
        using var dir = new TempDir();
        string ff = dir.Write("truncated.ff", BuildUpdate(BuildZone())[..^1]);
        string output = Path.Combine(dir.Path, "out.zone");

        Assert.True(FastFileInfo.FromFile(ff).IsWaWXbox360SingleStream);
        var error = Assert.Throws<InvalidDataException>(() => FastFileProcessor.Decompress(ff, output));
        Assert.Contains("WaW Xbox 360 update zlib stream", error.Message);
        Assert.Empty(File.ReadAllBytes(output));
    }

    [Fact]
    public void StandardBlock_WithZlibHeaderAsLength_RemainsBlockFramed()
    {
        using var dir = new TempDir();
        byte[] zone = BuildZone()[..(0x789C - 9)];
        byte[] zlib = CompressZlib(zone, CompressionLevel.NoCompression);
        Assert.Equal(0x789C, zlib.Length - 2);
        byte[] ff = [.. Header(), 0x78, 0x9C, .. zlib[2..], 0, 1];
        string source = dir.Write("blocks.ff", ff);
        string output = Path.Combine(dir.Path, "out.zone");

        Assert.False(FastFileInfo.FromFile(source).IsWaWXbox360SingleStream);
        Assert.Equal(1, FastFileProcessor.Decompress(source, output));
        Assert.Equal(zone, File.ReadAllBytes(output));
    }

    [Fact]
    public void Update_CanBeRecompressedUsingOriginalFraming()
    {
        using var dir = new TempDir();
        byte[] zone = BuildZone();
        string input = dir.Write("input.zone", zone);
        string original = dir.Write("update.ff", BuildUpdate(zone));

        var result = CliRunner.Run("compress", input, original, "--game", "waw", "--platform", "xbox360", "--original", original);

        Assert.Equal(0, result.ExitCode);
        Assert.True(FastFileInfo.FromFile(original).IsWaWXbox360SingleStream);
        string output = Path.Combine(dir.Path, "out.zone");
        Assert.Equal(1, FastFileProcessor.Decompress(original, output));
        Assert.Equal(zone, File.ReadAllBytes(output));
    }

    [Fact]
    public void PatchConverter_PreservesSingleStreamOnXboxRebuild()
    {
        using var dir = new TempDir();
        string input = dir.Write("update.ff", BuildUpdate(BuildZone()));
        string output = Path.Combine(dir.Path, "converted.ff");
        var result = FastFileConverter.ConvertPatch(input, output, Platform.Xbox360);
        Assert.True(result.Success, result.Message);
        Assert.True(FastFileInfo.FromFile(output).IsWaWXbox360SingleStream);
    }

    private static byte[] BuildZone() => new ZoneBuilder(GameVersion.WaW, "update", "Xbox360")
        .AddRawFile(new RawFile("playlists.info", "// synthetic update\n"u8.ToArray()))
        .Build();

    private static byte[] BuildUpdate(byte[] zone) => [.. Header(), .. CompressZlib(zone, CompressionLevel.Optimal)];

    private static byte[] Header() => [.. "IWffu100"u8, 0, 0, 1, 0x83];

    private static byte[] CompressZlib(byte[] zone, CompressionLevel level)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, level, leaveOpen: true))
            zlib.Write(zone);
        return output.ToArray();
    }
}
