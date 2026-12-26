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
