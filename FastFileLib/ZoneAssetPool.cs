namespace FastFileLib;

/// <summary>The order of the two halves of an 8-byte asset-pool record.</summary>
public enum AssetRecordOrder
{
    /// <summary>[type word][0xFFFFFFFF] — "Format A".</summary>
    TypeFirst,
    /// <summary>[0xFFFFFFFF][type word] — "Format B".</summary>
    PointerFirst,
}

/// <summary>
/// Shared knowledge of the zone asset-pool's 8-byte record layout. Used by the editor's
/// pool mapper, the converter's type-id remapper and the CLI's report.
///
/// A record is a 4-byte asset type word plus a 4-byte pointer placeholder (0xFFFFFFFF), in
/// either order. The type word holds a small asset-type id with its high 3 bytes zero; it is
/// read in the platform's byte order (PC = little-endian, console/Wii = big-endian). Callers
/// validate the id themselves (against per-game enums, a range, etc.).
/// </summary>
public static class ZoneAssetPool
{
    /// <summary>Size of one asset-pool record, in bytes.</summary>
    public const int RecordSize = 8;

    /// <summary>Finds the table after the script strings. The WaW PS3 layout must be inline.</summary>
    public static bool TryLocate(byte[] zone, GameVersion game, bool xbox, bool pc, bool wii,
        out int stringsStart, out int table) =>
        TryLocate(zone, game, xbox, pc, wii, false, out stringsStart, out table, out _);

    public static bool TryReadScriptStrings(byte[] zone, GameVersion game, bool xbox, bool pc, bool wii,
        out int stringsStart, out int table, out WaWScriptString[] slots) =>
        TryLocate(zone, game, xbox, pc, wii, true, out stringsStart, out table, out slots);

    private static bool TryLocate(byte[] zone, GameVersion game, bool xbox, bool pc, bool wii, bool collect,
        out int stringsStart, out int table, out WaWScriptString[] slots)
    {
        slots = [];
        int header = FastFileConstants.GetZoneHeaderSize(game, xbox, pc, wii);
        stringsStart = table = header;
        if (game is GameVersion.Ghosts or GameVersion.Unknown || zone.Length < header) return false;
        int scriptOffset = FastFileConstants.GetScriptStringCountOffset(game, xbox, pc, wii);
        uint scripts = FastFileConstants.ReadUInt32(zone, scriptOffset, pc);
        if (game == GameVersion.WaW && !pc && !wii && (!xbox || scripts > 0))
            return collect
                ? WaWZoneAssetList.TryReadScriptStrings(zone, xbox, out stringsStart, out table, out slots)
                : WaWZoneAssetList.TryLocate(zone, xbox, out stringsStart, out table);

        // The initial null string slot followed by an inline string looks exactly
        // like a type-0 pool record. Consume the pointer array before reading any types.
        uint count = FastFileConstants.ReadUInt32(zone, scriptOffset + 8, pc);
        if ((scripts != 0 && FastFileConstants.ReadUInt32(zone, scriptOffset + 4, pc) != uint.MaxValue) ||
            (count != 0 && FastFileConstants.ReadUInt32(zone, scriptOffset + 12, pc) != uint.MaxValue))
            return false;
        if (scripts > (zone.Length - header) / sizeof(uint) || count > (zone.Length - header) / RecordSize)
            return false;
        int cursor = header + (int)scripts * sizeof(uint);
        int limit = zone.Length - (int)count * RecordSize;
        stringsStart = cursor;
        if (cursor > limit) return false;
        var strings = collect ? new WaWScriptString[scripts] : [];
        for (int i = 0; i < scripts; i++)
        {
            uint pointer = FastFileConstants.ReadUInt32(zone, header + i * sizeof(uint), pc);
            if (pointer == 0) continue;
            if (pointer != uint.MaxValue || cursor >= limit) return false;
            int terminator = Array.IndexOf(zone, (byte)0, cursor, limit - cursor);
            if (terminator < 0) return false;
            if (collect) strings[i] = new WaWScriptString(cursor, terminator - cursor);
            cursor = terminator + 1;
        }
        table = cursor;
        for (int i = 0; i < count; i++)
            if (!TryReadSlot(zone, table + i * RecordSize, game, xbox, pc, out _, out _))
                return false;
        slots = strings;
        return true;
    }

    /// <summary>Reads a slot at a known position in a declared asset table.</summary>
    public static bool TryReadSlot(byte[] data, int offset, GameVersion game, bool xbox, bool pc,
        out uint typeId, out AssetRecordOrder order)
    {
        if (game == GameVersion.Ghosts && GhostsZoneLayout.IsPoolEntry(data, offset))
        {
            typeId = data[offset + 7];
            order = AssetRecordOrder.PointerFirst;
            return true;
        }
        if (TryReadRecord(data, offset, pc, out typeId, out order)) return true;
        if (game != GameVersion.MW2 || offset < 0 || offset > data.Length - RecordSize) return false;

        // MW2 code_post_gfx zones contain a non-inline snddriverglobals slot.
        // Preserve its identity without treating the pointer as a serialized body.
        uint type = FastFileConstants.ReadUInt32(data, offset, pc);
        uint globals = pc ? (uint)GameDefinitions.MW2AssetTypePC.snddriverglobals :
            xbox ? (uint)GameDefinitions.MW2AssetTypeXbox360.snddriverglobals :
            (uint)GameDefinitions.MW2AssetTypePS3.snddriverglobals;
        if (type != globals || FastFileConstants.ReadUInt32(data, offset + 4, pc) == 0) return false;
        typeId = type;
        order = AssetRecordOrder.TypeFirst;
        return true;
    }

    /// <summary>True if an 8-byte all-0xFF end-of-pool marker sits at <paramref name="offset"/>.</summary>
    public static bool IsEndMarker(byte[] data, int offset)
    {
        if (data == null || offset < 0 || offset > data.Length - RecordSize) return false;
        for (int k = 0; k < RecordSize; k++)
            if (data[offset + k] != 0xFF) return false;
        return true;
    }

    /// <summary>
    /// If an 8-byte asset record sits at <paramref name="offset"/>, outputs its type id (the
    /// low byte of the type word) and which order the type/pointer halves appear in, and
    /// returns true. The pointer half must be exactly 0xFFFFFFFF and the type word's high 3
    /// bytes must be zero (read in the given byte order). The all-FF end marker is NOT a record.
    /// Validation of the id itself is left to the caller.
    /// </summary>
    public static bool TryReadRecord(byte[] data, int offset, bool littleEndian,
        out uint typeId, out AssetRecordOrder order)
    {
        typeId = 0;
        order = AssetRecordOrder.TypeFirst;
        if (data == null || offset < 0 || offset > data.Length - RecordSize) return false;

        bool PtrAt(int o) =>
            data[o] == 0xFF && data[o + 1] == 0xFF && data[o + 2] == 0xFF && data[o + 3] == 0xFF;

        bool leftIsPtr = PtrAt(offset);
        bool rightIsPtr = PtrAt(offset + 4);

        // PointerFirst: [FFFFFFFF][type]. Require the right half NOT also be all-FF so the
        // all-FF end marker doesn't masquerade as a record.
        if (leftIsPtr && !rightIsPtr)
        {
            uint t = FastFileConstants.ReadUInt32(data, offset + 4, littleEndian);
            if (t <= 0xFF) { typeId = t; order = AssetRecordOrder.PointerFirst; return true; }
            return false;
        }

        // TypeFirst: [type][FFFFFFFF].
        if (rightIsPtr && !leftIsPtr)
        {
            uint t = FastFileConstants.ReadUInt32(data, offset, littleEndian);
            if (t <= 0xFF) { typeId = t; order = AssetRecordOrder.TypeFirst; return true; }
            return false;
        }

        return false;
    }

    /// <summary>
    /// Returns the byte offset of the type word within a record, by inspecting which half of
    /// the record at <paramref name="poolStart"/> holds the 0xFFFFFFFF pointer placeholder:
    /// 0 for [type][ptr] (TypeFirst), 4 for [ptr][type] (PointerFirst). Used by callers that
    /// walk a fixed-size pool and want to read every slot's type word at a constant offset.
    /// </summary>
    public static int DetectTypeFieldOffset(byte[] data, int poolStart)
    {
        bool PtrAt(int o) =>
            o + 4 <= data.Length &&
            data[o] == 0xFF && data[o + 1] == 0xFF && data[o + 2] == 0xFF && data[o + 3] == 0xFF;

        bool leftIsPtr = PtrAt(poolStart);
        bool rightIsPtr = PtrAt(poolStart + 4);
        return (leftIsPtr && !rightIsPtr) ? 4 : 0;
    }
}
