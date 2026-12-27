using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWImageTests
{
    private const int Header = 0x3C;
    private const int Pixels = Header + 0x34 + 4;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CubemapReadsEveryFaceAndBlockSizedTail(bool streamed)
    {
        // 16x16 DXT1. Five mips occupy 184 bytes, followed by 72 bytes of face padding.
        var zone = ImageZone(0x86, 16, 16, 5, 256, cube: true, streamed: streamed);
        int[] offsets = [0, 128, 160, 168, 176];
        var image = Read(zone);
        Assert.Equal(256, image.FaceStride);
        Assert.Equal(6, image.FaceCount);
        Assert.Equal(5, image.Mips.Count);
        Assert.Equal(streamed ? Pixels : zone.Length, image.EndOffset);
        Assert.Null(image.DecodeBaseMip(zone));
        for (int face = 0; face < 6; face++)
        {
            for (int level = 0; level < offsets.Length; level++)
            {
                int offset = Pixels + face * 256 + offsets[level];
                int red = 1 + face * 5 + level;
                BinaryPrimitives.WriteUInt16LittleEndian(zone.AsSpan(offset), (ushort)(red << 11));
                Assert.Equal(offset, image.GetMipOffset(level, face));
                var texture = Assert.IsType<WaWModelTexture>(image.DecodeMip(zone, level, face));
                Assert.Equal(16 >> level, texture.Width);
                Assert.Equal(texture.Width, texture.Height);
                Assert.Equal(0xFF000000u | (uint)(red * 255 / 31 << 16), (uint)texture.Pixels.Span[0]);
            }
        }
        Assert.Null(image.DecodeMip(zone, 0, -1));
        Assert.Null(image.DecodeMip(zone, 0, 6));
        Assert.Null(image.DecodeMip(zone, -1));
        Assert.Null(image.DecodeMip(zone, 5));
        Assert.Null(image.DecodeMip(zone.AsSpan(0, Pixels + 5 * 256 + 183), 4, 5));
        if (streamed)
        {
            var incomplete = Read(zone[..^1]);
            Assert.Equal(-1, incomplete.GetMipOffset(1, 2));
            Assert.Null(incomplete.DecodeMip(zone, 1, 2));
        }
        else
            Assert.Empty(WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true).AssetRanges);
    }

    [Fact]
    public void BilinearSamplingWrapsDiffuseEdgesAndClampsLightmaps()
    {
        var mip = new WaWModelTexture.Mip(2, 2, [0x00FF0000, 0x0000FF00, 0x000000FF, -1]);
        Assert.Equal(0x00FF0000, mip.SampleBilinear(new Vector2(0.25f)));
        Assert.Equal(0x40808080, mip.SampleBilinear(new Vector2(0.5f)));
        Assert.Equal(0x00808000, mip.SampleBilinear(new Vector2(0, 0.25f)));
        Assert.Equal(0x0000FF00, mip.SampleBilinear(new Vector2(-0.25f, 0.25f)));
        Assert.Equal(0x00FF0000, mip.SampleBilinear(Vector2.Zero, clamp: true));
        Assert.Equal(-1, mip.SampleBilinear(Vector2.One, clamp: true));
        Assert.Equal(-1, new WaWModelTexture.Mip(1, 1, [-1]).SampleBilinear(Vector2.Zero));
    }

    [Fact]
    public void RectangularSwizzleAndRenderingUseStoredMips()
    {
        var zone = ImageZone(0x81, 8, 4, 4, 128);
        var image = Read(zone);
        Assert.Equal(new long[] { 0, 32, 40, 42 }, image.Mips.Select(m => m.Offset));
        // Mip 1 is 4x2. Swizzled byte 4 maps to (2,0), byte 2 maps to (0,1).
        zone[Pixels + 32 + 4] = 127;
        zone[Pixels + 32 + 2] = 255;
        zone[Pixels + 42] = 64;
        var mip = Assert.IsType<WaWModelTexture>(image.DecodeMip(zone, 1));
        Assert.Equal(0xFF7F7F7Fu, (uint)mip.Pixels.Span[2]);
        Assert.Equal(0xFFFFFFFFu, (uint)mip.Pixels.Span[4]);
        var texture = Assert.IsType<WaWModelTexture>(image.DecodeBaseMip(zone));
        // The GPU uploads the same decoded levels, including the original non-square chain.
        Assert.Equal(4, texture.MipLevels.Length);
        Assert.Equal((4, 2), (texture.MipLevels[1].Width, texture.MipLevels[1].Height));
        Assert.Equal(mip.Pixels.ToArray(), texture.MipLevels[1].Pixels.ToArray());
        Assert.Equal(0xFF404040u, (uint)texture.MipLevels[3].Pixels.Span[0]);
        Assert.Equal(0xFF404040u, (uint)texture.ForFootprint(Vector2.UnitX, Vector2.Zero).Sample(Vector2.Zero));
        Assert.Null(image.DecodeMip(zone, 1, 1));
    }

    [Fact]
    public void LinearMipUsesReducedWidthAndRejectsUnverifiedPitch()
    {
        var zone = ImageZone(0x81, 8, 4, 2, 128);
        zone[Header + 4] |= 0x20;
        zone[Header + 0x17] = 8;
        zone[Pixels + 32 + 4] = 127;
        var mip = Assert.IsType<WaWModelTexture>(Read(zone).DecodeMip(zone, 1));
        Assert.Equal(0xFF7F7F7Fu, (uint)mip.Pixels.Span[4]);
        zone[Header + 0x17] = 16;
        Assert.Null(Read(zone).DecodeMip(zone, 1));
    }

    [Fact]
    public void UnknownRemapCannotSupplyImageOffsets()
    {
        var zone = ImageZone(0x81, 4, 4, 1, 128);
        zone[Header + 0x0B] = 0;
        Assert.Empty(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
    }

    [Theory]
    [InlineData(0x81, 1, 0xFF808080u)]
    [InlineData(0x8B, 2, 0x80404040u)]
    [InlineData(0x85, 4, 0x80402010u)]
    [InlineData(0x9E, 4, 0xFF402010u)]
    [InlineData(0x86, 8, 0xFFFF0000u)]
    [InlineData(0x87, 16, 0x88FF0000u)]
    [InlineData(0x88, 16, 0x80FF0000u)]
    public void DecodesOnePixelTailInEachFormat(int format, int size, uint expected)
    {
        var zone = ImageZone(format, 2, 2, 2, 128);
        bool dxt = format is 0x86 or 0x87 or 0x88;
        int tail = Pixels + (dxt ? size : 4 * size);
        if (dxt)
        {
            zone[tail] = format == 0x87 ? (byte)8 : (byte)128;
            BinaryPrimitives.WriteUInt16LittleEndian(zone.AsSpan(tail + size - 8), 0xF800);
        }
        else
            new byte[] { 128, 64, 32, 16 }.CopyTo(zone, tail);
        var image = Read(zone);
        Assert.Equal(size, image.Mips[1].Size);
        var mip = Assert.IsType<WaWModelTexture>(image.DecodeMip(zone, 1));
        Assert.Equal(expected, (uint)Assert.Single(mip.Pixels.ToArray()));
    }

    [Theory]
    [InlineData(0x81, 0xFF808080u, 0xFF808080u)]
    [InlineData(0x8B, 0x81404040u, 0x81404040u)]
    [InlineData(0x85, 0x80602010u, 0x80602010u)]
    [InlineData(0x9E, 0x80602010u, 0xFF602010u)]
    [InlineData(0x86, 0xFFFF0000u, 0xFFFF0000u)]
    [InlineData(0x87, 0x80FF0000u, 0x88FF0000u)]
    [InlineData(0x88, 0x80FF0000u, 0x80FF0000u)]
    public void ReplacementRebuildsEveryLevelWithoutChangingLayout(int format, uint color, uint expected)
    {
        var zone = ImageZone(format, 4, 4, 3, 128);
        zone.AsSpan(Pixels).Fill(0xCA);
        var image = Read(zone);
        byte[] before = zone.ToArray();
        var edit = new WaWImageReplacement(zone, image, 0, 4, 4, Enumerable.Repeat((int)color, 16).ToArray());
        Assert.Equal(before, zone);
        Assert.Equal(expected, (uint)edit.Preview.Pixels.Span[0]);
        edit.Apply(zone);
        Assert.Equal(before[..Pixels], zone[..Pixels]);
        Assert.Equal(before[(Pixels + edit.Size)..], zone[(Pixels + edit.Size)..]);
        if (format == 0x9E) Assert.Equal(0xCA, zone[Pixels]);
        for (int i = 0; i < 3; i++)
            Assert.All(image.DecodeMip(zone, i)!.Pixels.ToArray(), p => Assert.Equal(expected, (uint)p));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectedCubemapFaceSurvivesVerifiedSave(bool streamed)
    {
        using var dir = new TempDir();
        var zone = ImageZone(0x86, 16, 16, 5, 256, cube: true, streamed: streamed);
        zone.AsSpan(Pixels).Fill(0x75);
        var original = zone.ToArray();
        var plan = new WaWPs3SavePlan(dir.Write("before.zone", zone),
            WaWPs3Validator.VerifyStructure(zone).Catalog, new Dictionary<int, byte[]>());
        var edit = new WaWImageReplacement(zone, Read(zone), 3, 16, 16,
            Enumerable.Repeat(unchecked((int)0xFF00FF00), 256).ToArray());
        edit.Apply(zone);
        Assert.Equal(Pixels + 3 * 256, edit.Offset);
        Assert.Equal(184, edit.Size);
        Assert.Equal(original[..edit.Offset], zone[..edit.Offset]);
        Assert.Equal(original[(edit.Offset + edit.Size)..], zone[(edit.Offset + edit.Size)..]);
        if (streamed)
        {
            Assert.Throws<InvalidDataException>(() => plan.ExpectBytes(edit.Offset + 1, zone.AsSpan(edit.Offset, edit.Size)));
            Assert.Throws<InvalidDataException>(() => plan.ExpectBytes(edit.Offset, zone.AsSpan(edit.Offset, 256)));
        }
        plan.ExpectBytes(edit.Offset, zone.AsSpan(edit.Offset, edit.Size));
        string output = Path.Combine(dir.Path, "after.ff");
        WaWPs3VerifiedSave.Save(zone, Path.Combine(dir.Path, "after.zone"), output, plan);
        var (saved, _) = WaWEffectEditor.ReadCompanion(output);
        Assert.Equal(zone, saved);
        Assert.Equal(0xFF00FF00u, (uint)Read(saved).DecodeMip(saved, 4, 3)!.Pixels.Span[0]);
    }

    [Fact]
    public void EncodesSwizzleAndAveragesOddEdges()
    {
        var zone = ImageZone(0x81, 8, 4, 4, 128);
        var pixels = Enumerable.Range(0, 32).Select(i => i * 0x010101).ToArray();
        new WaWImageReplacement(zone, Read(zone), 0, 8, 4, pixels).Apply(zone);
        Assert.Equal(2, zone[Pixels + 4]);
        Assert.Equal(8, zone[Pixels + 2]);
        Assert.Equal(5, zone[Pixels + 32]);
        zone = ImageZone(0x81, 3, 1, 2, 128);
        zone[Header + 4] |= 0x20;
        zone[Header + 0x17] = 3;
        new WaWImageReplacement(zone, Read(zone), 0, 3, 1, [0, 0, 0xFFFFFF]).Apply(zone);
        Assert.Equal(85, zone[Pixels + 3]);
    }

    [Fact]
    public void Dxt1PreservesCutoutAndOpaqueSelectors()
    {
        var zone = ImageZone(0x86, 2, 2, 2, 128);
        var edit = new WaWImageReplacement(zone, Read(zone), 0, 2, 2,
            [0x7FFFFFFF, unchecked((int)0x80FF0000), unchecked((int)0xFF00FF00), 0]);
        edit.Apply(zone);
        Assert.Equal(new uint[] { 0, 0xFFFF0000, 0xFF00FF00, 0 },
            Read(zone).DecodeMip(zone, 0)!.Pixels.ToArray().Select(p => (uint)p));
        Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(zone.AsSpan(Pixels)) <=
            BinaryPrimitives.ReadUInt16LittleEndian(zone.AsSpan(Pixels + 2)));
    }

    [Theory]
    [InlineData(0x87)]
    [InlineData(0x88)]
    public void DxtAlphaSelectorsFollowTexelOrder(int format)
    {
        var zone = ImageZone(format, 4, 4, 1, 128);
        var pixels = Enumerable.Range(0, 16).Select(i => (17 * i << 24) | 0xFFFFFF).ToArray();
        new WaWImageReplacement(zone, Read(zone), 0, 4, 4, pixels).Apply(zone);
        var decoded = Read(zone).DecodeMip(zone, 0)!.Pixels.Span;
        for (int i = 0; i < 16; i++)
            Assert.InRange(Math.Abs((decoded[i] >>> 24) - 17 * i), 0, format == 0x87 ? 0 : 18);
    }

    [Fact]
    public void BadInputAndStaleEditsDoNotMutateTheZone()
    {
        var zone = ImageZone(0x85, 2, 2, 2, 128);
        var image = Read(zone);
        int[] pixels = [1, 2, 3, 4];
        Assert.Throws<InvalidDataException>(() => new WaWImageReplacement(zone, image, 0, 4, 1, pixels));
        Assert.Throws<InvalidDataException>(() => new WaWImageReplacement(zone, image, 0, 2, 2, pixels[..3]));
        Assert.Throws<InvalidDataException>(() => new WaWImageReplacement(zone, image, 1, 2, 2, pixels));
        Assert.False(image.CanReplace(zone[..^1]));
        var edit = new WaWImageReplacement(zone, image, 0, 2, 2, pixels);
        zone[Pixels] = 42;
        var changed = zone.ToArray();
        Assert.Throws<InvalidDataException>(() => edit.Apply(zone));
        Assert.Equal(changed, zone);
        zone[Pixels] = 0;
        zone[Header + 4] = 0x9E;
        changed = zone.ToArray();
        Assert.Throws<InvalidDataException>(() => edit.Apply(zone));
        Assert.Equal(changed, zone);
    }

    private static WaWModelImage Read(byte[] zone)
    {
        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        var image = Assert.IsType<WaWModelImage>(range.Image);
        Assert.Same(image, Assert.Single(range.Images!));
        Assert.Equal("tex", image.Name);
        Assert.Equal(Header, image.HeaderOffset);
        return image;
    }

    private static byte[] ImageZone(int format, int width, int height, byte levels, int stride,
        bool cube = false, bool streamed = false)
    {
        int size = stride * (cube ? 6 : 1);
        var zone = new byte[Pixels + size];
        void Word(int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(offset), value);
        Word(0, (uint)zone.Length - 0x24);
        Word(8, 0x10B0);
        Word(0x18, 12);
        Word(streamed ? 0x14 : 0x20, (uint)size);
        Word(0x2C, 1);
        Word(0x30, uint.MaxValue);
        Word(0x34, 0x0A);
        Word(0x38, uint.MaxValue);
        zone[Header + 4] = (byte)format;
        zone[Header + 5] = levels;
        zone[Header + 6] = 2;
        zone[Header + 7] = (byte)(cube ? 1 : 0);
        Word(Header + 8, format switch { 0x81 => 0x01A9FF, 0x8B => 0x01AAFE, _ => 0x01AAE4 });
        Word(Header + 0xC, (uint)(width << 16 | height));
        zone[Header + 0x11] = 1;
        zone[Header + 0x2B] = (byte)(streamed ? 1 : 0);
        Word(Header + 0x2C, uint.MaxValue);
        Word(Header + 0x30, uint.MaxValue);
        "tex\0"u8.CopyTo(zone.AsSpan(Header + 0x34));
        return zone;
    }
}
