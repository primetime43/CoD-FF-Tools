using Call_of_Duty_FastFile_Editor.GameDefinitions;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using FastFileLib.GameDefinitions;
using System.Diagnostics;

namespace Call_of_Duty_FastFile_Editor.ZoneParsers
{
    /// <summary>
    /// Structure-based zone parser that uses header field counts instead of pattern matching.
    /// Reference: https://codresearch.dev/index.php/FastFiles_and_Zone_files_(MW2)
    ///
    /// Zone Structure:
    /// [0x00-0x33] XFile Header + XAssetList header (52 bytes for PS3/CoD4)
    /// [0x34+]     Script strings (tags) - null-terminated, count from ScriptStringCount
    /// [after tags] Asset pool records - 8 bytes each, count from AssetCount
    /// [after pool] Asset data
    /// </summary>
    public class StructureBasedZoneParser
    {
        private readonly ZoneFile _zone;
        private readonly byte[] _data;
        private readonly bool _isCod4;
        private readonly bool _isCod5;
        private readonly bool _isMW2;
        private readonly bool _isXbox360;
        private readonly bool _isPC;
        private readonly bool _isWii;
        private readonly int _headerSize;

        public StructureBasedZoneParser(ZoneFile zone)
        {
            _zone = zone;
            _data = zone.Data;
            _isCod4 = zone.ParentFastFile?.IsCod4File ?? false;
            _isCod5 = zone.ParentFastFile?.IsCod5File ?? false;
            _isMW2 = zone.ParentFastFile?.IsMW2File ?? false;
            _isXbox360 = zone.ParentFastFile?.IsXbox360 ?? false;
            _isPC = zone.ParentFastFile?.IsPC ?? false;
            _isWii = zone.ParentFastFile?.IsWii ?? false;
            // Header size dispatched via library (Wii WaW and MW2 PC = 56 bytes, MW2 Xbox 360 = 48,
            // everything else = 52). Same source as the FastFileConverter and the CLI parser.
            _headerSize = zone.AssetLayout.HeaderSize;

            string platformName = _isWii ? "Wii" : (_isXbox360 ? "Xbox 360" : (_isPC ? "PC" : "PS3"));
            Debug.WriteLine($"[StructureParser] Game: {(_isCod4 ? "CoD4" : (_isCod5 ? "WaW" : "MW2"))}, Platform: {platformName}, Header size: 0x{_headerSize:X}");
        }

        /// <summary>
        /// Parses the zone file using structure-based approach.
        /// Returns true if successful, false otherwise.
        /// </summary>
        public bool Parse()
        {
            try
            {
                var game = _zone.ParentFastFile.GameVersionEnum;
                if (!ZoneAssetPool.TryLocate(_data, game, _isXbox360, _isPC, _isWii,
                    out int stringsStart, out int table))
                    return false;

                _zone.TagSectionStartOffset = stringsStart;
                _zone.TagSectionEndOffset = table;
                _zone.AssetPoolStartOffset = table;
                var (records, end) = ReadAssetRecords(table, (int)_zone.AssetCount);
                _zone.ZoneFileAssets.ZoneAssetRecords = records;
                _zone.AssetPoolEndOffset = end;
                return records.Count == _zone.AssetCount;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[StructureParser] Exception: {ex.Message}");
                return false;
            }
        }

        private (List<ZoneAssetRecord> records, int endOffset) ReadAssetRecords(int startOffset, int count)
        {
            var records = new List<ZoneAssetRecord>();
            int offset = startOffset;
            int stride = _zone.AssetLayout.RecordSize;
            var game = _zone.ParentFastFile.GameVersionEnum;
            for (int i = 0; i < count && ZoneAssetPool.TryReadSlot(_data, offset, game, _isXbox360, _isPC, out uint type, out _); i++)
            {
                int assetTypeInt = (int)type;
                var record = new ZoneAssetRecord { AssetPoolRecordOffset = offset };

                if (_isCod4)
                {
                    if (_isPC)
                        record.AssetType_COD4_PC = (CoD4AssetTypePC)assetTypeInt;
                    else if (_isXbox360 || _isWii)
                        // CoD4 Wii uses the Xbox 360 asset type enum (drops vertexshader,
                        // keeps pixelshader) — verified against retail Reflex load FFs.
                        // Store in the Xbox 360 slot so downstream code reads the correct enum.
                        record.AssetType_COD4_Xbox360 = (CoD4AssetTypeXbox360)assetTypeInt;
                    else
                        record.AssetType_COD4 = (CoD4AssetTypePS3)assetTypeInt;
                }
                else if (_isCod5)
                {
                    // Wii uses the PC asset type enum (no pixelshader/vertexshader slots),
                    // even though it's big-endian. So store in the PC-typed field, not the PS3 one.
                    if (_isPC || _isWii)
                        record.AssetType_COD5_PC = (CoD5AssetTypePC)assetTypeInt;
                    else if (_isXbox360)
                        record.AssetType_COD5_Xbox360 = (CoD5AssetTypeXbox360)assetTypeInt;
                    else
                        record.AssetType_COD5 = (CoD5AssetTypePS3)assetTypeInt;
                }
                else if (game == GameVersion.MW3)
                    record.AssetType_MW3 = (Mw3AssetTypePS3)assetTypeInt;
                else if (_isMW2)
                {
                    if (_isPC)
                        record.AssetType_MW2_PC = (MW2AssetTypePC)assetTypeInt;
                    else if (_isXbox360)
                        record.AssetType_MW2_Xbox360 = (MW2AssetTypeXbox360)assetTypeInt;
                    else
                        record.AssetType_MW2 = (MW2AssetTypePS3)assetTypeInt;
                }

                records.Add(record);
                offset += stride;
            }

            return (records, offset);
        }
    }
}
