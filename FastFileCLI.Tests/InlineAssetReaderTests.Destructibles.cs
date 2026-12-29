using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    private static (byte[] Zone, WaWAssetRange Asset) WiiDestructible()
    {
        const int piece = 24;
        var body = new byte[piece + 0xF8];
        Word(body, 0, Inline);
        Word(body, 8, 1);
        Word(body, 12, Inline);
        "car\0"u8.CopyTo(body.AsSpan(20));
        Word(body, piece, 0x80000009);
        Word(body, piece + 4, BitConverter.SingleToUInt32Bits(0.75f));
        Word(body, piece + 0x28, 0x80000011);
        Word(body, piece + 0x2C, BitConverter.SingleToUInt32Bits(0.5f));
        Word(body, piece + 0x50, 0x80000019);
        Word(body, piece + 0x54, BitConverter.SingleToUInt32Bits(-0.01f));
        Word(body, piece + 0xCC, 0x00100200);
        Word(body, piece + 0xD4, BitConverter.SingleToUInt32Bits(1.25f));
        Word(body, piece + 0xE4, 300);
        var (zone, asset) = MapPreview(body, CoD5AssetTypePC.destructibledef, false, editable: true);
        Word(zone, 0, (uint)(zone.Length - asset.PoolOffset + 16));
        return (zone, asset);
    }

    private static byte[] SaveDestructible(byte[] zone, params WaWFixedDestructibleEdit[] changes)
    {
        using var dir = new TempDir();
        string output = dir.Write("copy.zone", zone);
        WaWFixedLayoutSave.Save(zone, Platform.Wii, output, null, new Dictionary<int, byte[]>(),
            new Dictionary<int, string>(), [], destructibles: changes);
        return File.ReadAllBytes(output);
    }

    [Fact]
    public void WiiHealthAndThresholdPreserveUnrelatedFieldsAndFollowingRecord()
    {
        var (zone, asset) = WiiDestructible();
        var piece = Assert.Single(asset.Destructible!.Pieces);
        Assert.Equal(16, piece.TagId);
        Assert.Equal(2, piece.ParentPiece);
        Assert.Equal(1.25f, piece.BulletDamageScale);
        Assert.Null(piece.Stages[0].Model);
        var health = WaWFixedDestructibleEdit.BaseHealth(asset, 0, 250);
        var change = WaWFixedDestructibleEdit.BreakHealth(asset, 0, 1, 0.25f);
        byte[] saved = SaveDestructible(zone, health, change);
        var expected = zone.ToArray();
        Word(expected, piece.Offset + 0xE4, 250);
        Word(expected, piece.Offset + 0x2C, BitConverter.SingleToUInt32Bits(0.25f));
        Assert.Equal(expected, saved);
        Assert.Equal(expected, SaveDestructible(saved, change, health));
        var current = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(saved, Platform.Wii));
        Assert.Equal(zone, SaveDestructible(saved, WaWFixedDestructibleEdit.BaseHealth(current, 0, 300),
            WaWFixedDestructibleEdit.BreakHealth(current, 0, 1, 0.5f)));
        Assert.Throws<InvalidDataException>(() => SaveDestructible(zone, health, health));
        Assert.Throws<InvalidDataException>(() =>
            SaveDestructible(saved, WaWFixedDestructibleEdit.BaseHealth(asset, 0, 400)));
        Assert.Throws<InvalidDataException>(() => SaveDestructible(zone,
            WaWFixedDestructibleEdit.BreakHealth(asset, 0, 0, 0.55f),
            WaWFixedDestructibleEdit.BreakHealth(asset, 0, 1, 0.6f)));
    }

    [Fact]
    public void WiiDestructibleRejectsInactiveStagesReferencesAndInvalidOrdering()
    {
        var (zone, asset) = WiiDestructible();
        Assert.Throws<InvalidDataException>(() => WaWFixedDestructibleEdit.BaseHealth(asset, 0, 0));
        Assert.Throws<InvalidDataException>(() => WaWFixedDestructibleEdit.BaseHealth(asset with { Name = ",car" }, 0, 20));
        Assert.Throws<InvalidDataException>(() => WaWDestructibleEditor.SetBaseHealth(zone, asset, 0, 20));
        foreach (var (index, fraction) in new[] { (0, 0.4f), (1, 0.75f), (1, float.NaN), (2, 0.2f), (3, 0.1f) })
            Assert.Throws<InvalidDataException>(() => WaWFixedDestructibleEdit.BreakHealth(asset, 0, index, fraction));

        var piece = asset.Destructible!.Pieces[0];
        Word(zone, piece.Offset + 4, BitConverter.SingleToUInt32Bits(0.5f));
        var unordered = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii));
        Assert.Throws<InvalidDataException>(() => WaWDestructibleEditor.ValidateThresholds(unordered, 0));
        Word(zone, asset.StartOffset + 8, uint.MaxValue);
        Assert.Empty(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii));
    }
}
