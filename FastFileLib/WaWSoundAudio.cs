using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileLib;

/// <summary>Builds standalone audio from verified native sample and prime records. Never changes zone bytes.</summary>
public static class WaWSoundAudio
{
    public static byte[] Export(ReadOnlySpan<byte> zone, WaWSoundFile file, Platform platform)
    {
        if (file.EmbeddedOffset is not int start || file.EmbeddedBytes is not > 0 ||
            (uint)start > zone.Length || file.EmbeddedBytes > zone.Length - start)
            throw new InvalidDataException("Missing or incomplete embedded sound buffer.");
        var data = zone.Slice(start, (int)file.EmbeddedBytes.Value);
        if (platform == Platform.PC && file.Loaded?.Pcm is { } pcm)
        {
            Require(pcm.Accepts(data.Length) && data.Length <= int.MaxValue - 44);
            byte[] wave = new byte[data.Length + 44];
            WriteWaveHeader(wave, 16, 36);
            WriteUInt16LittleEndian(wave.AsSpan(20), (ushort)pcm.Tag);
            WriteUInt16LittleEndian(wave.AsSpan(22), (ushort)pcm.Channels);
            WriteInt32LittleEndian(wave.AsSpan(24), pcm.Rate);
            WriteInt32LittleEndian(wave.AsSpan(28), pcm.BytesPerSecond);
            WriteUInt16LittleEndian(wave.AsSpan(32), (ushort)pcm.FrameBytes);
            WriteUInt16LittleEndian(wave.AsSpan(34), (ushort)pcm.Bits);
            data.CopyTo(wave.AsSpan(44));
            return wave;
        }
        if (platform == Platform.PC && file.Type is 1 or 3)
            return PcWave(data, file.Type == 3);
        if (platform == Platform.Wii && file.Type == 3 && data.Length > 160)
            return WiiWave(data[..160], data[160..], true);
        if (file.Type == 1 && file.Loaded?.HeaderOffset is int header && header >= 0)
        {
            if (platform == Platform.Wii && header <= start - 0xA8)
                return WiiWave(zone.Slice(header + 4, 160), data, false);
            if (platform == Platform.Xbox360 && header <= start - 0xA0)
                return XboxWave(zone.Slice(header, 0xA0), data, zone, file.Loaded);
        }
        throw new InvalidDataException("Unsupported native sound header.");
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Invalid or unsupported sound data.");
    }

    private static byte[] WiiWave(ReadOnlySpan<byte> info, ReadOnlySpan<byte> data, bool prime)
    {
        int length = ReadInt32BigEndian(info);
        int frames = ReadInt32BigEndian(info[8..]);
        int rate = ReadInt32BigEndian(info[12..]);
        int channels = ReadInt32BigEndian(info[76..]) == 0 ? 1 : 2;
        Require(frames > 0 && rate is >= 8000 and <= 96000 &&
            length == (frames + 55L) / 56 * 32 * channels &&
            (prime ? data.Length <= length && channels == 1 : length == data.Length));
        int stride = data.Length / channels;
        int count = Math.Min(frames, stride / 8 * 14);
        Require(count > 0 && count <= 32_000_000 / channels);
        byte[] result = new byte[44 + count * channels * 2];
        var format = result.AsSpan(20, 16);
        WriteUInt16LittleEndian(format, 1);
        WriteUInt16LittleEndian(format[2..], (ushort)channels);
        WriteInt32LittleEndian(format[4..], rate);
        WriteInt32LittleEndian(format[8..], rate * channels * 2);
        WriteUInt16LittleEndian(format[12..], (ushort)(channels * 2));
        WriteUInt16LittleEndian(format[14..], 16);
        WriteWaveHeader(result, 16, 36);

        for (int channel = 0; channel < channels; channel++)
        {
            var dsp = info.Slice(16 + channel * 60, 60);
            var input = data.Slice(channel * stride, stride);
            Require(ReadInt32BigEndian(dsp) == 2 && ReadInt32BigEndian(dsp[4..]) == frames + (frames + 13) / 14 * 2 - 1 &&
                ReadInt32BigEndian(dsp[8..]) == 0 && ReadInt32BigEndian(dsp[44..]) == input[0]);
            int last = ReadInt16BigEndian(dsp[48..]), previous = ReadInt16BigEndian(dsp[50..]);
            // Each DSP ADPCM frame carries a predictor/scale byte and fourteen signed nibbles.
            for (int sample = 0; sample < count; sample += 14)
            {
                int control = input[0];
                Require(control < 128);
                int scale = 1 << (control & 15);
                int pair = 12 + (control >> 4) * 4;
                int a = ReadInt16BigEndian(dsp[pair..]), b = ReadInt16BigEndian(dsp[(pair + 2)..]);
                for (int i = 0; i < 14 && sample + i < count; i++)
                {
                    byte packed = input[1 + i / 2];
                    int nibble = (i & 1) == 0 ? packed >> 4 : packed & 15;
                    int delta = (nibble >= 8 ? nibble - 16 : nibble) * scale;
                    long prediction = (long)a * last + (long)b * previous;
                    previous = last;
                    last = (int)Math.Clamp(delta + ((prediction + 1024) >> 11), short.MinValue, short.MaxValue);
                    WriteInt16LittleEndian(result.AsSpan(44 + ((sample + i) * channels + channel) * 2), (short)last);
                }
                input = input[8..];
            }
        }
        return result;
    }

    private static byte[] PcWave(ReadOnlySpan<byte> data, bool prime)
    {
        Require(data.Length >= 44 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WAVE"u8));
        long end = ReadUInt32LittleEndian(data[4..]) + 8L;
        Require(prime ? end >= data.Length : end == data.Length);
        ReadOnlySpan<byte> format = default;
        for (int p = 12; p <= data.Length - 8;)
        {
            var id = data.Slice(p, 4);
            int size = ReadInt32LittleEndian(data[(p + 4)..]);
            p += 8;
            Require(size >= 0 && p + (long)size <= end);
            if (id.SequenceEqual("data"u8))
            {
                Require(format.Length >= 16);
                int codec = ReadUInt16LittleEndian(format);
                int channels = ReadUInt16LittleEndian(format[2..]);
                int block = ReadUInt16LittleEndian(format[12..]);
                int bits = ReadUInt16LittleEndian(format[14..]);
                Require(channels is 1 or 2 && ReadInt32LittleEndian(format[4..]) is >= 8000 and <= 192000);
                if (codec == 1)
                    Require(bits is 8 or 16 && block == channels * bits / 8 &&
                        (format.Length == 16 || format.Length == 18 && ReadUInt16LittleEndian(format[16..]) == 0));
                else
                    Require(codec == 2 && bits == 4 && format.Length == 50 && block > 7 * channels &&
                        ReadUInt16LittleEndian(format[16..]) == 32 && ReadUInt16LittleEndian(format[20..]) == 7 &&
                        ReadUInt16LittleEndian(format[18..]) == 2 + (block - 7 * channels) * 2 / channels);
                int available = Math.Min(size, data.Length - p);
                int bytes = available / block * block;
                Require(bytes > 0 && bytes <= int.MaxValue - 100 && (prime || size == bytes));
                int chunk = 20 + format.Length;
                int audio = chunk + (codec == 2 ? 12 : 0);
                byte[] result = new byte[audio + 8 + bytes + (bytes & 1)];
                format.CopyTo(result.AsSpan(20));
                if (codec == 2)
                {
                    "fact"u8.CopyTo(result.AsSpan(chunk));
                    WriteInt32LittleEndian(result.AsSpan(chunk + 4), 4);
                    WriteUInt32LittleEndian(result.AsSpan(chunk + 8), (uint)(bytes / block * (long)ReadUInt16LittleEndian(format[18..])));
                }
                WriteWaveHeader(result, format.Length, audio, bytes);
                data.Slice(p, bytes).CopyTo(result.AsSpan(audio + 8));
                return result;
            }
            Require(size <= data.Length - p);
            if (id.SequenceEqual("fmt "u8))
            {
                Require(size is 16 or 18 or 50 && format.IsEmpty);
                format = data.Slice(p, size);
            }
            p += size + (size & 1);
        }
        throw new InvalidDataException("Missing WAV data chunk.");
    }

    private static byte[] XboxWave(ReadOnlySpan<byte> header, ReadOnlySpan<byte> data, ReadOnlySpan<byte> zone,
        WaWLoadedSound loaded)
    {
        const int packet = 2048;
        int blocks = data.Length / packet;
        int rate = ReadInt32BigEndian(header[0x64..]);
        int channels = header[0x68];
        int seek = loaded.TableOffset ?? -1;
        int seekBytes = (blocks + 2) * 4;
        Require(data.Length % packet == 0 && blocks is > 0 and <= ushort.MaxValue && channels is 1 or 2 &&
            rate is >= 8000 and <= 96000 && header[0x5C] == 3 && header[0x60] == 1 &&
            loaded.TableCount == blocks + 2 && seek >= 0 && seek <= zone.Length - seekBytes &&
            ReadInt32BigEndian(zone[seek..]) == 1 && ReadInt32BigEndian(zone[(seek + 4)..]) == blocks &&
            ReadInt32BigEndian(zone[(seek + 8)..]) == 0);
        // XMA1 packets carry a rolling sequence nibble. Keep the original compressed stream
        // and the native seek table (stream count, packet count and packet start samples).
        int chunk = 60 + seekBytes;
        byte[] result = new byte[chunk + 8 + data.Length];
        WriteWaveHeader(result, 32, chunk);
        var fmt = result.AsSpan(20);
        WriteUInt16LittleEndian(fmt, 0x165);
        WriteUInt16LittleEndian(fmt[2..], 16);
        WriteUInt16LittleEndian(fmt[8..], 1);
        fmt[11] = header[0x5C];
        WriteInt32LittleEndian(fmt[16..], rate);
        fmt[29] = (byte)channels;
        WriteUInt16LittleEndian(fmt[30..], channels == 1 ? (ushort)4 : (ushort)3);
        "seek"u8.CopyTo(result.AsSpan(52));
        WriteInt32LittleEndian(result.AsSpan(56), seekBytes);
        int previous = -1;
        for (int i = 0; i < blocks + 2; i++)
        {
            int value = ReadInt32BigEndian(zone[(seek + i * 4)..]);
            if (i >= 2)
            {
                Require(value > previous && data[(i - 2) * packet] >> 4 == ((i - 2) & 15));
                previous = value;
            }
            WriteInt32LittleEndian(result.AsSpan(60 + i * 4), value);
        }
        data.CopyTo(result.AsSpan(chunk + 8));
        return result;
    }

    private static void WriteWaveHeader(Span<byte> result, int formatSize, int dataChunk, int? dataSize = null)
    {
        "RIFF"u8.CopyTo(result);
        WriteInt32LittleEndian(result[4..], result.Length - 8);
        "WAVEfmt "u8.CopyTo(result[8..]);
        WriteInt32LittleEndian(result[16..], formatSize);
        "data"u8.CopyTo(result[dataChunk..]);
        WriteInt32LittleEndian(result[(dataChunk + 4)..], dataSize ?? result.Length - dataChunk - 8);
    }
}
