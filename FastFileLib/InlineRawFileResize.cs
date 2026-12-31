namespace FastFileLib;

/// <summary>Splice verified CoD4 and WaW raw payloads in loader order.</summary>
internal static class InlineRawFileResize
{
    internal static byte[] ResizeTail(byte[] zone, IReadOnlyDictionary<int, byte[]> replacements,
        IReadOnlyList<RawFileLocation> rawFiles, bool pc)
    {
        int delta = replacements.Sum(e => e.Value.Length) - rawFiles.Sum(r => r.DataSize);
        long block = FastFileConstants.ReadUInt32(zone, FastFileConstants.BlockSizeLargeOffset, pc) + (long)delta;
        if (block is < 0 or > 0x20000000)
            throw new InvalidDataException("The resized allocation exceeds the block 4 address space.");
        return Splice(zone, replacements, rawFiles.OrderBy(f => f.HeaderOffset), delta, (int)block, pc);
    }

    internal static int VerifyTail(ZoneAssetCatalog before, ZoneAssetCatalog after, byte[] source, byte[] updated,
        IReadOnlyDictionary<int, byte[]> replacements, bool pc, GameVersion game)
    {
        if (before.Entries.Count != after.Entries.Count)
            throw new InvalidDataException("The raw resize changed the asset count.");
        int shift = 0;
        foreach (var old in before.Entries)
        {
            var saved = after.Entries[old.Index];
            var body = old.Body!;
            int start = body.StartOffset + shift;
            if (replacements.TryGetValue(body.StartOffset, out var bytes))
            {
                if (saved.Body == null || RawFileScanner.ReadBody(updated, saved.Body, game, pc) is not { } raw ||
                    !raw.Data.AsSpan().SequenceEqual(bytes))
                    throw new InvalidDataException($"Could not verify the new content of {body.Name}.");
                shift = checked(shift + bytes.Length - (int)FastFileConstants.ReadUInt32(
                    source, body.StartOffset + 4, pc));
            }
            if (saved != (old with { Body = body with { StartOffset = start, EndOffset = body.EndOffset + shift } }))
                throw new InvalidDataException($"Unexpected change to asset {old.Index} after resizing.");
        }
        return after.Total.Verified;
    }

    internal static byte[] Splice(byte[] zone, IReadOnlyDictionary<int, byte[]> replacements,
        IEnumerable<RawFileLocation> edits, int delta, int? blockSize, bool pc = false)
    {
        byte[] updated = new byte[checked(zone.Length + delta)];
        int source = 0;
        int destination = 0;
        foreach (var file in edits)
        {
            var content = replacements[file.HeaderOffset];
            int prefixSize = file.DataOffset - source;
            zone.AsSpan(source, prefixSize).CopyTo(updated.AsSpan(destination));
            FastFileConstants.WriteUInt32(updated, destination + file.SizeOffset - source, (uint)content.Length, pc);
            destination += prefixSize;
            content.CopyTo(updated, destination);
            destination += content.Length;
            source = file.DataOffset + file.DataSize;
        }
        zone.AsSpan(source).CopyTo(updated.AsSpan(destination));
        if (blockSize is int size)
        {
            long sizeOnDisk = FastFileConstants.ReadUInt32(zone, 0, pc);
            FastFileConstants.WriteUInt32(updated, 0, checked((uint)(sizeOnDisk + delta)), pc);
            FastFileConstants.WriteUInt32(updated, FastFileConstants.BlockSizeLargeOffset, (uint)size, pc);
        }
        return updated;
    }
}
