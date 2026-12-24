using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib.GameDefinitions;
using System.Diagnostics;
using System.Text;

namespace Call_of_Duty_FastFile_Editor.GameDefinitions
{
    /// <summary>
    /// Game definition implementation for Call of Duty: Modern Warfare 2.
    /// Supports PS3, Xbox 360, and PC with platform-specific asset type IDs.
    /// MW2 uses a different rawfile structure compared to CoD4/CoD5 (16-byte header with optional compression).
    /// </summary>
    public class MW2GameDefinition : GameDefinitionBase
    {
        /// <summary>
        /// Creates a MW2 game definition for PS3 (default).
        /// </summary>
        public MW2GameDefinition() : this(isXbox360: false, isPC: false) { }

        /// <summary>
        /// Creates a MW2 game definition for the specified platform.
        /// </summary>
        /// <param name="isXbox360">True for Xbox 360.</param>
        /// <param name="isPC">True for PC.</param>
        public MW2GameDefinition(bool isXbox360, bool isPC = false)
        {
            IsXbox360 = isXbox360;
            IsPC = isPC;
        }

        public override string GameName => MW2Definition.GameName;
        public override string ShortName => IsPC ? "MW2 (PC)" : (IsXbox360 ? "MW2 (Xbox)" : "MW2");
        public override int VersionValue => MW2Definition.VersionValue;
        public override int PCVersionValue => MW2Definition.PCVersionValue;
        public override byte[] VersionBytes => MW2Definition.VersionBytes;

        // Platform-aware asset type IDs
        // Xbox 360 doesn't have vertexshader (0x07), so all types >= 0x07 are shifted by -1 from PS3
        // PC has both vertexshader (0x07) and vertexdecl (0x08), so types >= 0x09 are shifted by +1 from PS3
        public override byte RawFileAssetType => IsPC
            ? (byte)MW2AssetTypePC.rawfile
            : (IsXbox360 ? (byte)MW2AssetTypeXbox360.rawfile : (byte)MW2AssetTypePS3.rawfile);

        public override byte LocalizeAssetType => IsPC
            ? (byte)MW2AssetTypePC.localize
            : (IsXbox360 ? (byte)MW2AssetTypeXbox360.localize : (byte)MW2AssetTypePS3.localize);

        public override byte MenuFileAssetType => IsPC
            ? (byte)MW2AssetTypePC.menufile
            : (IsXbox360 ? (byte)MW2AssetTypeXbox360.menufile : (byte)MW2AssetTypePS3.menufile);

        /// <summary>
        /// MW2 has a separate 'menu' asset type for individual menu definitions (distinct from menufile/MenuList).
        /// </summary>
        public byte MenuAssetType => IsPC
            ? (byte)MW2AssetTypePC.menu
            : (IsXbox360 ? (byte)MW2AssetTypeXbox360.menu : (byte)MW2AssetTypePS3.menu);

        public override byte XAnimAssetType => IsPC
            ? (byte)MW2AssetTypePC.xanim
            : (IsXbox360 ? (byte)MW2AssetTypeXbox360.xanim : (byte)MW2AssetTypePS3.xanim);

        public override byte StringTableAssetType => IsPC
            ? (byte)MW2AssetTypePC.stringtable
            : (IsXbox360 ? (byte)MW2AssetTypeXbox360.stringtable : (byte)MW2AssetTypePS3.stringtable);

        public override byte WeaponAssetType => IsPC
            ? (byte)MW2AssetTypePC.weapon
            : (IsXbox360 ? (byte)MW2AssetTypeXbox360.weapon : (byte)MW2AssetTypePS3.weapon);

        public override byte ImageAssetType => IsPC
            ? (byte)MW2AssetTypePC.image
            : (IsXbox360 ? (byte)MW2AssetTypeXbox360.image : (byte)MW2AssetTypePS3.image);

        /// <summary>
        /// MW2 MaterialTechniqueSet (techset) asset type ID. PS3 = 0x08, Xbox 360 = 0x07
        /// (no vertexshader slot), PC = 0x09 (extra vertexdecl slot).
        /// </summary>
        public byte TechSetAssetType => IsPC
            ? (byte)MW2AssetTypePC.techset
            : (IsXbox360 ? (byte)MW2AssetTypeXbox360.techset : (byte)MW2AssetTypePS3.techset);

        /// <summary>
        /// Recognise techset records so the Asset Pool view and per-type counts name them.
        /// For MW2 PS3 the techset bodies come from the IW4 pointer-walk; other platforms use
        /// the pattern-scan fallback (same as the other view-only types).
        /// </summary>
        public override bool IsTechSetType(int assetType) => assetType == TechSetAssetType;

        /// <summary>
        /// MW2 Material (shader) asset type ID — PS3 / Xbox 360 / PC all use 0x05 (material sits
        /// below the vertexshader/vertexdecl enum shifts).
        /// </summary>
        public byte MaterialAssetType => IsPC
            ? (byte)MW2AssetTypePC.material
            : (IsXbox360 ? (byte)MW2AssetTypeXbox360.material : (byte)MW2AssetTypePS3.material);

        /// <summary>
        /// Recognise material records so the Asset Pool labels them as the supported view-only
        /// type they are (like techsets) instead of "unsupported type". MW2 PS3 material bodies
        /// come from the IW4 pointer-walk — but only once that walk can get past the XModels that
        /// precede materials in IW4 asset order (the XModel body reader isn't complete yet), so
        /// until then they stay typed-but-unparsed.
        /// </summary>
        public override bool IsMaterialType(int assetType) => assetType == MaterialAssetType;

        /// <summary>
        /// MW2 StructuredDataDef asset type ID. PS3 = 0x26, Xbox 360 = 0x25, PC = 0x27.
        /// </summary>
        public byte StructuredDataDefAssetType => IsPC
            ? (byte)MW2AssetTypePC.structureddatadef
            : (IsXbox360 ? (byte)MW2AssetTypeXbox360.structureddatadef : (byte)MW2AssetTypePS3.structureddatadef);

        /// <summary>
        /// Recognise structureddatadef records so the Asset Pool view names them. For MW2 PS3 the
        /// def layout is dumped from the IW4 pointer-walk; other platforms have no parser yet.
        /// </summary>
        public override bool IsStructuredDataDefType(int assetType) => assetType == StructuredDataDefAssetType;

        public override string GetAssetTypeName(int assetType)
        {
            if (IsPC)
            {
                if (Enum.IsDefined(typeof(MW2AssetTypePC), assetType))
                    return ((MW2AssetTypePC)assetType).ToString();
            }
            else if (IsXbox360)
            {
                if (Enum.IsDefined(typeof(MW2AssetTypeXbox360), assetType))
                    return ((MW2AssetTypeXbox360)assetType).ToString();
            }
            else
            {
                if (Enum.IsDefined(typeof(MW2AssetTypePS3), assetType))
                    return ((MW2AssetTypePS3)assetType).ToString();
            }
            return $"unknown_0x{assetType:X2}";
        }

        public override bool IsSupportedAssetType(int assetType)
        {
            return assetType == RawFileAssetType ||
                   assetType == LocalizeAssetType ||
                   assetType == MenuFileAssetType ||
                   assetType == MenuAssetType ||  // Include 'menu' as supported to prevent it being treated as rawfile
                   assetType == XAnimAssetType ||
                   assetType == StringTableAssetType ||
                   assetType == WeaponAssetType ||
                   assetType == ImageAssetType;
        }

        /// <summary>
        /// Checks if the asset type is the 'menu' type (individual menu definitions, NOT menufile/MenuList).
        /// </summary>
        public bool IsMenuType(int assetType) => assetType == MenuAssetType;

        /// <summary>
        /// MW2 rawfile parsing with 16-byte header structure.
        ///
        /// MW2 RawFile structure (different from CoD4/WaW):
        /// struct RawFile {
        ///     const char *name;      // 4 bytes - 0xFFFFFFFF pointer placeholder
        ///     int compressedLen;     // 4 bytes - compressed size (0 if uncompressed)
        ///     int len;               // 4 bytes - decompressed/actual length
        ///     const char *buffer;    // 4 bytes - 0xFFFFFFFF pointer placeholder
        /// };
        ///
        /// Zone layout: [FF FF FF FF] [compressedLen BE] [len BE] [FF FF FF FF] [name\0] [data]
        /// </summary>
        public override RawFileNode? ParseRawFile(byte[] zoneData, int offset)
        {
            Debug.WriteLine($"[MW2] ParseRawFile at offset 0x{offset:X}");

            // Try MW2 16-byte header format first
            var result = TryParseMW2Format(zoneData, offset);
            if (result != null)
            {
                Debug.WriteLine($"[MW2] Parsed using MW2 16-byte format");
                return result;
            }

            // Fallback to standard 12-byte format (for compatibility)
            result = TryParseStandardFormat(zoneData, offset);
            if (result != null)
            {
                Debug.WriteLine($"[MW2] Parsed using standard 12-byte format (fallback)");
                return result;
            }

            Debug.WriteLine($"[MW2] Failed to parse rawfile at 0x{offset:X}");
            return null;
        }

        /// <summary>
        /// MW2 16-byte header format:
        /// [FF FF FF FF] [compressedLen] [len] [FF FF FF FF] [name\0] [data]
        ///
        /// Size fields are big-endian on PS3/Xbox 360, little-endian on PC.
        /// If compressedLen > 0, data is zlib compressed.
        /// If compressedLen == 0, data is uncompressed with length = len.
        /// </summary>
        private RawFileNode? TryParseMW2Format(byte[] zoneData, int offset)
        {
            // Need at least 16 bytes for header
            if (offset + 16 > zoneData.Length) return null;

            // First marker (name pointer placeholder) — endian-agnostic (all bytes 0xFF)
            uint marker1 = ReadUInt32BE(zoneData, offset);
            if (marker1 != 0xFFFFFFFF) return null;

            // Compressed length (0 if uncompressed) — endianness depends on platform
            int compressedLen = IsPC
                ? ReadInt32LE(zoneData, offset + 4)
                : ReadInt32BE(zoneData, offset + 4);

            // Decompressed/actual length — endianness depends on platform
            int len = IsPC
                ? ReadInt32LE(zoneData, offset + 8)
                : ReadInt32BE(zoneData, offset + 8);

            // Second marker (buffer pointer placeholder) — endian-agnostic
            uint marker2 = ReadUInt32BE(zoneData, offset + 12);
            if (marker2 != 0xFFFFFFFF) return null;

            // Validate lengths
            if (len <= 0 || len > 10_000_000) return null;
            if (compressedLen < 0 || compressedLen > 10_000_000) return null;

            // The actual data size in the zone
            int dataSize = compressedLen > 0 ? compressedLen : len;

            // Read filename (starts after 16-byte header)
            int fileNameOffset = offset + 16;
            if (fileNameOffset >= zoneData.Length) return null;

            // Check for valid filename start
            byte firstChar = zoneData[fileNameOffset];
            if (firstChar < 0x20 || firstChar > 0x7E) return null;

            string fileName = ReadNullTerminatedString(zoneData, fileNameOffset);
            if (string.IsNullOrEmpty(fileName)) return null;

            // Strict extension check: only accept extensions in RawFileConstants.FileNamePatternStrings.
            // This rejects .csv (stringtables), .menu (menufiles), .txt etc. — non-rawfile asset types
            // whose names happen to fit the 16-byte header pattern.
            if (!IsValidRawFileName(fileName))
            {
                Debug.WriteLine($"[MW2] Rejecting '{fileName}' as rawfile (16-byte) - extension not in rawfile whitelist");
                return null;
            }

            int nameByteCount = Encoding.ASCII.GetByteCount(fileName) + 1; // +1 for null terminator
            int fileDataOffset = fileNameOffset + nameByteCount;

            if (fileDataOffset + dataSize > zoneData.Length) return null;

            var node = new RawFileNode
            {
                StartOfFileHeader = offset,
                MaxSize = len, // Use decompressed length as MaxSize
                FileName = fileName,
                HeaderSize = 16 // MW2 uses 16-byte header
            };

            // Extract data
            byte[] rawBytes;
            if (compressedLen > 0)
            {
                // Data is compressed - decompress it
                byte[] compressedData = new byte[compressedLen];
                Array.Copy(zoneData, fileDataOffset, compressedData, 0, compressedLen);
                rawBytes = DecompressZlib(compressedData, len);

                // Store compression info for re-compression when saving
                node.IsCompressed = true;
                node.CompressedSize = compressedLen;
                node.AdditionalData = $"Compressed: {compressedLen} -> {len} bytes";
            }
            else
            {
                // Data is uncompressed
                rawBytes = new byte[len];
                Array.Copy(zoneData, fileDataOffset, rawBytes, 0, len);
            }

            node.RawFileBytes = rawBytes;
            node.RawFileContent = Encoding.UTF8.GetString(rawBytes);
            // End position is after the data in the zone (use actual data size, not decompressed)
            node.RawFileEndPosition = fileDataOffset + dataSize + (compressedLen == 0 ? 1 : 0);

            Debug.WriteLine($"[MW2] Found rawfile: '{fileName}' len={len} compressedLen={compressedLen}");
            return node;
        }

        /// <summary>
        /// Fallback: Standard 12-byte format (same as CoD4/WaW):
        /// [FF FF FF FF] [len] [FF FF FF FF] [name\0] [data]
        /// Length is big-endian on PS3/Xbox 360, little-endian on PC.
        /// </summary>
        private RawFileNode? TryParseStandardFormat(byte[] zoneData, int offset)
        {
            if (offset + 12 > zoneData.Length) return null;

            uint marker1 = ReadUInt32BE(zoneData, offset);
            if (marker1 != 0xFFFFFFFF) return null;

            int dataLength = IsPC
                ? ReadInt32LE(zoneData, offset + 4)
                : ReadInt32BE(zoneData, offset + 4);
            if (dataLength <= 0 || dataLength > 10_000_000) return null;

            uint marker2 = ReadUInt32BE(zoneData, offset + 8);
            if (marker2 != 0xFFFFFFFF) return null;

            int fileNameOffset = offset + 12;
            if (fileNameOffset >= zoneData.Length) return null;

            byte firstChar = zoneData[fileNameOffset];
            if (firstChar < 0x20 || firstChar > 0x7E) return null;

            string fileName = ReadNullTerminatedString(zoneData, fileNameOffset);
            if (string.IsNullOrEmpty(fileName)) return null;

            // Strict extension check: only accept extensions in RawFileConstants.FileNamePatternStrings.
            // This rejects .csv (stringtables), .menu (menufiles), .txt etc. — non-rawfile asset types
            // whose names happen to fit the standard 12-byte header pattern.
            if (!IsValidRawFileName(fileName))
            {
                Debug.WriteLine($"[MW2] Rejecting '{fileName}' as rawfile (standard) - extension not in rawfile whitelist");
                return null;
            }

            var node = new RawFileNode
            {
                StartOfFileHeader = offset,
                MaxSize = dataLength,
                FileName = fileName
            };

            int nameByteCount = Encoding.ASCII.GetByteCount(fileName) + 1;
            int fileDataOffset = fileNameOffset + nameByteCount;

            if (fileDataOffset + dataLength <= zoneData.Length)
            {
                byte[] rawBytes = new byte[dataLength];
                Array.Copy(zoneData, fileDataOffset, rawBytes, 0, dataLength);
                node.RawFileBytes = rawBytes;
                node.RawFileContent = Encoding.UTF8.GetString(rawBytes);
                node.RawFileEndPosition = fileDataOffset + dataLength + 1;
            }
            else
            {
                node.RawFileBytes = Array.Empty<byte>();
                node.RawFileContent = string.Empty;
            }

            Debug.WriteLine($"[MW2] Found rawfile (standard format): '{fileName}' size={dataLength}");
            return node;
        }

        /// <summary>
        /// Decompress zlib-compressed data. Falls back to returning the raw bytes if
        /// decompression fails (matches the historical behavior — MW2 rawfile entries
        /// sometimes have compressedLen set but invalid zlib data).
        /// </summary>
        private byte[] DecompressZlib(byte[] compressedData, int expectedLength)
        {
            if (FastFileLib.CompressionHelper.TryDecompressZlib(compressedData, out var decompressed))
                return decompressed;

            Debug.WriteLine("[MW2] Zlib decompression failed; returning raw bytes.");
            return compressedData;
        }

        /// <summary>
        /// MW2 StringTable parsing with 8-byte cell structure.
        ///
        /// MW2 uses a different StringTable structure than CoD4/WaW:
        /// struct StringTableCell {
        ///   const char *string;    // 4 bytes
        ///   int hash;              // 4 bytes (31-multiplier hash for fast lookups)
        /// };
        /// struct StringTable {
        ///   const char *name;      // 4 bytes (FF FF FF FF if inline)
        ///   int columnCount;       // 4 bytes
        ///   int rowCount;          // 4 bytes
        ///   StringTableCell *strings;  // 4 bytes (FF FF FF FF if inline)
        /// };
        ///
        /// Key difference: Each cell is 8 bytes (string pointer + hash) instead of 4 bytes.
        /// Reference: https://codresearch.dev/index.php/StringTable_Asset#Modern_Warfare_2
        /// </summary>
        public override StringTable? ParseStringTable(byte[] zoneData, int offset)
        {
            Debug.WriteLine($"[MW2] ParseStringTable at offset 0x{offset:X}");

            if (offset + 16 > zoneData.Length)
            {
                Debug.WriteLine($"[MW2] Not enough data for StringTable header at 0x{offset:X}");
                return null;
            }

            // Read the 16-byte header
            uint namePointer = ReadUInt32BE(zoneData, offset);
            int columnCount = (int)ReadUInt32BE(zoneData, offset + 4);
            int rowCount = (int)ReadUInt32BE(zoneData, offset + 8);
            uint valuesPointer = ReadUInt32BE(zoneData, offset + 12);

            Debug.WriteLine($"[MW2] StringTable Header: namePtr=0x{namePointer:X}, cols={columnCount}, rows={rowCount}, valuesPtr=0x{valuesPointer:X}");

            // Name pointer must be inline (FF FF FF FF) for embedded data
            if (namePointer != 0xFFFFFFFF)
            {
                Debug.WriteLine($"[MW2] StringTable name pointer not inline (0x{namePointer:X}), skipping.");
                return null;
            }

            // Validate row/column counts are reasonable
            if (columnCount <= 0 || columnCount > 1000 || rowCount <= 0 || rowCount > 100000)
            {
                Debug.WriteLine($"[MW2] StringTable invalid dimensions: {columnCount} x {rowCount}");
                return null;
            }

            int cellCount = rowCount * columnCount;

            // Table name follows the 16-byte header (null-terminated string)
            int tableNameOffset = offset + 16;
            string tableName = ReadNullTerminatedString(zoneData, tableNameOffset);

            if (string.IsNullOrEmpty(tableName))
            {
                Debug.WriteLine($"[MW2] StringTable empty table name at 0x{tableNameOffset:X}");
                return null;
            }

            // Validate table name looks like a CSV path
            if (!tableName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            {
                Debug.WriteLine($"[MW2] StringTable name doesn't end with .csv: '{tableName}'");
                return null;
            }

            Debug.WriteLine($"[MW2] StringTable name: '{tableName}'");

            // Calculate where the header ends (after the name string + null terminator)
            int headerLength = 16 + tableName.Length + 1;

            // Values pointer should also be inline
            if (valuesPointer != 0xFFFFFFFF)
            {
                Debug.WriteLine($"[MW2] StringTable values pointer not inline (0x{valuesPointer:X})");
                // Continue anyway - some tables may have external values
            }

            // Cell data block follows the header
            // MW2 DIFFERENCE: Each cell is 8 bytes (4-byte string pointer + 4-byte hash)
            // CoD4/WaW use 4-byte cells (just string pointer)
            int cellDataBlockOffset = offset + headerLength;
            int bytesPerCell = 8; // MW2 uses 8-byte cells (string pointer + hash)

            // Ensure enough data for cell pointers
            if (cellDataBlockOffset + (cellCount * bytesPerCell) > zoneData.Length)
            {
                Debug.WriteLine($"[MW2] Not enough data for cell pointers at 0x{cellDataBlockOffset:X}");
                return null;
            }

            // String data follows the cell pointer/hash array
            int stringBlockOffset = cellDataBlockOffset + (cellCount * bytesPerCell);

            // Read all cell strings
            var cells = new List<(int Offset, string Text)>();
            int currentStringOffset = stringBlockOffset;
            int dataStartPos = stringBlockOffset;

            for (int i = 0; i < cellCount && currentStringOffset < zoneData.Length; i++)
            {
                // Check for next asset marker (FF FF FF FF at 4-byte boundary after multiple cells)
                if (i > 0 && currentStringOffset + 4 <= zoneData.Length)
                {
                    uint marker = ReadUInt32BE(zoneData, currentStringOffset);
                    if (marker == 0xFFFFFFFF)
                    {
                        Debug.WriteLine($"[MW2] StringTable hit next asset marker at 0x{currentStringOffset:X}");
                        break;
                    }
                }

                int cellOffset = currentStringOffset;
                string cellValue = ReadNullTerminatedString(zoneData, currentStringOffset);
                cells.Add((cellOffset, cellValue));
                currentStringOffset += cellValue.Length + 1; // +1 for null terminator
            }

            Debug.WriteLine($"[MW2] StringTable read {cells.Count} strings (expected {cellCount} cells)");

            var stringTable = new StringTable
            {
                TableName = tableName,
                ColumnCount = columnCount,
                RowCount = rowCount,
                ColumnCountOffset = offset + 4,
                RowCountOffset = offset + 8,
                TableNameOffset = tableNameOffset,
                Cells = cells,
                StartOfFileHeader = offset,
                EndOfFileHeader = offset + headerLength,
                DataStartPosition = dataStartPos,
                DataEndPosition = currentStringOffset,
                AdditionalData = $"MW2 structure-based parse (8-byte cells)"
            };

            return stringTable;
        }
    }
}
