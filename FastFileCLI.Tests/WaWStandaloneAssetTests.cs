using System.Buffers.Binary;
using FastFileLib;
using Xunit;
using Asset = FastFileLib.GameDefinitions.CoD5AssetTypePS3;

namespace FastFileCLI.Tests;

public class WaWStandaloneAssetTests
{
    private const uint Inline = uint.MaxValue;

    [Fact]
    public void PassResolvesBothStagesFromPoolSlots()
    {
        byte[] vertex = [.. Words(Inline, Inline, 3), .. "vs\0"u8, 1, 2, 3];
        byte[] pixel = [.. Words(Inline, Inline, 2, 18, 19), .. "ps\0"u8, 4, 5];
        byte[] set = [.. Words(Inline, 0, Inline), .. new byte[0xD4 - 12], .. "set\0"u8,
            .. Words(Inline, 1, 0, 0x80000005, 0x8000000D, 0, 0, 0), .. "pass\0"u8];
        // 24 pool + 10 name bytes, aligned to 36, then 8 + 24 + 5.
        var zone = Zone(73, (Asset.vertexshader, vertex), (Asset.pixelshader, pixel), (Asset.techset, set));
        var result = WaWPs3Validator.VerifyStructure(zone, out var refs);
        Assert.Empty(result.Issues);
        Assert.Equal(2, result.VerifiedAssetAliases);
        Assert.Equal(zone.Length, refs!.VerifiedEndOffset);
        var pass = Assert.Single(refs.TechSets[2].Techniques[0].Passes);
        var lookup = WaWTechniqueReferences.Create(refs.TechSets.Values, refs);
        var vs = lookup.ResolveShader(WaWShaderStage.Vertex, pass.VertexShaderPointer, null);
        var ps = lookup.ResolveShader(WaWShaderStage.Pixel, pass.PixelShaderPointer, null);
        Assert.Equal(refs.AssetRanges[0].Shader!.Program, vs);
        Assert.Equal(refs.AssetRanges[1].Shader!.Program, ps);
        Assert.Equal(19u, ps?.PixelWord10);
        Assert.Equal(1, zone[vs!.Value.ProgramOffset!.Value]);
        Assert.Equal(4, zone[ps!.Value.ProgramOffset!.Value]);
        Assert.Null(lookup.ResolveShader(WaWShaderStage.Vertex, pass.PixelShaderPointer, null));
        Write(zone, pass.FileOffset + 4, pass.PixelShaderPointer);
        Assert.Contains(WaWPs3Validator.VerifyStructure(zone).Issues, i => i.Code == "asset-alias");
    }

    [Fact]
    public void ModelPiecesLoadInBlockFourAndResolveEarlierPieceModels()
    {
        byte[] pieces = [.. Words(Inline, 2, Inline), .. "kit\0"u8,
            .. Words(Inline, 1, 2, 3, 0x80000021, 4, 5, 6),
            .. Words(Inline), .. new byte[0xD4 - 4], .. "part\0"u8];
        byte[] pack = [.. Words(Inline, 0x304B4150, 9, 2, 2048, 32, Inline), .. "pak\0"u8,
            .. Words(0x11223344, 0, 10, 0x55667788, 10, 35)];
        // 16 pool + 12 header + 4 name + 32 pieces + 5 model name + 4 pack name, then 24 aligned bytes.
        var zone = Zone(100, (Asset.xmodelpieces, pieces), (Asset.packindex, pack));
        var result = WaWPs3Validator.VerifyStructure(zone, out var refs);
        Assert.Empty(result.Issues);
        Assert.Equal(1, result.VerifiedNestedAliases);
        var first = refs!.AssetRanges[0];
        Assert.Equal("kit", first.Name);
        Assert.Equal(69, first.BlockEndOffset);
        Assert.Equal(first.StartOffset + pieces.Length, refs.AssetRanges[1].StartOffset);
        var rows = first.ModelPieces!.Pieces;
        Assert.Equal(2, rows.Count);
        Assert.Equal(6u, rows[1].Word0C);
        Assert.NotNull(rows[0].Model);
        Assert.Same(rows[0].Model, rows[1].Model);
        var index = refs.AssetRanges[1].PackIndex!;
        Assert.Equal(2048u, index.Alignment);
        Assert.Equal(new WaWPackEntry(0x55667788, 10, 35), index.Entries[1]);
        Assert.Equal(zone.Length, refs.VerifiedEndOffset);
    }

    [Fact]
    public void LoadedSoundSuppliesAnAliasAndPreservesTheBufferAndTable()
    {
        byte[] sound = [.. Words(Inline, 3, 0, 0, 0, 0, 0, 2, Inline, Inline),
            .. "clip\0"u8, 8, 9, 10, .. Words(11, 12)];
        var alias = new byte[0xB8];
        Write(alias, 0x14, Inline);
        byte[] list = [.. Words(Inline, Inline, 1), .. "sfx\0"u8, .. alias, .. Words(0x01000000, 0x80000005, 0, 0, 0)];
        var zone = Zone(240, (Asset.loaded_sound, sound), (Asset.sound, list));
        Write(zone, 0x20, 3);
        var result = WaWPs3Validator.VerifyStructure(zone, out var refs);
        Assert.Empty(result.Issues);
        Assert.Equal(1, result.VerifiedAssetAliases);
        Assert.Equal(3, result.Blocks[6].RequiredBytes);
        var loaded = refs!.AssetRanges[0].LoadedSound!;
        Assert.Equal(2u, loaded.TableCount);
        Assert.Equal(loaded.EmbeddedOffset + 3, loaded.TableOffset);
        var file = Assert.Single(refs.AssetRanges[1].Sound!.Aliases).File!;
        Assert.Equal("clip", file.Name);
        Assert.Equal(loaded.EmbeddedOffset, file.EmbeddedOffset);
        Assert.Equal(3u, file.EmbeddedBytes);
    }

    [Theory]
    [InlineData(Asset.ui_map)]
    [InlineData(Asset.aitype)]
    [InlineData(Asset.mptype)]
    [InlineData(Asset.character)]
    [InlineData(Asset.xmodelalias)]
    public void NoLoaderReportsThePoolRecordAndStops(Asset type)
    {
        var zone = Zone(16, (type, []), (Asset.packindex, new byte[28]));
        var report = WaWPs3Validator.VerifyStructure(zone);
        var issue = Assert.Single(report.Issues);
        Assert.Equal("asset-no-loader", issue.Code);
        Assert.Equal(0x34, issue.ZoneOffset);
        Assert.Contains(type.ToString(), issue.Message);
        Assert.Equal(0, report.VerifiedAssets);
    }

    [Theory]
    [InlineData(Asset.xmodelpieces)]
    [InlineData(Asset.packindex)]
    [InlineData(Asset.vertexshader)]
    [InlineData(Asset.pixelshader)]
    [InlineData(Asset.loaded_sound)]
    public void TruncatedChildDataDoesNotPublishARecord(Asset type)
    {
        byte[] body = type switch
        {
            Asset.xmodelpieces => Words(0, Inline, Inline),
            Asset.packindex => Words(0, 0, 0, Inline, 0, 0, Inline),
            Asset.loaded_sound => Words(0, Inline, 0, 0, 0, 0, 0, 0, 0, Inline),
            Asset.pixelshader => Words(0, Inline, Inline, 0, 0),
            _ => Words(0, Inline, Inline)
        };
        var report = WaWPs3Validator.VerifyStructure(Zone(64, (type, body)), out var refs);
        Assert.Empty(refs!.AssetRanges);
        Assert.Equal(0x3C, refs.VerifiedEndOffset);
        Assert.NotEmpty(report.Issues);
    }

    private static byte[] Zone(uint block4, params (Asset Type, byte[] Data)[] assets)
    {
        byte[] zone = [.. new byte[0x34], .. assets.SelectMany(a => Words((uint)a.Type, Inline)),
            .. assets.SelectMany(a => a.Data)];
        Write(zone, 0, (uint)zone.Length - 0x24);
        Write(zone, 8, 0x1000);
        Write(zone, 0x18, block4);
        Write(zone, 0x2C, (uint)assets.Length);
        Write(zone, 0x30, Inline);
        return zone;
    }

    private static byte[] Words(params uint[] values)
    {
        var bytes = new byte[4 * values.Length];
        for (int i = 0; i < values.Length; i++) Write(bytes, i * 4, values[i]);
        return bytes;
    }

    private static void Write(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
