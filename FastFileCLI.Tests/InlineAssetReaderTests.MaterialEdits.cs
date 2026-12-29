using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    private static (byte[] Zone, int Pool) MaterialPair(bool pc, bool shared = false)
    {
        int header = pc ? 0x70 : 0x60;
        byte[] body = new byte[header + 4 + 32];
        Word(body, 0, Inline, pc);
        body[header - 20] = 1;
        Word(body, header - 8, Inline, pc);
        "mat\0"u8.CopyTo(body.AsSpan(header));
        Word(body, header + 4, 0x12345678, pc);
        "colorTint"u8.CopyTo(body.AsSpan(header + 8));
        Word(body, header + 20, 0x3F800000, pc);
        var (zone, pool) = BuildPair(body, (uint)CoD5AssetTypePC.material, GameVersion.WaW, pc, !pc, false);
        if (shared)
        {
            int next = pool + 16 + body.Length;
            Array.Resize(ref zone, next + header + 4);
            Word(zone, pool + 8, (uint)CoD5AssetTypePC.material, pc);
            body.AsSpan(0, header + 4).CopyTo(zone.AsSpan(next));
            Word(zone, next + header - 8, 0x80000101, pc);
        }
        Word(zone, 0, (uint)(zone.Length - (pool - 16)), pc);
        return (zone, pool);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MaterialVectorRoundTripsInNativeOrder(bool pc)
    {
        using var dir = new TempDir();
        var (zone, pool) = MaterialPair(pc);
        var platform = pc ? Platform.PC : Platform.Wii;
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, pc, !pc);
        Assert.True(catalog.Entries[0].Editable);
        var owner = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform));
        var material = Assert.Single(owner.MaterialDetails!);
        var c = Assert.Single(material.Constants.Entries);
        Assert.Equal(Vector4.UnitX, c.Value);
        var edit = new WaWFixedMaterialEdit(pool, pool + 16, 0, c, new(-2, 3, 0.5f, 1));
        string path = dir.Write("material.zone", zone);
        void Save(byte[] data, params WaWFixedMaterialEdit[] changes) =>
            WaWFixedLayoutSave.Save(data, platform, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], materials: changes);

        foreach (var invalid in new[] {
            edit with { Pool = pool + 8 }, edit with { Header = pool + 17 }, edit with { Index = -1 },
            edit with { Expected = c with { ValueOffset = c.ValueOffset + 4 } },
            edit with { Expected = c with { Value = Vector4.Zero } },
            edit with { Expected = c with { NameHash = 2 } },
            edit with { Value = new(float.NaN) }, edit with { Value = new(float.PositiveInfinity) }
        })
            Assert.Throws<InvalidDataException>(() => Save(zone, invalid));
        Assert.Throws<InvalidDataException>(() => Save(zone, edit, edit));
        Assert.Equal(zone, File.ReadAllBytes(path));

        Save(zone, edit);
        byte[] expected = zone.ToArray();
        Word(expected, c.ValueOffset, 0xC0000000, pc);
        Word(expected, c.ValueOffset + 4, 0x40400000, pc);
        Word(expected, c.ValueOffset + 8, 0x3F000000, pc);
        Word(expected, c.ValueOffset + 12, 0x3F800000, pc);
        Assert.Equal(expected, File.ReadAllBytes(path));
        var working = zone.ToArray();
        edit.Apply(working, platform, catalog, owner, material);
        Assert.Equal(expected, working);
        Assert.Throws<InvalidDataException>(() => edit.Apply(working, platform, catalog, owner, material));
        Save(working, edit with { Expected = material.Constants.Entries[0], Value = c.Value });
        Assert.Equal(zone, File.ReadAllBytes(path));
    }

    [Fact]
    public void EmbeddedMaterialsWithIdenticalNamesUseTheirOwnTable()
    {
        using var dir = new TempDir();
        var (sample, start) = MaterialPair(false);
        var body = sample[(start + 16)..^18];
        var font = new byte[24];
        Word(font, 0, Inline);
        Word(font, 12, Inline);
        Word(font, 16, Inline);
        var (zone, pool) = BuildPair([.. font, .. "font\0"u8, .. body, .. body],
            (uint)CoD5AssetTypePC.font, GameVersion.WaW, false, true, false);
        Word(zone, 0, (uint)(zone.Length - (pool - 16)));
        var owner = Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii));
        var materials = owner.MaterialDetails!;
        Assert.Equal(2, materials.Count);
        var c = materials[1].Constants.Entries[0];
        string path = dir.Write("nested.zone", zone);
        void Save(int header) => WaWFixedLayoutSave.Save(zone, Platform.Wii, path, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [],
            materials: [new(pool, header, 0, c, Vector4.Zero)]);
        Assert.Throws<InvalidDataException>(() => Save(materials[0].Offset));
        Save(materials[1].Offset);
        var expected = zone.ToArray();
        Word(expected, c.ValueOffset, 0);
        Assert.Equal(expected, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PackedConstantTableProtectsEarlierInlineValues(bool pc)
    {
        using var dir = new TempDir();
        var (zone, pool) = MaterialPair(pc, shared: true);
        var platform = pc ? Platform.PC : Platform.Wii;
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, pc, !pc);
        Assert.Equal(2, catalog.Total.Verified);
        Assert.Equal(0, catalog.Total.Editable);
        var c = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform)[0].MaterialDetails![0].Constants.Entries[0];
        string path = dir.Write("shared.zone", zone);
        Assert.Throws<InvalidDataException>(() => WaWFixedLayoutSave.Save(zone, platform, path, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [],
            materials: [new(pool, pool + 16, 0, c, Vector4.Zero)]));
        Assert.Equal(zone, File.ReadAllBytes(path));
    }
}
