using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWAssetContentTests
{
    private const int Start = 0x3C;

    [Fact]
    public void GraphicsAndCollisionReadTheSamePlaneFromBlockFour()
    {
        const int world = Start + 8;
        const int plane = world + 0x330 + 4;
        const int collision = plane + 20;
        var zone = new byte[collision + 0x14C + 4 + 44];
        Word(zone, 0, (uint)zone.Length - 36);
        Word(zone, 0x18, 0x1000);
        Word(zone, 0x2C, 2);
        Word(zone, 0x30, uint.MaxValue);
        Word(zone, 0x34, (uint)CoD5AssetTypePS3.gfx_map);
        Word(zone, 0x38, uint.MaxValue);
        Word(zone, 0x3C, (uint)CoD5AssetTypePS3.col_map_mp);
        Word(zone, 0x40, uint.MaxValue);
        Word(zone, world, uint.MaxValue);
        Word(zone, world + 8, 1);
        Word(zone, world + 0x11C, uint.MaxValue);
        "map\0"u8.CopyTo(zone.AsSpan(plane - 4));
        Word(zone, plane + 4, 0x3F800000);
        Word(zone, plane + 12, 0xC0200000);
        Word(zone, collision, uint.MaxValue);
        Word(zone, collision + 8, 1);
        Word(zone, collision + 12, 0x80000015); // Two asset slots and the four-byte world name.
        Word(zone, collision + 0x38, 1);
        Word(zone, collision + 0x3C, uint.MaxValue);
        "map\0"u8.CopyTo(zone.AsSpan(collision + 0x14C));
        Word(zone, zone.Length - 4, 0xFFFF0000);
        var refs = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
        var graphics = refs.AssetRanges[0].GraphicsWorld!.Data!;
        var bsp = refs.AssetRanges[1].CollisionMap!.Value.Data!;
        Assert.Equal(plane, bsp.Planes.Offset);
        Assert.Equal(graphics.Planes.Read(zone, 0), bsp.Planes.Read(zone, 0));
        Assert.Equal(-2.5f, bsp.Planes.Read(zone, 0).Distance);
        Assert.Equal(-1, bsp.Leaves.Read(zone, 0).Cluster);
        Assert.Throws<ArgumentOutOfRangeException>(() => bsp.Planes.Read(zone, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => bsp.Planes.Read(zone[..(plane + 19)], 0));
    }

    [Theory]
    [InlineData(1, AssetParseLevel.Full)]
    [InlineData(17, AssetParseLevel.Partial)]
    public void MenuListBoxPreservesSparseSlotsAndChecksColumnCount(int count, AssetParseLevel level)
    {
        var zone = Zone(CoD5AssetTypePS3.menu, 0x138, 8 + 0x1D8 + 0x180 + 5);
        Word(zone, Start + 0xB0, 2);
        Word(zone, Start + 0x134, uint.MaxValue);
        int item = Start + 0x138 + 4 + 8;
        Word(zone, item - 4, uint.MaxValue);
        Word(zone, item + 0x108, 6);
        Word(zone, item + 0x190, uint.MaxValue);
        int list = item + 0x1D8;
        Word(zone, list + 0x30, (uint)count);
        Word(zone, list + 0x38, 150);
        Word(zone, list + 0x134, uint.MaxValue);
        "open\0"u8.CopyTo(zone.AsSpan(list + 0x180));
        var result = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var menu = Assert.Single(refs!.AssetRanges).MenuList!.Slots[0].Menu!;
        var row = Assert.Single(menu.Items);
        Assert.Equal(1, row.Slot);
        Assert.Equal(150, row.ListBox!.Columns[0].Width);
        Assert.Equal("open", refs.ReadMenuText(row.ListBox.OnDoubleClick));
        Assert.Equal(level, Assert.Single(result.Catalog.Entries).Level);
    }

    [Theory]
    [InlineData(0x8000001Du, true)]
    [InlineData(0x8000001Eu, false)]
    public void PathBranchResolvesOnlyExactTreeAddresses(uint right, bool valid)
    {
        var zone = Zone(CoD5AssetTypePS3.game_map_mp, 0x2C, 48);
        Word(zone, Start + 0x24, 2);
        Word(zone, Start + 0x28, uint.MaxValue);
        int root = Start + 0x2C + 4;
        Word(zone, root, 1);
        Word(zone, root + 8, uint.MaxValue);
        Word(zone, root + 12, right);
        Word(zone, root + 16, uint.MaxValue); // Second root follows the first in the root table.
        Word(zone, root + 32, uint.MaxValue); // Inline left child follows the table.
        var result = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var tree = Assert.Single(refs!.AssetRanges).Navigation!.Data!.Tree;
        Assert.Equal(3, tree.Count);
        Assert.Equal(1, tree[0].LeftIndex);
        Assert.Equal(valid ? 2 : (int?)null, tree[0].RightIndex);
        Assert.Equal(valid ? AssetParseLevel.Full : AssetParseLevel.Partial, result.Catalog.Entries[0].Level);
    }

    [Fact]
    public void CommonWorldGridsKeepSignedFieldsAndRequireAllBurnSamples()
    {
        var zone = Zone(CoD5AssetTypePS3.com_map, 0x40, 8 + 12 + 32);
        Word(zone, Start + 0x20, 1);
        Word(zone, Start + 0x24, uint.MaxValue);
        Word(zone, Start + 0x38, 1);
        Word(zone, Start + 0x3C, uint.MaxValue);
        int water = Start + 0x40 + 4;
        Word(zone, water, 0xFFFEFE02);
        Word(zone, water + 4, 0x01020304);
        Word(zone, water + 8, 42);
        Word(zone, water + 16, uint.MaxValue);
        zone[^1] = 35;
        var result = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var world = Assert.Single(refs!.AssetRanges).CommonWorld!;
        Assert.Equal(new WaWWaterCell(-2, -2, 2, 0x01020304), Assert.Single(world.Water));
        var cell = Assert.Single(world.Burnable);
        Assert.Equal(42, cell.X);
        Assert.Equal(35, cell.Samples.Span[31]);
        Assert.Equal(AssetParseLevel.Full, result.Catalog.Entries[0].Level);
        Word(zone, 0, (uint)zone.Length - 37);
        Assert.Equal(0, WaWPs3Validator.VerifyStructure(zone[..^1]).VerifiedAssets);
    }

    private static byte[] Zone(CoD5AssetTypePS3 type, int header, int children)
    {
        var zone = new byte[Start + header + 4 + children];
        Word(zone, 0, (uint)zone.Length - 36);
        Word(zone, 0x18, 0x1000);
        Word(zone, 0x2C, 1);
        Word(zone, 0x30, uint.MaxValue);
        Word(zone, 0x34, (uint)type);
        Word(zone, 0x38, uint.MaxValue);
        Word(zone, Start, uint.MaxValue);
        "map\0"u8.CopyTo(zone.AsSpan(Start + header));
        return zone;
    }

    private static void Word(byte[] buffer, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset), value);
}
