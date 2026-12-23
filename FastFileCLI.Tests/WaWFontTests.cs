using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWFontTests
{
    [Fact]
    public void ReadsSignedBearingsAndResolvesPackedGlyphs()
    {
        var data = MakeZone();
        var zone = WaWStringReferences.Create(data, false, [], collectAssetRanges: true);
        Assert.Equal(2, zone.VerifiedAssetCount);
        Assert.Equal(data.Length, zone.VerifiedEndOffset);

        var primary = Assert.IsType<WaWFont>(zone.AssetRanges[0].Font);
        var shared = Assert.IsType<WaWFont>(zone.AssetRanges[1].Font);
        Assert.Equal(33, primary.PixelHeight);
        Assert.Equal("atlas", primary.Material.Name);
        var glyph = Assert.Single(primary.Glyphs);
        Assert.Equal('A', (char)glyph.Code);
        Assert.Equal(-2, glyph.XOffset);
        Assert.Equal(-26, glyph.YOffset);
        Assert.Equal(19, glyph.Advance);
        Assert.Equal(20, glyph.Width);
        Assert.Equal(19, glyph.Height);
        Assert.Equal(0.5f, glyph.S0);
        Assert.True(glyph.HasAtlasBounds);
        Assert.Equal(glyph, Assert.Single(shared.Glyphs));
        Assert.Equal(0x80000021u, shared.GlyphPointer);
        Assert.Equal(0x80100001u, shared.Material.Pointer);
    }

    [Fact]
    public void RejectsTruncatedInlineGlyphData()
    {
        var data = MakeZone();
        const int glyphStart = 0x44 + 0x18 + 7 + 0xD0 + 6;
        var zone = WaWStringReferences.Create(data[..(glyphStart + 0x17)], false, [], collectAssetRanges: true);
        Assert.Empty(zone.AssetRanges);
        Assert.Equal(0x44, zone.VerifiedEndOffset);
    }

    private static byte[] MakeZone()
    {
        var prefix = new byte[0x44];
        Write(prefix, 0x18, 0x4000);
        Write(prefix, 0x2C, 2);
        Write(prefix, 0x30, uint.MaxValue);
        for (int offset = 0x34; offset < prefix.Length; offset += 8)
        {
            Write(prefix, offset, (uint)CoD5AssetTypePS3.font);
            Write(prefix, offset + 4, uint.MaxValue);
        }

        var first = new byte[0x18];
        Write(first, 0, uint.MaxValue);
        Write(first, 4, 33);
        Write(first, 8, 1);
        Write(first, 0x0C, uint.MaxValue);
        Write(first, 0x14, uint.MaxValue);
        var atlas = new byte[0xD0];
        Write(atlas, 0, uint.MaxValue);

        var glyph = new byte[0x18];
        BinaryPrimitives.WriteUInt16BigEndian(glyph, 'A');
        glyph[2] = unchecked((byte)-2);
        glyph[3] = unchecked((byte)-26);
        glyph[4] = 19;
        glyph[5] = 20;
        glyph[6] = 19;
        Write(glyph, 8, BitConverter.SingleToUInt32Bits(0.5f));
        Write(glyph, 0x10, BitConverter.SingleToUInt32Bits(0.75f));
        Write(glyph, 0x14, BitConverter.SingleToUInt32Bits(0.75f));

        var second = (byte[])first.Clone();
        Write(second, 0x0C, 0x80100001);
        // 16 pool bytes, seven font-name bytes, six material-name bytes, then four-byte alignment.
        Write(second, 0x14, 0x80000021);
        return [.. prefix, .. first, .. "font_a\0"u8, .. atlas, .. "atlas\0"u8, .. glyph, .. second, .. "font_b\0"u8];
    }

    private static void Write(byte[] bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
}
