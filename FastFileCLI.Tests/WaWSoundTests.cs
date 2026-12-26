using System.Buffers.Binary;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWSoundTests
{
    [Fact]
    public void Reader_CollectsStreamedAndLoadedAliasesAndResolvesSharedSoundFiles()
    {
        var prefix = new byte[0x44];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 2);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x0B);
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, 0x0B);
        WriteWord(prefix, 0x40, uint.MaxValue);

        var header = new byte[12];
        WriteWord(header, 0, uint.MaxValue);
        WriteWord(header, 4, uint.MaxValue);
        WriteWord(header, 8, 2);
        var aliases = new byte[2 * 0xB8];
        WriteWord(aliases, 0, uint.MaxValue);
        WriteWord(aliases, 0x14, uint.MaxValue);
        WriteWord(aliases, 4, 0xFA030201);
        WriteWord(aliases, 8, 0x8000018D);
        WriteWord(aliases, 12, 0x8000018D);
        WriteWord(aliases, 16, 0x8000018D);
        WriteFloat(aliases, 0x30, 300);
        WriteFloat(aliases, 0x70, .25f);
        WriteWord(aliases, 0x7C, 320);
        WriteWord(aliases, 0xA8, 4);
        WriteFloat(aliases, 0x1C, 0.5f);
        WriteFloat(aliases, 0x20, 1.0f);
        WriteFloat(aliases, 0x24, 0.75f);
        WriteFloat(aliases, 0x28, 1.25f);
        WriteWord(aliases, 0x84, 0x40);
        WriteWord(aliases, 0xB8, 0x8000018D); // Alias name after both fixed records.
        WriteWord(aliases, 0xCC, 0x80000191); // Aligned SoundFile after the first name.
        var streamed = new byte[0x14];
        streamed[0] = 2;
        streamed[1] = 1;
        WriteWord(streamed, 4, 0x88776655);
        WriteWord(streamed, 8, uint.MaxValue);
        WriteWord(streamed, 12, uint.MaxValue);

        var loadedHeader = (byte[])header.Clone();
        var loadedAlias = new byte[2 * 0xB8];
        WriteWord(loadedAlias, 0x14, uint.MaxValue);
        WriteWord(loadedAlias, 0xCC, uint.MaxValue);
        var loadedFile = new byte[0x14];
        loadedFile[0] = 1;
        WriteWord(loadedFile, 4, uint.MaxValue);
        var loadedSound = new byte[0x28];
        WriteWord(loadedSound, 0, uint.MaxValue);
        WriteWord(loadedSound, 4, 3);
        WriteWord(loadedSound, 0x24, uint.MaxValue);
        var sharedLoadedFile = new byte[0x14];
        sharedLoadedFile[0] = 1;
        WriteWord(sharedLoadedFile, 4, 0x80000335); // LoadedSound pointer slot in the first wrapper.

        byte[] zone = [.. prefix, .. header, .. "sfx/test\0"u8, .. aliases, .. "a\0"u8, .. streamed, .. "ambient\0gust.wav\0"u8,
            .. loadedHeader, .. "sfx/loaded\0"u8, .. loadedAlias, .. loadedFile, .. loadedSound, .. "loaded.wav\0"u8, 1, 2, 3,
            .. sharedLoadedFile];
        var ranges = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges;
        Assert.Collection(ranges, range =>
        {
            Assert.Equal("sfx/test", range.Name);
            var sound = Assert.IsType<WaWSoundAliasList>(range.Sound);
            Assert.Equal(2u, sound.DeclaredCount);
            var alias = sound.Aliases[0];
            Assert.Equal((0.5f, 1f, 0.75f, 1.25f), (alias.VolumeMin, alias.VolumeMax, alias.PitchMin, alias.PitchMax));
            Assert.Equal(0x40u, alias.Flags);
            Assert.Equal(0xFA030201u, alias.NameHash);
            Assert.Equal(("a", "a", "a"), (alias.Subtitle, alias.SecondaryAlias, alias.ChainAlias));
            Assert.Equal(300, alias.DistanceMax);
            Assert.Equal(.25f, alias.OcclusionLevel);
            Assert.Equal(320u, alias.StartDelay);
            Assert.Equal(4u, alias.RandomizeType);
            var file = Assert.IsType<WaWSoundFile>(alias.File);
            Assert.Equal((2, "ambient", "gust.wav"), ((int)file.Type, file.Directory, file.Name));
            Assert.True(file.Exists);
            Assert.Equal(0x88776655u, file.StreamHash);
            Assert.Null(file.EmbeddedBytes);
            Assert.Equal("a", sound.Aliases[1].Name);
            Assert.Equal(file, sound.Aliases[1].File);
        },
        range =>
        {
            Assert.Equal(zone.Length, range.EndOffset);
            Assert.Equal(2, range.Sound!.Aliases.Count);
            Assert.All(range.Sound.Aliases, alias =>
            {
                var file = Assert.IsType<WaWSoundFile>(alias.File);
                Assert.Equal(1, file.Type);
                Assert.Equal("loaded.wav", file.Name);
                Assert.Equal(3u, file.EmbeddedBytes);
                Assert.Equal(3u, file.Loaded?.DataSize);
                Assert.Equal(zone.Length - sharedLoadedFile.Length - 3, file.EmbeddedOffset);
            });
        });
        Assert.Single(WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true).AssetRanges);
    }

    [Fact]
    public void PackReader_FindsNormalizedMp3PathAndRejectsTruncatedPayload()
    {
        const int dataStart = 0x40;
        const int sectorSize = 0x40;
        byte[] mp3 = [0xFF, 0xFB, 0x44, 0xC4, 0x00];
        var pack = new byte[dataStart + sectorSize + mp3.Length];
        "0KAP"u8.CopyTo(pack);
        WriteWord(pack, 0x08, 2);
        WriteWord(pack, 0x0C, sectorSize);
        WriteWord(pack, 0x10, dataStart);
        WriteWord(pack, 0x14, 0x01020304);
        WriteWord(pack, 0x1C, 1);
        WriteWord(pack, 0x20, 0x8208FA23); // sfx/test.mp3
        WriteWord(pack, 0x24, 1);
        WriteWord(pack, 0x28, (uint)mp3.Length);
        mp3.CopyTo(pack, dataStart + sectorSize);
        using var stream = new MemoryStream(pack);
        Assert.Equal(mp3, WaWSoundPack.ReadMp3(stream, "SFX\\TEST"));
        Assert.Null(WaWSoundPack.ReadMp3(stream, "sfx/missing"));
        using var truncated = new MemoryStream(pack[..^1]);
        Assert.Null(WaWSoundPack.ReadMp3(truncated, "sfx/test.mp3"));
    }

    private static void WriteFloat(byte[] data, int offset, float value) =>
        WriteWord(data, offset, BitConverter.SingleToUInt32Bits(value));

    private static void WriteWord(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
