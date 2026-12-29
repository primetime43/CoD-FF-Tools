using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWWeaponImportTests
{
    private static byte[] Weapon(Platform platform, bool source, bool otherName = false)
    {
        bool wii = platform == Platform.Wii;
        int pool = wii ? 56 : 52, start = pool + 8;
        int size = wii ? WaWWeaponDefinition.WiiHeaderSize : WaWWeaponDefinition.HeaderSize;
        var data = new byte[start + size + 8];
        void Word(int offset, uint value) => FastFileConstants.WriteUInt32(data, offset, value, platform == Platform.PC);
        Word(0, (uint)(data.Length - pool + 16));
        Word(8, platform == Platform.Xbox360 ? 0xA90u : 0x10B0u);
        Word(0x18, 16);
        if (platform == Platform.PS3) Word(0x20, 0x5F8F0);
        Word(pool - 8, 1);
        Word(pool - 4, uint.MaxValue);
        Word(pool, platform switch
        {
            Platform.Xbox360 => (uint)CoD5AssetTypeXbox360.weapon,
            Platform.PS3 => (uint)CoD5AssetTypePS3.weapon,
            _ => (uint)CoD5AssetTypePC.weapon
        });
        Word(pool + 4, uint.MaxValue);
        Word(start, uint.MaxValue);
        Word(start + 4, uint.MaxValue);
        Word(start + 0x140, source ? 3u : 1u);
        Word(start + WaWWeaponDefinition.Damage, source ? 123u : 42u);
        Word(start + WaWWeaponDefinition.FireTime, source ? 75u : 100u);
        Word(start + WaWWeaponDefinition.ClipSize, source ? 55u : 10u);
        Word(start + 0x7F4, BitConverter.SingleToUInt32Bits(source ? -2.5f : 0.75f));
        if (source)
        {
            Word(start + 0x5F0, wii ? 0x01000000u : 1u);
            Word(start + 0x7F8, BitConverter.SingleToUInt32Bits(float.NaN));
            Word(start + 0x5F4, 9);
        }
        if (wii) data[start + size - 1] = source ? (byte)25 : (byte)17;
        (otherName ? "alt\0GUN\0"u8 : source ? "GUN\0GUN\0"u8 : "gun\0GUN\0"u8).CopyTo(data.AsSpan(start + size));
        return data;
    }

    private static string Save(TempDir dir, Platform platform, string name, byte[] data)
    {
        var path = Path.Combine(dir.Path, name + ".ff");
        FastFileSaveService.Save(dir.Write(name + ".zone", data), path, GameVersion.WaW, platform.ToString());
        return path;
    }

    [Theory]
    [MemberData(nameof(FastFileConverterTests.WaWPlatformPairs), MemberType = typeof(FastFileConverterTests))]
    public void OnlySelectedScalarsChangeInNativeEncoding(Platform from, Platform to)
    {
        using var dir = new TempDir();
        var src = Save(dir, from, "source", Weapon(from, true));
        var expected = Weapon(to, false);
        var target = Save(dir, to, "base", expected);
        var output = Path.Combine(dir.Path, "output.ff");
        bool flag = from != Platform.Xbox360 && to != Platform.Xbox360;
        WaWImportReview? preview = null;
        var result = FastFileConverter.ConvertWithBase(src, target, output, to, review =>
        {
            preview = review;
            foreach (var item in review.WeaponSettings)
                item.Selected = item.Field.Offset != WaWWeaponDefinition.FireTime;
            return true;
        });
        Assert.True(result.Success, result.Message);
        Assert.NotNull(preview);
        Assert.Empty(preview.Changes);
        Assert.Equal(1, preview.MatchedWeapons);
        Assert.Equal(flag ? 5 : 4, preview.WeaponSettings.Count);
        var damage = Assert.Single(preview.WeaponSettings, s => s.Field.Offset == WaWWeaponDefinition.Damage);
        Assert.Equal(("gun", "42", "123"), (damage.Weapon, damage.OriginalValue, damage.SourceValue));
        Assert.Equal((1, flag ? 4 : 3), (result.WeaponCount, result.WeaponFieldCount));
        int start = to == Platform.Wii ? 64 : 60;
        void Set(int offset, uint bits) => FastFileConstants.WriteUInt32(expected, start + offset, bits, to == Platform.PC);
        Set(WaWWeaponDefinition.Damage, 123);
        Set(WaWWeaponDefinition.ClipSize, 55);
        Set(0x7F4, BitConverter.SingleToUInt32Bits(-2.5f));
        if (flag) Set(0x5F0, to == Platform.Wii ? 0x01000000u : 1u);
        var reopened = Path.Combine(dir.Path, "actual.zone");
        FastFileProcessor.Decompress(output, reopened);
        Assert.Equal(expected, File.ReadAllBytes(reopened));
    }

    [Fact]
    public void WeaponEditsFollowTheTargetWhenTheAssetPoolGrows()
    {
        using var dir = new TempDir();
        var data = new WaWZoneRebuilder(Weapon(Platform.PS3, true), Platform.PS3)
            .AddRawFile("maps/demo.gsc", "main() {}"u8.ToArray());
        var src = Save(dir, Platform.PS3, "source", data);
        var target = Save(dir, Platform.Xbox360, "base", Weapon(Platform.Xbox360, false));
        var output = Path.Combine(dir.Path, "out.ff");
        var result = FastFileConverter.ConvertWithBase(src, target, output, Platform.Xbox360, review =>
        {
            foreach (var item in review.WeaponSettings)
                item.Selected = item.Field.Offset == WaWWeaponDefinition.Damage;
            return true;
        });
        Assert.True(result.Success, result.Message);
        Assert.Equal((1, 1), (result.RawFileCount, result.WeaponFieldCount));
        var reopened = Path.Combine(dir.Path, "saved.zone");
        FastFileProcessor.Decompress(output, reopened);
        var zone = File.ReadAllBytes(reopened);
        var catalog = ZoneAssetCatalog.FromZone(zone, FastFileInfo.FromFile(output));
        Assert.Equal(2, catalog.Entries.Count);
        int start = catalog.Entries[0].Body!.StartOffset;
        Assert.Equal(68, start);
        Assert.Equal(123u, FastFileConstants.ReadUInt32(zone, start + WaWWeaponDefinition.Damage, false));
        Assert.Equal(10u, FastFileConstants.ReadUInt32(zone, start + WaWWeaponDefinition.ClipSize, false));
        Assert.Equal("maps/demo.gsc", catalog.Entries[1].Body!.Name);
    }

    [Fact]
    public void WeaponChangesRequireOptInAndAMatchingTarget()
    {
        using var dir = new TempDir();
        var src = Save(dir, Platform.PS3, "source", Weapon(Platform.PS3, true));
        var target = Save(dir, Platform.Xbox360, "base", Weapon(Platform.Xbox360, false));
        var other = Save(dir, Platform.Xbox360, "other", Weapon(Platform.Xbox360, false, true));
        var output = dir.Write("existing.ff", [1, 2, 3]);
        Assert.True(FastFileConverter.ConvertWithBase(src, target, output, Platform.Xbox360, _ => true).Cancelled);
        var unmatched = FastFileConverter.ConvertWithBase(src, other, output, Platform.Xbox360, _ => true);
        Assert.False(unmatched.Success);
        Assert.Contains(unmatched.SkippedFiles, s => s.Contains("no editable target weapon"));
        Assert.False(FastFileConverter.ConvertPatch(src, output, Platform.Xbox360, "test").Success);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(output));
    }
}
