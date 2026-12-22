using System.Buffers.Binary;

namespace FastFileLib;

/// <summary>Reads MP3 payloads from big-endian WaW PS3 sound packs.</summary>
public static class WaWSoundPack
{
    public static byte[]? ReadMp3(Stream pack, string audioPath)
    {
        const int headerSize = 0x14;
        const int entrySize = 12;
        if (pack.Length < headerSize)
            return null;

        Span<byte> header = stackalloc byte[headerSize];
        pack.Position = 0;
        pack.ReadExactly(header);
        if (!header[..4].SequenceEqual("0KAP"u8))
            return null;

        long count = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        uint sectorSize = BinaryPrimitives.ReadUInt32BigEndian(header[12..]);
        long dataStart = BinaryPrimitives.ReadUInt32BigEndian(header[16..]);
        if (sectorSize == 0 || dataStart < headerSize + count * entrySize || dataStart > pack.Length)
            return null;

        uint target = HashAudioPath(audioPath);
        Span<byte> entry = stackalloc byte[entrySize];
        long first = 0, last = count - 1;
        while (first <= last)
        {
            long middle = first + (last - first) / 2;
            pack.Position = headerSize + middle * entrySize;
            pack.ReadExactly(entry);
            uint id = BinaryPrimitives.ReadUInt32BigEndian(entry);
            if (target < id)
                last = middle - 1;
            else if (target > id)
                first = middle + 1;
            else
            {
                uint sector = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
                uint size = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
                if (sector > (pack.Length - dataStart) / sectorSize)
                    return null;
                long offset = dataStart + (long)sector * sectorSize;
                if (size == 0 || size > Array.MaxLength || size > pack.Length - offset)
                    return null;

                var audio = new byte[(int)size];
                pack.Position = offset;
                pack.ReadExactly(audio);
                return audio;
            }
        }
        return null;
    }

    private static uint HashAudioPath(string path)
    {
        if (!path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
            path += ".mp3";
        uint id = 5381;
        foreach (char character in path)
            id = unchecked(id * 65599 + (character == '\\' ? '/' : char.ToLowerInvariant(character)));
        return id == 0 ? 1u : id;
    }
}
