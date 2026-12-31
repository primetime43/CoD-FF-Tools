using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using FastFileLib.Models;
using Xunit;
using static FastFileLib.FastFileConstants;

namespace FastFileCLI.Tests;

public class WaWZoneRebuilderTests
{
    private static byte[] Source() => new ZoneBuilder(GameVersion.WaW, "patch_test", "PS3")
        .AddRawFile(new RawFile("maps/a.gsc", "original"u8.ToArray()))
        .AddLocalizedEntry(new LocalizedEntry("KEY", "value"))
        .Build();

    private static WaWAssetRange Asset(byte[] zone, string name) =>
        WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges.Single(a => a.Name == name);

    [Theory]
    [InlineData(Platform.PS3)]
    [InlineData(Platform.Xbox360)]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void PortableJsonPreservesNullCellsAndResizesText(Platform platform)
    {
        var source = new ZoneBuilder(GameVersion.WaW, "sample", platform.ToString())
            .AddRawFile(new RawFile("maps/test.gsc", [1, 2])).Build();
        ZoneAssetCatalog Catalog(byte[] zone) => ZoneAssetCatalog.FromZone(zone, GameVersion.WaW,
            platform == Platform.Xbox360, platform == Platform.PC, platform == Platform.Wii);
        int Offset(byte[] zone, string name) => Catalog(zone).Entries.Single(r => r.Body?.Name == name).Body!.StartOffset;
        PortableDataAsset Export(byte[] zone, string name) =>
            WaWZoneRebuilder.ExportData(zone, platform, Catalog(zone), Offset(zone, name));
        var added = new WaWZoneRebuilder(source, platform).ImportData(new("KEY", "text"));
        var text = Export(added, "KEY") with { Value = "Longer café text" };
        var resized = new WaWZoneRebuilder(added, platform).ImportData(text, Offset(added, "KEY"));
        Assert.Equal(text, Export(resized, "KEY"));
        var table = new PortableDataAsset("mp/test.csv", Rows: [["a", null], ["", "é"]]);
        var withTable = new WaWZoneRebuilder(resized, platform).ImportData(table);
        var json = System.Text.Json.JsonSerializer.Serialize(Export(withTable, table.Name));
        var copy = System.Text.Json.JsonSerializer.Deserialize<PortableDataAsset>(json)!;
        Assert.Equal(table.Rows!.SelectMany(r => r), copy.Rows!.SelectMany(r => r));
        int start = Offset(withTable, table.Name);
        var editor = new WaWZoneRebuilder(withTable, platform);
        Assert.Throws<InvalidDataException>(() => editor.ImportData(text, start));
        Assert.Throws<InvalidDataException>(() => editor.ImportData(copy with { Name = "other.csv" }, start));
        Assert.Throws<InvalidDataException>(() => editor.ImportData(copy with { Rows = [["a"], ["b", "c"]] }, start));
        Assert.Throws<InvalidDataException>(() => editor.ImportData(copy with { Rows = [["Ā"]] }, start));
        var changed = editor.ImportData(copy with { Rows = [["one"]] }, start);
        Assert.Equal("one", Export(changed, table.Name).Rows![0][0]);
        var restored = new WaWZoneRebuilder(changed, platform).ImportData(copy, start);
        Assert.Equal(withTable, restored);
        Assert.Equal(resized, new WaWZoneRebuilder(restored, platform).Remove(start));
    }

    [Fact]
    public void AddRenameAndRemoveBinaryRawFileSurviveRecompression()
    {
        byte[] original = Source();
        byte[] saved = (byte[])original.Clone();
        byte[] data = [0x80, 0, 0, 0x21, 0, 255, 0];
        var added = new WaWPs3ZoneRebuilder(original).AddRawFile("b.bin", data);
        var renamed = new WaWPs3ZoneRebuilder(added).Rename(Asset(added, "b.bin").StartOffset, "maps/mp/binary.bin");
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, "patch.ff");
        string zone = Path.Combine(temp.Path, "patch.zone");
        Assert.Equal(4, WaWPs3VerifiedSave.Save(renamed, zone, path));
        FastFileProcessor.Decompress(path, zone);
        var reopened = File.ReadAllBytes(zone);
        Assert.Equal(renamed, reopened);
        var files = RawFileScanner.ReadWaWPs3RawFiles(reopened);
        Assert.Equal("patch_test", files.Last().Name);
        var binary = files.Single(f => f.Name == "maps/mp/binary.bin");
        Assert.Equal(data, binary.Data);
        Assert.Equal(saved, new WaWPs3ZoneRebuilder(reopened).Remove(binary.HeaderOffset));
        Assert.Equal(saved, original);
    }

    [Fact]
    public void InlineLocalizedTextAndKeyCanGrowAndShrinkIndependently()
    {
        var src = Source();
        var plus = new WaWPs3ZoneRebuilder(src).AddLocalized("NEW", "");
        int offset = Asset(plus, "NEW").StartOffset;
        var changed = new WaWPs3ZoneRebuilder(plus).SetLocalizedValue(offset, "longer text");
        var renamed = new WaWPs3ZoneRebuilder(changed).Rename(offset, "CHANGED_KEY");
        Assert.Equal(offset, Asset(renamed, "CHANGED_KEY").StartOffset);
        Assert.True(renamed.AsSpan(offset + 8).StartsWith("longer text\0CHANGED_KEY\0"u8));
        var smaller = new WaWPs3ZoneRebuilder(renamed).SetLocalizedValue(offset, "");
        Assert.Equal(plus, new WaWPs3ZoneRebuilder(smaller).Rename(offset, "NEW"));
        Assert.Equal(src, new WaWPs3ZoneRebuilder(smaller).Remove(offset));
    }

    [Fact]
    public void RejectsInvalidEditsAndKeepsInputIntact()
    {
        var src = Source();
        var copy = (byte[])src.Clone();
        var builder = new WaWPs3ZoneRebuilder(src);
        Assert.Throws<InvalidDataException>(() => builder.AddRawFile(@"MAPS\A.GSC", []));
        Assert.Throws<InvalidDataException>(() => builder.AddLocalized("key", "x"));
        Assert.Throws<InvalidDataException>(() => builder.Rename(Asset(src, "KEY").StartOffset, "bad\0name"));
        Assert.Throws<InvalidDataException>(() => builder.Remove(Asset(src, "patch_test").StartOffset));
        Assert.Throws<InvalidDataException>(() => builder.Remove(Asset(src, "KEY").StartOffset + 1));
        Assert.Throws<InvalidDataException>(() => builder.Add(CoD5AssetTypePS3.rawfile, [0, 1]));
        Assert.Throws<InvalidDataException>(() => new WaWPs3ZoneRebuilder(src[..64]));
        Assert.Equal(copy, src);
    }

    [Fact]
    public void ReplaceSerializedBodyChecksTypeAndExactEnd()
    {
        var src = Source();
        var body = Asset(src, "KEY");
        byte[] before = src[body.StartOffset..body.EndOffset];
        byte[] replacement = [.. before[..8], .. "different text\0KEY\0"u8];
        var builder = new WaWPs3ZoneRebuilder(src);
        var updated = builder.Replace(body.StartOffset, replacement);
        Assert.Equal(src, new WaWPs3ZoneRebuilder(updated).Replace(body.StartOffset, before));
        Assert.Throws<InvalidDataException>(() => builder.Replace(body.StartOffset, [.. replacement, 0]));
        Assert.Throws<InvalidDataException>(() => builder.Replace(Asset(src, "maps/a.gsc").StartOffset, replacement));
    }

    [Fact]
    public void RemovingRawRecalculatesTableAlignmentAndPackedCell()
    {
        byte[] table = new byte[0x10];
        WriteUInt32BigEndian(table, 0, uint.MaxValue);
        WriteUInt32BigEndian(table, 4, 2);
        WriteUInt32BigEndian(table, 8, 1);
        WriteUInt32BigEndian(table, 12, uint.MaxValue);
        table = [.. table, .. "mp/example.csv\0"u8, 255, 255, 255, 255, 0x80, 0, 0, 0x45, .. "inline\0"u8];
        var zone = MixedZone(75, (CoD5AssetTypePS3.stringtable, table));
        var updated = new WaWPs3ZoneRebuilder(zone).Remove(0x44);
        Assert.Equal(55, BinaryPrimitives.ReadInt32BigEndian(updated.AsSpan(0x18)));
        Assert.True(WaWStringTableReader.TryRead(updated, 0x3C, out var moved));
        Assert.Equal(0x80000031u, moved.Cells[1].Pointer);
        Assert.Throws<InvalidDataException>(() => new WaWPs3ZoneRebuilder(Source()).Add(CoD5AssetTypePS3.stringtable, table));
    }

    [Fact]
    public void PackedPoolSlotMovesWithImageAndPreventsDeletingItsTarget()
    {
        byte[] image = new byte[0x34];
        WriteUInt32BigEndian(image, 0x30, uint.MaxValue);
        byte[] light = new byte[0x10];
        WriteUInt32BigEndian(light, 0, uint.MaxValue);
        WriteUInt32BigEndian(light, 4, 0x8000000D);
        var src = MixedZone(24 + 11 + 9 + 5,
            (CoD5AssetTypePS3.image, [.. image, .. ",falloff\0"u8]),
            (CoD5AssetTypePS3.lightdef, [.. light, .. "lamp\0"u8]));
        var builder = new WaWPs3ZoneRebuilder(src);
        Assert.Throws<InvalidDataException>(() => builder.Remove(Asset(src, ",falloff").StartOffset));
        var moved = builder.Remove(0x4C);
        int offset = Asset(moved, "lamp").StartOffset;
        Assert.Equal(0x80000005u, BinaryPrimitives.ReadUInt32BigEndian(moved.AsSpan(offset + 4)));
    }

    [Fact]
    public void MovingGameWorldPreservesAlignedForwardTreeTarget()
    {
        var world = new byte[0x2C];
        WriteUInt32BigEndian(world, 0, uint.MaxValue);
        WriteUInt32BigEndian(world, 0x24, 2);
        WriteUInt32BigEndian(world, 0x28, uint.MaxValue);
        var tree = new byte[0x20];
        // Raw ends at 27, "map" ends at 31, tree starts at 32. Both branches reuse root 2.
        WriteUInt32BigEndian(tree, 8, 0x80000031);
        WriteUInt32BigEndian(tree, 12, 0x80000031);
        WriteUInt32BigEndian(tree, 16, uint.MaxValue);
        var src = MixedZone(64, (CoD5AssetTypePS3.game_map_mp, [.. world, .. "map\0"u8, .. tree]));
        var moved = new WaWPs3ZoneRebuilder(src).Remove(0x44);
        Assert.Equal(0x8000001Du, BinaryPrimitives.ReadUInt32BigEndian(moved.AsSpan(moved.Length - 24)));
        Assert.Equal(0x8000001Du, BinaryPrimitives.ReadUInt32BigEndian(moved.AsSpan(moved.Length - 20)));
        var renamed = new WaWPs3ZoneRebuilder(src).Rename(0x44, "maps/mp/a.gsc");
        Assert.Equal(src, new WaWPs3ZoneRebuilder(renamed).Rename(0x44, "a.gsc"));
    }

    [Fact]
    public void SharedStringCannotBeDiscardedOrRenamedThroughItsBorrower()
    {
        // The second rawfile shares the first name in block 4.
        byte[] shared = [0x80, 0, 0, 0x11, 0, 0, 0, 2, 255, 255, 255, 255, 1, 2, 0];
        var src = MixedZone(30, (CoD5AssetTypePS3.rawfile, shared));
        var builder = new WaWPs3ZoneRebuilder(src);
        Assert.Throws<InvalidDataException>(() => builder.Remove(0x44));
        Assert.Throws<InvalidDataException>(() => builder.Rename(0x44, "longer.gsc"));
        Assert.Throws<InvalidDataException>(() => builder.Rename(src.Length - shared.Length, "other.gsc"));
        var kept = builder.Remove(src.Length - shared.Length);
        Assert.Equal("a.gsc", Assert.Single(RawFileScanner.ReadWaWPs3RawFiles(kept)).Name);
    }

    [Fact]
    public void CannotDiscardRuntimeAllocations()
    {
        var world = new byte[0x2C];
        WriteUInt32BigEndian(world, 0, uint.MaxValue);
        WriteUInt32BigEndian(world, 4, 1);
        WriteUInt32BigEndian(world, 12, uint.MaxValue);
        var src = MixedZone(31, (CoD5AssetTypePS3.game_map_mp, [.. world, .. "map\0"u8]));
        WriteUInt32BigEndian(src, 12, 16);
        var builder = new WaWPs3ZoneRebuilder(src);
        Assert.Throws<InvalidDataException>(() => builder.Remove(Asset(src, "map").StartOffset));
        var kept = builder.Remove(0x44);
        Assert.Equal(16, BinaryPrimitives.ReadInt32BigEndian(kept.AsSpan(12)));
    }

    private static byte[] MixedZone(uint blockSize, params (CoD5AssetTypePS3 Type, byte[] Body)[] other)
    {
        byte[] raw = [255, 255, 255, 255, 0, 0, 0, 4, 255, 255, 255, 255, .. "a.gsc\0test\0"u8];
        var assets = other.Prepend((Type: CoD5AssetTypePS3.rawfile, Body: raw)).ToArray();
        byte[] header = new byte[0x34 + assets.Length * 8];
        WriteUInt32BigEndian(header, 8, 0x10B0);
        WriteUInt32BigEndian(header, 0x18, blockSize);
        WriteUInt32BigEndian(header, 0x2C, (uint)assets.Length);
        WriteUInt32BigEndian(header, 0x30, uint.MaxValue);
        for (int i = 0; i < assets.Length; i++)
        {
            WriteUInt32BigEndian(header, 0x34 + i * 8, (uint)assets[i].Type);
            WriteUInt32BigEndian(header, 0x38 + i * 8, uint.MaxValue);
        }
        byte[] zone = [.. header, .. assets.SelectMany(a => a.Body)];
        WriteUInt32BigEndian(zone, 0, (uint)zone.Length - 36);
        return zone;
    }
}
