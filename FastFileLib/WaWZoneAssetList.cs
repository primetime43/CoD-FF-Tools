using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>Locates the inline script strings and asset table in a console WaW zone.</summary>
public static class WaWZoneAssetList
{
    private const uint InlinePointer = uint.MaxValue;
    private const int WordSize = sizeof(uint);
    private const int MaxScriptStrings = 16_384;
    private const int MaxStringBytes = 4_096;
    private const int MaxAssets = 100_000;

    public static bool TryLocate(byte[] zone, bool isXbox360, out int stringsStart, out int assetTableStart)
    {
        stringsStart = assetTableStart = 0;
        int headerSize = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, isXbox360, isPC: false);
        if (zone.Length < headerSize)
            return false;

        uint Read(int offset) => FastFileConstants.ReadUInt32(zone, offset, littleEndian: false);

        int listOffset = FastFileConstants.GetScriptStringCountOffset(GameVersion.WaW, isXbox360, isPC: false);
        uint stringCount = Read(listOffset);
        uint stringTable = Read(listOffset + WordSize);
        uint assetCount = Read(listOffset + 2 * WordSize);
        uint assetTable = Read(listOffset + 3 * WordSize);
        if (stringCount > MaxScriptStrings || assetCount > MaxAssets ||
            !IsInlineTable(stringTable, stringCount) || !IsInlineTable(assetTable, assetCount))
            return false;

        int firstString = headerSize + (int)stringCount * WordSize;
        int tableSize = (int)assetCount * ZoneAssetPool.RecordSize;
        int latestTableStart = zone.Length - tableSize;
        if (firstString > latestTableStart)
            return false;

        int cursor = firstString;
        for (int pointerOffset = headerSize; pointerOffset < firstString; pointerOffset += WordSize)
        {
            uint pointer = Read(pointerOffset);
            if (pointer == 0)
                continue;
            if (pointer != InlinePointer)
                return false;

            int terminator = zone.AsSpan(cursor, Math.Min(latestTableStart - cursor, MaxStringBytes)).IndexOf((byte)0);
            if (terminator < 0)
                return false;
            cursor += terminator + 1;
        }

        uint lastType = isXbox360 ? (uint)CoD5AssetTypeXbox360.packindex : (uint)CoD5AssetTypePS3.packindex;
        for (int offset = cursor; offset < cursor + tableSize; offset += ZoneAssetPool.RecordSize)
        {
            if (!ZoneAssetPool.TryReadRecord(zone, offset, littleEndian: false, out uint type, out var order) ||
                order != AssetRecordOrder.TypeFirst || type > lastType)
                return false;
        }

        stringsStart = firstString;
        assetTableStart = cursor;
        return true;
    }

    private static bool IsInlineTable(uint pointer, uint count) =>
        pointer == InlinePointer || (pointer == 0 && count == 0);
}
