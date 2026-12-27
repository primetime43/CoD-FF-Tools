using System.Buffers.Binary;
using System.Text;
using FastFileLib.GameDefinitions;
using static FastFileLib.FastFileConstants;

namespace FastFileLib;

/// <summary>One structural edit to a verified mixed PS3 zone. Offsets refer to the input zone.</summary>
public sealed class WaWPs3ZoneRebuilder
{
    private const int HeaderSize = 0x34;
    private const int RecordSize = ZoneAssetPool.RecordSize;
    private readonly byte[] _zone;
    private readonly WaWStringReferences _source;
    private readonly int _pool;
    private readonly int _footer;
    private IReadOnlyList<WaWAssetRange> Assets => _source.AssetRanges;

    public WaWPs3ZoneRebuilder(byte[] zone)
    {
        _zone = zone;
        _source = WaWPs3Validator.InspectForResize(zone);
        if (_source.HasLegacyRawAllocation)
        {
            _zone = (byte[])zone.Clone();
            WriteUInt32BigEndian(_zone, BlockSizeLargeOffset, (uint)_source.VerifiedEndBlockOffset);
        }
        if (!WaWZoneAssetList.TryLocate(_zone, false, out _, out _pool))
            throw new InvalidDataException("Could not locate the asset pool.");
        _footer = Assets.Count;
        if (Assets.Count > 0 && Assets[^1].TypeId == (uint)CoD5AssetTypePS3.rawfile &&
            RawFileScanner.TryReadWaWRawFile(_zone, Assets[^1].StartOffset, out _, out _, out int length) &&
            length == 0 && Assets[^1].Name is { Length: > 0 } name && name[0] != ',' && !Path.HasExtension(name))
            _footer--;
    }

    public byte[] AddRawFile(string name, byte[] content)
    {
        if (content.Length > RawFileScanner.MaxRawFileSize)
            throw new InvalidDataException("The raw file exceeds the size limit.");
        var header = new byte[12];
        WriteUInt32BigEndian(header, 0, uint.MaxValue);
        WriteUInt32BigEndian(header, 4, (uint)content.Length);
        WriteUInt32BigEndian(header, 8, uint.MaxValue);
        return Add(CoD5AssetTypePS3.rawfile, [.. header, .. Text(name), .. content, 0]);
    }

    public byte[] AddLocalized(string key, string value) =>
        Add(CoD5AssetTypePS3.localize, [.. InlinePair(), .. Text(value), .. Text(key)]);

    private static byte[] InlinePair() => [255, 255, 255, 255, 255, 255, 255, 255];

    public byte[] Add(CoD5AssetTypePS3 type, byte[] body) => ChangeBody(_footer, type, body, 1);

    public byte[] Replace(int headerOffset, byte[] body)
    {
        int index = Find(headerOffset);
        return ChangeBody(index, (CoD5AssetTypePS3)Assets[index].TypeId, body, 0);
    }

    public byte[] Remove(int headerOffset)
    {
        int index = Find(headerOffset);
        return ChangeBody(index, (CoD5AssetTypePS3)Assets[index].TypeId, [], -1);
    }

    public byte[] Rename(int headerOffset, string name)
    {
        int index = Find(headerOffset);
        var asset = Assets[index];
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
        if (asset.TypeId != (uint)CoD5AssetTypePS3.localize || Read(_zone, headerOffset) != uint.MaxValue)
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
        WaWAssetRange? old = countDelta > 0 ? null : Assets[index];
        int start = index < Assets.Count ? Assets[index].StartOffset : _source.VerifiedEndOffset;
        int block = index < Assets.Count ? Assets[index].BlockStartOffset : _source.VerifiedEndBlockOffset;
        string? name = null;
        Func<int, int> measure = _ => 0;
        if (countDelta >= 0)
        {
            // A standalone body must be fully readable without borrowing pointer slots
            // or streamed bytes from a different zone.
            var layout = new WaWBlock4Relocation();
            var body = ReadStandalone(type, bytes, layout);
            name = body.Name;
            CheckName((uint)type, name, countDelta == 0 ? index : -1);
            measure = cursor => layout.MeasureAt(cursor, body);
        }
        return Build(index, (uint)type, name, countDelta, start, (old?.EndOffset ?? start) - start,
            bytes, block, old?.BlockEndOffset ?? block, measure, old);
    }

    private static WaWAssetRange ReadStandalone(CoD5AssetTypePS3 type, byte[] bytes, WaWBlock4Relocation layout)
    {
        var probe = new byte[checked(HeaderSize + RecordSize + bytes.Length)];
        WriteUInt32BigEndian(probe, 0, (uint)probe.Length - 0x24);
        WriteUInt32BigEndian(probe, 8, 0x10B0);
        WriteUInt32BigEndian(probe, BlockSizeLargeOffset, 0x20000000);
        WriteUInt32BigEndian(probe, 0x2C, 1);
        WriteUInt32BigEndian(probe, 0x30, uint.MaxValue);
        WriteUInt32BigEndian(probe, HeaderSize, (uint)type);
        WriteUInt32BigEndian(probe, HeaderSize + 4, uint.MaxValue);
        bytes.CopyTo(probe, HeaderSize + RecordSize);
        var measured = WaWStringReferences.Create(probe, false, [], collectAssetRanges: true);
        if (measured.VerifiedAssetCount != 1 || measured.VerifiedEndOffset != probe.Length)
            throw new InvalidDataException($"Expected exactly one complete PS3 {type} body.");
        WriteUInt32BigEndian(probe, BlockSizeLargeOffset, (uint)measured.VerifiedEndBlockOffset);
        var asset = WaWPs3Validator.InspectForResize(probe, layout).AssetRanges[0];
        if (layout.HasReferences || layout.HasOtherStreams(0))
            throw new InvalidDataException("The new asset needs shared pointers or additional data streams. Supply a self-contained body.");
        return asset;
    }

    private byte[] Build(int index, uint type, string? name, int countDelta, int start, int length, byte[] bytes,
        int blockStart, int blockEnd, Func<int, int> measure, WaWAssetRange? removed)
    {
        int count = Assets.Count + countDelta;
        if (count is < 1 or > 100000)
            throw new InvalidDataException("The rebuilt asset pool must contain between 1 and 100,000 records.");
        int slot = _pool + index * RecordSize;
        int blockSlot = (int)WaWZoneStreams.Align(_pool - HeaderSize, 4) + index * RecordSize;
        var layout = new WaWBlock4Relocation();
        WaWPs3Validator.InspectForResize(_zone, layout);
        layout.ChangeTable(blockSlot, countDelta);
        var adjusted = layout.Splice(_zone, _source, index, blockStart, blockEnd, measure, removed);
        int delta = checked(bytes.Length - length + countDelta * RecordSize);
        byte[] result = new byte[checked(_zone.Length + delta)];
        int from = 0, to = 0;
        CopyThrough(slot);
        if (countDelta > 0)
        {
            WriteUInt32BigEndian(result, to, type);
            WriteUInt32BigEndian(result, to + 4, uint.MaxValue);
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
        long payload = (long)_source.VerifiedEndOffset + delta + Read(_zone, 0x10) + Read(_zone, 0x14) - 0x24;
        WriteUInt32BigEndian(result, 0, checked((uint)payload));
        WriteUInt32BigEndian(result, BlockSizeLargeOffset, (uint)layout.RequiredSize);
        WriteUInt32BigEndian(result, 0x2C, (uint)count);
        WriteUInt32BigEndian(result, 0x30, uint.MaxValue);

        var after = layout.VerifyResult(_source, result, countDelta);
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

    private static uint Read(byte[] data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
}
