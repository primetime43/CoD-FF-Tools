using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWImpactEffectsTests
{
    [Fact]
    public void SeparatesInlineAndSharedEmptyNamesFromMissingAndUnresolvedNames()
    {
        byte[] prefix = new byte[0x34 + 4 * 8];
        Word(prefix, 8, 0x1000);
        Word(prefix, 0x18, 36 + 16 * 35 * 4);
        Word(prefix, 0x2C, 4);
        Word(prefix, 0x30, uint.MaxValue);
        for (int i = 0; i < 4; i++) PoolEntry(prefix, 0x34 + i * 8, CoD5AssetTypePS3.impactfx);
        byte[] first = new byte[9];
        Word(first, 0, uint.MaxValue); // Inline empty string at block 4 + 32.
        byte[] shared = new byte[8 + 16 * 35 * 4];
        Word(shared, 0, 0x80000021);
        Word(shared, 4, uint.MaxValue);
        byte[] unresolved = new byte[8];
        Word(unresolved, 0, 0x80000025); // Points to row data, not a string.
        byte[] zone = [.. prefix, .. first, .. shared, .. new byte[8], .. unresolved];
        Word(zone, 0, (uint)zone.Length - 0x24);
        var result = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var ranges = refs!.AssetRanges;
        Assert.Equal(4, ranges.Count);
        Assert.Equal("", ranges[0].Name);
        Assert.Equal("", ranges[1].Name);
        Assert.Equal(16, ranges[1].ImpactEffects!.Rows.Count);
        Assert.Equal(0x80000021u, ranges[1].ImpactEffects!.NamePointer);
        Assert.Equal("Unnamed impact table", result.Catalog.Entries[1].DisplayName);
        Assert.Contains("inline empty name", result.Catalog.Entries[0].Detail);
        Assert.Contains("shared empty name", result.Catalog.Entries[1].Detail);
        Assert.Null(ranges[2].Name);
        Assert.Null(ranges[2].UnresolvedNamePointer);
        Assert.Null(ranges[3].Name);
        Assert.Equal(0x80000025u, ranges[3].UnresolvedNamePointer);
        Assert.Contains("unresolved name", result.Catalog.Entries[3].Detail);
    }

    [Fact]
    public void ResolvesPoolAndInlineAliasesAndReportsOnlyNamedExternalTargets()
    {
        var (zone, end) = BuildZone();
        var parsed = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true, collectNamedAssets: true);
        Assert.Equal(4, parsed.VerifiedAssetCount);
        var impact = parsed.AssetRanges[2];
        Assert.Equal("table", impact.Name);
        Assert.Equal(end, impact.EndOffset);
        Assert.Equal(end, parsed.AssetRanges[3].StartOffset);

        var table = Assert.IsType<WaWImpactEffects>(impact.ImpactEffects);
        Assert.Equal(16, table.Rows.Count);
        var row = table.Rows[0];
        Assert.Equal(35, row.Slots.Count);
        Assert.Equal("impact_local", row.Slots[0].EffectName);
        Assert.Equal(parsed.AssetRanges[0].StartOffset, row.Slots[0].EffectOffset);
        Assert.Equal(",impact_external", row.Slots[1].EffectName);
        Assert.Equal("impact_inline", row.Slots[2].EffectName);
        Assert.Equal(row.Slots[2].EffectOffset, row.Slots[3].EffectOffset);
        Assert.Equal("impact_inline", row.Slots[3].EffectName);
        Assert.Equal(0u, row.Slots[4].Pointer);
        Assert.Equal(0x81000001u, row.Slots[34].Pointer);
        Assert.Null(row.Slots[34].EffectOffset);
        Assert.Equal("Flesh variant 3", WaWImpactEffects.SlotLabel(34));

        var dependencies = WaWAssetDependencies.Read(parsed).ExternalReferences;
        var reference = Assert.Single(dependencies, edge => edge.SourceAssetIndex == 2);
        Assert.Equal(new WaWAssetKey(CoD5AssetTypePS3.fx, "impact_external"), reference.Target);
    }

    [Fact]
    public void TruncatedInlineEffectDoesNotPublishImpactTable()
    {
        var (zone, end) = BuildZone();
        var parsed = WaWStringReferences.Create(zone[..(end - 1)], false, [], collectAssetRanges: true);
        Assert.Equal(2, parsed.VerifiedAssetCount);
        Assert.All(parsed.AssetRanges, range => Assert.Null(range.ImpactEffects));
    }

    private static (byte[] Zone, int End) BuildZone()
    {
        const int poolBytes = 32;
        var prefix = new byte[0x34 + poolBytes];
        Word(prefix, 0x18, 0x4000);
        Word(prefix, 0x2C, 4);
        Word(prefix, 0x30, uint.MaxValue);
        PoolEntry(prefix, 0x34, CoD5AssetTypePS3.fx);
        PoolEntry(prefix, 0x3C, CoD5AssetTypePS3.fx);
        PoolEntry(prefix, 0x44, CoD5AssetTypePS3.impactfx);
        PoolEntry(prefix, 0x4C, CoD5AssetTypePS3.localize);

        var effect = new byte[0x24];
        Word(effect, 0, uint.MaxValue);
        byte[] impact = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        var slots = new byte[16 * 35 * 4];
        int namesEnd = poolBytes + "impact_local\0,impact_external\0table\0"u8.Length;
        uint insertedAlias = 0x80000001u + (uint)(((namesEnd + 3) & ~3) + slots.Length);
        Word(slots, 0, 0x80000005);
        Word(slots, 4, 0x8000000D);
        Word(slots, 8, uint.MaxValue - 1);
        Word(slots, 12, insertedAlias);
        Word(slots, 34 * 4, 0x81000001);
        byte[] throughTable = [.. prefix, .. effect, .. "impact_local\0"u8, .. effect, .. ",impact_external\0"u8,
            .. impact, .. "table\0"u8, .. slots, .. effect, .. "impact_inline\0"u8];
        byte[] after = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. "text\0after\0"u8];
        return ([.. throughTable, .. after], throughTable.Length);
    }

    private static void PoolEntry(byte[] data, int offset, CoD5AssetTypePS3 type)
    {
        Word(data, offset, (uint)type);
        Word(data, offset + 4, uint.MaxValue);
    }

    private static void Word(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
