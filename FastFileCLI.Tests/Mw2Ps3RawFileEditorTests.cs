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
