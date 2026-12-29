using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>RequiredBytes is the peak allocation for block 0 and the end cursor for the other blocks.</summary>
public sealed record WaWBlockUsage(int Index, string Purpose, uint DeclaredBytes, long RequiredBytes, bool Complete);

/// <summary>Tracks console allocations during the asset walk without allocating the declared memory.</summary>
internal sealed class WaWZoneStreams(uint[] sizes, List<WaWValidationIssue> issues, bool collectMaterials = false)
{
    internal static IReadOnlyList<string> Purposes { get; } =
        ["Temporary", "Runtime", "Delayed images", "Delayed images", "Assets and strings", "Image data", "Buffers and images"];
    private readonly long[] _used = new long[7];
    private long _temporary;
    private bool _invalidRuntimeSize;
    private int _record;
    private CoD5AssetTypePS3 _type;
    private int _tableStart, _tableEnd;
    private readonly Dictionary<int, Definition> _slots = [];
    private readonly Dictionary<(int Block, long Offset), (string Kind, long Bytes)> _direct = [];
    private readonly List<(int File, int End, int Block)> _ranges = [];
    private readonly HashSet<uint> _sharedAddresses = [];
    internal WaWBlock4Relocation? Relocation { get; init; }

    // The first use in loader order is sufficient to reject forward references.
    // Table cells are checked separately because they can be detached on edit.
    internal Dictionary<uint, int>? ExternalStringUses { get; init; }

    internal void RecordString(uint pointer, int cursor)
    {
        RecordReference(pointer);
        if (pointer is > 0 and < uint.MaxValue)
            ExternalStringUses?.TryAdd(pointer, cursor);
    }

    public void RecordReference(uint pointer)
    {
        if (pointer is > 0 and < uint.MaxValue - 1)
            _sharedAddresses.Add(pointer);
    }

    public bool IsShared(uint address) => _sharedAddresses.Contains(address);
    public int CheckedDirectPointers { get; private set; }
    public int CheckedTableAliases { get; private set; }
    public int CheckedNestedAliases { get; private set; }

    public void SetAssetTable(int blockOffset, int bytes)
    {
        _tableStart = blockOffset;
        _tableEnd = blockOffset + bytes;
    }

    private readonly List<WaWMaterialLink>? _materials = collectMaterials ? [] : null;
    public IReadOnlyList<WaWMaterialLink> Materials => _materials is null ? [] : _materials.AsReadOnly();

    public void CompleteAsset(int fileOffset)
    {
        int slot = _tableStart + (_record - 1) * ZoneAssetPool.RecordSize + 4;
        _slots[slot] = new(_type.ToString(), fileOffset);
        if (_type == CoD5AssetTypePS3.material)
            TrackMaterial(-1, uint.MaxValue, fileOffset, slot);
    }

    // Keep load order. File offsets alone cannot order links inside arrays read before their children.
    private void TrackMaterial(int field, uint pointer, int material, int slot) =>
        _materials?.Add(new(_record - 1, field, pointer, material,
            slot < 0 ? 0 : WaWModelReadContext.Block4Pointer(slot)));

    // Block 4 arrays are read before their children. A later child may refer to a
    // pointer field in an earlier element, even when that field was itself an alias.
    public void MapFields(int file, int block, int size)
    {
        if (size >= sizeof(uint))
            _ranges.Add((file, file + size, block));
    }

    private int FieldSlot(int field)
    {
        int low = 0, high = _ranges.Count - 1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            var range = _ranges[middle];
            if (field < range.File) high = middle - 1;
            else if (field >= range.End) low = middle + 1;
            else return field <= range.End - sizeof(uint) ? range.Block + (field - range.File) : -1;
        }
        return -1; // Temporary header fields have no persistent address.
    }

    internal readonly record struct Definition(string Kind, int File, uint? Size = null);

    // Publish both destinations on return from the child reader. A failed child
    // aborts the walk, so no subsequent field can observe a partial definition.
    internal readonly struct AliasWrite(WaWZoneStreams streams, Definition value, int slot, int insertion) : IDisposable
    {
        public int Slot => slot;

        public void Dispose()
        {
            if (slot >= 0) streams._slots[slot] = value;
            if (insertion >= 0) streams._slots[insertion] = value;
        }
    }

    public AliasWrite? BeginAlias(uint pointer, int field, int cursor, int file, string kind,
        uint? size = null)
    {
        if (pointer == 0) return null;
        int slot = FieldSlot(field);
        if (pointer >= uint.MaxValue - 1)
        {
            int insertion = pointer == uint.MaxValue - 1 ? (cursor + 3) & ~3 : -1;
            if (kind == nameof(CoD5AssetTypePS3.material))
                TrackMaterial(field, pointer, file, insertion >= 0 ? insertion : slot);
            return new AliasWrite(this, new(kind, file, size), slot, insertion);
        }

        RecordReference(pointer);
        if (!CheckRange(pointer, field, cursor, 4, 4)) return null;
        int target = (int)((pointer - 1) & 0x1FFFFFFF);
        if (!_slots.TryGetValue(target, out var definition))
        {
            int relative = target - _tableStart;
            if (target < _tableEnd && relative >= 0 && relative % ZoneAssetPool.RecordSize == 4)
                Fail($"references record {relative / ZoneAssetPool.RecordSize + 1} before it has loaded");
            else
                Fail("does not address a populated pointer slot");
            return null;
        }
        if (definition.Kind != kind || definition.Size != size)
        {
            Fail(definition.Kind != kind
                ? $"references type {definition.Kind} loaded at zone offset 0x{definition.File:X}"
                : $"requests {size} bytes from a {definition.Size}-byte definition at zone offset 0x{definition.File:X}");
            return null;
        }
        if (target < _tableEnd) CheckedTableAliases++;
        else CheckedNestedAliases++;
        if (kind == nameof(CoD5AssetTypePS3.material))
            TrackMaterial(field, pointer, definition.File, slot);
        return new AliasWrite(this, definition, slot, -1);

        void Fail(string reason) => issues.Add(new("asset-alias", WaWValidationSeverity.Error,
            $"Record {_record} ({_type}) expects {kind} but pointer 0x{pointer:X8} (block 4 + 0x{target:X}) {reason}.", field, pointer));
    }

    public void DefineData(long offset, string kind, long bytes, int block = 4) =>
        _direct[(block, offset)] = (kind, bytes);

    public void CheckData(uint pointer, int field, int cursor, string kind, long bytes,
        int alignment = 4, bool? resolved = null, int block = 4)
    {
        if (!CheckRange(pointer, field, cursor, bytes, alignment, block)) return;
        int target = (int)((pointer - 1) & 0x1FFFFFFF);
        if (bytes == 0) return;
        if (resolved ?? (_direct.TryGetValue((block, target), out var data) && data.Kind == kind && bytes <= data.Bytes))
            CheckedDirectPointers++;
        else
            issues.Add(new("pointer-target", WaWValidationSeverity.Error,
                $"Record {_record} ({_type}) needs 0x{bytes:X} bytes of {kind} at block {block} + 0x{target:X}. No matching data has loaded there.",
                field, pointer));
    }

    public bool CheckRange(uint pointer, int field, int cursor, long bytes, int alignment, int block = 4)
    {
        if (block == 4) Relocation?.Reference(field, pointer);
        uint address = pointer - 1;
        int index = (int)(address >> 29);
        uint target = address & 0x1FFFFFFF;
        long limit = index == 4 ? cursor : index < sizes.Length ? _used[index] : 0;
        if (index >= sizes.Length || target + bytes > limit)
            issues.Add(new("pointer-before-allocation", WaWValidationSeverity.Error,
                $"Record {_record} ({_type}) needs 0x{bytes:X} bytes at block {index} + 0x{target:X}. " +
                $"Only 0x{limit:X} bytes have been allocated at this read.", field, pointer));
        else if (index != block || target % alignment != 0)
            issues.Add(new("pointer-layout", WaWValidationSeverity.Error,
                $"Record {_record} ({_type}) expects a {alignment}-byte aligned block {block} pointer, found 0x{pointer:X8}.",
                field, pointer));
        else
            return true;
        return false;
    }

    public void BeginAsset(int record, CoD5AssetTypePS3 type)
    {
        Relocation?.BeginAsset(record - 1);
        _ranges.Clear();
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

    internal static long Align(long cursor, int alignment) => (cursor + alignment - 1) & -(long)alignment;

    public long Allocate(int index, long bytes, int alignment, int zoneOffset)
    {
        if (index != 0 && index != 4 && bytes > 0)
            Relocation?.UsesOtherStream(_record - 1);
        long cursor = index == 0 ? _temporary : _used[index];
        long start = Align(cursor, alignment);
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
        return start;
    }

    public IReadOnlyList<WaWBlockUsage> Finish(WaWStringReferences ranges, bool complete, bool xbox = false)
    {
        // These streams already have dedicated cursors and checks in the shared reader.
        _used[2] = ranges.StreamSizes?.Block2 ?? 0;
        _used[3] = ranges.StreamSizes?.Block3 ?? 0;
        _used[4] = ranges.VerifiedEndBlockOffset;
        return Array.AsReadOnly(Purposes.Select((purpose, index) => new WaWBlockUsage(index,
            purpose, sizes[index], _used[index], complete && (index != 1 || !_invalidRuntimeSize) &&
            (index is not (2 or 3) || (xbox ? sizes[index] == 0 : ranges.StreamSizes?.UnknownDescriptorOffset == null)))).ToArray());
    }
}
