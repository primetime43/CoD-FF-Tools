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
        var links = preview.Links().ToList();
        Assert.DoesNotContain(links, link => link.Name == "mode" || link.Name == "ammo");
        Assert.Contains(links, link => link.Slot == "Alternate weapon" && link.Name == "alt");
        Assert.Contains(links, link => link.Slot == "Knife model" && link.Name == "knife");
        Assert.Contains(links, link => link.Slot == "ADS down" && link.Name == "raise");
    }

    [Fact]
    public void FloatDamageAndEnumEditsUseTypedWords()
    {
        var zone = WeaponZone();
        var range = ReadWeapon(zone);
        Assert.True(WaWWeaponDefinition.Apply(zone, range, new Dictionary<int, string>
        {
            [0x424] = "1", [0x428] = "100", [0x684] = "Fire", [0x3E8] = "Belt-fed", [0x15C] = "DP28"
        }));
        var header = WaWWeaponDefinition.Header(zone, ReadWeapon(zone));
        Assert.Equal(0x3F800000, BinaryPrimitives.ReadInt32BigEndian(header[0x424..]));
        Assert.Equal(0x42C80000, BinaryPrimitives.ReadInt32BigEndian(header[0x428..]));
        Assert.Equal(7, BinaryPrimitives.ReadInt32BigEndian(header[0x684..]));
        Assert.Equal(5, BinaryPrimitives.ReadInt32BigEndian(header[0x3E8..]));
        Assert.Equal(3, BinaryPrimitives.ReadInt32BigEndian(header[0x15C..]));
        Assert.Equal("15", WaWWeaponDefinition.Field(0x15C).Format(15));
    }

    [Fact]
    public void CurveKnotAliasesUseBlockFourAndStayInsideTheirArray()
    {
        // The block contains an eight-byte pool record, "gun\0" and "aim\0".
        var data = new byte[16];
        BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(4), 1);
        BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(8), 0.75f);
        BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(12), 0.125f);
        var zone = TablesZone([(0x880, uint.MaxValue), (0x888, uint.MaxValue), (0x890, 0x80000011),
            (0x898, 2)], [.. "aim\0"u8, .. data]);
        var curves = ReadWeapon(zone).WeaponPreview!.Accuracy;
        Assert.Equal(2, curves.Count);
        Assert.Equal("aim", curves[0].Name);
        Assert.False(curves[0].Original);
        Assert.True(curves[1].Original);
        Assert.True(curves.All(c => c.Resolved && c.FileOffset == zone.Length - 16));
        Assert.Equal(new WaWAccuracyPoint(0.75f, 0.125f), curves[1].Points[1]);
        BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(0x3C + 0x890), 0x80000015);
        var missing = ReadWeapon(zone).WeaponPreview!.Accuracy[1];
        Assert.False(missing.Resolved);
        Assert.Empty(missing.Points);
        Assert.Empty(WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true).AssetRanges);
    }

    [Fact]
    public void FlameTablesDecodeFloatsAndWrappedSoundsIncludingSharedTables()
    {
        var data = new byte[0x1DC];
        BinaryPrimitives.WriteSingleBigEndian(data, -3.25f);
        BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(420), 0.75f);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(424), uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(464), uint.MaxValue);
        var zone = TablesZone([(0x99C, uint.MaxValue), (0x9A0, 0x8000000D)],
            [.. data, .. "fire\0"u8, 255, 255, 255, 255, .. "ignite\0"u8]);
        var tables = ReadWeapon(zone).WeaponPreview!.FlameTables;
        Assert.Equal(2, tables.Count);
        Assert.True(tables[0].FirstPerson);
        Assert.False(tables[1].FirstPerson);
        Assert.Equal(tables[0].FileOffset, tables[1].FileOffset);
        Assert.Equal("fire", tables[1].Name);
        Assert.Equal(106, tables[0].Values.Count);
        Assert.Equal(-3.25f, tables[0].Values[0]);
        Assert.Equal(0.75f, tables[1].Values[^1]);
        Assert.Equal("ignite", tables[1].Sounds[1]);
        Assert.Empty(WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true).AssetRanges);
    }

    [Fact]
    public void BounceSoundsRetainTheirSurfaceSlotsAndSharedWrapperNames()
    {
        var sounds = new byte[31 * 4];
        BinaryPrimitives.WriteUInt32BigEndian(sounds.AsSpan(8), uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(sounds.AsSpan(120), 0x80000089);
        var zone = TablesZone([(0x270, uint.MaxValue)], [.. sounds, 255, 255, 255, 255, .. "bounce\0"u8]);
        var slots = ReadWeapon(zone).WeaponPreview!.BounceSounds;
        Assert.Equal(2, slots.Count);
        Assert.Equal("bounce", slots[2]);
        Assert.Equal("bounce", slots[30]);
    }

    private static byte[] TablesZone((int Offset, uint Value)[] fields, byte[] data)
    {
        var zone = WeaponZone()[..0x3C];
        var header = new byte[0x9AC];
        BinaryPrimitives.WriteUInt32BigEndian(header, uint.MaxValue);
        foreach (var field in fields)
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(field.Offset), field.Value);
        return [.. zone, .. header, .. "gun\0"u8, .. data];
    }

    private static WaWWeaponTableEditor EditTables(byte[] zone, int blockSize, out WaWAssetRange weapon)
    {
        BinaryPrimitives.WriteInt32BigEndian(zone, zone.Length - 0x24);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(8), 0x10B0);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(0x18), blockSize);
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        Assert.DoesNotContain(structure.Issues, i => i.Severity != WaWValidationSeverity.Warning);
        weapon = Assert.Single(references!.AssetRanges);
        return new(zone, weapon, references.AssetRanges, structure);
    }

    [Fact]
    public void SharedCurvesAndFlamesUseOneDraftAndReopenWithHeaderChanges()
    {
        var zone = TablesZone([(0x888, uint.MaxValue), (0x890, 0x8000000D), (0x898, 2),
            (0x99C, uint.MaxValue), (0x9A0, 0x8000001D)], new byte[16 + WaWFlameTable.Size]);
        var editor = EditTables(zone, 28 + WaWFlameTable.Size, out var weapon);
        var original = zone.ToArray();
        int point = weapon.WeaponPreview!.Accuracy[0].FileOffset + 12;
        int flame = weapon.WeaponPreview.FlameTables[0].FileOffset + 420;
        Assert.All(editor.Fields, field => Assert.Equal(2, field.Uses.Count));
        Assert.Equal(212, editor.Fields.Count(f => f.Kind == WaWWeaponTableKind.Flame));
        editor.Set(point, "0.25");
        editor.Set(point, "0.5");
        editor.Set(flame, "-2.75");
        Assert.Equal(2, editor.Count);
        Assert.Equal(original, zone);
        Assert.Throws<InvalidDataException>(() => editor.Set(point, "NaN"));
        Assert.Throws<InvalidDataException>(() => editor.Set(flame, "1e100"));
        Assert.Throws<InvalidDataException>(() => editor.Set(flame + 4, "name"));
        Assert.Throws<InvalidDataException>(() => editor.Set(point + 1, "8"));
        var header = new Dictionary<int, string> { [0x420] = "66" };
        var result = WaWWeaponLinkEditor.Apply(zone, weapon, header, null, editor, out _);
        var updated = Assert.Single(result.AssetRanges);
        Assert.All(updated.WeaponPreview!.Accuracy, c => Assert.Equal(0.5f, c.Points[1].Y));
        Assert.All(updated.WeaponPreview.FlameTables, f => Assert.Equal(-2.75f, f.Values[^1]));
        using var dir = new TempDir();
        var plan = new WaWPs3SavePlan(dir.Write("before.zone", original), WaWPs3Validator.VerifyStructure(original).Catalog,
            new Dictionary<int, byte[]>());
        foreach (int offset in new[] { point, flame, weapon.StartOffset + 0x420 })
            plan.ExpectBytes(offset, zone.AsSpan(offset, 4));
        plan.ExpectWeaponLinks(updated);
        Assert.Equal(1, WaWPs3VerifiedSave.Save(zone, Path.Combine(dir.Path, "test.zone"), Path.Combine(dir.Path, "test.ff"), plan));
        var saved = zone.ToArray();
        Assert.Throws<InvalidDataException>(() => WaWWeaponLinkEditor.Apply(zone, weapon, header, null, editor, out _));
        Assert.Equal(saved, zone);
        var reverse = EditTables(zone, 28 + WaWFlameTable.Size, out updated);
        reverse.Set(point, "0");
        reverse.Set(flame, "0");
        header[0x420] = "0";
        WaWWeaponLinkEditor.Apply(zone, updated, header, null, reverse, out _);
        Assert.Equal(original, zone);
    }

    [Fact]
    public void BounceSlotsReuseOnlyEarlierWrappersAndProtectSharedNames()
    {
        var table = new byte[31 * 4];
        BinaryPrimitives.WriteUInt32BigEndian(table, uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(4), uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(8), 0x80000089);
        var zone = TablesZone([(0x270, uint.MaxValue)], [.. table, 255, 255, 255, 255, .. "one\0"u8,
            255, 255, 255, 255, .. "two\0"u8]);
        var editor = EditTables(zone, 152, out var weapon);
        int first = weapon.WeaponPreview!.BounceOffset;
        Assert.Throws<InvalidDataException>(() => editor.Set(first, "two"));
        Assert.Throws<InvalidDataException>(() => editor.Set(first + 4, "invalid"));
        editor.Set(first + 8, "two");
        var before = zone.ToArray();
        var fields = new Dictionary<int, string> { [0x420] = "-1" };
        Assert.Throws<InvalidDataException>(() => WaWWeaponLinkEditor.Apply(zone, weapon, fields, null, editor, out _));
        Assert.Equal(before, zone);
        fields.Clear();
        WaWWeaponLinkEditor.Apply(zone, weapon, fields, null, editor, out _);
        Assert.Equal("two", ReadWeapon(zone).WeaponPreview!.BounceSounds[2]);
        BinaryPrimitives.WriteUInt32BigEndian(before.AsSpan(first + 8), 0x80000091);
        Assert.Equal(before, zone);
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
    [InlineData(0x424, "NaN")]
    [InlineData(0x684, "9")]
    [InlineData(0x3E8, "Unknown")]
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
