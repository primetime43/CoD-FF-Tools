using System.Buffers.Binary;
using System.IO.Compression;

namespace FastFileLib;

/// <summary>Reads the unsigned WaW console block stream in frame order for validation.</summary>
internal static class WaWPs3FastFileReader
{
    private const int BlockSize = 0x10000;

    public static byte[] ReadZone(string path, out int blocks)
    {
        using var input = File.OpenRead(path);
        using var output = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        blocks = 0;
        if (input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length ||
            !header[..8].SequenceEqual("IWffu100"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != FastFileInfo.WaW_Console_PC_Version)
            throw new InvalidDataException("Expected the unsigned WaW console FastFile header IWffu100 and big-endian version 0x183.");

        byte[] packed = new byte[BlockSize + 2];
        byte[] decoded = new byte[BlockSize + 1];
        // WaW carries a zlib stream with the two-byte envelope header stripped.
        packed[0] = 0x78;
        packed[1] = 0x9C;
        int previousSize = BlockSize;
        Span<byte> prefix = stackalloc byte[2];
        while (input.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false) == prefix.Length)
        {
            long offset = input.Position - prefix.Length;
            int length = BinaryPrimitives.ReadUInt16BigEndian(prefix);
            if (length == 1)
            {
                if (blocks == 0)
                    throw FrameError("The stream has no data blocks", offset);
                int padding;
                while ((padding = input.ReadByte()) != -1)
                    if (padding != 0)
                        throw FrameError("Unexpected data after the end marker", input.Position - 1);
                return output.ToArray();
            }
            if (previousSize != BlockSize)
                throw FrameError("Only the final block can contain fewer than 64 KiB", offset);

            if (length == 0)
            {
                if (input.ReadAtLeast(decoded.AsSpan(0, BlockSize), BlockSize, throwOnEndOfStream: false) != BlockSize)
                    throw FrameError("The stored 64 KiB block is truncated", offset);
                previousSize = BlockSize;
            }
            else
            {
                if (length < 6 || input.ReadAtLeast(packed.AsSpan(2, length), length, throwOnEndOfStream: false) != length)
                    throw FrameError("The compressed block is truncated or its length is invalid", offset);
                try
                {
                    using var frame = new MemoryStream(packed, 0, length + 2, writable: false);
                    using var zlib = new ZLibStream(frame, CompressionMode.Decompress);
                    previousSize = zlib.ReadAtLeast(decoded, decoded.Length, throwOnEndOfStream: false);
                    if (previousSize is 0 or > BlockSize)
                        throw new InvalidDataException("Expected between 1 byte and 64 KiB of decoded data.");
                    uint expected = BinaryPrimitives.ReadUInt32BigEndian(packed.AsSpan(2 + length - sizeof(uint)));
                    if (CompressionHelper.Adler32(decoded.AsSpan(0, previousSize)) != expected)
                        throw new InvalidDataException("Missing or invalid zlib checksum.");
                }
                catch (InvalidDataException ex)
                {
                    throw FrameError($"Could not inflate and check block {blocks + 1}: {ex.Message}", offset);
                }
            }
            output.Write(decoded, 0, previousSize);
            blocks++;
        }
        throw FrameError("Missing the 0x0001 end marker", input.Position);
    }

    private static InvalidDataException FrameError(string message, long offset) =>
        new($"{message} at FastFile offset 0x{offset:X}.");
}
