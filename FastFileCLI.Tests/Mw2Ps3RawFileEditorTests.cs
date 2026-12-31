using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

public class Mw2Ps3RawFileEditorTests
{
    private static int Read(byte[] data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset));
    private static void Write(byte[] data, int offset, int value) =>
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), value);

    private static byte[] Build(bool native)
    {
        var zone = new ZoneBuilder(GameVersion.MW2, "patch_mp", "PS3")
            .AddRawFile(new RawFile("maps/test.gsc", "original script text"u8.ToArray()))
            .AddRawFile(new RawFile("other.cfg", [1, 2, 3])).Build();
        if (native)
        {
            // Drop the builder's additional first marker and count XAssetList in XFile.Size.
            int first = 0x34 + 3 * 8;
            Array.Copy(zone, first + 4, zone, first, zone.Length - first - 4);
            Write(zone, 0, Read(zone, 0) + 12);
            Write(zone, 24, Read(zone, 0) - 16 - 3 * 16);
        }
        return zone;
    }

    private static IReadOnlyList<RawFileLocation> Files(byte[] zone) =>
        RawFileScanner.ReadVerified(zone, ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, false, false),
            GameVersion.MW2, false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BatchResizeAndInsertPreserveFooter(bool native)
    {
        byte[] zone = Build(native);
        var before = Files(zone);
        byte[] content = new byte[70000];
        new Random(42).NextBytes(content);
        var changed = Mw2Ps3RawFileEditor.Replace(zone, new Dictionary<int, byte[]>
        {
            [before[0].HeaderOffset] = content, [before[1].HeaderOffset] = []
        });
        Assert.Equal(131072, changed.Length);
        Assert.Equal(Read(changed, 0) - Read(zone, 0), Read(changed, 24) - Read(zone, 24));
        var added = Mw2Ps3RawFileEditor.Add(changed, "scripts/custom.gsc", [0, 255, 0]);
        var after = Files(added);
        Assert.Equal(4, after.Count);
        Assert.Equal(content, after[0].Data);
        Assert.True(after[1].WasCompressed);
        Assert.Empty(after[1].Data);
        Assert.Equal(new byte[] { 0, 255, 0 }, after[2].Data);
        Assert.Equal("patch_mp", after[3].Name);
        Assert.Equal(native ? 16 : 20, after[0].HeaderSize);
        Assert.Equal(3, Files(zone).Count);
        Assert.Throws<InvalidDataException>(() => Mw2Ps3RawFileEditor.Add(added, "OTHER.CFG", []));
    }

    [Fact]
    public void RebaseOnlyTypedSharedCellsAndRejectDanglingText()
    {
        var first = new Mw2DataAsset("first.csv", Rows: [["a", "kept"]]);
        var second = new Mw2DataAsset("second.csv", Rows: [["kept", "other"]]);
        var initial = Mw2Ps3DataEditor.Add(Build(true), first);
        var zone = Mw2Ps3DataEditor.Add(initial, second);
        static int Header(byte[] data, string name) => ZoneAssetCatalog.FromZone(data, GameVersion.MW2, false, false, false)
            .Entries.Single(e => e.Body?.Name == name).Body!.StartOffset;
        int start = Header(zone, first.Name);
        int cells = Header(zone, second.Name) + 17 + second.Name.Length;
        // The first value of the second table points back to the final string of
        // the first. The extra 8-byte pool slot shifts all earlier data by eight.
        int kept = Read(initial, 24) - ("patch_mp".Length + 2) - 5 + 8;
        Write(zone, cells, 0x40000001 + kept);
        int value = cells + 16;
        Array.Copy(zone, value + 5, zone, value, zone.Length - value - 5);
        Write(zone, 0, Read(zone, 0) - 5);
        Write(zone, 24, Read(zone, 24) - 5);
        var original = zone.ToArray();
        Assert.Equal("kept", Mw2Ps3DataEditor.Export(zone, Header(zone, second.Name)).Rows![0][0]);
        Assert.Throws<InvalidDataException>(() => Mw2Ps3DataEditor.Replace(zone, start, first with { Rows = [["gone"]] }));
        Assert.Throws<InvalidDataException>(() => Mw2Ps3DataEditor.Remove(zone, start));
        Assert.Equal(original, zone);
        var grown = Mw2Ps3DataEditor.Replace(zone, start, first with { Rows = [["longer", "kept"]] });
        int shifted = Header(grown, second.Name) + 17 + second.Name.Length;
        Assert.Equal(0x40000001 + kept + ("longer".Length - "a".Length), Read(grown, shifted));
        Assert.Equal("kept", Mw2Ps3DataEditor.Export(grown, Header(grown, second.Name)).Rows![0][0]);
        Assert.Equal(original, Mw2Ps3DataEditor.Replace(grown, start, first));
    }

    [Fact]
    public void DataSaveReopensAndRejectsStaleSourcesAndStreamedHeaders()
    {
        using var dir = new TempDir();
        byte[] source = Build(true);
        string zone = dir.Write("data.zone", source);
        string ff = Path.ChangeExtension(zone, ".ff");
        Mw2Ps3RawFileEditor.Save(source, zone, ff);
        var result = Mw2Ps3DataEditor.Add(source, new("NEW_KEY", "new text"));
        Mw2Ps3DataEditor.Save(source, result, zone, ff);
        Assert.Equal(result, File.ReadAllBytes(zone));
        var saved = File.ReadAllBytes(ff);
        Assert.Throws<InvalidDataException>(() => Mw2Ps3DataEditor.Save(source, result, zone, ff));
        Assert.Equal(saved, File.ReadAllBytes(ff));
        File.WriteAllBytes(zone, source);
        Assert.Throws<InvalidDataException>(() => Mw2Ps3DataEditor.Save(source, result, zone, ff));
        Assert.Equal(saved, File.ReadAllBytes(ff));
        Write(saved, 25, 1);
        File.WriteAllBytes(ff, saved);
        File.WriteAllBytes(zone, result);
        Assert.Throws<InvalidDataException>(() => Mw2Ps3DataEditor.Save(result, source, zone, ff));
        Assert.Equal(saved, File.ReadAllBytes(ff));
        Assert.Equal(result, File.ReadAllBytes(zone));
    }

    [Fact]
    public void RejectMalformedDataAssets()
    {
        var zone = Build(true);
        foreach (var invalid in new Mw2DataAsset[]
        {
            new("empty"), new("both", "text", [["x"]]), new("bad", "a\0b"),
            new("ragged", Rows: [["x"], ["x", "y"]]), new("bad", Rows: [["é"]])
        })
            Assert.Throws<InvalidDataException>(() => Mw2Ps3DataEditor.Add(zone, invalid));
        Assert.Throws<InvalidDataException>(() => Mw2Ps3DataEditor.Remove(zone, Files(zone)[^1].HeaderOffset));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TransferResizeAndRemoveDataAssets(bool native)
    {
        var zone = Build(native);
        static int Find(byte[] data, string name) => ZoneAssetCatalog.FromZone(data, GameVersion.MW2, false, false, false)
            .Entries.Single(r => r.Body?.Name == name).Body!.StartOffset;
        var text = new Mw2DataAsset("HELLO", "Café");
        var first = Mw2Ps3DataEditor.Add(zone, text);
        var second = Mw2Ps3DataEditor.Add(first, new("mp/test.csv", Rows: [["WEAPON_AK47", ""], ["a", "b"]]));
        var table = Mw2Ps3DataEditor.Export(second, Find(second, "mp/test.csv"));
        Assert.Equal("WEAPON_AK47", table.Rows![0][0]);
        Assert.Equal(-391407504, Read(second, Find(second, table.Name) + 16 + table.Name.Length + 1 + 4));
        Assert.Throws<InvalidDataException>(() => Mw2Ps3DataEditor.Add(second, text));
        var changed = Mw2Ps3DataEditor.Replace(second, Find(second, "HELLO"), text with { Value = "A much longer value" });
        Assert.Equal("A much longer value", Mw2Ps3DataEditor.Export(changed, Find(changed, "HELLO")).Value);
        var resized = Mw2Ps3DataEditor.Replace(changed, Find(changed, table.Name), table with { Rows = [["smaller"]] });
        Assert.Equal("smaller", Mw2Ps3DataEditor.Export(resized, Find(resized, table.Name)).Rows![0][0]);
        var copy = Mw2Ps3DataEditor.Add(Build(!native), table);
        Assert.Equal("b", Mw2Ps3DataEditor.Export(copy, Find(copy, table.Name)).Rows![1][1]);
        var without = Mw2Ps3DataEditor.Remove(resized, Find(resized, "HELLO"));
        Assert.Equal(zone, Mw2Ps3DataEditor.Remove(without, Find(without, table.Name)));
    }

    [Fact]
    public void KeepAllocationPreservesNextOffsetAndRejectsOverflow()
    {
        var zone = Build(true);
        var files = Files(zone);
        byte[] Edit(byte[] bytes) => Mw2Ps3RawFileEditor.Replace(zone,
            new Dictionary<int, byte[]> { [files[0].HeaderOffset] = bytes }, true);
        var changed = Edit([0, 255]);
        Assert.Equal(files[0].CompressedSize, Files(changed)[0].CompressedSize);
        Assert.Equal(zone[files[1].HeaderOffset..], changed[files[1].HeaderOffset..]);
        Assert.Throws<InvalidDataException>(() => Edit(Enumerable.Range(0, 256).Select(n => (byte)n).ToArray()));
    }

    [Fact]
    public void PlainBinaryGrowthAndShrinkPreserveOneTerminator()
    {
        var zone = Build(true);
        var file = Files(zone)[0];
        Write(zone, file.SizeOffset - 4, 0);
        Write(zone, file.SizeOffset, file.CompressedSize - 1);
        zone[file.EndOffset - 1] = 0;
        foreach (byte[] data in new byte[][] { new byte[300], [0, 255, 0], [] })
        {
            zone = Mw2Ps3RawFileEditor.Replace(zone, new Dictionary<int, byte[]> { [file.HeaderOffset] = data });
            var files = Files(zone);
            Assert.False(files[0].WasCompressed);
            Assert.Equal(data, files[0].Data);
            Assert.Equal(0, zone[files[0].EndOffset - 1]);
            Assert.Equal(files[0].EndOffset, files[1].HeaderOffset);
        }
    }

    [Fact]
    public void MixedZoneKeepsCompressedSlotAndUnrelatedBodies()
    {
        var zone = Build(true);
        var files = Files(zone);
        var second = files[1];
        Write(zone, 0x34 + 8, 0x1A); // Localize
        var body = zone.AsSpan(second.HeaderOffset, second.EndOffset - second.HeaderOffset);
        body.Fill((byte)'a');
        body[..8].Fill(255);
        body[10] = body[^1] = 0;
        var original = zone.ToArray();
        byte[] Edit(byte[] data) => Mw2Ps3RawFileEditor.Replace(zone,
            new Dictionary<int, byte[]> { [files[0].HeaderOffset] = data });
        var edited = Edit([]);
        Assert.Empty(Files(edited)[0].Data);
        Assert.Equal(original[second.HeaderOffset..], edited[second.HeaderOffset..]);
        Assert.Throws<InvalidDataException>(() => Edit(Enumerable.Range(0, 256).Select(n => (byte)n).ToArray()));
        Assert.Throws<InvalidDataException>(() => Mw2Ps3RawFileEditor.Add(zone, "new.cfg", [1]));
        Assert.Equal(original, zone);
    }

    [Fact]
    public void CliAddsBinaryAfterEmptyScriptAndRejectsDuplicate()
    {
        using var dir = new TempDir();
        var zone = new ZoneBuilder(GameVersion.MW2, "patch_mp", "PS3")
            .AddRawFile(new RawFile("empty.gsc", [])).Build();
        var path = dir.Write("patch_mp.zone", zone);
        var content = dir.Write("binary.dat", [0, 1, 255, 0]);
        var result = CliRunner.Run("patch", path, "data/file.dat", content, "--add");
        Assert.True(result.ExitCode == 0, result.Stderr);
        byte[] added = File.ReadAllBytes(path);
        var files = Files(added);
        Assert.Empty(files[0].Data);
        Assert.Equal(File.ReadAllBytes(content), files[1].Data);
        Assert.NotEqual(0, CliRunner.Run("patch", path, "data/file.dat", content, "--add").ExitCode);
        Assert.Equal(added, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RenameResizeTransferAndRemovePreserveOtherRecords(bool native)
    {
        var zone = Build(native);
        var files = Files(zone);
        var renamed = Mw2Ps3RawFileEditor.Rename(zone, files[0].HeaderOffset, "maps/longer_path.gsc");
        Assert.Equal("maps/longer_path.gsc", Files(renamed)[0].Name);
        Assert.Equal(files[0].Data, Files(renamed)[0].Data);
        Assert.Throws<InvalidDataException>(() => Mw2Ps3RawFileEditor.Rename(zone, files[1].HeaderOffset, "MAPS\\test.gsc"));
        var first = files[0];
        var padded = Mw2Ps3RawFileEditor.ResizeCompressed(zone, new Dictionary<int, int>
            { [first.HeaderOffset] = first.CompressedSize + 100 });
        var current = Files(padded);
        var moved = Mw2Ps3RawFileEditor.ResizeCompressed(padded, new Dictionary<int, int>
        {
            [first.HeaderOffset] = current[0].CompressedSize - 50,
            [current[1].HeaderOffset] = current[1].CompressedSize + 50
        });
        var after = Files(moved);
        Assert.Equal(Read(padded, 0), Read(moved, 0));
        Assert.Equal(Read(padded, 24), Read(moved, 24));
        Assert.Equal(current[2].HeaderOffset, after[2].HeaderOffset);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(files[i].CompressedSize + 50, after[i].CompressedSize);
            Assert.Equal(files[i].Data, after[i].Data);
        }
        Assert.Throws<InvalidDataException>(() => Mw2Ps3RawFileEditor.ResizeCompressed(zone,
            new Dictionary<int, int> { [first.HeaderOffset] = 1 }));
        var removed = Files(Mw2Ps3RawFileEditor.Remove(zone, first.HeaderOffset));
        Assert.Equal(2, removed.Count);
        Assert.Equal(native ? 16 : 20, removed[0].HeaderSize);
        Assert.Equal(files[1].Data, removed[0].Data);
        Assert.Equal("patch_mp", removed[1].Name);
        Assert.Throws<InvalidDataException>(() => Mw2Ps3RawFileEditor.Remove(zone, files[^1].HeaderOffset));
        var added = Mw2Ps3RawFileEditor.Add(zone, "new.dat", [1, 2]);
        Assert.Equal(zone, Mw2Ps3RawFileEditor.Remove(added, Files(added)[2].HeaderOffset));
    }

    [Fact]
    public void SharedFinalNameRemainsUnresolvedAndReadOnly()
    {
        var zone = Build(true);
        var footer = Files(zone)[^1];
        Write(zone, footer.HeaderOffset, 0x40000001);
        zone.AsSpan(footer.HeaderOffset + 16).Clear();
        Write(zone, 0, footer.HeaderOffset + 17 - 0x24);
        ZoneAssetEntry Last() => ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, false, false).Entries[^1];
        Assert.True(Last().IsZoneFooter);
        Assert.False(Last().Editable);
        Assert.Equal(AssetParseLevel.Partial, Last().Level);
        Assert.Contains("unresolved", Last().DisplayName);
        Write(zone, footer.HeaderOffset, 0x4FFFFFFF);
        Assert.False(Last().IsZoneFooter);
    }

    [Fact]
    public void ExtractionDoesNotOverwriteDuplicatePaths()
    {
        using var dir = new TempDir();
        var zone = new ZoneBuilder(GameVersion.MW2, "patch_mp", "PS3")
            .AddRawFile(new RawFile("a/file.cfg", [1]))
            .AddRawFile(new RawFile("a/file.cfg", [2]))
            .AddRawFile(new RawFile("b/file.cfg", [3])).Build();
        string path = dir.Write("patch.zone", zone);
        string output = Path.Combine(Path.GetDirectoryName(path)!, "files");
        var run = CliRunner.Run("extract", path, output, "--flat");
        Assert.True(run.ExitCode == 0, run.Stderr);
        Assert.Equal(new byte[] { 1, 2, 3 },
            Directory.GetFiles(output).SelectMany(File.ReadAllBytes).Order().ToArray());
    }

    [Fact]
    public void RejectsStaleOffsetsFooterAndIncompleteWalk()
    {
        var zone = Build(true);
        var files = Files(zone);
        void Reject(int start) => Assert.Throws<InvalidDataException>(() =>
            Mw2Ps3RawFileEditor.Replace(zone, new Dictionary<int, byte[]> { [start] = [1] }));
        Reject(files[0].DataOffset);
        Reject(files[^1].HeaderOffset);
        Write(zone, 0, Read(zone, 0) - 1);
        Reject(files[0].HeaderOffset);
    }
}
