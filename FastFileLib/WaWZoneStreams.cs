using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>RequiredBytes is the peak allocation for block 0 and the end cursor for the other blocks.</summary>
public sealed record WaWBlockUsage(int Index, string Purpose, uint DeclaredBytes, long RequiredBytes, bool Complete);

/// <summary>Tracks PS3 allocations during the asset walk without allocating the declared memory.</summary>
internal sealed class WaWZoneStreams(uint[] sizes, List<WaWValidationIssue> issues)
{
    private static readonly string[] Purposes =
        ["Temporary", "Runtime", "Delayed images", "Delayed images", "Assets and strings", "Image data", "Buffers and images"];
    private readonly long[] _used = new long[7];
    private long _temporary;
    private bool _invalidRuntimeSize;
    private int _record;
    private CoD5AssetTypePS3 _type;
    private int _tableFile, _tableStart, _tableEnd;
    public int CheckedPointers { get; private set; }

    public void SetAssetTable(int fileOffset, int blockOffset, int bytes)
    {
        _tableFile = fileOffset;
        _tableStart = blockOffset;
        _tableEnd = blockOffset + bytes;
    }

    public void CheckAsset(ReadOnlySpan<byte> zone, uint pointer, int field, int cursor, CoD5AssetTypePS3 expected)
    {
        if (!CheckRange(pointer, field, cursor, 4, 4)) return;
        int target = (int)((pointer - 1) & 0x1FFFFFFF);
        // Aliases into the XAsset table must refer to the pointer half of a
        // previously loaded entry. Other aliases may be nested insertion slots.
        if (target < _tableEnd)
        {
            int relative = target - _tableStart;
            if (relative < 0 || relative % ZoneAssetPool.RecordSize != 4)
                Fail("does not address an asset slot");
            else
            {
                int index = relative / ZoneAssetPool.RecordSize;
                var type = (CoD5AssetTypePS3)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(
                    zone[(_tableFile + relative - 4)..]);
                if (index + 1 >= _record)
                    Fail($"references record {index + 1} before it has loaded");
                else if (type != expected)
                    Fail($"references record {index + 1} of type {type}");
                else
                    CheckedPointers++;
            }
        }

        void Fail(string reason) => issues.Add(new("asset-alias", WaWValidationSeverity.Error,
            $"Record {_record} ({_type}) expects {expected} but pointer 0x{pointer:X8} {reason}.", field, pointer));
    }

    public bool CheckRange(uint pointer, int field, int cursor, long bytes, int alignment)
    {
        uint address = pointer - 1;
        int index = (int)(address >> 29);
        uint target = address & 0x1FFFFFFF;
        long limit = index == 4 ? cursor : index < sizes.Length ? _used[index] : 0;
        if (index >= sizes.Length || target + bytes > limit)
            issues.Add(new("pointer-before-allocation", WaWValidationSeverity.Error,
                $"Record {_record} ({_type}) needs 0x{bytes:X} bytes at block {index} + 0x{target:X}. " +
                $"Only 0x{limit:X} bytes have been allocated at this read.", field, pointer));
        else if (index != 4 || target % alignment != 0)
            issues.Add(new("pointer-layout", WaWValidationSeverity.Error,
                $"Record {_record} ({_type}) expects a {alignment}-byte aligned block 4 pointer, found 0x{pointer:X8}.",
                field, pointer));
        else
            return true;
        return false;
    }

    public void BeginAsset(int record, CoD5AssetTypePS3 type)
    {
        _record = record;
        _type = type;
    }

    // DB_PopStreamPos restores the saved position only for the temporary stream.
    // Nested inline assets keep the enclosing header live until their own read finishes.
    public readonly struct TemporaryFrame(WaWZoneStreams streams, long start) : IDisposable
    {
        public void Dispose() => streams._temporary = start;
    }

    public TemporaryFrame PushTemporary() => new(this, _temporary);

    public void AllocateRuntime(long count, long stride, int alignment, int field)
    {
        if (_invalidRuntimeSize) return;
        if (count < 0 || stride < 0 || count != 0 && stride > uint.MaxValue / count)
        {
            _invalidRuntimeSize = true;
            issues.Add(new("runtime-size", WaWValidationSeverity.Error,
                $"Record {_record} ({_type}) has an invalid block 1 allocation of {count} × {stride} bytes. " +
                "The size must fit an unsigned 32-bit value.", field));
            return;
        }
        Allocate(1, count * stride, alignment, field);
    }

    public void Allocate(int index, long bytes, int alignment, int zoneOffset)
    {
        long cursor = index == 0 ? _temporary : _used[index];
        long start = (cursor + alignment - 1) & -(long)alignment;
        long end = checked(start + bytes);
        if (index == 0) _temporary = end;
        if (end > sizes[index] && _used[index] <= sizes[index])
        {
            string owner = _record == 0 ? "XAssetList" : $"Record {_record} ({_type})";
            issues.Add(new("block-overflow", WaWValidationSeverity.Error,
                $"{owner} needs 0x{bytes:X} bytes in block {index} at 0x{start:X} after {alignment}-byte alignment. " +
                $"The allocation ends at 0x{end:X}, beyond the declared 0x{sizes[index]:X} bytes.", zoneOffset));
        }
        _used[index] = Math.Max(_used[index], end);
    }

    public IReadOnlyList<WaWBlockUsage> Finish(WaWStringReferences ranges, bool complete)
    {
        // These streams already have dedicated cursors and checks in the shared reader.
        _used[2] = ranges.StreamSizes?.Block2 ?? 0;
        _used[3] = ranges.StreamSizes?.Block3 ?? 0;
        _used[4] = ranges.VerifiedEndBlockOffset;
        return Array.AsReadOnly(Purposes.Select((purpose, index) => new WaWBlockUsage(index,
            purpose, sizes[index], _used[index], complete && (index != 1 || !_invalidRuntimeSize) &&
            (index is not (2 or 3) || ranges.StreamSizes?.UnknownDescriptorOffset == null))).ToArray());
    }
}
