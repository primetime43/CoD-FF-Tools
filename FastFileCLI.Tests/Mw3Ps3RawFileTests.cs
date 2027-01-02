using System.Buffers.Binary;
using System.IO.Compression;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public sealed class Mw3Ps3RawFileTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + Mw3Ps3RawFiles.Extension);

    public void Dispose() => File.Delete(path);

    private static byte[] Fixture()
    {
        var data = new byte[65536];
        void Set(int offset, int value) => BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), value);
        Set(0, 116);
        Set(48, 1);
        Set(52, -1);
        Set(56, 0x25);
        Set(60, -1);
        Set(64, -1);
        Set(68, 64);
        Set(72, 5);
        Set(76, -1);
        "mp/test.cfg\0"u8.CopyTo(data.AsSpan(80));
        CompressionHelper.CompressZlib("hello"u8.ToArray()).CopyTo(data, 92);
        data[199] = 42;
        return data;
    }

    [Fact]
    public void PatchEditsReopenAndPreserveUnrelatedBytes()
    {
        byte[] original = Fixture();
        string ff = path + ".ff";
        try
        {
            using var compressed = new MemoryStream();
            using (var writer = new DeflateStream(compressed, CompressionLevel.Optimal, true))
                writer.Write(original);
            byte[] patch = new byte[57 + 0x20002 + compressed.Length];
            "IWff0100\0\0\0p"u8.CopyTo(patch);
            patch[28] = 1;
            "IWffS100"u8.CopyTo(patch.AsSpan(57));
            BinaryPrimitives.WriteUInt16BigEndian(patch.AsSpan(57 + 0x20000), (ushort)compressed.Length);
            compressed.ToArray().CopyTo(patch, 57 + 0x20002);
            File.WriteAllBytes(ff, patch);
            var info = FastFileInfo.FromFile(ff);
            Assert.Equal(GameVersion.MW3, info.GameVersion);
            Assert.Equal("PS3", info.Platform);
            Assert.Equal(1, FastFileProcessor.Decompress(ff, path));
            Assert.Equal(original, File.ReadAllBytes(path));
            var doc = Mw3Ps3RawFiles.Open(ff);
            Assert.Equal("mp/test.cfg", Assert.Single(doc.Files).Name);
            Assert.Equal("hello", doc.Files[0].Text);
            var row = Assert.Single(doc.Catalog.Entries);
            Assert.Equal("rawfile", row.TypeName);
            Assert.Equal(56, row.PoolOffset);
            Assert.True(row.Editable);
            Assert.Equal(64, row.Body!.StartOffset);
            Assert.Equal(156, row.Body.EndOffset);
            Assert.Throws<ArgumentException>(() => doc.Save(ff, ["edit"]));
            doc.Save(path, ["café\r\n"]);
            var saved = File.ReadAllBytes(path);
            Assert.Equal(original[..72], saved[..72]);
            Assert.Equal(original[76..92], saved[76..92]);
            Assert.Equal(original[156..], saved[156..]);
            var reopened = Mw3Ps3RawFiles.Open(path);
            Assert.Equal("café\r\n", reopened.Files[0].Text);
            reopened.Save(path, [""]);
            Assert.Empty(Mw3Ps3RawFiles.Open(path).Files[0].Text);
            doc.Save(path, ["hello"]);
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Equal(patch, File.ReadAllBytes(ff));
            File.WriteAllBytes(ff, patch[..^1]);
            Assert.Throws<InvalidDataException>(() => Mw3Ps3RawFiles.Open(ff));
        }
        finally { File.Delete(ff); }
    }

    [Fact]
    public void MixedPoolRetainsStoredReferencesWithoutGuessingRawFileLinks()
    {
        var zone = Fixture();
        zone.AsSpan(64, 92).CopyTo(zone.AsSpan(72));
        BinaryPrimitives.WriteInt32BigEndian(zone, 124);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(48), 2);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(56), 0x19);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(60), 0x40000485);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(64), 0x25);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(68), -1);
        var patch = new Mw3Ps3RawFiles(zone);
        Assert.Equal(2, patch.Catalog.Entries.Count);
        Assert.Equal("Stored pointer (pool record only)", patch.Catalog.Entries[0].Detail);
        Assert.Null(patch.Catalog.Entries[1].Body);
        Assert.Equal("mp/test.cfg", Assert.Single(patch.Locations).Name);
    }

    [Theory]
    [InlineData(48, 100)]
    [InlineData(68, 9)]
    [InlineData(72, 6)]
    [InlineData(76, 0)]
    public void RejectsMalformedRecord(int offset, int value)
    {
        var data = Fixture();
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), value);
        File.WriteAllBytes(path, data);
        Assert.Throws<InvalidDataException>(() => Mw3Ps3RawFiles.Open(path));
    }

    [Fact]
    public void OversizedEditPreservesDestination()
    {
        byte[] original = Fixture();
        File.WriteAllBytes(path, original);
        var doc = Mw3Ps3RawFiles.Open(path);
        string large = string.Concat(Enumerable.Range(0, 1000));
        Assert.Throws<InvalidDataException>(() => doc.Save(path, [large]));
        Assert.Equal(original, File.ReadAllBytes(path));
    }
}
