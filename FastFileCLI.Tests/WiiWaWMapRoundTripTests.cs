using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WiiWaWMapRoundTripTests
{
    [Fact]
    public void WorldSurfacesResolvePackedMaterialSlotsAndExportTheirTextures()
    {
        string? folder = Environment.GetEnvironmentVariable("WAW_WII_SAMPLES");
        if (string.IsNullOrWhiteSpace(folder)) return;
        string input = Path.Combine(folder, "mp_makin.ff");
        if (!File.Exists(input)) return;
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "map.zone");
        FastFileProcessor.Decompress(input, path);
        byte[] zone = File.ReadAllBytes(path);
        var assets = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii, out var catalog);
        var world = assets.Single(r => r.GraphicsWorld != null).GraphicsWorld!;
        int packed = 0;
        foreach (var link in catalog.MaterialLinks)
        {
            if (!link.IsPacked || world.MaterialSurfaceIndex(link.FieldOffset) is not int index) continue;
            var material = world.Surfaces[index].Material;
            Assert.Equal(link.Pointer, material.Pointer);
            Assert.Equal(link.MaterialOffset, material.Details?.Offset);
            packed++;
        }
        Assert.True(packed > 1_800);
        var scene = Assert.IsType<WaWMapScene>(WaWMapScene.Read(world, zone));
        using var stream = new MemoryStream();
        var export = WaWMapGlb.Write(stream, "map", scene, [], _ => [1, 2, 3]);
        Assert.Equal(new WaWWiiSurfaceCoverage(506, 13, 1_328, 0), world.WiiSurfaceCoverage());
        Assert.Equal(506, scene.SurfaceCount);
        Assert.Equal(20_568, scene.WorldIndices.Length / 3);
        Assert.Equal(1_735, scene.Props.Count);
        Assert.Equal(260_539, export.Triangles);
        Assert.Equal(100, export.Textures);
        Assert.Equal(250_292, export.TexturedTriangles);
    }

    [Fact]
    public void SharedWiiCharacterSkinFollowsAnAnimationFromTheSameFile()
    {
        string? folder = Environment.GetEnvironmentVariable("WAW_WII_SAMPLES");
        if (string.IsNullOrWhiteSpace(folder)) return;
        string input = Path.Combine(folder, "ber1.ff");
        if (!File.Exists(input)) return;
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "character.zone");
        FastFileProcessor.Decompress(input, path);
        byte[] zone = File.ReadAllBytes(path);
        var catalog = ZoneAssetCatalog.FromZone(zone, FastFileInfo.FromFile(input));
        var assets = new List<WaWAssetRange>();
        ZoneAssetCatalog.FromTable(zone, catalog.Entries[0].PoolOffset, catalog.Entries.Count, GameVersion.WaW,
            false, false, true, inlineModels: assets);
        var model = assets.Single(x => x.Name == "charw_rus_guard_3_player" && x.Model != null).Model!;
        var clip = assets.Single(x => x.Name == "ch_berlin1_intro_guy02" && x.Animation != null).Animation!;
        var bones = model.ReadBones(zone);
        var rig = WaWXAnimRig.Match(clip, bones);
        Assert.NotNull(rig);
        var pose = clip.DecodePose(zone, out var error);
        Assert.True(pose != null, error);
        var start = rig.Sample(pose, 0, false);
        var middle = rig.Sample(pose, clip.FrameCount / 2f, false);
        Assert.Contains(start.Zip(middle), pair => Vector3.Distance(pair.First, pair.Second) > 0.01f);

        var surface = model.Surfaces[0];
        Assert.True(surface.TryReadMesh(zone, out var vertices, out _));
        Assert.True(surface.TryReadSkin(zone, bones.Length, out var skin));
        Assert.Equal(vertices.Length, skin.Length);
        Assert.Contains(skin, s => s.Weights.Z > 0);
        Assert.All(skin, s =>
        {
            Assert.InRange(s.Weights.X + s.Weights.Y + s.Weights.Z + s.Weights.W, 0.99999f, 1.00001f);
            Assert.InRange(s.Bone0, 0, bones.Length - 1);
            Assert.InRange(s.Bone1, 0, bones.Length - 1);
            Assert.InRange(s.Bone2, 0, bones.Length - 1);
            Assert.InRange(s.Bone3, 0, bones.Length - 1);
        });
    }

    [Fact]
    public void ResizeBeforeMapMovesPlanePointersButPreservesCollisionAddresses()
    {
        using var dir = new TempDir();
        const uint block4 = 0x80000001, block7 = 0xE0000001, inline = uint.MaxValue;
        const int raw = 80, game = raw + 22, roots = game + 48, collision = roots + 32;
        const int side = collision + 0x14C + 20, partitions = side + 12 + 2 + 28;
        var source = new byte[partitions + 40];
        void Word(int field, uint value) => FastFileConstants.WriteUInt32(source, field, value, false);
        static uint Read(byte[] data, int field) => FastFileConstants.ReadUInt32(data, field, false);
        static ZoneAssetCatalog Catalog(byte[] data) => ZoneAssetCatalog.FromZone(data, GameVersion.WaW, false, false, true);
        Word(0, (uint)source.Length - 40);
        Word(24, 92);
        Word(36, 84);
        Word(48, 3);
        Word(52, inline);
        Word(56, (uint)CoD5AssetTypePC.rawfile);
        Word(64, (uint)CoD5AssetTypePC.game_map_mp);
        Word(72, (uint)CoD5AssetTypePC.col_map_mp);
        for (int i = 60; i < raw; i += 8) Word(i, inline);

        Word(raw, inline);
        Word(raw + 4, 3);
        Word(raw + 8, inline);
        "a.cfg\0abc\0"u8.CopyTo(source.AsSpan(raw + 12));
        Word(game, inline);
        Word(game + 36, 2);
        Word(game + 40, inline);
        "map\0"u8.CopyTo(source.AsSpan(game + 44));
        Word(roots + 8, block4 + 56); // Second 16-byte node.
        Word(roots + 16, uint.MaxValue); // Leaf.

        Word(collision, block4 + 34);
        void ArrayAt(int field, uint count)
        {
            Word(collision + field, count);
            Word(collision + field + 4, inline);
        }
        ArrayAt(8, 1); // Plane in block 4.
        ArrayAt(0x20, 1); // Side in block 7 points back into block 4.
        Word(side, block4 + 72);
        ArrayAt(0x28, 2); // Two edge bytes, then two bytes of alignment in memory only.
        ArrayAt(0x7C, 1);
        ArrayAt(0x84, 2);
        source[partitions + 1] = 1;
        Word(partitions + 16, block7 + 16);
        Word(partitions + 36, block7 + 44); // Empty span at the end of the border array.

        string zone = dir.Write("map.zone", source);
        byte[] Resize(byte[] data, int length)
        {
            WaWFixedLayoutSave.Save(data, Platform.Wii, zone, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], rawAllocations: new Dictionary<int, int> { [raw] = length });
            return File.ReadAllBytes(zone);
        }

        var catalog = Catalog(source);
        ZoneHeaderField CollisionField() => ZoneHeaderInspector.Build(source, GameVersion.WaW, false, false, true,
            false, source.Length, catalog: catalog).Fields.Single(f => f.ByteOffset == 36);
        Assert.True(catalog.CanResizeRawFile(raw));
        Assert.Equal("BlockSizeIndex", CollisionField().Name);
        Assert.Contains("Collision", CollisionField().DisplayName);
        Assert.Equal(ZoneFieldSeverity.Good, CollisionField().Severity);
        var expanded = Resize(source, 6);
        Assert.Equal(96u, Read(expanded, 24));
        Assert.Equal(84u, Read(expanded, 36));
        Assert.Equal(block4 + 37, Read(expanded, collision + 3));
        Assert.Equal(block4 + 60, Read(expanded, roots + 8 + 3));
        Assert.Equal(block4 + 76, Read(expanded, side + 3));
        Assert.Equal(block7 + 16, Read(expanded, partitions + 16 + 3));
        Assert.Equal(block7 + 44, Read(expanded, partitions + 36 + 3));
        var restored = Resize(expanded, 3);
        Assert.Equal(source, restored);

        void Reject(int field, uint invalid)
        {
            Word(field, invalid);
            Assert.False(Catalog(source).CanResizeRawFile(raw));
            Assert.Throws<InvalidDataException>(() => Resize(source, 6));
            Assert.Equal(restored, File.ReadAllBytes(zone));
            Word(field, Read(restored, field));
        }
        Reject(partitions + 16, block4 + 16);
        Reject(partitions + 16, block7 + 44);
        Reject(roots + 8, block4 + 57);
        Reject(36, 85);
        Word(36, 85);
        Assert.NotEqual(ZoneFieldSeverity.Good, CollisionField().Severity);
        var invalid = ZoneHeaderInspector.Build(source, GameVersion.WaW, false, false, true, false, source.Length);
        Assert.Equal(ZoneFieldSeverity.Warning, invalid.OverallSeverity);
        Assert.Contains("Block 7", invalid.Health);
    }

    [Theory]
    [InlineData("code_post_gfx.ff", 144, 35)]
    [InlineData("code_post_gfx_mp.ff", 120, 31)]
    [InlineData("common.ff", 59, 1)]
    [InlineData("common_mp.ff", 160, 0)]
    [InlineData("ber1.ff", 55, 0)]
    [InlineData("ber3.ff", 46, 0)]
    [InlineData("ber3b.ff", 34, 0)]
    // Includes the final nonempty raw file with a shared map name.
    [InlineData("mp_castle.ff", 33, 0)]
    [InlineData("mp_hangar.ff", 23, 0)]
    [InlineData("mp_makin.ff", 32, 0)]
    public void MixedZoneResizeRestoresEveryByte(string name, int expectedFiles, int expectedTables)
    {
        string? folder = Environment.GetEnvironmentVariable("WAW_WII_SAMPLES");
        if (string.IsNullOrWhiteSpace(folder)) return;
        string input = Path.Combine(folder, name);
        if (!File.Exists(input)) return;
        var info = FastFileInfo.FromFile(input);
        using var dir = new TempDir();
        string zone = Path.Combine(dir.Path, "working.zone");
        string output = Path.Combine(dir.Path, "copy.ff");
        FastFileProcessor.Decompress(input, zone);
        var source = File.ReadAllBytes(zone);
        byte[] Resize(byte[] data, int direction)
        {
            var catalog = ZoneAssetCatalog.FromZone(data, info);
            var report = ZoneHeaderInspector.Build(data, GameVersion.WaW, false, false, true, false, data.Length, catalog: catalog);
            Assert.Contains("Blocks 4 and 7 checked", report.Health);
            Assert.Equal(expectedTables, catalog.ResolvedTables.Count);
            Assert.DoesNotContain(catalog.ResolvedTables.Values.SelectMany(t => t.Cells), c => c.IsUnresolved);
            var files = RawFileScanner.ReadVerified(data, catalog, GameVersion.WaW, false, includeFooter: false);
            var sizes = new Dictionary<int, int>();
            foreach (var file in files.Where(f => catalog.CanResizeRawFile(f.HeaderOffset)))
                sizes.Add(file.HeaderOffset, file.DataSize + direction * (4 + sizes.Count % 17));
            Assert.Equal(expectedFiles, sizes.Count);
            WaWFixedLayoutSave.Save(data, Platform.Wii, zone, output, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], info.IsSigned, input, rawAllocations: sizes);
            FastFileProcessor.Decompress(output, zone);
            return File.ReadAllBytes(zone);
        }

        byte[] expanded = Resize(source, 1);
        Assert.True(expanded.Length > source.Length);
        const int block7 = FastFileConstants.WaWWiiCollisionBlockOffset;
        Assert.Equal(FastFileConstants.ReadUInt32(source, block7, false), FastFileConstants.ReadUInt32(expanded, block7, false));
        Assert.True(source.AsSpan().SequenceEqual(Resize(expanded, -1)));
    }

    [Fact]
    public void DestructibleModelsStayLinkedAcrossHealthAndThresholdEdits()
    {
        string? folder = Environment.GetEnvironmentVariable("WAW_WII_SAMPLES");
        if (string.IsNullOrWhiteSpace(folder)) return;
        string input = Path.Combine(folder, "ber1.ff");
        using var dir = new TempDir();
        string zone = Path.Combine(dir.Path, "working.zone");
        string output = Path.Combine(dir.Path, "copy.ff");
        FastFileProcessor.Decompress(input, zone);
        var source = File.ReadAllBytes(zone);
        static WaWAssetRange Vehicle(byte[] bytes) =>
            ZoneAssetCatalog.ReadWaWInlinePreviews(bytes, Platform.Wii).Single(a => a.Name == "dest_mercedesw136" && a.Destructible != null);

        byte[] Save(byte[] bytes, WaWAssetRange asset, int health, float threshold)
        {
            WaWFixedLayoutSave.Save(bytes, Platform.Wii, zone, output, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], FastFileInfo.FromFile(input).IsSigned, input,
                destructibles: [WaWFixedDestructibleEdit.BaseHealth(asset, 5, health),
                    WaWFixedDestructibleEdit.BreakHealth(asset, 5, 0, threshold)]);
            FastFileProcessor.Decompress(output, zone);
            return File.ReadAllBytes(zone);
        }

        var car = Vehicle(source);
        var original = car.Destructible!.Pieces[5];
        Assert.Equal(26, car.Destructible.Pieces.Count);
        Assert.True(original.Stages[0].Model?.Surfaces.Count > 0);
        var edited = Save(source, car, 250, 0.32f);
        var reopened = Vehicle(edited);
        var piece = reopened.Destructible!.Pieces[5];
        Assert.Equal(250, piece.BaseHealth);
        Assert.Equal(0.32f, piece.Stages[0].BreakHealth);
        Assert.Equal(original.Stages[0].Model!.AssetName, piece.Stages[0].Model!.AssetName);
        Assert.True(source.AsSpan().SequenceEqual(Save(edited, reopened, original.BaseHealth, original.Stages[0].BreakHealth)));
    }

    [Theory]
    [InlineData("ber1.ff")]
    [InlineData("mp_makin.ff")]
    public void NavigationAndLightEditsRoundTripTogether(string name)
    {
        string? folder = Environment.GetEnvironmentVariable("WAW_WII_SAMPLES");
        if (string.IsNullOrWhiteSpace(folder)) return;
        string input = Path.Combine(folder, name);
        var info = FastFileInfo.FromFile(input);
        using var dir = new TempDir();
        string zone = Path.Combine(dir.Path, "working.zone");
        string output = Path.Combine(dir.Path, "copy.ff");
        byte[] Read(string path)
        {
            FastFileProcessor.Decompress(path, zone);
            return File.ReadAllBytes(zone);
        }

        byte[] source = Read(input);
        static (WaWAssetRange Game, WaWAssetRange Common) Worlds(byte[] data)
        {
            var ranges = ZoneAssetCatalog.ReadWaWInlinePreviews(data, Platform.Wii);
            return (ranges.Single(r => r.Navigation != null), ranges.Single(r => r.PrimaryLights != null));
        }
        var (game, common) = Worlds(source);
        var raw = RawFileScanner.ReadVerified(source, ZoneAssetCatalog.FromZone(source, info), GameVersion.WaW,
            false, includeFooter: false).First(f => f.HeaderOffset < game.StartOffset);
        var graph = game.Navigation!;
        Assert.True(graph.CanEditLinks);
        int node = Enumerable.Range(0, graph.Nodes.Count).First(i => graph.Nodes[i].Links.Count > 0);
        var original = common.PrimaryLights!.First(l => l.Type == 1);
        var updated = original with { Color = original.Color + Vector3.UnitY };
        byte[] Save(byte[] bytes, WaWNavigationGraph current, bool remove, WaWPrimaryLight from, WaWPrimaryLight to)
        {
            var links = new Dictionary<(int, int), bool> { [(node, 0)] = remove };
            WaWFixedLayoutSave.Save(bytes, Platform.Wii, zone, output, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], info.IsSigned, input,
                lights: [new(common.PoolOffset, from, to)], navigation: [new(game.PoolOffset, current, links)],
                rawAllocations: new Dictionary<int, int> { [raw.HeaderOffset] = raw.DataSize + (remove ? 37 : 0) });
            return Read(output);
        }

        var edited = Save(source, graph, true, original, updated);
        var (reopened, lights) = Worlds(edited);
        Assert.True(reopened.Navigation!.Nodes[node].Links[0].IsRemoved);
        Assert.Equal(game.StartOffset + 37, reopened.StartOffset);
        var light = lights.PrimaryLights![original.Index];
        Assert.Equal(updated.Color, light.Color);
        Assert.Equal(original.RecordOffset + (raw.HeaderOffset < common.StartOffset ? 37 : 0), light.RecordOffset);
        var restored = Save(edited, reopened.Navigation, false, light, light with { Color = original.Color });
        Assert.True(source.AsSpan().SequenceEqual(restored));
    }
}
