using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWFixedMenuTests
{
    [Theory]
    [InlineData(Platform.PC, 0xEC, 0xA0)]
    [InlineData(Platform.Wii, 0xAC, 0x60)]
    [InlineData(Platform.Xbox360, 0x104, 0xAC)]
    public void NativeMenuEditsPreserveAliasesAndAdjacentFields(Platform target, int focus, int full)
    {
        using var dir = new TempDir();
        bool pc = target == Platform.PC, wii = target == Platform.Wii, xbox = target == Platform.Xbox360;
        int pool = wii ? 56 : 52;
        int raw = pool + 16;
        int list = raw + 22;
        int menu = list + 12 + 6 + 8;
        int menuSize = wii ? 0xC8 : pc ? 0x120 : 0x138;
        int item = menu + menuSize + 8;
        int itemSize = wii ? 0x120 : pc ? 0x178 : 0x1D8;
        byte[] zone = new byte[item + itemSize + 5];
        const uint inline = uint.MaxValue;
        void Word(int field, uint value) => FastFileConstants.WriteUInt32(zone, field, value, pc);
        Word(0, (uint)(zone.Length - pool + 16));
        Word(8, (uint)(menuSize + 12));
        Word(24, (uint)(48 + itemSize + 5));
        Word(pool - 8, 2);
        Word(pool - 4, inline);
        Word(pool, xbox ? (uint)CoD5AssetTypeXbox360.rawfile : (uint)CoD5AssetTypePC.rawfile);
        Word(pool + 4, inline);
        Word(pool + 8, xbox ? (uint)CoD5AssetTypeXbox360.menufile : (uint)CoD5AssetTypePC.menufile);
        Word(pool + 12, inline);
        Word(raw, inline);
        Word(raw + 4, 3);
        Word(raw + 8, inline);
        "a.cfg\0abc\0"u8.CopyTo(zone.AsSpan(raw + 12));
        Word(list, inline);
        Word(list + 4, 2);
        Word(list + 8, inline);
        "a.txt\0"u8.CopyTo(zone.AsSpan(list + 12));
        Word(list + 18, inline);
        Word(list + 22, 0x80000021); // The second slot points to the first at block 4 offset 32.
        Word(menu, inline);
        Word(menu + full + 4, 1);
        Word(menu + menuSize - 4, inline);
        "map\0"u8.CopyTo(zone.AsSpan(menu + menuSize));
        Word(item - 4, inline);
        Word(item + (wii ? 0x40 : 0x50), 4);
        Word(item + (wii ? 0x88 : pc ? 0xE0 : 0x134), inline);
        "Play\0"u8.CopyTo(zone.AsSpan(item + itemSize));

        void Check(byte[] data, int start)
        {
            var previews = new List<WaWAssetRange>();
            var catalog = ZoneAssetCatalog.FromTable(data, pool, 2, GameVersion.WaW, xbox, pc, wii, inlineModels: previews);
            Assert.True(catalog.Entries[1].Editable, catalog.Entries[1].Detail);
            var resolver = Assert.IsType<WaWStringReferences>(catalog.MenuReferences);
            var slots = (xbox ? resolver.AssetRanges : previews).Single(a => a.MenuList != null).MenuList!.Slots;
            Assert.Equal(2, slots.Count);
            var local = Assert.IsType<WaWMenu>(slots[0].Menu);
            Assert.Equal(start, local.StartOffset);
            Assert.Equal(start, slots[1].Menu?.StartOffset);
            var button = Assert.Single(local.Items);
            Assert.Equal("Play", resolver.ReadMenuText(button.Text));
            Assert.Equal(WaWMenuVisibility.Visible, button.Visibility);
        }

        // A packed name can refer back to the raw file name. The menu still owns its header.
        byte[] shared = [.. zone.AsSpan(0, menu + menuSize), .. zone.AsSpan(menu + menuSize + 4)];
        FastFileConstants.WriteUInt32(shared, menu, 0x80000011, pc);
        FastFileConstants.WriteUInt32(shared, 0, (uint)(shared.Length - pool + 16), pc);
        FastFileConstants.WriteUInt32(shared, 24, (uint)(44 + itemSize + 5), pc);
        Check(shared, menu);
        Check(zone, menu);
        string path = dir.Write("ui.zone", zone);
        byte[] Save(byte[] data, WaWFixedMenuEdit[] edits, int? size = null)
        {
            WaWFixedLayoutSave.Save(data, target, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], menus: edits,
                rawAllocations: size.HasValue ? new Dictionary<int, int> { [raw] = size.Value } : null);
            return File.ReadAllBytes(path);
        }
        var sharedEdit = WaWFixedMenuEdit.Create(target, menu, "a.cfg", "fullScreen", [1]);
        var sharedSaved = Save(shared, [sharedEdit]);
        Assert.Equal(1, sharedSaved[menu + full + (xbox ? 3 : 0)]);
        var color = WaWFixedMenuEdit.Create(target, menu, "map", "focusColor", [0.5f, 0, 1, 1]);
        var flag = WaWFixedMenuEdit.Create(target, menu, "map", "fullScreen", [1]);
        Assert.Throws<InvalidDataException>(() => Save(zone, [color, color]));
        Assert.Throws<InvalidDataException>(() => Save(zone, [WaWFixedMenuEdit.Create(target, item, "map", "fullScreen", [1])]));
        Assert.Throws<InvalidDataException>(() => Save(zone, [WaWFixedMenuEdit.Create(target, menu, "other", "fullScreen", [1])]));
        var external = (byte[])zone.Clone();
        external[menu + menuSize] = (byte)',';
        var reference = ZoneAssetCatalog.FromZone(external, GameVersion.WaW, xbox, pc, wii);
        Assert.True(reference.Entries[1].Verified);
        Assert.False(reference.Entries[1].Editable);
        var graph = WaWAssetDependencies.ReadZone(external, target);
        var link = Assert.Single(graph.Assets.ExternalReferences);
        Assert.Equal(new WaWAssetKey(CoD5AssetTypePS3.menu, "ap"), link.Target);
        Assert.Equal("a.txt", link.SourceName);
        Assert.Equal(1, link.SourceAssetIndex);
        Assert.Equal(list, link.SourceOffset);
        var definitions = WaWAssetDependencies.ReadZone(shared, target, collectReferences: false).Assets;
        Assert.True(definitions.Defines(new(CoD5AssetTypePS3.menu, "A.cfg")));
        Assert.True(definitions.Defines(new(CoD5AssetTypePS3.rawfile, "a.cfg")));
        Assert.False(definitions.Defines(new(CoD5AssetTypePS3.menufile, "a.cfg")));
        Assert.Throws<InvalidDataException>(() => Save(external, [color]));

        var malformed = (byte[])zone.Clone();
        FastFileConstants.WriteUInt32(malformed, menu + full + 4, uint.MaxValue, pc);
        Assert.Throws<InvalidDataException>(() => Save(malformed, [flag]));
        Assert.Equal(sharedSaved, File.ReadAllBytes(path));

        byte[] expected = (byte[])zone.Clone();
        expected[menu + full + (xbox ? 3 : 0)] = 1;
        if (wii)
            new byte[] { 128, 0, 255, 255 }.CopyTo(expected, menu + focus);
        else
        {
            FastFileConstants.WriteUInt32(expected, menu + focus, 0x3F000000, pc);
            FastFileConstants.WriteUInt32(expected, menu + focus + 8, 0x3F800000, pc);
            FastFileConstants.WriteUInt32(expected, menu + focus + 12, 0x3F800000, pc);
        }
        Assert.Equal(expected, Save(zone, [color, flag]));
        byte[] resized = Save(zone, [color, flag], 6);
        Check(resized, menu + 3);
        Assert.Equal(expected.AsSpan(menu).ToArray(), resized.AsSpan(menu + 3, expected.Length - menu).ToArray());
        Assert.Equal(zone, Save(resized, [
            WaWFixedMenuEdit.Create(target, menu + 3, "map", "focusColor", [0, 0, 0, 0]),
            WaWFixedMenuEdit.Create(target, menu + 3, "map", "fullScreen", [0])], 3));
    }

    [Fact]
    public void RejectsInvalidMenuComponents()
    {
        void Reject(string field, params float[] values) =>
            Assert.Throws<InvalidDataException>(() => WaWFixedMenuEdit.Create(Platform.Wii, 4, "map", field, values));
        Reject("rect", 1, 2, float.NaN, 0);
        Reject("fullScreen", 2);
        Reject("focusColor", 0, 1.01f, 0, 1);
        Reject("foreColor", 0);
        Reject("itemCount", 1);
    }
}
