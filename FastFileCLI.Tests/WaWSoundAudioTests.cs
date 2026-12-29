using static System.Buffers.Binary.BinaryPrimitives;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWSoundAudioTests
{
    private static WaWSoundFile Loaded(int offset, uint size) => new(1, null, "sample", size)
    {
        EmbeddedOffset = offset,
        Loaded = new("sample", uint.MaxValue, size, offset) { HeaderOffset = 0 }
    };

    [Fact]
    public void WiiStereoDecodesPlanarFramesAndSkipsAlignment()
    {
        byte[] zone = new byte[168 + 64];
        WriteInt32BigEndian(zone.AsSpan(4), 64);
        WriteInt32BigEndian(zone.AsSpan(12), 3);
        WriteInt32BigEndian(zone.AsSpan(16), 24000);
        foreach (int p in new[] { 20, 80 })
        {
            WriteInt32BigEndian(zone.AsSpan(p), 2);
            WriteInt32BigEndian(zone.AsSpan(p + 4), 4);
        }
        // Left channel predicts the last sample. Right channel uses a scale of two.
        WriteInt16BigEndian(zone.AsSpan(32), 2048);
        zone[169] = 0x12;
        zone[170] = 0xF0;
        zone[200] = zone[127] = 1;
        zone[201] = 0x87;
        zone[202] = 0x30;
        var audio = Loaded(168, 64);
        var wave = WaWSoundAudio.Export(zone, audio, Platform.Wii);
        Assert.Equal(2, ReadUInt16LittleEndian(wave.AsSpan(22)));
        Assert.Equal(24000, ReadInt32LittleEndian(wave.AsSpan(24)));
        Assert.Equal(12, ReadInt32LittleEndian(wave.AsSpan(40)));
        Assert.Equal(new short[] { 1, -16, 3, 14, 2, 6 },
            Enumerable.Range(0, 6).Select(i => ReadInt16LittleEndian(wave.AsSpan(44 + 2 * i))));
        zone[200] = zone[127] = 128;
        Assert.Throws<InvalidDataException>(() => WaWSoundAudio.Export(zone, audio, Platform.Wii));
    }

    [Fact]
    public void WiiPrimeOnlyDecodesAvailableFramesAndRejectsTruncatedHeaders()
    {
        byte[] zone = new byte[168];
        WriteInt32BigEndian(zone, 64);
        WriteInt32BigEndian(zone.AsSpan(8), 70);
        WriteInt32BigEndian(zone.AsSpan(12), 32000);
        WriteInt32BigEndian(zone.AsSpan(16), 2);
        WriteInt32BigEndian(zone.AsSpan(20), 79);
        var prime = new WaWSoundFile(3, "dir", "test", 168) { EmbeddedOffset = 0 };
        Assert.Equal(44 + 28, WaWSoundAudio.Export(zone, prime, Platform.Wii).Length);
        Assert.Throws<InvalidDataException>(() => WaWSoundAudio.Export(zone, prime with { EmbeddedBytes = 160 }, Platform.Wii));
        Assert.Throws<InvalidDataException>(() => WaWSoundAudio.Export(zone, prime with { EmbeddedOffset = -1 }, Platform.Wii));
    }

    [Fact]
    public void PcPrimeTrimsIncompleteBlocksAndRepairsChunkSizes()
    {
        byte[] input = new byte[90];
        "RIFF"u8.CopyTo(input);
        WriteInt32LittleEndian(input.AsSpan(4), 86);
        "WAVEfmt "u8.CopyTo(input.AsSpan(8));
        WriteInt32LittleEndian(input.AsSpan(16), 50);
        WriteUInt16LittleEndian(input.AsSpan(20), 2);
        WriteUInt16LittleEndian(input.AsSpan(22), 1);
        WriteInt32LittleEndian(input.AsSpan(24), 44100);
        WriteUInt16LittleEndian(input.AsSpan(32), 8);
        WriteUInt16LittleEndian(input.AsSpan(34), 4);
        WriteUInt16LittleEndian(input.AsSpan(36), 32);
        WriteUInt16LittleEndian(input.AsSpan(38), 4);
        WriteUInt16LittleEndian(input.AsSpan(40), 7);
        "data"u8.CopyTo(input.AsSpan(70));
        WriteInt32LittleEndian(input.AsSpan(74), 16);
        var prime = new WaWSoundFile(3, "dir", "test.wav", 90) { EmbeddedOffset = 0 };
        var wave = WaWSoundAudio.Export(input, prime, Platform.PC);
        Assert.Equal(wave.Length - 8, ReadInt32LittleEndian(wave.AsSpan(4)));
        Assert.True(wave.AsSpan(70).StartsWith("fact"u8));
        Assert.Equal(4, ReadInt32LittleEndian(wave.AsSpan(78)));
        Assert.Equal(8, ReadInt32LittleEndian(wave.AsSpan(86)));
        Assert.Equal(input[78..86], wave[90..]);
        Assert.Throws<InvalidDataException>(() => WaWSoundAudio.Export(input, prime with { Type = 1 }, Platform.PC));
        WriteInt32LittleEndian(input.AsSpan(16), int.MaxValue);
        Assert.Throws<InvalidDataException>(() => WaWSoundAudio.Export(input, prime, Platform.PC));
    }

    [Fact]
    public void XboxPreservesPacketsAndConvertsNativeSeekWords()
    {
        const int seek = 160 + 4096;
        byte[] zone = new byte[seek + 16];
        zone[0x5C] = 3;
        zone[0x60] = 1;
        WriteInt32BigEndian(zone.AsSpan(0x64), 48000);
        zone[0x68] = 2;
        zone[160] = 8;
        zone[160 + 2048] = 0x18;
        WriteInt32BigEndian(zone.AsSpan(seek), 1);
        WriteInt32BigEndian(zone.AsSpan(seek + 4), 2);
        WriteInt32BigEndian(zone.AsSpan(seek + 12), 8192);
        var sound = Loaded(160, 4096);
        sound = sound with { Loaded = sound.Loaded! with { TableOffset = seek, TableCount = 4 } };
        var xma = WaWSoundAudio.Export(zone, sound, Platform.Xbox360);
        Assert.Equal(0x165, ReadUInt16LittleEndian(xma.AsSpan(20)));
        Assert.Equal(48000, ReadInt32LittleEndian(xma.AsSpan(36)));
        Assert.Equal(2, xma[49]);
        Assert.Equal(8192, ReadInt32LittleEndian(xma.AsSpan(72)));
        Assert.Equal(zone[160..seek], xma[84..]);
        zone[160 + 2048] = 8;
        Assert.Throws<InvalidDataException>(() => WaWSoundAudio.Export(zone, sound, Platform.Xbox360));
        Assert.Throws<InvalidDataException>(() => WaWSoundAudio.Export(zone[..seek], sound, Platform.Xbox360));
    }
}
