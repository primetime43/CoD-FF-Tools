using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    private const uint Inline = uint.MaxValue;

    [Fact]
    public void CoD4Ps3StringTableEndsAtNextLocalizedRecord()
    {
        byte[] body = [.. new byte[16], .. "rules.csv\0"u8, .. new byte[8], .. "value\0"u8];
        Word(body, 0, Inline);
        Word(body, 4, 2);
        Word(body, 8, 1);
        Word(body, 12, Inline);
        Word(body, 26, Inline);
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD4AssetTypePS3.stringtable, GameVersion.CoD4);
        var catalog = Read();
        var table = catalog.Entries[0];
        Assert.Equal(AssetParseLevel.Full, table.Level);
        Assert.False(table.Editable);
        Assert.Equal("rules.csv", table.Body!.Name);
        Assert.Equal(table.Body.EndOffset, catalog.Entries[1].Body!.StartOffset);
        Assert.Equal("NEXT", catalog.Entries[1].Body!.Name);
        Word(body, 8, uint.MaxValue);
        Assert.Equal(0, Read().Total.Verified);
    }

    private static void Word(byte[] bytes, int offset, uint value, bool pc = false)
    {
        if (pc) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
        else BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
    }

    // Follow each body with a real second structure so a one-byte error is observable.
    private static ZoneAssetCatalog ReadPair(byte[] body, uint type, GameVersion game,
        bool pc = false, bool wii = false, bool xbox = false)
    {
        var (zone, table) = BuildPair(body, type, game, pc, wii, xbox);
        return ZoneAssetCatalog.FromTable(zone, table, 2, game, xbox, pc, wii);
    }

    private static (byte[] Zone, int Table) BuildPair(byte[] body, uint type, GameVersion game,
        bool pc, bool wii, bool xbox)
    {
        int table = FastFileConstants.GetZoneHeaderSize(game, xbox, pc, wii);
        var zone = new byte[table + 16 + body.Length + 18];
        Word(zone, table - 8, 2, pc);
        Word(zone, table - 4, Inline, pc);
        Word(zone, table, type, pc);
        Word(zone, table + 4, Inline, pc);
        Word(zone, table + 8, FastFileConstants.GetLocalizeAssetType(game, xbox, pc || wii), pc);
        Word(zone, table + 12, Inline, pc);
        body.CopyTo(zone, table + 16);
        zone.AsSpan(zone.Length - 18, 8).Fill(255);
        "text\0NEXT\0"u8.CopyTo(zone.AsSpan(zone.Length - 10));
        return (zone, table);
    }

    private static byte[] NativeImage(bool pc, byte format, int bytes, int width, int height, bool cube = false)
    {
        int name = pc ? 0x24 : 0x54;
        int payload = name + 2;
        var data = new byte[payload + bytes + (pc ? 16 : format == 9 ? 28 : 0)];
        Word(data, 0, cube ? 5u : 3u, pc);
        Word(data, name - 4, Inline, pc);
        data[name] = (byte)'x';
        if (pc)
        {
            Word(data, 4, Inline);
            Word(data, 0x18, (uint)(height << 16 | width), true);
            Word(data, 0x1C, 1, true);
            data[payload] = 1;
            data.AsSpan(0x18, 6).CopyTo(data.AsSpan(payload + 2));
            Word(data, payload + 8, format, true);
            Word(data, payload + 12, (uint)bytes, true);
        }
        else
        {
            Word(data, 4, (uint)(width << 16 | height));
            data[8] = format;
            Word(data, 0x38, (uint)bytes);
            Word(data, 0x3C, (uint)(width << 16 | height));
            Word(data, 0x40, 1u << 16);
            Word(data, 0x44, Inline);
            if (format == 9)
            {
                Word(data, 0x10, Inline);
                Word(data, data.Length - 12, (uint)(bytes - 512));
            }
        }
        return data;
    }

    [Theory]
    [InlineData(true, 21, 4, 0x44332211u)]
    [InlineData(true, 50, 1, 0xFF111111u)]
    [InlineData(false, 0, 32, 0xFF111111u)]
    [InlineData(false, 1, 32, 0xFF111111u)]
    [InlineData(false, 3, 32, 0x11222222u)]
    [InlineData(false, 5, 32, 0xFFFF0000u)]
    [InlineData(false, 6, 64, 0x11223344u)]
    [InlineData(false, 9, 544, 0xFFFF0000u)]
    public void NativeMaterialExportsOnlyBoundPixels(bool pc, byte format, int bytes, uint expected)
    {
        int header = pc ? 0x70 : 0x60;
        var body = new byte[header + 2 + 16];
        Word(body, 0, Inline);
        body[header] = (byte)'m';
        body[header - 21] = 1;
        Word(body, header - 12, Inline);
        Word(body, header + 2, 0xA0AB1041, pc);
        body[header + 9] = pc ? (byte)2 : (byte)3;
        Word(body, header + 14, Inline);
        var image = NativeImage(pc, format, bytes, 1, 1);
        int p = pc ? 0x36 : 0x56;
        image[p] = 0x11;
        if (bytes >= 4) Word(image, p, 0x11223344);
        if (!pc && format == 6) Word(image, p + 32, 0x33440000);
        if (!pc && format == 5) Word(image, p, 0xFC000000);
        if (!pc && format == 9) Word(image, p + 32 + 0x11 * 2, 0xFC000000);

        var (zone, table) = BuildPair([.. body, .. image], (uint)CoD5AssetTypePC.material, GameVersion.WaW, pc, !pc, false);
        var target = pc ? Platform.PC : Platform.Wii;
        var range = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, target));
        Assert.Equal(zone.Length - 18, range.EndOffset);
        Assert.Equal(table + 16, range.StartOffset);
        var texture = Assert.Single(range.Material!.Value.Details!.Textures.Entries);
        Assert.Equal("Color map", texture.Role);
        Assert.False(WaWMaterialEditor.CanEditSettings(range.Material.Value.Details));
        var embedded = Assert.Single(range.Images!);
        Assert.Same(embedded, texture.Image);
        Assert.True(embedded.CanReplace(zone));
        Assert.Equal(target, embedded.NativePlatform);
        using var zip = new MemoryStream();
        var result = WaWMaterialExporter.Write(zip, zone, [range.StartOffset], decoded =>
        {
            Assert.Equal(expected, unchecked((uint)decoded.Pixels.Span[0]));
            return [1, 2, 3];
        }, target);
        Assert.Equal(1, result.Pngs);
        Assert.Equal(0, result.UnavailableTextureSlots);
        Assert.Throws<InvalidDataException>(() => WaWMaterialExporter.Write(zip, zone, [range.StartOffset + 1], _ => [], target));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeSurfaceFollowsOnlyPreviousTypedPoolSlots(bool pc)
    {
        int table = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, pc, !pc);
        var image = NativeImage(pc, pc ? (byte)21 : (byte)14, pc ? 4 : 32, 1, 1);
        var model = pc ? PcTriangleModel() : WiiStripModel(out _);
        int material = table + 24 + image.Length;
        int header = pc ? 0x70 : 0x60;
        int mesh = material + header + 18;
        var zone = new byte[mesh + model.Length + 4];
        void Put(int p, uint word) => Word(zone, p, word, pc);
        Put(table - 8, 3);
        Put(table - 4, Inline);
        Put(table, (uint)CoD5AssetTypePC.image);
        Put(table + 8, (uint)CoD5AssetTypePC.material);
        Put(table + 16, (uint)CoD5AssetTypePC.xmodel);
        for (int i = 0; i < 3; i++) Put(table + 4 + i * 8, Inline);
        image.CopyTo(zone, table + 24);
        Put(material, Inline);
        zone[material + header - 21] = 1;
        Put(material + header - 12, Inline);
        zone[material + header] = (byte)'m';
        Put(mesh - 16, 0xA0AB1041);
        Put(mesh - 4, 0x80000005);
        model.CopyTo(zone, mesh);
        Put(mesh + 36, Inline);
        Put(zone.Length - 4, 0x8000000D);

        IReadOnlyList<WaWAssetRange> Read() => ZoneAssetCatalog.ReadWaWInlinePreviews(zone, pc ? Platform.PC : Platform.Wii);
        var assets = Read();
        Assert.Equal(3, assets.Count);
        var binding = Assert.Single(assets[2].Model!.Materials);
        Assert.Same(assets[1].Material!.Value.Details, binding.Details);
        Assert.NotNull(binding.ColorImage);
        Assert.Same(assets[0].Image, binding.ColorImage);
        Assert.Null(assets[1].Images);
        Put(mesh - 4, 0x80000001);
        Assert.Null(Read()[2].Model!.Materials[0].ColorImage);
        Put(zone.Length - 4, 0x80000005);
        Assert.Null(Read()[2].Model!.Materials[0].Details);
    }

    [Fact]
    public void WiiCmprUsesSeparateSubblocksAndCubemapFaces()
    {
        var body = NativeImage(false, 14, 32 * 6, 8, 8, true);
        Word(body, 0x56 + 32 * 5, 0xF80007E0);
        body[0x56 + 32 * 5 + 4] = 0x40;
        Word(body, 0x56 + 32 * 5 + 24, 0x001F0000);
        var (zone, _) = BuildPair(body, (uint)CoD5AssetTypePC.image, GameVersion.WaW, false, true, false);
        var image = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii)).Image!;
        Assert.Null(image.DecodeBaseMip(zone));
        Assert.Null(image.DecodeMip(zone, 0, 6));
        var pixels = image.DecodeMip(zone, 0, 5)!.Pixels.Span;
        Assert.Equal(0xFF00FF00u, unchecked((uint)pixels[0]));
        Assert.Equal(0xFFFF0000u, unchecked((uint)pixels[1]));
        Assert.Equal(0xFF0000FFu, unchecked((uint)pixels[63]));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 3)]
    [InlineData(false, 31)]
    public void UnavailableNativeImageNeverConsumesFollowingRecord(bool pc, int length)
    {
        var body = NativeImage(pc, pc ? (byte)21 : (byte)14, length, 1, 1);
        var (zone, _) = BuildPair(body, (uint)CoD5AssetTypePC.image, GameVersion.WaW, pc, !pc, false);
        var image = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, pc ? Platform.PC : Platform.Wii)).Image!;
        Assert.Equal(zone.Length - 18, image.EndOffset);
        Assert.NotNull(image.UnavailableReason);
        Assert.Empty(image.Mips);
        Assert.Equal(1, image.Width);
        Assert.Equal(0, image.BaseMipSize);
        Assert.Equal(-1, image.FileOffset);
        Assert.Null(image.DecodeMip(zone, 0));
    }

    private static void CheckPair(ZoneAssetCatalog catalog, int length, bool editable = false)
    {
        var first = catalog.Entries[0];
        var next = catalog.Entries[1];
        Assert.Equal(2, catalog.Total.Verified);
        Assert.Equal(editable, first.Editable);
        Assert.Equal(AssetParseLevel.Partial, first.Level);
        Assert.Equal(length, first.Body!.EndOffset - first.Body.StartOffset);
        Assert.Equal(first.Body.EndOffset, next.Body!.StartOffset);
        Assert.Equal("NEXT", next.Body.Name);
    }

    [Theory]
    [InlineData(GameVersion.WaW, (uint)CoD5AssetTypePC.techset, 0xF8, 20, true, false)]
    [InlineData(GameVersion.WaW, (uint)CoD5AssetTypePC.techset, 0xD8, 28, false, true)]
    [InlineData(GameVersion.MW2, (uint)MW2AssetTypePC.techset, 0xCC, 20, true, false)]
    [InlineData(GameVersion.CoD4, (uint)CoD4AssetTypeXbox360.techset, 0x74, 84, false, false)]
    public void TechniqueHasInlinePassAndTrailingName(GameVersion game, uint type, int size, int stride, bool pc, bool wii)
    {
        var body = new byte[size + 4 + 8 + stride + 5];
        Word(body, 0, Inline);
        Word(body, wii ? 8 : 28, Inline);
        "set\0"u8.CopyTo(body.AsSpan(size));
        Word(body, size + 4, Inline);
        body[size + 4 + (pc ? 6 : 7)] = 1;
        "pass\0"u8.CopyTo(body.AsSpan(body.Length - 5));
        ZoneAssetCatalog Read() => ReadPair(body, type, game, pc, wii, game == GameVersion.CoD4);
        CheckPair(Read(), body.Length);
        body.AsSpan(size + 10, 2).Fill(255);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void WaWPcAnimationReadsBonesNotifiesAndWideIndices()
    {
        var body = new byte[0x58 + 5 + 4 + 8 + 6];
        Word(body, 0, Inline);
        Word(body, 0x30, Inline);
        Word(body, 0x50, Inline);
        Word(body, 0x4C, Inline);
        body[15] = 1; // 256 frames
        body[0x1B] = 2;
        body[0x1C] = 1;
        Word(body, 0x24, 3, pc: true);
        "anim\0"u8.CopyTo(body.AsSpan(0x58));
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypePC.xanim, GameVersion.WaW, pc: true);
        CheckPair(Read(), body.Length);
        Word(body, 0x24, uint.MaxValue, pc: true);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void PcAnimationReadsSignedRotationKeysAndChecksStreamConsumption()
    {
        // One animated quaternion with two keys, one untranslated bone and one event.
        byte[] body = [.. new byte[0x58], .. "run\0"u8, 1, 0, 2, 0, 0, 0, 0, 0, 0, 63,
            0, 10, 0, 1, 0, 0, 0, 0, 0, 0, 0, 255, 127, 1, 128, 0, 0, 0, 0, 0, 0];
        foreach (int pointer in new[] { 0, 0x30, 0x34, 0x38, 0x40, 0x50 })
            Word(body, pointer, Inline);
        body[4] = 3;
        body[6] = 1;
        body[14] = 10;
        body[0x14] = body[0x1A] = body[0x1B] = body[0x1C] = 1;
        body[0x20] = 8;
        var (zone, table) = BuildPair(body, (uint)CoD5AssetTypePC.xanim, GameVersion.WaW, true, false, false);
        var ranges = new List<WaWAssetRange>();
        CheckPair(ZoneAssetCatalog.FromTable(zone, table, 2, GameVersion.WaW, false, true, false,
            inlineModels: ranges), body.Length);
        var range = Assert.Single(ranges);
        var clip = range.Animation!;
        Assert.Equal(1, Assert.Single(clip.Bones).ScriptString);
        Assert.Equal(5, Assert.Single(clip.Notifies).Frame(10));
        var pose = Assert.IsType<WaWXAnimPose>(clip.DecodePose(zone, out _));
        Assert.Equal(1, pose.SampleBone(0, 0).Rotation!.Value.W);
        Assert.Equal(-1, pose.SampleBone(0, 10).Rotation!.Value.X);
        zone[range.StartOffset + 0x14] = 0;
        zone[range.StartOffset + 0x12] = 1;
        Assert.Null(clip.DecodePose(zone, out _));
    }

    [Fact]
    public void WaWPcWeaponConsumesAliasAndAmmoAndStopsAtUnsupportedChild()
    {
        var body = new byte[0x9AC + 4 + 4 + 5 + 5];
        Word(body, 0, Inline);
        Word(body, 388, Inline);
        Word(body, 1008, Inline);
        "gun\0"u8.CopyTo(body.AsSpan(0x9AC));
        Word(body, 0x9B0, Inline);
        "fire\0ammo\0"u8.CopyTo(body.AsSpan(0x9B4));
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypePC.weapon, GameVersion.WaW, pc: true);
        CheckPair(Read(), body.Length, editable: true);
        Word(body, 380, Inline);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void WaWPcSoundReadsStreamedPathsAndRejectsUnknownFileKinds()
    {
        const int file = 12 + 4 + 0xB8;
        var body = new byte[file + 20 + 10];
        Word(body, 0, Inline);
        Word(body, 4, Inline);
        Word(body, 8, 1, pc: true);
        "snd\0"u8.CopyTo(body.AsSpan(12));
        Word(body, 16 + 20, Inline);
        body[file] = 2;
        Word(body, file + 8, Inline);
        Word(body, file + 12, Inline);
        "dir\0a.wav\0"u8.CopyTo(body.AsSpan(file + 20));
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypePC.sound, GameVersion.WaW, pc: true);
        CheckPair(Read(), body.Length, editable: true);
        Word(body, 16 + 0x1C, BitConverter.SingleToUInt32Bits(.75f), pc: true);
        Word(body, 16 + 0x84, 0x4444, pc: true);
        var (zone, table) = BuildPair(body, (uint)CoD5AssetTypePC.sound, GameVersion.WaW, true, false, false);
        List<WaWAssetRange> ranges = [];
        ZoneAssetCatalog.FromTable(zone, table, 2, GameVersion.WaW, false, true, false, inlineModels: ranges);
        var alias = Assert.Single(Assert.Single(ranges).Sound!.Aliases);
        Assert.Equal(.75f, alias.VolumeMin);
        Assert.Equal(0x4444u, alias.Flags);
        Assert.Null(alias.File!.EmbeddedOffset);
        body[file] = 3;
        Assert.Equal(0, Read().Total.Verified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PrimedAudioFollowsStreamedPathsAndUsesNativeHeader(bool pc)
    {
        int file = 16 + (pc ? 0xB8 : 0x74);
        int primed = file + 20 + 10 + (pc ? 4 : 0);
        var body = new byte[primed + 8 + 3];
        void Put(int offset, uint value) => Word(body, offset, value, pc);
        Put(0, Inline);
        Put(4, Inline);
        Put(8, 1);
        "snd\0"u8.CopyTo(body.AsSpan(12));
        Put(16 + 20, Inline);
        body[file] = 3;
        Put(file + 8, Inline);
        Put(file + 12, Inline);
        Put(file + 16, Inline);
        "dir\0a.wav\0"u8.CopyTo(body.AsSpan(file + 20));
        Put(primed, Inline);
        Put(primed + 4, 3);
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypePC.sound, GameVersion.WaW, pc, !pc);
        CheckPair(Read(), body.Length, editable: true);
        var (zone, table) = BuildPair(body, (uint)CoD5AssetTypePC.sound, GameVersion.WaW, pc, !pc, false);
        List<WaWAssetRange> ranges = [];
        CheckPair(ZoneAssetCatalog.FromTable(zone, table, 2, GameVersion.WaW, false, pc, !pc, inlineModels: ranges), body.Length, editable: true);
        var alias = Assert.Single(Assert.Single(ranges).Sound!.Aliases);
        var sound = Assert.IsType<WaWSoundFile>(alias.File);
        Assert.Equal((3, "dir", "a.wav"), ((int)sound.Type, sound.Directory, sound.Name));
        Assert.Equal(table + 16 + primed + 8, sound.EmbeddedOffset);
        Assert.Equal(3u, sound.Prime!.Size);
        Assert.Equal(sound.EmbeddedOffset, sound.Prime.Offset);
        Put(primed + 4, uint.MaxValue);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void WaWPcLargeBinkNeedsMatchingContainerLengthAndTerminator()
    {
        const int size = 10_000_001;
        var body = new byte[18 + size + 1];
        Word(body, 0, Inline);
        Word(body, 4, size, pc: true);
        Word(body, 8, Inline);
        "a.bik\0BIKi"u8.CopyTo(body.AsSpan(12));
        Word(body, 22, size - 8, pc: true);
        var raw = RawFileScanner.TryParseAt(body, 0, GameVersion.WaW, true);
        Assert.Equal(size, raw!.Data.Length);
        body[^1] = 1;
        Assert.Null(RawFileScanner.TryParseAt(body, 0, GameVersion.WaW, true));
        body[^1] = 0;
        body[22]++;
        Assert.Null(RawFileScanner.TryParseAt(body, 0, GameVersion.WaW, true));
    }

    [Theory]
    [InlineData(CoD5AssetTypePC.menufile, 12)]
    [InlineData(CoD5AssetTypePC.snddriverglobals, 0x5C04)]
    [InlineData(CoD5AssetTypePC.xanim, 0x5C)]
    [InlineData(CoD5AssetTypePC.physpreset, 0x30)]
    [InlineData(CoD5AssetTypePC.physconstraints, 0x988)]
    [InlineData(CoD5AssetTypePC.lightdef, 16)]
    [InlineData(CoD5AssetTypePC.font, 24)]
    public void WiiNamedRecordsEndAtNextAsset(CoD5AssetTypePC type, int header)
    {
        var body = new byte[header + 5];
        Word(body, 0, Inline);
        if (type == CoD5AssetTypePC.menufile) Word(body, 8, Inline);
        "test\0"u8.CopyTo(body.AsSpan(header));
        CheckPair(ReadPair(body, (uint)type, GameVersion.WaW, wii: true), body.Length,
            editable: type == CoD5AssetTypePC.physpreset);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CommonWorldCountsLightNamesAndGridChildren(bool pc)
    {
        var body = new byte[64 + 4 + 72 + 4 + 8 + 12 + 32];
        Word(body, 0, Inline);
        foreach (int field in new[] { 8, 32, 56 })
        {
            Word(body, field, 1, pc);
            Word(body, field + 4, Inline);
        }
        "map\0"u8.CopyTo(body.AsSpan(64));
        Word(body, 68 + 68, Inline);
        "sun\0"u8.CopyTo(body.AsSpan(140));
        Word(body, 160, Inline);
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypePC.com_map, GameVersion.WaW, pc, !pc);
        CheckPair(Read(), body.Length);
        Word(body, 8, 0x80000000, pc);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Theory]
    [InlineData(GameVersion.WaW, (uint)CoD5AssetTypePC.menufile, 0x120, true, false)]
    [InlineData(GameVersion.WaW, (uint)CoD5AssetTypePC.menufile, 0xC8, false, true)]
    [InlineData(GameVersion.WaW, (uint)CoD5AssetTypeXbox360.menufile, 0x138, false, false)]
    [InlineData(GameVersion.CoD4, (uint)CoD4AssetTypeXbox360.menufile, 0x134, false, false)]
    [InlineData(GameVersion.MW2, (uint)MW2AssetTypePC.menufile, 0x190, true, false)]
    public void MenuListFollowsMenuPointerArray(GameVersion game, uint type, int size, bool pc, bool wii)
    {
        var body = new byte[12 + 5 + 4 + size + 6];
        Word(body, 0, Inline);
        Word(body, 4, 1, pc);
        Word(body, 8, Inline);
        "list\0"u8.CopyTo(body.AsSpan(12));
        Word(body, 17, Inline);
        Word(body, 21, Inline);
        ",menu\0"u8.CopyTo(body.AsSpan(21 + size));
        ZoneAssetCatalog Read() => ReadPair(body, type, game, pc, wii, !pc && !wii);
        CheckPair(Read(), body.Length);
        Word(body, 4, Inline);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void PcRigidModelIncludesItsCollisionTree()
    {
        var body = new byte[0xE4 + 4 + 64 + 12 + 40 + 16 + 2];
        Word(body, 0, Inline);
        body[6] = 1;
        Word(body, 32, Inline);
        "box\0"u8.CopyTo(body.AsSpan(0xE4));
        int surface = 0xE8;
        Word(body, surface + 36, 1, true);
        Word(body, surface + 40, Inline);
        Word(body, surface + 64 + 8, Inline);
        int tree = surface + 64 + 12;
        Word(body, tree + 24, 1, true);
        Word(body, tree + 28, Inline);
        Word(body, tree + 32, 1, true);
        Word(body, tree + 36, Inline);
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypePC.xmodel, GameVersion.WaW, true);
        CheckPair(Read(), body.Length);
        Word(body, tree + 24, Inline);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void SharedTextDoesNotConsumeTheKeyOrEnableEditing()
    {
        var body = new byte[12];
        Word(body, 0, 0x30000011, true);
        Word(body, 4, Inline);
        "KEY\0"u8.CopyTo(body.AsSpan(8));
        var result = ReadPair(body, (uint)MW2AssetTypePC.localize, GameVersion.MW2, true);
        CheckPair(result, body.Length);
        Assert.Equal("KEY", result.Entries[0].Body!.Name);
    }

    [Fact]
    public void Iw4AddonIncludesEntityTerminatorAndTriggerArrays()
    {
        var body = new byte[36 + 4 + 3 + 8 + 32 + 20];
        Word(body, 0, Inline);
        Word(body, 4, Inline);
        Word(body, 8, 3);
        foreach (int field in new[] { 12, 20, 28 })
        {
            Word(body, field, 1);
            Word(body, field + 4, Inline);
        }
        "map\0{}\0"u8.CopyTo(body.AsSpan(36));
        ZoneAssetCatalog Read() => ReadPair(body, (uint)MW2AssetTypePS3.addon_map_ents, GameVersion.MW2);
        CheckPair(Read(), body.Length);
        body[42] = 42;
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void Iw4SoundIncludesLoadedDataAndCurve()
    {
        var body = new byte[12 + 4 + 100 + 16 + 28 + 4 + 3 + 136 + 4];
        Word(body, 0, Inline);
        Word(body, 4, Inline);
        Word(body, 8, 1);
        "snd\0"u8.CopyTo(body.AsSpan(12));
        Word(body, 16 + 20, Inline);
        Word(body, 16 + 80, Inline);
        body[116] = 1;
        Word(body, 120, Inline);
        Word(body, 132 + 4, 3);
        Word(body, 132 + 16, 1);
        Word(body, 132 + 20, Inline);
        Word(body, 132 + 24, Inline);
        Word(body, 167, Inline);
        "vol\0"u8.CopyTo(body.AsSpan(303));
        ZoneAssetCatalog Read() => ReadPair(body, (uint)MW2AssetTypePS3.sound, GameVersion.MW2);
        CheckPair(Read(), body.Length);
        Word(body, 132 + 4, Inline);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void PcTechniqueConsumesShaderArgumentsAndInlineLiterals()
    {
        int technique = 0xCC + 4;
        int pass = technique + 8;
        var body = new byte[pass + 20 + 8 + 16 + 5];
        Word(body, 0, Inline);
        Word(body, 12, Inline);
        "set\0"u8.CopyTo(body.AsSpan(0xCC));
        Word(body, technique, Inline);
        body[technique + 6] = 1;
        body[pass + 12] = 1;
        Word(body, pass + 16, Inline);
        body[pass + 20] = 7;
        Word(body, pass + 24, Inline);
        "pass\0"u8.CopyTo(body.AsSpan(body.Length - 5));
        ZoneAssetCatalog Read() => ReadPair(body, (uint)MW2AssetTypePC.techset, GameVersion.MW2, true);
        CheckPair(Read(), body.Length);
        Word(body, 16, 0x11223344, true);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void WiiMenuUsesCompactMultiChoiceLayout()
    {
        int menu = 21, item = menu + 0xC8 + 4;
        var body = new byte[item + 0x120 + 100 + 3];
        Word(body, 0, Inline);
        Word(body, 4, 1);
        Word(body, 8, Inline);
        "list\0"u8.CopyTo(body.AsSpan(12));
        Word(body, 17, Inline);
        Word(body, menu + 0x64, 1);
        Word(body, menu + 0xC4, Inline);
        Word(body, item - 4, Inline);
        body[item + 0x70] = 12;
        Word(body, item + 0xD8, Inline);
        Word(body, item + 0x120, Inline);
        "on\0"u8.CopyTo(body.AsSpan(body.Length - 3));
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypePC.menufile, GameVersion.WaW, wii: true);
        CheckPair(Read(), body.Length);
        Word(body, menu + 0x64, Inline);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void XboxFxIncludesInlineMaterialReference()
    {
        var body = new byte[36 + 3 + 256 + 96 + 5];
        Word(body, 0, Inline);
        Word(body, 16, 1);
        Word(body, 32, Inline);
        "fx\0"u8.CopyTo(body.AsSpan(36));
        body[39 + 0xB5] = 1;
        Word(body, 39 + 0xC0, Inline);
        Word(body, 39 + 256, Inline);
        ",mat\0"u8.CopyTo(body.AsSpan(body.Length - 5));
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypeXbox360.fx, GameVersion.WaW, xbox: true);
        CheckPair(Read(), body.Length);
        Word(body, 39 + 256 + 4, 1);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void XboxSoundConsumesAudioAndSeekTable()
    {
        var body = new byte[12 + 4 + 184 + 20 + 160 + 6 + 12];
        Word(body, 0, Inline);
        Word(body, 4, Inline);
        Word(body, 8, 1);
        "snd\0"u8.CopyTo(body.AsSpan(12));
        Word(body, 16 + 20, Inline);
        body[200] = 1;
        Word(body, 204, Inline);
        Word(body, 224, Inline);
        Word(body, 228, 6);
        Word(body, 372, 3);
        Word(body, 376, Inline);
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypeXbox360.sound, GameVersion.WaW, xbox: true);
        CheckPair(Read(), body.Length);
        var (zone, table) = BuildPair(body, (uint)CoD5AssetTypeXbox360.sound, GameVersion.WaW, false, false, true);
        Word(zone, FastFileConstants.BlockSizeLargeOffset, 0x1000);
        var catalog = ZoneAssetCatalog.ReadWaWXbox360(zone, table, 2, out var references);
        CheckPair(catalog, body.Length, editable: true);
        var loaded = Assert.Single(references!.AssetRanges[0].Sound!.Aliases).File!.Loaded!;
        Assert.Equal(table + 16 + 220, loaded.HeaderOffset);
        Assert.Equal(table + 16 + 380, loaded.EmbeddedOffset);
        Assert.Equal(6u, loaded.EmbeddedBytes);
        Assert.Equal(table + 16 + 386, loaded.TableOffset);
        Assert.Equal(3u, loaded.TableCount);
        Word(body, 372, Inline);
        Assert.Equal(0, Read().Total.Verified);
    }

    private static byte[] PcTriangleModel()
    {
        const int surface = 0xE8, positions = surface + 64, indices = positions + 96;
        var body = new byte[indices + 6];
        Word(body, 0, Inline);
        body[6] = 1;
        Word(body, 32, Inline);
        body[0x2C] = 1;
        "box\0"u8.CopyTo(body.AsSpan(0xE4));
        body[surface + 2] = 3;
        body[surface + 4] = 1;
        Word(body, surface + 12, Inline);
        Word(body, surface + 28, Inline);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(positions + 32), 2.5f);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(positions + 68), -3.5f);
        body[indices + 2] = 2;
        body[indices + 4] = 1;
        return body;
    }

    [Fact]
    public void PcViewerUsesLittleEndianPositionsAndIndices()
    {
        var (zone, model) = Preview(PcTriangleModel(), true);
        Assert.Equal(Platform.PC, model.InlinePlatform);
        Assert.True(Assert.Single(model.Surfaces).TryReadMesh(zone, out var vertices, out var faces));
        Assert.Equal(2.5f, vertices[1].X);
        Assert.Equal(-3.5f, vertices[2].Y);
        Assert.Equal(new ushort[] { 0, 2, 1 }, faces);
    }

    [Fact]
    public void PcBlendWeightsUseLittleEndianJointOffsetsAndExportWithTheBindPose()
    {
        const int header = 0xE8;
        var modelBytes = PcTriangleModel();
        modelBytes[4] = modelBytes[5] = 2;
        Word(modelBytes, 28, Inline);
        modelBytes[header + 16] = 2;
        modelBytes[header + 18] = 1;
        Word(modelBytes, header + 24, Inline);
        byte[] poses = new byte[64];
        Word(poses, 12, 0x3F800000, true);
        Word(poses, 44, 0x3F800000, true);
        byte[] body = [.. modelBytes[..header], .. poses, .. modelBytes[header..(header + 64)],
            0, 0, 64, 0, 0, 0, 64, 0, 0, 64, .. modelBytes[(header + 64)..]];
        var (zone, model) = Preview(body, true);
        var surface = Assert.Single(model.Surfaces);
        Assert.True(surface.TryReadSkin(zone, 2, out var weights));
        Assert.Equal(1, weights[1].Bone0);
        Assert.Equal(1, weights[2].Bone1);
        Assert.Equal(16384 / 65535f, weights[2].Weights.Y);
        using var output = new MemoryStream();
        Assert.Equal(2, new WaWModelMesh(model, zone, 0, 1).WriteGlb(output, "box", _ => []));
        zone[surface.PositionOffset - 4] = 65;
        Assert.False(surface.TryReadSkin(zone, 2, out _));
    }

    [Fact]
    public void WiiSkinFollowsTheDrawPositionIndexAcrossUvSeams()
    {
        const int surface = 0xE8, end = surface + 0x4C;
        var original = WiiStripModel(out int draw);
        original[4] = original[5] = 2;
        original[surface + 13] = 4;
        Word(original, surface + 20, Inline);
        // Position 1 appears twice, each time with a different UV.
        original[draw + 64 + 24 + 4] = 1;
        byte[] body = [.. original[..end], 0, 0, 0, 64, 0, 0, 0, 0, .. original[end..]];
        var (zone, model) = Preview(body, false);
        var mesh = Assert.Single(model.Surfaces);
        Assert.True(mesh.TryReadSkin(zone, 2, out var weights));
        Assert.Equal(new[] { 1, 1, 0, 0 }, weights.Select(w => w.Bone0));
        Assert.False(mesh.TryReadSkin(zone, 1, out _));
    }

    private static (byte[] Zone, WaWModel Model) Preview(byte[] body, bool pc)
    {
        var (zone, table) = BuildPair(body, (uint)CoD5AssetTypePC.xmodel, GameVersion.WaW, pc, !pc, false);
        var models = new List<WaWAssetRange>();
        CheckPair(ZoneAssetCatalog.FromTable(zone, table, 2, GameVersion.WaW, false, pc, !pc,
            inlineModels: models), body.Length);
        var model = Assert.Single(models).Model!;
        Assert.Equal(1, Assert.Single(model.Lods).SurfaceCount);
        return (zone, model);
    }

    private static void WiiDrawHeader(byte[] body, int draw, uint format, uint triangles)
    {
        Word(body, draw + 28, 3);
        Word(body, draw + 36, Inline);
        Word(body, draw + 44, Inline);
        Word(body, draw + 48, 32);
        Word(body, draw + 52, format);
        Word(body, draw + 56, 2);
        Word(body, draw + 60, triangles);
        int bindings = draw + 64;
        body[bindings] = 9;
        body[bindings + 8] = 10;
        body[bindings + 16] = 13;
    }

    private static byte[] WiiStripModel(out int draw)
    {
        const int surface = 0xE8, arrays = surface + 0x4C, pos = arrays + 96, uv = pos + 24 + 6;
        draw = uv + 16;
        int commands = draw + 64 + 24;
        var body = new byte[commands + 32];
        Word(body, 0, Inline);
        body[6] = 1;
        Word(body, 32, Inline);
        body[0x2D] = 1;
        "box\0"u8.CopyTo(body.AsSpan(0xE4));
        body[surface + 3] = 4;
        Word(body, surface + 60, 3);
        Word(body, surface + 64, Inline);
        Word(body, surface + 68, Inline);
        for (int i = 0; i < 3; i++)
        {
            int d = arrays + i * 32;
            body[d + 1] = 1;
            body[d + 3] = i == 1 ? (byte)1 : (byte)4;
            body[d + 6] = i == 2 ? (byte)4 : (byte)6;
            body[d + 9] = 1;
            Word(body, d + 28, Inline);
        }
        BinaryPrimitives.WriteInt16BigEndian(body.AsSpan(pos), -3);
        body[pos + 7] = 2;
        body[pos + 15] = 2;
        body[pos + 19] = body[pos + 21] = 2;
        body[uv + 13] = 1;
        WiiDrawHeader(body, draw, 0x1600, 2);
        byte[] strip = [0x98, 0, 4, 0,0,0,3, 0,1,0,2, 0,2,0,1, 0,3,0,0];
        strip.CopyTo(body, commands);
        return body;
    }

    [Fact]
    public void WiiDrawUsesIndependentIndexWidthsAndStripWinding()
    {
        var body = WiiStripModel(out int draw);
        var (zone, model) = Preview(body, false);
        var surfaceData = Assert.Single(model.Surfaces);
        var mesh = new WaWModelMesh(model, zone, 0, 1);
        Assert.Equal(-1.5f, mesh.Positions[0].X);
        Assert.Equal(.5f, mesh.TextureCoordinates![0].X);
        Assert.Equal(new[] { 0, 1, 2, 2, 1, 3 }, mesh.Indices);
        using var glb = new MemoryStream();
        Assert.Equal(0, mesh.WriteGlb(glb, "box", _ => throw new InvalidOperationException()));
        Assert.True(glb.ToArray().AsSpan().StartsWith("glTF"u8));

        // Invalid indices disable export. Invalid stream sizes stop the entire walk.
        int start = surfaceData.DisplayListOffset!.Value;
        zone[start + 5] = 1;
        Assert.False(new WaWModelMesh(model, zone, 0, 1).CanExport);
        zone[start + 5] = 0;
        zone[start + 2] = 20;
        Assert.False(surfaceData.TryReadMesh(zone, out _, out _));
        Word(body, draw + 48, Inline);
        Assert.Equal(0, ReadPair(body, (uint)CoD5AssetTypePC.xmodel, GameVersion.WaW, wii: true).Total.Verified);
    }

    [Fact]
    public void WiiSkinProgramUsesDisplayPositionsAndAdditionalInfluences()
    {
        const int surface = 0xE8, arrays = surface + 76, positions = arrays + 64;
        const int weights = positions + 6 * 16, program = weights + 14, uv = program + 64;
        byte[] strip = WiiStripModel(out int draw);
        var body = new byte[uv + 16 + strip.Length - draw];
        strip.AsSpan(0, arrays).CopyTo(body);
        strip.AsSpan(draw).CopyTo(body.AsSpan(uv + 16));
        body[4] = body[5] = 4;
        body[surface + 3] = 8; // The original surface has more vertices than the GX position array.
        Word(body, surface + 60, 2);
        body[arrays + 1] = 4;
        body[arrays + 3] = 4;
        Word(body, arrays + 4, Inline);
        Word(body, arrays + 8, Inline);
        Word(body, arrays + 12, Inline);
        body[arrays + 25] = 7;
        body[arrays + 26] = 1;
        Word(body, arrays + 28, 6);
        body[arrays + 33] = 1;
        body[arrays + 35] = 4;
        body[arrays + 38] = 4;
        Word(body, arrays + 60, Inline);

        // Three pairs, then a third joint on position 2 and two extra joints on position 3.
        byte[] pairs = [127, 128, 130, 80, 100, 90, 0, 45, 0, 2, 30, 35, 0, 3];
        pairs.CopyTo(body, weights);
        ushort[] commands = [11, 2, 11, 1, 15, 1, 1, 1, 4, 1, 6, 3, 12, 2, 13,
            15, 1, 1, 0x0203, 7, 1, 9, 1, 13, 10];
        for (int i = 0; i < commands.Length; i++)
            BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(program + 2 * i), commands[i]);

        var (zone, model) = Preview(body, false);
        var mesh = Assert.Single(model.Surfaces);
        Assert.True(mesh.TryReadSkin(zone, 4, out var skin));
        Assert.Equal(4, skin.Length);
        Assert.Equal(1f, skin[0].Weights.X);
        Assert.Equal(1, skin[1].Bone1);
        Assert.Equal(128 / 255f, skin[1].Weights.Y);
        Assert.Equal(2, skin[2].Bone2);
        Assert.Equal(45 / 255f, skin[2].Weights.Z);
        Assert.Equal(3, skin[3].Bone3);
        Assert.Equal(35 / 255f, skin[3].Weights.W);
        Assert.False(mesh.TryReadSkin(zone, 3, out _));

        int start = zone.Length - 18 - body.Length;
        foreach (var (field, invalid) in new[] { (weights, 1), (weights + 9, 4), (weights + 13, 2),
            (program + 1, 16), (program + 3, 3), (program + 23, 5), (program + 49, 0) })
        {
            byte saved = zone[start + field];
            zone[start + field] = (byte)invalid;
            Assert.False(mesh.TryReadSkin(zone, 4, out var failed));
            Assert.Empty(failed);
            zone[start + field] = saved;
        }
    }

    [Fact]
    public void WiiSharedModelArraysRequireVerifiedAllocationBoundaries()
    {
        const int pool = 56, first = pool + 16, names = first + 0xE8, poses = names + 4;
        const int surface = poses + 64, weights = surface + 76, indices = weights + 6;
        const int second = indices + 6 + 48, other = second + 0xE8;
        byte[] zone = new byte[other + 76 + 48];
        Word(zone, 0, (uint)zone.Length - 40);
        Word(zone, 8, 0x400);
        Word(zone, 24, 368);
        Word(zone, pool - 8, 2);
        Word(zone, pool - 4, Inline);
        foreach (var (slot, header, s) in new[] { (pool, first, surface), (pool + 8, second, other) })
        {
            Word(zone, slot, (uint)CoD5AssetTypePC.xmodel);
            Word(zone, slot + 4, Inline);
            Word(zone, header, Inline);
            zone[header + 4] = zone[header + 5] = 2;
            zone[header + 6] = 1;
            Word(zone, header + 8, header == first ? Inline : 0x80000015);
            Word(zone, header + 28, header == first ? Inline : 0x80000019);
            Word(zone, header + 32, Inline);
            zone[header + 0x2D] = 1;
            zone[s + 3] = 3;
            zone[s + 5] = 1;
            Word(zone, s + 8, header == first ? Inline : 0x800000B1);
            zone[s + 13] = 3;
            Word(zone, s + 20, header == first ? Inline : 0x800000A5);
            Word(zone, s + 72, Inline);
        }
        "one\0"u8.CopyTo(zone.AsSpan(first + 0xE4));
        "two\0"u8.CopyTo(zone.AsSpan(second + 0xE4));
        Word(zone, poses + 12, 0x3F800000);
        Word(zone, poses + 44, 0x3F800000);
        zone[weights + 3] = 64;
        zone[indices + 3] = 1;
        zone[indices + 5] = 2;

        WaWModel ReadSecond()
        {
            var models = new List<WaWAssetRange>();
            ZoneAssetCatalog.FromTable(zone, pool, 2, GameVersion.WaW, false, false, true, inlineModels: models);
            return models[1].Model!;
        }
        var model = ReadSecond();
        var mesh = Assert.Single(model.Surfaces);
        Assert.Equal(indices, mesh.IndexOffset);
        Assert.True(mesh.TryReadSkin(zone, 2, out var skin));
        Assert.Equal(1, skin[1].Bone0);
        using var glb = new MemoryStream();
        Assert.Equal(2, new WaWModelMesh(model, zone, 0, 1).WriteGlb(glb, "two", _ => []));

        Word(zone, other + 20, 0x800000A6); // Misaligned joint index.
        var invalid = ReadSecond();
        Assert.False(invalid.Surfaces[0].TryReadSkin(zone, 2, out _));
        Assert.Equal(-1, invalid.Surfaces[0].IndexOffset);
    }

    [Fact]
    public void WiiColorIndicesPrecedeUvsAndCanSplitDrawVertices()
    {
        const int surface = 0xE8, arrays = surface + 76, positions = arrays + 128;
        const int colors = positions + 18 + 6, uv = colors + 8;
        const int draw = uv + 12, bindings = draw + 64, commands = bindings + 32;
        var body = new byte[commands + 32];
        Word(body, 0, Inline);
        body[6] = 1;
        Word(body, 32, Inline);
        body[0x2D] = 1;
        "box\0"u8.CopyTo(body.AsSpan(0xE4));
        body[surface + 3] = 3;
        Word(body, surface + 60, 4);
        Word(body, surface + 64, Inline);
        Word(body, surface + 68, Inline);
        byte[] counts = [3, 1, 2, 3], strides = [6, 6, 4, 4], ids = [9, 10, 11, 13];
        WiiDrawHeader(body, draw, 0x5400, 2);
        Word(body, draw + 28, 4);
        for (int i = 0; i < 4; i++)
        {
            int field = arrays + i * 32;
            body[field + 1] = 1;
            body[field + 3] = counts[i];
            body[field + 6] = strides[i];
            Word(body, field + 28, Inline);
            body[bindings + i * 8] = ids[i];
            body[bindings + i * 8 + 3] = strides[i];
        }
        body[uv + 9] = 7;
        byte[] strip = [0x98, 0, 4, 0,0,0,2, 1,0,0,1, 2,0,0,0, 0,0,1,2];
        strip.CopyTo(body, commands);
        var (zone, model) = Preview(body, false);
        var mesh = new WaWModelMesh(model, zone, 0, 1);
        Assert.Equal(4, mesh.Positions.Length);
        Assert.Equal(7, mesh.TextureCoordinates![3].X);
        Assert.Equal(new[] { 0, 1, 2, 2, 1, 3 }, mesh.Indices);

        zone[model.Surfaces[0].DisplayListOffset!.Value + 17] = 2;
        Assert.False(model.Surfaces[0].TryReadMesh(zone, out _, out _));
    }

    [Fact]
    public void WiiFloatDrawUsesBindPositionsAndRequiresResolvedArrays()
    {
        const int surface = 0xE8, arrays = surface + 76, pos = arrays + 64;
        const int uv = pos + 48, draw = uv + 12, bindings = draw + 64, commands = bindings + 24;
        var body = new byte[commands + 32];
        Word(body, 0, Inline);
        body[6] = 1;
        Word(body, 32, Inline);
        body[0x2D] = 1;
        "arm\0"u8.CopyTo(body.AsSpan(0xE4));
        body[surface + 1] = 1;
        body[surface + 3] = 3;
        Word(body, surface + 60, 2);
        Word(body, surface + 64, Inline);
        Word(body, surface + 68, Inline);
        body[arrays + 1] = 4;
        body[arrays + 3] = 3;
        Word(body, arrays + 4, Inline);
        Word(body, arrays + 28, 3);
        body[arrays + 33] = 1;
        body[arrays + 35] = 3;
        body[arrays + 38] = 4;
        Word(body, arrays + 60, Inline);
        BinaryPrimitives.WriteSingleBigEndian(body.AsSpan(pos + 16), 4.5f);
        BinaryPrimitives.WriteSingleBigEndian(body.AsSpan(pos + 36), -3.5f);
        WiiDrawHeader(body, draw, 0x1400, 1);
        byte[] triangle = [0x90, 0, 3, 0,0,0, 1,1,1, 2,2,2];
        triangle.CopyTo(body, commands);
        var (zone, model) = Preview(body, false);
        Assert.True(model.Surfaces[0].TryReadMesh(zone, out var vertices, out _));
        Assert.Equal(4.5f, vertices[1].X);
        Assert.Equal(-3.5f, vertices[2].Y);

        Word(body, arrays + 60, 0x80000041);
        (zone, model) = Preview([..body[..uv], ..body[draw..]], false);
        Assert.False(model.Surfaces[0].HasMeshData);
        Assert.False(new WaWModelMesh(model, zone, 0, 1).CanExport);
        Word(body, arrays + 28, 2);
        Assert.Equal(0, ReadPair(body, (uint)CoD5AssetTypePC.xmodel, GameVersion.WaW, wii: true).Total.Verified);
    }

    [Fact]
    public void WiiSoundKeepsNameAndAudioInNativeOrder()
    {
        const int file = 12 + 4 + 0x74, sample = file + 20;
        var body = new byte[sample + 0xA8 + 4 + 6];
        Word(body, 0, Inline);
        Word(body, 4, Inline);
        Word(body, 8, 1);
        "snd\0"u8.CopyTo(body.AsSpan(12));
        Word(body, 16 + 20, Inline);
        body[file] = 1;
        Word(body, file + 4, Inline);
        Word(body, sample, Inline);
        Word(body, sample + 4, 6);
        Word(body, sample + 0xA4, Inline);
        "wav\0abcdef"u8.CopyTo(body.AsSpan(sample + 0xA8));
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypePC.sound, GameVersion.WaW, wii: true);
        CheckPair(Read(), body.Length, editable: true);
        var (zone, table) = BuildPair(body, (uint)CoD5AssetTypePC.sound, GameVersion.WaW, false, true, false);
        List<WaWAssetRange> ranges = [];
        ZoneAssetCatalog.FromTable(zone, table, 2, GameVersion.WaW, false, false, true, inlineModels: ranges);
        var sound = Assert.Single(Assert.Single(ranges).Sound!.Aliases).File!;
        Assert.Equal(table + 16 + sample, sound.Loaded!.HeaderOffset);
        Assert.Equal("wav", sound.Name);
        Assert.Equal(6u, sound.EmbeddedBytes);
        Assert.Equal("abcdef"u8.ToArray(), zone.AsSpan(sound.EmbeddedOffset!.Value, 6).ToArray());
        Word(body, sample + 4, Inline);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void WiiWeaponIncludesFlameTableAndEffect()
    {
        const int table = 0xAE0 + 4, fx = table + 0x1DC + 4;
        var body = new byte[fx + 0x24 + 4 + 0x100];
        Word(body, 0, Inline);
        Word(body, 2460, Inline);
        Word(body, 2468, Inline);
        "gun\0"u8.CopyTo(body.AsSpan(0xAE0));
        Word(body, table + 424, Inline);
        "hot\0"u8.CopyTo(body.AsSpan(table + 0x1DC));
        Word(body, fx, Inline);
        Word(body, fx + 16, 1);
        Word(body, fx + 32, Inline);
        "fog\0"u8.CopyTo(body.AsSpan(fx + 0x24));
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypePC.weapon, GameVersion.WaW, wii: true);
        CheckPair(Read(), body.Length, editable: true);
        Word(body, fx + 16, Inline);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void WiiDestructibleFollowsStageSoundAndPieceName()
    {
        var body = new byte[24 + 0xF8 + 4 + 9];
        Word(body, 0, Inline);
        Word(body, 8, 1);
        Word(body, 12, Inline);
        "car\0"u8.CopyTo(body.AsSpan(20));
        Word(body, 24 + 0x28 + 16, Inline);
        Word(body, 24 + 0xC8, Inline);
        Word(body, 24 + 0xF8, Inline);
        "hit\0door\0"u8.CopyTo(body.AsSpan(28 + 0xF8));
        var (_, asset) = MapPreview(body, CoD5AssetTypePC.destructibledef, false, editable: true);
        var piece = Assert.Single(asset.Destructible!.Pieces);
        Assert.Equal(5, piece.Stages.Count);
        Assert.Equal(3, piece.Stages[1].BreakSound.InlineLength);
        Assert.Equal(4, piece.Name.InlineLength);
    }

    [Fact]
    public void WiiPackAndImpactArraysPreserveFollowingRecord()
    {
        var pack = new byte[28 + 4 + 24];
        Word(pack, 0, Inline);
        Word(pack, 4, 0x304B4150);
        Word(pack, 12, 2);
        Word(pack, 24, Inline);
        "pak\0"u8.CopyTo(pack.AsSpan(28));
        ZoneAssetCatalog Pack() => ReadPair(pack, (uint)CoD5AssetTypePC.packindex, GameVersion.WaW, wii: true);
        CheckPair(Pack(), pack.Length);
        Word(pack, 32, 0x12345678);
        Word(pack, 36, 0x100);
        Word(pack, 40, 8192);
        var (_, preview) = MapPreview(pack, CoD5AssetTypePC.packindex, false);
        Assert.Equal(new WaWPackEntry(0x12345678, 0x100, 8192), preview.PackIndex!.Entries[0]);
        Word(pack, 12, 5);
        Assert.False(WaWFixedLayoutSave.Supports(Pack(), Platform.Wii));

        var impact = new byte[9 + 16 * 35 * 4];
        Word(impact, 0, Inline);
        Word(impact, 4, Inline);
        CheckPair(ReadPair(impact, (uint)CoD5AssetTypePC.impactfx, GameVersion.WaW, wii: true), impact.Length);
    }

    private static (byte[] Zone, WaWAssetRange Range) MapPreview(byte[] body, CoD5AssetTypePC type, bool pc, bool editable = false)
    {
        var (zone, table) = BuildPair(body, (uint)type, GameVersion.WaW, pc, !pc, false);
        var ranges = new List<WaWAssetRange>();
        CheckPair(ZoneAssetCatalog.FromTable(zone, table, 2, GameVersion.WaW, false, pc, !pc,
            inlineModels: ranges), body.Length, editable);
        return (zone, Assert.Single(ranges));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorldPlacementUsesExactModelSlotAndAppliesScaleOnce(bool pc)
    {
        var model = pc ? PcTriangleModel() : WiiStripModel(out _);
        var (pair, table) = BuildPair(model, (uint)CoD5AssetTypePC.xmodel, GameVersion.WaW, pc, !pc, false);
        int h = table + 16 + model.Length;
        int draw = h + (pc ? 0x25C : 0x288);
        int name = h + (pc ? 0x320 : 0x3DC);
        int bounds = name + 4;
        int instance = bounds + 28 + (pc ? 52 : 96);
        var zone = new byte[instance + (pc ? 92 : 64)];
        pair.AsSpan(0, h).CopyTo(zone);
        void Put(int offset, uint value) => Word(zone, offset, value, pc);
        void Float(int offset, float value) => Put(offset, BitConverter.SingleToUInt32Bits(value));
        Put(table + 8, (uint)CoD5AssetTypePC.gfx_map);
        Put(h, Inline);
        "map\0"u8.CopyTo(zone.AsSpan(name));
        Put(h + 24, 1);
        Put(draw, 1);
        Put(draw + 72, Inline);
        Put(draw + 76, Inline);
        Put(draw + 84, Inline);
        int basis = instance + (pc ? 16 : 0);
        float length = pc ? 1 : 0.5f;
        Float(basis + 4, length);
        Float(basis + 12, -length);
        Float(basis + 32, length);
        Float(instance + (pc ? 4 : 36), 10);
        Float(instance + (pc ? 52 : 48), 0.5f);
        Put(instance + 56, 0x80000005);
        var ranges = new List<WaWAssetRange>();
        WaWWorldModel Read()
        {
            ranges.Clear();
            var catalog = ZoneAssetCatalog.FromTable(zone, table, 2, GameVersion.WaW, false, pc, !pc,
                inlineModels: ranges);
            Assert.Equal(2, catalog.Total.Verified);
            return Assert.Single(ranges[1].GraphicsWorld!.Models);
        }

        var placement = Read();
        Assert.NotNull(placement.Model);
        Assert.Same(ranges[0].Model, placement.Model);
        Assert.Equal(bounds, placement.BoundsOffset);
        Assert.True(placement.TryReadTransform(zone, out var matrix));
        Assert.Equal(new System.Numerics.Vector3(10, 0.5f, 0),
            System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, matrix));
        var props = ranges[1].GraphicsWorld!.ReadPlacedModels(zone);
        Assert.Equal(pc ? 1 : 2, Assert.Single(props.Placements).TriangleCount);
        Assert.Equal(pc ? 1.25f : -0.75f, props.Positions[pc ? 1 : 0].Y);
        Put(instance + 56, 0x80000001); // Type word, not the model slot.
        Assert.Null(Read().Model);
        Assert.Empty(ranges[1].GraphicsWorld!.ReadPlacedModels(zone).Placements);
        Float(basis, float.NaN);
        Assert.False(placement.TryReadTransform(zone, out _));
    }

    [Fact]
    public void WiiWorldGroupRetainsItsNameAndRejectsOutOfRangeSurfaceIds()
    {
        const int group = 0x3DC + 4, ids = group + 36;
        var body = new byte[ids + 2 + 4 + 96];
        Word(body, 0, Inline);
        "map\0"u8.CopyTo(body.AsSpan(0x3DC));
        Word(body, 24, 1);
        Word(body, 64, 1);
        Word(body, 68, Inline);
        Word(body, 0x288 + 76, Inline);
        Word(body, group + 20, Inline);
        Word(body, group + 24, Inline);
        Word(body, group + 28, 512);
        Word(body, group + 32, 1u << 16);
        "hut\0"u8.CopyTo(body.AsSpan(ids + 2));
        var (_, range) = MapPreview(body, CoD5AssetTypePC.gfx_map, false);
        var entry = Assert.Single(range.GraphicsWorld!.SurfaceGroups);
        Assert.Equal("hut", entry.Name);
        Assert.Equal(512u, entry.ByteCount);
        Assert.Equal((ushort)0, Assert.Single(entry.SurfaceIndices));
        body[ids + 1] = 1;
        Assert.Equal(0, ReadPair(body, (uint)CoD5AssetTypePC.gfx_map, GameVersion.WaW, wii: true).Total.Verified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WeaponKeepsEmbeddedModelsAndResolvesOnlyExactPoolSlots(bool pc)
    {
        byte[] model = pc ? PcTriangleModel() : WiiStripModel(out _);
        var (pair, pool) = BuildPair(model, (uint)CoD5AssetTypePC.xmodel, GameVersion.WaW, pc, !pc, false);
        int h = pool + 16 + model.Length;
        int text = h + (pc ? 0x9AC : 0xAE0);
        var zone = new byte[text + 4 + model.Length + 5];
        pair.AsSpan(0, h).CopyTo(zone);
        Word(zone, pool + 8, (uint)CoD5AssetTypePC.weapon, pc);
        Word(zone, h, Inline, pc);
        Word(zone, h + 12, 0x80000005, pc);
        Word(zone, h + 16, 0x80000001, pc);
        Word(zone, h + 76, Inline, pc);
        Word(zone, h + 80, Inline, pc);
        "gun\0"u8.CopyTo(zone.AsSpan(text));
        model.CopyTo(zone, text + 4);
        "arm\0"u8.CopyTo(zone.AsSpan(text + 4 + 0xE4));
        "idle\0"u8.CopyTo(zone.AsSpan(zone.Length - 5));
        var ranges = new List<WaWAssetRange>();
        var catalog = ZoneAssetCatalog.FromTable(zone, pool, 2, GameVersion.WaW, false, pc, !pc, inlineModels: ranges);
        Assert.Equal(2, catalog.Total.Verified);
        var preview = ranges[1].WeaponPreview!;
        Assert.Equal("box", preview.ViewModels[0]);
        Assert.DoesNotContain(16, preview.FieldNames.Keys);
        Assert.Equal("arm", preview.Hands);
        Assert.Equal("idle", preview.Animations[0]);
        var embedded = Assert.Single(preview.EmbeddedModels);
        Assert.Equal("arm", embedded.Name);
        Assert.True(Assert.Single(embedded.Model.Surfaces).TryReadMesh(zone, out _, out _));
        Assert.Equal("box", ranges[0].Model!.AssetName);
        // An external name must never enable writes, even when the rest of the record parses.
        zone[text] = (byte)',';
        ranges.Clear();
        catalog = ZoneAssetCatalog.FromTable(zone, pool, 2, GameVersion.WaW, false, pc, !pc, inlineModels: ranges);
        Assert.False(catalog.Entries[1].Editable);
        Assert.Throws<InvalidDataException>(() => WaWWeaponDefinition.ApplyFixed(zone, ranges[1],
            new Dictionary<int, string> { [WaWWeaponDefinition.Damage] = "15" }));
    }

    [Fact]
    public void PcWorldUsesRelativeIndicesAndInterleavedVertices()
    {
        const int indices = 0x320 + 4, vertices = indices + 6, surface = vertices + 4 * 44;
        var body = new byte[surface + 52];
        void Put(int offset, uint value) => Word(body, offset, value, true);
        Put(0, Inline);
        "map\0"u8.CopyTo(body.AsSpan(0x320));
        Put(16, 3);
        Put(20, Inline);
        Put(24, 1);
        Put(52, 4);
        Put(56, Inline);
        Put(0x25C + 76, Inline);
        body[indices + 2] = 1;
        body[indices + 4] = 2;
        Put(vertices + 44, 0x3F800000);
        Put(vertices + 88 + 4, 0x40000000);
        Put(vertices + 132 + 8, 0x40400000);
        Put(surface + 4, 1);
        Put(surface + 8, 0x00010003);
        var (zone, range) = MapPreview(body, CoD5AssetTypePC.gfx_map, true);
        var world = range.GraphicsWorld!;
        var scene = WaWMapScene.Read(world, zone)!;
        Assert.Equal(3, scene.WorldIndices.Length);
        Assert.Equal(1f, scene.Positions[0].X);
        Assert.Equal(2f, scene.Positions[1].Y);
        Assert.Equal(3f, scene.Positions[2].Z);
        zone[world.IndexOffset] = 3;
        Assert.Null(world.ReadMesh(zone));
        Put(surface + 12, uint.MaxValue);
        Assert.Equal(0, ReadPair(body, (uint)CoD5AssetTypePC.gfx_map, GameVersion.WaW, pc: true).Total.Verified);
    }

    [Fact]
    public void WiiWorldCanReuseModelCommandsWithMatchingOrderedIndexWidths()
    {
        var (pair, pool) = BuildPair(WiiStripModel(out _), (uint)CoD5AssetTypePC.xmodel, GameVersion.WaW, false, true, false);
        int start = pair.Length - 18, surface = start + 0x3DC + 4, descriptors = surface + 96;
        int vertices = descriptors + 96, draw = vertices + 48 + 4 + 16;
        byte[] zone = new byte[draw + 64 + 24];
        pair.AsSpan(0, start).CopyTo(zone);
        Word(zone, pool + 8, (uint)CoD5AssetTypePC.gfx_map);
        Word(zone, 0, (uint)(zone.Length - pool + 16));
        // The model's 32-byte strip starts at aligned block offset 352.
        Word(zone, FastFileConstants.BlockSizeLargeOffset, 384 + 4 + 96 + 96 + 68 + 88);
        Word(zone, start, Inline);
        "map\0"u8.CopyTo(zone.AsSpan(start + 0x3DC));
        Word(zone, start + 24, 1);
        Word(zone, start + 0x288 + 76, Inline);
        Word(zone, surface + 76, 3);
        Word(zone, surface + 80, Inline);
        Word(zone, surface + 84, Inline);
        WiiDrawHeader(zone, draw, 0x4600, 2);
        Word(zone, draw + 44, 0x80000161);
        zone[draw + 72] = 11; // A color index replaces the model's normal index.
        for (int i = 0; i < 3; i++)
        {
            int d = descriptors + i * 32;
            Word(zone, d, i == 1 ? 0x00010001u : 0x00010004u);
            zone[d + 6] = zone[draw + 67 + i * 8] = (byte)(i == 0 ? 12 : 4);
            Word(zone, d + 28, Inline);
        }
        Word(zone, vertices + 12, 0x3F800000);
        Word(zone, vertices + 28, 0x40000000);
        Word(zone, vertices + 36, 0x3F800000);
        Word(zone, vertices + 40, 0x40000000);
        WaWWorldMesh? Read() => ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii)[1].GraphicsWorld!.ReadMesh(zone);
        Assert.Equal(6, Assert.IsType<WaWWorldMesh>(Read()).Indices.Length);
        Word(zone, draw + 60, 3);
        Assert.Null(Read());
        Word(zone, draw + 60, 2);
        Word(zone, draw + 52, 0x6400);
        Assert.Null(Read());
    }

    [Fact]
    public void WiiWorldResolvesSharedCoordinatesOnlyAfterCompleteAllocationWalk()
    {
        const int surface = 0x3DC + 4, descriptors = surface + 96;
        const int vertices = descriptors + 96, uv = vertices + 36, draw = uv + 12;
        const int commands = draw + 64 + 24;
        var body = new byte[commands + 12];
        Word(body, 0, Inline);
        "map\0"u8.CopyTo(body.AsSpan(0x3DC));
        Word(body, 24, 1);
        Word(body, 0x288 + 76, Inline);
        Word(body, surface + 76, 3);
        Word(body, surface + 80, Inline);
        Word(body, surface + 84, Inline);
        // Pool, name, surface, descriptors and three XYZ positions precede the UVs.
        const uint uvPointer = 0x80000001 + 16 + 4 + 96 + 96 + 36;
        for (int i = 0; i < 3; i++)
        {
            int d = descriptors + i * 32, binding = draw + 64 + i * 8;
            Word(body, d, 0x00010003);
            body[d + 6] = body[binding + 3] = (byte)(i == 0 ? 12 : 4);
            body[binding] = (byte)(i == 0 ? 9 : 12 + i);
            Word(body, d + 28, i == 2 ? uvPointer : Inline);
            Word(body, binding + 4, i == 0 ? uvPointer - 36 : uvPointer);
        }
        Word(body, vertices + 12, 0x3F800000);
        Word(body, vertices + 28, 0x40000000);
        Word(body, uv + 4, 0x00010002);
        Word(body, draw + 28, 3);
        Word(body, draw + 36, Inline);
        Word(body, draw + 44, Inline);
        Word(body, draw + 48, 12);
        Word(body, draw + 52, 0x400);
        Word(body, draw + 56, 10);
        Word(body, draw + 60, 1);
        byte[] batch = [0x90, 0, 3, 0, 0, 0, 1, 1, 1, 2, 2, 2];
        batch.CopyTo(body, commands);

        var (zone, pool) = BuildPair(body, (uint)CoD5AssetTypePC.gfx_map, GameVersion.WaW, false, true, false);
        Word(zone, 0, (uint)(zone.Length - pool + 16));
        // Command bytes start at 352 after alignment. Two localized strings follow.
        Word(zone, FastFileConstants.BlockSizeLargeOffset, 352 + 12 + 10);
        WaWWorldMesh? Read() => ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii)[0].GraphicsWorld!.ReadMesh(zone);
        var mesh = Assert.IsType<WaWWorldMesh>(Read());
        Assert.Equal(1, mesh.SurfaceCount);
        Assert.Equal(2f, mesh.Coordinates[1].Y);
        int alias = pool + 16 + descriptors + 64 + 28;
        Word(zone, alias, uvPointer + 1);
        Assert.Null(Read());
        Word(zone, alias, uvPointer + 4);
        Assert.Null(Read());
        Word(zone, alias, uvPointer);
        Word(zone, FastFileConstants.BlockSizeLargeOffset, 375);
        Assert.Null(Read());
    }

    [Fact]
    public void WiiWorldConsumesAllChannelsAndOmitsUnbackedSurfaces()
    {
        const int surface = 0x3DC + 4, descriptors = surface + 96 * 2;
        const int vertices = descriptors + 4 * 32, draw = vertices + 3 * (12 + 3 + 4 + 4);
        const int commands = draw + 64 + 4 * 8;
        var body = new byte[commands + 15];
        Word(body, 0, Inline);
        "map\0"u8.CopyTo(body.AsSpan(0x3DC));
        Word(body, 24, 2);
        Word(body, 0x288 + 76, Inline);
        Word(body, surface + 8, 0x00030001);
        Word(body, surface + 76, 4);
        Word(body, surface + 80, Inline);
        Word(body, surface + 84, Inline);
        byte[] widths = [12, 3, 4, 4], ids = [9, 10, 13, 14];
        for (int i = 0; i < 4; i++)
        {
            int d = descriptors + i * 32, binding = draw + 64 + i * 8;
            Word(body, d, 0x00010003);
            body[d + 6] = widths[i];
            Word(body, d + 28, Inline);
            body[binding] = ids[i];
            body[binding + 3] = widths[i];
        }
        Word(body, vertices + 12, 0x3F800000);
        Word(body, vertices + 28, 0x40000000);
        Word(body, draw + 28, 4);
        Word(body, draw + 36, Inline);
        Word(body, draw + 44, Inline);
        Word(body, draw + 48, 15);
        Word(body, draw + 52, 0x1400);
        Word(body, draw + 56, 10);
        Word(body, draw + 60, 1);
        byte[] batch = [0x90, 0, 3, 0, 0, 0, 0, 1, 0, 1, 0, 2, 0, 2, 1];
        batch.CopyTo(body, commands);
        var (zone, range) = MapPreview(body, CoD5AssetTypePC.gfx_map, false);
        var world = range.GraphicsWorld!;
        Assert.True(world.HasGeometry);
        Assert.True(world.GeometryOnly);
        Assert.Equal(new WaWWiiSurfaceCoverage(1, 0, 0, 1), world.WiiSurfaceCoverage());
        var mesh = world.ReadMesh(zone)!;
        Assert.Equal(1, mesh.SurfaceCount);
        Assert.Equal(2f, mesh.Positions[2].Y);
        // The final array is 12 bytes at block offset 0x100. The draw and its
        // bindings add 96 bytes, so commands start at aligned offset 0x180.
        Word(body, draw + 64 + 3 * 8 + 4, 0x80000101);
        body.AsSpan(surface, 96).CopyTo(body.AsSpan(surface + 96));
        byte[] shared = [.. body, .. body[descriptors..commands]];
        int second = body.Length + draw - descriptors;
        Word(shared, second + 44, 0x80000181);
        var (packedZone, packedRange) = MapPreview(shared, CoD5AssetTypePC.gfx_map, false);
        Assert.Equal(2, packedRange.GraphicsWorld!.ReadMesh(packedZone)!.SurfaceCount);
        Word(shared, second + 48, 14);
        var (badZone, badRange) = MapPreview(shared, CoD5AssetTypePC.gfx_map, false);
        Assert.Equal(1, badRange.GraphicsWorld!.ReadMesh(badZone)!.SurfaceCount);

        zone[range.EndOffset - 1] = 3;
        Assert.Null(world.ReadMesh(zone));
        Word(body, draw + 48, Inline);
        Assert.Equal(0, ReadPair(body, (uint)CoD5AssetTypePC.gfx_map, GameVersion.WaW, wii: true).Total.Verified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorldNavigationFollowsInlineTreeAndPackedBranches(bool pc)
    {
        var body = new byte[44 + 128 + 12 + 4 + 32 + 2];
        void Put(int offset, uint value) => Word(body, offset, value, pc);
        Put(0, 0x80000011);
        Put(4, 1);
        Put(8, Inline);
        Put(12, Inline);
        Put(20, Inline);
        Put(24, Inline);
        Put(36, 1);
        Put(40, Inline);
        body[44 + 62 + (pc ? 0 : 1)] = 1;
        Put(44 + 64, Inline);
        const int root = 44 + 128 + 12 + 4;
        Put(root + 8, Inline);
        Put(root + 12, 0x80000005);
        Put(root + 16, Inline);
        Put(root + 24, 1);
        Put(root + 28, Inline);
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypePC.game_map_sp, GameVersion.WaW, pc, !pc);
        CheckPair(Read(), body.Length);
        Put(root + 24, uint.MaxValue);
        Assert.Equal(0, Read().Total.Verified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CollisionUsesNativeByteOrderAndChecksWalkableBytes(bool pc)
    {
        const int vertices = 0x14C + 4, triangles = vertices + 36;
        var body = new byte[triangles + 6 + 4];
        void Put(int offset, uint value) => Word(body, offset, value, pc);
        Put(0, Inline);
        "map\0"u8.CopyTo(body.AsSpan(0x14C));
        Put(0x58, 3);
        Put(0x5C, Inline);
        Put(0x70, 1);
        Put(0x74, Inline);
        Put(0x78, Inline);
        Put(vertices, 0x3F800000);
        body[triangles + 2 + (pc ? 0 : 1)] = 1;
        body[triangles + 4 + (pc ? 0 : 1)] = 2;
        var (zone, range) = MapPreview(body, CoD5AssetTypePC.col_map_mp, pc);
        Assert.True(range.CollisionMap!.Value.TryReadGeometry(zone, out var points, out var faces, out _));
        Assert.Equal(1f, points[0].X);
        Assert.Equal(new ushort[] { 0, 1, 2 }, faces);
        Put(0x78, 0);
        Assert.Equal(0, ReadPair(body, (uint)CoD5AssetTypePC.col_map_mp, GameVersion.WaW, pc, !pc).Total.Verified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CollisionEntityTextRequiresAnInlinePointer(bool pc)
    {
        const int entities = 0x14C + 4;
        var body = new byte[entities + 12 + (pc ? 4 : 0)];
        Word(body, 0, Inline);
        "map\0"u8.CopyTo(body.AsSpan(0x14C));
        Word(body, 0xB4, Inline - 1, pc);
        Word(body, entities, 0x80000011, pc);
        Word(body, entities + 8, 4, pc);
        if (pc)
        {
            Word(body, entities + 4, Inline);
            "{}\n\0"u8.CopyTo(body.AsSpan(entities + 12));
        }
        var (zone, range) = MapPreview(body, CoD5AssetTypePC.col_map_sp, pc);
        var text = range.CollisionMap!.Value.MapEntities!.Value;
        Assert.Equal(4u, text.DeclaredLength);
        Assert.Equal(pc ? "{}\n" : null, text.ReadText(zone));
        Assert.Equal(pc ? 4 : 0, text.TextLength);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SharedRawNameVerifiesOnlyTheRange(bool pc)
    {
        var body = new byte[16];
        Word(body, 0, 0x80000005, pc);
        Word(body, 4, 3, pc);
        Word(body, 8, Inline);
        "abc\0"u8.CopyTo(body.AsSpan(12));
        ZoneAssetCatalog Read() => ReadPair(body, (uint)CoD5AssetTypePC.rawfile, GameVersion.WaW, pc, !pc);
        CheckPair(Read(), body.Length);
        body[^1] = 1;
        Assert.Equal(0, Read().Total.Verified);
    }

    [Fact]
    public void TruncatedBodyCannotBeRecoveredFromALaterName()
    {
        byte[] body = [255, 255, 255, 255, 0, 0, 0, 0, 0, 0, 0, 0];
        var result = ReadPair(body, (uint)CoD5AssetTypePC.xmodel, GameVersion.WaW, pc: true);
        Assert.All(result.Entries, entry => Assert.Null(entry.Body));
    }
}
