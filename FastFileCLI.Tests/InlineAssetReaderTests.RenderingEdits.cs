using System.IO.Compression;
using System.Text.Json;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeMaterialAssignmentUsesTypedSlotsAndPreservesOtherSurfaces(bool pc)
    {
        var platform = pc ? Platform.PC : Platform.Wii;
        int pool = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, pc, !pc);
        int materialSize = pc ? 0x70 : 0x60, setSize = pc ? 0xF8 : 0xD8;
        int first = pool + 16, model = first + materialSize + setSize + 8;
        int surfaces = 3 * (pc ? 64 : 76);
        int table = model + 0xE8 + surfaces, second = table + 12;
        var zone = new byte[second + materialSize + setSize + 8];
        void Put(int field, uint value) => Word(zone, field, value, pc);
        Put(0, (uint)(zone.Length - (pool - 16)));
        Put(8, 0x400);
        int slot = 16 + 12 + surfaces;
        Put(24, (uint)(slot + 12 + 4 + 8));
        Put(pool - 8, 2);
        Put(pool - 4, Inline);
        Put(pool, (uint)CoD5AssetTypePC.material);
        Put(pool + 4, Inline);
        Put(pool + 8, (uint)CoD5AssetTypePC.xmodel);
        Put(pool + 12, Inline);
        foreach (int header in new[] { first, second })
        {
            Put(header, Inline);
            Put(header + materialSize - 16, Inline);
            Put(header + materialSize + 4, Inline);
            "lit\0"u8.CopyTo(zone.AsSpan(header + materialSize + 4 + setSize));
        }
        "one\0"u8.CopyTo(zone.AsSpan(first + materialSize));
        "two\0"u8.CopyTo(zone.AsSpan(second + materialSize));
        Put(model, Inline);
        zone[model + 6] = 3;
        Put(model + 32, Inline);
        Put(model + 36, Inline);
        "box\0"u8.CopyTo(zone.AsSpan(model + 0xE4));
        Put(table, Inline - 1); // Insert a material pointer after the three-slot array.
        Put(table + 4, 0x80000005);
        Put(table + 8, 0x80000005);

        WaWMaterialEditor Read()
        {
            var ranges = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform, out var catalog);
            return new WaWMaterialEditor(catalog, ranges);
        }
        var editor = Read();
        var selected = editor.Assignments(first).First();
        Assert.Equal(table + 4, selected.FieldOffset);
        var target = Assert.Single(editor.Replacements(selected));
        Assert.Equal("two", target.Name);
        Assert.Empty(editor.Replacements(editor.Assignments(second).Single()));
        var edit = new WaWFixedMaterialAssignment(editor, selected, target);
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "edited.zone");
        void Save(params WaWFixedMaterialAssignment[] changes) =>
            WaWFixedLayoutSave.Save(zone, platform, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], assignments: changes);

        Assert.Throws<InvalidDataException>(() => Save(edit, edit));
        Assert.False(File.Exists(path));
        Save(edit);
        var original = zone.ToArray();
        edit.Apply(zone);
        Assert.Equal(zone, File.ReadAllBytes(path));
        Assert.Throws<InvalidDataException>(() => edit.Apply(zone));
        Save(edit);
        var updated = Read();
        var bindings = updated.Assets[1].Model!.Materials;
        Assert.Equal(0x80000001u + slot + 12, (long)bindings[1].Pointer);
        Assert.Equal(["two", "two", "one"], bindings.Select(b => b.Name!).ToArray());
        var changed = updated.Assignments(second).Single(l => l.IsPacked);
        new WaWFixedMaterialAssignment(updated, changed, Assert.Single(updated.Replacements(changed))).Apply(zone);
        Assert.Equal(original, zone);

        // Insert a raw file between the pool material and the model. Its resize moves
        // the material field and the block 4 insertion slot by different offsets.
        byte[] mixed = [.. zone[..(pool + 8)], .. new byte[8], .. zone[(pool + 8)..model],
            .. new byte[12], .. "a.gsc\0x\0"u8, .. zone[model..]];
        int raw = model + 8;
        Word(mixed, 0, (uint)(mixed.Length - (pool - 16)), pc);
        Word(mixed, 24, (uint)(slot + 24 + 16), pc);
        Word(mixed, pool - 8, 3, pc);
        Word(mixed, pool + 8, (uint)CoD5AssetTypePC.rawfile, pc);
        Word(mixed, pool + 12, Inline, pc);
        Word(mixed, raw, Inline, pc);
        Word(mixed, raw + 4, 1, pc);
        Word(mixed, raw + 8, Inline, pc);
        var ranges = ZoneAssetCatalog.ReadWaWInlinePreviews(mixed, platform, out var catalog);
        var mixedEditor = new WaWMaterialEditor(catalog, ranges);
        var field = mixedEditor.Assignments(first + 8).First();
        var replacement = new WaWFixedMaterialAssignment(mixedEditor, field, Assert.Single(mixedEditor.Replacements(field)));
        WaWFixedLayoutSave.Save(mixed, platform, path, null, new Dictionary<int, byte[]>(),
            new Dictionary<int, string>(), [], rawAllocations: new Dictionary<int, int> { [raw] = 6 },
            assignments: [replacement]);
        var shifted = ZoneAssetCatalog.ReadWaWInlinePreviews(File.ReadAllBytes(path), platform, out var reopened);
        var moved = reopened.MaterialLinks.Single(l => l.FieldOffset == field.FieldOffset + 5);
        Assert.Equal(second + 28 + 5, moved.MaterialOffset);
        Assert.Equal("two", shifted.Single(r => r.Model != null).Model!.Materials[1].Name);
        Assert.Equal(bindings[1].Pointer + 16 + 8, moved.Pointer);
        using var output = new MemoryStream();
        WaWMaterialExporter.Write(output, File.ReadAllBytes(path), [moved.MaterialOffset], _ => [], platform);
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        using var json = JsonDocument.Parse(archive.GetEntry("materials.json")!.Open());
        var uses = json.RootElement.GetProperty("materials")[0].GetProperty("assignments");
        Assert.Equal(2, uses.GetArrayLength());
        Assert.Equal("box", uses[1].GetProperty("asset").GetString());
        Assert.Equal("xmodel", uses[1].GetProperty("type").GetString());
        Assert.Equal(moved.FieldOffset, uses[1].GetProperty("fieldOffset").GetInt32());

        Put(table + 8, (uint)(0x80000001 + slot + 4)); // A third surface follows the second.
        Assert.Equal("Shared pointer slot", Read().ReadOnlyReason(selected));
        Assert.Throws<InvalidDataException>(() => edit.Apply(zone));
        Put(table + 8, 0x80000005);
        zone[^4] = (byte)'x'; // Different technique set.
        Assert.Empty(Read().Replacements(selected));
        Assert.Throws<InvalidDataException>(() => Save(edit));
        Put(table + 8, 0x80000006); // Inside a slot, never a valid pointer field.
        Assert.Empty(Read().Assignments(first));
    }

    [Theory]
    [InlineData(true, 59)]
    [InlineData(false, 51)]
    public void NativeMaterialMatchesOnlyTheTechSetPointerWord(bool pc, int slots)
    {
        var platform = pc ? Platform.PC : Platform.Wii;
        int size = pc ? 0xF8 : 0xD8;
        int stride = pc ? 20 : 28;
        int first = pc ? 12 : 8;
        var body = new byte[size + 4 + 8 + stride + (pc ? 16 : 8) + 4 + 5];
        Word(body, 0, Inline, pc);
        Word(body, first, 0x800000A5, pc);
        Word(body, first + (slots - 1) * 4, Inline, pc);
        if (!pc) Word(body, size - 4, 0x12345678);
        "set\0"u8.CopyTo(body.AsSpan(size));
        Word(body, size + 4, Inline, pc);
        body[size + (pc ? 10 : 11)] = 1;
        int pass = size + 12;
        Word(body, pass + 8, Inline, pc);
        if (pc)
        {
            body[pass + 13] = 2;
            Word(body, pass + 16, 0x80000201, pc);
        }
        Word(body, pass + stride, Inline, pc);
        "res\0pass\0"u8.CopyTo(body.AsSpan(body.Length - 9));
        var (zone, pool) = BuildPair(body, (uint)CoD5AssetTypePC.techset, GameVersion.WaW, pc, !pc, false);
        var (pair, start) = RenderingPair(pc);
        int material = pool + 16 + body.Length;
        zone = [.. zone[..material], .. pair[(start + 16)..^18]];
        Word(zone, pool + 8, (uint)CoD5AssetTypePC.material, pc);
        int pointer = material + (pc ? 0x60 : 0x50);
        Word(zone, pointer, 0x80000005, pc);
        zone.AsSpan(pointer - 5 - slots, slots - 1).Fill(0xFF);
        var preview = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform);
        var set = Assert.IsType<WaWTechSet>(preview[0].TechniqueSet);
        var m = Assert.Single(preview[1].MaterialDetails!);
        Assert.Same(set, m.TechniqueSet);
        Assert.Equal("set", m.TechniqueSetName);
        Assert.Equal(slots, set.Techniques.Count);
        Assert.Equal(slots, m.Settings.StateIndices.Count);
        Assert.Null(m.Settings.StateIndex(0));
        Assert.Equal(0, m.Settings.StateIndex(slots - 1));
        Assert.Equal(-1, set.Techniques[0].StartOffset);
        Assert.Empty(set.Techniques[0].Passes);
        var technique = set.Techniques[^1];
        Assert.Equal(material, technique.EndOffset);
        Assert.Equal(material - 5, technique.Name!.Value.FileOffset);
        var p = Assert.Single(technique.Passes);
        Assert.Equal(material - 9, (pc ? p.PixelShaderName : p.WiiResourceName)!.Value.FileOffset);
        Assert.Equal(pc ? 2 : 0, p.ArgumentCount);
        Word(zone, pointer, 0x80000001, pc);
        Assert.Null(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform)[1].MaterialDetails![0].TechniqueSet);
        // A malformed pass array cannot publish a partial set or a later material.
        zone.AsSpan(pool + 16 + size + 10, 2).Fill(255);
        Assert.Empty(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform));
    }

    private static (byte[] Zone, int Pool) RenderingPair(bool pc, bool shared = false)
    {
        int header = pc ? 0x70 : 0x60;
        var body = new byte[header + 4 + 32 + 8];
        Word(body, 0, Inline, pc);
        body[5] = 4;
        body[6] = body[7] = 1;
        body[header - 21] = 2;
        body[header - 19] = 1;
        Word(body, header - 12, Inline, pc);
        Word(body, header - 4, Inline, pc);
        "mat\0"u8.CopyTo(body.AsSpan(header));
        for (int i = header + 4; i < body.Length - 8; i += 16)
        {
            Word(body, i, 0xA0AB1041, pc);
            body[i + 6] = 0x13;
            body[i + 7] = pc ? (byte)2 : (byte)3;
            Word(body, i + 12, 0x80000001, pc);
        }
        Word(body, body.Length - 8, 0x18128812, pc);
        Word(body, body.Length - 4, 13, pc);
        var (zone, pool) = BuildPair(body, (uint)CoD5AssetTypePC.material, GameVersion.WaW, pc, !pc, false);
        if (shared)
        {
            int next = pool + 16 + body.Length;
            Array.Resize(ref zone, next + header + 4);
            Word(zone, pool + 8, (uint)CoD5AssetTypePC.material, pc);
            body.AsSpan(0, header + 4).CopyTo(zone.AsSpan(next));
            Word(zone, next + header - 12, 0x80000101, pc);
            zone[next + header - 19] = 0;
            Word(zone, next + header - 4, 0, pc);
        }
        Word(zone, 0, (uint)(zone.Length - (pool - 16)), pc);
        return (zone, pool);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeRenderingEditsChangeOnlyTheSelectedBindingAndHeader(bool pc)
    {
        using var dir = new TempDir();
        var (zone, pool) = RenderingPair(pc);
        var platform = pc ? Platform.PC : Platform.Wii;
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, pc, !pc);
        Assert.True(catalog.Entries[0].Editable);
        var owner = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform));
        var m = Assert.Single(owner.MaterialDetails!);
        var bits = Assert.Single(m.States.Entries).Words!.Value;
        Assert.Equal(WaWCullMode.Back, bits.Cull);
        Assert.Equal(WaWDepthTest.LessOrEqual, bits.DepthTest);
        var t = m.Textures.Entries[1];
        Assert.Equal(WaWMipFilter.Linear, t.Sampling.MipFilter);
        var sampler = WaWFixedRenderingEdit.Sampler(pool, m, 1, new(0xE2));
        var settings = WaWFixedRenderingEdit.Settings(pool, m, 43, 2, 4);
        string path = dir.Write("render.zone", zone);
        void Save(byte[] data, params WaWFixedRenderingEdit[] changes) =>
            WaWFixedLayoutSave.Save(data, platform, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], rendering: changes);

        Assert.Throws<InvalidDataException>(() => WaWFixedRenderingEdit.Sampler(pool, m, -1, new(0x13)));
        Assert.Throws<InvalidDataException>(() => WaWFixedRenderingEdit.Sampler(pool, m, 1, new(0x1A)));
        Assert.Throws<InvalidDataException>(() => WaWFixedRenderingEdit.Sampler(pool, m, 1, new(7)));
        Assert.Throws<InvalidDataException>(() => WaWFixedRenderingEdit.Settings(pool, m, 4, 1, 0));
        Assert.Throws<InvalidDataException>(() => WaWFixedRenderingEdit.Settings(pool, m, 64, 1, 1));
        Assert.Throws<InvalidDataException>(() => Save(zone, sampler, sampler));
        Assert.Throws<InvalidDataException>(() => Save(zone, WaWFixedRenderingEdit.Settings(pool + 8, m, 4, 2, 2)));
        foreach (int offset in new[] { t.SamplerOffset, t.SamplerOffset - 6, t.SamplerOffset + 6, m.Offset + 5, m.Offset + (pc ? 0x70 : 0x60) })
        {
            var stale = zone.ToArray();
            stale[offset] ^= 1;
            Assert.Throws<InvalidDataException>(() => Save(stale, sampler, settings));
        }
        Assert.Equal(zone, File.ReadAllBytes(path));

        var expected = zone.ToArray();
        expected[t.SamplerOffset] = 0xE2;
        expected[m.Offset + 5] = 43;
        expected[m.Offset + 6] = 2;
        expected[m.Offset + 7] = 4;
        Save(zone, settings, sampler);
        Assert.Equal(expected, File.ReadAllBytes(path));
        var working = zone.ToArray();
        var staged = sampler.Apply(working, platform, catalog, owner, m);
        var header = settings.Apply(working, platform, catalog, owner, m);
        Assert.Equal(expected, working);
        Assert.Throws<InvalidDataException>(() => sampler.Apply(working, platform, catalog, owner, m));
        Save(working, staged, header);
        Assert.Equal(expected, File.ReadAllBytes(path));
        Save(working, WaWFixedRenderingEdit.Sampler(pool, m, 1, t.Sampling), WaWFixedRenderingEdit.Settings(pool, m, 4, 1, 1));
        Assert.Equal(zone, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MaterialManifestIncludesNativeStateWordsAndPendingSampling(bool pc)
    {
        var (zone, pool) = RenderingPair(pc);
        var platform = pc ? Platform.PC : Platform.Wii;
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, pc, !pc);
        var owner = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform));
        var m = Assert.Single(owner.MaterialDetails!);
        WaWFixedRenderingEdit.Sampler(pool, m, 1, new(0xE2)).Apply(zone, platform, catalog, owner, m);
        WaWFixedRenderingEdit.Settings(pool, m, 43, 2, 4).Apply(zone, platform, catalog, owner, m);
        using var output = new MemoryStream();
        WaWMaterialExporter.Write(output, zone, [m.Offset], _ => throw new InvalidOperationException(), platform);
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        using var json = JsonDocument.Parse(archive.GetEntry("materials.json")!.Open());
        var def = json.RootElement.GetProperty("materials")[0].GetProperty("definition");
        Assert.Equal(43, def.GetProperty("settings").GetProperty("sortKey").GetInt32());
        Assert.Equal(pc ? 59 : 51, def.GetProperty("settings").GetProperty("stateIndices").GetArrayLength());
        var state = def.GetProperty("renderStates")[0];
        Assert.Equal(0x18128812u, state.GetProperty("word0").GetUInt32());
        Assert.Equal("Back", state.GetProperty("decoded").GetProperty("cull").GetString());
        Assert.True(def.GetProperty("textures")[1].GetProperty("sampling").GetProperty("clampU").GetBoolean());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PackedTextureTablesBlockSamplerWritesButLeavePrivateSettingsEditable(bool pc)
    {
        using var dir = new TempDir();
        var (zone, pool) = RenderingPair(pc, shared: true);
        var platform = pc ? Platform.PC : Platform.Wii;
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, pc, !pc);
        Assert.False(WaWFixedRenderingEdit.SupportsSamplers(catalog, platform));
        var owner = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform)[0];
        var m = Assert.Single(owner.MaterialDetails!);
        var sampler = WaWFixedRenderingEdit.Sampler(pool, m, 0, new(0xE2));
        string path = dir.Write("shared.zone", zone);
        void Save(WaWFixedRenderingEdit change) => WaWFixedLayoutSave.Save(zone, platform, path, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [], rendering: [change]);
        Assert.Throws<InvalidDataException>(() => sampler.Apply(zone, platform, catalog, owner, m));
        Assert.Throws<InvalidDataException>(() => Save(sampler));
        Assert.Equal(zone, File.ReadAllBytes(path));
        Save(WaWFixedRenderingEdit.Settings(pool, m, 4, 2, 2));
        Assert.Equal(2, File.ReadAllBytes(path)[m.Offset + 6]);
    }
}
