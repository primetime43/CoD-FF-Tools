using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    private static byte[] SavePhysics(byte[] zone, Platform target, params WaWFixedPhysicsEdit[] changes)
    {
        using var dir = new TempDir();
        string output = dir.Write("physics.zone", zone);
        WaWFixedLayoutSave.Save(zone, target, output, null, new Dictionary<int, byte[]>(),
            new Dictionary<int, string>(), [], physics: changes);
        return File.ReadAllBytes(output);
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void NativePresetKeepsPrefixAndFlagsAndRejectsStaleOrInvalidEdits(Platform target)
    {
        bool pc = target == Platform.PC;
        var body = new byte[48 + 8];
        Word(body, 0, Inline);
        Word(body, 8, BitConverter.SingleToUInt32Bits(0.5f), pc);
        Word(body, 28, Inline);
        Word(body, 40, 0x12345678, pc);
        "box\0sfx\0"u8.CopyTo(body.AsSpan(48));
        var (zone, asset) = MapPreview(body, CoD5AssetTypePC.physpreset, pc, editable: true);
        Word(zone, 0, (uint)(zone.Length - asset.PoolOffset + 16), pc);
        var preset = Assert.IsType<WaWPhysicsPreset>(asset.TopLevelPhysics);
        Assert.Equal(target, preset.NativePlatform);
        Assert.Equal("sfx", preset.SoundAliasPrefix.Value);
        Assert.Equal(0.5f, preset.Mass);
        Assert.Equal(0x12345678u, preset.FlagsWord);
        WaWFixedPhysicsEdit Edit(WaWPhysicsPreset value) => new(asset.PoolOffset, preset, value);
        Assert.Throws<InvalidDataException>(() => Edit(preset with { GravityScale = float.NaN }));
        Assert.Throws<InvalidDataException>(() => Edit(preset with { Mass = -1 }));
        Assert.Throws<InvalidDataException>(() => Edit(preset with { FlagsWord = 0 }));
        var updated = preset with { Mass = 2, GravityScale = -0.75f };
        var change = Edit(updated);
        var saved = SavePhysics(zone, target, change);
        var expected = zone.ToArray();
        Word(expected, preset.Offset + 8, BitConverter.SingleToUInt32Bits(2), pc);
        Word(expected, preset.Offset + 44, BitConverter.SingleToUInt32Bits(-0.75f), pc);
        Assert.Equal(expected, saved);
        Assert.Equal(zone, SavePhysics(saved, target, new WaWFixedPhysicsEdit(asset.PoolOffset, updated, preset)));
        Assert.Throws<InvalidDataException>(() => SavePhysics(zone, target, change, change));
        Assert.Throws<InvalidDataException>(() => SavePhysics(saved, target, Edit(preset with { Mass = 3 })));
        Assert.Throws<InvalidDataException>(() => change.Apply(zone, pc ? Platform.Wii : Platform.PC, asset));
    }

    [Fact]
    public void WiiConstraintSlotsRetainEndpointsAndOnlyActiveRowsCanChange()
    {
        int end = 8 + 16 * 0x98;
        var body = new byte[end + 11];
        Word(body, 0, Inline);
        Word(body, 4, 2);
        Word(body, 8 + 0x14, Inline);
        Word(body, 8 + 0x24, 0x80000009);
        Word(body, 8 + 0x28, BitConverter.SingleToUInt32Bits(8));
        Word(body, 8 + 0x8C, 0x80000015);
        "door\0hinge\0"u8.CopyTo(body.AsSpan(end));
        var (zone, asset) = MapPreview(body, CoD5AssetTypePC.physconstraints, false, editable: true);
        Word(zone, 0, (uint)(zone.Length - asset.PoolOffset + 16));
        var definition = Assert.IsType<WaWPhysicsConstraints>(asset.TopLevelPhysics);
        Assert.Equal(16, definition.Slots.Count);
        var row = definition.Slots[0];
        Assert.Equal("hinge", row.First.Name.Value);
        Assert.Equal(0x80000009u, row.Second.Name.Pointer);
        Assert.Null(row.Second.Name.Value);
        Assert.Equal(8, row.AttachmentOffset.X);
        Assert.Equal(0x80000015u, row.Material.Pointer);
        WaWFixedPhysicsEdit Edit(int index, float min, float max) =>
            new(asset.PoolOffset, definition, index, 1, 2, 3, 4, min, max);
        Assert.Throws<InvalidDataException>(() => Edit(2, 0, 1));
        Assert.Throws<InvalidDataException>(() => Edit(0, 5, 1));
        var saved = SavePhysics(zone, Platform.Wii, Edit(0, -1, 1), Edit(1, -2, 2));
        var result = Assert.IsType<WaWPhysicsConstraints>(
            Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(saved, Platform.Wii)).TopLevelPhysics);
        Assert.Equal(row with { Distance = 1, Damping = 2, Power = 3, SpinScale = 4, MinimumAngle = -1, MaximumAngle = 1 },
            result.Slots[0]);
        Assert.Equal(-2, result.Slots[1].MinimumAngle);
        Assert.Equal(zone[(row.Offset + 0x130)..], saved[(row.Offset + 0x130)..]);
        Word(body, 4, 17);
        Assert.Equal(0, ReadPair(body, (uint)CoD5AssetTypePC.physconstraints, GameVersion.WaW, wii: true).Total.Verified);
    }

    [Fact]
    public void WiiFontResolvesSharedMaterialsOnlyWithMatchingPointerPairs()
    {
        byte[] Material(uint image)
        {
            var header = new byte[96 + 2 + 16];
            Word(header, 0, Inline);
            header[96] = (byte)'m';
            header[75] = header[77] = 1;
            Word(header, 84, Inline);
            Word(header, 92, Inline);
            Word(header, 98, 0xA0AB1041);
            Word(header, 110, image);
            return [..header, ..image == Inline ? NativeImage(false, 0, 32, 8, 8) : Array.Empty<byte>(), ..new byte[8]];
        }
        byte[] FontHeader(uint main, uint glow)
        {
            var h = new byte[26];
            Word(h, 0, Inline);
            Word(h, 4, 12);
            Word(h, 8, 1);
            Word(h, 12, main);
            Word(h, 16, glow);
            Word(h, 20, Inline);
            h[24] = (byte)'f';
            return h;
        }
        const uint insert = Inline - 1, main = 0x80000101;
        var glyph = new byte[24];
        Word(glyph, 0, 0x0041FFFE);
        Word(glyph, 16, BitConverter.SingleToUInt32Bits(1));
        Word(glyph, 20, BitConverter.SingleToUInt32Bits(1));
        byte[] first = [..FontHeader(insert, insert), ..Material(Inline), ..Material(main + 20), ..glyph];
        var (zone, pool) = BuildPair(first, (uint)CoD5AssetTypePC.font, GameVersion.WaW, false, true, false);
        Word(zone, pool + 8, (uint)CoD5AssetTypePC.font);
        int second = zone.Length - 18;
        zone = [..zone[..second], ..FontHeader(main, main + 36), ..glyph];
        WaWFont Read() => ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii)[1].Font!;
        var font = Read();
        Assert.Same(font.Material.ColorImage, font.GlowMaterial.ColorImage);
        Assert.True(font.Material.ColorImage!.HasPixels);
        var a = Assert.Single(font.Glyphs);
        Assert.Equal(65, a.Code);
        Assert.Equal(-1, a.XOffset);
        Assert.True(a.HasAtlasBounds);
        var external = font with { Material = new WaWModelMaterial(Inline, ",m") };
        var sources = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii);
        Assert.Same(sources[0].Font!.Material.ColorImage, external.FindAtlas(false, sources)?.ColorImage);
        Assert.Null((external with { NativePlatform = Platform.PS3 }).FindAtlas(false, sources));
        Assert.Null((external with { Material = new WaWModelMaterial(Inline, ",missing") }).FindAtlas(false, sources));

        Word(zone, second + 16, main + 40);
        Assert.Null(Read().Material.ColorImage);
        Word(zone, second + 8, 500);
        Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii));
    }
}
