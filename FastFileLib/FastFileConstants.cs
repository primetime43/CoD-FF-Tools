namespace FastFileLib;

/// <summary>
/// Constants for FastFile compilation and processing.
/// </summary>
public static class FastFileConstants
{
    /// <summary>
    /// Valid file extensions for raw files in FastFiles.
    /// </summary>
    public static readonly string[] ValidRawFileExtensions = {
        ".cfg", ".gsc", ".atr", ".csc", ".rmb", ".arena", ".vision", ".txt",
        ".str", ".menu", ".def", ".lua", ".csv", ".graph", ".ai_bt", ".info"
    };

    /// <summary>
    /// Checks if a file extension is a valid raw file extension.
    /// </summary>
    public static bool IsValidRawFileExtension(string extension)
    {
        return ValidRawFileExtensions.Contains(extension.ToLowerInvariant());
    }

    /// <summary>
    /// Known path prefixes for flattened asset names.
    /// </summary>
    public static readonly string[] KnownAssetPrefixes = {
        "maps_mp_animscripts_",
        "maps_mp_gametypes_",
        "maps_mp_",
        "maps_",
        "clientscripts_mp_",
        "clientscripts_",
        "common_scripts_",
        "zzzz_zz_",
        "animscripts_"
    };

    /// <summary>
    /// Converts flattened asset names back to proper game paths.
    /// Example: maps_mp_gametypes__globallogic.gsc -> maps/mp/gametypes/_globallogic.gsc
    /// </summary>
    /// <param name="assetName">The flattened asset name</param>
    /// <returns>The proper game path</returns>
    public static string FixAssetPath(string assetName)
    {
        // Don't fix if it already contains forward slashes (already a path)
        if (assetName.Contains('/'))
            return assetName;

        bool hasKnownPrefix = KnownAssetPrefixes.Any(p =>
            assetName.StartsWith(p, StringComparison.OrdinalIgnoreCase));

        // If no known prefix, don't change
        if (!hasKnownPrefix)
            return assetName;

        // Get extension
        string extension = Path.GetExtension(assetName);
        string nameOnly = Path.GetFileNameWithoutExtension(assetName);

        // The conversion logic:
        // Original path: clientscripts/mp/_vehicle.csc
        // Flattened:     clientscripts_mp__vehicle.csc
        // Rules:
        //   - Single underscore (_) was a path separator (/)
        //   - Double underscore (__) was path separator + underscore (/_)
        //
        // To reverse:
        // 1. Replace __ with a placeholder that represents /_
        // 2. Replace _ with /
        // 3. Replace placeholder with _

        const string placeholder = "\x01\x02"; // Unique placeholder

        // Step 1: Replace __ with /<placeholder> (this represents /_)
        string result = nameOnly.Replace("__", "/" + placeholder);

        // Step 2: Replace remaining single _ with /
        result = result.Replace("_", "/");

        // Step 3: Replace placeholder back with underscore
        result = result.Replace(placeholder, "_");

        return result + extension;
    }

    // Header magic strings
    public const string UnsignedHeader = "IWffu100";
    public const string SignedHeader = "IWff0100";
    public const string TreyarchHeader = "TAff0100";
    public const string SledgehammerHeader = "S1ff0100";

    // Header magic as byte arrays
    public static readonly byte[] UnsignedHeaderBytes = System.Text.Encoding.ASCII.GetBytes(UnsignedHeader);
    public static readonly byte[] SignedHeaderBytes = System.Text.Encoding.ASCII.GetBytes(SignedHeader);

    // Xbox 360 signed streaming format constants
    public const string StreamingHeader = "IWffs100";
    public static readonly byte[] StreamingHeaderBytes = System.Text.Encoding.ASCII.GetBytes(StreamingHeader);

    // Xbox 360 signed format offsets
    public const int Xbox360SignedHashTableStart = 0x14;      // Hash table starts after streaming header
    public const int Xbox360SignedHashTableEnd = 0x4000;      // Hash table ends here
    public const int Xbox360SignedAuthDataEnd = 0x400C;       // 12 bytes auth data after hash table
    public const int Xbox360SignedZlibStart = 0x400C;         // Zlib stream starts here
    public const int Xbox360SignedHashTableSize = Xbox360SignedAuthDataEnd - Xbox360SignedHashTableStart; // 16376 bytes

    // Header structure offsets and sizes
    public const int HeaderSize = 12;      // 8 bytes magic + 4 bytes version
    public const int MagicLength = 8;      // Magic string length
    public const int VersionOffset = 8;    // Version starts at byte 8
    public const int VersionLength = 4;    // Version is 4 bytes

    // Compression block size
    public const int BlockSize = 65536;    // 0x10000 - 64KB blocks

    #region Zone Header Offsets

    /// <summary>
    /// Zone header sizes vary by platform:
    /// - Xbox 360 (MW2 only): 48 bytes (0x30) - no BlockSizeVertex field
    /// - PS3/CoD4/WaW (all platforms): 52 bytes (0x34) - includes BlockSizeVertex
    /// - PC: 56 bytes (0x38) - includes additional field
    /// Note: CoD4 and WaW use the same 52-byte structure across ALL platforms.
    /// </summary>
    public const int ZoneHeaderSize_Xbox360 = 0x30;  // MW2 Xbox 360 only
    public const int ZoneHeaderSize_PS3 = 0x34;      // PS3, CoD4 (all platforms), WaW (all platforms)
    public const int ZoneHeaderSize_PC = 0x34;       // PC WaW = same 52-byte layout as PS3 (verified vs real samples)
    public const int ZoneHeaderSize_Wii = 0x38;      // WaW Wii = 56-byte layout (8 blockSize slots, includes BlockSizeIndex)

    // XFile structure offsets (common to all platforms)
    public const int ZoneSizeOffset = 0x00;
    public const int ExternalSizeOffset = 0x04;
    public const int BlockSizeTempOffset = 0x08;
    public const int BlockSizePhysicalOffset = 0x0C;
    public const int BlockSizeRuntimeOffset = 0x10;
    public const int BlockSizeVirtualOffset = 0x14;
    public const int BlockSizeLargeOffset = 0x18;
    public const int BlockSizeCallbackOffset = 0x1C;
    public const int BlockSizeVertexOffset = 0x20;  // Present on WaW, CoD4 and MW2 PS3/PC
    public const int WaWWiiCollisionBlockOffset = 0x24; // Wii WaW only. The generic field key is BlockSizeIndex.

    // XAssetList offsets - PS3, CoD4, and WaW except Wii
    public const int ScriptStringCountOffset_PS3 = 0x24;
    public const int ScriptStringsPtrOffset_PS3 = 0x28;
    public const int AssetCountOffset_PS3 = 0x2C;
    public const int AssetsPtrOffset_PS3 = 0x30;

    // XAssetList offsets - Xbox 360 (MW2 only, NOT CoD4 or WaW)
    public const int ScriptStringCountOffset_Xbox360 = 0x20;
    public const int ScriptStringsPtrOffset_Xbox360 = 0x24;
    public const int AssetCountOffset_Xbox360 = 0x28;
    public const int AssetsPtrOffset_Xbox360 = 0x2C;

    // XAssetList offsets - PC
    public const int ScriptStringCountOffset_PC = 0x24;
    public const int ScriptStringsPtrOffset_PC = 0x28;
    public const int AssetCountOffset_PC = 0x2C;
    public const int AssetsPtrOffset_PC = 0x30;

    // XAssetList offsets - Wii (8 blockSize slots so XAssetList starts +4 vs PS3)
    public const int ScriptStringCountOffset_Wii = 0x28;
    public const int ScriptStringsPtrOffset_Wii = 0x2C;
    public const int AssetCountOffset_Wii = 0x30;
    public const int AssetsPtrOffset_Wii = 0x34;

    /// <summary>
    /// True if the (game, platform) pair uses the 56-byte zone header layout (8 blockSize
    /// slots, asset table starts at 0x38). Both Wii WaW and MW2 PC use this layout —
    /// MW2 PC just stores the integers little-endian instead of big-endian.
    /// Verified against retail MW2 PC samples (code_post_gfx.zone, common.zone).
    /// </summary>
    private static bool UsesEightBlockSizeLayout(GameVersion version, bool isPC, bool isWii)
    {
        return isWii || version == GameVersion.MW3 || (version == GameVersion.MW2 && isPC);
    }

    /// <summary>
    /// Gets the zone header size for the given game and platform.
    /// - Wii WaW and MW2 PC: 56 bytes (8 blockSize slots)
    /// - MW2 Xbox 360: 48 bytes (no BlockSizeVertex)
    /// - Everything else: 52-byte PS3 layout
    /// </summary>
    public static int GetZoneHeaderSize(GameVersion version, bool isXbox360, bool isPC, bool isWii = false)
    {
        if (UsesEightBlockSizeLayout(version, isPC, isWii)) return ZoneHeaderSize_Wii;

        // CoD4 and WaW use PS3-style header on all non-Wii platforms
        if (version == GameVersion.CoD4 || version == GameVersion.WaW)
            return ZoneHeaderSize_PS3;

        if (isPC)
            return ZoneHeaderSize_PC;
        if (isXbox360)
            return ZoneHeaderSize_Xbox360;
        return ZoneHeaderSize_PS3;
    }

    /// <summary>
    /// Gets the AssetCount offset for the given game and platform.
    /// </summary>
    public static int GetAssetCountOffset(GameVersion version, bool isXbox360, bool isPC, bool isWii = false)
    {
        if (UsesEightBlockSizeLayout(version, isPC, isWii)) return AssetCountOffset_Wii;

        // CoD4 and WaW use PS3-style offsets on all non-Wii platforms
        if (version == GameVersion.CoD4 || version == GameVersion.WaW)
            return AssetCountOffset_PS3;

        if (isPC)
            return AssetCountOffset_PC;
        if (isXbox360)
            return AssetCountOffset_Xbox360;
        return AssetCountOffset_PS3;
    }

    /// <summary>
    /// Gets the ScriptStringCount offset for the given game and platform.
    /// </summary>
    public static int GetScriptStringCountOffset(GameVersion version, bool isXbox360, bool isPC, bool isWii = false)
    {
        if (UsesEightBlockSizeLayout(version, isPC, isWii)) return ScriptStringCountOffset_Wii;

        // CoD4 and WaW use PS3-style offsets on all non-Wii platforms
        if (version == GameVersion.CoD4 || version == GameVersion.WaW)
            return ScriptStringCountOffset_PS3;

        if (isPC)
            return ScriptStringCountOffset_PC;
        if (isXbox360)
            return ScriptStringCountOffset_Xbox360;
        return ScriptStringCountOffset_PS3;
    }

    #endregion

    // Version bytes (big-endian)
    public static readonly byte[] CoD4Version = { 0x00, 0x00, 0x00, 0x01 };
    public static readonly byte[] WaWVersion = { 0x00, 0x00, 0x01, 0x83 };
    public static readonly byte[] MW2Version = { 0x00, 0x00, 0x01, 0x0D };

    // Asset type IDs for rawfile
    public const byte CoD4RawFileAssetType = 0x21; // 33
    public const byte WaWRawFileAssetType = 0x22;  // 34
    public const byte MW2RawFileAssetType = 0x23;  // 35

    // Asset type IDs for localize
    public const byte CoD4LocalizeAssetType = 0x18; // 24
    public const byte WaWLocalizeAssetType = 0x19;  // 25
    public const byte MW2LocalizeAssetType = 0x1A;  // 26

    // Zone header memory allocation values (big-endian)
    public static readonly byte[] CoD4MemAlloc1 = { 0x00, 0x00, 0x0F, 0x70 };
    public static readonly byte[] WaWMemAlloc1 = { 0x00, 0x00, 0x10, 0xB0 };
    public static readonly byte[] MW2MemAlloc1 = { 0x00, 0x00, 0x03, 0xB4 };

    public static readonly byte[] CoD4MemAlloc2 = { 0x00, 0x00, 0x00, 0x00 };
    public static readonly byte[] WaWMemAlloc2 = { 0x00, 0x05, 0xF8, 0xF0 };
    public static readonly byte[] MW2MemAlloc2 = { 0x00, 0x00, 0x10, 0x00 };

    public static byte[] GetVersionBytes(GameVersion version) => version switch
    {
        GameVersion.CoD4 => CoD4Version,
        GameVersion.WaW => WaWVersion,
        GameVersion.MW2 => MW2Version,
        _ => throw new ArgumentOutOfRangeException(nameof(version))
    };

    /// <summary>
    /// Platform-aware rawfile asset type ID.
    ///   - CoD4/WaW PC drop pixelshader+vertexshader (IDs shift -2 from PS3).
    ///   - Xbox 360 drops only vertexshader (-1 from PS3).
    ///   - MW2 PC instead *adds* vertexdecl (+1 from PS3, +2 from Xbox 360).
    ///   - **Wii is asymmetric**: WaW Wii uses the PC enum (no shader slots), but
    ///     CoD4 Wii (Reflex) uses the Xbox 360 enum (drops vertexshader, keeps
    ///     pixelshader). Verified against retail Reflex load FFs where the type
    ///     distribution (1×0x07 image + 3×0x06 techset + 1×0x20 rawfile) only fits
    ///     the Xbox 360 enum. IW and Treyarch made different enum-cleanup choices
    ///     for the Wii port.
    /// </summary>
    public static byte GetRawFileAssetType(GameVersion version, bool isXbox360, bool isPC, bool isWii = false)
    {
        return version switch
        {
            GameVersion.MW3 => 0x25,
            // CoD4 Wii uses Xbox 360 enum (rawfile = 0x20), not PC.
            GameVersion.CoD4 => isPC ? (byte)0x1F : (isXbox360 || isWii) ? (byte)0x20 : (byte)0x21,
            // WaW Wii uses PC enum (rawfile = 0x20).
            GameVersion.WaW  => (isPC || isWii) ? (byte)0x20 : isXbox360 ? (byte)0x21 : (byte)0x22,
            GameVersion.MW2  => isPC ? (byte)0x24 : isXbox360 ? (byte)0x22 : (byte)0x23,
            _ => throw new ArgumentOutOfRangeException(nameof(version))
        };
    }

    /// <summary>
    /// Platform-aware localize asset type ID. Same Wii asymmetry as rawfile:
    /// CoD4 Wii follows the Xbox 360 enum (localize = 0x17), WaW Wii follows the PC
    /// enum (localize = 0x17). The IDs happen to match in this case, but the reasoning
    /// is different — CoD4 Xbox 360 = 0x17 because vertexshader is dropped; WaW PC = 0x17
    /// because both shader slots are dropped.
    /// </summary>
    public static byte GetLocalizeAssetType(GameVersion version, bool isXbox360, bool isPC, bool isWii = false)
    {
        return version switch
        {
            GameVersion.CoD4 => isPC ? (byte)0x16 : (isXbox360 || isWii) ? (byte)0x17 : (byte)0x18,
            GameVersion.WaW  => (isPC || isWii) ? (byte)0x17 : isXbox360 ? (byte)0x18 : (byte)0x19,
            GameVersion.MW2  => isPC ? (byte)0x1B : isXbox360 ? (byte)0x19 : (byte)0x1A,
            _ => throw new ArgumentOutOfRangeException(nameof(version))
        };
    }

    #region Raw File Header Constants

    /// <summary>
    /// Standard raw file header size for CoD4/WaW (uncompressed).
    /// Format: [FFFFFFFF marker][size BE][FFFFFFFF marker]
    /// </summary>
    public const int RawFileHeaderSize_Standard = 12;

    /// <summary>
    /// MW2 compressed raw file header size (subsequent files).
    /// Format: [FFFFFFFF marker][compressedLen BE][uncompLen BE][FFFFFFFF marker]
    /// </summary>
    public const int RawFileHeaderSize_MW2_Compressed = 16;

    /// <summary>
    /// MW2 compressed raw file header size (first file only).
    /// Format: [FFFFFFFF marker][FFFFFFFF marker][compressedLen BE][uncompLen BE][FFFFFFFF marker]
    /// </summary>
    public const int RawFileHeaderSize_MW2_First = 20;

    /// <summary>
    /// Raw file entry marker bytes.
    /// </summary>
    public static readonly byte[] RawFileMarker = { 0xFF, 0xFF, 0xFF, 0xFF };

    #endregion

    #region Zlib Constants

    /// <summary>
    /// Zlib header first byte (CMF - Compression Method and Flags).
    /// Value 0x78 indicates deflate compression with 32K window.
    /// </summary>
    public const byte ZlibHeaderByte = 0x78;

    /// <summary>
    /// Valid zlib FLG (flags) bytes that can follow the CMF byte.
    /// </summary>
    public static readonly byte[] ZlibValidFlags = { 0x01, 0x5E, 0x9C, 0xDA };

    /// <summary>
    /// Checks if data starts with a valid zlib header.
    /// </summary>
    /// <param name="data">Data to check</param>
    /// <param name="offset">Offset to start checking at</param>
    /// <returns>True if data starts with valid zlib header</returns>
    public static bool HasZlibHeader(byte[] data, int offset = 0)
    {
        if (data == null || offset + 2 > data.Length)
            return false;

        if (data[offset] != ZlibHeaderByte)
            return false;

        return ZlibValidFlags.Contains(data[offset + 1]);
    }

    #endregion

    #region Big-Endian Helpers

    /// <summary>
    /// Reads a 32-bit big-endian integer from a byte array.
    /// </summary>
    public static int ReadBigEndianInt32(byte[] data, int offset)
    {
        if (data == null || offset + 4 > data.Length)
            throw new ArgumentException("Insufficient data for big-endian int32");

        return (data[offset] << 24) |
               (data[offset + 1] << 16) |
               (data[offset + 2] << 8) |
               data[offset + 3];
    }

    /// <summary>
    /// Writes a 32-bit big-endian integer to a byte array.
    /// </summary>
    public static void WriteBigEndianInt32(byte[] data, int offset, int value)
    {
        if (data == null || offset + 4 > data.Length)
            throw new ArgumentException("Insufficient space for big-endian int32");

        data[offset] = (byte)((value >> 24) & 0xFF);
        data[offset + 1] = (byte)((value >> 16) & 0xFF);
        data[offset + 2] = (byte)((value >> 8) & 0xFF);
        data[offset + 3] = (byte)(value & 0xFF);
    }

    /// <summary>
    /// Gets big-endian bytes for a 32-bit integer.
    /// </summary>
    public static byte[] GetBigEndianBytes(int value)
    {
        return new byte[]
        {
            (byte)((value >> 24) & 0xFF),
            (byte)((value >> 16) & 0xFF),
            (byte)((value >> 8) & 0xFF),
            (byte)(value & 0xFF)
        };
    }

    #endregion

    #region UInt32 Endian Read/Write (byte[])

    /// <summary>Reads a 32-bit unsigned integer in big-endian order.</summary>
    public static uint ReadUInt32BigEndian(byte[] data, int offset)
        => (uint)((data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3]);

    /// <summary>Reads a 32-bit unsigned integer in little-endian order.</summary>
    public static uint ReadUInt32LittleEndian(byte[] data, int offset)
        => (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));

    /// <summary>
    /// Reads a 32-bit unsigned integer at the given byte order. PC zones are
    /// little-endian; PS3 / Xbox 360 / Wii are big-endian — pass the source's IsPC.
    /// </summary>
    public static uint ReadUInt32(byte[] data, int offset, bool littleEndian)
        => littleEndian ? ReadUInt32LittleEndian(data, offset) : ReadUInt32BigEndian(data, offset);

    /// <summary>Writes a 32-bit unsigned integer in big-endian order.</summary>
    public static void WriteUInt32BigEndian(byte[] data, int offset, uint value)
    {
        data[offset]     = (byte)(value >> 24);
        data[offset + 1] = (byte)(value >> 16);
        data[offset + 2] = (byte)(value >> 8);
        data[offset + 3] = (byte)value;
    }

    /// <summary>Writes a 32-bit unsigned integer in little-endian order.</summary>
    public static void WriteUInt32LittleEndian(byte[] data, int offset, uint value)
    {
        data[offset]     = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
        data[offset + 2] = (byte)(value >> 16);
        data[offset + 3] = (byte)(value >> 24);
    }

    /// <summary>Writes a 32-bit unsigned integer at the given byte order.</summary>
    public static void WriteUInt32(byte[] data, int offset, uint value, bool littleEndian)
    {
        if (littleEndian) WriteUInt32LittleEndian(data, offset, value);
        else WriteUInt32BigEndian(data, offset, value);
    }

    /// <summary>
    /// Reads a null-terminated string starting at <paramref name="offset"/>.
    /// Defaults to Latin1 (ISO-8859-1) so single-byte extended-ASCII names/values
    /// (the encoding CoD zones use) round-trip byte-exactly; pass an explicit
    /// encoding for ASCII-only fields if preferred.
    /// </summary>
    public static string ReadNullTerminatedString(byte[] data, int offset, System.Text.Encoding? encoding = null)
    {
        int end = offset;
        while (end < data.Length && data[end] != 0) end++;
        return (encoding ?? System.Text.Encoding.Latin1).GetString(data, offset, end - offset);
    }

    #endregion

    #region Zone Header Accessors

    /// <summary>
    /// Reads the per-zone memory-allocation values from a decompressed zone header:
    /// BlockSizeTemp (MemAlloc1) at <see cref="BlockSizeTempOffset"/> and BlockSizeVertex
    /// (MemAlloc2) at <see cref="BlockSizeVertexOffset"/>, in the platform's byte order
    /// (PC = little-endian, PS3/Xbox 360/Wii = big-endian).
    ///
    /// Returns nulls when the zone is too short to hold the field. BlockSizeVertex is also
    /// null on MW2 Xbox 360, whose 48-byte header omits the slot (0x20 is ScriptStringCount
    /// there). Callers preserving per-zone MemAlloc for PC/Wii rebuilds feed the non-null
    /// results into <see cref="ZoneBuilder.WithBlockSizeTemp"/> / <c>WithBlockSizeVertex</c>.
    /// </summary>
    public static (uint? blockSizeTemp, uint? blockSizeVertex) ReadZoneMemAlloc(
        byte[] zoneData, GameVersion gameVersion, bool isXbox360, bool isPC, bool isWii)
    {
        if (zoneData == null || zoneData.Length < BlockSizeTempOffset + 4)
            return (null, null);

        uint? temp = ReadUInt32(zoneData, BlockSizeTempOffset, littleEndian: isPC);

        bool hasVertexSlot = !(gameVersion == GameVersion.MW2 && isXbox360);
        uint? vertex = (hasVertexSlot && zoneData.Length >= BlockSizeVertexOffset + 4)
            ? ReadUInt32(zoneData, BlockSizeVertexOffset, littleEndian: isPC)
            : (uint?)null;

        return (temp, vertex);
    }

    #endregion
}
