using System.Buffers.Binary;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>
/// Recovers PS3 TechSet bodies beyond the last verified asset range. Offsets recovered here
/// are file offsets only. The skipped assets leave the block-4 position unknown.
/// </summary>
public static class WaWTechSetDiscovery
{
    private const uint Inline = uint.MaxValue;
    private const int FxHeaderSize = 0x24;
    private const int ModelHeaderSize = 0xD4;
    private const int WeaponHeaderSize = 0x9AC;

    public static IReadOnlyDictionary<int, WaWTechSet> RecoverPs3(byte[] zone,
        IReadOnlyDictionary<int, WaWTechSet> exact) => RecoverPs3(zone, exact, out _);

    public static IReadOnlyDictionary<int, WaWTechSet> RecoverPs3(byte[] zone,
        IReadOnlyDictionary<int, WaWTechSet> exact, out IReadOnlyDictionary<int, IReadOnlySet<uint>> followingFxNamePointers)
    {
        var fxNamePointers = new Dictionary<int, IReadOnlySet<uint>>();
        followingFxNamePointers = fxNamePointers;
        var recovered = new Dictionary<int, WaWTechSet>();
        if (!WaWZoneAssetList.TryLocate(zone, false, out _, out int tableStart))
            return recovered;

        int count = (int)ReadWord(zone, FastFileConstants.GetAssetCountOffset(GameVersion.WaW, false, false));
        var types = new CoD5AssetTypePS3[count];
        for (int i = 0; i < types.Length; i++)
            types[i] = (CoD5AssetTypePS3)ReadWord(zone, tableStart + i * ZoneAssetPool.RecordSize);

        int firstMissing = Array.FindIndex(types, type => type == CoD5AssetTypePS3.techset);
        if (exact.Count > 0)
        {
            firstMissing = exact.Keys.Max() + 1;
            firstMissing = Array.FindIndex(types, firstMissing, type => type == CoD5AssetTypePS3.techset);
        }
        if (firstMissing < 0)
            return recovered;

        int bodyStart = tableStart + count * ZoneAssetPool.RecordSize;
        int scanStart = exact.Count == 0 ? bodyStart : exact.Values.Max(set => set.EndOffset);
        var fx = FindFxAnchors(zone, types, scanStart, exact.Count == 0 ? 0 : exact.Keys.Max() + 1);
        if (fx.Count == 0)
            return recovered;

        uint blockSize = ReadWord(zone, FastFileConstants.BlockSizeLargeOffset);
        var candidates = FindCandidates(zone, scanStart, blockSize);
        for (int index = firstMissing; index < types.Length; index++)
        {
            if (types[index] != CoD5AssetTypePS3.techset)
                continue;
            int next = index + 1;
            while (next < types.Length && types[next] == CoD5AssetTypePS3.techset)
                next++;

            var before = fx.LastOrDefault(anchor => anchor.Record < index);
            var after = fx.Find(anchor => anchor.Record >= next);
            int min = before.NameEnd == 0 ? scanStart : before.NameEnd;
            int max = after.NameEnd == 0 ? zone.Length : after.Offset;
            int? exactStart = before.IsReference && before.Record == index - 1 ? before.NameEnd : null;
            int? exactEnd = after.NameEnd != 0 && after.Record == next ? after.Offset : null;
            if (exactEnd == null && next < types.Length && types[next] == CoD5AssetTypePS3.xmodel &&
                before.NameEnd != 0 && after.NameEnd != 0)
            {
                exactEnd = FindModelAnchor(zone, types, before, after, next);
            }

            // Use a neighboring typed asset or a known start to establish the run.
            // Empty TechSets and XModels have identical fixed headers in this format.
            if (exactStart != null || exactEnd != null || (before.NameEnd != 0 && after.NameEnd != 0))
            {
                List<WaWTechSet>? match = null;
                foreach (var start in candidates.Values)
                {
                    if (start.StartOffset < min || start.EndOffset > max ||
                        (exactStart is int position && start.StartOffset != position))
                        continue;

                    var run = new List<WaWTechSet> { start };
                    while (run.Count < next - index && candidates.TryGetValue(run[^1].EndOffset, out var following))
                        run.Add(following);
                    int end = run[^1].EndOffset;
                    if (run.Count != next - index || end > max ||
                        (exactEnd is int expected ? end != expected : !MatchesFollowingAsset(zone, types, next, end)))
                        continue;
                    if (match != null)
                    {
                        match = null;
                        break;
                    }
                    match = run;
                }
                if (match != null)
                {
                    for (int offset = 0; offset < match.Count; offset++)
                        recovered.Add(index + offset, match[offset]);
                    // The next effect's inline name starts at the end of this run
                    // in block 4. A consecutive effect can refer to it by XString.
                    if (after.Record == next && !after.IsReference && exactEnd == after.Offset)
                    {
                        var subsequent = fx.Find(anchor => anchor.Record == next + 1);
                        if (subsequent.NameEnd != 0 && !subsequent.IsReference &&
                            TryGetFxElementEnd(zone, after, subsequent.Offset, out _))
                        {
                            var pointers = ReadFxElementNamePointers(zone, subsequent);
                            if (pointers.Count > 0)
                                fxNamePointers.Add(after.Offset, pointers);
                        }
                    }
                }
            }
            index = next - 1;
        }

        // A recovered run may not overlap or move backward relative to its neighbors.
        int previousEnd = scanStart;
        foreach (var set in recovered.Values)
        {
            if (set.StartOffset < previousEnd)
            {
                fxNamePointers.Clear();
                return new Dictionary<int, WaWTechSet>();
            }
            previousEnd = set.EndOffset;
        }
        return recovered;
    }

    private static Dictionary<int, WaWTechSet> FindCandidates(byte[] zone, int start, uint blockSize)
    {
        var candidates = new Dictionary<int, WaWTechSet>();
        for (int offset = start; offset < zone.Length - WaWTechSetReader.HeaderSize; offset++)
        {
            if (zone[offset] != 0xFF || ReadWord(zone, offset) != Inline ||
                ReadNameEnd(zone, offset + WaWTechSetReader.HeaderSize) < 0)
                continue;

            var slots = zone.AsSpan(offset + 8, WaWTechSetReader.TechniqueCount * 4);
            if (!HasTechniquePointers(slots, blockSize) ||
                !WaWTechSetReader.TryReadPs3(zone, offset, 0, out var set))
                continue;
            candidates.Add(offset, set);
        }
        return candidates;
    }

    private static bool HasTechniquePointers(ReadOnlySpan<byte> slots, uint blockSize)
    {
        for (int i = 0; i < slots.Length; i += sizeof(uint))
        {
            uint pointer = BinaryPrimitives.ReadUInt32BigEndian(slots[i..]);
            if (pointer is 0 or Inline)
                continue;
            uint address = pointer - 1;
            if (address >> 29 != 4 || (address & 3) != 0 || (address & 0x1FFFFFFF) >= blockSize)
                return false;
        }
        return true;
    }

    private static List<FxAnchor> FindFxAnchors(byte[] zone, CoD5AssetTypePS3[] types, int start, int firstRecord)
    {
        var records = new List<int>();
        for (int i = firstRecord; i < types.Length; i++)
            if (types[i] == CoD5AssetTypePS3.fx)
                records.Add(i);

        var anchors = new List<FxAnchor>(records.Count);
        for (int offset = start; offset < zone.Length - FxHeaderSize; offset++)
        {
            if (zone[offset] != 0xFF || ReadWord(zone, offset) != Inline || ReadWord(zone, offset + 4) == Inline)
                continue;

            int nameStart = offset + FxHeaderSize;
            bool reference = zone[nameStart] == ',';
            if (reference ? zone.AsSpan(offset + 4, FxHeaderSize - 4).ContainsAnyExcept((byte)0)
                : ReadWord(zone, offset + 32) != Inline || !HasFxElements(zone, offset))
                continue;
            int end = ReadNameEnd(zone, nameStart);
            if (end < 0)
                continue;
            if (anchors.Count == records.Count)
                return [];
            int record = records[anchors.Count];
            if (anchors.LastOrDefault() is { IsReference: true } previous &&
                previous.Record + 1 == record && previous.NameEnd != offset)
                return [];
            anchors.Add(new FxAnchor(record, offset, end, reference));
        }
        return anchors.Count == records.Count ? anchors : [];
    }

    private static bool HasFxElements(byte[] zone, int offset)
    {
        ulong count = (ulong)ReadWord(zone, offset + 0x10) + ReadWord(zone, offset + 0x14) +
            ReadWord(zone, offset + 0x18);
        return count > 0 && count * 0x100 <= (ulong)(zone.Length - offset - FxHeaderSize);
    }

    private static bool TryGetFxElementEnd(byte[] zone, FxAnchor anchor, int limit, out int end)
    {
        ulong count = (ulong)ReadWord(zone, anchor.Offset + 0x10) + ReadWord(zone, anchor.Offset + 0x14) +
            ReadWord(zone, anchor.Offset + 0x18);
        ulong endOffset = (ulong)anchor.NameEnd + count * 0x100;
        end = 0;
        if (count == 0 || endOffset > (ulong)limit)
            return false;
        end = (int)endOffset;
        return true;
    }

    private static HashSet<uint> ReadFxElementNamePointers(byte[] zone, FxAnchor anchor)
    {
        var pointers = new HashSet<uint>();
        if (!TryGetFxElementEnd(zone, anchor, zone.Length, out int end))
            return pointers;

        for (int element = anchor.NameEnd; element < end; element += 0x100)
            for (int field = 0xDC; field <= 0xE4; field += sizeof(uint))
            {
                uint pointer = ReadWord(zone, element + field);
                if ((pointer - 1) >> 29 == 4)
                    pointers.Add(pointer);
            }
        return pointers;
    }

    private static int? FindModelAnchor(byte[] zone, CoD5AssetTypePS3[] types, FxAnchor before,
        FxAnchor after, int next)
    {
        int modelCount = 0;
        int target = 0;
        for (int record = before.Record + 1; record < after.Record; record++)
        {
            if (types[record] != CoD5AssetTypePS3.xmodel)
                continue;
            if (record == next)
                target = modelCount;
            modelCount++;
        }

        var models = new List<int>();
        for (int offset = before.NameEnd; offset < after.Offset; offset++)
        {
            if (!IsModelDefinition(zone, offset))
                continue;
            models.Add(offset);
            if (models.Count > modelCount)
                return null;
        }
        return models.Count == modelCount ? models[target] : null;
    }

    private static bool MatchesFollowingAsset(byte[] zone, CoD5AssetTypePS3[] types, int next, int offset) =>
        next == types.Length
            ? offset == zone.Length
            : types[next] switch
            {
                CoD5AssetTypePS3.xmodel => IsModelDefinition(zone, offset),
                CoD5AssetTypePS3.weapon => offset < zone.Length - WeaponHeaderSize &&
                    ReadWord(zone, offset) == Inline && ReadWord(zone, offset + 4) == Inline &&
                    IsPackedOrInline(zone, ReadWord(zone, offset + 8)) &&
                    ReadNameEnd(zone, offset + WeaponHeaderSize) > 0,
                CoD5AssetTypePS3.rawfile => RawFileScanner.TryParseAt(zone, offset, GameVersion.WaW, isPC: false) != null,
                _ => false
            };

    private static bool IsModelDefinition(byte[] zone, int offset)
    {
        if (offset >= zone.Length - ModelHeaderSize || zone[offset] != 0xFF || ReadWord(zone, offset) != Inline ||
            zone[offset + 5] == 0 || zone[offset + 5] > zone[offset + 4] || zone[offset + 6] == 0 ||
            zone[offset + 7] != 0 || ReadWord(zone, offset + 8) == 0 || ReadWord(zone, offset + 32) == 0)
            return false;
        for (int field = 8; field <= 36; field += sizeof(uint))
            if (!IsPackedOrInline(zone, ReadWord(zone, offset + field)))
                return false;
        return ReadNameEnd(zone, offset + ModelHeaderSize) > 0;
    }

    private static bool IsPackedOrInline(byte[] zone, uint pointer)
    {
        if (pointer == 0 || pointer >= Inline - 1)
            return true;
        uint address = pointer - 1;
        return (address & 0x1FFFFFFF) < ReadWord(zone, 8 + (int)(address >> 29) * sizeof(uint));
    }

    private static int ReadNameEnd(byte[] zone, int start)
    {
        if ((uint)start >= (uint)zone.Length)
            return -1;
        int limit = start + Math.Min(256, zone.Length - start);
        for (int offset = start; offset < limit; offset++)
        {
            byte value = zone[offset];
            if (value == 0)
                return offset > start ? offset + 1 : -1;
            if (value is < 0x21 or > 0x7E)
                break;
        }
        return -1;
    }

    private static uint ReadWord(ReadOnlySpan<byte> zone, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(zone[offset..]);

    private readonly record struct FxAnchor(int Record, int Offset, int NameEnd, bool IsReference);
}
