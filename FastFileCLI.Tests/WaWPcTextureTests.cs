using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    private static byte[] PcImageHeader(uint format, int width = 4, int height = 4)
    {
        var image = NativeImage(true, 0, 0, width, height);
        Word(image, 0x26 + 8, format, true);
        return image;
    }

    private static byte[] Iwi(byte format, byte[] payload)
    {
        byte[] result = [.. new byte[28], .. payload];
        "IWi\x06"u8.CopyTo(result);
        result[4] = format;
        result[5] = 2;
        Word(result, 6, 0x00040004, true);
        result[10] = 1;
        Word(result, 12, (uint)result.Length, true);
        return result;
    }

    private static string Archive(string directory, params (string Name, byte[] Data)[] images)
    {
        string path = Path.Combine(directory, "sample.iwd");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, data) in images)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(data);
        }
        return path;
    }

    [Fact]
    public void PcArchiveFeedsMeshAndMaterialExportsWithoutChangingTheZone()
    {
        var model = PcTriangleModel();
        Word(model, 36, Inline);
        const int first = 0xE8 + 64;
        Word(model, first + 16, 0xAABBCCDD, true);
        BinaryPrimitives.WriteHalfLittleEndian(model.AsSpan(first + 20), (Half)0.75f);
        BinaryPrimitives.WriteHalfLittleEndian(model.AsSpan(first + 22), (Half)0.25f);
        Word(model, first + 24, 0x7F7FFE3F);
        Word(model, first + 28, 0xFE7F7F3F);
        var material = new byte[0x70 + 2 + 16];
        Word(material, 0, Inline);
        material[0x5B] = 1;
        Word(material, 0x64, Inline);
        material[0x70] = (byte)'m';
        Word(material, 0x72, 0xA0AB1041, true);
        material[0x79] = 2;
        Word(material, 0x7E, Inline);
        var (zone, _) = BuildPair([.. model, 255, 255, 255, 255, .. material, .. PcImageHeader(0x31545844)],
            (uint)CoD5AssetTypePC.xmodel, GameVersion.WaW, true, false, false);
        byte[] original = [.. zone];
        var asset = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.PC));
        var image = Assert.Single(asset.Images!);
        var surface = Assert.Single(asset.Model!.Surfaces);
        Assert.True(surface.TryReadVertex(zone, 0, out var vertex));
        Assert.Equal(0xAABBCCDD, vertex.Color);
        Assert.Equal(Vector3.UnitZ, vertex.Normal);
        Assert.Equal(Vector3.UnitX, vertex.Tangent);
        Assert.Equal(new Vector2(.25f, .75f), vertex.UV);
        Assert.False(image.HasPixels);
        Assert.True(image.CanLoadExternal);

        // The first block in the file is the smallest mip. Red is the base color.
        byte[] iwi = Iwi(11, [31, 0, 0, 0, 0, 0, 0, 0, 224, 7, 0, 0, 0, 0, 0, 0, 0, 248, 0, 0, 0, 0, 0, 0]);
        iwi[5] = 0;
        Word(iwi, 16, 44, true);
        Word(iwi, 20, 36, true);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Archive(folder.FullName, ("other/x.iwi", []), ("Images/X.iwi", iwi));
            var set = WaWPcTextureSet.Load([path], [image]);
            File.Delete(path);
            Assert.Empty(set.Issues);
            Assert.Equal(1, set.Apply([image]));
            Assert.True(image.HasPixels);
            Assert.False(image.CanReplace(zone));
            Assert.Equal(-1, image.GetMipOffset(0));
            Assert.Equal(0, image.PayloadSize);
            Assert.Equal(3, image.Mips.Count);
            Assert.Null(image.DecodeMip(zone, 3));
            Assert.Null(image.DecodeMip(zone, 0, 1));
            Assert.Equal(0xFF00FF00, unchecked((uint)image.DecodeMip(zone, 1)!.Pixels.Span[0]));
            Assert.Equal(0xFF0000FF, unchecked((uint)image.DecodeMip(zone, 2)!.Pixels.Span[0]));
            var mesh = new WaWModelMesh(asset.Model, zone, 0, 1);
            Assert.Equal(vertex.UV, mesh.TextureCoordinates![0]);
            Assert.Equal(1, mesh.TexturedSurfaces);
            using var glb = new MemoryStream();
            int calls = 0;
            byte[] Encode(WaWModelTexture pixels)
            {
                calls++;
                Assert.Equal(0xFFFF0000, unchecked((uint)pixels.Pixels.Span[0]));
                return [1, 2, 3];
            }
            mesh.WriteGlb(glb, "box", Encode);
            using var archive = new MemoryStream();
            var result = WaWMaterialExporter.Write(archive, zone, [asset.MaterialDetails!.Single().Offset],
                Encode, Platform.PC, set);
            Assert.Equal(1, result.Pngs);
            Assert.Equal(2, calls);
            WaWPcTextureSet.Clear([image]);
            Assert.False(image.HasPixels);
            Assert.Null(image.DecodeMip(zone, 0));
            Assert.Equal(original, zone);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(12, 0x33545844u)]
    [InlineData(13, 0x35545844u)]
    public void PcLooseImageChecksAlphaAndRejectsDuplicates(byte format, uint d3d)
    {
        var (zone, _) = BuildPair(PcImageHeader(d3d), (uint)CoD5AssetTypePC.image, GameVersion.WaW, true, false, false);
        var image = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.PC)).Image!;
        byte[] file = Iwi(format, [0xAA, 0, 0, 0, 0, 0, 0, 0, 0, 248, 0, 0, 0, 0, 0, 0]);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(folder.FullName, "x.iwi");
            File.WriteAllBytes(path, file);
            var set = WaWPcTextureSet.Load([path], [image]);
            Assert.Equal(1, set.Apply([image]));
            Assert.Equal(0xAAFF0000, unchecked((uint)image.DecodeBaseMip(zone)!.Pixels.Span[0]));
            var duplicate = Archive(folder.FullName, ("images/x.iwi", file));
            var ambiguous = WaWPcTextureSet.Load([path, duplicate], [image]);
            Assert.Equal(0, ambiguous.Count);
            Assert.Single(ambiguous.Issues);
            Assert.Equal("x.iwi", image.ExternalSource);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(1, 21u, 4, 0x44332211u)]
    [InlineData(3, 51u, 2, 0x22111111u)]
    [InlineData(4, 50u, 1, 0xFF111111u)]
    public void PcUncompressedIwiRetainsChannels(byte format, uint d3d, int stride, uint expected)
    {
        var (zone, _) = BuildPair(PcImageHeader(d3d), (uint)CoD5AssetTypePC.image, GameVersion.WaW, true, false, false);
        var image = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.PC)).Image!;
        byte[] payload = new byte[16 * stride];
        Word(payload, 0, 0x44332211, true);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Archive(folder.FullName, ("images/x.iwi", Iwi(format, payload)));
            var set = WaWPcTextureSet.Load([path], [image]);
            Assert.Equal(1, set.Apply([image]));
            Assert.Equal(expected, unchecked((uint)image.DecodeMip(zone, 0)!.Pixels.Span[0]));
            Assert.Single(image.Mips);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(3, 8)] // Different IWI version.
    [InlineData(4, 13)] // Wrong format.
    [InlineData(5, 0)] // Missing lower levels.
    [InlineData(5, 6)] // Cubemap.
    [InlineData(6, 2)] // Wrong width, same block size.
    [InlineData(10, 0)] // Invalid depth.
    [InlineData(12, 28)] // Invalid picmip size.
    public void PcRejectsIncompatibleIwi(int field, byte value)
    {
        var (zone, _) = BuildPair(PcImageHeader(0x31545844), (uint)CoD5AssetTypePC.image, GameVersion.WaW, true, false, false);
        var image = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.PC)).Image!;
        var bytes = Iwi(11, new byte[8]);
        bytes[field] = value;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = Archive(folder.FullName, ("images/../x.iwi", Iwi(11, new byte[8])), ("images/x.iwi", bytes));
            var set = WaWPcTextureSet.Load([path], [image]);
            Assert.Single(set.Issues);
            Assert.Equal(0, set.Apply([image]));
            Assert.Null(image.DecodeMip(zone, 0));
        }
        finally { folder.Delete(true); }
    }
}
