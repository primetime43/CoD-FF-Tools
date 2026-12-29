using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWNativeDependencyTests
{
    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    public void NestedTechSetRetainsItsOwnerAndExactName(Platform target)
    {
        bool pc = target == Platform.PC;
        int pool = pc ? 52 : 56;
        int material = pool + 8;
        int set = material + (pc ? 0x70 : 0x60) + 6;
        int name = set + (pc ? 0xF8 : 0xD8);
        byte[] zone = new byte[name + 8];
        void Word(int field, uint value) => FastFileConstants.WriteUInt32(zone, field, value, pc);
        Word(0, (uint)(zone.Length - pool + 16));
        Word(8, 0x400);
        Word(24, 8 + 6 + 8);
        Word(pool - 8, 1);
        Word(pool - 4, uint.MaxValue);
        Word(pool, (uint)CoD5AssetTypePC.material);
        Word(pool + 4, uint.MaxValue);
        Word(material, uint.MaxValue);
        Word(set - 6 - 16, uint.MaxValue);
        "cloth\0"u8.CopyTo(zone.AsSpan(set - 6));
        Word(set, uint.MaxValue);
        ",shader\0"u8.CopyTo(zone.AsSpan(name));

        var graph = WaWAssetDependencies.ReadZone(zone, target);
        Assert.Equal(1, graph.Verified);
        Assert.Equal(1u, graph.Declared);
        var reference = Assert.Single(graph.Assets.ExternalReferences);
        Assert.Equal(new WaWAssetKey(CoD5AssetTypePS3.techset, "shader"), reference.Target);
        Assert.Equal("cloth", reference.SourceName);
        Assert.Equal(material, reference.SourceOffset);
        Assert.Equal(0, reference.SourceAssetIndex);
        Assert.False(graph.Assets.Defines(reference.Target));
        var catalog = ZoneAssetCatalog.FromTable(zone, pool, 1, GameVersion.WaW, false, pc, !pc,
            inlineModels: new List<WaWAssetRange>(), collectDependencies: true);
        Assert.Equal(reference, Assert.Single(catalog.Dependencies!.ExternalReferences));
        Assert.Null(ZoneAssetCatalog.FromTable(zone, pool, 1, GameVersion.WaW, false, pc, !pc).Dependencies);

        // Shared name of the preceding material. The two types remain distinct.
        Array.Resize(ref zone, name);
        Word(0, (uint)(zone.Length - pool + 16));
        Word(24, 8 + 6);
        Word(set, 0x80000009);
        var provider = WaWAssetDependencies.ReadZone(zone, target, collectReferences: false).Assets;
        Assert.Empty(provider.ExternalReferences);
        Assert.True(provider.Defines(new(CoD5AssetTypePS3.techset, "CLOTH")));
        Assert.True(provider.Defines(new(CoD5AssetTypePS3.material, "cloth")));
        Assert.False(provider.Defines(new(CoD5AssetTypePS3.image, "cloth")));
        Word(set, 0x8000000A);
        Assert.Throws<InvalidDataException>(() => WaWAssetDependencies.ReadZone(zone, target));
    }

    [Theory]
    [InlineData(Platform.PC)]
    [InlineData(Platform.Wii)]
    [InlineData(Platform.Xbox360)]
    [InlineData(Platform.PS3)]
    public void ShortZonesCannotProvideNames(Platform platform)
    {
        Assert.Throws<InvalidDataException>(() => WaWAssetDependencies.ReadZone(new byte[36], platform));
    }
}
