using System.Buffers.Binary;

namespace FastFileLib.Iw4;

/// <summary>Variable-length DB_Header following the MW2 console magic and version.</summary>
public sealed record Mw2ConsoleHeader(byte AllowOnlineUpdate, ulong CreationTime, uint Region,
    uint EntryCount, uint FileSize, uint MaxFileSize, int HeaderEnd)
{
    public const int EntrySize = 0x14;
    internal const int EntriesStart = 0x1D;

    /// <summary>Reads from a seekable FastFile and leaves it immediately after the two size words.</summary>
    public static Mw2ConsoleHeader? Read(Stream file)
    {
        if (file.Length < EntriesStart + 8) return null;

        file.Position = 12;
        Span<byte> fields = stackalloc byte[EntriesStart - 12];
        file.ReadExactly(fields);
        uint count = BinaryPrimitives.ReadUInt32BigEndian(fields[13..]);
        long end = EntriesStart + (long)count * EntrySize + 8;
        if (end > file.Length || end > int.MaxValue) return null;

        file.Position = end - 8;
        Span<byte> sizes = stackalloc byte[8];
        file.ReadExactly(sizes);
        return new(fields[0], BinaryPrimitives.ReadUInt64BigEndian(fields[1..]),
            BinaryPrimitives.ReadUInt32BigEndian(fields[9..]), count,
            BinaryPrimitives.ReadUInt32BigEndian(sizes), BinaryPrimitives.ReadUInt32BigEndian(sizes[4..]), (int)end);
    }
}
