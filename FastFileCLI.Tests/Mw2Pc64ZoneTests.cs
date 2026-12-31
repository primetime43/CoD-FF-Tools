using System.Buffers.Binary;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class Mw2Pc64ZoneTests
{
    // Two script slots (null and inline), one three-byte string and two unaligned records.
    private const int Table = 0x48 + 16 + 3;

    private static byte[] CreateMw2Pc64Zone()
    {
        byte[] zone = new byte[Table + 32];
        BinaryPrimitives.WriteInt32LittleEndian(zone, zone.Length - 0x28);
        zone[0x28] = 2;
        zone[0x38] = 2;
        foreach (int offset in new[] { 0x30, 0x40, 0x50, Table + 8, Table + 24 })
            zone.AsSpan(offset, 8).Fill(0xFF);
        "ab"u8.CopyTo(zone.AsSpan(0x58));
        zone[Table] = 0x1B;
        zone[Table + 16] = 0x24;
        return zone;
    }

    [Fact]
    public void Detects64BitLayoutOnlyForMw2Pc()
    {
        byte[] zone = CreateMw2Pc64Zone();
        Assert.True(ZoneAssetLayout.Detect(zone, GameVersion.MW2, false, true, false).IsMw2Pc64);
        Assert.False(ZoneAssetLayout.Detect(zone, GameVersion.MW2, false, false, false).IsMw2Pc64);
        Assert.False(ZoneAssetLayout.Detect(zone, GameVersion.WaW, false, true, false).IsMw2Pc64);
        Assert.False(ZoneAssetLayout.Detect(zone, GameVersion.CoD4, false, true, false).IsMw2Pc64);
    }

    [Fact]
    public void Reads64BitSlotsAndReportsOnlyVerifiedTableInformation()
    {
        byte[] zone = CreateMw2Pc64Zone();
        Assert.Equal(GameVersion.MW2, FastFileInfo.DetectGameFromZoneData(zone));
        Assert.True(ZoneAssetPool.TryReadScriptStrings(zone, GameVersion.MW2, false, true, false,
            out int strings, out int table, out var slots));
        Assert.Equal(0x58, strings);
        Assert.Equal(Table, table);
        Assert.Equal(2, slots.Length);
        Assert.Equal(new WaWScriptString(strings, 2), slots[1]);

        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        Assert.Equal(2, catalog.Total.Total);
        Assert.Equal(0, catalog.Total.Verified);
        Assert.Equal(0, catalog.Total.Editable);
        Assert.Equal("localize", catalog.Entries[0].TypeName);
        Assert.Equal("rawfile", catalog.Entries[1].TypeName);
        Assert.Equal(Table + 16, catalog.Entries[1].PoolOffset);
        var header = ZoneHeaderInspector.Build(zone, GameVersion.MW2, false, true, false, false, zone.Length);
        Assert.Equal(72, header.HeaderBytes.Length);
        Assert.Equal("0xFFFFFFFFFFFFFFFF", header.Fields.Single(f => f.Name == "AssetsPtr").Hex);
        Assert.Equal(zone.Length, header.Sections.Single(s => s.Name == "Asset table").End);
    }

    [Theory]
    [InlineData(0x34)]
    [InlineData(0x44)]
    [InlineData(0x57)]
    [InlineData(Table + 4)]
    [InlineData(Table + 15)]
    [InlineData(Table + 31)]
    [InlineData(0x5A)]
    [InlineData(0x3B)]
    public void RejectsDamagedCountsPointersAndStrings(int offset)
    {
        var zone = CreateMw2Pc64Zone();
        zone[offset] ^= 0x80;
        Assert.False(ZoneAssetPool.TryLocate(zone, GameVersion.MW2, false, true, false, out _, out _));
        Assert.Empty(ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false).Entries);
    }

    [Fact]
    public void Reads64BitListWithoutScriptsAndKeepsClassic32BitLayoutSeparate()
    {
        byte[] zone64 = CreateMw2Pc64Zone();
        zone64.AsSpan(0x28, 16).Clear();
        zone64.AsSpan(Table, 32).CopyTo(zone64.AsSpan(0x48));
        Assert.True(ZoneAssetPool.TryLocate(zone64, GameVersion.MW2, false, true, false, out _, out int start));
        Assert.Equal(0x48, start);

        byte[] classic = new byte[80];
        classic[0x30] = 3;
        classic.AsSpan(0x34, 4).Fill(0xFF);
        for (int i = 56; i < classic.Length; i += 8)
        {
            classic[i] = 9;
            classic.AsSpan(i + 4, 4).Fill(0xFF);
        }
        Assert.False(ZoneAssetLayout.Detect(classic, GameVersion.MW2, false, true, false).IsMw2Pc64);
        var catalog = ZoneAssetCatalog.FromZone(classic, GameVersion.MW2, false, true, false);
        Assert.Equal(3, catalog.Total.Total);
        Assert.Equal(72, catalog.Entries[2].PoolOffset);
        Assert.Equal(8, catalog.Entries[2].RecordSize);
    }
}
