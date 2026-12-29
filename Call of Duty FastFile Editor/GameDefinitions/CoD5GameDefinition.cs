using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.ZoneParsers;
using FastFileLib.GameDefinitions;
using System.Diagnostics;
using System.Text;

namespace Call_of_Duty_FastFile_Editor.GameDefinitions
{
    /// <summary>
    /// Game definition implementation for Call of Duty: World at War (CoD5).
    /// Uses the default CoD4/CoD5 rawfile parsing structure.
    /// Supports both PS3 and Xbox 360 asset type IDs.
    /// </summary>
    public class CoD5GameDefinition : GameDefinitionBase
    {
        /// <summary>
        /// Creates a CoD5 game definition for PS3 (default).
        /// </summary>
        public CoD5GameDefinition() : this(isXbox360: false) { }

        /// <summary>
        /// Creates a CoD5 game definition for the specified platform.
        /// </summary>
        /// <param name="isXbox360">True for Xbox 360, false for PS3.</param>
        public CoD5GameDefinition(bool isXbox360)
        {
            IsXbox360 = isXbox360;
        }

        public override string GameName => CoD5Definition.GameName;
        public override string ShortName => IsXbox360 ? "COD5 (Xbox)" : "COD5";
        public override int VersionValue => CoD5Definition.VersionValue;
        public override int PCVersionValue => CoD5Definition.PCVersionValue;
        public override byte[] VersionBytes => CoD5Definition.VersionBytes;

        // Platform-aware asset type IDs
        // Xbox 360 doesn't have vertexshader (0x08), so all types >= 0x08 are shifted by -1
        public override byte RawFileAssetType => IsXbox360 ? (byte)CoD5AssetTypeXbox360.rawfile : (byte)CoD5AssetTypePS3.rawfile;
        public override byte LocalizeAssetType => IsXbox360 ? (byte)CoD5AssetTypeXbox360.localize : (byte)CoD5AssetTypePS3.localize;
        public override byte MenuFileAssetType => IsXbox360 ? (byte)CoD5AssetTypeXbox360.menufile : (byte)CoD5AssetTypePS3.menufile;
        public override byte XAnimAssetType => IsXbox360 ? (byte)CoD5AssetTypeXbox360.xanim : (byte)CoD5AssetTypePS3.xanim;
        public override byte StringTableAssetType => IsXbox360 ? (byte)CoD5AssetTypeXbox360.stringtable : (byte)CoD5AssetTypePS3.stringtable;
        public override byte WeaponAssetType => IsXbox360 ? (byte)CoD5AssetTypeXbox360.weapon : (byte)CoD5AssetTypePS3.weapon;
        public override byte ImageAssetType => IsXbox360 ? (byte)CoD5AssetTypeXbox360.image : (byte)CoD5AssetTypePS3.image;
        public byte MaterialAssetType => IsXbox360 ? (byte)CoD5AssetTypeXbox360.material : (byte)CoD5AssetTypePS3.material;
        public byte TechSetAssetType => IsXbox360 ? (byte)CoD5AssetTypeXbox360.techset : (byte)CoD5AssetTypePS3.techset;
        public byte ColMapSPAssetType => IsXbox360 ? (byte)CoD5AssetTypeXbox360.col_map_sp : (byte)CoD5AssetTypePS3.col_map_sp;
        public byte ColMapMPAssetType => IsXbox360 ? (byte)CoD5AssetTypeXbox360.col_map_mp : (byte)CoD5AssetTypePS3.col_map_mp;

        // Maximum bytes to search forward for alignment/padding
        // Reduced from 512 to 64 for better performance - alignment issues are typically small
        private const int MAX_ALIGNMENT_SEARCH = 64;

        public override string GetAssetTypeName(int assetType)
        {
            if (IsXbox360)
            {
                if (Enum.IsDefined(typeof(CoD5AssetTypeXbox360), assetType))
                {
                    return ((CoD5AssetTypeXbox360)assetType).ToString();
                }
            }
            else
            {
                if (Enum.IsDefined(typeof(CoD5AssetTypePS3), assetType))
                {
                    return ((CoD5AssetTypePS3)assetType).ToString();
                }
            }
            return $"unknown_0x{assetType:X2}";
        }

        public override bool IsSupportedAssetType(int assetType)
        {
            return assetType == RawFileAssetType ||
                   assetType == LocalizeAssetType ||
                   assetType == MenuFileAssetType ||
                   assetType == MaterialAssetType ||
                   assetType == TechSetAssetType ||
                   assetType == XAnimAssetType ||
                   assetType == StringTableAssetType ||
                   assetType == WeaponAssetType ||
                   assetType == ImageAssetType ||
                   assetType == ColMapSPAssetType ||
                   assetType == ColMapMPAssetType;
        }

        public override StringTable? ParseStringTable(byte[] zoneData, int offset) =>
            FastFileLib.WaWStringTableReader.TryRead(zoneData, offset, out var table) ? StringTable.FromWaW(table) : null;

        public override TechSetAsset? ParseTechSet(byte[] zoneData, int offset)
        {
            if (IsXbox360)
                return base.ParseTechSet(zoneData, offset);

            return FastFileLib.WaWTechSetReader.TryReadPs3(zoneData, offset, 0, out var set) &&
                set.Name is { Length: > 0 } ? CreateTechSetAsset(zoneData, set) : null;
        }

        internal static TechSetAsset CreateTechSetAsset(byte[] zoneData, FastFileLib.WaWTechSet set,
            FastFileLib.WaWTechniqueReferences? sharedTechniques = null)
        {
            string ReadName(FastFileLib.WaWTechSetString name) =>
                Encoding.Latin1.GetString(zoneData, name.FileOffset, name.Length);

            string DescribePointer(uint pointer, FastFileLib.WaWTechSetString? name = null) =>
                name is { } text ? ReadName(text) : pointer switch
                {
                    0 => "None",
                    uint.MaxValue or (uint.MaxValue - 1) => "Inline",
                    _ => $"0x{pointer:X8}"
                };

            string DescribeShader(uint pointer, FastFileLib.WaWShaderProgram? program) =>
                program?.Name is { } name ? ReadName(name) :
                program is { } resolved && sharedTechniques?.ResolveShaderName(resolved.NamePointer) is { } text
                    ? text : DescribePointer(pointer);

            TechniquePassInfo CreatePass(FastFileLib.WaWTechSetPass pass)
            {
                if (set.NativePlatform == FastFileLib.Platform.Wii)
                    return new TechniquePassInfo(pass.FileOffset, "", "", "", 0)
                    {
                        WiiResource = DescribePointer(pass.WiiResourcePointer, pass.WiiResourceName)
                    };
                if (set.NativePlatform == FastFileLib.Platform.PC)
                    return new TechniquePassInfo(pass.FileOffset, DescribePointer(pass.DeclarationPointer),
                        DescribePointer(pass.VertexShaderPointer, pass.VertexShaderName),
                        DescribePointer(pass.PixelShaderPointer, pass.PixelShaderName), pass.ArgumentCount)
                    {
                        ArgumentLayout = $"{pass.PerPrimitiveCount} / {pass.PerObjectCount} / {pass.StableCount}"
                    };
                var vertex = sharedTechniques?.ResolveShader(FastFileLib.WaWShaderStage.Vertex,
                    pass.VertexShaderPointer, pass.VertexProgram) ?? pass.VertexProgram;
                var pixel = sharedTechniques?.ResolveShader(FastFileLib.WaWShaderStage.Pixel,
                    pass.PixelShaderPointer, pass.PixelProgram) ?? pass.PixelProgram;
                return new TechniquePassInfo(pass.FileOffset, DescribePointer(pass.DeclarationPointer),
                    DescribeShader(pass.VertexShaderPointer, vertex), DescribeShader(pass.PixelShaderPointer, pixel), pass.ArgumentCount)
                {
                    WaWPass = pass,
                    VertexProgram = vertex,
                    PixelProgram = pixel
                };
            }

            var techniques = new TechniqueInfo[set.Techniques.Count];
            for (int slot = 0; slot < techniques.Length; slot++)
            {
                var source = set.Techniques[slot];
                uint pointer = source.Pointer;
                if (sharedTechniques != null && sharedTechniques.TryResolve(pointer, out var target))
                    source = target;
                techniques[slot] = new TechniqueInfo
                {
                    IsPresent = pointer != 0,
                    PackedPointer = pointer is 0 or uint.MaxValue ? null : pointer,
                    Name = source.Name is { } text
                        ? ReadName(text)
                        : sharedTechniques?.ResolveName(source.NamePointer) ?? $"Slot {slot}",
                    Flags = source.Flags,
                    PassCount = source.PassCount,
                    StartOffset = source.StartOffset,
                    EndOffset = source.EndOffset,
                    Passes = source.Passes.Select(CreatePass).ToArray()
                };
            }

            string name = set.Name is { } textName ? ReadName(textName) :
                sharedTechniques?.ResolveName(set.NamePointer) ?? string.Empty;
            return new TechSetAsset
            {
                Name = name,
                ReferencedName = name.Length > 1 && name[0] == ',' ? name[1..] : null,
                HasSlotDetails = true,
                NativePlatform = set.NativePlatform,
                WorldVertFormat = set.WorldVertFormat,
                ActiveTechniqueCount = techniques.Count(technique => technique.IsPresent),
                Techniques = techniques,
                StartOffset = set.StartOffset,
                EndOffset = set.EndOffset
            };
        }

        public override bool IsMaterialType(int assetType) => assetType == MaterialAssetType;
        public override bool IsTechSetType(int assetType) => assetType == TechSetAssetType;
        public bool IsColMapType(int assetType) => assetType == ColMapSPAssetType || assetType == ColMapMPAssetType;

        /// <summary>
        /// WaW menulist parsing — routes to the CoD5-specific deserializer instead of the IW4
        /// (MW2) one, which has the wrong struct layout for WaW (different field set + sizes).
        /// </summary>
        public override MenuList? ParseMenuFile(byte[] zoneData, int offset)
        {
            Debug.WriteLine($"[{ShortName}] ParseMenuFile at offset 0x{offset:X} (CoD5 layout)");
            return MenuListParser.ParseMenuList(zoneData, offset, isBigEndian: true, layout: MenuBinaryLayout.Cod5);
        }

        /// <summary>
        /// CoD5/WaW localize parsing with alignment handling.
        ///
        /// Localize entry structure uses two 4-byte pointers:
        ///   [4-byte value pointer] [4-byte key pointer] [value if inline] [key if inline]
        ///
        /// Case A - Both inline (8 consecutive FFs):
        ///   [FF FF FF FF FF FF FF FF] [LocalizedValue\0] [Key\0]
        ///
        /// Case B - Key only inline (first 4 bytes != FF):
        ///   [XX XX XX XX FF FF FF FF] [Key\0]
        ///   A zero value pointer is null. A packed value is resolved after parsing the zone.
        ///
        /// This method first tries to parse at the exact offset. If that fails,
        /// it will search forward up to 64 bytes to find a valid marker (handles alignment/padding).
        /// </summary>
        public override (LocalizedEntry? entry, int nextOffset) ParseLocalizedEntry(byte[] zoneData, int offset)
        {
            // First try exact position (most common case)
            var result = TryParseLocalizeAtOffset(zoneData, offset);
            if (result.entry != null)
            {
                return result;
            }

            // If exact position failed, search forward for a valid marker (handles alignment/padding)
            // Skip the forward search loop if we already found a marker but it failed validation
            // This prevents redundant searching when FindFirstLocalizeMarker already found this marker
            for (int searchOffset = offset + 1; searchOffset <= offset + MAX_ALIGNMENT_SEARCH && searchOffset + 8 < zoneData.Length; searchOffset++)
            {
                if (IsValidLocalizeMarker(zoneData, searchOffset))
                {
                    result = TryParseLocalizeAtOffset(zoneData, searchOffset);
                    if (result.entry != null)
                    {
                        return result;
                    }
                }
            }

            return (null, offset);
        }

        /// <summary>
        /// Checks if there's a valid localize marker at the given offset.
        /// Valid markers:
        ///   - 8 consecutive FFs (both value and key inline)
        ///   - 4 non-FF bytes followed by 4 FFs (key only inline, empty value)
        /// </summary>
        private static bool IsValidLocalizeMarker(byte[] data, int offset)
        {
            if (offset + 8 > data.Length)
                return false;

            // Check if last 4 bytes are FF (key pointer must be inline)
            bool keyPointerIsFF = data[offset + 4] == 0xFF && data[offset + 5] == 0xFF &&
                                  data[offset + 6] == 0xFF && data[offset + 7] == 0xFF;

            if (!keyPointerIsFF)
                return false;

            // Check if first 4 bytes are also FF (both inline)
            bool valuePointerIsFF = data[offset] == 0xFF && data[offset + 1] == 0xFF &&
                                    data[offset + 2] == 0xFF && data[offset + 3] == 0xFF;

            // Verify there's valid data after the marker
            if (offset + 8 >= data.Length)
                return false;

            byte nextByte = data[offset + 8];

            // The byte after marker should not be 0xFF (still in padding)
            if (nextByte == 0xFF)
                return false;

            // If only key pointer is FF (value is external), next byte starts the key (should be printable)
            if (!valuePointerIsFF && nextByte == 0x00)
                return false; // Key-only but next byte is null - not valid

            return true;
        }

        /// <summary>
        /// Attempts to parse a localize entry at the exact given offset.
        /// </summary>
        internal static (LocalizedEntry? entry, int nextOffset) TryParseLocalizeAtOffset(byte[] zoneData, int offset,
            int? verifiedEnd = null)
        {
            if (offset + 9 > zoneData.Length) // Need at least marker + 1 byte
            {
                return (null, offset);
            }

            // Check if last 4 bytes are FF (key pointer must be inline)
            bool keyPointerIsFF = zoneData[offset + 4] == 0xFF && zoneData[offset + 5] == 0xFF &&
                                  zoneData[offset + 6] == 0xFF && zoneData[offset + 7] == 0xFF;

            if (!keyPointerIsFF)
            {
                return (null, offset);
            }

            // Check if first 4 bytes are also FF (both inline)
            uint valuePointer = ReadUInt32BE(zoneData, offset);

            int currentOffset = offset + 8; // Position after the 8-byte marker

            string localizedValue;
            string key;
            int keyStartOffset;

            if (valuePointer == uint.MaxValue)
            {
                // Case A: Both pointers are FF - read value then key
                localizedValue = ReadNullTerminatedString(zoneData, currentOffset);
                // Use Length, not UTF8.GetByteCount - we read byte-by-byte, each byte = one char
                currentOffset += localizedValue.Length + 1;

                keyStartOffset = currentOffset; // Track where key starts for in-place patching
                key = ReadNullTerminatedString(zoneData, currentOffset);
                currentOffset += key.Length + 1;
            }
            else
            {
                // A null or packed value consumes no inline bytes before the key.
                localizedValue = string.Empty;
                keyStartOffset = currentOffset; // Key starts immediately after marker
                key = ReadNullTerminatedString(zoneData, currentOffset);
                currentOffset += key.Length + 1;
            }

            // An asset-pool range verifies the boundary, so the discovery heuristic is unnecessary.
            if (string.IsNullOrEmpty(key) ||
                (verifiedEnd.HasValue ? currentOffset != verifiedEnd.Value : !IsValidLocalizeKey(key)))
            {
                return (null, currentOffset);
            }

            var entry = new LocalizedEntry
            {
                Key = key,
                LocalizedText = localizedValue,
                StartOfFileHeader = offset,
                EndOfFileHeader = currentOffset,
                KeyStartOffset = keyStartOffset,
                SharedTextPointer = valuePointer is 0 or uint.MaxValue ? null : valuePointer
            };

            return (entry, currentOffset);
        }

        /// <summary>
        /// Validates that a string looks like a valid localization key.
        /// Keys are typically in SCREAMING_SNAKE_CASE (e.g., RANK_BGEN_FULL_N).
        /// Only ASCII letters, digits, and underscores are allowed.
        /// </summary>
        private static bool IsValidLocalizeKey(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Length < 3 || key.Length > 150)
                return false;

            // Must start with an uppercase ASCII letter (A-Z)
            // Real localization keys are in SCREAMING_SNAKE_CASE
            char first = key[0];
            if (!(first >= 'A' && first <= 'Z'))
                return false;

            int uppercaseCount = 0;
            int underscoreCount = 0;
            int consecutiveSameChar = 1;
            char prevChar = '\0';

            foreach (char c in key)
            {
                bool isUppercase = (c >= 'A' && c <= 'Z');
                bool isDigit = (c >= '0' && c <= '9');
                bool isUnderscore = (c == '_');

                // Only allow uppercase letters, digits, and underscores
                // This filters out lowercase-only garbage like "wwpw", "pw", etc.
                if (!isUppercase && !isDigit && !isUnderscore)
                    return false;

                if (isUppercase) uppercaseCount++;
                if (isUnderscore) underscoreCount++;

                // Check for excessive repeated characters (e.g., "WWWWW")
                if (c == prevChar)
                {
                    consecutiveSameChar++;
                    if (consecutiveSameChar > 3)
                        return false; // More than 3 consecutive same characters is suspicious
                }
                else
                {
                    consecutiveSameChar = 1;
                }
                prevChar = c;
            }

            // Must have at least one underscore (keys are SCREAMING_SNAKE_CASE)
            // This filters out short garbage like "QG", "WGW"
            if (underscoreCount == 0)
                return false;

            // Must have at least 2 uppercase letters
            if (uppercaseCount < 2)
                return false;

            return true;
        }
    }
}
