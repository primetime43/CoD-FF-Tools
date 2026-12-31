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
            delta = checked(delta + length - file.DataSize);
            resize |= length != file.DataSize;
        }

        uint declaredSize = FastFileConstants.ReadUInt32BigEndian(zone, blockSizeField);
        int countField = FastFileConstants.GetAssetCountOffset(GameVersion.WaW, false, false);
        if (resize && (before.VerifiedAssetCount != FastFileConstants.ReadUInt32BigEndian(zone, countField) ||
            (before.VerifiedEndBlockOffset != declaredSize && !before.HasLegacyRawAllocation)))
            throw new InvalidDataException("Resizing requires verified ranges for every asset and a matching block 4 size.");

        WaWBlock4Relocation? relocation = null;
        if (resize)
            relocation = WaWBlock4Relocation.Prepare(zone, replacements, out zone);
        int? blockSize = relocation?.RequiredSize;
        if (blockSize == null && before.HasLegacyRawAllocation)
            blockSize = before.VerifiedEndBlockOffset;
        var updated = InlineRawFileResize.Splice(zone, replacements, edits, delta, blockSize);
        relocation?.VerifyResult(before, updated);
        return updated;
    }
}
