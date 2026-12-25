using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class InlineAssetReaderTests
{
    private const uint Inline = uint.MaxValue;

    private static void Word(byte[] bytes, int offset, uint value, bool pc = false)
    {
        if (pc) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
        else BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
    }

    // Follow each body with a real second structure so a one-byte error is observable.
    private static ZoneAssetCatalog ReadPair(byte[] body, uint type, GameVersion game,
        bool pc = false, bool wii = false, bool xbox = false)
    {
        int table = FastFileConstants.GetZoneHeaderSize(game, xbox, pc);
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
        return ZoneAssetCatalog.FromTable(zone, table, 2, game, xbox, pc, wii);
    }

    private static void CheckPair(ZoneAssetCatalog catalog, int length)
    {
        var first = catalog.Entries[0];
        var next = catalog.Entries[1];
        Assert.Equal(2, catalog.Total.Verified);
        Assert.False(first.Editable);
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
        Word(body, 28, Inline);
        "set\0"u8.CopyTo(body.AsSpan(size));
        Word(body, size + 4, Inline);
        body[size + 4 + (pc ? 6 : 7)] = 1;
        "pass\0"u8.CopyTo(body.AsSpan(body.Length - 5));
        ZoneAssetCatalog Read() => ReadPair(body, type, game, pc, wii, game == GameVersion.CoD4);
        CheckPair(Read(), body.Length);
        body.AsSpan(size + 10, 2).Fill(255);
        Assert.Equal(0, Read().Total.Verified);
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
        Word(body, 372, Inline);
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
