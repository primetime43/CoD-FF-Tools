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

    [Theory]
    [InlineData(Platform.Xbox360, Platform.PS3)]
    [InlineData(Platform.PS3, Platform.Xbox360)]
    public void ScriptPortCanRemoveOnlyReviewedBaseScripts(Platform from, Platform to)
    {
        using var dir = new TempDir();
        string WritePatch(string filename, Platform platform, bool source)
        {
            var builder = new ZoneBuilder(GameVersion.WaW, "patch_mp", platform.ToString())
                .AddRawFile(new RawFile(source ? "maps/start.gsc" : "maps/START.GSC",
                    source ? "#include other;\nmain() { thread run(); }"u8.ToArray() : "old"u8.ToArray()))
                .AddRawFile(new RawFile(source ? "new.csc" : "old.CSC", [1, 0, 255]))
                .AddRawFile(new RawFile("keep.cfg", source ? [1] : [2]))
                .AddRawFile(new RawFile("shared.gsc", [10, 20]));
            if (!source) builder.AddRawFile(new RawFile("other.gsc", [24]));
            var path = Path.Combine(dir.Path, filename + ".ff");
            FastFileSaveService.Save(dir.Write(filename + ".zone", builder.Build()), path, GameVersion.WaW, platform.ToString());
            return path;
        }

        var input = WritePatch("input", from, true);
        var target = WritePatch("base", to, false);
        var before = File.ReadAllBytes(target);
        var output = dir.Write("out.ff", [10]);
        var rejected = FastFileConverter.ConvertWithBase(input, target, output, to, review =>
        {
            review.BaseOnlyScripts[0].Remove = true;
            review.Changes.First(c => c.IsScript).Selected = false;
            return true;
        });
        Assert.False(rejected.Success);
        Assert.Equal(new byte[] { 10 }, File.ReadAllBytes(output));
        foreach (int remove in new[] { 0, 1, 2 })
        {
            var result = FastFileConverter.ConvertWithBase(input, target, output, to, review =>
            {
                Assert.All(review.BaseOnlyScripts, s => Assert.False(s.Remove));
                Assert.Equal("maps/start.gsc", review.BaseOnlyScripts.Single(s => s.Name == "other.gsc").ReferencedBy);
                Assert.Equal(["old.CSC", "other.gsc"], review.BaseOnlyScripts.Select(s => s.Name).Order());
                foreach (var script in review.BaseOnlyScripts) script.Remove = remove == 2 || remove == 1 && script.ReferencedBy == null;
                foreach (var change in review.Changes) change.Selected = change.IsScript;
                return true;
            });
            Assert.True(result.Success, result.Message);
            Assert.Equal(remove, result.RemovedScriptCount);
            var path = Path.Combine(dir.Path, $"out-{remove}.zone");
            FastFileProcessor.Decompress(output, path);
            var info = FastFileInfo.FromFile(output);
            var data = File.ReadAllBytes(path);
            var catalog = ZoneAssetCatalog.FromZone(data, info);
            Assert.Equal("patch_mp", catalog.Entries[^1].Body!.Name);
            var files = RawFileScanner.ReadForRebuild(data, info, catalog).ToDictionary(f => f.Name);
            Assert.Equal(remove < 2, files.ContainsKey("other.gsc"));
            Assert.Equal(remove == 0, files.ContainsKey("old.CSC"));
            Assert.Equal("#include other;\nmain() { thread run(); }"u8.ToArray(), files["maps/START.GSC"].Data);
            Assert.Equal(new byte[] { 1, 0, 255 }, files["new.csc"].Data);
            Assert.Equal(new byte[] { 2 }, files["keep.cfg"].Data);
            Assert.Equal(new byte[] { 10, 20 }, files["shared.gsc"].Data);
            Assert.Equal(before, File.ReadAllBytes(target));
        }
    }

    [Theory]
    [InlineData(Platform.Xbox360, Platform.PS3, false)]
    [InlineData(Platform.PS3, Platform.Xbox360, true)]
    public void RemapsConsoleAnimationEventAndVerifiesReopenedClip(Platform from, Platform to, bool add)
    {
        using var dir = new TempDir();
        string WriteClip(Platform platform, bool source, bool missing = false)
        {
            string name = source ? "src" : "dst";
            const int pool = 0x34 + 12 + 8, header = pool + 8, body = header + 0x5C;
            byte[] zone = new byte[body + 20];
            void Word(int offset, uint value) => FastFileConstants.WriteUInt32(zone, offset, value, false);
            Word(0, (uint)(zone.Length - 0x24));
            Word(8, platform == Platform.PS3 ? CoD5Definition.MemAlloc1Value : CoD5Definition.Xbox360MemAlloc1Value);
            Word(0x18, 48);
            Word(0x24, 3);
            Word(0x28, uint.MaxValue);
            Word(0x2C, 1);
            Word(0x30, uint.MaxValue);
            Word(0x38, uint.MaxValue);
            Word(0x3C, uint.MaxValue);
            Encoding.ASCII.GetBytes(source ? "end\0two\0" : missing ? "two\0one\0" : "two\0end\0").CopyTo(zone, 0x40);
            Word(pool, platform == Platform.PS3 ? (uint)CoD5AssetTypePS3.xanim : (uint)CoD5AssetTypeXbox360.xanim);
            Word(pool + 4, uint.MaxValue);
            Word(header, uint.MaxValue);
            zone[header + 15] = 5;
            zone[header + 0x11] = 1;
            zone[header + 0x1E] = 1;
            Word(header + 0x2C, BitConverter.SingleToUInt32Bits(30));
            Word(header + 0x30, BitConverter.SingleToUInt32Bits(6));
            Word(body - 8, uint.MaxValue);
            Word(body - 4, uint.MaxValue);
            Encoding.ASCII.GetBytes(source || !add ? "lid" : "old").CopyTo(zone, body);
            zone[body + 5] = 1;
            Word(body + 8, BitConverter.SingleToUInt32Bits(source ? 0.5f : 1));
            var path = Path.Combine(dir.Path, name + ".ff");
            FastFileSaveService.Save(dir.Write(name + ".zone", zone), path, GameVersion.WaW, platform.ToString());
            return path;
        }

        var src = WriteClip(from, true);
        var dst = WriteClip(to, false);
        string output = Path.Combine(dir.Path, "output.ff");
        var result = FastFileConverter.ConvertWithBase(src, dst, output, to, review =>
        {
            var clip = Assert.Single(review.Changes);
            Assert.False(clip.Selected);
            Assert.Equal(("xanim", "lid", add), (clip.Type, clip.Name, clip.IsNew));
            return clip.Selected = true;
        });
        Assert.True(result.Success, result.Message);
        Assert.Equal(1, result.AnimationCount);
        string saved = Path.Combine(dir.Path, "saved.zone");
        FastFileProcessor.Decompress(output, saved);
        var walk = WaWStringReferences.Create(File.ReadAllBytes(saved), to == Platform.Xbox360, [], collectAssetRanges: true);
        Assert.Equal(add ? 2 : 1, walk.VerifiedAssetCount);
        var notify = Assert.Single(walk.AssetRanges[^1].Animation!.Notifies);
        Assert.Equal((2, "end", 0.5f), ((int)notify.ScriptString, notify.Name, notify.NormalizedTime));
        var before = File.ReadAllBytes(output);
        Assert.False(FastFileConverter.ConvertWithBase(src, WriteClip(to, false, true), output, to, _ => true).Success);
        Assert.Equal(before, File.ReadAllBytes(output));
    }

    [Theory]
    [InlineData(Platform.Xbox360, Platform.PS3)]
    [InlineData(Platform.PS3, Platform.Xbox360)]
    public void ConsoleVertexImportPreservesNativeLayoutAndFourthWord(Platform from, Platform to)
    {
        using var dir = new TempDir();
        string WriteModel(Platform platform, bool source)
        {
            bool xbox = platform == Platform.Xbox360;
            const int pool = 0x34 + 8 + 5, model = pool + 8, surface = model + 0xD4 + 4;
            int position = surface + (xbox ? 0x74 : 0x50);
            int attributes = position + (xbox ? 16 : 48);
            byte[] zone = new byte[position + 96 + 6];
            void Word(int offset, uint value) => FastFileConstants.WriteUInt32(zone, offset, value, false);
            Word(0, (uint)(zone.Length - 0x24));
            Word(8, xbox ? CoD5Definition.Xbox360MemAlloc1Value : CoD5Definition.MemAlloc1Value);
            Word(0x18, 4096);
            Word(0x24, 2);
            Word(0x28, uint.MaxValue);
            Word(0x2C, 1);
            Word(0x30, uint.MaxValue);
            Word(0x38, uint.MaxValue);
            "root\0"u8.CopyTo(zone.AsSpan(0x3C));
            Word(pool, xbox ? (uint)CoD5AssetTypeXbox360.xmodel : (uint)CoD5AssetTypePS3.xmodel);
            Word(pool + 4, uint.MaxValue);
            Word(model, uint.MaxValue);
            Word(model + 4, 0x01010100);
            Word(model + 8, uint.MaxValue);
            Word(model + 0x20, uint.MaxValue);
            Word(model + 0x2C, 0x10000);
            Word(model + 0x98, BitConverter.SingleToUInt32Bits(5));
            Word(model + 0xA8, BitConverter.SingleToUInt32Bits(2));
            Word(model + 0xD4, 0x6D000001);
            Word(surface, 3);
            Word(surface + 4, 0x10000);
            Word(surface + 8, uint.MaxValue);
            Word(surface + 0x18, uint.MaxValue);
            if (!xbox) Word(surface + 0x24, uint.MaxValue);
            Word(position + 12, source ? 10u : 20u);
            if (source)
            {
                Word(position + (xbox ? 32 : 16), BitConverter.SingleToUInt32Bits(1));
                Word(attributes + 4, 0x34003800);
            }
            Word(zone.Length - 4, 0x00010002);
            var walk = WaWStringReferences.Create(zone, xbox, [], collectAssetRanges: true);
            Word(0x18, (uint)walk.VerifiedEndBlockOffset);
            var path = Path.Combine(dir.Path, platform + ".ff");
            FastFileSaveService.Save(dir.Write(platform + ".zone", zone), path, GameVersion.WaW, platform.ToString());
            return path;
        }

        var file = Path.Combine(dir.Path, "out.ff");
        var result = FastFileConverter.ConvertWithBase(WriteModel(from, true), WriteModel(to, false), file, to, review =>
        {
            var row = Assert.Single(review.Changes);
            Assert.Equal("xmodel", row.Type);
            Assert.False(row.Selected);
            return row.Selected = true;
        });
        Assert.True(result.Success, result.Message);
        Assert.Equal(1, result.ModelCount);
        var path = Path.Combine(dir.Path, "out.zone");
        FastFileProcessor.Decompress(file, path);
        byte[] saved = File.ReadAllBytes(path);
        var model = Assert.Single(WaWStringReferences.Create(saved, to == Platform.Xbox360, [], collectAssetRanges: true).AssetRanges).Model!;
        var surface = Assert.Single(model.Surfaces);
        Assert.True(surface.TryReadVertex(saved, 0, out var first));
        Assert.Equal(20u, first.PositionWord0C);
        Assert.Equal(0.25f, first.UV.X);
        Assert.True(surface.TryReadVertex(saved, 1, out var second));
        Assert.Equal(1f, second.Position.X);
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
