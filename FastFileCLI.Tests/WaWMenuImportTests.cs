using System.Text;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWMenuImportTests
{
    // Two slots share one menu. Its variable-length strings precede aligned items,
    // a packed string reference and a raw file whose offset must be refreshed.
    private static byte[] Build(Platform platform, bool edited, bool source = false, bool shared = false,
        string itemName = "play", string menuName = "map", string secondName = "second", bool invalidColor = false)
    {
        bool pc = platform == Platform.PC, wii = platform == Platform.Wii;
        int pool = wii ? 56 : 52;
        int menuSize = wii ? 0xC8 : pc ? 0x120 : 0x138;
        int itemSize = wii ? 0x120 : pc ? 0x178 : 0x1D8;
        int label = wii ? 0x88 : pc ? 0xE0 : 0x134;
        int full = wii ? 0x60 : pc ? 0xA0 : 0xAC;
        var data = new byte[4096];
        int file = pool + 16, block = 16;
        void Word(int offset, uint value) => FastFileConstants.WriteUInt32(data, offset, value, pc);
        int Allocate(int size)
        {
            block = ((block + 3) & ~3) + size;
            file += size;
            return file - size;
        }
        uint Text(int field, string value)
        {
            Word(field, uint.MaxValue);
            uint pointer = 0x80000001u + (uint)block;
            int length = Encoding.Latin1.GetBytes(value, data.AsSpan(file)) + 1;
            block += length;
            file += length;
            return pointer;
        }
        Word(8, platform == Platform.PS3 ? 0x10B0u : platform == Platform.Xbox360 ? 0xA90u : (uint)(menuSize + 12));
        if (platform == Platform.PS3) Word(0x20, 0x5F8F0);
        Word(pool - 8, 2);
        Word(pool - 4, uint.MaxValue);
        Word(pool, platform switch
        {
            Platform.Xbox360 => (uint)CoD5AssetTypeXbox360.menufile,
            Platform.PS3 => (uint)CoD5AssetTypePS3.menufile,
            _ => (uint)CoD5AssetTypePC.menufile
        });
        Word(pool + 4, uint.MaxValue);
        Word(pool + 8, FastFileConstants.GetRawFileAssetType(GameVersion.WaW, platform == Platform.Xbox360, pc, wii));
        Word(pool + 12, uint.MaxValue);
        int list = file;
        file += 12;
        Text(list, "a.txt");
        Word(list + 4, 2);
        Word(list + 8, uint.MaxValue);
        int slots = Allocate(8);
        Word(slots, uint.MaxValue);
        Word(slots + 4, 0x80000019);

        int menu = file;
        file += menuSize;
        Text(menu, menuName);
        Word(menu + full + 4, 2);
        Word(menu + menuSize - 4, uint.MaxValue);
        if (wii)
        {
            data[menu + full] = edited ? (byte)1 : (byte)0;
            data[menu + full + 1] = source ? (byte)95 : (byte)87;
        }
        else Word(menu + full, edited ? 1u : 0u);
        Word(menu + 4, BitConverter.SingleToUInt32Bits(edited ? -42.5f : 8f));
        int focus = menu + (wii ? 0xAC : pc ? 0xEC : 0x104);
        if (wii) data[focus] = edited ? (byte)128 : (byte)0;
        else Word(focus, BitConverter.SingleToUInt32Bits(invalidColor ? float.NaN : edited ? 128f / 255 : 0));
        Text(menu + menuSize - (wii ? 0x44 : 0x5C), edited ? "show test;" : "show test_long;");
        int items = Allocate(8);
        Word(items, uint.MaxValue);
        Word(items + 4, uint.MaxValue);
        int first = Allocate(itemSize);
        Text(first, itemName);
        uint title = Text(first + label, edited && !shared ? "Play café" : "Play");
        Text(first + label + 0x1C, edited ? "open test_menu;" : "open map;");
        int color = first + (wii ? 0x48 : pc ? 0x58 : 0x64);
        if (wii) data[color] = edited ? (byte)255 : (byte)0;
        else Word(color, edited ? 0x3F800000u : 0u);
        Word(first + 8, BitConverter.SingleToUInt32Bits(source ? 19 : 14));

        int second = Allocate(itemSize);
        uint name = Text(second, secondName);
        Word(second + label, shared ? title : name);
        int raw = file;
        file += 12;
        Text(raw, "s.cfg");
        string payload = edited ? "more data" : "old";
        Word(raw + 4, (uint)payload.Length);
        Text(raw + 8, payload);
        Word(0, (uint)(file - pool + 16));
        Word(24, (uint)block);
        return data[..file];
    }

    private static string Save(TempDir dir, Platform platform, string name, byte[] data)
    {
        var path = Path.Combine(dir.Path, name + ".ff");
        FastFileSaveService.Save(dir.Write(name + ".zone", data), path, GameVersion.WaW, platform.ToString());
        return path;
    }

    [Theory]
    [MemberData(nameof(FastFileConverterTests.WaWPlatformPairs), MemberType = typeof(FastFileConverterTests))]
    public void MenuStringsAndPropertiesSurviveCombinedResize(Platform from, Platform to)
    {
        using var dir = new TempDir();
        var src = Save(dir, from, "source", Build(from, true, source: true));
        var target = Save(dir, to, "base", Build(to, false));
        var output = Path.Combine(dir.Path, "out.ff");
        WaWImportReview? preview = null;
        var result = FastFileConverter.ConvertWithBase(src, target, output, to, review =>
        {
            preview = review;
            foreach (var setting in review.MenuSettings)
                setting.Selected = setting.Item == "Menu" || setting.Field != "rect";
            return true;
        });
        Assert.True(result.Success, result.Message);
        Assert.NotNull(preview);
        Assert.Equal(1, preview.MatchedMenus);
        Assert.Equal(8, preview.MenuSettings.Count);
        Assert.Equal((1, 7, 1), (result.MenuCount, result.MenuFieldCount, result.RawFileCount));
        var path = Path.Combine(dir.Path, "saved.zone");
        FastFileProcessor.Decompress(output, path);
        Assert.Equal(Build(to, true), File.ReadAllBytes(path));
    }

    [Fact]
    public void AnonymousControlsNeedMatchingLayoutAndInvalidColorsAreSkipped()
    {
        using var dir = new TempDir();
        var src = Save(dir, Platform.PC, "source", Build(Platform.PC, true, itemName: "", invalidColor: true));
        var target = Save(dir, Platform.Wii, "base", Build(Platform.Wii, false, itemName: "", secondName: "other"));
        var output = Path.Combine(dir.Path, "out.ff");
        WaWImportReview? preview = null;
        var result = FastFileConverter.ConvertWithBase(src, target, output, Platform.Wii, review =>
        {
            preview = review;
            foreach (var change in review.Changes) change.Selected = false;
            foreach (var setting in review.MenuSettings) setting.Selected = setting.Field == "onOpen";
            return true;
        });
        Assert.True(result.Success, result.Message);
        Assert.NotNull(preview);
        Assert.Single(result.ReplacedFiles);
        Assert.All(preview.MenuSettings, s => Assert.Equal("Menu", s.Item));
        Assert.Contains(preview.Excluded, s => s.Contains("focusColor"));
        Assert.DoesNotContain(preview.MenuSettings, s => s.Field == "focusColor");
        var reverted = Path.Combine(dir.Path, "reverted.ff");
        var reverse = FastFileConverter.ConvertWithBase(target, output, reverted, Platform.Wii, review =>
        {
            foreach (var setting in review.MenuSettings) setting.Selected = true;
            return true;
        });
        Assert.True(reverse.Success, reverse.Message);
        Assert.Equal(1, reverse.MenuFieldCount);
        var path = Path.Combine(dir.Path, "reverse.zone");
        FastFileProcessor.Decompress(reverted, path);
        Assert.Equal(Build(Platform.Wii, false, itemName: "", secondName: "other"), File.ReadAllBytes(path));
    }

    [Fact]
    public void SharedTextAndUnmatchedControlsAreProtected()
    {
        using var dir = new TempDir();
        var src = Save(dir, Platform.PS3, "source", Build(Platform.PS3, true));
        var output = dir.Write("out.ff", [1, 2, 3]);
        foreach (var (name, data) in new[]
        {
            ("shared", Build(Platform.Xbox360, false, shared: true)),
            ("different", Build(Platform.Xbox360, false, itemName: "exit")),
            ("reference", Build(Platform.Xbox360, false, menuName: ",map"))
        })
        {
            var target = Save(dir, Platform.Xbox360, name, data);
            WaWImportReview? preview = null;
            var result = FastFileConverter.ConvertWithBase(src, target, output, Platform.Xbox360, review =>
            {
                preview = review;
                foreach (var change in review.Changes) change.Selected = false;
                return true;
            });
            Assert.True(result.Cancelled, result.Message);
            Assert.NotNull(preview);
            Assert.DoesNotContain(preview.MenuSettings, s => s.Field == "text");
            if (name == "shared") Assert.Contains(preview.Excluded, s => s.Contains("shared or unresolved"));
            if (name == "different") Assert.DoesNotContain(preview.MenuSettings, s => s.Field == "action");
            if (name == "reference") Assert.Empty(preview.MenuSettings);
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(output));
        }
    }
}
