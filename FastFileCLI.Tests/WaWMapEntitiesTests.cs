using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWMapEntitiesTests
{
    [Fact]
    public void MovedOrigin_UsesAvailableTextSpaceWithoutChangingPayloadSize()
    {
        byte[] text = "{\n\"origin\" \"0 0 0\"\n\"classname\" \"worldspawn\"\n}\n\0"u8.ToArray();

        byte[] edited = WaWMapEntityOriginEditor.Replace(text, new Dictionary<int, string> { [0] = "10 0 0" });

        Assert.Equal(text.Length, edited.Length);
        Assert.Equal("{\n\"origin\" \"10 0 0\"\n\"classname\"\"worldspawn\"\n}\n\0"u8.ToArray(), edited);
        Assert.Throws<InvalidDataException>(() => WaWMapEntityOriginEditor.Replace(text,
            new Dictionary<int, string> { [0] = "123456 123456 123456" }));
        Assert.Throws<InvalidDataException>(() => WaWMapEntityOriginEditor.Replace(text,
            new Dictionary<int, string> { [0] = "NaN 0 0" }));
    }

    [Theory]
    [InlineData(0x80000011u, true)]
    [InlineData(0x80000012u, false)]
    [InlineData(0u, false)]
    public void CollisionMap_UsesOnlyItsOwnInlineBodyOrAnExactAlias(uint pointer, bool resolves)
    {
        byte[] prefix = BuildPrefix(CoD5AssetTypePS3.col_map_mp, CoD5AssetTypePS3.col_map_sp);
        byte[] owner = new byte[0x14C];
        WriteWord(owner, 0xB4, 0xFFFFFFFE);
        byte[] reference = new byte[owner.Length];
        WriteWord(reference, 0xB4, pointer);
        byte[] body = BuildEntityBody();
        byte[] zone = [.. prefix, .. owner, .. body, .. reference];

        var parsed = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);

        Assert.Equal(2, parsed.VerifiedAssetCount);
        Assert.Equal(zone.Length, parsed.VerifiedEndOffset);
        Assert.Equal(16 + 4 + body.Length - 0x0C, parsed.VerifiedEndBlockOffset);
        var entityRange = Assert.IsType<WaWMapEntities>(parsed.AssetRanges[0].CollisionMap?.MapEntities);
        Assert.Equal(prefix.Length + owner.Length, entityRange.HeaderOffset);
        Assert.Equal(entityRange.HeaderOffset + 0x0C + "map\0"u8.Length, entityRange.TextOffset);
        Assert.Equal("{\n\"classname\" \"worldspawn\"\n}\n\0"u8.ToArray(),
            zone.AsSpan(entityRange.TextOffset, entityRange.TextLength).ToArray());
        Assert.Equal(resolves ? entityRange : (WaWMapEntities?)null, parsed.AssetRanges[1].CollisionMap?.MapEntities);
    }

    [Fact]
    public void StandaloneMapEntities_StopsAtDeclaredTextBoundary()
    {
        byte[] prefix = BuildPrefix(CoD5AssetTypePS3.map_ents);
        byte[] body = BuildEntityBody();
        byte[] zone = [.. prefix, .. body, 0xCC];

        var parsed = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);

        var range = Assert.Single(parsed.AssetRanges);
        Assert.Equal("map", range.Name);
        Assert.Equal(zone.Length - 1, range.EndOffset);
        Assert.Equal(range.EndOffset, range.MapEntities!.Value.TextOffset + range.MapEntities.Value.TextLength);
        Assert.Empty(WaWStringReferences.Create(zone[..^2], false, [], collectAssetRanges: true).AssetRanges);
    }

    private static byte[] BuildPrefix(params CoD5AssetTypePS3[] types)
    {
        var prefix = new byte[0x34 + types.Length * 8];
        WriteWord(prefix, 0x18, 0x100);
        WriteWord(prefix, 0x2C, (uint)types.Length);
        WriteWord(prefix, 0x30, uint.MaxValue);
        for (int i = 0; i < types.Length; i++)
        {
            WriteWord(prefix, 0x34 + i * 8, (uint)types[i]);
            WriteWord(prefix, 0x38 + i * 8, uint.MaxValue);
        }
        return prefix;
    }

    private static byte[] BuildEntityBody()
    {
        ReadOnlySpan<byte> text = "{\n\"classname\" \"worldspawn\"\n}\n\0"u8;
        byte[] header = new byte[0x0C];
        WriteWord(header, 0, uint.MaxValue);
        WriteWord(header, 4, uint.MaxValue);
        WriteWord(header, 8, (uint)text.Length);
        return [.. header, .. "map\0"u8, .. text];
    }

    private static void WriteWord(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
