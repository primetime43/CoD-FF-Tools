using System.Buffers.Binary;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWWeaponDefinitionTests
{
    [Fact]
    public void HeaderFieldsCoverEachByteExactlyOnce()
    {
        int next = 0;
        foreach (var field in WaWWeaponDefinition.Fields)
        {
            Assert.Equal(next, field.Offset);
            next += field.Size;
            if (field.Editable)
            {
                Assert.Equal(4, field.Size);
                Assert.True(field.TryEncode(field.Format(0), out int bits));
                Assert.Equal(0, bits);
            }
        }
        Assert.Equal(0x9AC, next);
        Assert.Equal("Bolt action", WaWWeaponDefinition.Field(0x5D4).Name);
        Assert.Equal("Head", WaWWeaponDefinition.Field(0x938).Name);
        Assert.Equal("Tank shell", WaWWeaponDefinition.Field(0x150).Format(11));
    }

    [Fact]
    public void SparseSlotsKeepNamesAndModeIsNotAnAnimation()
    {
        var zone = WeaponZone();
        var range = ReadWeapon(zone);
        var preview = Assert.IsType<WaWWeaponPreview>(range.WeaponPreview);
        Assert.Equal(zone.Length, range.EndOffset);
        Assert.Equal("rifle", range.Name);
        Assert.Equal("WEAPON_RIFLE", range.WeaponDisplayName);
        Assert.Equal("raise", Assert.Single(preview.Animations));
        Assert.Equal("raise", preview.FieldNames[0xD8]);
        Assert.Equal("mode", preview.FieldNames[0xDC]);
        Assert.Equal("fire", preview.FieldNames[0x1A0]);
        Assert.Equal("mounted", preview.FieldNames[0x274]);
        Assert.Equal("knife", preview.FieldNames[0x3CC]);
        Assert.Empty(preview.WorldModels);
        Assert.Equal("alt", preview.FieldNames[0x638]);
        Assert.Equal("ammo", preview.FieldNames[0x3F0]);
        Assert.Equal("ammo", preview.FieldNames[0x3F8]);
    }

    [Fact]
    public void EditsTouchOnlyRequestedWordsAndReparse()
    {
        var zone = WeaponZone();
        var before = zone.ToArray();
        var range = ReadWeapon(zone);
        var edits = new Dictionary<int, string>
        {
            [0x420] = "71", [0x448] = "95", [0x53C] = "1.5", [0x7F4] = "-2.25",
            [0x83C] = "-3", [0x60C] = "Yes", [0x158] = "Single shot", [0x914] = "22"
        };
        Assert.True(WaWWeaponDefinition.Apply(zone, range, edits));
        Assert.False(WaWWeaponDefinition.Apply(zone, range, edits));
        var header = WaWWeaponDefinition.Header(zone, ReadWeapon(zone));
        Assert.Equal(90, BinaryPrimitives.ReadInt32BigEndian(header[0x3EC..]));
        Assert.Equal(71, BinaryPrimitives.ReadInt32BigEndian(header[0x420..]));
        Assert.Equal(95, BinaryPrimitives.ReadInt32BigEndian(header[0x448..]));
        Assert.Equal(-2.25f, BinaryPrimitives.ReadSingleBigEndian(header[0x7F4..]));
        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(header[0x60C..]));
        foreach (int offset in edits.Keys)
            before.AsSpan(range.StartOffset + offset, 4).CopyTo(zone.AsSpan(range.StartOffset + offset));
        Assert.Equal(before, zone);
    }

    [Theory]
    [InlineData(0x3F0, "1")]
    [InlineData(0x638, "2")]
    [InlineData(0x898, "1")]
    [InlineData(0x424, "1")]
    [InlineData(0xE0, "7")]
    [InlineData(0x421, "1")]
    [InlineData(0x9AC, "1")]
    [InlineData(0x53C, "NaN")]
    [InlineData(0x83C, "1e50")]
    [InlineData(0x408, "-1")]
    [InlineData(0x5D4, "2")]
    public void InvalidBatchLeavesZoneUntouched(int offset, string value)
    {
        var zone = WeaponZone();
        var range = ReadWeapon(zone);
        var before = zone.ToArray();
        var edits = new Dictionary<int, string> { [0x420] = "123", [offset] = value };
        Assert.Throws<InvalidDataException>(() => WaWWeaponDefinition.Apply(zone, range, edits));
        Assert.Equal(before, zone);
    }

    [Fact]
    public void RefusesUnverifiedOrExternalBodies()
    {
        var zone = WeaponZone();
        var range = ReadWeapon(zone);
        var edits = new Dictionary<int, string> { [0x420] = "1" };
        foreach (var bad in new[] { range with { TypeId = 0 }, range with { Name = ",external" },
                     range with { WeaponPreview = null }, range with { EndOffset = range.StartOffset + 10 } })
            Assert.Throws<InvalidDataException>(() => WaWWeaponDefinition.Apply(zone, bad, edits));
    }

    private static WaWAssetRange ReadWeapon(byte[] zone) => Assert.Single(
        WaWStringReferences.Create(zone, false, [], collectAssetRanges: true, collectNamedAssets: true).AssetRanges);

    private static byte[] WeaponZone()
    {
        static void Word(byte[] bytes, int offset, uint value) =>
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
        var prefix = new byte[0x3C];
        Word(prefix, 0x18, 0x1000);
        Word(prefix, 0x2C, 1);
        Word(prefix, 0x30, uint.MaxValue);
        Word(prefix, 0x34, 0x1A);
        Word(prefix, 0x38, uint.MaxValue);
        var header = new byte[0x9AC];
        foreach (int offset in new[] { 0, 4, 0xD8, 0xDC, 0x1A0, 0x274, 0x3CC, 0x3F0, 0x638 })
            Word(header, offset, uint.MaxValue);
        Word(header, 0x3EC, 90);
        Word(header, 0x420, 40);
        // Clip name aliases the ammo string in block 4. The sound wrapper is 4-byte aligned.
        Word(header, 0x3F8, 0x80000040);
        var knife = new byte[0xD4];
        Word(knife, 0, uint.MaxValue);
        return [.. prefix, .. header, .. "rifle\0WEAPON_RIFLE\0raise\0mode\0"u8,
            255, 255, 255, 255, .. "fire\0mounted\0"u8, .. knife, .. "knife\0ammo\0alt\0"u8];
    }
}
