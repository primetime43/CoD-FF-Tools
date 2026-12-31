using System.IO.Compression;
using System.Text;

namespace FastFileLib;

/// <summary>
/// Location and (optionally decompressed) contents of a single rawfile entry inside a zone.
/// Used by the compiler/patcher to enumerate existing rawfiles without re-implementing the
/// per-platform header parsing in each caller.
/// </summary>
public sealed class RawFileLocation
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Offset of the entry header, including a packed name pointer when present.</summary>
    public int HeaderOffset { get; set; }

    /// <summary>Offset of the uncompressed-length size field.</summary>
    public int SizeOffset { get; set; }

    /// <summary>Offset of the inline name, or -1 when the name is shared.</summary>
    public int NameOffset { get; set; }

    /// <summary>Offset of the first byte of the (possibly compressed) payload.</summary>
    public int DataOffset { get; set; }

    /// <summary>Uncompressed payload length declared in the header.</summary>
    public int DataSize { get; set; }

    /// <summary>Compressed payload length (MW2 only). 0 for uncompressed entries.</summary>
    public int CompressedSize { get; set; }

    /// <summary>12 for CoD4/WaW, 16 for classic MW2, 20 for the legacy first file, 24 for 64-bit MW2 PC.</summary>
    public int HeaderSize { get; set; }

    /// <summary>Exclusive serialized end, including the terminator for uncompressed data.</summary>
    public int EndOffset => DataOffset + (WasCompressed ? CompressedSize : DataSize + 1);

    /// <summary>True if the on-disk payload was zlib-compressed (MW2 path).</summary>
    public bool WasCompressed { get; set; }

    /// <summary>The decompressed payload (or raw payload for uncompressed entries).</summary>
    public byte[] Data { get; set; } = Array.Empty<byte>();
}

/// <summary>
/// Locates rawfile entries inside an already-decompressed zone, across all
/// supported game/platform combinations.
///
/// Rawfile entry layouts handled:
///   CoD4/WaW (all platforms):
///     [FF FF FF FF][len BE][FF FF FF FF][name\0][data][\0]
///     PC size words are little-endian.
///
///   MW2 PS3/Xbox 360 (standard, 16-byte header):
///     [FF FF FF FF][compressedLen BE][len BE][FF FF FF FF][name\0][zlib data]
///
///   MW2 PS3/Xbox 360 (legacy first file, 20-byte header):
///     [FF FF FF FF][FF FF FF FF][compressedLen BE][len BE][FF FF FF FF][name\0][zlib data]
///
///   MW2 PC (16-byte header, LE size fields):
///     [FF FF FF FF][compressedLen LE][len LE][FF FF FF FF][name\0][zlib data]
/// </summary>
public static class RawFileScanner
{
    public const int MaxRawFileSize = 10_000_000;

    public static IReadOnlyList<RawFileLocation> ReadForRebuild(byte[] zone, FastFileInfo info, ZoneAssetCatalog catalog)
    {
        if (info.GameVersion == GameVersion.MW2 && info.IsPC && Mw2Pc64ZoneLayout.MatchesHeader(zone))
            throw new InvalidDataException("Rebuilding 64-bit MW2 PC zones from raw files is unsupported. Use the verified raw file editor.");
        if (catalog.Entries.Count == 0 || catalog.Entries.Any(e => !e.TypeId.HasValue))
            throw new InvalidDataException("No raw files could be verified. The asset table is empty or unreadable.");
        var files = ReadVerified(zone, catalog, info.GameVersion, info.IsPC, includeFooter: false);
        if (files.Count != catalog.Entries.Count(e => e.TypeName == "rawfile" && !e.IsZoneFooter))
            throw new InvalidDataException(files.Count == 0
                ? "No raw files could be verified. Check the asset coverage report."
                : "Cannot rebuild with unresolved raw files. Check the asset coverage report.");
        return files;
    }

    internal static RawFileLocation? ReadBody(byte[] zone, ZoneAssetBody body, GameVersion game, bool pc)
    {
        if (body is not { Verified: true, Name: { Length: > 0 } name }) return null;
        if (game == GameVersion.MW2 && pc && Mw2Pc64ZoneLayout.MatchesHeader(zone))
            return ReadMw2Pc64(zone, body.StartOffset, body.EndOffset, name);
        // PC inline records use the standard reader, including its large Bink checks.
        // A packed name is available only after the catalog resolves it through block 4.
        var file = game == GameVersion.WaW && (!pc || !IsFfMarker(zone, body.StartOffset))
            ? ReadWaWLocation(zone, body.StartOffset, name, pc)
            : TryParseAt(zone, body.StartOffset, game, pc);
        return file != null && file.HeaderOffset == body.StartOffset && file.Name == name &&
            file.EndOffset == body.EndOffset ? file : null;
    }

    /// <summary>Read only the rawfile slots whose complete byte range was established by the zone reader.</summary>
    public static IReadOnlyList<RawFileLocation> ReadVerified(byte[] zone, ZoneAssetCatalog catalog,
        GameVersion game, bool pc, bool includeFooter = true)
    {
        var result = new List<RawFileLocation>();
        foreach (var entry in catalog.Entries)
        {
            if (entry.TypeName != "rawfile" || entry.IsReference || (!includeFooter && entry.IsZoneFooter))
                continue;
            if (entry.Body is { } body && ReadBody(zone, body, game, pc) is { } file)
                result.Add(file);
        }
        return result;
    }

    /// <summary>Reads PS3 WaW rawfiles with verified asset ranges.</summary>
    public static IReadOnlyList<RawFileLocation> ReadWaWPs3RawFiles(byte[] zoneData, WaWStringReferences? references = null)
    {
        references ??= WaWStringReferences.Create(zoneData, false, [], collectAssetRanges: true);
        var files = new List<RawFileLocation>();
        foreach (var range in references.AssetRanges)
        {
            if (range.TypeId != (uint)GameDefinitions.CoD5AssetTypePS3.rawfile || range.Name is not { } name ||
                ReadWaWLocation(zoneData, range.StartOffset, name) is not { } file ||
                file.EndOffset != range.EndOffset)
                continue;
            files.Add(file);
        }
        return files;
    }

    private static RawFileLocation? ReadWaWLocation(byte[] zone, int start, string name, bool pc = false)
    {
        if (!IsSerializedName(name) ||
            !TryReadWaWRawFile(zone, start, out uint pointer, out int dataOffset, out int length, out _, pc))
            return null;
        if (pointer == uint.MaxValue && Encoding.Latin1.GetString(zone, start + 12, dataOffset - start - 13) != name)
            return null;
        return new RawFileLocation
        {
            Name = name, HeaderOffset = start, SizeOffset = start + 4,
            NameOffset = pointer == uint.MaxValue ? start + 12 : -1,
            DataOffset = dataOffset, DataSize = length, HeaderSize = 12,
            Data = zone.AsSpan(dataOffset, length).ToArray()
        };
    }

    internal static bool TryReadWaWRawFile(byte[] zone, int start, out uint namePointer, out int dataOffset, out int length) =>
        TryReadWaWRawFile(zone, start, out namePointer, out dataOffset, out length, out _);

    internal static bool TryReadWaWRawFile(byte[] zone, int start, out uint namePointer, out int dataOffset, out int length,
        out string? failure, bool pc = false)
    {
        failure = null;
        namePointer = 0;
        dataOffset = length = 0;
        if (start < 0 || start > zone.Length - 12)
        {
            failure = "Could not read the 12-byte RawFile header.";
            return false;
        }
        if (!IsFfMarker(zone, start + 8))
            return false;
        namePointer = FastFileConstants.ReadUInt32(zone, start, pc);
        length = unchecked((int)FastFileConstants.ReadUInt32(zone, start + 4, pc));
        if (length < 0 || length >= zone.Length - start - 12)
        {
            failure = $"Invalid RawFile length {length} at 0x{start + 4:X}. The payload and terminator must fit in the zone.";
            return false;
        }
        if (namePointer == 0 || namePointer == uint.MaxValue - 1 || length > MaxRawFileSize)
            return false;

        dataOffset = start + 12;
        if (namePointer == uint.MaxValue)
        {
            int nameLength = zone.AsSpan(dataOffset, Math.Min(257, zone.Length - dataOffset)).IndexOf((byte)0);
            if (nameLength <= 0 || !IsSerializedName(Encoding.Latin1.GetString(zone, dataOffset, nameLength)))
                return false;
            dataOffset += nameLength + 1;
        }
        if (length >= zone.Length - dataOffset || zone[dataOffset + length] != 0)
        {
            failure = $"Expected a NUL terminator after {length} bytes of RawFile data at 0x{dataOffset + length:X}.";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Legacy recovery API for fragments. Never use these guesses for zone parsing or editing.
    /// </summary>
    /// <param name="zoneData">Decompressed zone bytes.</param>
    /// <param name="gameVersion">Detected game (drives header layout).</param>
    /// <param name="isPC">True for PC zones (drives endianness on MW2 size fields).</param>
    public static IReadOnlyList<RawFileLocation> FindRawFiles(
        byte[] zoneData,
        GameVersion gameVersion,
        bool isPC)
    {
        if (zoneData is null) throw new ArgumentNullException(nameof(zoneData));

        var results = new List<RawFileLocation>();
        var seenHeaders = new HashSet<int>();

        // Pattern set: scan for the trailing "<ext>\0" of each known name so we can
        // backtrack to the FF marker. Same approach the Editor's RawFileParser uses.
        var patterns = FastFileConstants.ValidRawFileExtensions
            .Select(ext => Encoding.ASCII.GetBytes(ext + "\0"))
            .ToArray();

        for (int i = 0; i < zoneData.Length; i++)
        {
            byte[]? matched = null;
            foreach (var p in patterns)
            {
                if (i + p.Length > zoneData.Length) continue;
                if (!zoneData.AsSpan(i, p.Length).SequenceEqual(p)) continue;
                matched = p;
                break;
            }
            if (matched is null) continue;

            // Back up to the FF FF FF FF marker preceding the filename.
            int markerEnd = FindPreviousFfMarker(zoneData, i, maxScanBack: 300);
            if (markerEnd < 0) continue;

            // markerEnd is the index of the *last* byte of the FF marker.
            // The filename starts at markerEnd + 1; reject a "marker" that's
            // actually padding (i.e. immediately followed by 0x00).
            if (zoneData[markerEnd + 1] == 0x00) continue;

            // Read the name and double-check it ends with the matched extension.
            int nameStart = markerEnd + 1;
            int nameEnd = nameStart;
            while (nameEnd < zoneData.Length && zoneData[nameEnd] != 0) nameEnd++;
            if (nameEnd <= nameStart || nameEnd >= zoneData.Length) continue;

            string name = Encoding.ASCII.GetString(zoneData, nameStart, nameEnd - nameStart);
            string extension = Encoding.ASCII.GetString(matched, 0, matched.Length - 1);
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) continue;
            if (!LooksLikeValidName(name)) continue;

            // Try to parse the header backwards from markerEnd, picking the layout
            // by game. Validate by reading the size field and checking it stays in
            // range; an out-of-range read just means this candidate isn't a rawfile.
            var loc = gameVersion == GameVersion.MW2
                ? TryParseMw2Header(zoneData, markerEnd, nameStart, nameEnd, isPC)
                : TryParseStandardHeader(zoneData, markerEnd, nameStart, nameEnd, isPC);

            if (loc is null) continue;
            if (!seenHeaders.Add(loc.HeaderOffset)) continue;

            loc.Name = name;
            results.Add(loc);
        }

        results.Sort((a, b) => a.HeaderOffset.CompareTo(b.HeaderOffset));
        return results;
    }

    /// <summary>
    /// Parses a single rawfile entry whose header is known to start at
    /// <paramref name="headerOffset"/>. Returns null if the bytes there don't
    /// match the expected header layout for the given game/platform.
    /// Use this when sequential walking has located the next entry's start —
    /// it's faster than the bulk pattern scan and avoids false positives from
    /// rawfile-extension byte sequences embedded in other asset blobs.
    /// </summary>
    public static RawFileLocation? TryParseAt(byte[] zoneData, int headerOffset, GameVersion gameVersion, bool isPC) =>
        TryParseAt(zoneData, headerOffset, gameVersion, isPC, includeData: true);

    internal static RawFileLocation? TryParseAt(byte[] zoneData, int headerOffset, GameVersion gameVersion, bool isPC,
        bool includeData)
    {
        if (zoneData is null) throw new ArgumentNullException(nameof(zoneData));
        if (gameVersion is not (GameVersion.CoD4 or GameVersion.WaW or GameVersion.MW2) ||
            headerOffset < 0 || headerOffset > zoneData.Length - 12) return null;

        // Expected layout:
        //   CoD4/WaW: [FFFF][size][FFFF][name\0][data][\0]   (12-byte header)
        //   MW2 cons: [FFFF][compLen][len][FFFF][name\0][zlib data]   (16-byte; first file may be 20)
        //   MW2 PC:   same as above with LE sizes
        // Find the second FF marker by skipping past the header to where the name starts.
        int markerEnd;
        int nameStart;

        if (gameVersion == GameVersion.MW2)
        {
            // Check the 20-byte first-file variant on console (extra leading FF marker).
            bool isFirstFileLayout = !isPC
                && headerOffset <= zoneData.Length - 20
                && IsFfMarker(zoneData, headerOffset)
                && IsFfMarker(zoneData, headerOffset + 4);
            int headerSize = isFirstFileLayout ? 20 : 16;
            if (headerOffset > zoneData.Length - headerSize) return null;
            if (!IsFfMarker(zoneData, headerOffset)) return null;
            if (!IsFfMarker(zoneData, headerOffset + headerSize - 4)) return null;
            markerEnd = headerOffset + headerSize - 1;
        }
        else
        {
            if (!IsFfMarker(zoneData, headerOffset)) return null;
            if (!IsFfMarker(zoneData, headerOffset + 8)) return null;
            markerEnd = headerOffset + 11;
        }

        nameStart = markerEnd + 1;
        int nameEnd = Array.IndexOf(zoneData, (byte)0, nameStart, Math.Min(257, zoneData.Length - nameStart));
        if (nameEnd <= nameStart) return null;
        string name = Encoding.Latin1.GetString(zoneData, nameStart, nameEnd - nameStart);
        if (!IsSerializedName(name)) return null;

        var loc = gameVersion == GameVersion.MW2
            ? TryParseMw2Header(zoneData, markerEnd, nameStart, nameEnd, isPC, headerOffset)
            : TryParseStandardHeader(zoneData, markerEnd, nameStart, nameEnd, isPC,
                allowEmpty: true, binkVideo: gameVersion == GameVersion.WaW && isPC &&
                    name.EndsWith(".bik", StringComparison.OrdinalIgnoreCase), includeData: includeData);

        if (loc is null || (!loc.WasCompressed && (loc.DataSize >= zoneData.Length - loc.DataOffset ||
            zoneData[loc.DataOffset + loc.DataSize] != 0))) return null;
        loc.Name = name;
        return loc;
    }

    private static int FindPreviousFfMarker(byte[] data, int searchStart, int maxScanBack)
    {
        for (int j = searchStart - 1; j >= 4 && (searchStart - j) <= maxScanBack; j--)
        {
            if (data[j] == 0xFF &&
                data[j - 1] == 0xFF &&
                data[j - 2] == 0xFF &&
                data[j - 3] == 0xFF)
            {
                return j;
            }
        }
        return -1;
    }

    /// <summary>
    /// CoD4/WaW 12-byte uncompressed header. markerEnd is the last byte of the
    /// trailing FF marker; the length sits at markerEnd - 7. Per
    /// docs/PC_WaW_FastFile_Format.md, PC WaW stores all multi-byte values
    /// little-endian (including the rawfile size); console is big-endian.
    /// </summary>
    private static RawFileLocation? TryParseStandardHeader(byte[] data, int markerEnd, int nameStart, int nameEnd,
        bool isPC, bool allowEmpty = false, bool binkVideo = false, bool includeData = true)
    {
        int sizeOffset = markerEnd - 7;
        int headerStart = sizeOffset - 4;
        if (headerStart < 0) return null;

        // Confirm the leading FF marker is actually present.
        if (!IsFfMarker(data, headerStart)) return null;

        int size = isPC ? ReadInt32LittleEndian(data, sizeOffset) : ReadInt32BigEndian(data, sizeOffset);
        if (size < 0 || size > MaxRawFileSize && !binkVideo || (size == 0 && !allowEmpty)) return null;

        int dataOffset = nameEnd + 1;
        if (size > data.Length - dataOffset) return null;
        if (size > MaxRawFileSize && !IsBinkPayload(data.AsSpan(dataOffset, size))) return null;
        if (size == 0 && (dataOffset >= data.Length || data[dataOffset] != 0)) return null;

        byte[] payload = includeData ? data.AsSpan(dataOffset, size).ToArray() : [];

        return new RawFileLocation
        {
            HeaderOffset = headerStart,
            SizeOffset = sizeOffset,
            NameOffset = nameStart,
            DataOffset = dataOffset,
            DataSize = size,
            CompressedSize = 0,
            HeaderSize = 12,
            WasCompressed = false,
            Data = payload,
        };
    }

    /// <summary>
    /// MW2 header. Subsequent files use 16 bytes:
    ///   [FF FF FF FF][compressedLen][len][FF FF FF FF]
    /// First file uses 20 bytes with an extra leading FF marker.
    /// markerEnd is the last byte of the FF marker just before the filename.
    /// </summary>
    private static RawFileLocation? TryParseMw2Header(byte[] data, int markerEnd, int nameStart, int nameEnd, bool isPC, int? knownStart = null)
    {
        int lenOffset = markerEnd - 7;
        int compressedLenOffset = lenOffset - 4;
        int headerStart16 = compressedLenOffset - 4;
        int headerStart20 = compressedLenOffset - 8;

        if (headerStart16 < 0) return null;

        int headerSize;
        int headerStart;

        // Classic MW2 PC uses 16-byte rawfile headers per docs/MW2_PC_FastFile_Format.md.
        // The asset table sentinel preceding the first rawfile entry on PC is
        // `[type LE][FF FF FF FF]`, so a naive "20-byte header = two FF markers in a row"
        // check false-positives on PC. Gate the 20-byte detection to console-only.
        if (!isPC && (knownStart == null || knownStart == headerStart20) && headerStart20 >= 0 &&
            IsFfMarker(data, headerStart20) &&
            IsFfMarker(data, headerStart20 + 4))
        {
            headerSize = 20;
            headerStart = headerStart20;
        }
        else if (IsFfMarker(data, headerStart16))
        {
            headerSize = 16;
            headerStart = headerStart16;
        }
        else
        {
            return null;
        }

        int compressedLen = isPC
            ? ReadInt32LittleEndian(data, compressedLenOffset)
            : ReadInt32BigEndian(data, compressedLenOffset);
        int uncompressedLen = isPC
            ? ReadInt32LittleEndian(data, lenOffset)
            : ReadInt32BigEndian(data, lenOffset);

        return DecodeMw2(data, headerStart, headerSize, lenOffset, nameStart, nameEnd, compressedLen,
            uncompressedLen, knownStart.HasValue);
    }

    internal static RawFileLocation? ReadMw2Pc64(byte[] data, int start, int end, string name)
    {
        if (start < 0 || end > data.Length || end - start <= 24) return null;
        int nameEnd = Array.IndexOf(data, (byte)0, start + 24, end - start - 24);
        if (nameEnd < 0 || Encoding.UTF8.GetString(data, start + 24, nameEnd - start - 24) != name) return null;
        int compressed = ReadInt32LittleEndian(data, start + 8);
        int size = ReadInt32LittleEndian(data, start + 12);
        if ((compressed > 0 ? compressed : size + 1L) != end - nameEnd - 1) return null;
        var file = DecodeMw2(data, start, 24, start + 12, start + 24, nameEnd, compressed, size, true);
        if (file != null) file.Name = name;
        return file;
    }

    private static RawFileLocation? DecodeMw2(byte[] data, int headerStart, int headerSize, int lenOffset,
        int nameStart, int nameEnd, int compressedLen, int uncompressedLen, bool allowEmpty)
    {
        if (uncompressedLen < 0 || (!allowEmpty && uncompressedLen == 0) || uncompressedLen > MaxRawFileSize) return null;
        if (compressedLen < 0 || compressedLen > MaxRawFileSize) return null;

        int dataOffset = nameEnd + 1;
        int onDiskSize = compressedLen > 0 ? compressedLen : uncompressedLen;
        if (onDiskSize > data.Length - dataOffset) return null;

        byte[] payload;
        bool wasCompressed = false;

        if (compressedLen > 0)
        {
            if (compressedLen < 6 || !FastFileConstants.HasZlibHeader(data, dataOffset)) return null;
            try
            {
                using var input = new RawFileZlibInput(data, dataOffset, compressedLen);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                payload = new byte[uncompressedLen];
                zlib.ReadExactly(payload);
                if (zlib.ReadByte() != -1) return null;
                wasCompressed = true;
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                return null;
            }
        }
        else
        {
            payload = new byte[onDiskSize];
            Buffer.BlockCopy(data, dataOffset, payload, 0, onDiskSize);
        }

        return new RawFileLocation
        {
            HeaderOffset = headerStart,
            SizeOffset = lenOffset,
            NameOffset = nameStart,
            DataOffset = dataOffset,
            DataSize = uncompressedLen,
            CompressedSize = compressedLen,
            HeaderSize = headerSize,
            WasCompressed = wasCompressed,
            Data = payload,
        };
    }

    // ZLibStream can return EOF on truncated input even after producing exactly Len bytes.
    // Require the decoder to finish within CompressedLen, which can include unused padding.
    private sealed class RawFileZlibInput(byte[] data, int start, int length)
        : MemoryStream(data, start, length, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = base.Read(buffer, offset, count);
            return read == 0 && count != 0 ? throw new EndOfStreamException() : read;
        }
    }

    private static bool IsFfMarker(byte[] data, int offset)
    {
        return offset >= 0 && offset <= data.Length - 4 &&
               data[offset] == 0xFF && data[offset + 1] == 0xFF &&
               data[offset + 2] == 0xFF && data[offset + 3] == 0xFF;
    }

    private static int ReadInt32BigEndian(byte[] data, int offset)
    {
        return (data[offset] << 24) |
               (data[offset + 1] << 16) |
               (data[offset + 2] << 8) |
               data[offset + 3];
    }

    private static int ReadInt32LittleEndian(byte[] data, int offset)
    {
        return data[offset] |
               (data[offset + 1] << 8) |
               (data[offset + 2] << 16) |
               (data[offset + 3] << 24);
    }

    internal static bool IsBinkPayload(ReadOnlySpan<byte> payload) =>
        payload.Length >= 8 && payload.StartsWith("BIK"u8) &&
        System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(payload[4..]) == payload.Length - 8;

    // A declared slot establishes the type. Numeric, short and extensionless names are allowed.
    internal static bool IsSerializedName(string name) =>
        name.Length is >= 1 and <= 256 && name.All(c => c is >= ' ' and <= '~');

    internal static bool LooksLikeValidName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length < 3 || name.Length > 256) return false;

        foreach (char c in name)
        {
            if (c < 0x20 || c > 0x7E) return false;
        }

        int letters = 0;
        foreach (char c in name)
        {
            if (char.IsLetter(c)) letters++;
        }
        return letters >= 2;
    }
}
