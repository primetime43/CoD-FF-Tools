using System.Text;
using FastFileLib;
using FastFileLib.GameDefinitions;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWTargetPatchTests
{
    private static string Write(TempDir dir, Platform platform, bool source)
    {
        string name = source ? "input" : "base";
        var builder = new ZoneBuilder(GameVersion.WaW, name, platform.ToString())
            .AddRawFile(new RawFile(source ? "maps/demo.gsc" : "maps/DEMO.gsc",
                source ? "main() { return 1; }"u8.ToArray() : "old"u8.ToArray()))
            .AddRawFile(new RawFile("same.cfg", [1, 2]))
            .AddRawFile(new RawFile("choice.cfg", source ? [1] : [2]))
            .AddRawFile(new RawFile(source ? "new.bin" : "native.bin", [0, 255, 128, 0]))
            .AddLocalizedEntry(new LocalizedEntry("HELLO", source ? "Café" : "Hi"));
        if (source) builder.AddLocalizedEntry(new LocalizedEntry("NEW", "New text"));
        var zone = builder.Build();
        void AddTable(string path)
        {
            using var stream = new MemoryStream();
            void Word(uint value)
            {
                var bytes = new byte[4];
                FastFileConstants.WriteUInt32(bytes, 0, value, platform == Platform.PC);
                stream.Write(bytes);
            }
            Word(uint.MaxValue);
            Word(source || path == "cells.csv" ? 2u : 1u);
            Word(1);
            Word(uint.MaxValue);
            stream.Write(Encoding.ASCII.GetBytes(path + "\0"));
            Word(uint.MaxValue);
            if (source || path == "cells.csv") Word(0);
            stream.Write(source ? "changed\0"u8 : "old\0"u8);
            zone = new WaWZoneRebuilder(zone, platform).Add(CoD5AssetTypePS3.stringtable, stream.ToArray());
        }
        AddTable("test.csv");
        AddTable("cells.csv");
        if (source) AddTable("new.csv");
        string file = Path.Combine(dir.Path, name + ".ff");
        FastFileSaveService.Save(dir.Write(name + ".zone", zone), file, GameVersion.WaW, platform.ToString());
        return file;
    }

    [Theory]
    [MemberData(nameof(FastFileConverterTests.WaWPlatformPairs), MemberType = typeof(FastFileConverterTests))]
    public void ImportsSelectedChangesAndKeepsTargetRecords(Platform from, Platform to)
    {
        using var dir = new TempDir();
        var src = Write(dir, from, true);
        var target = Write(dir, to, false);
        var before = File.ReadAllBytes(target);
        var input = File.ReadAllBytes(src);
        var output = Path.Combine(dir.Path, "out.ff");
        WaWImportReview? seen = null;
        var result = FastFileConverter.ConvertWithBase(src, target, output, to, review =>
        {
            seen = review;
            foreach (var item in review.Changes) item.Selected = item.Name != "choice.cfg";
            return true;
        });
        Assert.True(result.Success, result.Message);
        Assert.NotNull(seen);
        Assert.Equal("input", seen.SourceZone);
        Assert.Equal("base", seen.TargetZone);
        Assert.Equal(1, seen.Identical);
        Assert.Equal(3, seen.Changes.Count(c => c.IsNew));
        Assert.Single(result.SkippedFiles);
        Assert.Equal((2, 2, 3), (result.RawFileCount, result.LocalizedCount, result.StringTableCount));
        Assert.Equal(before, File.ReadAllBytes(target));
        Assert.Equal(input, File.ReadAllBytes(src));
        var info = FastFileInfo.FromFile(output);
        Assert.Equal(to.ToString(), info.Platform.Replace(" ", ""));
        var path = Path.Combine(dir.Path, "reopened.zone");
        FastFileProcessor.Decompress(output, path);
        var data = File.ReadAllBytes(path);
        var catalog = ZoneAssetCatalog.FromZone(data, info);
        Assert.Equal("base", catalog.Entries[^1].Body!.Name);
        Assert.Equal(seen.TargetRecords + 3, catalog.Entries.Count);
        var raw = RawFileScanner.ReadForRebuild(data, info, catalog).ToDictionary(f => f.Name);
        Assert.Equal("main() { return 1; }"u8.ToArray(), raw["maps/DEMO.gsc"].Data);
        Assert.Equal(new byte[] { 2 }, raw["choice.cfg"].Data);
        Assert.Equal(new byte[] { 0, 255, 128, 0 }, raw["native.bin"].Data);
        Assert.Equal(raw["native.bin"].Data, raw["new.bin"].Data);
        Assert.Contains("Café\0HELLO\0", Encoding.Latin1.GetString(data));
        var tables = catalog.Entries.Where(e => e.TypeName == "stringtable").ToArray();
        Assert.Equal(3, tables.Length);
        foreach (var entry in tables)
        {
            Assert.True(WaWStringTableReader.TryRead(data, entry.Body!.StartOffset, to == Platform.PC, out var table));
            Assert.Equal(new string?[] { "changed", null }, table.Cells.Select(c => c.Value));
        }
    }

    [Fact]
    public void CancellationWrongPlatformAndInputCollisionsLeaveFilesUntouched()
    {
        using var dir = new TempDir();
        var src = Write(dir, Platform.PS3, true);
        var target = Write(dir, Platform.Xbox360, false);
        var before = File.ReadAllBytes(target);
        var output = dir.Write("out.ff", [1, 2, 3]);
        Assert.True(FastFileConverter.ConvertWithBase(src, target, output, Platform.Xbox360, _ => false).Cancelled);
        Assert.True(FastFileConverter.ConvertWithBase(src, target, output, Platform.Xbox360, review =>
        {
            foreach (var change in review.Changes) change.Selected = false;
            return true;
        }).Cancelled);
        Assert.False(FastFileConverter.ConvertWithBase(src, target, output, Platform.PC, _ => true).Success);
        Assert.False(FastFileConverter.ConvertWithBase(src, target, target, Platform.Xbox360, _ => true).Success);
        Assert.False(FastFileConverter.ConvertWithBase(src, target, src, Platform.Xbox360, _ => true).Success);
        Assert.Equal(before, File.ReadAllBytes(target));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(output));
    }
}
