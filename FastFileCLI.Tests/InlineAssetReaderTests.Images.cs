using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    private static (byte[] Zone, WaWModelImage Image) ImageZone(bool pc, byte[] body)
    {
        var (zone, table) = BuildPair(body, (uint)CoD5AssetTypePC.image, GameVersion.WaW, pc, !pc, false);
        Word(zone, 0, (uint)(zone.Length - table + 16), pc);
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, pc, !pc);
        Assert.True(catalog.Entries[0].Editable);
        var asset = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, pc ? Platform.PC : Platform.Wii));
        return (zone, asset.Image!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConverterTranscodesMatchingImageIntoTheTargetFormat(bool pc)
    {
        using var dir = new TempDir();
        string Write(bool source)
        {
            bool little = source == pc;
            var (zone, image) = ImageZone(little, little ? NativeImage(true, 21, 4, 1, 1) : NativeImage(false, 6, 64, 1, 1));
            Word(zone, 8, 0x10B0, little);
            Word(zone, 0x18, 28, little);
            if (source) new WaWImageReplacement(zone, image, 0, 1, 1, [-65536]).Apply(zone);
            var name = source ? "mod" : "base";
            var path = Path.Combine(dir.Path, name + ".ff");
            FastFileSaveService.Save(dir.Write(name + ".zone", zone), path, GameVersion.WaW, little ? "PC" : "Wii");
            return path;
        }
        string output = Path.Combine(dir.Path, "copy.ff");
        var target = pc ? Platform.Wii : Platform.PC;
        var result = FastFileConverter.ConvertWithBase(Write(true), Write(false), output, target, review =>
        {
            var row = Assert.Single(review.Changes);
            Assert.Equal("image", row.Type);
            Assert.False(row.Selected);
            return row.Selected = true;
        });
        Assert.True(result.Success, result.Message);
        Assert.Equal(1, result.ImageCount);
        string path = Path.Combine(dir.Path, "copy.zone");
        FastFileProcessor.Decompress(output, path);
        var data = File.ReadAllBytes(path);
        var image = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(data, target)).Image!;
        Assert.Equal(pc ? 6 : 21, image.Format);
        Assert.Equal(-65536, image.DecodeMip(data, 0)!.Pixels.Span[0]);
    }

    [Theory]
    [InlineData(true, 21, 4, "0000FFFF")]
    [InlineData(true, 22, 4, "0000FF55")]
    [InlineData(true, 50, 1, "4D")]
    [InlineData(true, 51, 2, "4DFF")]
    [InlineData(false, 0, 32, "55")]
    [InlineData(false, 1, 32, "4D")]
    [InlineData(false, 3, 32, "FF4D")]
    [InlineData(false, 5, 32, "FC00")]
    [InlineData(false, 6, 64, "FFFF")]
    [InlineData(false, 9, 544, "00")]
    public void ReplacementWritesNativeChannelsAndPreservesPadding(bool pc, byte format, int length, string prefix)
    {
        var body = NativeImage(pc, format, length, 1, 1);
        body.AsSpan(pc ? 0x36 : 0x56, length).Fill(0x55);
        var (zone, image) = ImageZone(pc, body);
        var edit = new WaWImageReplacement(zone, image, 0, 1, 1, [unchecked((int)0xFFFF0000)]);
        byte[] expected = zone.ToArray();
        Convert.FromHexString(prefix).CopyTo(expected, image.FileOffset);
        if (format == 6) expected.AsSpan(image.FileOffset + 32, 2).Clear();
        if (format == 9) Convert.FromHexString("FC00").CopyTo(expected, image.FileOffset + 32);
        edit.Apply(zone);
        Assert.Equal(expected, zone);
        Assert.Equal(edit.Preview.Pixels.Span[0], image.DecodeMip(zone, 0)!.Pixels.Span[0]);
    }

    [Theory]
    [InlineData(0x31545844, 8)]
    [InlineData(0x33545844, 16)]
    [InlineData(0x35545844, 16)]
    public void PcBlockFormatsStoreLittleEndianEndpointsAndCutoutAlpha(int format, int length)
    {
        var body = NativeImage(true, 0, length, 4, 4);
        Word(body, 0x26 + 8, (uint)format, true);
        var (zone, image) = ImageZone(true, body);
        int[] argb = Enumerable.Repeat(unchecked((int)0xFF00FF00), 16).ToArray();
        argb[0] = 0;
        var edit = new WaWImageReplacement(zone, image, 0, 4, 4, argb);
        edit.Apply(zone);
        var colors = image.DecodeMip(zone, 0)!.Pixels.ToArray();
        Assert.Equal(0, colors[0] >>> 24);
        Assert.All(colors[1..], c => Assert.Equal(0xFF00FF00u, (uint)c));
        Assert.Contains("E007", Convert.ToHexString(zone.AsSpan(image.FileOffset + length - 8, 4)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CubemapReplacementPreservesOtherFacesAndVerifiesStagedBytes(bool pc)
    {
        using var dir = new TempDir();
        var platform = pc ? Platform.PC : Platform.Wii;
        int stride = pc ? 340 : 128;
        var body = NativeImage(pc, pc ? (byte)21 : (byte)14, 6 * stride, 8, 8, cube: true);
        if (pc) body[0x26] = 0;
        else body[9] = 1;
        var (source, image) = ImageZone(pc, body);
        int[] pixels = new int[64];
        int[] quadrants = [unchecked((int)0xFFFF0000), unchecked((int)0xFF00FF00), unchecked((int)0xFF0000FF), -1];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = quadrants[i / 32 * 2 + i % 8 / 4];
        pixels[1] = 0;
        var change = new WaWImageReplacement(source, image, 3, 8, 8, pixels);
        var path = dir.Write("map.zone", source);
        void Save(byte[] data, params WaWFixedImageEdit[] edits) => WaWFixedLayoutSave.Save(data, platform, path,
            null, new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [], images: edits);
        var edit = change.FixedEdit();
        Assert.Throws<InvalidDataException>(() => Save(source, edit, edit));
        Assert.Throws<InvalidDataException>(() => change.StagedEdit(source.AsSpan(change.Offset, change.Size).ToArray()));
        Assert.Equal(source, File.ReadAllBytes(path));
        Save(source, edit);
        var saved = File.ReadAllBytes(path);
        int p = image.FileOffset + 3 * stride;
        Assert.Equal(source[..p], saved[..p]);
        Assert.Equal(source[(p + stride)..], saved[(p + stride)..]);
        // CMPR's transparent selector retains the interpolated RGB components.
        if (!pc) pixels[1] = 0x00FF0000;
        Assert.Equal(pixels, image.DecodeMip(saved, 0, 3)!.Pixels.ToArray());
        Assert.Equal(pixels, change.Preview.Pixels.ToArray());
        Assert.NotEqual(0, image.DecodeMip(saved, 3, 3)!.Pixels.Span[0]);
        if (!pc)
        {
            Assert.Equal("F800F800", Convert.ToHexString(saved.AsSpan(p, 4)));
            Assert.Equal(0x30, saved[p + 4]);
        }
        Assert.Throws<InvalidDataException>(() => Save(saved, edit));
        var staged = change.StagedEdit(saved.AsSpan(p, stride).ToArray());
        Save(saved, staged);
        Assert.Equal(saved, File.ReadAllBytes(path));
        var stale = source.ToArray();
        stale[image.HeaderOffset + (pc ? 0x24 : 0x54)] = (byte)'y';
        Assert.Throws<InvalidDataException>(() => change.Apply(stale));
        Assert.Throws<InvalidDataException>(() => Save(stale, edit));
        Assert.Equal(saved, File.ReadAllBytes(path));
    }

    [Fact]
    public void PcInconsistentMipCountAndIncompleteWalkCannotBeApplied()
    {
        var body = NativeImage(true, 21, 4, 1, 1);
        var (zone, image) = ImageZone(true, body);
        var edit = new WaWImageReplacement(zone, image, 0, 1, 1, [-1]);
        var bad = zone.ToArray();
        bad[image.FileOffset - 16] = 3;
        Assert.Throws<InvalidDataException>(() => edit.Apply(bad));
        Assert.False(Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(bad, Platform.PC)).Image!.CanReplace(bad));
        bad = zone[..^1];
        var before = bad.ToArray();
        Assert.Throws<InvalidDataException>(() => edit.Apply(bad));
        Assert.Equal(before, bad);
    }

    [Fact]
    public void WiiC8PaletteReductionPreservesEveryTileAndDescriptor()
    {
        const int size = 32 * 32 + 512;
        var (zone, image) = ImageZone(false, NativeImage(false, 9, size, 32, 32));
        var input = Enumerable.Range(0, 1024)
            .Select(p => unchecked((int)0xFF000000) | (p % 32 * 8 << 16) | (p / 32 * 8 << 8)).ToArray();
        var edit = new WaWImageReplacement(zone, image, 0, 32, 32, input);
        var descriptor = zone[(image.FileOffset + size)..];
        edit.Apply(zone);
        var decoded = image.DecodeMip(zone, 0)!.Pixels.ToArray();
        Assert.Equal(edit.Preview.Pixels.ToArray(), decoded);
        Assert.InRange(decoded.Distinct().Count(), 200, 256);
        for (int i = 0; i < decoded.Length; i++)
        {
            Assert.InRange(Math.Abs((decoded[i] >> 16 & 255) - (input[i] >> 16 & 255)), 0, 24);
            Assert.InRange(Math.Abs((decoded[i] >> 8 & 255) - (input[i] >> 8 & 255)), 0, 24);
        }
        Assert.Equal(descriptor, zone[(image.FileOffset + size)..]);
    }

    [Fact]
    public void WiiIndexedTextureUsesOnePaletteForAllLevelsAndKeepsItsDescriptor()
    {
        const int size = 32 * 3 + 512;
        var body = NativeImage(false, 9, size, 4, 4);
        body[9] = 1;
        var (zone, image) = ImageZone(false, body);
        int red = unchecked((int)0xFFFF0000);
        var input = Enumerable.Range(0, 16).Select(i => i % 2 == 0 ? red : 0).ToArray();
        var change = new WaWImageReplacement(zone, image, 0, 4, 4, input);
        var descriptor = zone[(image.FileOffset + size)..];
        change.Apply(zone);
        Assert.Equal(size, change.Size);
        Assert.Equal(input, image.DecodeMip(zone, 0)!.Pixels.ToArray());
        Assert.Equal(0x91880000u, (uint)image.DecodeMip(zone, 2)!.Pixels.Span[0]);
        Assert.Equal(descriptor, zone[(image.FileOffset + size)..]);
    }
}
