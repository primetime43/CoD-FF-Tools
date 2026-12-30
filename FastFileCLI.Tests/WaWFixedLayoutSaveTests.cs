using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWFixedLayoutSaveTests
{
    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void UnsupportedTailKeepsTheVerifiedPrefixReadOnly(Platform platform)
    {
        using var dir = new TempDir();
        bool xbox = platform == Platform.Xbox360, pc = platform == Platform.PC, wii = platform == Platform.Wii;
        var data = new ZoneBuilder(GameVersion.WaW, "patch", platform.ToString())
            .AddRawFile(new RawFile("test.cfg", "old"u8.ToArray())).Build();
        var footer = ZoneAssetCatalog.FromZone(data, GameVersion.WaW, xbox, pc, wii).Entries[^1];
        Assert.True(footer.IsZoneFooter);
        data[footer.PoolOffset + (pc ? 0 : 3)] = xbox ? (byte)CoD5AssetTypeXbox360.gfx_map : (byte)CoD5AssetTypePC.gfx_map;
        var catalog = ZoneAssetCatalog.FromZone(data, GameVersion.WaW, xbox, pc, wii);
        var first = catalog.Entries[0];
        Assert.True(first.Verified);
        Assert.False(first.Editable);
        Assert.False(catalog.Entries[^1].Verified);
        Assert.False(WaWFixedLayoutSave.Supports(catalog, platform));
        string zone = dir.Write("patch.zone", data);
        Assert.Throws<InvalidDataException>(() => WaWFixedLayoutSave.Save(data, platform, zone, null,
            new Dictionary<int, byte[]> { [first.Body!.StartOffset] = "new"u8.ToArray() },
            new Dictionary<int, string>(), []));
        Assert.Equal(data, File.ReadAllBytes(zone));
    }

    [Fact]
    public void FailedContainerCommitRestoresWorkingZone()
    {
        using var dir = new TempDir();
        var data = new ZoneBuilder(GameVersion.WaW, "patch", "PC")
            .AddRawFile(new RawFile("test.cfg", "old"u8.ToArray())).Build();
        string zone = dir.Write("patch.zone", data);
        string blocked = Directory.CreateDirectory(Path.Combine(dir.Path, "blocked.ff")).FullName;
        int header = ZoneAssetCatalog.FromZone(data, GameVersion.WaW, false, true, false)
            .Entries.First(e => e.DisplayName == "test.cfg").Body!.StartOffset;
        var error = Record.Exception(() => WaWFixedLayoutSave.Save(data, Platform.PC, zone, blocked,
            new Dictionary<int, byte[]> { [header] = "new"u8.ToArray() }, new Dictionary<int, string>(), []));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.Equal(data, File.ReadAllBytes(zone));
        Assert.Single(Directory.GetFiles(dir.Path));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void MismatchedPayloadAndNonzeroTrailingDataDoNotReplaceExistingFiles(Platform platform)
    {
        using var dir = new TempDir();
        var data = new ZoneBuilder(GameVersion.WaW, "patch", platform.ToString())
            .AddRawFile(new RawFile("test.cfg", "old"u8.ToArray())).Build();
        string zone = dir.Write("patch.zone", data);
        string ff = dir.Write("patch.ff", [1, 2, 3]);
        void Reject(byte[] source) => Assert.Throws<InvalidDataException>(() => WaWFixedLayoutSave.Save(
            source, platform, zone, ff, new Dictionary<int, byte[]>(), new Dictionary<int, string>(), []));
        Reject([.. data, 1]);
        var invalid = (byte[])data.Clone();
        invalid[0] ^= 1;
        Reject(invalid);
        Assert.Equal(data, File.ReadAllBytes(zone));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(ff));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void ReopenedRawAndLocalizedEditsOnlyChangeTheirAllocations(Platform platform)
    {
        using var dir = new TempDir();
        byte[] source = new ZoneBuilder(GameVersion.WaW, "patch_mp", platform.ToString())
            .AddLocalizedEntry(new LocalizedEntry("TITLE", "Level"))
            .AddRawFile(new RawFile("maps/main.gsc", "start(){}"u8.ToArray()))
            .AddRawFile(new RawFile("binary.bin", [0, 255, 128]))
            .Build();
        var catalog = ZoneAssetCatalog.FromZone(source, GameVersion.WaW, platform == Platform.Xbox360,
            platform == Platform.PC, platform == Platform.Wii);
        var script = RawFileScanner.ReadVerified(source, catalog, GameVersion.WaW, platform == Platform.PC)
            .Single(r => r.Name == "maps/main.gsc");
        int text = catalog.Entries.Single(e => e.TypeName == "localize").Body!.StartOffset;
        byte[] expected = (byte[])source.Clone();
        "Map  "u8.CopyTo(expected.AsSpan(text + 8));
        expected.AsSpan(script.DataOffset, script.DataSize).Clear();
        "go(){}"u8.CopyTo(expected.AsSpan(script.DataOffset));
        string zone = dir.Write("patch.zone", source), ff = Path.Combine(dir.Path, "patch.ff");
        Assert.Equal(catalog.Total.Total, WaWFixedLayoutSave.Save(source, platform, zone, ff,
            new Dictionary<int, byte[]> { [script.HeaderOffset] = "go(){}"u8.ToArray() },
            new Dictionary<int, string> { [text] = "Map" }, []));
        Assert.Equal(expected, File.ReadAllBytes(zone));
        Assert.NotEqual(expected, source);
        string reopened = Path.Combine(dir.Path, "reopened.zone");
        FastFileProcessor.Decompress(ff, reopened);
        Assert.Equal(expected, File.ReadAllBytes(reopened));
        var prior = File.ReadAllBytes(ff);
        Assert.Throws<InvalidDataException>(() => WaWFixedLayoutSave.Save(expected, platform, zone, ff,
            new Dictionary<int, byte[]> { [script.HeaderOffset] = new byte[script.DataSize + 1] },
            new Dictionary<int, string>(), []));
        Assert.Equal(prior, File.ReadAllBytes(ff));
        Assert.Equal(expected, File.ReadAllBytes(zone));
        WaWFixedLayoutSave.Save(expected, platform, zone, ff,
            new Dictionary<int, byte[]> { [script.HeaderOffset] = script.Data },
            new Dictionary<int, string> { [text] = "Level" }, []);
        FastFileProcessor.Decompress(ff, reopened);
        Assert.Equal(source, File.ReadAllBytes(reopened));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void SharedSoundArraysAndReferencesAreReadOnly(Platform platform)
    {
        bool pc = platform == Platform.PC, wii = platform == Platform.Wii, xbox = platform == Platform.Xbox360;
        int pool = wii ? 56 : 52, start = pool + 16, alias = start + 16, end = alias + (wii ? 0x74 : 0xB8);
        var data = new byte[end + 16];
        void Word(int p, uint value)
        {
            if (pc) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(p), value);
            else BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(p), value);
        }
        Word(0x18, 4096);
        Word(pool - 8, 2);
        Word(pool - 4, uint.MaxValue);
        for (int i = 0; i < 2; i++)
        {
            Word(pool + i * 8, xbox ? (uint)CoD5AssetTypeXbox360.sound : (uint)CoD5AssetTypePC.sound);
            Word(pool + i * 8 + 4, uint.MaxValue);
        }
        Word(start, uint.MaxValue);
        Word(start + 4, uint.MaxValue);
        Word(start + 8, 1);
        "one\0"u8.CopyTo(data.AsSpan(start + 12));
        Word(end, uint.MaxValue);
        Word(end + 4, 0x80000015);
        Word(end + 8, 1);
        "two\0"u8.CopyTo(data.AsSpan(end + 12));
        ZoneAssetCatalog Read() => ZoneAssetCatalog.FromZone(data, GameVersion.WaW, xbox, pc, wii);
        var shared = Read();
        Assert.Equal(2, shared.Total.Verified);
        Assert.Equal(0, shared.Total.Editable);
        Word(end + 4, 0);
        Word(end + 8, 0);
        Assert.True(Read().Entries[0].Editable);
        data[start + 12] = (byte)',';
        Assert.Equal(0, Read().Total.Editable);
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void AnimationTimingRoundTripsOnlyTheTwoNativeWords(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC, wii = platform == Platform.Wii, xbox = platform == Platform.Xbox360;
        int pool = wii ? 56 : 52, start = pool + 8, name = start + (pc ? 0x58 : 0x5C);
        int timing = start + (pc ? 0x28 : 0x2C);
        var data = new byte[name + 7];
        void Word(int offset, uint value)
        {
            if (pc) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
            else BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
        }
        Word(0, (uint)(data.Length - pool + 16));
        Word(0x18, 15); // pool, name, one bone ID and one untranslated bone index
        Word(pool - 8, 1);
        Word(pool - 4, uint.MaxValue);
        Word(pool, xbox ? (uint)CoD5AssetTypeXbox360.xanim : (uint)CoD5AssetTypePC.xanim);
        Word(pool + 4, uint.MaxValue);
        Word(start, uint.MaxValue);
        data[start + (pc ? 4 : 5)] = 1;
        data[start + (pc ? 14 : 15)] = 60;
        data[start + 0x12] = 1;
        data[start + (pc ? 0x1A : 0x1C)] = 1;
        data[start + (pc ? 0x1B : 0x1D)] = 1;
        Word(timing, BitConverter.SingleToUInt32Bits(30));
        Word(timing + 4, BitConverter.SingleToUInt32Bits(.5f));
        Word(timing + 8, uint.MaxValue);
        Word(timing + 12, uint.MaxValue);
        "run\0"u8.CopyTo(data.AsSpan(name));

        List<WaWAssetRange> ranges = [];
        if (xbox)
        {
            ZoneAssetCatalog.ReadWaWXbox360(data, pool, 1, out var walk);
            ranges.AddRange(walk!.AssetRanges);
        }
        else ZoneAssetCatalog.FromTable(data, pool, 1, GameVersion.WaW, false, pc, wii, inlineModels: ranges);
        var clip = Assert.Single(ranges).Animation!;
        Assert.Equal(pc ? 9 : 11, clip.TrackGroupCounts.Count);
        Assert.Equal(2, clip.Duration);
        var pose = Assert.IsType<WaWXAnimPose>(clip.DecodePose(data, out _));
        Assert.Equal(System.Numerics.Quaternion.Identity, pose.SampleBone(0, 30).Rotation);
        string zone = dir.Write("clip.zone", data), ff = Path.Combine(dir.Path, "clip.ff");
        string reopened = Path.Combine(dir.Path, "reopened.zone");
        int Save(byte[] source, params WaWFixedAnimationEdit[] edits) => WaWFixedLayoutSave.Save(source, platform, zone, ff,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [], animations: edits);
        var change = new WaWFixedAnimationEdit(pool, start, 45);
        var original = data.ToArray();
        Assert.Equal(1, Save(data, change));
        Assert.Equal(original, data);
        FastFileProcessor.Decompress(ff, reopened);
        Word(timing, BitConverter.SingleToUInt32Bits(45));
        Word(timing + 4, BitConverter.SingleToUInt32Bits(.75f));
        Assert.Equal(data, File.ReadAllBytes(reopened));
        Assert.Equal(1, Save(data, change with { Rate = 30 }));
        FastFileProcessor.Decompress(ff, reopened);
        Assert.Equal(original, File.ReadAllBytes(reopened));

        Assert.Throws<InvalidDataException>(() => Save(data, change, change));
        Assert.Throws<InvalidDataException>(() => Save(data, change with { Pool = pool + 8 }));
        foreach (float invalid in new[] { 0, -1, float.NaN, float.PositiveInfinity, float.Epsilon })
            Assert.Throws<InvalidDataException>(() => Save(data, change with { Rate = invalid }));
        data[name] = (byte)',';
        Assert.Throws<InvalidDataException>(() => Save(data, change));
        data[name] = (byte)'r';
        Word(timing + 4, BitConverter.SingleToUInt32Bits(.5f));
        Assert.Throws<InvalidDataException>(() => Save(data, change));
        Assert.Equal(original, File.ReadAllBytes(zone));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void SoundMixEditsOnlyTheSelectedNativeVariantAndRoundTrips(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC, wii = platform == Platform.Wii, xbox = platform == Platform.Xbox360;
        int pool = wii ? 56 : 52, start = pool + 8, stride = wii ? 0x74 : 0xB8;
        int first = start + 16, second = first + stride;
        var data = new byte[second + stride];
        void Word(int offset, uint value)
        {
            if (pc) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
            else BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
        }
        Word(0, (uint)(data.Length - pool + 16));
        Word(0x18, (uint)(12 + 2 * stride));
        Word(pool - 8, 1);
        Word(pool - 4, uint.MaxValue);
        Word(pool, xbox ? (uint)CoD5AssetTypeXbox360.sound : (uint)CoD5AssetTypePC.sound);
        Word(pool + 4, uint.MaxValue);
        Word(start, uint.MaxValue);
        Word(start + 4, uint.MaxValue);
        Word(start + 8, 2);
        "snd\0"u8.CopyTo(data.AsSpan(start + 12));
        foreach (int row in new[] { first, second })
        {
            if (wii)
            {
                Word(row + 30, 0x10001000);
                data[row + 0x22] = 0xA5;
            }
            else
            {
                Word(row + 36, 0x3F800000);
                Word(row + 40, 0x3F800000);
                Word(row + 0x48, 0xAABBCCDD);
            }
        }

        WaWSoundAlias ReadVariant(byte[] bytes)
        {
            List<WaWAssetRange> ranges = [];
            ZoneAssetCatalog catalog;
            if (xbox)
            {
                catalog = ZoneAssetCatalog.ReadWaWXbox360(bytes, pool, 1, out var walk);
                ranges.AddRange(walk!.AssetRanges);
            }
            else catalog = ZoneAssetCatalog.FromTable(bytes, pool, 1, GameVersion.WaW, false, pc, wii, inlineModels: ranges);
            Assert.True(Assert.Single(catalog.Entries).Editable);
            return Assert.Single(ranges).Sound!.Aliases[1];
        }
        var original = ReadVariant(data);
        Assert.Equal(second, original.Offset);
        Assert.Equal(1, original.PitchMin);
        string zone = dir.Write("mix.zone", data), ff = Path.Combine(dir.Path, "mix.ff");
        string reopened = Path.Combine(dir.Path, "reopened.zone");
        int Save(byte[] source, params WaWFixedSoundEdit[] edits) => WaWFixedLayoutSave.Save(source, platform, zone, ff,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [], sounds: edits);
        var mix = new WaWSoundMix(.95f, 1, .9f, 1.25f, 120, 600, wii ? 0 : .5f, wii ? 0 : .25f);
        var change = new WaWFixedSoundEdit(pool, start, 1, second, mix);
        Assert.Equal(1, Save(data, change));
        FastFileProcessor.Decompress(ff, reopened);
        byte[] changed = File.ReadAllBytes(reopened);
        Assert.Equal(data[..second], changed[..second]);
        Assert.Equal(wii ? mix with { VolumeMin = 31129 / 32768f, PitchMin = 3686 / 4096f } : mix, ReadVariant(changed).Mix);
        if (wii)
        {
            Assert.Equal(0xA5, changed[second + 0x22]);
            Assert.Equal(31129, BinaryPrimitives.ReadUInt16BigEndian(changed.AsSpan(second + 26)));
            Assert.Equal(5120, BinaryPrimitives.ReadUInt16BigEndian(changed.AsSpan(second + 32)));
            Assert.Equal(data[(second + 44)..], changed[(second + 44)..]);
        }
        else
        {
            Assert.Equal(0xAABBCCDDu, FastFileConstants.ReadUInt32(changed, second + 0x48, pc));
            Assert.Equal(BitConverter.SingleToUInt32Bits(.95f), FastFileConstants.ReadUInt32(changed, second + 28, pc));
            Assert.Equal(data[(second + 104)..], changed[(second + 104)..]);
        }

        var previous = File.ReadAllBytes(ff);
        foreach (var invalid in new[] { change with { Pool = pool + 8 }, change with { Header = start + 1 },
            change with { Variant = -1 }, change with { Variant = 0 }, change with { AliasOffset = first },
            change with { Mix = mix with { VolumeMin = float.NaN } }, change with { Mix = mix with { PitchMin = 0 } },
            change with { Mix = mix with { DistanceMax = 99 } }, change with { Mix = mix with { Probability = 1.5f } } })
            Assert.Throws<InvalidDataException>(() => Save(changed, invalid));
        if (wii)
            foreach (var bad in new[] { mix with { PitchMax = 16 }, mix with { PitchMin = .0001f }, mix with { ReverbSend = .5f } })
                Assert.Throws<InvalidDataException>(() => Save(changed, change with { Mix = bad }));
        Assert.Throws<InvalidDataException>(() => Save(changed, change, change));
        Assert.Equal(previous, File.ReadAllBytes(ff));
        Assert.Equal(changed, File.ReadAllBytes(zone));
        Save(changed, change with { Mix = original.Mix });
        FastFileProcessor.Decompress(ff, reopened);
        Assert.Equal(data, File.ReadAllBytes(reopened));
    }

    private static (byte[] Data, int Pool, int Start, WaWAssetRange Range) WeaponZone(Platform platform)
    {
        bool pc = platform == Platform.PC, wii = platform == Platform.Wii, xbox = platform == Platform.Xbox360;
        int pool = wii ? 56 : 52, start = pool + 8, size = wii ? 0xAE0 : 0x9AC;
        var data = new byte[start + size + 8];
        void Word(int offset, uint value)
        {
            if (pc) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
            else BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
        }
        Word(0, (uint)(data.Length - pool + 16));
        Word(0x18, 16);
        Word(pool - 8, 1);
        Word(pool - 4, uint.MaxValue);
        Word(pool, xbox ? (uint)CoD5AssetTypeXbox360.weapon : (uint)CoD5AssetTypePC.weapon);
        Word(pool + 4, uint.MaxValue);
        Word(start, uint.MaxValue);
        Word(start + 4, uint.MaxValue);
        Word(start + WaWWeaponDefinition.Damage, 42);
        "gun\0GUN\0"u8.CopyTo(data.AsSpan(start + size));
        if (wii) data[start + size - 1] = 17;
        var ranges = new List<WaWAssetRange>();
        ZoneAssetCatalog catalog;
        if (xbox)
        {
            catalog = ZoneAssetCatalog.ReadWaWXbox360(data, pool, 1, out var walk);
            ranges.AddRange(walk!.AssetRanges);
        }
        else catalog = ZoneAssetCatalog.FromTable(data, pool, 1, GameVersion.WaW, false, pc, wii, inlineModels: ranges);
        Assert.True(Assert.Single(catalog.Entries).Editable);
        var range = Assert.Single(ranges);
        Assert.Equal(platform, range.WeaponPlatform);
        Assert.Equal("GUN", range.WeaponDisplayName);
        Assert.Equal(size, WaWWeaponDefinition.Header(data, range).Length);
        return (data, pool, start, range);
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void WeaponEditReopensWithNativeOrderAndRejectsNonScalarWrites(Platform platform)
    {
        using var dir = new TempDir();
        var (data, pool, start, range) = WeaponZone(platform);
        bool pc = platform == Platform.PC;
        const int damage = WaWWeaponDefinition.Damage;
        var expected = (byte[])data.Clone();
        Assert.Throws<InvalidDataException>(() => WaWWeaponDefinition.ApplyFixed(expected, range,
            new Dictionary<int, string> { [damage] = "513", [4] = "0" }));
        Assert.Equal(data, expected);
        Assert.True(WaWWeaponDefinition.ApplyFixed(expected, range, new Dictionary<int, string> { [damage] = "513" }));
        Assert.Equal(513u, FastFileConstants.ReadUInt32(expected, start + damage, pc));
        string zone = dir.Write("gun.zone", data), ff = Path.Combine(dir.Path, "gun.ff");
        int Save(byte[] source, params WaWFixedWeaponEdit[] edits) => WaWFixedLayoutSave.Save(source, platform, zone, ff,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [], weapons: edits);
        var edit = new WaWFixedWeaponEdit(pool, start, damage, 513);
        Assert.Equal(1, Save(data, edit));
        string reopened = Path.Combine(dir.Path, "reopened.zone");
        FastFileProcessor.Decompress(ff, reopened);
        Assert.Equal(expected, File.ReadAllBytes(reopened));
        byte[] previous = File.ReadAllBytes(ff);
        foreach (var invalid in new[] { edit with { Field = 4 }, edit with { Value = -1 },
            edit with { Header = start + 4 }, edit with { Pool = pool + 8 }, edit with { Field = 0x9AC }, edit })
            Assert.Throws<InvalidDataException>(() => Save(expected, edit, invalid));
        Assert.Equal(previous, File.ReadAllBytes(ff));
        Assert.Equal(expected, File.ReadAllBytes(zone));
        Save(expected, edit with { Value = 42 });
        FastFileProcessor.Decompress(ff, reopened);
        Assert.Equal(data, File.ReadAllBytes(reopened));
    }

    [Theory]
    [InlineData(Platform.Xbox360)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.PC)]
    public void NativeWeaponTablesRespectSharedSlotsAndValidateBeforePublishing(Platform platform)
    {
        using var dir = new TempDir();
        bool wii = platform == Platform.Wii, pc = platform == Platform.PC;
        var (prefix, pool, start, _) = WeaponZone(platform);
        int knots = prefix.Length, flame = knots + 16;
        var data = new byte[flame + (wii ? WaWFlameTable.Size : 0)];
        prefix.CopyTo(data, 0);
        void Word(int field, uint bits) => FastFileConstants.WriteUInt32(data, field, bits, pc);
        Word(0, (uint)(data.Length - pool + 16));
        Word(0x18, (uint)(data.Length - knots + 16));
        Word(start + 0x888, uint.MaxValue);
        Word(start + 0x890, 0x80000011); // Same points as the current curve
        Word(start + 0x898, 2);
        Word(start + 0x8A0, 2);
        Word(knots + 4, 0x3F800000);
        if (wii)
        {
            Word(start + 0x99C, uint.MaxValue);
            Word(start + 0x9A0, 0x80000021);
            Word(flame, 0x40000000);
        }

        WaWAssetRange Read(byte[] bytes)
        {
            if (platform == Platform.Xbox360)
            {
                ZoneAssetCatalog.ReadWaWXbox360(bytes, pool, 1, out var walk);
                return Assert.Single(walk!.AssetRanges);
            }
            var ranges = new List<WaWAssetRange>();
            ZoneAssetCatalog.FromTable(bytes, pool, 1, GameVersion.WaW, false, pc, wii, inlineModels: ranges);
            return Assert.Single(ranges);
        }

        var weapon = Read(data);
        var curves = weapon.WeaponPreview!.Accuracy;
        Assert.Equal(2, curves.Count);
        Assert.All(curves, c => { Assert.Equal(knots, c.FileOffset); Assert.Equal(1f, c.Points[0].Y); });
        var table = new WaWWeaponTableEditor(data, weapon, [weapon], null, true);
        Assert.All(table.Fields, f => Assert.Equal(2, f.Uses.Count));
        Assert.All(new WaWWeaponTableEditor(data, weapon, [weapon], null).Fields, f => Assert.False(f.Editable));
        var edit = new WaWFixedWeaponTableEdit(pool, 0x888, knots + 4, 0x3F800000, 0x3F000000);
        string zone = dir.Write("weapon.zone", data), ff = Path.Combine(dir.Path, "weapon.ff");
        void Save(params WaWFixedWeaponTableEdit[] changes) =>
            WaWFixedLayoutSave.Save(data, platform, zone, ff, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], weaponTables: changes);
        if (pc)
        {
            Assert.Throws<InvalidDataException>(() => table.Set(knots + 4, "0.5"));
            Assert.Throws<InvalidDataException>(() => Save(edit));
            return;
        }
        Word(start + 0x8A0, 1);
        Assert.Throws<InvalidDataException>(() => Save(edit));
        Word(start + 0x8A0, 2);
        Assert.Throws<InvalidDataException>(() => Save(edit, edit with { Parent = 0x890 }));
        Assert.Throws<InvalidDataException>(() => Save(edit with { Offset = knots + 5 }));
        Assert.Throws<InvalidDataException>(() => Save(edit with { Parent = 0x88C }));
        Assert.Throws<InvalidDataException>(() => Save(edit with { Pool = pool + 8 }));
        Assert.Throws<InvalidDataException>(() => Save(edit with { Before = 0 }));
        Assert.Throws<InvalidDataException>(() => Save(edit with { After = 0x7F800000 }));
        Assert.Throws<InvalidDataException>(() => Save(edit with { Offset = start + 0x888 }));
        Assert.Equal(data, File.ReadAllBytes(zone));
        Assert.False(File.Exists(ff));

        var valid = new List<WaWFixedWeaponTableEdit> { edit };
        table.Set(knots + 4, "0.5");
        if (wii)
        {
            valid.Add(new(pool, 0x9A0, flame, 0x40000000, 0xBF800000));
            table.Set(flame, "-1");
            Assert.Throws<InvalidDataException>(() => Save(valid[1] with { Offset = flame + 424, Before = 0 }));
        }
        var pending = data.ToArray();
        Assert.True(WaWWeaponDefinition.ApplyFixed(pending, weapon, new Dictionary<int, string>(), table, [weapon]));
        var live = new WaWWeaponTableEditor(pending, weapon, [weapon], null, true);
        Assert.All(live.Fields.Where(f => f.Offset == knots + 4), f => Assert.Equal("0.5", f.Value));
        Save(valid.ToArray());
        Assert.Equal(pending, File.ReadAllBytes(zone));
        WaWFixedLayoutSave.Save(pending, platform, zone, ff, new Dictionary<int, byte[]>(),
            new Dictionary<int, string>(), [], weaponTables: valid);
        string reopened = Path.Combine(dir.Path, "reopened.zone");
        FastFileProcessor.Decompress(ff, reopened);
        var result = Read(File.ReadAllBytes(reopened)).WeaponPreview!;
        Assert.All(result.Accuracy, curve => Assert.Equal(0.5f, curve.Points[0].Y));
        if (wii)
        {
            Assert.Equal(2, result.FlameTables.Count);
            Assert.All(result.FlameTables, t => Assert.Equal(-1f, t.Values[0]));
            Word(start + 0x890, 0x80000019); // Two points no longer fit in the array.
            Assert.Empty(Read(data).WeaponPreview!.Accuracy);
            Assert.Throws<InvalidDataException>(() => Save(edit));
            Assert.Equal(pending, File.ReadAllBytes(zone));
        }
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void WeaponLinksReuseEarlierStringAndAliasSlotsWithoutChangingTheirOwners(Platform platform)
    {
        bool pc = platform == Platform.PC;
        var (prefix, pool, h, _) = WeaponZone(platform);
        var data = new byte[prefix.Length + 28];
        prefix.CopyTo(data, 0);
        void Word(int at, uint value) => FastFileConstants.WriteUInt32(data, at, value, pc);
        Word(0, (uint)(data.Length - pool + 16));
        Word(0x18, 44);
        Word(8, WaWWeaponDefinition.HeaderSize);
        // Two animation names at block offsets 16 and 20, two sound wrappers
        // at 28 and 36. Only a pointer to an earlier binding is editable.
        Word(h + 0x54, uint.MaxValue);
        Word(h + 0x58, uint.MaxValue);
        Word(h + 0x5C, 0x80000011);
        Word(h + 0x60, uint.MaxValue);
        "one\0two\0end\0"u8.CopyTo(data.AsSpan(prefix.Length));
        Word(h + 0x184, uint.MaxValue);
        Word(h + 0x188, uint.MaxValue);
        Word(h + 0x18C, 0x8000001D);
        Word(prefix.Length + 12, uint.MaxValue);
        "tap\0"u8.CopyTo(data.AsSpan(prefix.Length + 16));
        Word(prefix.Length + 20, uint.MaxValue);
        "pop\0"u8.CopyTo(data.AsSpan(prefix.Length + 24));
        WaWAssetRange Read(byte[] source)
        {
            if (platform != Platform.Xbox360) return Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(source, platform));
            ZoneAssetCatalog.ReadVerifiedWaWXbox360(source, out var walk);
            return Assert.Single(walk.AssetRanges);
        }

        var weapon = Read(data);
        var options = WaWWeaponLinkEditor.Choices(data, weapon, [weapon]);
        Assert.Equal(2, options.Count);
        Assert.Equal("two", Assert.Single(options[0x5C]));
        Assert.Equal("pop", Assert.Single(options[0x18C]));
        var expected = data.ToArray();
        FastFileConstants.WriteUInt32(expected, h + 0x5C, 0x80000015, pc);
        FastFileConstants.WriteUInt32(expected, h + 0x18C, 0x80000025, pc);
        var working = data.ToArray();
        var changes = new Dictionary<int, string> { [0x5C] = "two", [0x18C] = "pop" };
        var result = Assert.Single(WaWFixedWeaponLinkEdit.Apply(working, weapon, changes, null, out var catalog));
        Assert.NotNull(catalog.Dependencies);
        Assert.Equal("two", result.WeaponPreview!.FieldNames[0x5C]);
        Assert.Equal("pop", result.WeaponPreview.FieldNames[0x18C]);
        Assert.Equal(expected, working);

        using var dir = new TempDir();
        string zone = dir.Write("test.zone", data), ff = Path.Combine(dir.Path, "test.ff");
        void Save(byte[] input, params WaWFixedWeaponLinkEdit[] edits) =>
            WaWFixedLayoutSave.Save(input, platform, zone, ff, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], weaponLinks: edits);
        var animation = new WaWFixedWeaponLinkEdit(pool, 0x5C, "one", "two");
        var sound = new WaWFixedWeaponLinkEdit(pool, 0x18C, "tap", "pop");
        foreach (var bad in new[] { sound with { Target = "two" }, sound with { Field = 0x184 },
            animation with { Target = "end" }, animation with { Original = "stale" },
            animation with { Field = 0x420 }, animation with { Pool = pool + 8 } })
            Assert.Throws<InvalidDataException>(() => Save(data, bad));
        Assert.Throws<InvalidDataException>(() => Save(data, animation, animation));
        Assert.False(File.Exists(ff));
        Assert.Equal(data, File.ReadAllBytes(zone));
        var badChanges = new Dictionary<int, string> { [0x5C] = "two", [0x18C] = "end" };
        var unchanged = data.ToArray();
        Assert.Throws<InvalidDataException>(() => WaWFixedWeaponLinkEdit.Apply(unchanged, weapon, badChanges, null, out _));
        Assert.Equal(data, unchanged);

        string opened = Path.Combine(dir.Path, "opened.zone");
        foreach (var input in new[] { data, working })
        {
            Save(input, animation, sound);
            FastFileProcessor.Decompress(ff, opened);
            Assert.Equal(expected, File.ReadAllBytes(opened));
        }
        Save(working, animation with { Original = "two", Target = "one" }, sound with { Original = "pop", Target = "tap" });
        Assert.Equal(data, File.ReadAllBytes(zone));
    }

    [Theory]
    [InlineData(Platform.Xbox360)]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void WeaponBindingsUseNativeScriptIdsAndOnlyPrivateSoundNames(Platform platform)
    {
        bool pc = platform == Platform.PC;
        var (prefix, header, start, _) = WeaponZone(platform);
        int pool = header + 28, h = start + 28, bounce = prefix.Length + 28, alias = bounce + 124;
        byte[] data = new byte[alias + 16];
        prefix.AsSpan(0, header).CopyTo(data);
        prefix.AsSpan(header).CopyTo(data.AsSpan(pool));
        void Word(int at, uint value) => FastFileConstants.WriteUInt32(data, at, value, pc);
        void Id(byte[] dest, int field, ushort id)
        {
            if (pc) BinaryPrimitives.WriteUInt16LittleEndian(dest.AsSpan(h + field), id);
            else BinaryPrimitives.WriteUInt16BigEndian(dest.AsSpan(h + field), id);
        }
        Word(0, (uint)(data.Length - header + 16));
        Word(8, WaWWeaponDefinition.HeaderSize);
        Word(0x18, 184);
        Word(header - 16, 4);
        Word(header - 12, uint.MaxValue);
        data.AsSpan(header + 4, 12).Fill(0xFF);
        "one\0two\0tag\0"u8.CopyTo(data.AsSpan(header + 16));
        Id(data, 0xE0, 3);
        Id(data, 0xF0, 1);
        Id(data, 0xF2, 2);
        Id(data, 0x118, 2);
        Word(h + 0x270, uint.MaxValue);
        Word(bounce, uint.MaxValue);
        Word(bounce + 4, uint.MaxValue);
        Word(bounce + 8, 0x800000A9); // First wrapper at block 4 + 168.
        Word(alias, uint.MaxValue);
        "tap\0"u8.CopyTo(data.AsSpan(alias + 4));
        Word(alias + 8, uint.MaxValue);
        "pop\0"u8.CopyTo(data.AsSpan(alias + 12));

        WaWAssetRange Read(byte[] source)
        {
            if (platform != Platform.Xbox360) return Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(source, platform));
            ZoneAssetCatalog.ReadVerifiedWaWXbox360(source, out var walk);
            return Assert.Single(walk.AssetRanges);
        }
        var weapon = Read(data);
        var tables = new WaWWeaponTableEditor(data, weapon, [weapon], null, true);
        Assert.Equal("two", Assert.Single(tables.Fields.Single(f => f.Parent == 0xF0).Choices));
        Assert.Throws<InvalidDataException>(() => tables.Set(h + 0xF0, "tag"));
        Assert.Throws<InvalidDataException>(() => tables.Set(h + 0x118, "one"));
        Assert.Throws<InvalidDataException>(() => tables.Set(bounce, "pop"));
        tables.Set(h + 0xF0, "two");
        tables.Set(bounce + 4, "tap");
        var expected = data.ToArray();
        Id(expected, 0xF0, 2);
        "tap"u8.CopyTo(expected.AsSpan(alias + 12));
        var working = data.ToArray();
        Assert.Throws<InvalidDataException>(() => WaWFixedWeaponLinkEdit.Apply(working, weapon,
            new Dictionary<int, string> { [0x420] = "invalid" }, tables, out _));
        Assert.Equal(data, working);
        var result = Assert.Single(WaWFixedWeaponLinkEdit.Apply(working, weapon, new Dictionary<int, string>(), tables, out _));
        Assert.Equal(expected, working);
        Assert.Equal("two", result.WeaponPreview!.FieldNames[0xF0]);
        Assert.Equal("tap", result.WeaponPreview.BounceSounds[1]);

        using var dir = new TempDir();
        string zone = dir.Write("test.zone", data), ff = Path.Combine(dir.Path, "test.ff");
        void Save(byte[] source, params WaWFixedWeaponLinkEdit[] changes) =>
            WaWFixedLayoutSave.Save(source, platform, zone, ff, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], weaponLinks: changes);
        var key = new WaWFixedWeaponLinkEdit(pool, 0xF0, "one", "two", 0);
        var sound = new WaWFixedWeaponLinkEdit(pool, 0x270, "pop", "tap", 1);
        Assert.Throws<InvalidDataException>(() => Save(data, key, key));
        Assert.Throws<InvalidDataException>(() => Save(data, key with { Target = "tag" }));
        Assert.Throws<InvalidDataException>(() => Save(data, sound with { BindingIndex = 3 }));
        Assert.Throws<InvalidDataException>(() => Save(data, sound with { Original = "stale" }));
        Assert.False(File.Exists(ff));
        foreach (var input in new[] { data, working })
        {
            Save(input, key, sound);
            var opened = Path.Combine(dir.Path, "opened.zone");
            FastFileProcessor.Decompress(ff, opened);
            Assert.Equal(expected, File.ReadAllBytes(opened));
        }
        Save(data, sound with { Original = "tap", Target = "pop", BindingIndex = 2 });
        Assert.Equal("pop", Read(File.ReadAllBytes(zone)).WeaponPreview!.BounceSounds[2]);

        // A direct XString can also share the second sound's name without sharing its wrapper.
        Word(h + 0x274, 0x800000B5);
        var shared = Read(data);
        var locked = new WaWWeaponTableEditor(data, shared, [shared], null, true);
        Assert.Throws<InvalidDataException>(() => locked.Set(bounce + 4, "tap"));
        Assert.Throws<InvalidDataException>(() => Save(data, sound));
    }

    [Theory]
    [InlineData(Platform.Xbox360)]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void WeaponScriptSwapUsesTheSameSnapshotAcrossOwners(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC;
        var (prefix, header, start, _) = WeaponZone(platform);
        int pool = header + 20, first = pool + 16, second = first + prefix.Length - start;
        var data = new byte[second + prefix.Length - start];
        prefix.AsSpan(0, header).CopyTo(data);
        void Word(int offset, uint value) => FastFileConstants.WriteUInt32(data, offset, value, pc);
        Word(0, (uint)(data.Length - header + 16));
        Word(8, WaWWeaponDefinition.HeaderSize);
        Word(0x18, 52);
        Word(header - 16, 3);
        Word(header - 12, uint.MaxValue);
        Word(header - 8, 2);
        data.AsSpan(header + 4, 8).Fill(0xFF);
        "one\0two\0"u8.CopyTo(data.AsSpan(header + 12));
        foreach (int slot in new[] { pool, pool + 8 })
            prefix.AsSpan(header, 8).CopyTo(data.AsSpan(slot));
        foreach (int weapon in new[] { first, second })
            prefix.AsSpan(start).CopyTo(data.AsSpan(weapon));
        "two\0TWO\0"u8.CopyTo(data.AsSpan(data.Length - 8));
        int lowByte = pc ? 0xE0 : 0xE1;
        data[first + lowByte] = 1;
        data[second + lowByte] = 2;
        string zone = dir.Write("swap.zone", data);
        var edits = new WaWFixedWeaponLinkEdit[] { new(pool, 0xE0, "one", "two", 0), new(pool + 8, 0xE0, "two", "one", 0) };
        WaWFixedLayoutSave.Save(data, platform, zone, null, new Dictionary<int, byte[]>(),
            new Dictionary<int, string>(), [], weaponLinks: edits);
        var expected = data.ToArray();
        expected[first + lowByte] = 2;
        expected[second + lowByte] = 1;
        Assert.Equal(expected, File.ReadAllBytes(zone));
    }

    [Fact]
    public void WiiWeaponCanReuseAPreviouslyLoadedNameOnlyAtItsExactAddress()
    {
        var (prefix, pool, _, _) = WeaponZone(Platform.Wii);
        var data = new byte[prefix.Length + 8 + WaWWeaponDefinition.WiiHeaderSize];
        prefix.AsSpan(0, pool + 8).CopyTo(data);
        prefix.AsSpan(pool + 8).CopyTo(data.AsSpan(pool + 16));
        void Word(int at, uint value) => FastFileConstants.WriteUInt32(data, at, value, false);
        Word(0, (uint)(data.Length - pool + 16));
        Word(0x18, 24);
        Word(pool - 8, 2);
        Word(pool + 8, (uint)CoD5AssetTypePC.weapon);
        Word(pool + 12, uint.MaxValue);
        Word(prefix.Length + 8, 0x80000015); // Reuse the first weapon's display name.
        var ranges = ZoneAssetCatalog.ReadWaWInlinePreviews(data, Platform.Wii, out var catalog);
        Assert.Equal("GUN", ranges[1].Name);
        Assert.Null(ranges[1].UnresolvedNamePointer);
        Assert.Equal("GUN", catalog.Entries[1].Body!.Name);
        Assert.True(catalog.Entries[1].Editable);
        Word(prefix.Length + 8, 0x80000016);
        ranges = ZoneAssetCatalog.ReadWaWInlinePreviews(data, Platform.Wii, out catalog);
        Assert.True(string.IsNullOrEmpty(ranges[1].Name));
        Assert.False(catalog.Entries[1].Editable);
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void PackedWeaponLinkFollowsEarlierRawFileResize(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC, xbox = platform == Platform.Xbox360;
        var (prefix, pool, old, _) = WeaponZone(platform);
        int raw = pool + 16, weapon = raw + 22;
        int names = weapon + prefix.Length - old;
        byte[] bytes = new byte[names + 8];
        prefix.AsSpan(0, pool).CopyTo(bytes);
        prefix.AsSpan(pool, 8).CopyTo(bytes.AsSpan(pool + 8));
        prefix.AsSpan(old).CopyTo(bytes.AsSpan(weapon));
        void Word(int at, uint value) => FastFileConstants.WriteUInt32(bytes, at, value, pc);
        Word(0, (uint)(bytes.Length - pool + 16));
        Word(8, platform == Platform.Wii ? 0xAE0u : 0x9ACu);
        Word(24, 42);
        Word(pool - 8, 2);
        Word(pool, xbox ? (uint)CoD5AssetTypeXbox360.rawfile : (uint)CoD5AssetTypePC.rawfile);
        foreach (int at in new[] { pool + 4, raw, raw + 8, weapon + 0x54, weapon + 0x58 }) Word(at, uint.MaxValue);
        Word(raw + 4, 3);
        "a.cfg\0abc\0"u8.CopyTo(bytes.AsSpan(raw + 12));
        "one\0two\0"u8.CopyTo(bytes.AsSpan(names));
        Word(weapon + 0x5C, 0x80000001 + 34);
        string path = dir.Write("weapon.zone", bytes);
        void Save(byte[] source, int size, string from, string to) =>
            WaWFixedLayoutSave.Save(source, platform, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], rawAllocations: new Dictionary<int, int> { [raw] = size },
                weaponLinks: [new(pool + 8, 0x5C, from, to)]);
        Save(bytes, 15, "one", "two");
        var grown = File.ReadAllBytes(path);
        Assert.Equal(bytes.Length + 12, grown.Length);
        Assert.Equal(0x80000001u + 38 + 12, FastFileConstants.ReadUInt32(grown, weapon + 0x5C + 12, pc));
        Save(grown, 3, "two", "one");
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(Platform.PC, 392)]
    [InlineData(Platform.Wii, 392)]
    [InlineData(Platform.Xbox360, 389)]
    public void EveryNativeScalarSurvivesApplySaveReopenAndReversal(Platform platform, int count)
    {
        using var dir = new TempDir();
        var (data, pool, start, range) = WeaponZone(platform);
        string zone = dir.Write("weapon.zone", data), ff = Path.Combine(dir.Path, "weapon.ff");
        var changes = new Dictionary<int, string>();
        var forward = new List<WaWFixedWeaponEdit>();
        var reverse = new List<WaWFixedWeaponEdit>();
        var expected = data.ToArray();
        bool pc = platform == Platform.PC;
        foreach (var field in WaWWeaponDefinition.Fields)
        {
            bool allowed = field.Editable && !(platform == Platform.Xbox360 && field.Offset is 0x5F0 or 0x5F4 or 0x62C);
            Assert.Equal(allowed, WaWWeaponDefinition.SupportsFixedField(field.Offset, platform));
            if (!allowed) continue;
            int original = field.ReadBits(WaWWeaponDefinition.Header(data, range), pc);
            (string text, int bits) = field.Kind switch
            {
                WaWWeaponKind.Float => ("-0.375", BitConverter.SingleToInt32Bits(-0.375f)),
                WaWWeaponKind.Signed => ("-6", -6),
                WaWWeaponKind.Choice => (field.Options![1], 1),
                WaWWeaponKind.Flag when platform == Platform.Wii && field.Offset is 0x5F0 or 0x5F4 or 0x62C =>
                    ("Yes", 0x01000000),
                WaWWeaponKind.Flag => ("Yes", 1),
                _ => ("513", 513)
            };
            Assert.Equal(text, field.Format(bits, platform));
            changes.Add(field.Offset, text);
            forward.Add(new(pool, start, field.Offset, bits));
            reverse.Add(new(pool, start, field.Offset, original));
            FastFileConstants.WriteUInt32(expected, start + field.Offset, unchecked((uint)bits), pc);
        }
        Assert.Equal(count, changes.Count);
        var working = data.ToArray();
        Assert.True(WaWWeaponDefinition.ApplyFixed(working, range, changes));
        Assert.Equal(expected, working);

        void Save(byte[] source, List<WaWFixedWeaponEdit> edits, byte[] wanted)
        {
            WaWFixedLayoutSave.Save(source, platform, zone, ff, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], weapons: edits);
            Assert.Equal(wanted, File.ReadAllBytes(zone));
            string reopened = Path.Combine(dir.Path, "reopened.zone");
            FastFileProcessor.Decompress(ff, reopened);
            Assert.Equal(wanted, File.ReadAllBytes(reopened));
        }
        Save(data, forward, expected);
        Save(expected, reverse, data);
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void NativeWeaponRejectsMalformedAndUnknownValuesAtomically(Platform platform)
    {
        using var dir = new TempDir();
        var (data, pool, start, range) = WeaponZone(platform);
        string zone = dir.Write("weapon.zone", data);
        var working = data.ToArray();
        foreach (var (field, text) in new[] { (0x504, "NaN"), (0x448, "-1"), (0x158, "unknown"), (0x5D4, "2") })
        {
            Assert.Throws<InvalidDataException>(() => WaWWeaponDefinition.ApplyFixed(working, range,
                new Dictionary<int, string> { [0x420] = "80", [field] = text }));
            Assert.Equal(data, working);
        }
        void Reject(int field, int value) =>
            Assert.Throws<InvalidDataException>(() => WaWFixedLayoutSave.Save(working, platform, zone, null,
                new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [],
                weapons: [new(pool, start, 0x420, 80), new(pool, start, field, value)]));
        Reject(0x504, BitConverter.SingleToInt32Bits(float.PositiveInfinity));
        Reject(0x158, 5);
        Reject(0x5D4, 2);
        Reject(0x5F0, platform == Platform.PC ? 0x01000000 : 1);
        Reject(0x90C, 0);
        Reject(0x898, 2);
        Reject(0x408, -1);
        FastFileConstants.WriteUInt32(working, start + 0x158, 42, platform == Platform.PC);
        Reject(0x158, 1);
        Assert.Throws<InvalidDataException>(() => WaWWeaponDefinition.ApplyFixed(working, range,
            new Dictionary<int, string> { [0x158] = "Single shot" }));
        Assert.Equal(data, File.ReadAllBytes(zone));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void OnlyFinalInlineRawFilesResizeWithoutAnExactBlockWalk(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC;
        int pool = pc ? 52 : 56;
        int first = pool + 24;
        int material = first + 22;
        int last = material + (pc ? 0x70 : 0x60) + 4;
        byte[] data = new byte[last + 22 + 9];
        void Word(int offset, uint value) => FastFileConstants.WriteUInt32(data, offset, value, pc);
        Word(0, (uint)(last + 22 - pool + 16));
        Word(24, 4096);
        Word(pool - 8, 3);
        Word(pool - 4, uint.MaxValue);
        Word(pool, (uint)CoD5AssetTypePC.rawfile);
        Word(pool + 8, (uint)CoD5AssetTypePC.material);
        Word(pool + 16, (uint)CoD5AssetTypePC.rawfile);
        foreach (int offset in new[] { pool + 4, pool + 12, pool + 20, first, first + 8, material, last, last + 8 })
            Word(offset, uint.MaxValue);
        Word(first + 4, 3);
        Word(last + 4, 3);
        "a.cfg\0abc\0"u8.CopyTo(data.AsSpan(first + 12));
        "mat\0"u8.CopyTo(data.AsSpan(last - 4));
        "b.cfg\0xyz\0"u8.CopyTo(data.AsSpan(last + 12));
        var catalog = ZoneAssetCatalog.FromZone(data, GameVersion.WaW, false, pc, !pc);
        Assert.True(catalog.Entries[0].Editable);
        Assert.False(catalog.CanResizeRawFile(first));
        Assert.True(catalog.CanResizeRawFile(last));
        string zone = dir.Write("tail.zone", data);
        var edits = new Dictionary<int, byte[]> { [first] = "new"u8.ToArray() };
        void Resize(int header) => WaWFixedLayoutSave.Save(data, platform, zone, null, edits,
            new Dictionary<int, string>(), [], rawAllocations: new Dictionary<int, int> { [header] = 6 });
        Assert.Throws<InvalidDataException>(() => Resize(first));
        Assert.Equal(data, File.ReadAllBytes(zone));
        Resize(last);
        var saved = File.ReadAllBytes(zone);
        Word(0, (uint)(last + 25 - pool + 16));
        Word(24, 4099);
        Word(last + 4, 6);
        "new"u8.CopyTo(data.AsSpan(first + 18));
        Assert.Equal(data.Concat(new byte[3]), saved);
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void InvalidRawBlockOrFooterCannotAuthorizeGrowth(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC;
        var data = new ZoneBuilder(GameVersion.WaW, "patch", platform.ToString())
            .AddRawFile(new RawFile("a.gsc", "abc"u8.ToArray())).Build();
        ZoneAssetCatalog Read() => ZoneAssetCatalog.FromZone(data, GameVersion.WaW, false, pc, !pc);
        var catalog = Read();
        string zone = dir.Write("tail.zone", data);
        void Resize(int header) => WaWFixedLayoutSave.Save(data, platform, zone, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [],
            rawAllocations: new Dictionary<int, int> { [header] = 10 });
        Assert.True(catalog.HasResizableRawFiles);
        Assert.True(catalog.Entries[^1].IsZoneFooter);
        Assert.Throws<InvalidDataException>(() => Resize(catalog.Entries[^1].Body!.StartOffset));
        var original = data.ToArray();
        FastFileConstants.WriteUInt32(data, 24, FastFileConstants.ReadUInt32(data, 24, pc) + 1, pc);
        Assert.False(Read().HasResizableRawFiles);
        Assert.Throws<InvalidDataException>(() => Resize(catalog.Entries[0].Body!.StartOffset));
        Assert.Equal(original, File.ReadAllBytes(zone));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void NativeResizeTranslatesSharedMaterialArraysWithSixteenByteAlignment(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC;
        int pool = pc ? 52 : 56;
        int raw = pool + 24, first = raw + 22;
        int size = pc ? 0x70 : 0x60;
        int second = first + size + 4 + 32;
        byte[] data = new byte[second + size];
        void Word(int offset, uint value) => FastFileConstants.WriteUInt32(data, offset, value, pc);
        Word(0, (uint)(data.Length - pool + 16));
        Word(24, 80);
        Word(pool - 8, 3);
        Word(pool - 4, uint.MaxValue);
        Word(pool, (uint)CoD5AssetTypePC.rawfile);
        Word(pool + 8, (uint)CoD5AssetTypePC.material);
        Word(pool + 16, (uint)CoD5AssetTypePC.material);
        foreach (int offset in new[] { pool + 4, pool + 12, pool + 20, raw, raw + 8, first, first + size - 8 })
            Word(offset, uint.MaxValue);
        Word(raw + 4, 3);
        "a.cfg\0abc\0"u8.CopyTo(data.AsSpan(raw + 12));
        "mat\0"u8.CopyTo(data.AsSpan(first + size));
        data[first + size - 20] = data[second + size - 20] = 1;
        // The constant contents look like a pointer but are ordinary bytes.
        Word(first + size + 4, 0x80000001 + 48);
        Word(second, 0x80000001 + 34);
        Word(second + size - 8, 0x80000001 + 48);
        string path = dir.Write("material.zone", data);
        void Save(byte[] zone, int length) => WaWFixedLayoutSave.Save(zone, platform, path, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [],
            rawAllocations: new Dictionary<int, int> { [raw] = length });
        Save(data, 15);
        var updated = File.ReadAllBytes(path);
        Assert.Equal(96u, FastFileConstants.ReadUInt32(updated, 24, pc));
        Assert.Equal(0x80000001 + 46, FastFileConstants.ReadUInt32(updated, second + 12, pc));
        Assert.Equal(0x80000001 + 64, FastFileConstants.ReadUInt32(updated, second + 12 + size - 8, pc));
        Assert.Equal(0x80000001 + 48, FastFileConstants.ReadUInt32(updated, first + 12 + size + 4, pc));
        Save(updated, 3);
        Assert.Equal(data, File.ReadAllBytes(path));
        Word(second + size - 8, 0x80000001 + 34); // A string is not a constant array.
        Assert.Throws<InvalidDataException>(() => Save(data, 15));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void SharedRawNameFollowsItsOwnerAndPayloadEditsIndependently(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC;
        int pool = pc ? 52 : 56;
        int first = pool + 24, local = first + 22, shared = local + 26;
        byte[] source = new byte[shared + 16];
        void Word(int offset, uint value) => FastFileConstants.WriteUInt32(source, offset, value, pc);
        Word(0, (uint)(source.Length - pool + 16));
        Word(24, 24 + 10 + 18 + 4);
        Word(pool - 8, 3);
        Word(pool, (uint)CoD5AssetTypePC.rawfile);
        Word(pool + 8, (uint)CoD5AssetTypePC.localize);
        Word(pool + 16, (uint)CoD5AssetTypePC.rawfile);
        foreach (int field in new[] { pool - 4, pool + 4, pool + 12, pool + 20, first, first + 8, local, local + 4, shared + 8 })
            Word(field, uint.MaxValue);
        Word(first + 4, 3);
        "a.cfg\0abc\0"u8.CopyTo(source.AsSpan(first + 12));
        "maps/test.gsc\0KEY\0"u8.CopyTo(source.AsSpan(local + 8));
        const uint pointer = 0x80000001 + 34;
        Word(shared, pointer);
        Word(shared + 4, 3);
        source[shared + 13] = 0xff;
        string path = dir.Write("shared.zone", source);

        RawFileLocation Read(byte[] data)
        {
            var catalog = ZoneAssetCatalog.FromZone(data, GameVersion.WaW, false, pc, !pc);
            var entry = catalog.Entries[^1];
            Assert.Equal(AssetParseLevel.Full, entry.Level);
            Assert.True(entry.Editable && entry.Body!.CanResizeRawFile);
            Assert.False(catalog.Entries[1].Editable);
            var files = RawFileScanner.ReadVerified(data, catalog, GameVersion.WaW, pc, includeFooter: false);
            Assert.Equal(2, files.Count);
            var file = files[^1];
            Assert.Equal("maps/test.gsc", file.Name);
            Assert.Equal(-1, file.NameOffset);
            Assert.Equal(file.HeaderOffset + 12, file.DataOffset);
            return file;
        }

        void Save(byte[] data, int firstSize, int header, byte[] content) =>
            WaWFixedLayoutSave.Save(data, platform, path, null,
                new Dictionary<int, byte[]> { [header] = content }, new Dictionary<int, string>(), [],
                rawAllocations: new Dictionary<int, int> { [first] = firstSize, [header] = content.Length });
        var original = Read(source);
        var exported = WaWZoneRebuilder.SerializeRawFile(original.Name, original.Data, pc);
        var standalone = RawFileScanner.TryParseAt(exported, 0, GameVersion.WaW, pc);
        Assert.NotNull(standalone);
        Assert.Equal(original.Name, standalone.Name);
        Assert.Equal(original.Data, standalone.Data);
        Assert.Equal(exported.Length, standalone.EndOffset);
        byte[] replacement = [0xff, 0, 3, 1, 0];
        Save(source, 6, shared, replacement);
        var updated = File.ReadAllBytes(path);
        var reopened = Read(updated);
        Assert.Equal(replacement, reopened.Data);
        Assert.Equal(pointer + 3, FastFileConstants.ReadUInt32(updated, reopened.HeaderOffset, pc));
        Save(updated, 3, reopened.HeaderOffset, original.Data);
        Assert.Equal(source, File.ReadAllBytes(path));

        "test_nosuffix"u8.CopyTo(source.AsSpan(local + 8));
        Assert.Contains("footer", Assert.Throws<InvalidDataException>(() => Save(source, 3, shared, [])).Message);
        Word(shared, pointer + 1);
        Assert.False(ZoneAssetCatalog.FromZone(source, GameVersion.WaW, false, pc, !pc).Entries[^1].Editable);
        Assert.Throws<InvalidDataException>(() => Save(source, 6, shared, replacement));
    }

    [Fact]
    public void PcBinkReplacementMustMatchBothLengths()
    {
        using var dir = new TempDir();
        byte[] video = "BIKi\x04\0\0\0abcd"u8.ToArray();
        var source = new ZoneBuilder(GameVersion.WaW, "patch", "PC")
            .AddRawFile(new RawFile("intro.bik", video)).Build();
        string zone = dir.Write("video.zone", source);
        var catalog = ZoneAssetCatalog.FromZone(source, GameVersion.WaW, false, true, false);
        var file = RawFileScanner.ReadVerified(source, catalog, GameVersion.WaW, true, includeFooter: false).Single();
        Assert.False(catalog.CanResizeRawFile(file.HeaderOffset));
        void Replace(byte[] data) => WaWFixedLayoutSave.Save(source, Platform.PC, zone, null,
            new Dictionary<int, byte[]> { [file.HeaderOffset] = data }, new Dictionary<int, string>(), []);
        Assert.Throws<InvalidDataException>(() => Replace(video[..^1]));
        Assert.Throws<InvalidDataException>(() => Replace(new byte[video.Length]));
        video[4]++;
        Assert.Throws<InvalidDataException>(() => Replace(video));
        Assert.Equal(source, File.ReadAllBytes(zone));
        video[4]--;
        video[^1]++;
        Replace(video);
        Assert.Equal(video, File.ReadAllBytes(zone).AsSpan(file.DataOffset, video.Length).ToArray());
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void NativeResizeRelocatesSoundNamesAndSharedFooterButLeavesSamplesIntact(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC;
        int pool = pc ? 52 : 56;
        int raw = pool + 24, sound = raw + 22, alias = sound + 17;
        int file = alias + (pc ? 0xB8 : 0x74), loaded = file + 20;
        int samples = loaded + (pc ? 12 : 0xA8) + 5, footer = samples + 8;
        byte[] source = new byte[footer + 13];
        void Word(int offset, uint value) => FastFileConstants.WriteUInt32(source, offset, value, pc);
        Word(0, (uint)(source.Length - pool + 16));
        // PC samples are outside block 4. The Wii buffer begins at the next 32-byte boundary.
        Word(24, pc ? 250u : 201u);
        Word(pool - 8, 3);
        Word(pool, (uint)CoD5AssetTypePC.rawfile);
        Word(pool + 8, (uint)CoD5AssetTypePC.sound);
        Word(pool + 16, (uint)CoD5AssetTypePC.rawfile);
        foreach (int field in new[] { pool - 4, pool + 4, pool + 12, pool + 20, raw, raw + 8, sound,
            sound + 4, alias + 20, file + 4, loaded, loaded + (pc ? 4 : 0xA4), footer + 8 })
            Word(field, uint.MaxValue);
        Word(raw + 4, 3);
        "a.cfg\0abc\0"u8.CopyTo(source.AsSpan(raw + 12));
        Word(sound + 8, 1);
        "tick\0"u8.CopyTo(source.AsSpan(sound + 12));
        const uint tick = 0x80000001 + 34;
        Word(alias, tick);
        source[file] = 1;
        Word(loaded + (pc ? 8 : 4), 8);
        "beep\0"u8.CopyTo(source.AsSpan(samples - 5));
        Word(samples, tick);
        Word(footer, tick);

        var catalog = ZoneAssetCatalog.FromZone(source, GameVersion.WaW, false, pc, !pc);
        Assert.True(catalog.Entries[^1].IsZoneFooter);
        Assert.False(catalog.Entries[^1].Editable);
        Assert.Equal("tick", catalog.Entries[^1].Body!.Name);
        Assert.Equal(AssetParseLevel.Full, catalog.Entries[^1].Level);
        var marker = RawFileScanner.ReadVerified(source, catalog, GameVersion.WaW, pc)[^1];
        Assert.Equal(footer, marker.HeaderOffset);
        Assert.Equal(-1, marker.NameOffset);
        Assert.Empty(marker.Data);
        string path = dir.Write("sound.zone", source);
        void Resize(byte[] data, int size) => WaWFixedLayoutSave.Save(data, platform, path, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [],
            rawAllocations: new Dictionary<int, int> { [raw] = size });
        Resize(source, 35);
        var edited = File.ReadAllBytes(path);
        Assert.Equal(tick + 32, FastFileConstants.ReadUInt32(edited, alias + 32, pc));
        Assert.Equal(tick + 32, FastFileConstants.ReadUInt32(edited, footer + 32, pc));
        Assert.Equal(tick, FastFileConstants.ReadUInt32(edited, samples + 32, pc));
        Resize(edited, 3);
        Assert.Equal(source, File.ReadAllBytes(path));

        Word(alias, tick + 1);
        Assert.Throws<InvalidDataException>(() => Resize(source, 35));
        Assert.Equal(tick, FastFileConstants.ReadUInt32(File.ReadAllBytes(path), alias, pc));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void ModelBoneAliasMustFitTheOriginalArrayAfterRawGrowth(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC;
        int pool = pc ? 52 : 56;
        int raw = pool + 24, first = raw + 22, second = first + 0xE4 + 3 + 2;
        byte[] source = new byte[second + 0xE4 + 3];
        void Word(int field, uint value) => FastFileConstants.WriteUInt32(source, field, value, pc);
        Word(0, (uint)(source.Length - pool + 16));
        Word(24, 43);
        Word(pool - 8, 3);
        Word(pool, (uint)CoD5AssetTypePC.rawfile);
        Word(pool + 8, (uint)CoD5AssetTypePC.xmodel);
        Word(pool + 16, (uint)CoD5AssetTypePC.xmodel);
        foreach (int field in new[] { pool - 4, pool + 4, pool + 12, pool + 20, raw, raw + 8, first, first + 8, second })
            Word(field, uint.MaxValue);
        Word(raw + 4, 3);
        "a.cfg\0abc\0"u8.CopyTo(source.AsSpan(raw + 12));
        source[first + 4] = source[first + 5] = source[second + 4] = source[second + 5] = 1;
        "m1\0"u8.CopyTo(source.AsSpan(first + 0xE4));
        "m2\0"u8.CopyTo(source.AsSpan(second + 0xE4));
        const uint names = 0x80000001 + 38;
        Word(second + 8, names);

        string path = dir.Write("models.zone", source);
        void Grow() => WaWFixedLayoutSave.Save(source, platform, path, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [],
            rawAllocations: new Dictionary<int, int> { [raw] = 6 });
        Grow();
        var saved = File.ReadAllBytes(path);
        // The new name ends on an even address, so only two of the three added bytes shift the array.
        Assert.Equal(names + 2, FastFileConstants.ReadUInt32(saved, second + 3 + 8, pc));
        Word(second + 8, names + 1);
        Assert.Throws<InvalidDataException>(Grow);
        Word(second + 8, names);
        source[second + 4] = 2;
        Assert.Throws<InvalidDataException>(Grow);
        Assert.Equal(saved, File.ReadAllBytes(path));
    }

    // File bytes and block addresses diverge here. The table and localize
    // both alias "old" in block 4, after the first raw file and alignment.
    private static byte[] RawAndTableZone(Platform platform)
    {
        int extra = platform == Platform.Wii ? 4 : 0;
        bool xbox = platform == Platform.Xbox360;
        var data = new byte[177 + 7 + extra];
        void Word(int offset, uint value) =>
            FastFileConstants.WriteUInt32(data, offset < 36 ? offset : offset + extra, value, platform == Platform.PC);
        Word(0, 177 - 36);
        Word(8, 0xA90);
        Word(24, 97);
        Word(44, 4);
        Word(52, xbox ? (uint)CoD5AssetTypeXbox360.rawfile : (uint)CoD5AssetTypePC.rawfile);
        Word(60, xbox ? (uint)CoD5AssetTypeXbox360.stringtable : (uint)CoD5AssetTypePC.stringtable);
        Word(68, xbox ? (uint)CoD5AssetTypeXbox360.rawfile : (uint)CoD5AssetTypePC.rawfile);
        Word(76, xbox ? (uint)CoD5AssetTypeXbox360.localize : (uint)CoD5AssetTypePC.localize);
        foreach (int field in new[] { 48, 56, 64, 72, 80, 84, 92, 106, 118, 128, 144, 152, 169 })
            Word(field, uint.MaxValue);
        Word(88, 3);
        "a.cfg\0abc\0"u8.CopyTo(data.AsSpan(96 + extra));
        Word(110, 3);
        Word(114, 1);
        "a.csv\0"u8.CopyTo(data.AsSpan(122 + extra));
        Word(132, 0x80000001 + 80);
        "old\0"u8.CopyTo(data.AsSpan(140 + extra));
        Word(148, 2);
        "b.cfg\0xy\0"u8.CopyTo(data.AsSpan(156 + extra));
        Word(165, 0x80000001 + 80);
        "KEY\0"u8.CopyTo(data.AsSpan(173 + extra));
        return data;
    }

    [Fact]
    public void TargetBaseReviewExcludesTableReshapeThatWouldBreakLocalization()
    {
        using var dir = new TempDir();
        var original = RawAndTableZone(Platform.Wii);
        string target = Path.Combine(dir.Path, "base.ff");
        string input = Path.Combine(dir.Path, "source.ff");
        string output = Path.Combine(dir.Path, "out.ff");
        FastFileSaveService.Save(dir.Write("base.zone", original), target, GameVersion.WaW, "Wii");

        // The source has two cells. The three-cell target lends its first cell to KEY.
        var patch = new ZoneBuilder(GameVersion.WaW, "patch_mp", "PS3")
            .AddRawFile(new RawFile("a.cfg", "new"u8.ToArray()))
            .AddLocalizedEntry(new LocalizedEntry("KEY", "updated")).Build();
        var table = original[110..140];
        FastFileConstants.WriteUInt32(table, 4, 2, false);
        FastFileConstants.WriteUInt32(table, 26, 0, false);
        patch = new WaWZoneRebuilder(patch, Platform.PS3).Add(CoD5AssetTypePS3.stringtable, [.. table, .. "new\0"u8]);
        FastFileSaveService.Save(dir.Write("input.zone", patch), input, GameVersion.WaW, "PS3");
        WaWImportReview? seen = null;
        var result = FastFileConverter.ConvertWithBase(input, target, output, Platform.Wii, review =>
        {
            seen = review;
            return true;
        });
        Assert.True(result.Success, result.Message);
        Assert.NotNull(seen);
        Assert.Equal("a.cfg", Assert.Single(seen.Changes).Name);
        Assert.Contains(seen.Excluded, item => item.EndsWith("a.csv"));
        Assert.Contains(seen.Excluded, item => item.EndsWith("KEY"));
        var path = Path.Combine(dir.Path, "reopened.zone");
        FastFileProcessor.Decompress(output, path);
        "new"u8.CopyTo(original.AsSpan(106));
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(Platform.Xbox360)]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void PoolChangesReopenAndReverseWithPackedAliasesAndPadding(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC;
        int extra = platform == Platform.Wii ? 4 : 0;
        var original = RawAndTableZone(platform);
        var changed = new WaWZoneRebuilder(original, platform).Rename(84 + extra, "longer/path.cfg");
        Assert.Equal(0x80000001u + 88, FastFileConstants.ReadUInt32(changed, 175 + extra, pc));
        byte[] extended = new WaWZoneRebuilder(changed, platform).AddRawFile("bin/data.bin", [0, 255, 8, 0]);
        int appended = 177 + extra + 10 + 8;
        Assert.Equal(5u, FastFileConstants.ReadUInt32(extended, 44 + extra, pc));
        Assert.Equal(0x80000001u + 96, FastFileConstants.ReadUInt32(extended, 183 + extra, pc));
        Assert.True(extended.AsSpan(appended + 12 + 13, 5).SequenceEqual(new byte[] { 0, 255, 8, 0, 0 }));
        string zone = dir.Write("pool.zone", original), ff = Path.Combine(dir.Path, "pool.ff");
        WaWFixedLayoutSave.Save(extended, platform, zone, ff, new Dictionary<int, byte[]>(),
            new Dictionary<int, string>(), []);
        string reopened = Path.Combine(dir.Path, "reopened.zone");
        FastFileProcessor.Decompress(ff, reopened);
        byte[] saved = File.ReadAllBytes(reopened);
        Assert.Equal(extended, saved);
        var removed = new WaWZoneRebuilder(saved, platform).Remove(appended);
        Assert.Equal(changed, removed);
        var restored = new WaWZoneRebuilder(removed, platform).Replace(84 + extra, original[(84 + extra)..(106 + extra)]);
        Assert.Equal(original, restored);
        var localized = new WaWZoneRebuilder(original, platform).AddLocalized("LOC_TEST", "café");
        var renamed = new WaWZoneRebuilder(localized, platform).Rename(185 + extra, "LOC_TEST_B");
        Assert.Equal(original, new WaWZoneRebuilder(renamed, platform).Remove(185 + extra));
    }

    [Theory]
    [InlineData(Platform.Xbox360)]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void PoolImportRequiresIndependentNativeBodyAndRetainsSharedTargets(Platform platform)
    {
        bool pc = platform == Platform.PC;
        int extra = platform == Platform.Wii ? 4 : 0;
        var original = RawAndTableZone(platform);
        var pool = new WaWZoneRebuilder(original, platform);
        var table = original[(106 + extra)..(144 + extra)];
        table[16] = (byte)'z';
        Assert.Throws<InvalidDataException>(() => pool.Add(CoD5AssetTypePS3.stringtable, table));
        FastFileConstants.WriteUInt32(table, 26, 0, pc);
        var added = pool.Add(CoD5AssetTypePS3.stringtable, table);
        Assert.True(WaWStringTableReader.TryRead(added, 185 + extra, pc, out var parsed));
        Assert.Equal("z.csv", parsed.Name);
        Assert.Equal("old", parsed.Cells[0].Value);
        var renamed = new WaWZoneRebuilder(added, platform).Rename(185 + extra, "new/table.csv");
        Assert.Equal(original, new WaWZoneRebuilder(renamed, platform).Remove(185 + extra));
        Assert.Throws<InvalidDataException>(() => pool.Replace(106 + extra, table));
        Assert.Throws<InvalidDataException>(() => pool.Remove(106 + extra));
        Assert.Throws<InvalidDataException>(() => pool.Add(CoD5AssetTypePS3.stringtable, [.. table, 0]));
        FastFileConstants.WriteUInt32(table, 4, 3, !pc);
        Assert.Throws<InvalidDataException>(() => pool.Add(CoD5AssetTypePS3.stringtable, table));
        Assert.Throws<InvalidDataException>(() => pool.AddRawFile("A.CFG", []));
        Assert.Throws<InvalidDataException>(() => pool.AddRawFile("fake.bik", [1]));
        Assert.Throws<InvalidDataException>(() => pool.AddRawFile("footer", []));
        Assert.Throws<InvalidDataException>(() => pool.Add(CoD5AssetTypePS3.weapon, []));
        Assert.Equal(RawAndTableZone(platform), original);
    }

    [Theory]
    [InlineData(Platform.Xbox360)]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void PoolInsertionPreservesScriptSlotsAndFinalMarker(Platform platform)
    {
        bool pc = platform == Platform.PC, xbox = platform == Platform.Xbox360;
        int header = platform == Platform.Wii ? 56 : 52;
        int pool = header + 11; // Two slots and one inline string. Block 4 aligns to 12.
        var zone = new byte[pool + 8 + 12 + 7];
        void Word(int at, uint value) => FastFileConstants.WriteUInt32(zone, at, value, pc);
        Word(0, (uint)(zone.Length - header + 16));
        Word(8, 12);
        Word(24, 12 + 8 + 7);
        Word(header - 16, 2);
        Word(header - 12, uint.MaxValue);
        Word(header - 8, 1);
        Word(header - 4, uint.MaxValue);
        Word(header + 4, uint.MaxValue);
        "id\0"u8.CopyTo(zone.AsSpan(header + 8));
        Word(pool, FastFileConstants.GetRawFileAssetType(GameVersion.WaW, xbox, pc, platform == Platform.Wii));
        Word(pool + 4, uint.MaxValue);
        Word(pool + 8, uint.MaxValue);
        Word(pool + 16, uint.MaxValue);
        "patch\0\0"u8.CopyTo(zone.AsSpan(pool + 20));

        var builder = new WaWZoneRebuilder(zone, platform);
        Assert.Throws<InvalidDataException>(() => builder.Remove(pool + 8));
        var added = builder.AddLocalized("EXAMPLE", "a");
        Assert.Equal(zone[header..pool], added[header..pool]);
        Assert.Equal(zone[pool..], added[(pool + 8)..(pool + 16)].Concat(added[^19..]).ToArray());
        Assert.Equal(zone, new WaWZoneRebuilder(added, platform).Remove(pool + 16));
        Word(24, 26);
        Assert.Throws<InvalidDataException>(() => new WaWZoneRebuilder(zone, platform));
    }

    private static byte[] XboxRawZone() => RawAndTableZone(Platform.Xbox360);

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void LocalizedResizeMovesPackedTargetsAndCombinesWithTableAndRawChanges(Platform platform)
    {
        using var dir = new TempDir();
        int extra = platform == Platform.Wii ? 4 : 0;
        bool pc = platform == Platform.PC;
        var source = RawAndTableZone(platform);
        // Replace the first raw file with a private localization. Four additional
        // bytes are loaded in block 4 before the table header is aligned.
        void Word(int at, uint bits) => FastFileConstants.WriteUInt32(source, at + extra, bits, pc);
        Word(52, FastFileConstants.GetLocalizeAssetType(GameVersion.WaW, platform == Platform.Xbox360, pc, extra != 0));
        Word(88, uint.MaxValue);
        "abc\0LOC_TITLE\0"u8.CopyTo(source.AsSpan(92 + extra));
        Word(132, 0x80000001 + 84);
        Word(165, 0x80000001 + 84);
        FastFileConstants.WriteUInt32(source, 24, 101, pc);
        string zone = dir.Write("text.zone", source), ff = Path.Combine(dir.Path, "text.ff");
        int text = 84 + extra;
        void Save(byte[] bytes, string value, int raw, int size, params WaWStringTableEdit[] cells) =>
            WaWFixedLayoutSave.Save(bytes, platform, zone, ff, new Dictionary<int, byte[]>(),
                new Dictionary<int, string> { [text] = value }, cells,
                rawAllocations: new Dictionary<int, int> { [raw] = size }, shrinkLocalizedText: true);
        Save(source, "café-long", 144 + extra, 6);
        byte[] grown = File.ReadAllBytes(zone);
        Assert.Equal(source.Length + 10, grown.Length);
        Assert.Equal(109u, FastFileConstants.ReadUInt32(grown, 24, pc));
        Assert.Equal(0x80000001 + 88, FastFileConstants.ReadUInt32(grown, 138 + extra, pc));
        Assert.Equal(0x80000001 + 88, FastFileConstants.ReadUInt32(grown, 175 + extra, pc));
        Assert.Equal("café-long\0LOC_TITLE\0", System.Text.Encoding.Latin1.GetString(grown, text + 8, 20));
        Save(grown, "abc", 150 + extra, 2);
        Assert.Equal(source, File.ReadAllBytes(zone));

        Save(source, "", 144 + extra, 3, new WaWStringTableEdit(60 + extra, 2, null, "filled"));
        var reopened = Path.Combine(dir.Path, "reopened.zone");
        FastFileProcessor.Decompress(ff, reopened);
        byte[] saved = File.ReadAllBytes(reopened);
        Assert.Equal(0, saved[text + 8]);
        Assert.True("LOC_TITLE\0"u8.SequenceEqual(saved.AsSpan(text + 9, 10)));
        Assert.True("filled\0"u8.SequenceEqual(saved.AsSpan(141 + extra, 7)));
        var prior = File.ReadAllBytes(ff);
        foreach (string invalid in new[] { "a\0b", "\u0100" })
            Assert.Throws<InvalidDataException>(() => Save(source, invalid, 144 + extra, 3));
        Assert.Throws<InvalidDataException>(() => WaWFixedLayoutSave.Save(source, platform, zone, ff,
            new Dictionary<int, byte[]>(), new Dictionary<int, string> { [165 + extra] = "shared" }, []));
        Assert.Equal(saved, File.ReadAllBytes(zone));
        Assert.Equal(prior, File.ReadAllBytes(ff));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void NativeRawResizeReplaysAlignmentAndDetachesPackedCells(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC;
        int extra = pc ? 0 : 4;
        var source = RawAndTableZone(platform);
        string path = dir.Write("resize.zone", source);
        ZoneAssetCatalog Catalog(byte[] data) => ZoneAssetCatalog.FromZone(data, GameVersion.WaW, false, pc, !pc);
        int pool = 60 + extra;
        var catalog = Catalog(source);
        Assert.True(catalog.CanResizeRawFile(84 + extra));
        Assert.True(catalog.Entries[1].Editable);
        Assert.False(catalog.CanResizeRawFile(106 + extra));
        var cells = catalog.ResolvedTables[pool].Cells;
        Assert.True(cells[0].UsedOutsideTables);
        var localized = catalog.Entries[3];
        Assert.Equal(AssetParseLevel.Full, localized.Level);
        Assert.False(localized.Editable);
        Assert.Equal("KEY", localized.Body!.Name);
        Assert.Equal(140 + extra, localized.Body.LocalizedText!.TextOffset);
        Assert.True(localized.Body.LocalizedText.IsShared);
        Assert.Equal("old", cells[1].Value);
        void Save(byte[] data, Dictionary<int, int> sizes, params WaWStringTableEdit[] edits) =>
            WaWFixedLayoutSave.Save(data, platform, path, null,
                new Dictionary<int, byte[]>(), new Dictionary<int, string>(), edits, rawAllocations: sizes);
        Save(source, new() { [84 + extra] = 6, [144 + extra] = 4 });
        var saved = File.ReadAllBytes(path);
        Assert.Equal(146u, FastFileConstants.ReadUInt32(saved, 0, pc));
        Assert.Equal(103u, FastFileConstants.ReadUInt32(saved, 24, pc));
        Assert.Equal(0x80000001 + 84, FastFileConstants.ReadUInt32(saved, 135 + extra, pc));
        Assert.Equal(0x80000001 + 84, FastFileConstants.ReadUInt32(saved, 170 + extra, pc));
        Save(saved, new() { [84 + extra] = 3, [147 + extra] = 2 });
        Assert.Equal(source, File.ReadAllBytes(path));
        Assert.Throws<InvalidDataException>(() => Save(source, [], new WaWStringTableEdit(pool, 0, "old", "unsafe")));
        Assert.Equal(source, File.ReadAllBytes(path));
        Save(source, new() { [84 + extra] = 6 }, new(pool, 1, "old", "detached"), new(pool, 2, null, "filled"));
        saved = File.ReadAllBytes(path);
        var reopened = Catalog(saved);
        var updated = reopened.ResolvedTables[pool].Cells;
        Assert.Equal(new[] { "old", "detached", "filled" }, updated.Select(c => c.Value));
        Assert.True(updated[0].UsedOutsideTables);
        Assert.Equal(uint.MaxValue, updated[1].Pointer);
        Assert.Equal(0x80000001 + 84, FastFileConstants.ReadUInt32(saved, reopened.Entries[3].Body!.StartOffset, pc));
        Assert.Equal(RawAndTableZone(platform), source);
    }

    [Theory]
    [InlineData(Platform.PC, 132, 0x80000001 + 81)]
    [InlineData(Platform.Wii, 165, 0x80000001 + 40)]
    [InlineData(Platform.PC, 24, 98)]
    [InlineData(Platform.Wii, 24, 96)]
    public void NativeResizeRejectsInvalidTargetsAndBlockSizes(Platform platform, int field, uint value)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC;
        int extra = pc ? 0 : 4;
        var data = RawAndTableZone(platform);
        FastFileConstants.WriteUInt32(data, field < 36 ? field : field + extra, value, pc);
        string path = dir.Write("bad.zone", data);
        var catalog = ZoneAssetCatalog.FromZone(data, GameVersion.WaW, false, pc, !pc);
        Assert.False(catalog.HasResizableRawFiles);
        Assert.Empty(catalog.ResolvedTables);
        Assert.Throws<InvalidDataException>(() => WaWFixedLayoutSave.Save(data, platform, path, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [],
            rawAllocations: new Dictionary<int, int> { [84 + extra] = 6 }));
        Assert.Equal(data, File.ReadAllBytes(path));
    }

    [Fact]
    public void XboxRawResizeReplaysAlignmentAndReversesExactly()
    {
        using var dir = new TempDir();
        var source = XboxRawZone();
        string path = dir.Write("resize.zone", source);
        void Resize(byte[] data, Dictionary<int, int> sizes) =>
            WaWFixedLayoutSave.Save(data, Platform.Xbox360, path, null,
                new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [], rawAllocations: sizes);
        Resize(source, new() { [84] = 6, [144] = 4 });
        var saved = File.ReadAllBytes(path);
        Assert.Equal(XboxRawZone(), source);
        Assert.Equal(source.Length + 5, saved.Length);
        Assert.Equal(146u, FastFileConstants.ReadUInt32BigEndian(saved, 0));
        Assert.Equal(103u, FastFileConstants.ReadUInt32BigEndian(saved, 24));
        Assert.Equal(0x80000001 + 84, FastFileConstants.ReadUInt32BigEndian(saved, 135));
        Assert.Equal(0x80000001 + 84, FastFileConstants.ReadUInt32BigEndian(saved, 170));
        Assert.Equal("abc\0\0\0\0"u8.ToArray(), saved[102..109]);
        Assert.Equal("xy\0\0\0"u8.ToArray(), saved[165..170]);
        Resize(saved, new() { [84] = 3, [147] = 2 });
        Assert.Equal(source, File.ReadAllBytes(path));
    }

    [Fact]
    public void XboxRawResizeAndTableEditPreserveExternalAliasesAndBinaryContent()
    {
        using var dir = new TempDir();
        var data = XboxRawZone();
        string path = dir.Write("resize.zone", data);
        byte[] binary = [0x80, 0, 0, 81, 0, 0xFF];
        WaWFixedLayoutSave.Save(data, Platform.Xbox360, path, null,
            new Dictionary<int, byte[]> { [84] = binary, [144] = [42] }, new Dictionary<int, string>(),
            [new(60, 1, "old", "mine")], rawAllocations: new Dictionary<int, int> { [84] = 6, [144] = 1 });
        var saved = File.ReadAllBytes(path);
        ZoneAssetCatalog.ReadWaWXbox360(saved, 52, 4, out var walk);
        Assert.Equal(binary, saved[102..108]);
        Assert.Equal(42, saved[walk!.AssetRanges[2].StartOffset + 18]);
        Assert.Equal(new[] { "old", "mine", null }, walk.AssetRanges[1].StringTable!.Cells.Select(c => c.Value));
        Assert.Equal("old", walk.ReadPs3LocalizedText(walk.AssetRanges[3]));
    }

    [Theory]
    [InlineData(132, 0x80000001 + 81)] // middle of a table string
    [InlineData(165, 0x80000001 + 40)] // raw payload
    [InlineData(24, 98)]               // mismatched final allocation
    public void XboxResizeRejectsUnverifiedReferencesOrAllocation(int field, uint value)
    {
        using var dir = new TempDir();
        var data = XboxRawZone();
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(field), value);
        string zone = dir.Write("bad.zone", data);
        Assert.False(ZoneAssetCatalog.FromZone(data, GameVersion.WaW, true, false, false).HasResizableRawFiles);
        Assert.Throws<InvalidDataException>(() => WaWFixedLayoutSave.Save(data, Platform.Xbox360, zone, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [],
            rawAllocations: new Dictionary<int, int> { [84] = 6 }));
        Assert.Equal(data, File.ReadAllBytes(zone));
    }

    [Theory]
    [InlineData(84, 2)]
    [InlineData(84, -1)]
    [InlineData(84, RawFileScanner.MaxRawFileSize + 1)]
    [InlineData(85, 6)]
    [InlineData(106, 6)]
    public void InvalidXboxResizeLeavesBothFilesUntouched(int offset, int size)
    {
        using var dir = new TempDir();
        var source = XboxRawZone();
        string zone = dir.Write("resize.zone", source);
        string ff = dir.Write("resize.ff", [1, 2]);
        Assert.Throws<InvalidDataException>(() => WaWFixedLayoutSave.Save(source, Platform.Xbox360, zone, ff,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [],
            rawAllocations: new Dictionary<int, int> { [offset] = size }));
        Assert.Equal(XboxRawZone(), File.ReadAllBytes(zone));
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(ff));
    }

    // Three slots, a 16-byte table header, padded name, four pointers and
    // two strings. Localize loads only its strings in block 4.
    private static byte[] XboxTableZone()
    {
        var data = new byte[52 + 24 + 16 + 6 + 16 + 6 + 8 + 8 + 8 + 4];
        void Word(int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
        Word(0, (uint)data.Length - 36);
        Word(8, 8);
        Word(24, 82);
        Word(44, 3);
        Word(48, uint.MaxValue);
        Word(52, (uint)CoD5AssetTypeXbox360.stringtable);
        Word(60, (uint)CoD5AssetTypeXbox360.localize);
        Word(68, (uint)CoD5AssetTypeXbox360.localize);
        foreach (int field in new[] { 56, 64, 72, 76, 88, 98, 106, 120, 124, 140 })
            Word(field, uint.MaxValue);
        Word(80, 4);
        Word(84, 1);
        "a.csv\0"u8.CopyTo(data.AsSpan(92));
        Word(102, 0x80000001 + 64);
        "old\0z\0"u8.CopyTo(data.AsSpan(114));
        "abc\0ONE\0"u8.CopyTo(data.AsSpan(128));
        Word(136, 0x80000001 + 70);
        "TWO\0"u8.CopyTo(data.AsSpan(144));
        return data;
    }

    [Fact]
    public void XboxHeaderReportsOnlyVerifiedAllocationsForTheCurrentZone()
    {
        var zone = XboxTableZone();
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, true, false, false);
        static ZoneHeaderReport Inspect(byte[] data, ZoneAssetCatalog? loaded = null) =>
            ZoneHeaderInspector.Build(data, GameVersion.WaW, true, false, false, false, data.Length, catalog: loaded);

        var report = Inspect(zone, catalog);
        Assert.Contains("Block 4 checked", report.Health);
        Assert.Equal(ZoneFieldSeverity.Good, report.Fields.Single(f => f.ByteOffset == 24).Severity);
        Assert.Equal(ZoneFieldSeverity.Normal, report.Fields.Single(f => f.ByteOffset == 32).Severity);
        Assert.Equal(new ZoneByteSection("Asset data", 76, zone.Length), report.Sections[^1]);
        var damaged = zone.ToArray();
        FastFileConstants.WriteUInt32(damaged, 102, 0x80001001, false);
        Assert.DoesNotContain("Block 4 checked", Inspect(damaged, catalog).Health);
        Assert.DoesNotContain("Block 4 checked", Inspect(damaged).Health);
        zone[27]++;
        Assert.DoesNotContain("Block 4 checked", Inspect(zone, catalog).Health);
        Assert.Equal(ZoneFieldSeverity.Warning, Inspect(zone).OverallSeverity);
    }

    [Fact]
    public void XboxTableRelocatesLaterReferencesAndPreservesSharedValues()
    {
        using var dir = new TempDir();
        var data = XboxTableZone();
        string zone = dir.Write("table.zone", data);
        string ff = Path.Combine(dir.Path, "table.ff");
        Assert.Equal(3, WaWFixedLayoutSave.Save(data, Platform.Xbox360, zone, ff,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(),
            [new(52, 0, "old", "longer"), new(52, 3, null, "new")]));
        Assert.Equal(XboxTableZone(), data);
        var saved = File.ReadAllBytes(zone);
        var catalog = ZoneAssetCatalog.ReadWaWXbox360(saved, 52, 3, out var walk);
        Assert.True(catalog.Entries[0].Editable);
        Assert.Equal(93, walk!.VerifiedEndBlockOffset);
        Assert.Equal(0x80000001 + 81, FastFileConstants.ReadUInt32BigEndian(saved, 147));
        Assert.Equal("abc", walk.ReadPs3LocalizedText(walk.AssetRanges[2]));
        var cells = walk.AssetRanges[0].StringTable!.Cells;
        Assert.Equal(new[] { "longer", "old", "z", "new" }, cells.Select(c => c.Value));
        Assert.All(cells, c => Assert.Equal(uint.MaxValue, c.Pointer));
    }

    [Fact]
    public void XboxTableAndLaterLocalizationUseOriginalOffsetsInOneSave()
    {
        using var dir = new TempDir();
        var data = XboxTableZone();
        // The second entry reuses the first key. Its text allocation is private.
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(136), 0x80000001 + 74);
        string zone = dir.Write("combined.zone", data);
        WaWFixedLayoutSave.Save(data, Platform.Xbox360, zone, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string> { [120] = "new" },
            [new(52, 1, "old", "mine")]);
        var saved = File.ReadAllBytes(zone);
        ZoneAssetCatalog.ReadWaWXbox360(saved, 52, 3, out var walk);
        Assert.Equal(125, walk!.AssetRanges[1].StartOffset);
        Assert.Equal("new", walk.ReadPs3LocalizedText(walk.AssetRanges[1]));
        Assert.Equal("ONE", walk.ReadPs3LocalizedText(walk.AssetRanges[2]));
    }

    [Fact]
    public void XboxLocalizedGrowthPreservesPackedKeyTargetsAndRejectsSharedText()
    {
        using var dir = new TempDir();
        var data = XboxTableZone();
        string path = dir.Write("strings.zone", data);
        void Save(string text) => WaWFixedLayoutSave.Save(data, Platform.Xbox360, path, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string> { [120] = text }, []);
        Assert.Throws<InvalidDataException>(() => Save("shared"));
        Assert.Equal(data, File.ReadAllBytes(path));

        // A use of the key only moves with the key. Its value remains independent.
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(136), 0x80000001 + 74);
        Assert.Throws<InvalidDataException>(() => Save(new string('x', 16384)));
        Save("extended");
        var saved = File.ReadAllBytes(path);
        ZoneAssetCatalog.ReadWaWXbox360(saved, 52, 3, out var walk);
        Assert.Equal(0x80000001 + 79, FastFileConstants.ReadUInt32BigEndian(saved, 141));
        Assert.Equal("extended", walk!.ReadPs3LocalizedText(walk.AssetRanges[1]));
        Assert.Equal("ONE", walk.ReadPs3LocalizedText(walk.AssetRanges[2]));
        data[27]++;
        Assert.Throws<InvalidDataException>(() => Save("must stay unchanged"));
        Assert.Equal(saved, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.PC)]
    public void LocalizationRequiresNativeLayoutForGrowth(Platform platform)
    {
        using var dir = new TempDir();
        bool pc = platform == Platform.PC;
        int pool = pc ? 52 : 56;
        byte[] data = new byte[pool + 24];
        void Word(int offset, uint value) => FastFileConstants.WriteUInt32(data, offset, value, pc);
        Word(0, 40);
        Word(pool - 8, 1);
        Word(pool - 4, uint.MaxValue);
        Word(pool, (uint)CoD5AssetTypePC.localize);
        data.AsSpan(pool + 4, 12).Fill(0xFF);
        "old\0KEY\0"u8.CopyTo(data.AsSpan(pool + 16));
        string zone = dir.Write("fixed.zone", data);
        void Save(string text) => WaWFixedLayoutSave.Save(data, platform, zone, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string> { [pool + 8] = text }, [],
            shrinkLocalizedText: true);
        Assert.False(ZoneAssetCatalog.FromZone(data, GameVersion.WaW, false, pc, !pc).HasNativeLayout);
        Assert.Throws<InvalidDataException>(() => Save("extended"));
        Assert.Equal(data, File.ReadAllBytes(zone));
        Save("a");
        Assert.True("a  \0KEY\0"u8.SequenceEqual(File.ReadAllBytes(zone).AsSpan(pool + 16)));
    }

    [Fact]
    public void XboxPackedCellBecomesPrivateAndAnExternalOwnerCannotChange()
    {
        using var dir = new TempDir();
        var data = XboxTableZone();
        var zone = dir.Write("table.zone", data);
        void Save(WaWStringTableEdit edit) => WaWFixedLayoutSave.Save(data, Platform.Xbox360, zone, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [edit]);
        Save(new(52, 1, "old", "mine"));
        Assert.True(WaWStringTableReader.TryRead(File.ReadAllBytes(zone), 76, out var table));
        Assert.Equal("old", table.Cells[0].Value);
        Assert.Equal("mine", table.Cells[1].Value);
        Assert.Throws<InvalidDataException>(() => Save(new(52, 1, "stale", "x")));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(136), 0x80000001 + 64);
        File.WriteAllBytes(zone, data);
        Assert.Throws<InvalidDataException>(() => Save(new(52, 0, "old", "test")));
        Assert.Equal(data, File.ReadAllBytes(zone));
    }

    [Theory]
    [InlineData(102, 0x80000001 + 68)] // forward to a later cell
    [InlineData(102, 0x80000001 + 65)] // middle of a string
    [InlineData(136, 0x80000001 + 71)] // later asset points inside another string
    [InlineData(24, 83)]              // wrong final cursor
    public void XboxTableRejectsUnverifiedLayout(int offset, uint value)
    {
        using var dir = new TempDir();
        var data = XboxTableZone();
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
        var zone = dir.Write("table.zone", data);
        Assert.False(ZoneAssetCatalog.ReadWaWXbox360(data, 52, 3, out _).Entries[0].Editable);
        Assert.Throws<InvalidDataException>(() => WaWFixedLayoutSave.Save(data, Platform.Xbox360, zone, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [new(52, 0, "old", "test")]));
        Assert.Equal(data, File.ReadAllBytes(zone));
    }

    [Theory]
    [InlineData(Platform.PC, false)]
    [InlineData(Platform.Wii, false)]
    [InlineData(Platform.PC, true)]
    [InlineData(Platform.Wii, true)]
    public void InlineTableRequiresCorrectByteOrderAndExactLength(Platform platform, bool materialFirst)
    {
        using var dir = new TempDir();
        int pool = platform == Platform.Wii ? 56 : 52;
        int materialSize = (platform == Platform.Wii ? 0x60 : 0x70) + 4;
        int tableSlot = materialFirst ? pool + 8 : pool;
        int body = pool + 16 + (materialFirst ? materialSize : 0);
        int material = materialFirst ? pool + 16 : body + 30;
        var data = new byte[pool + 16 + materialSize + 30];
        void Word(int offset, uint value)
        {
            if (platform == Platform.PC) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
            else BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
        }
        Word(0, (uint)(data.Length - pool + 16));
        Word(0x18, 4096);
        Word(pool - 8, 2);
        Word(pool - 4, uint.MaxValue);
        Word(tableSlot, (uint)CoD5AssetTypePC.stringtable);
        Word(materialFirst ? pool : pool + 8, (uint)CoD5AssetTypePC.material);
        Word(pool + 4, uint.MaxValue);
        Word(pool + 12, uint.MaxValue);
        Word(material, uint.MaxValue);
        "mat\0"u8.CopyTo(data.AsSpan(material + materialSize - 4));
        Word(body, uint.MaxValue);
        Word(body + 4, 1);
        Word(body + 8, 1);
        Word(body + 12, uint.MaxValue);
        "a.csv\0"u8.CopyTo(data.AsSpan(body + 16));
        Word(body + 22, uint.MaxValue);
        "old\0"u8.CopyTo(data.AsSpan(body + 26));
        string zone = dir.Write("table.zone", data);
        var catalog = ZoneAssetCatalog.FromZone(data, GameVersion.WaW, false, platform == Platform.PC, platform == Platform.Wii);
        Assert.Equal(2, catalog.Total.Verified);
        Assert.Equal(materialFirst, catalog.Entries.Single(e => e.TypeName == "stringtable").Editable);
        void Save(string value) => WaWFixedLayoutSave.Save(data, platform, zone, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [new(tableSlot, 0, "old", value)]);
        if (!materialFirst)
        {
            Assert.Throws<InvalidDataException>(() => Save("new"));
            Assert.Equal(data, File.ReadAllBytes(zone));
            return;
        }
        Assert.Throws<InvalidDataException>(() => Save("longer"));
        Assert.Equal(data, File.ReadAllBytes(zone));
        Save("new");
        "new"u8.CopyTo(data.AsSpan(body + 26));
        Assert.Equal(data, File.ReadAllBytes(zone));
    }
}
