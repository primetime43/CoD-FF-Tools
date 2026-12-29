namespace FastFileLib;

/// <summary>
/// Translate block 4 addresses during the original loader walk. File offsets and
/// block offsets differ because temporary headers and alignment consume different streams.
/// </summary>
internal sealed class WaWBlock4Relocation(IReadOnlyDictionary<int, byte[]> replacements)
{
    private readonly List<(int Start, int Delta)> _shifts = [];
    private readonly Dictionary<int, int> _fields = [];
    private readonly List<(int Start, int End)> _payloads = [];
    private readonly List<(int Index, int Cursor, int Alignment)>? _layout;
    private readonly HashSet<int> _otherStreams = [];
    private int _index;
    private int _delta;
    public int RequiredSize { get; private set; }
    internal bool LittleEndian { get; init; }
    internal WaWPropRemoval? Removal { get; init; }

    // Called in allocation order, before the reader aligns the next array.
    internal void Delete(int block, int length)
    {
        _payloads.Add((block, block + length));
        Shift(block + length, checked(_delta - length));
    }

    internal HashSet<int> ReferencedAddresses() => _fields.Values.ToHashSet();

    internal void ForgetReference(int field) => _fields.Remove(field);

    // Pool changes are planned after reading all the records. Keep the allocation
    // boundaries in load order so alignment can be recalculated at the new address.
    public WaWBlock4Relocation() : this(new Dictionary<int, byte[]>()) => _layout = [];
    public void BeginAsset(int index) => _index = index;
    public void UsesOtherStream(int index) => _otherStreams.Add(index);
    public bool HasOtherStreams(int index) => _otherStreams.Contains(index);
    internal HashSet<int> SharedVertices { get; } = [];
    public bool HasReferences => _fields.Count != 0;

    internal bool HasExternalUsers(WaWAssetRange owner, int start, int end) =>
        _fields.Any(pair => (pair.Key < owner.StartOffset || pair.Key >= owner.EndOffset) &&
            pair.Value >= start && pair.Value < end);

    public void Reference(int field, uint pointer)
    {
        // Only the loader's pointer fields participate. In particular, never interpret
        // arbitrary words in scripts, animation samples or textures as addresses.
        if (pointer is >= 0x80000001 and <= 0xA0000000)
            _fields[field] = (int)(pointer - 0x80000001);
    }

    public void RawFile(int header, int end, int length)
    {
        if (!replacements.TryGetValue(header, out var content) || length == content.Length) return;
        _payloads.Add((end - length - 1, end));
        Shift(end, checked(_delta + content.Length - length));
    }

    public void Align(int cursor, int alignment)
    {
        if (alignment > 1) _layout?.Add((_index, cursor, alignment));
        ApplyAlignment(cursor, alignment);
    }

    private void ApplyAlignment(int cursor, int alignment)
    {
        if (_delta == 0 || alignment <= 1) return;
        int mask = alignment - 1;
        int before = (cursor + mask) & ~mask;
        int after = checked(cursor + _delta + mask) & ~mask;
        if (after - before != _delta) Shift(before, after - before);
    }

    private void Shift(int start, int delta)
    {
        if (_shifts.Count != 0 && start < _shifts[^1].Start)
            throw new InvalidDataException("Block 4 allocation changes must follow loader order.");
        _shifts.Add((start, delta));
        _delta = delta;
    }

    internal int Translate(int address)
    {
        int lo = 0, hi = _shifts.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_shifts[mid].Start <= address) lo = mid + 1;
            else hi = mid;
        }
        return lo == 0 ? address : checked(address + _shifts[lo - 1].Delta);
    }

    // Patch a private copy in the original file coordinates, before splicing the
    // payloads. Save verification derives the expected words from the source again.
    public static WaWBlock4Relocation Prepare(byte[] zone, IReadOnlyDictionary<int, byte[]> edits, out byte[] adjusted)
    {
        var trace = new WaWBlock4Relocation(edits);
        var ranges = WaWPs3Validator.InspectForResize(zone, trace);
        if (ranges.HasLegacyRawAllocation && !ranges.UsesWholeZoneBlock4)
        {
            // Legacy recovery retries without the stream tracker. Walk the repaired
            // allocation again so even the last payload contributes to the shifts.
            zone = (byte[])zone.Clone();
            FastFileConstants.WriteUInt32BigEndian(zone, FastFileConstants.BlockSizeLargeOffset, (uint)ranges.VerifiedEndBlockOffset);
            trace = new WaWBlock4Relocation(edits);
            ranges = WaWPs3Validator.InspectForResize(zone, trace);
        }
        adjusted = trace.Apply(zone, ranges);
        return trace;
    }

    // A standalone body is measured after a single eight-byte pool record.
    // Recompute its padding at the destination cursor.
    public int MeasureAt(int cursor, WaWAssetRange body)
    {
        _delta = cursor - body.BlockStartOffset;
        foreach (var step in _layout!) ApplyAlignment(step.Cursor, step.Alignment);
        return checked(body.BlockEndOffset + _delta - cursor);
    }

    public void ChangeTable(int slot, int countDelta)
    {
        if (countDelta == 0) return;
        if (countDelta < 0)
        {
            _payloads.Add((slot, slot + ZoneAssetPool.RecordSize));
            slot += ZoneAssetPool.RecordSize;
        }
        Shift(slot, countDelta * ZoneAssetPool.RecordSize);
    }

    // Menu strings can be interleaved with aligned item headers, arrays and handlers.
    // Replay alignment up to each string, even within a single asset.
    internal byte[] ResizeStrings(byte[] zone, WaWStringReferences ranges,
        IEnumerable<(int Asset, int Field, int Block, int OldSize, int NewSize)> edits)
    {
        int step = 0;
        foreach (var edit in edits)
        {
            while (step < _layout!.Count && (_layout[step].Index < edit.Asset ||
                _layout[step].Index == edit.Asset && _layout[step].Cursor <= edit.Block))
            {
                var item = _layout[step++];
                ApplyAlignment(item.Cursor, item.Alignment);
            }
            if (edit.Field >= 0) ForgetReference(edit.Field);
            int end = edit.Block + edit.OldSize;
            if (edit.OldSize > 0) _payloads.Add((edit.Block, end));
            Shift(end, checked(_delta + edit.NewSize - edit.OldSize));
        }
        while (step < _layout!.Count)
        {
            var item = _layout[step++];
            ApplyAlignment(item.Cursor, item.Alignment);
        }
        return Apply(zone, ranges);
    }

    public byte[] Splice(byte[] zone, WaWStringReferences ranges, int index, int start, int end,
        Func<int, int> measure, WaWAssetRange? removed)
    {
        if (removed is { } old)
        {
            if (HasOtherStreams(index))
                throw new InvalidDataException("This asset owns data in another memory block. Its body must be retained.");
            foreach (int key in _fields.Keys.Where(f => f >= old.StartOffset && f < old.EndOffset).ToArray())
                _fields.Remove(key);
        }
        if (start < end) _payloads.Add((start, end));
        bool applied = false;
        foreach (var step in _layout!)
        {
            if (removed.HasValue && step.Index == index) continue;
            if (!applied && (step.Index > index || step.Index == index && step.Cursor >= end))
                ApplyChange();
            ApplyAlignment(step.Cursor, step.Alignment);
        }
        if (!applied) ApplyChange();
        return Apply(zone, ranges);

        void ApplyChange()
        {
            int size = measure(checked(start + _delta));
            Shift(end, checked(_delta + size - (end - start)));
            applied = true;
        }
    }

    // A localization import can change thousands of strings. Check each target
    // against the ordered, disjoint ranges without scanning the entire batch.
    private bool Replaced(int address)
    {
        int lo = 0, hi = _payloads.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            var (start, end) = _payloads[mid];
            if (address < start) hi = mid;
            else if (address >= end) lo = mid + 1;
            else return true;
        }
        return false;
    }

    internal byte[] Apply(byte[] zone, WaWStringReferences ranges)
    {
        RequiredSize = checked(ranges.VerifiedEndBlockOffset + _delta);
        if (RequiredSize is < 0 or > 0x20000000)
            throw new InvalidDataException("The resized allocation exceeds the block 4 address space.");
        if (_shifts.Count == 0) return zone;

        for (int i = 1; i < _payloads.Count; i++)
            if (_payloads[i].Start < _payloads[i - 1].End)
                throw new InvalidDataException("Overlapping or out-of-order block 4 replacements.");

        byte[]? relocated = null;
        foreach (var (field, target) in _fields)
        {
            if (target >= ranges.VerifiedEndBlockOffset || Replaced(target))
                throw new InvalidDataException($"The packed reference at zone offset 0x{field:X} would lose its target at block 4 + 0x{target:X}.");
            int destination = Translate(target);
            if (destination == target) continue;
            if ((uint)destination >= (uint)RequiredSize)
                throw new InvalidDataException($"The relocated pointer at 0x{field:X} exceeds block 4.");
            relocated ??= (byte[])zone.Clone();
            FastFileConstants.WriteUInt32(relocated, field, WaWModelReadContext.Block4Pointer(destination), LittleEndian);
        }
        return relocated ?? zone;
    }

    public WaWStringReferences VerifyResult(WaWStringReferences before, byte[] updated, int countDelta = 0)
    {
        var after = WaWPs3Validator.InspectForResize(updated);
        VerifyLayout(before, after, countDelta);
        return after;
    }

    internal void VerifyLayout(WaWStringReferences before, WaWStringReferences after, int countDelta = 0)
    {
        if (after.VerifiedAssetCount != before.VerifiedAssetCount + countDelta || after.VerifiedEndBlockOffset != RequiredSize)
            throw new InvalidDataException("The resized zone does not match the predicted asset layout.");
        foreach (int address in before.StringAddresses)
        {
            if (Replaced(address)) continue;
            if (!before.TryResolve(WaWModelReadContext.Block4Pointer(address), out _, out var original) ||
                !after.TryResolve(WaWModelReadContext.Block4Pointer(Translate(address)), out _, out var saved) ||
                !original.Span.SequenceEqual(saved.Span))
                throw new InvalidDataException($"Could not verify the string at block 4 offset 0x{address:X} after resizing.");
        }
    }
}
