using System.Text;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    private static (byte[] Zone, ZoneAssetEntry Owner) EntityPair(bool pc, string? text, bool embedded = false)
    {
        var body = new byte[16 + (text?.Length + 1 ?? 0)];
        Word(body, 0, Inline, pc);
        Word(body, 4, text == null ? 0 : Inline, pc);
        Word(body, 8, (uint)(text?.Length + 1 ?? 1234), pc);
        "map\0"u8.CopyTo(body.AsSpan(12));
        if (text != null) Encoding.Latin1.GetBytes(text, body.AsSpan(16));
        if (embedded)
        {
            var clip = new byte[0x14C];
            Word(clip, 0, Inline, pc);
            Word(clip, 0xB4, Inline, pc);
            body = [.. clip, .. "map\0"u8, .. body];
        }
        var type = embedded ? CoD5AssetTypePC.col_map_sp : CoD5AssetTypePC.map_ents;
        var (zone, table) = BuildPair(body, (uint)type, GameVersion.WaW, pc, !pc, false);
        Word(zone, 0, (uint)(zone.Length - (table - 16)), pc);
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, pc, !pc);
        Assert.Equal(2, catalog.Total.Verified);
        return (zone, catalog.Entries[0]);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void EntityMovesShareOneAllocationAndPreserveTheNextAsset(bool pc, bool embedded)
    {
        const string first = " {\r\n\"classname\" \"spawn\"\r\n\"origin\" \"100 20 3\"\r\n}\r\n";
        const string second = "{\n\"origin\" \"1 2 3\"\n\"target\" \"café\"\n}";
        var (zone, owner) = EntityPair(pc, first + second, embedded);
        Assert.True(owner.Editable);
        var source = owner.Body!.InlineEntities!.Value;
        var edit = new WaWFixedEntityEdit(owner.PoolOffset, source, first + second,
            new Dictionary<int, string> { [1] = "1 2 3", [first.Length] = "4 5 60" });
        using var dir = new TempDir();
        string path = dir.Write("map.zone", zone);
        var platform = pc ? Platform.PC : Platform.Wii;
        void Save(byte[] data, params WaWFixedEntityEdit[] moves) =>
            WaWFixedLayoutSave.Save(data, platform, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], entities: moves);

        Assert.Throws<InvalidDataException>(() => Save(zone, edit, edit));
        Assert.Throws<InvalidDataException>(() => Save(zone, edit with { Pool = owner.PoolOffset + 8 }));
        Assert.Throws<InvalidDataException>(() => Save(zone, edit with { Original = first }));
        Assert.Throws<InvalidDataException>(() => Save(zone, edit with { Body = source with { TextOffset = source.TextOffset + 1 } }));
        foreach (var positions in new Dictionary<int, string>[] {
            new() { [0] = "1 2 3" }, new() { [1] = "NaN 2 3" }, new() { [1] = "100000 200000 300000" }
        })
            Assert.Throws<InvalidDataException>(() => Save(zone, edit with { Positions = positions }));
        Assert.Equal(zone, File.ReadAllBytes(path));

        Save(zone, edit);
        byte[] result = File.ReadAllBytes(path);
        string shorter = first.Replace("100 20 3", "1 2 3");
        string expected = shorter + second.Replace("1 2 3", "4 5 60") + "  ";
        byte[] bytes = zone.ToArray();
        Encoding.Latin1.GetBytes(expected, bytes.AsSpan(source.TextOffset));
        Assert.Equal(bytes, result);
        Assert.Throws<InvalidDataException>(() => Save(result, edit));
        Save(result, edit with { Original = expected, Positions = new Dictionary<int, string>
            { [1] = "100 20 3", [shorter.Length] = "1 2 3" } });
        Assert.Equal(zone, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{\n\"classname\" \"worldspawn\"\n}")]
    [InlineData("{\n\"origin\" \"1 2 3\"\n\"Origin\" \"4 5 6\"\n}")]
    [InlineData("{\n\"origin\" \"1 2 3\"\n")]
    [InlineData("{\n\"origin\" \"1 2 3\"\n\"message\" \"{\"\n}")]
    [InlineData("{\n\"origin\" \"1 2 3\"\n}\0")]
    [InlineData("{\n\"origin\" \"x y z\"\n}")]
    public void MissingOrAmbiguousEntityTextIsReadOnly(string? text)
    {
        var (zone, owner) = EntityPair(false, text);
        Assert.False(owner.Editable);
        var source = owner.Body!.InlineEntities!.Value;
        var move = new WaWFixedEntityEdit(owner.PoolOffset, source, text ?? "", new Dictionary<int, string> { [0] = "4 5 6" });
        Assert.Throws<InvalidDataException>(() => move.Prepare(zone, Platform.Wii, owner));
    }
}
