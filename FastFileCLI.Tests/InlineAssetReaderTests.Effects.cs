using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    private static (byte[] Zone, int Pool) EffectPair(bool pc, bool xbox = false)
    {
        const int first = 0x28, samples = first + 0x300;
        var body = new byte[samples + 192 + 48 + 5];
        void Set(int offset, uint value) => Word(body, offset, value, pc);
        Set(0, Inline);
        Set(12, 100);
        Set(16, 2);
        Set(20, 1);
        Set(32, Inline);
        "fog\0"u8.CopyTo(body.AsSpan(36));
        for (int i = 0; i < 3; i++)
        {
            int e = first + i * 256;
            Set(e + 4, i == 0 ? 50u : i == 1 ? 40u : 3u);
            Set(e + 8, i < 2 ? 3u : 0u);
            Set(e + 0x30, pc || xbox ? 500u : 0u);
            Set(e + 0x34, 200);
        }
        body[first + 0xB4] = 9;
        body[first + 0xB5] = body[first + 0xB6] = 1;
        Set(first + 0xB8, Inline);
        Set(first + 0xBC, Inline);
        Set(first + 0xC0, Inline);
        Set(samples, BitConverter.SingleToUInt32Bits(2));
        Set(samples + 96 + 24, BitConverter.SingleToUInt32Bits(1));
        body[samples + 192] = 100;
        Set(samples + 192 + 12, BitConverter.SingleToUInt32Bits(6));
        "wind\0"u8.CopyTo(body.AsSpan(samples + 240));
        var (zone, pool) = BuildPair(body, xbox ? (uint)CoD5AssetTypeXbox360.fx : (uint)CoD5AssetTypePC.fx,
            GameVersion.WaW, pc, !pc && !xbox, xbox);
        if (xbox)
        {
            // Block 4 holds the pool, effect name, emitters, samples, sound name and localized strings.
            Word(zone, FastFileConstants.BlockSizeLargeOffset, 16 + 4 + 3 * 256 + 192 + 48 + 5 + 10);
        }
        Word(zone, 0, (uint)(zone.Length - (pool - 16)), pc);
        return (zone, pool);
    }

    private static WaWAssetRange LocalEffect(byte[] zone, int pool, Platform platform)
    {
        if (platform != Platform.Xbox360)
            return ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform).Single(r => r.PoolOffset == pool);
        ZoneAssetCatalog.ReadWaWXbox360(zone, pool, 2, out var walk);
        return walk!.AssetRanges[0];
    }

    [Theory]
    [InlineData(0x20)]
    [InlineData(0x28 + 0xB8)]
    [InlineData(0x28 + 0xBC)]
    public void XboxEffectRejectsPackedArraysWithoutConsumingFollowingAsset(int field)
    {
        var (zone, pool) = EffectPair(false, true);
        Word(zone, pool + 16 + field, 0x80000005);
        var broken = ZoneAssetCatalog.ReadWaWXbox360(zone, pool, 2, out _);
        Assert.All(broken.Entries, e => Assert.Null(e.Body));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void NativeEffectsAndCurvesRoundTrip(Platform platform)
    {
        bool pc = platform == Platform.PC, xbox = platform == Platform.Xbox360;
        var (zone, pool) = EffectPair(pc, xbox);
        var original = zone.ToArray();
        var asset = LocalEffect(zone, pool, platform);
        Assert.Equal(zone.Length - 18, asset.EndOffset);
        Assert.True(ZoneAssetCatalog.FromTable(zone, pool, 2, GameVersion.WaW, xbox, pc, platform == Platform.Wii).Entries[0].Editable);
        var e = asset.Effect!.Elements;
        Assert.Equal("wind", Assert.Single(e[0].References).Name);
        Assert.Equal(2, e[0].ReadVelocity(zone, 0).Local.Velocity.X);
        Assert.Equal(6, e[0].ReadAppearance(zone, 0).Base.Size.X);
        var curves = new WaWEffectCurves(zone, asset, 0);
        curves.Set(WaWCurveChannel.Red, false, 0, 12);
        curves.Set(WaWCurveChannel.Width, false, 0, 7);
        curves.Set(WaWCurveChannel.LocalX, false, 0, 4);
        var change = curves.FixedEdit();
        curves.Reset();
        var after = new[] { e[0] with { LoopInterval = 10, Lifetime = new(20, 200) },
            e[1] with { LoopInterval = 30 }, e[2] with { SpawnCount = 9, WindInfluence = -0.5f } };
        using var dir = new TempDir();
        string output = dir.Write("effect.zone", zone);
        byte[] Save(byte[] source, IEnumerable<WaWFixedEmitterEdit> edits, WaWFixedCurveEdit curve)
        {
            WaWFixedLayoutSave.Save(source, platform, output, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], emitters: edits.ToArray(), curves: [curve]);
            return File.ReadAllBytes(output);
        }
        var result = Save(zone, after.Select((a, i) => new WaWFixedEmitterEdit(pool, e[i], a)), change);
        Assert.Equal(original, zone);
        Assert.Equal(original[^18..], result[^18..]);
        var updated = LocalEffect(result, pool, platform);
        Assert.Equal(60, updated.Effect!.LoopingLife);
        var changed = updated.Effect.Elements;
        Assert.Equal(9, changed[2].SpawnCount);
        Assert.Equal(-0.5f, changed[2].WindInfluence);
        Assert.Equal(2, changed[0].ReadVelocity(result, 1).Local.Displacement.X);
        Assert.Equal(7, changed[0].ReadAppearance(result, 0).Base.Size.X);
        Assert.Equal(0x0C000000u, changed[0].ReadAppearance(result, 0).Base.Rgba);
        var undo = new WaWEffectCurves(result, updated, 0);
        undo.Set(WaWCurveChannel.Red, false, 0, 100);
        undo.Set(WaWCurveChannel.Width, false, 0, 6);
        undo.Set(WaWCurveChannel.LocalX, false, 0, 2);
        Assert.Equal(original, Save(result, changed.Select((a, i) => new WaWFixedEmitterEdit(pool, a, e[i])), undo.FixedEdit()));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void NativeEffectsRejectInvalidSchedulesStaleSamplesAndBrokenArrays(Platform platform)
    {
        bool pc = platform == Platform.PC;
        var (zone, pool) = EffectPair(pc, platform == Platform.Xbox360);
        var asset = LocalEffect(zone, pool, platform);
        var original = zone.ToArray();
        var e = asset.Effect!.Elements[0];
        var edit = new WaWFixedEmitterEdit(pool, e, e with { LoopInterval = int.MaxValue, WindInfluence = 5 });
        Assert.Throws<InvalidDataException>(() => edit.Apply(zone, asset));
        Assert.Equal(original, zone);
        var samples = new WaWEffectCurves(zone, asset, 0);
        samples.Set(WaWCurveChannel.Red, false, 0, 42);
        zone[e.AppearanceOffset]++;
        Assert.Throws<InvalidDataException>(() => samples.FixedEdit().Apply(zone, asset));
        Assert.Equal(101, zone[e.AppearanceOffset]);
        zone[e.Offset + 0xB6] = 255;
        var catalog = ZoneAssetCatalog.FromTable(zone, pool, 2, GameVersion.WaW, platform == Platform.Xbox360, pc, platform == Platform.Wii);
        Assert.All(catalog.Entries, entry => Assert.Null(entry.Body));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    public void NativeEffectSaveRejectsDuplicateEditsAndPreservesDestination(Platform platform)
    {
        var (zone, pool) = EffectPair(platform == Platform.PC, platform == Platform.Xbox360);
        var asset = LocalEffect(zone, pool, platform);
        var e = asset.Effect!.Elements[0];
        var change = new WaWFixedEmitterEdit(pool, e, e with { LoopInterval = 70 });
        using var dir = new TempDir();
        string path = dir.Write("kept.zone", zone);
        Assert.Throws<InvalidDataException>(() => WaWFixedLayoutSave.Save(zone, platform, path, null,
            new Dictionary<int, byte[]>(), new Dictionary<int, string>(), [], emitters: [change, change]));
        Assert.Equal(zone, File.ReadAllBytes(path));
        Assert.Throws<InvalidDataException>(() => WaWEffectEditor.ReadCompanion(path, platform));
    }

    [Fact]
    public void WiiImpactUsesOnlyKnownEffectSlots()
    {
        var (zone, pool) = EffectPair(false);
        int header = zone.Length - 18;
        Array.Resize(ref zone, header + 9 + 560 * 4);
        Word(zone, pool + 8, (uint)CoD5AssetTypePC.impactfx);
        zone.AsSpan(header).Clear();
        Word(zone, header, Inline);
        Word(zone, header + 4, Inline);
        Word(zone, header + 9, 0x80000005);
        Word(zone, header + 13, 0x80000001);
        var impact = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, Platform.Wii).Single(r => r.PoolOffset == pool + 8);
        Assert.Equal(zone.Length, impact.EndOffset);
        var rows = impact.ImpactEffects!.Rows;
        Assert.Equal(16, rows.Count);
        Assert.Equal(35, rows[0].Slots.Count);
        Assert.Equal("fog", rows[0].Slots[0].EffectName);
        Assert.Equal(pool + 16, rows[0].Slots[0].EffectOffset);
        Assert.Null(rows[0].Slots[1].EffectName);
    }
}
