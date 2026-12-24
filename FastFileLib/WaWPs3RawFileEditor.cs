using System.Buffers.Binary;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>Edits existing PS3 WaW rawfiles without rebuilding the asset pool.</summary>
public static class WaWPs3RawFileEditor
{
    public static byte[] Replace(byte[] zone, int headerOffset, byte[] content) =>
        Replace(zone, new Dictionary<int, byte[]> { [headerOffset] = content });

    public static byte[] Replace(byte[] zone, IReadOnlyDictionary<int, byte[]> replacements)
    {
        var before = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
        return Apply(zone, replacements, before,
            RawFileScanner.ReadWaWPs3RawFiles(zone, before));
    }

    public static byte[] Transfer(byte[] zone, int donorOffset, int recipientOffset, int count) =>
        Transfer(zone, donorOffset, recipientOffset, count, out _);

    public static byte[] Transfer(byte[] zone, int donorOffset, int recipientOffset, int count,
        out IReadOnlyDictionary<int, byte[]> replacements)
    {
        if (count <= 0 || donorOffset == recipientOffset)
            throw new InvalidDataException("A transfer needs two different raw files and a positive size.");

        var before = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
        var rawFiles = RawFileScanner.ReadWaWPs3RawFiles(zone, before);
        var donor = rawFiles.FirstOrDefault(file => file.HeaderOffset == donorOffset);
        var recipient = rawFiles.FirstOrDefault(file => file.HeaderOffset == recipientOffset);
        if (donor == null || recipient == null || count > donor.DataSize ||
            count > RawFileScanner.MaxRawFileSize - recipient.DataSize)
            throw new InvalidDataException("The requested transfer is outside the raw file limits.");
        if (donor.Data.AsSpan(donor.DataSize - count).IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("The donor can only give up trailing zero padding.");

        byte[] grown = new byte[recipient.DataSize + count];
        recipient.Data.CopyTo(grown, 0);
        replacements = new Dictionary<int, byte[]>
        {
            [donorOffset] = donor.Data[..(donor.DataSize - count)],
            [recipientOffset] = grown
        };
        return Apply(zone, replacements, before, rawFiles);
    }

    private static byte[] Apply(byte[] zone, IReadOnlyDictionary<int, byte[]> replacements,
        WaWStringReferences before, IReadOnlyList<RawFileLocation> rawFiles)
    {
        const int blockSizeField = FastFileConstants.BlockSizeLargeOffset;
        var edits = rawFiles.Where(file => replacements.ContainsKey(file.HeaderOffset)).ToArray();
        if (edits.Length != replacements.Count)
            throw new InvalidDataException("The raw file must have a verified asset-pool record.");

        int delta = 0;
        bool resize = false;
        foreach (var file in edits)
        {
            int length = replacements[file.HeaderOffset].Length;
            if (length > RawFileScanner.MaxRawFileSize)
                throw new InvalidDataException("The replacement exceeds the raw file size limit.");
            delta += length - file.DataSize;
            resize |= length != file.DataSize;
        }

        uint declaredSize = ReadWord(zone, blockSizeField);
        int countField = FastFileConstants.GetAssetCountOffset(GameVersion.WaW, false, false);
        if (resize && (before.VerifiedAssetCount != ReadWord(zone, countField) ||
            (before.VerifiedEndBlockOffset != declaredSize && !before.HasLegacyRawAllocation)))
            throw new InvalidDataException("Resizing requires verified ranges for every asset and a matching block 4 size.");

        byte[] updated = new byte[checked(zone.Length + delta)];
        int source = 0;
        int destination = 0;
        foreach (var file in edits)
        {
            var content = replacements[file.HeaderOffset];
            int prefixSize = file.DataOffset - source;
            zone.AsSpan(source, prefixSize).CopyTo(updated.AsSpan(destination));
            WriteWord(updated, destination + file.SizeOffset - source, (uint)content.Length);
            destination += prefixSize;
            content.CopyTo(updated, destination);
            destination += content.Length;
            source = file.DataOffset + file.DataSize;
        }
        zone.AsSpan(source).CopyTo(updated.AsSpan(destination));
        if (!resize)
        {
            if (before.HasLegacyRawAllocation)
                WriteWord(updated, blockSizeField, (uint)before.VerifiedEndBlockOffset);
            return updated;
        }

        WriteWord(updated, 0, checked((uint)((long)ReadWord(zone, 0) + delta)));
        // Range verification calculates the actual allocation, including alignment between records.
        WriteWord(updated, blockSizeField, 0x20000000);
        var after = WaWStringReferences.Create(updated, false, [], collectAssetRanges: true);
        if (after.VerifiedAssetCount != before.VerifiedAssetCount)
            throw new InvalidDataException("Could not verify every asset range in the edited zone.");

        var moved = new List<(int Start, int End)>();
        for (int i = 0; i < before.AssetRanges.Count; i++)
        {
            var oldRange = before.AssetRanges[i];
            var newRange = after.AssetRanges[i];
            int oldStart = oldRange.BlockStartOffset;
            int newStart = newRange.BlockStartOffset;
            if (oldRange.TypeId == (uint)CoD5AssetTypePS3.rawfile)
            {
                if (oldStart != newStart)
                    moved.Add((oldStart, oldRange.BlockEndOffset));
                else if (newRange.BlockEndOffset < oldRange.BlockEndOffset)
                    moved.Add((newRange.BlockEndOffset - 1, oldRange.BlockEndOffset));
            }
            else
            {
                // StringTable is the only supported body that aligns before its first block 4 byte.
                bool stableStart = oldStart == newStart ||
                    (oldRange.TypeId == (uint)CoD5AssetTypePS3.stringtable && (oldStart + 3) / 4 == (newStart + 3) / 4);
                if (!stableStart || oldRange.BlockEndOffset != newRange.BlockEndOffset)
                    throw new InvalidDataException($"This resize would relocate the block 4 data for asset record {i + 1}. " +
                        "Use existing space or transfer trailing padding between nearby raw files.");
            }
        }

        if (moved.Count > 0)
        {
            // Packed references are big-endian block-4 offsets plus one. Refuse
            // possible references into moved rawfile data. Rawfile payload bytes
            // are opaque to the asset loader and cannot contain its pointers.
            int raw = 0;
            for (int i = 0; i <= zone.Length - 4; i++)
            {
                while (raw < rawFiles.Count && i > rawFiles[raw].DataOffset + rawFiles[raw].DataSize)
                    raw++;
                if (raw < rawFiles.Count && i >= rawFiles[raw].DataOffset &&
                    i <= rawFiles[raw].DataOffset + rawFiles[raw].DataSize - 3)
                {
                    i = rawFiles[raw].DataOffset + rawFiles[raw].DataSize - 3;
                    continue;
                }
                if ((zone[i] & 0xE0) != 0x80)
                    continue;
                int offset = (int)(ReadWord(zone, i) - 0x80000001);
                foreach (var (start, end) in moved)
                    if (offset >= start && offset < end)
                        throw new InvalidDataException($"This resize may move bytes referenced by a packed pointer at zone offset 0x{i:X}.");
            }
        }

        WriteWord(updated, blockSizeField, (uint)after.VerifiedEndBlockOffset);
        return updated;
    }

    private static uint ReadWord(byte[] data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
    private static void WriteWord(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
