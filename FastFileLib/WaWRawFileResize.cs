namespace FastFileLib;

/// <summary>Splice WaW raw payloads in loader order after validating the native layout.</summary>
internal static class WaWRawFileResize
{
    // PC and Wii only. The final run has no alignment, non-inline pointers
    // or later allocations that could refer to a moved name or payload.
    internal static int FirstInlineTail(IReadOnlyList<ZoneAssetEntry> entries, byte[] zone, bool pc)
    {
        int first = entries.Count;
        int header = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, pc, !pc);
        int end = entries[^1].Body!.EndOffset;
        if (!WaWZoneAssetList.MatchesPayload(zone, header, end, pc)) return first;
        uint block = FastFileConstants.ReadUInt32(zone, FastFileConstants.BlockSizeLargeOffset, pc);
        long minimum = (long)entries.Count * ZoneAssetPool.RecordSize;
        while (first > 0)
        {
            var entry = entries[first - 1];
            if (entry.TypeName != "rawfile" || entry.Level != AssetParseLevel.Full) break;
            var body = entry.Body!;
            int start = body.StartOffset;
            int length = body.EndOffset - start;
            if (body.EndOffset != end || length < 14 || FastFileConstants.ReadUInt32(zone, start, pc) != uint.MaxValue ||
                FastFileConstants.ReadUInt32(zone, start + 8, pc) != uint.MaxValue ||
                body.Name?.EndsWith(".bik", StringComparison.OrdinalIgnoreCase) == true) break;
            end = start;
            minimum += length - 12;
            first--;
        }
        if (block < minimum || block > 0x20000000) return entries.Count;
        // When there are no script strings or other asset types the complete
        // allocation is known, including the metadata footer.
        if (first == 0 && FastFileConstants.ReadUInt32(zone, header - 16, pc) == 0 && block != minimum)
            return entries.Count;
        return first;
    }

    internal static byte[] ResizeTracked(byte[] zone, Platform platform, IReadOnlyDictionary<int, byte[]> replacements,
        IReadOnlyList<RawFileLocation> rawFiles)
    {
        bool pc = platform == Platform.PC;
        var trace = new WaWBlock4Relocation(replacements) { LittleEndian = pc };
        var before = WaWStringReferences.InspectForResize(zone, platform, trace);
        var adjusted = trace.Apply(zone, before);
        int delta = replacements.Sum(e => e.Value.Length) - rawFiles.Sum(r => r.DataSize);
        var updated = InlineRawFileResize.Splice(adjusted, replacements, rawFiles.OrderBy(f => f.HeaderOffset), delta, trace.RequiredSize, pc);
        var after = WaWStringReferences.InspectForResize(updated, platform);
        trace.VerifyLayout(before, after);
        WaWStringTableEditor.VerifyTables(before, after);
        int shift = 0;
        for (int i = 0; i < before.AssetRanges.Count; i++)
        {
            var old = before.AssetRanges[i];
            var saved = after.AssetRanges[i];
            if (saved.StartOffset != old.StartOffset + shift)
                throw new InvalidDataException($"Asset {i} changed position after a raw file resize.");
            if (replacements.TryGetValue(old.StartOffset, out var content))
            {
                int length = checked((int)FastFileConstants.ReadUInt32(updated, saved.StartOffset + 4, pc));
                if (length != content.Length || !updated.AsSpan(saved.EndOffset - length - 1, length).SequenceEqual(content))
                    throw new InvalidDataException($"The resized content of '{old.Name}' could not be verified.");
                shift += length - checked((int)FastFileConstants.ReadUInt32(zone, old.StartOffset + 4, pc));
            }
            if (saved.EndOffset != old.EndOffset + shift)
                throw new InvalidDataException($"Asset {i} changed size unexpectedly after a raw file resize.");
        }
        return updated;
    }
}
