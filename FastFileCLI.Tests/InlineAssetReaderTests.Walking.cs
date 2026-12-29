using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WalkUsesSharedPlanesAndPendingPlayerClipChanges(bool pc)
    {
        var (clip, table, node, _) = ClipPair(pc);
        int graphics = table + 16;
        int plane = graphics + 4 + (pc ? 0x320 : 0x3DC);
        int collision = plane + 20;
        int side = collision + 0x14C + 72;
        // Add a surface cutting across the top of the clip. Three edge bytes
        // occupy four bytes of block space and only three in the file.
        byte[] zone = [.. clip[..graphics], .. new byte[collision - graphics],
            .. clip[graphics..(graphics + 0x14C)], .. clip[(graphics + 0x150)..(node - 2)],
            .. new byte[15], .. clip[(node - 2)..^18]];
        int brush = zone.Length - 80;
        void Put(int field, uint value) => Word(zone, field, value, pc);
        void Float(int field, float value) => Put(field, BitConverter.SingleToUInt32Bits(value));
        Put(table, (uint)CoD5AssetTypePC.gfx_map);
        Put(table + 8, (uint)CoD5AssetTypePC.col_map_mp);
        Put(24, 0x200);
        Put(graphics, 0x80000021);
        Put(graphics + 4, Inline);
        "map\0"u8.CopyTo(zone.AsSpan(plane - 4));
        Put(graphics + 8, 1);
        Put(graphics + (pc ? 0x10C : 0x148), Inline);
        Float(plane, 0.6f);
        Float(plane + 8, 0.8f);
        Float(plane + 12, 4);
        Put(collision, 0x80000021);
        Put(collision + 8, 1);
        Put(collision + 12, 0x80000041);
        Put(collision + 0x20, 1);
        Put(collision + 0x24, Inline);
        Put(collision + 0x28, 3);
        Put(collision + 0x2C, Inline);
        Put(side, 0x80000041);
        Put(brush + 28, 1);
        Put(brush + 32, pc ? 0x800000F1 : 0xE00000F1);

        WaWCollisionMap Read() => ZoneAssetCatalog.ReadWaWInlinePreviews(zone, pc ? Platform.PC : Platform.Wii)
            .Single(t => t.CollisionMap.HasValue).CollisionMap!.Value;
        var map = Read();
        Assert.True(map.SupportsWalking);
        var barrier = Assert.Single(WaWPlayerClip.Read(zone, map));
        var pending = barrier.Original;
        var walk = WaWWalkWorld.Read(zone, map, null, new Dictionary<int, WaWPropPose>(), new HashSet<int>(), _ => pending);
        Vector3 start = new(15, 5, 80);
        Assert.True(walk.TryLand(start, out var landed));
        Assert.Equal(WaWWalkWorld.EyeHeight + 5, landed.Z, 3);
        pending = pending with { BlocksPlayers = false };
        Assert.False(walk.TryLand(start, out _));
        pending = barrier.Original;
        Assert.True(walk.TryLand(start, out _));

        foreach (int field in new[] { collision, collision + 8, collision + 12, side, brush + 32, 24, plane })
        {
            uint original = FastFileConstants.ReadUInt32(zone, field, pc);
            Put(field, field == plane ? 0x7FC00000 : field == 24 ? 0x44 : original + 4);
            Assert.False(Read().SupportsWalking);
            Put(field, original);
        }
    }

    [Fact]
    public void WiiMissingNormalArrayCannotBeDecoded()
    {
        byte[] body = WiiStripModel(out _);
        int second = 0xE8 + 0x4C + 32;
        // Three 2-byte items occupy the original six bytes but supply no normal array.
        body[second + 3] = 3;
        body[second + 6] = 2;
        var (zone, model) = Preview(body, false);
        var surface = Assert.Single(model.Surfaces);
        Assert.False(surface.HasMeshData);
        Assert.False(surface.TryReadMesh(zone, out _, out _));
    }

    [Fact]
    public void WiiModelsResolveSharedDrawCommandsOnlyAtVerifiedAddresses()
    {
        byte[] source = WiiStripModel(out int draw);
        // The last 16-byte UV array begins at +0x100. The draw header and three
        // bindings take another 88 bytes. Align the resulting +0x168 to 32.
        Word(source, draw + 64 + 20, 0x80000101);
        byte[] shared = WiiStripModel(out _)[..^32];
        Word(shared, draw + 44, 0x80000181);
        var (pair, pool) = BuildPair(source, (uint)CoD5AssetTypePC.xmodel, GameVersion.WaW, false, true, false);
        byte[] zone = [.. pair[..^18], .. shared];
        Word(zone, pool + 8, (uint)CoD5AssetTypePC.xmodel);
        int second = zone.Length - shared.Length + draw;

        WaWModelSurface Read() => ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii)[1].Model!.Surfaces[0];
        Assert.True(Read().TryReadMesh(zone, out _, out var faces));
        Assert.Equal(6, faces.Length);
        foreach (int field in new[] { 44, 48, 52, 56, 60 })
        {
            uint expected = FastFileConstants.ReadUInt32(zone, second + field, false);
            Word(zone, second + field, expected + 1);
            Assert.Null(Read().DisplayListOffset);
            Word(zone, second + field, expected);
        }
    }

    private static (byte[] Zone, int Instance, int Collider) PlacementMap(bool pc)
    {
        byte[] model = pc ? PcTriangleModel() : [.. WiiStripModel(out _), .. new byte[36]];
        if (!pc)
        {
            Word(model, 0x88, 0x00010000);
            Word(model, 0x8C, Inline);
            Word(model, 0x90, 1);
            Word(model, 0xB8, 0x00010004);
            Word(model, model.Length - 8, 1);
        }
        int pool = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, pc, !pc);
        int gfx = pool + 24 + model.Length;
        int name = gfx + (pc ? 0x320 : 0x3DC);
        int instance = name + 4 + 28 + (pc ? 52 : 96);
        int clip = instance + (pc ? 92 : 64);
        int collider = clip + 0x14C + 4;
        var zone = new byte[collider + (pc ? 0 : 80)];
        void Put(int field, uint value) => Word(zone, field, value, pc);
        void Float(int field, float value) => Put(field, BitConverter.SingleToUInt32Bits(value));
        Put(0, (uint)(zone.Length - pool + 16));
        Put(pool - 8, 3);
        Put(pool - 4, Inline);
        Put(pool, (uint)CoD5AssetTypePC.xmodel);
        Put(pool + 8, (uint)CoD5AssetTypePC.gfx_map);
        Put(pool + 16, (uint)CoD5AssetTypePC.col_map_mp);
        foreach (int field in new[] { pool + 4, pool + 12, pool + 20, gfx, clip }) Put(field, Inline);
        model.CopyTo(zone, pool + 24);
        "map\0"u8.CopyTo(zone.AsSpan(name));
        "map\0"u8.CopyTo(zone.AsSpan(clip + 0x14C));
        Put(gfx + 24, 1);
        int draw = gfx + (pc ? 0x25C : 0x288);
        Put(draw, 1);
        foreach (int field in new[] { 72, 76, 84 }) Put(draw + field, Inline);
        Float(instance + (pc ? 52 : 48), 1);
        Float(instance + (pc ? 4 : 36), 20);
        Float(instance + (pc ? 0 : 52), 1500);
        Put(instance + 56, 0x80000005);
        if (!pc)
        {
            Put(clip + 16, 1);
            Put(clip + 20, Inline);
            Float(collider + 8, 20);
            Put(collider + 4, 0x80000005);
        }
        for (int i = 0; i < 3; i++)
        {
            int local = pool + 24 + (pc ? 0xAC : 0xA0) + i * 4;
            Float(local, -5);
            Float(local + 12, 5);
            Float(name + 4 + i * 4, i == 0 ? 15 : -5);
            Float(name + 16 + i * 4, i == 0 ? 25 : 5);
            Float(instance + (pc ? 16 : 0) + i * 16, 1);
            if (pc) continue;
            Float(model.Length + pool + 24 - 36 + i * 4, -5);
            Float(model.Length + pool + 24 - 24 + i * 4, 5);
            Float(collider + 20 + i * 16, 1);
            Float(collider + 56 + i * 4, -30);
            Float(collider + 68 + i * 4, 30);
        }
        return (zone, instance, collider);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FixedPlacementSavesNativeBasisBoundsAndLinkedCollision(bool pc)
    {
        using var dir = new TempDir();
        var (zone, instance, collider) = PlacementMap(pc);
        var platform = pc ? Platform.PC : Platform.Wii;
        var ranges = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform);
        var asset = ranges.Single(t => t.GraphicsWorld != null);
        var pairs = new WaWPropCollision(zone, ranges, asset.GraphicsWorld!);
        var pose = new WaWPropPose(new(200, 10, 20), new(0, 90, 0), 2);
        var edit = new WaWFixedPlacementEdit(zone, asset, 0, pose, pairs);
        var path = dir.Write("map.zone", zone);
        void Save(byte[] bytes, params WaWFixedPlacementEdit[] changes) =>
            WaWFixedLayoutSave.Save(bytes, platform, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], placements: changes);
        Assert.Throws<InvalidDataException>(() => Save(zone, edit, edit));
        Assert.Throws<InvalidDataException>(() => Save(zone,
            new WaWFixedPlacementEdit(zone, asset, 0, pose with { Scale = float.NaN }, pairs)));
        Assert.Equal(zone, File.ReadAllBytes(path));
        Save(zone, edit);
        var saved = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(() => Save(saved, edit));
        var reopened = ZoneAssetCatalog.ReadWaWInlinePreviews(saved, platform);
        var world = reopened.Single(t => t.GraphicsWorld != null).GraphicsWorld!;
        var model = Assert.Single(world.Models);
        Assert.True(model.TryReadTransform(saved, out var matrix));
        Assert.Equal(pose.Position, matrix.Translation);
        float Value(int at) => BitConverter.UInt32BitsToSingle(FastFileConstants.ReadUInt32(saved, at, pc));
        Assert.Equal(pc ? 1f : 2f, Value(instance + (pc ? 20 : 4)), 5);
        Assert.Equal(190f, Value(model.BoundsOffset), 4);
        Assert.Equal(210f, Value(model.BoundsOffset + 12), 4);
        var fresh = new WaWPropCollision(saved, reopened, world);
        if (pc) Assert.Null(fresh.Find(0));
        else
        {
            Assert.Equal(0, fresh.Find(0));
            Assert.Equal(pairs.ReadMesh(zone, 0, pose), fresh.ReadMesh(saved, 0));
            Assert.Equal(2, fresh.ReadMesh(saved, 0).Length);
            Assert.Equal(0.5f, Value(collider + 32), 5);
            zone.AsSpan(collider + 8, 72).CopyTo(saved.AsSpan(collider + 8));
        }
        int start = instance + (pc ? 4 : 0);
        zone.AsSpan(start, 52).CopyTo(saved.AsSpan(start));
        zone.AsSpan(model.BoundsOffset, 24).CopyTo(saved.AsSpan(model.BoundsOffset));
        Assert.Equal(zone, saved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FixedPlacementPreservesAxesAndReversesScaleAndTranslation(bool pc)
    {
        using var dir = new TempDir();
        var (zone, instance, _) = PlacementMap(pc);
        var platform = pc ? Platform.PC : Platform.Wii;
        string path = dir.Write("placement.zone", zone);
        byte[] Move(byte[] data, float x, float scale)
        {
            var ranges = ZoneAssetCatalog.ReadWaWInlinePreviews(data, platform);
            var asset = ranges.Single(t => t.GraphicsWorld != null);
            var pairs = new WaWPropCollision(data, ranges, asset.GraphicsWorld!);
            var pose = new WaWPropPose(new(x, 0, 0), Vector3.Zero, scale);
            WaWFixedLayoutSave.Save(data, platform, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], placements: [new(data, asset, 0, pose, pairs)]);
            return File.ReadAllBytes(path);
        }

        var translated = Move(zone, 140, 1);
        int axes = instance + (pc ? 16 : 0);
        Assert.True(translated.AsSpan(axes, 36).SequenceEqual(zone.AsSpan(axes, 36)));
        var scaled = Move(translated, 140, 2);
        Assert.Equal(pc ? 1f : 2f, BitConverter.UInt32BitsToSingle(FastFileConstants.ReadUInt32(scaled, axes, pc)));
        Assert.Equal(zone, Move(scaled, 20, 1));
    }

    [Fact]
    public void WiiCollisionOnlyLodUsesTheMatchedStaticCollider()
    {
        var (zone, _, collider) = PlacementMap(false);
        void Put(int field, uint value) => Word(zone, field, value);
        void Float(int field, float value) => Put(field, BitConverter.SingleToUInt32Bits(value));

        WaWPropCollision Read()
        {
            var ranges = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii);
            var world = ranges.Single(t => t.GraphicsWorld != null).GraphicsWorld!;
            Assert.Equal(4, world.Models[0].Model!.CollisionLod);
            return new(zone, ranges, world);
        }
        var pairs = Read();
        var triangles = pairs.ReadMesh(zone, 0);
        Assert.Equal(2, triangles.Length);
        Assert.All(triangles, t => Assert.True(t.BlocksPlayer));
        Assert.Equal(18.5f, triangles[0].A.X);
        Assert.Equal(0, pairs.Find(0));
        Float(collider + 20, 2);
        Assert.Throws<InvalidDataException>(() => Read().Find(0));
        Float(collider + 20, 1);
        Put(collider, 0x10000);
        Assert.Throws<InvalidDataException>(() => Read().Find(0));
        Put(collider, 0);
        Float(collider + 68, 10);
        Assert.Empty(Read().ReadMesh(zone, 0));
        Float(collider + 68, 30);
        Put(collider + 4, 0x80000009);
        Assert.Empty(Read().ReadMesh(zone, 0));
    }
}
