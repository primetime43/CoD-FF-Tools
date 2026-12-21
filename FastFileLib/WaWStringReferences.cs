using System.Buffers.Binary;
using System.Text;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>A complete asset body in the packed zone. EndOffset is exclusive.</summary>
public readonly record struct WaWAssetRange(int PoolOffset, uint TypeId, int StartOffset, int EndOffset);

/// <summary>Maps shared WaW XStrings by replaying known block-4 allocations from the zone prefix.</summary>
public sealed class WaWStringReferences
{
    private const int StringBlock = 4;
    private const uint BlockOffsetMask = 0x1FFFFFFF;
    private const uint InlinePointer = uint.MaxValue;
    private const int MaxStringBytes = 16_384;
    private readonly byte[] _zone;
    private readonly Dictionary<int, (int Offset, int Length)> _strings;

    private WaWStringReferences(byte[] zone, Dictionary<int, (int Offset, int Length)> strings,
        IReadOnlyDictionary<int, WaWTechSet> techSets, IReadOnlyList<WaWAssetRange> assetRanges,
        int replayedAssetCount, int replayEndOffset, int replayEndBlockOffset)
    {
        _zone = zone;
        _strings = strings;
        TechSets = techSets;
        AssetRanges = assetRanges;
        ReplayedAssetCount = replayedAssetCount;
        ReplayEndOffset = replayEndOffset;
        ReplayEndBlockOffset = replayEndBlockOffset;
    }

    /// <summary>TechSets found by replay, keyed by zero-based asset record index.</summary>
    public IReadOnlyDictionary<int, WaWTechSet> TechSets { get; }
    /// <summary>Verified ranges in asset-pool order, when requested.</summary>
    public IReadOnlyList<WaWAssetRange> AssetRanges { get; }
    public int ReplayedAssetCount { get; }
    public int ReplayEndOffset { get; }
    public int ReplayEndBlockOffset { get; }

    public static WaWStringReferences Create(byte[] zone, bool isXbox360, IReadOnlyList<WaWStringTable> tables,
        int lastLocalizeOffset = -1, bool collectTechSets = false, bool collectAssetRanges = false)
    {
        var techSets = new Dictionary<int, WaWTechSet>();
        List<WaWAssetRange>? assetRanges = collectAssetRanges ? [] : null;
        var strings = MapStrings(zone, isXbox360, tables, lastLocalizeOffset, collectTechSets ? techSets : null,
            assetRanges, out int count, out int end, out int endBlock);
        return new WaWStringReferences(zone, strings, techSets,
            assetRanges is null ? [] : assetRanges.AsReadOnly(), count, end, endBlock);
    }

    public bool TryResolve(uint pointer, out int offset, out ReadOnlyMemory<byte> bytes)
    {
        offset = -1;
        bytes = default;
        if (pointer is 0 or InlinePointer)
            return false;

        uint packed = pointer - 1;
        if (packed >> 29 != StringBlock || !_strings.TryGetValue((int)(packed & BlockOffsetMask), out var location))
            return false;

        offset = location.Offset;
        bytes = _zone.AsMemory(offset, location.Length);
        return true;
    }

    public static IReadOnlyList<WaWStringTable> Resolve(byte[] zone, bool isXbox360, IReadOnlyList<WaWStringTable> tables)
    {
        if (!tables.Any(table => table.Cells.Any(cell => cell.IsUnresolved)))
            return tables;

        return Create(zone, isXbox360, tables).ResolveTables(tables);
    }

    public IReadOnlyList<WaWStringTable> ResolveTables(IReadOnlyList<WaWStringTable> tables) =>
        _strings.Count == 0 ? tables : tables.Select(ResolveTable).ToArray();

    private WaWStringTable ResolveTable(WaWStringTable table)
    {
        WaWStringTableCell[]? resolved = null;
        for (int i = 0; i < table.Cells.Count; i++)
        {
            var cell = table.Cells[i];
            if (!cell.IsUnresolved || !TryResolve(cell.Pointer, out int offset, out var bytes))
                continue;

            resolved ??= table.Cells.ToArray();
            resolved[i] = new WaWStringTableCell(cell.Pointer, offset, Encoding.Latin1.GetString(bytes.Span));
        }
        return resolved == null ? table : table with { Cells = resolved };
    }

    private static Dictionary<int, (int Offset, int Length)> MapStrings(byte[] zone, bool isXbox360,
        IReadOnlyList<WaWStringTable> tables, int lastLocalizeOffset, Dictionary<int, WaWTechSet>? techSets,
        List<WaWAssetRange>? assetRanges, out int replayedAssetCount, out int replayEndOffset, out int replayEndBlockOffset)
    {
        replayedAssetCount = replayEndOffset = replayEndBlockOffset = 0;
        var strings = new Dictionary<int, (int Offset, int Length)>();
        if (!WaWZoneAssetList.TryReadScriptStrings(zone, isXbox360, out _, out int assetTableStart, out var scriptStrings))
            return strings;

        int headerSize = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, isXbox360, isPC: false);
        int countOffset = FastFileConstants.GetAssetCountOffset(GameVersion.WaW, isXbox360, isPC: false);
        int tableSize = (int)ReadWord(zone, countOffset) * ZoneAssetPool.RecordSize;
        uint blockSize = ReadWord(zone, FastFileConstants.BlockSizeLargeOffset);
        int blockCursor = Align4(assetTableStart - headerSize) + tableSize;
        if (blockCursor > blockSize || blockSize > BlockOffsetMask + 1)
            return strings;

        foreach (var slot in scriptStrings)
        {
            if (slot.Offset is int offset)
                strings.Add(offset - headerSize, (offset, slot.Length));
        }

        int fileCursor = assetTableStart + tableSize;
        replayEndOffset = fileCursor;
        replayEndBlockOffset = blockCursor;
        int lastAssetOffset = lastLocalizeOffset;
        var tablesByOffset = new Dictionary<int, WaWStringTable>();
        foreach (var table in tables)
        {
            tablesByOffset.TryAdd(table.HeaderOffset, table);
            lastAssetOffset = Math.Max(lastAssetOffset, table.HeaderOffset);
        }
        uint localizeId = FastFileConstants.GetLocalizeAssetType(GameVersion.WaW, isXbox360, isPC: false);
        uint rawfileId = FastFileConstants.GetRawFileAssetType(GameVersion.WaW, isXbox360, isPC: false);
        uint stringTableId = isXbox360 ? (uint)CoD5AssetTypeXbox360.stringtable : (uint)CoD5AssetTypePS3.stringtable;

        for (int record = assetTableStart;
            record < assetTableStart + tableSize && (techSets != null || assetRanges != null || fileCursor <= lastAssetOffset);
            record += ZoneAssetPool.RecordSize)
        {
            int start = fileCursor;
            uint type = ReadWord(zone, record);
            if (type == localizeId)
            {
                // Localize headers load into temporary block 0. Their inline XStrings use block 4.
                if (fileCursor > zone.Length - 8)
                    break;
                uint text = ReadWord(zone, fileCursor);
                uint key = ReadWord(zone, fileCursor + 4);
                fileCursor += 8;
                int textStart = fileCursor;
                int keyStart = text == InlinePointer ? ReadStringEnd(zone, textStart) : textStart;
                if (keyStart < 0)
                    break;
                int end = key == InlinePointer ? ReadStringEnd(zone, keyStart) : keyStart;
                if (end < 0 || end - textStart > blockSize - blockCursor)
                    break;
                if (text == InlinePointer)
                    strings.Add(blockCursor, (textStart, keyStart - textStart - 1));
                if (key == InlinePointer)
                    strings.Add(blockCursor + keyStart - textStart, (keyStart, end - keyStart - 1));
                blockCursor += end - textStart;
                fileCursor = end;
            }
            else if (type == rawfileId)
            {
                // The header loads into block 0. The name and length + NUL payload use block 4.
                var rawfile = RawFileScanner.TryParseAt(zone, fileCursor, GameVersion.WaW, isPC: false);
                if (rawfile == null)
                    break;
                int payloadEnd = rawfile.DataOffset + rawfile.DataSize;
                if (payloadEnd >= zone.Length || zone[payloadEnd] != 0 ||
                    payloadEnd - rawfile.NameOffset + 1 > blockSize - blockCursor)
                    break;
                strings.Add(blockCursor, (rawfile.NameOffset, rawfile.DataOffset - rawfile.NameOffset - 1));
                fileCursor = payloadEnd + 1;
                blockCursor += fileCursor - rawfile.NameOffset;
            }
            else if (type == stringTableId)
            {
                if (!tablesByOffset.TryGetValue(fileCursor, out var table) &&
                    !WaWStringTableReader.TryRead(zone, fileCursor, out table))
                    break;

                int nameBlockOffset = Align4(blockCursor) + 0x10;
                int nameLength = table.CellArrayOffset - table.HeaderOffset - 0x10 - 1;
                int stringBlockOffset = Align4(nameBlockOffset + nameLength + 1) + table.Cells.Count * sizeof(uint);
                int endBlockOffset = stringBlockOffset + (table.EndOffset - table.StringDataOffset);
                if (endBlockOffset > blockSize)
                    break;

                strings.Add(nameBlockOffset, (table.HeaderOffset + 0x10, nameLength));
                foreach (var cell in table.Cells)
                {
                    if (cell.Pointer == InlinePointer && cell.StringOffset is int offset)
                        strings.Add(stringBlockOffset + offset - table.StringDataOffset, (offset, cell.Value!.Length));
                }
                fileCursor = table.EndOffset;
                blockCursor = endBlockOffset;
            }
            else if (!isXbox360 && type == (uint)CoD5AssetTypePS3.techset)
            {
                if (!WaWTechSetReader.TryReadPs3(zone, fileCursor, blockCursor, out var techSet) ||
                    techSet.EndBlockOffset > blockSize)
                    break;

                AddTechSetString(techSet.Name);
                foreach (var technique in techSet.Techniques)
                    AddTechSetString(technique.Name);
                foreach (var shaderName in techSet.ShaderNames)
                    AddTechSetString(shaderName);
                techSets?.Add((record - assetTableStart) / ZoneAssetPool.RecordSize, techSet);
                fileCursor = techSet.EndOffset;
                blockCursor = techSet.EndBlockOffset;
            }
            else if (!isXbox360 && WaWPs3AssetReplay.TryWalk(zone, (CoD5AssetTypePS3)type,
                fileCursor, blockCursor, (int)blockSize, out int endFile, out int endBlock, out var inlineNames))
            {
                foreach (var name in inlineNames)
                    AddTechSetString(name);
                fileCursor = endFile;
                blockCursor = endBlock;
            }
            else
            {
                break;
            }
            assetRanges?.Add(new WaWAssetRange(record, type, start, fileCursor));
            replayedAssetCount++;
            replayEndOffset = fileCursor;
            replayEndBlockOffset = blockCursor;
        }
        return strings;

        void AddTechSetString(WaWTechSetString? value)
        {
            if (value is { } text)
                strings.Add(text.BlockOffset, (text.FileOffset, text.Length));
        }
    }

    private static int ReadStringEnd(byte[] zone, int offset)
    {
        int length = zone.AsSpan(offset, Math.Min(MaxStringBytes, zone.Length - offset)).IndexOf((byte)0);
        return length < 0 ? -1 : offset + length + 1;
    }

    private static int Align4(int value) => (value + 3) & ~3;

    private static uint ReadWord(byte[] zone, int offset) => BinaryPrimitives.ReadUInt32BigEndian(zone.AsSpan(offset));
}
