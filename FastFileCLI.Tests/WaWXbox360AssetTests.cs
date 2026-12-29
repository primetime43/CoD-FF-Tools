using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWXbox360AssetTests
{
    private const uint Inline = uint.MaxValue;
    private const int Pool = 0x34;

    private static void Word(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);

    private static byte[] Build(params (CoD5AssetTypeXbox360 Type, byte[] Body)[] assets)
    {
        int cursor = Pool + assets.Length * 8;
        var zone = new byte[cursor + assets.Sum(a => a.Body.Length)];
        Word(zone, 0, (uint)zone.Length - 0x24);
        Word(zone, 0x18, (uint)zone.Length);
        Word(zone, 0x2C, (uint)assets.Length);
        Word(zone, 0x30, Inline);
        for (int i = 0; i < assets.Length; i++)
        {
            Word(zone, Pool + 8 * i, (uint)assets[i].Type);
            Word(zone, Pool + 8 * i + 4, Inline);
            assets[i].Body.CopyTo(zone, cursor);
            cursor += assets[i].Body.Length;
        }
        return zone;
    }

    private static byte[] Triangle(bool shared)
    {
        const int surface = 0xD4 + 4;
        const int vertices = surface + 0x74;
        var model = new byte[vertices + (shared ? 0 : 3 * 32 + 6)];
        Word(model, 0, Inline);
        model[6] = 1;
        Word(model, 0x20, Inline);
        model[0x2D] = 1;
        (shared ? "two\0"u8 : "one\0"u8).CopyTo(model.AsSpan(0xD4));
        model[surface + 3] = 3;
        model[surface + 5] = 1;
        // Two pool slots, name, surface, align 16 -> block 4 + 0x90.
        Word(model, surface + 24, shared ? 0x80000091 : Inline);
        Word(model, surface + 8, shared ? 0x800000F1 : Inline);
        if (!shared)
        {
            Word(model, vertices + 32, 0x3F800000);
            Word(model, vertices + 32 + 20, 0x3C000000);
            Word(model, vertices + 64 + 4, 0x3F800000);
            Word(model, vertices + 98, 0x00010002);
        }
        return model;
    }

    private static byte[] MaterialZone(bool includeRaw = false)
    {
        byte[] Model(string name, uint pointer)
        {
            var model = new byte[0xD4 + 4 + 4];
            Word(model, 0, Inline);
            model[6] = 1;
            Word(model, 0x24, Inline);
            System.Text.Encoding.ASCII.GetBytes(name).CopyTo(model, 0xD4);
            Word(model, 0xD8, pointer);
            return model;
        }

        var material = new byte[0x60 + 5];
        Word(material, 0, Inline);
        ",mat\0"u8.CopyTo(material.AsSpan(0x60));
        var set = new byte[0xD8 + 5];
        Word(set, 0, Inline);
        ",set\0"u8.CopyTo(set.AsSpan(0xD8));
        // The optional pool entry and raw data move the first aligned material field from +28 to +48.
        var assets = new List<(CoD5AssetTypeXbox360 Type, byte[] Body)>();
        if (includeRaw)
        {
            var raw = new byte[22];
            Word(raw, 0, Inline);
            Word(raw, 4, 3);
            Word(raw, 8, Inline);
            "a.cfg\0abc\0"u8.CopyTo(raw.AsSpan(12));
            assets.Add((CoD5AssetTypeXbox360.rawfile, raw));
        }
        assets.Add((CoD5AssetTypeXbox360.xmodel, [.. Model("one", Inline), .. material]));
        assets.Add((CoD5AssetTypeXbox360.xmodel, Model("two", includeRaw ? 0x80000031 : 0x8000001D)));
        assets.Add((CoD5AssetTypeXbox360.techset, set));
        var zone = Build(assets.ToArray());
        Word(zone, 8, 0x134);
        Word(zone, 0x18, includeRaw ? 73u : 53u);
        return zone;
    }

    [Fact]
    public void XboxMaterialTracksInlineAndSharedConsumersAndExportsOnlyTheReference()
    {
        byte[] zone = MaterialZone();
        var catalog = ZoneAssetCatalog.ReadWaWXbox360(zone, Pool, 3, out var walk, collectDependencies: true);
        Assert.Equal(3, catalog.Total.Verified);
        var ranges = walk!.AssetRanges;
        var material = Assert.Single(ranges[0].MaterialDetails!);
        Assert.Equal(Platform.Xbox360, material.NativePlatform);
        Assert.Equal(",mat", material.Name);
        Assert.Equal(",set", ranges[2].Name);
        Assert.Equal(ranges[0].StartOffset + 0xDC, material.Offset);
        Assert.Equal(ranges[1].StartOffset, material.EndOffset);
        var editor = new WaWMaterialEditor(catalog, ranges);
        var links = editor.Assignments(material.Offset).ToArray();
        Assert.Equal([false, true], links.Select(l => l.IsPacked));
        foreach (var link in links)
        {
            var model = ranges[link.AssetIndex].Model!;
            Assert.Equal(model.MaterialTableOffset, link.FieldOffset);
            Assert.Same(material, Assert.Single(model.Materials).Details);
            Assert.Equal("xmodel", editor.OwnerType(link));
            Assert.Empty(editor.Replacements(link));
        }
        var graph = catalog.Dependencies!.ExternalReferences;
        Assert.Equal([0, 1], graph.Where(r => r.Target.Name == "mat").Select(r => r.SourceAssetIndex));
        Assert.Contains(graph, r => r.Target.Type == CoD5AssetTypePS3.techset && r.Target.Name == "set");

        using var buffer = new MemoryStream();
        var result = WaWMaterialExporter.Write(buffer, zone, [material.Offset], _ => throw new Exception(), Platform.Xbox360);
        Assert.Equal(new WaWMaterialExporter.Result(1, 0, 1, 0), result);
        using var zip = new System.IO.Compression.ZipArchive(buffer);
        using var json = System.Text.Json.JsonDocument.Parse(zip.GetEntry("materials.json")!.Open());
        var entry = json.RootElement.GetProperty("materials")[0];
        Assert.True(entry.GetProperty("isReference").GetBoolean());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, entry.GetProperty("definition").ValueKind);
        Assert.Equal(["one", "two"], entry.GetProperty("assignments").EnumerateArray()
            .Select(a => a.GetProperty("asset").GetString()));
        using var raw = zip.GetEntry(entry.GetProperty("packedFile").GetString()!)!.Open();
        var blob = new byte[material.EndOffset - material.Offset];
        raw.ReadExactly(blob);
        Assert.Equal(-1, raw.ReadByte());
        Assert.Equal(zone[material.Offset..material.EndOffset], blob);
    }

    [Fact]
    public void XboxStandaloneMaterialIsAReferenceAndRequiresCompleteAllocation()
    {
        var material = new byte[0x60 + 5];
        Word(material, 0, Inline);
        ",mat\0"u8.CopyTo(material.AsSpan(0x60));
        byte[] zone = Build((CoD5AssetTypeXbox360.material, material));
        Word(zone, 8, 0x60);
        Word(zone, 0x18, 13);
        var catalog = ZoneAssetCatalog.ReadVerifiedWaWXbox360(zone, out var walk);
        var range = Assert.Single(walk.AssetRanges);
        Assert.Equal(",mat", range.Material!.Value.Name);
        Assert.Equal(range.StartOffset, Assert.Single(catalog.MaterialLinks).MaterialOffset);
        Assert.Empty(new WaWMaterialEditor(catalog, walk.AssetRanges).Assignments(range.StartOffset));
        Assert.False(Assert.Single(catalog.Entries).Editable);
        Word(zone, 0x18, 14);
        Assert.Throws<InvalidDataException>(() => ZoneAssetCatalog.ReadVerifiedWaWXbox360(zone, out _));
        Assert.Throws<InvalidDataException>(() => ZoneAssetCatalog.ReadVerifiedWaWXbox360([], out _));
    }

    [Fact]
    public void XboxWeaponIconCanUseAnEarlierReferenceAndRestoreItsOriginalPointer()
    {
        static byte[] Weapon(string name, uint killIcon)
        {
            var header = new byte[WaWWeaponDefinition.HeaderSize];
            Word(header, 0, Inline);
            Word(header, 0x3D8, Inline - 1);
            Word(header, 0x610, killIcon);
            var material = new byte[0x60];
            Word(material, 0, Inline);
            var text = System.Text.Encoding.ASCII.GetBytes(name + "\0");
            return [.. header, .. text, .. material, (byte)',', .. text];
        }

        // Two pool entries, then each name precedes an aligned inserted HUD icon slot.
        byte[] zone = Build((CoD5AssetTypeXbox360.weapon, Weapon("one", 0x80000015)),
            (CoD5AssetTypeXbox360.weapon, Weapon("two", 0x80000025)));
        Word(zone, 8, WaWWeaponDefinition.HeaderSize + 0x60);
        Word(zone, 0x18, 45);
        var catalog = ZoneAssetCatalog.ReadVerifiedWaWXbox360(zone, out var walk);
        var editor = new WaWMaterialEditor(catalog, walk.AssetRanges);
        var links = catalog.MaterialLinks;
        Assert.Equal(4, links.Count);
        Assert.Empty(editor.Replacements(links[0]));
        Assert.Empty(editor.Replacements(links[1]));
        var target = Assert.Single(editor.Replacements(links[3]));
        Assert.Equal(",one", target.Name);
        var edit = new WaWFixedMaterialAssignment(editor, links[3], target);
        byte[] original = zone.ToArray(), expected = zone.ToArray();
        Word(expected, walk.AssetRanges[1].StartOffset + 0x610, 0x80000015);
        edit.Apply(zone);
        Assert.Equal(expected, zone);
        Assert.Throws<InvalidDataException>(() => edit.Apply(zone));
        Assert.Equal(expected, zone);
        var saved = ZoneAssetCatalog.ReadVerifiedWaWXbox360(zone, out var after);
        var updated = new WaWMaterialEditor(saved, after.AssetRanges);
        var restore = Assert.Single(updated.Replacements(saved.MaterialLinks[3]));
        new WaWFixedMaterialAssignment(updated, saved.MaterialLinks[3], restore).Apply(zone);
        Assert.Equal(original, zone);
    }

    [Fact]
    public void TargetBaseConversionKeepsXboxModelsAndRelocatesTheirMaterialPointer()
    {
        using var dir = new TempDir();
        byte[] original = MaterialZone(includeRaw: true);
        Word(original, 8, CoD5Definition.Xbox360MemAlloc1Value);
        string target = Path.Combine(dir.Path, "base.ff");
        string source = Path.Combine(dir.Path, "source.ff");
        string output = Path.Combine(dir.Path, "out.ff");
        FastFileSaveService.Save(dir.Write("base.zone", original), target, GameVersion.WaW, "Xbox360");
        var patch = new ZoneBuilder(GameVersion.WaW, "patch_mp", "PC")
            .AddRawFile(new RawFile("a.cfg", "abcdef"u8.ToArray()))
            .AddRawFile(new RawFile("extra.gsc", "main() {}"u8.ToArray())).Build();
        FastFileSaveService.Save(dir.Write("source.zone", patch), source, GameVersion.WaW, "PC");
        var result = FastFileConverter.ConvertWithBase(source, target, output, Platform.Xbox360, _ => true);
        Assert.True(result.Success, result.Message);
        string path = Path.Combine(dir.Path, "out.zone");
        FastFileProcessor.Decompress(output, path);
        byte[] data = File.ReadAllBytes(path);
        var catalog = ZoneAssetCatalog.ReadVerifiedWaWXbox360(data, out var walk);
        Assert.Equal(5, catalog.Entries.Count);
        var link = Assert.Single(catalog.MaterialLinks, l => l.IsPacked);
        Assert.Equal(0x8000003Du, link.Pointer); // +4 aligned growth and +8 pool bytes
        Assert.Equal(Assert.Single(walk.AssetRanges[1].MaterialDetails!).Offset, link.MaterialOffset);
        Assert.Equal(",mat", Assert.Single(walk.AssetRanges[2].Model!.Materials).Name);
        Assert.Equal(",set", walk.AssetRanges[3].Name);
        var removed = new WaWZoneRebuilder(data, Platform.Xbox360).Remove(walk.AssetRanges[4].StartOffset);
        WaWFixedLayoutSave.Save(removed, Platform.Xbox360, path, null,
            new Dictionary<int, byte[]> { [Pool + 32] = "abc"u8.ToArray() }, new Dictionary<int, string>(), [],
            rawAllocations: new Dictionary<int, int> { [Pool + 32] = 3 });
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void XboxResizeKeepsPackedMaterialBoundToItsOriginalOwner()
    {
        using var dir = new TempDir();
        byte[] original = MaterialZone(includeRaw: true);
        var path = dir.Write("materials.zone", original);
        void Resize(byte[] zone, int size) => WaWFixedLayoutSave.Save(zone, Platform.Xbox360, path, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [],
            rawAllocations: new Dictionary<int, int> { [Pool + 32] = size });

        Resize(original, 6);
        byte[] saved = File.ReadAllBytes(path);
        var catalog = ZoneAssetCatalog.ReadVerifiedWaWXbox360(saved, out var walk);
        var link = Assert.Single(catalog.MaterialLinks, l => l.IsPacked);
        Assert.Equal(0x80000035u, link.Pointer);
        Assert.Equal(Assert.Single(walk.AssetRanges[1].MaterialDetails!).Offset, link.MaterialOffset);
        Assert.Equal(",mat", Assert.Single(walk.AssetRanges[2].Model!.Materials).Name);
        Resize(saved, 3);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(0x60)]
    [InlineData(0x65 + 0xDB)]
    public void XboxMaterialRejectsUnexpectedBodyMissingMarkerAndBadAlias(int relative)
    {
        byte[] zone = MaterialZone();
        int material = Pool + 24 + 0xDC;
        zone[material + relative] = 1;
        var catalog = ZoneAssetCatalog.ReadWaWXbox360(zone, Pool, 3, out _);
        Assert.Empty(catalog.MaterialLinks);
        using var buffer = new MemoryStream();
        Assert.Throws<InvalidDataException>(() =>
            WaWMaterialExporter.Write(buffer, zone, [material], _ => [], Platform.Xbox360));
        Assert.Empty(buffer.ToArray());
    }

    [Fact]
    public void InterleavedMeshAndPackedBuffersShareExactTargets()
    {
        byte[] zone = Build((CoD5AssetTypeXbox360.xmodel, Triangle(false)),
            (CoD5AssetTypeXbox360.xmodel, Triangle(true)));
        var catalog = ZoneAssetCatalog.ReadWaWXbox360(zone, Pool, 2, out var walk);
        Assert.Equal(2, catalog.Total.Verified);
        Assert.Equal(0, catalog.Total.Editable);
        Assert.Equal(zone.Length, walk!.VerifiedEndOffset);
        Assert.Equal(["one", "two"], walk.AssetRanges.Select(a => a.Name));
        foreach (var range in walk.AssetRanges)
        {
            var surface = Assert.Single(range.Model!.Surfaces);
            Assert.True(surface.TryReadMesh(zone, out var positions, out var indices));
            Assert.Equal(1f, positions[1].X);
            Assert.Equal(1f, positions[2].Y);
            Assert.Equal(new ushort[] { 0, 1, 2 }, indices);
            Assert.True(surface.TryReadTextureCoordinates(zone, out var uv));
            Assert.Equal(1f, uv[1].X);
            Assert.True(surface.TryReadVertex(zone, 1, out _));
        }
    }

    [Fact]
    public void WeaponUsesXboxTypeAndSharedNameButCannotUsePs3Writer()
    {
        var localized = new byte[8 + 6];
        localized.AsSpan(0, 8).Fill(255);
        "gun\0k\0"u8.CopyTo(localized.AsSpan(8));
        var gun = new byte[WaWWeaponDefinition.HeaderSize];
        Word(gun, 0, 0x80000011);
        Word(gun, WaWWeaponDefinition.Damage, 42);
        byte[] zone = Build((CoD5AssetTypeXbox360.localize, localized), (CoD5AssetTypeXbox360.weapon, gun));
        var catalog = ZoneAssetCatalog.ReadWaWXbox360(zone, Pool, 2, out var walk);
        var weapon = walk!.AssetRanges[1];
        Assert.Equal("weapon", catalog.Entries[1].TypeName);
        Assert.Equal("gun", weapon.Name);
        Assert.NotNull(weapon.WeaponPreview);
        Assert.Equal(42, WaWWeaponDefinition.Field(WaWWeaponDefinition.Damage)
            .ReadBits(WaWWeaponDefinition.Header(zone, weapon)));
        Assert.False(WaWWeaponDefinition.CanEdit(weapon));
        Assert.Throws<InvalidDataException>(() => WaWWeaponDefinition.Apply(zone, weapon,
            new Dictionary<int, string> { [WaWWeaponDefinition.Damage] = "99" }));
    }

    [Fact]
    public void XboxGraphResolvesAWeaponOnlyFromAValidProvider()
    {
        static byte[] Weapon(string name)
        {
            var gun = new byte[WaWWeaponDefinition.HeaderSize + name.Length + 1];
            Word(gun, 0, Inline);
            System.Text.Encoding.ASCII.GetBytes(name, gun.AsSpan(WaWWeaponDefinition.HeaderSize));
            var bytes = Build((CoD5AssetTypeXbox360.weapon, gun));
            Word(bytes, 8, 0x1000);
            Word(bytes, 0x18, (uint)(8 + name.Length + 1));
            return bytes;
        }

        byte[] zone = Weapon(",gun");
        var catalog = ZoneAssetCatalog.ReadWaWXbox360(zone, Pool, 1, out _, collectDependencies: true);
        var link = Assert.Single(catalog.Dependencies!.ExternalReferences);
        Assert.Equal(new WaWAssetKey(CoD5AssetTypePS3.weapon, "gun"), link.Target);
        Assert.Equal(link, Assert.Single(WaWAssetDependencies.ReadZone(zone, Platform.Xbox360).Assets.ExternalReferences));

        byte[] provider = Weapon("GUN");
        Assert.True(WaWAssetDependencies.ReadZone(provider, Platform.Xbox360, false).Assets.Defines(link.Target));
        Word(provider, 0x18, 13);
        Assert.Throws<InvalidDataException>(() => WaWAssetDependencies.ReadZone(provider, Platform.Xbox360, false));
        Assert.Null(ZoneAssetCatalog.ReadWaWXbox360(provider, Pool, 1, out _, collectDependencies: true).Dependencies);
    }

    [Fact]
    public void BadSurfaceStopsAtItsSlotEvenWithValidFollowingBody()
    {
        var model = Triangle(false);
        model[0xD4 + 4 + 2] = 255;
        var zone = Build((CoD5AssetTypeXbox360.xmodel, model), (CoD5AssetTypeXbox360.xmodel, Triangle(false)));
        var catalog = ZoneAssetCatalog.ReadWaWXbox360(zone, Pool, 2, out _);
        Assert.All(catalog.Entries, entry => Assert.Null(entry.Body));
    }

    [Theory]
    [InlineData(Platform.Xbox360)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.PC)]
    public void ScriptReferencesRespectPlatformAndByteOrder(Platform platform)
    {
        using var dir = new TempDir();
        var zone = new ZoneBuilder(GameVersion.WaW, "common", platform.ToString())
            .AddRawFile(new RawFile("maps/helper.gsc", "run(){}"u8.ToArray()))
            .AddRawFile(new RawFile("settings.cfg", [1, 2]))
            .Build();
        string path = Path.Combine(dir.Path, "common.ff");
        FastFileSaveService.Save(dir.Write("common.zone", zone), path, GameVersion.WaW, platform.ToString());
        var helper = Assert.Single(WaWScriptDocument.ReadProvider(path, platform));
        var script = new WaWScriptDocument("main.gsc", @"#include maps\helper; main(){ run(); }");
        Assert.Empty(new WaWScriptWorkspace([script, helper]).Check(script));
        Assert.Throws<InvalidDataException>(() => WaWScriptDocument.ReadProvider(path,
            platform == Platform.Wii ? Platform.PC : Platform.Wii));
    }
}
