using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    private static (byte[] Zone, int Pool, int Node, int Brush) ClipPair(bool pc, bool local = false)
    {
        const uint mask = 0x08010000;
        byte[] header = new byte[0x14C], material = new byte[72], node = new byte[20];
        byte[] brush = new byte[80], corners = new byte[96];
        void Put(byte[] bytes, int offset, uint value) => Word(bytes, offset, value, pc);
        void Half(byte[] bytes, int offset)
        {
            if (pc) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), 1);
            else BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset), 1);
        }
        uint block = pc ? 0x80000001 : 0xE0000001;
        foreach (int field in new[] { 0, 0x1C, 0x44, 0x4C, 0x64, 0xA0 }) Put(header, field, Inline);
        Put(header, 0x18, 1);
        Put(header, 0x40, local ? 2u : 1u);
        Put(header, 0x48, 1);
        Put(header, 0x60, 8);
        Half(header, 0x9C);
        "clip_player"u8.CopyTo(material);
        Put(material, 68, mask);
        Half(node, 2);
        Put(node, 4, mask);
        Put(node, 8, block + 0x100);
        byte[] extra = local ? [.. node, 0, 0] : [];
        if (local) Put(extra, 8, Inline);
        Put(brush, 12, mask);
        Put(brush, 72, 8);
        Put(brush, 76, block + (local ? 0x130u : 0x118u));
        for (int axis = 0; axis < 3; axis++)
        {
            Put(brush, 16 + axis * 4, 0x41200000);
            for (int i = 0; i < 8; i++)
                if ((i & (1 << axis)) != 0) Put(corners, i * 12 + axis * 4, 0x41200000);
        }
        var (zone, pool) = BuildPair([.. header, .. "map\0"u8, .. material, 0, 0, .. node, .. extra, .. corners, .. brush],
            (uint)CoD5AssetTypePC.col_map_mp, GameVersion.WaW, pc, !pc, false);
        Put(zone, pc ? 24 : 36, 0x200);
        Put(zone, 0, (uint)(zone.Length - (pool - 16)));
        return (zone, pool, pool + 16 + header.Length + 4 + 72 + 2, zone.Length - 18 - 80);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlayerClipsToggleRestoreAndResizeInNativeOrder(bool pc)
    {
        using var dir = new TempDir();
        var (zone, pool, _, brush) = ClipPair(pc);
        var platform = pc ? Platform.PC : Platform.Wii;
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, pc, !pc);
        Assert.True(catalog.Entries[0].Editable);
        Assert.True(catalog.Entries[0].Body!.HasPlayerClips);
        var map = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform)[0].CollisionMap!.Value;
        var clip = Assert.Single(WaWPlayerClip.Read(zone, map));
        Assert.True(clip.CanResize);
        Assert.Equal(brush, clip.Offset);
        string path = dir.Write("map.zone", zone);
        void Save(byte[] source, params WaWFixedClipEdit[] edits) =>
            WaWFixedLayoutSave.Save(source, platform, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], clips: edits);
        var edit = new WaWFixedClipEdit(pool, clip, clip.Original with { BlocksPlayers = false });
        Assert.Throws<InvalidDataException>(() => Save(zone, edit, edit));
        Assert.Throws<InvalidDataException>(() => Save(zone, edit with { Pool = pool + 8 }));
        Assert.Throws<InvalidDataException>(() => Save(zone, edit with { State = edit.State with { Minimum = new(-1) } }));
        Assert.Equal(zone, File.ReadAllBytes(path));
        Save(zone, edit);
        byte[] expected = zone.ToArray();
        expected[brush + (pc ? 14 : 13)] ^= 1;
        Assert.Equal(expected, File.ReadAllBytes(path));
        Assert.Throws<InvalidDataException>(() => Save(expected, edit));
        var disabled = Assert.Single(WaWPlayerClip.Read(expected, map));
        Assert.False(disabled.Original.BlocksPlayers);
        Save(expected, new WaWFixedClipEdit(pool, disabled, clip.Original));
        Assert.Equal(zone, File.ReadAllBytes(path));

        var smaller = clip.Original with { Minimum = new Vector3(2, 0, 0) };
        Save(zone, edit with { State = smaller });
        expected = zone.ToArray();
        Word(expected, brush, 0x40000000, pc);
        for (int i = 0; i < 8; i += 2) Word(expected, brush - 96 + i * 12, 0x40000000, pc);
        Assert.Equal(expected, File.ReadAllBytes(path));
        Assert.Equal(smaller, Assert.Single(WaWPlayerClip.Read(expected, map)).Original);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AmbiguousOrInconsistentBrushReferencesStayReadOnly(bool pc)
    {
        var (zone, _, node, brush) = ClipPair(pc);
        void Reject(byte[] data)
        {
            var catalog = ZoneAssetCatalog.FromZone(data, GameVersion.WaW, false, pc, !pc);
            Assert.Equal(2, catalog.Total.Verified);
            Assert.False(catalog.Entries[0].Editable);
            var map = ZoneAssetCatalog.ReadWaWInlinePreviews(data, pc ? Platform.PC : Platform.Wii)[0].CollisionMap!.Value;
            Assert.Empty(WaWPlayerClip.Read(data, map));
        }
        Reject(ClipPair(pc, local: true).Zone);
        var invalidVertex = zone.ToArray();
        Word(invalidVertex, brush - 96, 0x7FC00000, pc);
        Reject(invalidVertex);
        foreach (int offset in new[] { node + 4, node + 8, brush + 76, node - 6, brush + 72, pc ? 24 : 36 })
        {
            var broken = zone.ToArray();
            Word(broken, offset, offset == node + 8 ? 0x80000105u : 0x10u, pc);
            Reject(broken);
        }
    }
}
