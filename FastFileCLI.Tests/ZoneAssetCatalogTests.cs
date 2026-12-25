using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class ZoneAssetCatalogTests
{
    private const uint Fx = (uint)CoD5AssetTypePS3.fx;
    private const uint Raw = (uint)CoD5AssetTypePS3.rawfile;

    private static void Word(byte[] bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);

    private static byte[] Pool(params uint[] types)
    {
        var zone = new byte[128];
        for (int i = 0; i < types.Length; i++)
        {
            Word(zone, i * 8, types[i]);
            Word(zone, i * 8 + 4, uint.MaxValue);
        }
        return zone;
    }

    [Fact]
    public void MissingAndOutOfOrderBodiesStayWithTheirOwnSlots()
    {
        var catalog = ZoneAssetCatalog.Read(Pool(Raw, Raw, Fx, Raw), 0, 4, GameVersion.WaW, bodies:
        [
            new(24, Raw, 90, 128, "last.gsc", true, true, true),
            new(16, Fx, 70, 90, ",weapon/fx_one", true),
            new(0, Raw, 32, 50, "first.gsc", true, true)
        ]);

        Assert.Equal(new AssetCoverage("All assets", 4, 3, 2, 1, 1, 1), catalog.Total);
        Assert.Equal(new AssetCoverage("rawfile", 3, 2, 2, 0, 1, 1), catalog.ByType.Single(t => t.TypeName == "rawfile"));
        Assert.Null(catalog.Entries[1].Body);
        Assert.Equal(8, catalog.Entries[1].PoolOffset);
        Assert.Equal("fx_one", catalog.Entries[2].DisplayName);
        Assert.Equal(",weapon/fx_one", catalog.Entries[2].Body!.Name);
        Assert.Equal("last.gsc", catalog.Entries[3].DisplayName);
        Assert.Equal(128, catalog.Entries[3].Body!.EndOffset);
    }

    [Fact]
    public void InvalidConflictingOrOverlappingRangesCannotBeUsedForNavigation()
    {
        var zone = Pool(Raw, Raw, Raw, Raw, Raw, Raw, Raw, Raw, Raw);
        Word(zone, 68, 0);
        var catalog = ZoneAssetCatalog.Read(zone, 0, 9, GameVersion.WaW, bodies:
        [
            new(0, Fx, 74, 75, "wrong type"),
            new(8, Raw, 60, 73, "inside table"),
            new(16, Raw, 76, 76, "empty"),
            new(24, Raw, 90, 129, "past end"),
            new(32, Raw, 80, 90, "duplicate A"),
            new(32, Raw, 80, 90, "duplicate B"),
            new(40, Raw, 90, 120, "overlap", true, true, true),
            new(48, Raw, 91, 100, "nested A"),
            new(56, Raw, 101, 115, "nested B"),
            new(64, Raw, 120, 124, "invalid slot")
        ]);
        Assert.Equal(9, catalog.Total.Unsupported);
        Assert.Equal(0, catalog.Total.Editable);
        Assert.Equal(0, catalog.Total.Verified);
        Assert.Null(catalog.Entries[8].TypeId);
    }

    [Fact]
    public void LittleEndianPointerFirstAndWiiTypeIdsUseTheirPlatformEnums()
    {
        byte[] zone = [255, 255, 255, 255, (byte)MW2AssetTypePC.rawfile, 0, 0, 0];
        var entry = Assert.Single(ZoneAssetCatalog.Read(zone, 0, 1, GameVersion.MW2, isPC: true).Entries);
        Assert.Equal(AssetRecordOrder.PointerFirst, entry.Order);
        Assert.Equal("rawfile", entry.TypeName);
        var wii = ZoneAssetCatalog.Read(Pool((uint)CoD5AssetTypePC.rawfile), 0, 1, GameVersion.WaW, isWii: true);
        Assert.Equal("rawfile", Assert.Single(wii.Entries).TypeName);
    }

    [Fact]
    public void InlineStringArrayStartingWithNullIsNotATypeZeroPoolEntry()
    {
        var zone = new byte[96];
        Word(zone, 0x24, 2);
        Word(zone, 0x28, uint.MaxValue);
        Word(zone, 0x2c, 1);
        Word(zone, 0x30, uint.MaxValue);
        Word(zone, 0x38, uint.MaxValue);
        "ab\0"u8.CopyTo(zone.AsSpan(0x3c));
        Word(zone, 0x3f, (uint)MW2AssetTypePS3.localize);
        Word(zone, 0x43, uint.MaxValue);
        zone.AsSpan(0x47, 8).Fill(255);
        "Value\0Key\0"u8.CopyTo(zone.AsSpan(0x4f));

        Assert.True(ZoneAssetPool.TryLocate(zone, GameVersion.MW2, false, false, false,
            out int strings, out int start));
        Assert.Equal(0x3c, strings);
        Assert.Equal(0x3f, start);
        Assert.True(ZoneAssetPool.TryReadScriptStrings(zone, GameVersion.MW2, false, false, false,
            out _, out _, out var slots));
        Assert.Equal(new WaWScriptString[] { default, new(0x3c, 2) }, slots);
        var result = ZoneAssetCatalog.FromTable(zone, start, 1, GameVersion.MW2, false, false, false);
        var body = Assert.Single(result.Entries).Body!;
        Assert.Equal(0x3f, body.PoolOffset);
        Assert.Equal(0x47, body.StartOffset);
        Assert.Equal(0x59, body.EndOffset);
        Assert.Equal("Key", body.Name);
        Assert.True(body.Editable);
        Word(zone, 0x38, 0x12345678);
        Assert.False(ZoneAssetPool.TryLocate(zone, GameVersion.MW2, false, false, false, out _, out _));
    }

    [Theory]
    [InlineData(false, (uint)MW2AssetTypePS3.snddriverglobals)]
    [InlineData(true, (uint)MW2AssetTypePC.snddriverglobals)]
    public void StoredSoundDriverPointerKeepsFollowingMw2Slot(bool pc, uint globals)
    {
        int header = FastFileConstants.GetZoneHeaderSize(GameVersion.MW2, false, pc);
        byte[] zone = new byte[header + 16];
        void Set(int offset, uint word) => FastFileConstants.WriteUInt32(zone, offset, word, pc);
        Set(header - 8, 2);
        Set(header - 4, uint.MaxValue);
        Set(header, globals);
        Set(header + 4, 0x10000123);
        Set(header + 8, 5);
        Set(header + 12, uint.MaxValue);
        Assert.True(ZoneAssetPool.TryLocate(zone, GameVersion.MW2, false, pc, false, out _, out int table));
        var catalog = ZoneAssetCatalog.Read(zone, table, 2, GameVersion.MW2, isPC: pc);
        Assert.Equal("snddriverglobals", catalog.Entries[0].TypeName);
        Assert.Null(catalog.Entries[0].Body);
        Assert.Equal(header + 8, catalog.Entries[1].PoolOffset);
        Set(header, 5);
        Assert.False(ZoneAssetPool.TryLocate(zone, GameVersion.MW2, false, pc, false, out _, out _));
    }

    [Fact]
    public void WaWValidatorAndReportAgreeAfterAnUnsupportedBody()
    {
        var header = FfBuilder.BuildMinimalWaWZone()[..0x34];
        Word(header, 0x30, uint.MaxValue);
        Word(header, 0x2c, 3);
        byte[] zone = [.. header, .. Pool(Raw, (uint)CoD5AssetTypePS3.vertexshader, Raw)[..24],
            255, 255, 255, 255, 0, 0, 0, 1, 255, 255, 255, 255, .. "one.gsc\0x\0"u8];
        var structure = WaWPs3Validator.VerifyStructure(zone);
        Assert.Equal(new AssetCoverage("All assets", 3, 1, 1, 0, 2, 1), structure.Coverage);
        Assert.Equal("one.gsc", structure.Catalog.Entries[0].DisplayName);
        Assert.Null(structure.Catalog.Entries[2].Body);
        using var dir = new TempDir();
        var report = CliRunner.Run("report", dir.Write("partial.ff", FfBuilder.BuildWaWPs3(zone)), "--asset-ranges");
        Assert.Equal(0, report.ExitCode);
        Assert.Contains(structure.Catalog.FormatCoverage(), report.Stdout);
        Assert.Contains("Stopped before record 2", report.Stdout);
    }
}
