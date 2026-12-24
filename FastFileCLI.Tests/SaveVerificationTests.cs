using FastFileLib;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

public class SaveVerificationTests
{
    [Theory]
    [InlineData(GameVersion.CoD4, "PS3")]
    [InlineData(GameVersion.CoD4, "Xbox360")]
    [InlineData(GameVersion.CoD4, "PC")]
    [InlineData(GameVersion.CoD4, "Wii")]
    [InlineData(GameVersion.WaW, "PS3")]
    [InlineData(GameVersion.WaW, "Xbox360")]
    [InlineData(GameVersion.WaW, "PC")]
    [InlineData(GameVersion.WaW, "Wii")]
    [InlineData(GameVersion.MW2, "PS3")]
    [InlineData(GameVersion.MW2, "Xbox360")]
    [InlineData(GameVersion.MW2, "PC")]
    public void Save_ReopensMultipleBlocksBeforeReplacingDestination(GameVersion game, string platform)
    {
        using var dir = new TempDir();
        byte[] data = new byte[140001];
        data[65535] = 1;
        data[65536] = 2;
        data[^1] = 3;
        string zone = dir.Write("input.zone", data);
        string ff = dir.Write("output.ff", [42]);
        FastFileSaveService.Save(zone, ff, game, platform);
        string reopened = dir.Write("reopened.zone", []);
        FastFileProcessor.Decompress(ff, reopened);
        Assert.Equal(data, File.ReadAllBytes(reopened));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Fact]
    public void Save_IncompressibleFrameUsesWaWRawBlockOrLeavesDestinationIntact()
    {
        using var dir = new TempDir();
        var data = new byte[65536];
        new Random(42).NextBytes(data);
        string zone = dir.Write("test.zone", data);
        string ff = dir.Write("test.ff", [42]);
        Assert.Throws<InvalidDataException>(() => FastFileSaveService.Save(zone, ff, GameVersion.MW2, "PS3"));
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(ff));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));

        FastFileSaveService.Save(zone, ff, GameVersion.WaW, "PS3");
        string reopened = dir.Write("reopened.zone", []);
        Assert.Equal(1, FastFileProcessor.Decompress(ff, reopened));
        Assert.Equal(data, File.ReadAllBytes(reopened));
    }

    [Fact]
    public void Save_ReopenFailureLeavesExistingDestinationAndRemovesStagingFile()
    {
        using var dir = new TempDir();
        // The block writer can emit just a terminator, but a reader requires a data block.
        string zone = dir.Write("empty.zone", []);
        string ff = dir.Write("previous.ff", [12, 34]);
        var error = Assert.Throws<InvalidDataException>(() => FastFileSaveService.Save(zone, ff, GameVersion.WaW, "PS3"));
        Assert.Contains("verification failed", error.Message);
        Assert.Equal(new byte[] { 12, 34 }, File.ReadAllBytes(ff));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Fact]
    public void SaveDetectingFromZone_WritesTheMw2PcPreambleAndReopens()
    {
        using var dir = new TempDir();
        byte[] data = new ZoneBuilder(GameVersion.MW2, "test", "PC")
            .AddRawFile(new RawFile("test.gsc", "test"u8.ToArray())).Build();
        string ff = dir.Write("test.ff", []);
        FastFileSaveService.SaveDetectingFromZone(data, ff);
        Assert.True(FastFileConstants.HasZlibHeader(File.ReadAllBytes(ff), 0x15));
        string reopened = dir.Write("test.zone", []);
        FastFileProcessor.Decompress(ff, reopened);
        Assert.Equal(data, File.ReadAllBytes(reopened));
    }

    [Fact]
    public void Save_RejectsOverwritingItsInput()
    {
        using var dir = new TempDir();
        byte[] data = [1, 2, 3];
        string source = dir.Write("test.zone", data);
        Assert.Throws<ArgumentException>(() => FastFileSaveService.SaveDetecting(source, source));
        Assert.Equal(data, File.ReadAllBytes(source));
    }

    [Fact]
    public void SavePlan_RejectsWrongContentAndUnrelatedChangesEvenWhenStructureIsValid()
    {
        using var dir = new TempDir();
        byte[] original = new ZoneBuilder(GameVersion.WaW, "test", "PS3")
            .AddRawFile(new RawFile("first.gsc", "a"u8.ToArray()))
            .AddRawFile(new RawFile("second.gsc", "second"u8.ToArray())).Build();
        string zone = dir.Write("test.zone", original);
        string ff = dir.Write("test.ff", [42]);
        var raw = RawFileScanner.ReadWaWPs3RawFiles(original);
        var edits = new Dictionary<int, byte[]> { [raw[0].HeaderOffset] = "longer script"u8.ToArray() };
        var plan = new WaWPs3SavePlan(zone, WaWPs3Validator.VerifyStructure(original).Catalog, edits);
        byte[] updated = WaWPs3RawFileEditor.Replace(original, edits);
        var moved = RawFileScanner.ReadWaWPs3RawFiles(updated);
        Assert.NotEqual(raw[1].HeaderOffset, moved[1].HeaderOffset);
        foreach (var file in moved.Take(2))
        {
            byte[] corrupted = (byte[])updated.Clone();
            corrupted[file.DataOffset] ^= 1;
            Assert.Equal(3, WaWPs3Validator.VerifyStructure(corrupted).VerifiedAssets);
            var error = Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(corrupted, zone, ff, plan));
            Assert.Contains(file.Name, error.Message);
            Assert.Equal(original, File.ReadAllBytes(zone));
            Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(ff));
            Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
        }
        Assert.Equal(3, WaWPs3VerifiedSave.Save(updated, zone, ff, plan));
        Assert.Equal(updated, File.ReadAllBytes(zone));
    }

    [Fact]
    public void SavePlan_ChecksFixedEditsAndRejectsMissingChangesOnSaveAs()
    {
        using var dir = new TempDir();
        byte[] data = new ZoneBuilder(GameVersion.WaW, "test", "PS3")
            .AddRawFile(new RawFile("test.gsc", "content"u8.ToArray()))
            .AddLocalizedEntry(new LocalizedEntry("KEY_TEST", "text")).Build();
        string original = dir.Write("test.zone", data);
        string copy = Path.Combine(dir.Path, "copy.zone");
        var catalog = WaWPs3Validator.VerifyStructure(data).Catalog;
        var body = catalog.Entries.Single(e => e.TypeName == "localize").Body!;
        var plan = new WaWPs3SavePlan(original, catalog, new Dictionary<int, byte[]>());
        Assert.Throws<InvalidDataException>(() => plan.ExpectBytes(body.EndOffset - 1, new byte[2]));
        plan.ExpectBytes(body.StartOffset + 8, "edit"u8);
        Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(data, copy, null, plan));
        Assert.False(File.Exists(copy));
        byte[] edited = (byte[])data.Clone();
        "edit"u8.CopyTo(edited.AsSpan(body.StartOffset + 8));
        WaWPs3VerifiedSave.Save(edited, copy, null, plan);
        Assert.Equal(data, File.ReadAllBytes(original));
        Assert.Equal(edited, File.ReadAllBytes(copy));
    }
}
