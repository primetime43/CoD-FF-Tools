using FastFileLib;
using FastFileLib.Models;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class StructuralRawFileTests
{
    [Theory]
    [InlineData(GameVersion.CoD4, "PS3")]
    [InlineData(GameVersion.WaW, "PC")]
    [InlineData(GameVersion.WaW, "PS3")]
    [InlineData(GameVersion.MW2, "PC")]
    [InlineData(GameVersion.MW2, "PS3")]
    [InlineData(GameVersion.MW2, "Xbox360")]
    public void DeclaredRecordsIncludeNumericNamesAndEmptyFooter(GameVersion game, string platform)
    {
        var zone = new ZoneBuilder(game, "sample", platform)
            .AddRawFile(new RawFile("1", "script"u8.ToArray()))
            .AddLocalizedEntry(new LocalizedEntry("lowercase", "value")).Build();
        bool pc = platform == "PC";
        var catalog = ZoneAssetCatalog.FromZone(zone, game, platform == "Xbox360", pc, false);
        Assert.Equal(3, catalog.Total.Verified);
        Assert.Equal("lowercase", catalog.Entries[1].Body!.Name);
        var files = RawFileScanner.ReadVerified(zone, catalog, game, pc);
        Assert.Equal(new[] { "1", "sample" }, files.Select(f => f.Name));
        Assert.Equal("script"u8.ToArray(), files[0].Data);
        Assert.Equal(catalog.Entries[1].Body!.StartOffset, files[0].EndOffset);
        Assert.Empty(files[1].Data);
    }

    [Fact]
    public void OnlyEmptyTerminalZoneNameIsSkipped()
    {
        var zone = new ZoneBuilder(GameVersion.CoD4, "sample", "PS3")
            .AddRawFile(new RawFile("empty", [])).Build();
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.CoD4, false, false, false);
        var file = Assert.Single(RawFileScanner.ReadVerified(zone, catalog, GameVersion.CoD4, false, includeFooter: false));
        Assert.False(catalog.Entries[0].IsZoneFooter);
        Assert.True(catalog.Entries[^1].IsZoneFooter);
        Assert.False(catalog.Entries[^1].Editable);
        Assert.Equal("empty", file.Name);
        Assert.Empty(file.Data);
    }

    [Fact]
    public void CliNeverListsExtractsOrPatchesNestedHeaders()
    {
        using var dir = new TempDir();
        byte[] nested = new ZoneBuilder(GameVersion.WaW, "inner", "PC")
            .AddRawFile(new RawFile("decoy.gsc", "hidden"u8.ToArray())).Build();
        var zone = new ZoneBuilder(GameVersion.WaW, "outer", "PC")
            .AddRawFile(new RawFile("real.unknown", nested)).Build();
        string path = dir.Write("test.zone", zone);
        var list = CliRunner.Run("list", path);
        Assert.Equal(0, list.ExitCode);
        Assert.Contains("real.unknown", list.Stdout);
        Assert.DoesNotContain("decoy.gsc", list.Stdout);
        string folder = Path.Combine(dir.Path, "files");
        Assert.Equal(0, CliRunner.Run("extract", path, folder).ExitCode);
        Assert.Equal(nested, File.ReadAllBytes(Path.Combine(folder, "real.unknown")));
        Assert.Single(Directory.GetFiles(folder));
        var patch = CliRunner.Run("patch", path, "decoy.gsc", dir.Write("new.txt", "edited"u8.ToArray()));
        Assert.NotEqual(0, patch.ExitCode);
        Assert.Equal(zone, File.ReadAllBytes(path));
    }

    [Fact]
    public void BadPointerOrUnsupportedTypeCannotBeSkippedToFindAnotherAsset()
    {
        var zone = new ZoneBuilder(GameVersion.WaW, "sample", "PC")
            .AddRawFile(new RawFile("one.gsc", [1]))
            .AddRawFile(new RawFile("two.gsc", [2])).Build();
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, true, false);
        var first = catalog.Entries[0];
        FastFileConstants.WriteUInt32(zone, first.PoolOffset, (uint)CoD5AssetTypePC.fx, true);
        var stopped = ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, true, false);
        Assert.Equal(3, stopped.Total.Total);
        Assert.Equal(0, stopped.Total.Verified);
        Assert.Empty(RawFileScanner.ReadVerified(zone, stopped, GameVersion.WaW, true));
        FastFileConstants.WriteUInt32(zone, first.PoolOffset - 4, 0, true);
        Assert.Empty(ZoneAssetCatalog.FromZone(zone, GameVersion.WaW, false, true, false).Entries);
    }

    [Fact]
    public void MissingTerminatorStopsAtTheDamagedBody()
    {
        var zone = new ZoneBuilder(GameVersion.CoD4, "sample", "PS3")
            .AddRawFile(new RawFile("one.gsc", [1]))
            .AddRawFile(new RawFile("two.gsc", [2])).Build();
        var original = ZoneAssetCatalog.FromZone(zone, GameVersion.CoD4, false, false, false);
        zone[original.Entries[1].Body!.EndOffset - 1] = 42;
        var damaged = ZoneAssetCatalog.FromZone(zone, GameVersion.CoD4, false, false, false);
        Assert.Equal(1, damaged.Total.Verified);
        Assert.Equal("one.gsc", Assert.Single(RawFileScanner.ReadVerified(zone, damaged, GameVersion.CoD4, false)).Name);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(0)]
    public void CompressedRawFileRequiresCompleteStreamAndExactOutput(int change)
    {
        var zone = new ZoneBuilder(GameVersion.MW2, "sample", "PC")
            .AddRawFile(new RawFile("file.gsc", "example"u8.ToArray())).Build();
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        var raw = RawFileScanner.ReadVerified(zone, catalog, GameVersion.MW2, true)[0];
        if (change == 0)
            FastFileConstants.WriteUInt32(zone, raw.SizeOffset - 4, (uint)raw.CompressedSize - 1, true);
        else
            FastFileConstants.WriteUInt32(zone, raw.SizeOffset, (uint)(raw.DataSize + change), true);
        Assert.Null(RawFileScanner.TryParseAt(zone, raw.HeaderOffset, GameVersion.MW2, true));
        Assert.Empty(RawFileScanner.ReadVerified(zone, catalog, GameVersion.MW2, true, includeFooter: false));
    }

    [Fact]
    public void Mw2HeaderNeverBorrowsThePreviousPoolPointer()
    {
        byte[] zone = new byte[4 + 16 + 4 + 2];
        zone.AsSpan(0, 8).Fill(255);
        zone[15] = 1;
        zone.AsSpan(16, 4).Fill(255);
        "abc\0x\0"u8.CopyTo(zone.AsSpan(20));
        var file = RawFileScanner.TryParseAt(zone, 4, GameVersion.MW2, false);
        Assert.NotNull(file);
        Assert.Equal(4, file.HeaderOffset);
        Assert.Equal(16, file.HeaderSize);
        Assert.Equal(zone.Length, file.EndOffset);
    }
}
