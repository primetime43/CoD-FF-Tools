using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PrimaryLightsUseNativeOrderAndPreserveGridAndOtherAssets(bool pc)
    {
        using var dir = new TempDir();
        var platform = pc ? Platform.PC : Platform.Wii;
        var body = new byte[64 + 4 + 72 + 4 + 8 + 12 + 32];
        Word(body, 0, Inline);
        foreach (int field in new[] { 8, 32, 56 })
        {
            Word(body, field, 1, pc);
            Word(body, field + 4, Inline);
        }
        "map\0"u8.CopyTo(body.AsSpan(64));
        const int record = 68;
        body[record] = 2;
        body[record + 3] = 0xFE;
        void Float(int field, float value) => Word(body, record + field, BitConverter.SingleToUInt32Bits(value), pc);
        Float(8, 2);
        Float(20, 1);
        Float(32, -130);
        Float(44, 256);
        Float(48, 0.5f);
        Float(52, 0.75f);
        Float(56, 0.5f);
        Word(body, record + 68, Inline);
        "sun\0"u8.CopyTo(body.AsSpan(140));
        Word(body, 148, 0x89000012, pc);
        Word(body, 152, 0xFFFFFFFD, pc);
        Word(body, 160, Inline);
        body[^1] = 0xAA;
        var (source, pool) = BuildPair(body, (uint)CoD5AssetTypePC.com_map, GameVersion.WaW, pc, !pc, false);
        Word(source, 0, (uint)(source.Length - pool + 16), pc);
        var asset = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(source, platform));
        Assert.Equal(0x89000012u, Assert.Single(asset.CommonWorld!.Water).Color);
        var cell = Assert.Single(asset.CommonWorld.Burnable);
        Assert.Equal(-3, cell.X);
        Assert.Equal(0xAA, cell.Samples.Span[31]);
        var light = Assert.Single(asset.PrimaryLights!);
        Assert.Equal(-2, light.Priority);
        Assert.Equal("sun", light.DefinitionName);
        Assert.Equal(-130, light.Origin.X);
        Assert.Equal(256, light.Radius);
        var update = light with { Color = new(3, 4, 5), Direction = new(0, -3, 0), Origin = new(7, 8, 9),
            Radius = 512, OuterCosine = 0.25f, InnerCosine = 0.875f };
        var change = new WaWFixedLightEdit(pool, light, update);
        var path = dir.Write("map.zone", source);
        void Save(byte[] zone, params WaWFixedLightEdit[] edits) =>
            WaWFixedLayoutSave.Save(zone, platform, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], lights: edits);
        Assert.Throws<InvalidDataException>(() => Save(source, change, change));
        Assert.Throws<InvalidDataException>(() => Save(source, change with { Pool = pool + 8 }));
        Assert.Throws<InvalidDataException>(() => Save(source, change with { Updated = update with { Radius = -1 } }));
        Assert.Throws<InvalidDataException>(() => Save(source, change with { Updated = update with { InnerCosine = 0.1f } }));
        Assert.Throws<InvalidDataException>(() => Save(source, change with { Updated = update with { Priority = 3 } }));
        Assert.Throws<InvalidDataException>(() => Save(source, change with { Updated = update with { ExpandedCosine = 0.9f } }));
        Assert.Equal(source, File.ReadAllBytes(path));

        Save(source, change);
        var saved = File.ReadAllBytes(path);
        var expected = source.ToArray();
        int offset = pool + 16 + record;
        float[] values = [3, 4, 5, 0, -1, 0, 7, 8, 9, 512, 0.25f, 0.875f, 0.25f];
        for (int i = 0; i < values.Length; i++)
            Word(expected, offset + 8 + 4 * i, BitConverter.SingleToUInt32Bits(values[i]), pc);
        Assert.Equal(expected, saved);
        Assert.Throws<InvalidDataException>(() => Save(saved, change));
        Assert.Equal(expected, File.ReadAllBytes(path));
        var current = Assert.Single(Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(saved, platform)).PrimaryLights!);
        Assert.Equal(-Vector3.UnitY, current.Direction);
        Save(saved, new WaWFixedLightEdit(pool, current, light));
        Assert.Equal(source, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PointLightMovesPreserveDirectionAndRejectBeamChanges(bool pc)
    {
        using var dir = new TempDir();
        var platform = pc ? Platform.PC : Platform.Wii;
        var body = new byte[64 + 4 + 72];
        Word(body, 0, Inline);
        Word(body, 8, 1, pc);
        Word(body, 12, Inline);
        "map\0"u8.CopyTo(body.AsSpan(64));
        body[68] = 3;
        Word(body, 68 + 20, BitConverter.SingleToUInt32Bits(-1), pc);
        Word(body, 68 + 44, BitConverter.SingleToUInt32Bits(128), pc);
        var (source, pool) = BuildPair(body, (uint)CoD5AssetTypePC.com_map, GameVersion.WaW, pc, !pc, false);
        Word(source, 0, (uint)(source.Length - pool + 16), pc);
        var light = Assert.Single(Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(source, platform)).PrimaryLights!);
        var path = dir.Write("point.zone", source);
        void Save(WaWPrimaryLight updated) =>
            WaWFixedLayoutSave.Save(source, platform, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], lights: [new(pool, light, updated)]);
        var moved = light with { Origin = new(10, -20, 30), Radius = 224 };
        Assert.Throws<InvalidDataException>(() => Save(moved with { Direction = Vector3.UnitX }));
        Assert.Throws<InvalidDataException>(() => Save(moved with { InnerCosine = 0.5f }));
        Assert.Equal(source, File.ReadAllBytes(path));
        Save(moved);
        var saved = File.ReadAllBytes(path);
        var expected = source.ToArray();
        int origin = pool + 16 + 68 + 32;
        float[] values = [10, -20, 30, 224];
        for (int i = 0; i < values.Length; i++)
            Word(expected, origin + i * 4, BitConverter.SingleToUInt32Bits(values[i]), pc);
        Assert.Equal(expected, saved);
    }

    [Fact]
    public void WiiLightNamesRequireExactStringStartAndMatchingWorldPointers()
    {
        int pool = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, false, true);
        int common = pool + 32;
        int first = common + 64 + 11;
        int definition = first + 2 * 72 + 5;
        int gfx = definition + 16;
        int collision = gfx + 0x3DC + 4;
        var zone = new byte[collision + 0x14C];
        void Put(int offset, uint value) => Word(zone, offset, value);
        Put(pool - 8, 4);
        Put(pool - 4, Inline);
        Put(pool, (uint)CoD5AssetTypePC.com_map);
        Put(pool + 8, (uint)CoD5AssetTypePC.lightdef);
        Put(pool + 16, (uint)CoD5AssetTypePC.gfx_map);
        Put(pool + 24, (uint)CoD5AssetTypePC.col_map_sp);
        foreach (int p in new[] { pool + 4, pool + 12, pool + 20, pool + 28, common, common + 12, first + 68, gfx + 4 })
            Put(p, Inline);
        Put(common + 8, 2);
        "map.d3dbsp\0"u8.CopyTo(zone.AsSpan(common + 64));
        "lamp\0"u8.CopyTo(zone.AsSpan(first + 144));
        "map\0"u8.CopyTo(zone.AsSpan(gfx + 0x3DC));
        const uint address = 0x80000101;
        const uint lamp = address + 12 + 144;
        Put(gfx, address);
        Put(collision, address);
        Put(first + 72 + 68, lamp);
        Put(definition, lamp);
        zone[definition + 8] = 0x62;
        Put(definition + 12, 19);

        IReadOnlyList<WaWAssetRange> Read() => ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii);
        var ranges = Read();
        Assert.Equal("lamp", ranges[0].PrimaryLights![1].DefinitionName);
        Assert.Equal("lamp", ranges[1].Name);
        Assert.Equal(19, ranges[1].LightDefinition!.Value.LightmapLookupStart);
        Assert.Equal(0x62, ranges[1].LightDefinition!.Value.SamplerState);
        Assert.Equal("lamp", ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, false, true).Entries[1].Body!.Name);
        Put(first + 72 + 68, lamp + 1);
        Assert.Null(Read()[0].PrimaryLights![1].DefinitionName);
        Put(collision, address + 4);
        Assert.True(string.IsNullOrEmpty(Read()[1].Name));
    }
}
