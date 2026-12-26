using System.Buffers.Binary;
using FastFileLib.GameDefinitions;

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
    private int _delta;
    public int RequiredSize { get; private set; }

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
        if (_delta == 0 || alignment <= 1) return;
        int mask = alignment - 1;
        int before = (cursor + mask) & ~mask;
        int after = checked(cursor + _delta + mask) & ~mask;
        if (after - before != _delta) Shift(before, after - before);
    }

    private void Shift(int start, int delta)
    {
        _shifts.Add((start, delta));
        _delta = delta;
    }

    private int Translate(int address)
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

    private byte[] Apply(byte[] zone, WaWStringReferences ranges)
    {
        RequiredSize = checked(ranges.VerifiedEndBlockOffset + _delta);
        if (RequiredSize is < 0 or > 0x20000000)
            throw new InvalidDataException("The resized allocation exceeds the PS3 block 4 address space.");
        if (_shifts.Count == 0) return zone;

        foreach (var asset in ranges.AssetRanges)
        {
            var type = (CoD5AssetTypePS3)asset.TypeId;
            if (asset.BlockEndOffset > _shifts[0].Start &&
                type is CoD5AssetTypePS3.col_map_sp or CoD5AssetTypePS3.col_map_mp or
                    CoD5AssetTypePS3.game_map_sp or CoD5AssetTypePS3.game_map_mp or CoD5AssetTypePS3.gfx_map)
                throw new InvalidDataException($"Relocation across {type} is not supported. Keep the current raw file allocation.");
        }

        byte[]? relocated = null;
        foreach (var (field, target) in _fields)
        {
            if (target >= ranges.VerifiedEndBlockOffset || _payloads.Any(p => target >= p.Start && target < p.End))
                throw new InvalidDataException($"Cannot relocate the packed reference at zone offset 0x{field:X}.");
            int destination = Translate(target);
            if (destination == target) continue;
            if ((uint)destination >= (uint)RequiredSize)
                throw new InvalidDataException($"The relocated pointer at 0x{field:X} exceeds block 4.");
            relocated ??= (byte[])zone.Clone();
            BinaryPrimitives.WriteUInt32BigEndian(relocated.AsSpan(field), WaWModelReadContext.Block4Pointer(destination));
        }
        return relocated ?? zone;
    }

    public void VerifyResult(WaWStringReferences before, byte[] updated)
    {
        var after = WaWPs3Validator.InspectForResize(updated);
        if (after.VerifiedAssetCount != before.VerifiedAssetCount || after.VerifiedEndBlockOffset != RequiredSize)
            throw new InvalidDataException("The resized zone does not match the predicted asset layout.");
        foreach (int address in before.StringAddresses)
        {
            if (!before.TryResolve(WaWModelReadContext.Block4Pointer(address), out _, out var original) ||
                !after.TryResolve(WaWModelReadContext.Block4Pointer(Translate(address)), out _, out var saved) ||
                !original.Span.SequenceEqual(saved.Span))
                throw new InvalidDataException($"Could not verify the string at block 4 offset 0x{address:X} after resizing.");
        }
    }
}
