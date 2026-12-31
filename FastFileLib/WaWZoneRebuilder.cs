using System.Text;
using FastFileLib.GameDefinitions;
using static FastFileLib.FastFileConstants;

namespace FastFileLib;

/// <summary>One structural edit to a verified mixed WaW zone. Offsets refer to the input zone.</summary>
public class WaWZoneRebuilder
{
    private readonly Platform _platform;
    private readonly int _headerSize;
    private bool Pc => _platform == Platform.PC;
    private bool Ps3 => _platform == Platform.PS3;
    private bool Xbox => _platform == Platform.Xbox360;
    private bool Wii => _platform == Platform.Wii;
    private const int RecordSize = ZoneAssetPool.RecordSize;
    private readonly byte[] _zone;
    private readonly WaWStringReferences _source;
    private readonly int _pool;
    private readonly int _footer;
    private IReadOnlyList<WaWAssetRange> Assets => _source.AssetRanges;

    public WaWZoneRebuilder(byte[] zone, Platform platform)
    {
        _platform = platform;
        _headerSize = GetZoneHeaderSize(GameVersion.WaW, Xbox, Pc, Wii);
        if (!ZoneAssetPool.TryLocate(zone, GameVersion.WaW, Xbox, Pc, Wii, out _, out _pool))
            throw new InvalidDataException("Could not locate the asset pool.");
        _zone = zone;
        _source = WaWStringReferences.InspectForResize(zone, platform);
        if (_source.HasLegacyRawAllocation)
        {
            _zone = (byte[])zone.Clone();
            WriteUInt32BigEndian(_zone, BlockSizeLargeOffset, (uint)_source.VerifiedEndBlockOffset);
        }
        _footer = Assets.Count;
        if (Assets.Count > 0 && IsFooter(_zone, Assets[^1])) _footer--;
    }

    private bool IsFooter(byte[] zone, WaWAssetRange asset) =>
        asset.TypeId == TypeId(CoD5AssetTypePS3.rawfile) && asset.EndOffset - asset.StartOffset >= 12 &&
        Read(zone, asset.StartOffset + 4) == 0 && asset.Name is { Length: > 0 } name &&
        name[0] != ',' && !Path.HasExtension(name);

    // The shared API uses logical WaW types. Only native IDs go into the pool.
    private uint TypeId(CoD5AssetTypePS3 type) => Ps3 ? (uint)type : type switch
    {
        CoD5AssetTypePS3.xanim when Xbox => (uint)CoD5AssetTypeXbox360.xanim,
        CoD5AssetTypePS3.rawfile => GetRawFileAssetType(GameVersion.WaW, Xbox, Pc, Wii),
        CoD5AssetTypePS3.localize => GetLocalizeAssetType(GameVersion.WaW, Xbox, Pc, Wii),
        CoD5AssetTypePS3.stringtable => Xbox ? (uint)CoD5AssetTypeXbox360.stringtable : (uint)CoD5AssetTypePC.stringtable,
        _ => throw new InvalidDataException($"Structural changes to {type} are unsupported on {_platform}.")
    };

    public static bool SupportsNativeBody(string type, string? name) =>
        type is "localize" or "stringtable" ||
        type == "rawfile" && name?.EndsWith(".bik", StringComparison.OrdinalIgnoreCase) != true;

    private CoD5AssetTypePS3 TypeOf(WaWAssetRange asset)
    {
        if (Ps3) return (CoD5AssetTypePS3)asset.TypeId;
        if (asset.TypeId == TypeId(CoD5AssetTypePS3.localize)) return CoD5AssetTypePS3.localize;
        if (asset.TypeId == TypeId(CoD5AssetTypePS3.stringtable)) return CoD5AssetTypePS3.stringtable;
        if (asset.TypeId == TypeId(CoD5AssetTypePS3.rawfile) &&
            SupportsNativeBody("rawfile", asset.Name))
            return CoD5AssetTypePS3.rawfile;
        throw new InvalidDataException($"This {_platform} asset cannot be rebuilt independently.");
    }

    public byte[] AddRawFile(string name, byte[] content) =>
        Add(CoD5AssetTypePS3.rawfile, SerializeRawFile(name, content, Pc));

    /// <summary>Build a standalone WaW record with an inline name for import into another zone.</summary>
    public static byte[] SerializeRawFile(string name, byte[] content, bool pc)
    {
        if (content.Length > RawFileScanner.MaxRawFileSize)
            throw new InvalidDataException("The raw file exceeds the size limit.");
        var header = new byte[12];
        WriteUInt32BigEndian(header, 0, uint.MaxValue);
        WriteUInt32(header, 4, (uint)content.Length, pc);
        WriteUInt32BigEndian(header, 8, uint.MaxValue);
        return [.. header, .. Text(name), .. content, 0];
    }

    public static PortableDataAsset ExportData(byte[] zone, Platform platform, ZoneAssetCatalog catalog, int offset)
    {
        var row = catalog.Entries.FirstOrDefault(r => r.Body?.StartOffset == offset && r.Verified &&
            !r.IsReference && r.TypeName is "localize" or "stringtable")
            ?? throw new InvalidDataException("Select a verified localized string or string table.");
        var patch = WaWPatch.Read(zone, catalog, platform == Platform.PC, platform == Platform.Wii,
            platform == Platform.Xbox360, onlyPool: row.PoolOffset);
        if (patch.Localized is [var entry]) return new(entry.Reference, entry.Value);
        if (patch.Tables is [{ ColumnCount: > 0, RowCount: > 0 } table])
            return new(table.Name, Rows: table.Cells.Select(c => c.Value).Chunk(table.ColumnCount).ToArray());
        throw new InvalidDataException("The asset has unresolved text or exceeds the portable table limits.");
    }

    public byte[] ImportData(PortableDataAsset asset, int? replaceOffset = null)
    {
        asset.Validate();
        var kind = asset.Rows == null ? CoD5AssetTypePS3.localize : CoD5AssetTypePS3.stringtable;
        if (replaceOffset is int offset)
        {
            var old = Assets[Find(offset)];
            if (TypeOf(old) != kind || old.Name != asset.Name)
                throw new InvalidDataException("The replacement must keep the selected type and name.");
        }
        if (asset.Value is { } value)
            return replaceOffset.HasValue ? SetLocalizedValue(replaceOffset.Value, value) : AddLocalized(asset.Name, value);

        var rows = asset.Rows!;
        int columns = rows[0].Length;
        if (columns > WaWStringTableReader.MaxColumns || (long)rows.Length * columns > WaWStringTableReader.MaxCells)
            throw new InvalidDataException("The table exceeds the WaW row or column limits.");
        var cells = new List<WaWStringTableCell>(rows.Length * columns);
        int total = 0;
        foreach (var row in rows)
        foreach (var text in row)
        {
            if (text != null)
            {
                if (text.Length >= WaWStringTableReader.MaxStringBytes || text.Any(c => c == 0 || c > 255) ||
                    (total += text.Length + 1) > WaWStringTableReader.MaxTextBytes)
                    throw new InvalidDataException("WaW table cells must be Latin-1 without NULs and within the table size limits.");
            }
            cells.Add(new(text == null ? 0u : uint.MaxValue, null, text));
        }
        using var stream = new MemoryStream();
        ZoneBuilder.WriteStringTable(stream, new(asset.Name, rows.Length, columns, 0, 0, 0, 0, cells), Pc);
        byte[] body = stream.ToArray();
        return replaceOffset.HasValue ? Replace(replaceOffset.Value, body) : Add(kind, body);
    }

    public byte[] AddLocalized(string key, string value) =>
        Add(CoD5AssetTypePS3.localize, [.. InlinePair(), .. Text(value), .. Text(key)]);

    private static byte[] InlinePair() => [255, 255, 255, 255, 255, 255, 255, 255];

    public byte[] Add(CoD5AssetTypePS3 type, byte[] body)
    {
        if (Xbox && type == CoD5AssetTypePS3.xanim)
            throw new InvalidDataException("Use the console patch importer to remap animation script strings.");
        return ChangeBody(_footer, type, body, 1);
    }

    internal byte[] ImportAnimation(int? index, byte[] body)
    {
        if ((!Ps3 && !Xbox) || Read(_zone, 8) < 0x5C ||
            (index.HasValue && Assets[index.Value].TypeId != TypeId(CoD5AssetTypePS3.xanim)))
            throw new InvalidDataException("Invalid target for a console animation.");
        return ChangeBody(index ?? _footer, CoD5AssetTypePS3.xanim, body, index.HasValue ? 0 : 1);
    }

    internal byte[] RemoveAtIndex(int index) => Remove(Assets[index].StartOffset);

    internal byte[] ReplaceAtIndex(int index, byte[] body) => Replace(Assets[index].StartOffset, body);

    public byte[] Replace(int headerOffset, byte[] body)
    {
        int index = Find(headerOffset);
        return ChangeBody(index, TypeOf(Assets[index]), body, 0);
    }

    public byte[] Remove(int headerOffset)
    {
        int index = Find(headerOffset);
        return ChangeBody(index, TypeOf(Assets[index]), [], -1);
    }

    public byte[] Rename(int headerOffset, string name)
    {
        int index = Find(headerOffset);
        var asset = Assets[index];
        TypeOf(asset);
        if (asset.Name == null || asset.Name.StartsWith(',') != name.StartsWith(','))
            throw new InvalidDataException("A rename must preserve the distinction between a definition and a reference.");
        CheckName(asset.TypeId, name, index);
        if (asset.InlineNameOffset is not int offset)
            throw new InvalidDataException("This asset has no independent inline name.");
        var slot = _source.InlineStringAt(offset);
        return ChangeText(index, slot, name, name);
    }

    public byte[] SetLocalizedValue(int headerOffset, string value)
    {
        int index = Find(headerOffset);
        var asset = Assets[index];
        if (asset.TypeId != TypeId(CoD5AssetTypePS3.localize) || Read(_zone, headerOffset) != uint.MaxValue)
            throw new InvalidDataException("Select an inline localized value.");
        var slot = _source.InlineStringAt(headerOffset + 8);
        return ChangeText(index, slot, value, asset.Name);
    }

    private byte[] ChangeText(int index, (int Address, int Offset, int Length) slot, string value, string? name)
    {
        var bytes = Text(value);
        return Build(index, Assets[index].TypeId, name, 0, slot.Offset, slot.Length + 1, bytes,
            slot.Address, slot.Address + slot.Length + 1, _ => bytes.Length, null);
    }

    private int Find(int offset)
    {
        for (int i = 0; i < Assets.Count; i++)
        {
            if (Assets[i].StartOffset != offset) continue;
            if (i == _footer) throw new InvalidDataException("The final zone marker must stay in place.");
            return i;
        }
        throw new InvalidDataException($"No verified asset starts at 0x{offset:X}.");
    }

    private void CheckName(uint type, string? name, int except)
    {
        if (string.IsNullOrWhiteSpace(name?.TrimStart(',')) || name.Any(char.IsControl))
            throw new InvalidDataException("Enter a nonempty asset name without control characters.");
        if (!Ps3 && type == TypeId(CoD5AssetTypePS3.rawfile) && (!RawFileScanner.IsSerializedName(name) ||
            name.StartsWith(',') || !SupportsNativeBody("rawfile", name)))
            throw new InvalidDataException("Use a local raw file path of up to 256 printable ASCII characters. Bink files are locked.");
        if (Assets.Any(a => a.TypeId == type && a.PoolOffset != _pool + except * RecordSize &&
            string.Equals(a.Name?.TrimStart(',').Replace('\\', '/'), name.TrimStart(',').Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"An asset of this type already uses '{name}'.");
    }

    private static byte[] Text(string text)
    {
        if (text.Length >= 16384 || text.Any(c => c == 0 || c > 255))
            throw new InvalidDataException("Use Latin-1 text shorter than 16,384 bytes without embedded NULs.");
        return [.. Encoding.Latin1.GetBytes(text), 0];
    }

    private byte[] ChangeBody(int index, CoD5AssetTypePS3 type, byte[] bytes, int countDelta)
    {
        uint typeId = TypeId(type);
        WaWAssetRange? old = countDelta > 0 ? null : Assets[index];
        int start = index < Assets.Count ? Assets[index].StartOffset : _source.VerifiedEndOffset;
        int block = index < Assets.Count ? Assets[index].BlockStartOffset : _source.VerifiedEndBlockOffset;
        string? name = null;
        Func<int, int> measure = _ => 0;
        if (countDelta >= 0)
        {
            // A standalone body must be fully readable without borrowing pointer slots
            // or streamed bytes from a different zone.
            var layout = new WaWBlock4Relocation { LittleEndian = Pc };
            var body = ReadStandalone(type, bytes, layout);
            name = body.Name;
            CheckName(typeId, name, countDelta == 0 ? index : -1);
            measure = cursor => layout.MeasureAt(cursor, body);
        }
        return Build(index, typeId, name, countDelta, start, (old?.EndOffset ?? start) - start,
            bytes, block, old?.BlockEndOffset ?? block, measure, old);
    }

    private int NativeBodySize(CoD5AssetTypePS3 type, byte[] bytes)
    {
        int temporary = type switch
        {
            CoD5AssetTypePS3.rawfile => 12,
            CoD5AssetTypePS3.localize => 8,
            _ => 0
        };
        if (Read(_zone, 8) < temporary)
            throw new InvalidDataException($"Insufficient temporary space for a {type} header.");

        // RawFile and Localize headers are temporary. A StringTable and its
        // aligned cell array are both persistent allocations in block 4.
        return type switch
        {
            CoD5AssetTypePS3.rawfile when bytes.Length >= 14 && Read(bytes, 0) == uint.MaxValue &&
                Read(bytes, 8) == uint.MaxValue && Read(bytes, 4) <= RawFileScanner.MaxRawFileSize => bytes.Length - 12,
            CoD5AssetTypePS3.localize when bytes.Length >= 10 && ZoneAssetPool.IsEndMarker(bytes, 0) => bytes.Length - 8,
            CoD5AssetTypePS3.stringtable when WaWStringTableReader.TryRead(bytes, 0, Pc, out var table) &&
                table.EndOffset == bytes.Length && !table.Cells.Any(cell => cell.IsUnresolved) =>
                checked(bytes.Length + (-table.CellArrayOffset & 3)),
            _ => throw new InvalidDataException($"Supply a self-contained {_platform} {type} body.")
        };
    }

    private WaWAssetRange ReadStandalone(CoD5AssetTypePS3 type, byte[] bytes, WaWBlock4Relocation layout)
    {
        var probe = new byte[checked(_headerSize + RecordSize + bytes.Length)];
        WriteUInt32(probe, 0, (uint)(16 + RecordSize + bytes.Length), Pc);
        WriteUInt32(probe, 8, Ps3 ? 0x10B0u : Read(_zone, 8), Pc);
        bool measureBody = Ps3 || (Xbox && type == CoD5AssetTypePS3.xanim);
        WriteUInt32(probe, BlockSizeLargeOffset, measureBody ? 0x20000000u : (uint)(RecordSize + NativeBodySize(type, bytes)), Pc);
        WriteUInt32(probe, _headerSize - 8, 1, Pc);
        WriteUInt32(probe, _headerSize - 4, uint.MaxValue, Pc);
        WriteUInt32(probe, _headerSize, TypeId(type), Pc);
        WriteUInt32(probe, _headerSize + 4, uint.MaxValue, Pc);
        bytes.CopyTo(probe, _headerSize + RecordSize);
        if (measureBody)
        {
            var measured = WaWStringReferences.Create(probe, Xbox, [], collectAssetRanges: true);
            if (measured.VerifiedAssetCount != 1 || measured.VerifiedEndOffset != probe.Length)
                throw new InvalidDataException($"Expected exactly one complete {_platform} {type} body.");
            WriteUInt32BigEndian(probe, BlockSizeLargeOffset, (uint)measured.VerifiedEndBlockOffset);
        }
        var walk = WaWStringReferences.InspectForResize(probe, _platform, layout);
        if (walk.VerifiedEndOffset != probe.Length || layout.HasReferences || layout.HasOtherStreams(0))
            throw new InvalidDataException($"Expected exactly one self-contained {_platform} {type} body.");
        return walk.AssetRanges.Single();
    }

    private byte[] Build(int index, uint type, string? name, int countDelta, int start, int length, byte[] bytes,
        int blockStart, int blockEnd, Func<int, int> measure, WaWAssetRange? removed)
    {
        int count = Assets.Count + countDelta;
        if (count is < 1 or > 100000)
            throw new InvalidDataException("The rebuilt asset pool must contain between 1 and 100,000 records.");
        int slot = _pool + index * RecordSize;
        int blockSlot = (int)WaWZoneStreams.Align(_pool - _headerSize, 4) + index * RecordSize;
        var layout = new WaWBlock4Relocation { LittleEndian = Pc };
        WaWStringReferences.InspectForResize(_zone, _platform, layout);
        layout.ChangeTable(blockSlot, countDelta);
        var adjusted = layout.Splice(_zone, _source, index, blockStart, blockEnd, measure, removed);
        int delta = checked(bytes.Length - length + countDelta * RecordSize);
        byte[] result = new byte[checked(_zone.Length + delta)];
        int from = 0, to = 0;
        CopyThrough(slot);
        if (countDelta > 0)
        {
            var order = AssetRecordOrder.TypeFirst;
            if (Assets.Count > 0 && !ZoneAssetPool.TryReadRecord(_zone, _pool, Pc, out _, out order))
                throw new InvalidDataException("Cannot determine the order of the asset pool fields.");
            WriteUInt32(result, to, order == AssetRecordOrder.TypeFirst ? type : uint.MaxValue, Pc);
            WriteUInt32(result, to + 4, order == AssetRecordOrder.TypeFirst ? uint.MaxValue : type, Pc);
            to += RecordSize;
        }
        if (countDelta < 0) from += RecordSize;
        CopyThrough(start);
        from += length;
        bytes.CopyTo(result, to);
        to += bytes.Length;
        CopyThrough(adjusted.Length);
        // Legacy raw-only builds can omit the asset-list header from XFile.size.
        // Derive the actual extent from the verified walk, excluding file padding.
        long payload = Ps3 ? (long)_source.VerifiedEndOffset + delta + Read(_zone, 0x10) + Read(_zone, 0x14) - 0x24
            : (long)Read(_zone, 0) + delta;
        WriteUInt32(result, 0, checked((uint)payload), Pc);
        WriteUInt32(result, BlockSizeLargeOffset, (uint)layout.RequiredSize, Pc);
        WriteUInt32(result, _headerSize - 8, (uint)count, Pc);
        WriteUInt32(result, _headerSize - 4, uint.MaxValue, Pc);

        var after = WaWStringReferences.InspectForResize(result, _platform);
        layout.VerifyLayout(_source, after, countDelta);
        if (!Ps3 && IsFooter(result, after.AssetRanges[^1]) != (_footer < Assets.Count))
            throw new InvalidDataException("The change would create or remove a zone footer.");
        if (after.VerifiedEndOffset != _source.VerifiedEndOffset + delta ||
            !_zone.AsSpan(_source.VerifiedEndOffset).SequenceEqual(result.AsSpan(after.VerifiedEndOffset)))
            throw new InvalidDataException("The rebuilt zone would change streamed or trailing data.");
        for (int i = 0; i < count; i++)
        {
            var current = after.AssetRanges[i];
            if (i == index && countDelta >= 0)
            {
                if (current.TypeId != type || current.Name != name ||
                    !result.AsSpan(start + countDelta * RecordSize, bytes.Length).SequenceEqual(bytes))
                    throw new InvalidDataException("The requested asset did not reopen correctly.");
                continue;
            }
            var old = Assets[i < index ? i : i - countDelta];
            if (old.TypeId != current.TypeId || old.Name != current.Name ||
                !adjusted.AsSpan(old.StartOffset, old.EndOffset - old.StartOffset)
                    .SequenceEqual(result.AsSpan(current.StartOffset, current.EndOffset - current.StartOffset)))
                throw new InvalidDataException($"Unexpected change to asset #{i + 1} ({old.Name}).");
        }
        return result;

        void CopyThrough(int end)
        {
            adjusted.AsSpan(from, end - from).CopyTo(result.AsSpan(to));
            to += end - from;
            from = end;
        }
    }

    private uint Read(byte[] data, int offset) => ReadUInt32(data, offset, Pc);
}
