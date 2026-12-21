using System.Buffers.Binary;
using System.IO.Compression;

namespace FastFileLib;

/// <summary>Unsigned big-endian WaW Xbox 360 update container with one zlib stream.</summary>
internal static class WaWConsoleZlib
{
    public static bool Matches(BinaryReader reader)
    {
        Stream stream = reader.BaseStream;
        if (!stream.CanSeek || stream.Length - stream.Position < 8)
            return false;

        long start = stream.Position;
        try
        {
            int method = reader.ReadByte();
            int flags = reader.ReadByte();
            // Deflate, at most a 32 KiB window, no preset dictionary, valid FCHECK.
            if ((method & 0x0F) != 8 || (method >> 4) > 7 || (flags & 0x20) != 0 ||
                ((method << 8) | flags) % 31 != 0)
                return false;

            stream.Position = start;
            // A big-endian block length can equal the two zlib header bytes.
            if (HasCompleteBlockFraming(reader))
                return false;

            stream.Position = start;
            using var zlib = new ZLibStream(stream, CompressionMode.Decompress, leaveOpen: true);
            Span<byte> header = stackalloc byte[FastFileConstants.ZoneHeaderSize_PS3];
            if (zlib.ReadAtLeast(header, header.Length, false) != header.Length)
                return false;

            uint size = BinaryPrimitives.ReadUInt32BigEndian(header);
            uint strings = BinaryPrimitives.ReadUInt32BigEndian(header[0x24..]);
            uint stringPointer = BinaryPrimitives.ReadUInt32BigEndian(header[0x28..]);
            uint assets = BinaryPrimitives.ReadUInt32BigEndian(header[0x2C..]);
            uint assetPointer = BinaryPrimitives.ReadUInt32BigEndian(header[0x30..]);
            return size != 0 && (ulong)strings * 4 + (ulong)assets * ZoneAssetPool.RecordSize <= size &&
                IsInlineTable(stringPointer, strings) && IsInlineTable(assetPointer, assets);
        }
        catch (InvalidDataException)
        {
            return false;
        }
        finally
        {
            stream.Position = start;
        }
    }

    private static bool IsInlineTable(uint pointer, uint count) =>
        pointer == uint.MaxValue || (pointer == 0 && count == 0);

    private static bool HasCompleteBlockFraming(BinaryReader reader)
    {
        Stream stream = reader.BaseStream;
        while (stream.Length - stream.Position >= 2)
        {
            int length = (reader.ReadByte() << 8) | reader.ReadByte();
            long remaining = stream.Length - stream.Position;
            if (length == 1 || (length == 0 && remaining == 0))
                return remaining == 0;

            int blockLength = length == 0 ? FastFileConstants.BlockSize : length;
            if (remaining < blockLength)
                return false;
            stream.Position += blockLength;
        }
        return false;
    }

    public static int Decompress(Stream input, Stream output)
    {
        long start = input.Position;
        Span<byte> trailer = stackalloc byte[sizeof(uint)];
        input.Position = input.Length - trailer.Length;
        input.ReadExactly(trailer);
        uint expectedAdler = BinaryPrimitives.ReadUInt32BigEndian(trailer);
        input.Position = start;

        try
        {
            using var zlib = new ZLibStream(input, CompressionMode.Decompress, leaveOpen: true);
            var buffer = new byte[FastFileConstants.BlockSize];
            const uint adlerBase = 65_521;
            uint a = 1, b = 0;
            int count;
            while ((count = zlib.Read(buffer)) > 0)
            {
                foreach (byte value in buffer.AsSpan(0, count))
                {
                    a = (a + value) % adlerBase;
                    b = (b + a) % adlerBase;
                }
                output.Write(buffer, 0, count);
            }

            // ZLibStream can finish a read at input EOF before consuming a truncated trailer.
            if (((b << 16) | a) != expectedAdler)
                throw new InvalidDataException("Missing or invalid zlib checksum.");
            return 1;
        }
        catch (InvalidDataException ex)
        {
            output.SetLength(0);
            throw new InvalidDataException("Invalid WaW Xbox 360 update zlib stream at offset 0x0C.", ex);
        }
    }

    public static void Compress(string zonePath, string ffPath)
    {
        using var zone = File.OpenRead(zonePath);
        using var ff = File.Create(ffPath);
        ff.Write(FastFileConstants.UnsignedHeaderBytes);
        ff.Write(FastFileInfo.GetVersionBytes(GameVersion.WaW, "Xbox360"));
        using var zlib = new ZLibStream(ff, CompressionLevel.Optimal, leaveOpen: true);
        zone.CopyTo(zlib);
    }
}
