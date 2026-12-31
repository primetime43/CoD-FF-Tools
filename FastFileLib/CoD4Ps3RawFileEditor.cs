namespace FastFileLib;

/// <summary>Verified edits for PS3 CoD4 inline patches with an empty raw file footer.</summary>
public static class CoD4Ps3RawFileEditor
{
    internal static void MarkResizable(byte[] zone, ZoneAssetEntry[] entries)
    {
        int header = FastFileConstants.GetZoneHeaderSize(GameVersion.CoD4, false, false, false);
        if (entries.Length < 2 || !entries[^1].IsZoneFooter || entries[0].PoolOffset != header ||
            FastFileConstants.ReadUInt32BigEndian(zone, 4) != 0 ||
            FastFileConstants.ReadUInt32BigEndian(zone, 0x10) != 0 ||
            FastFileConstants.ReadUInt32BigEndian(zone, 0x14) != 0 ||
            FastFileConstants.ReadUInt32BigEndian(zone, header - 16) != 0 ||
            FastFileConstants.ReadUInt32BigEndian(zone, header - 12) is not (0 or uint.MaxValue) ||
            FastFileConstants.ReadUInt32BigEndian(zone, header - 8) != entries.Length ||
            FastFileConstants.ReadUInt32BigEndian(zone, header - 4) != uint.MaxValue)
            return;

        int first = header + entries.Length * ZoneAssetPool.RecordSize;
        int end = first;
        bool hasText = false;
        foreach (var entry in entries)
        {
            if (entry.Level != AssetParseLevel.Full || entry.Order != AssetRecordOrder.TypeFirst ||
                entry.Body is not { } body || body.StartOffset != end)
                return;
            if (entry.TypeName == "localize")
                hasText = true;
            else if (entry.TypeName != "rawfile" || hasText && !entry.IsZoneFooter ||
                body.Name?.EndsWith(".bik", StringComparison.OrdinalIgnoreCase) == true)
                return;
            end = body.EndOffset;
        }

        // The observed modified patch counts XAssetList and sets block 4 to the file
        // end before padding. ZoneBuilder counts from the pool and excludes the footer from block 4.
        uint block = FastFileConstants.ReadUInt32BigEndian(zone, FastFileConstants.BlockSizeLargeOffset);
        bool patch = !hasText && block == end && WaWZoneAssetList.MatchesPayload(zone, header, end, false);
        bool built = block == entries[^1].Body!.StartOffset - first &&
            FastFileConstants.ReadUInt32BigEndian(zone, 0) == end - header &&
            !zone.AsSpan(end).ContainsAnyExcept((byte)0);
        if (!patch && !built) return;

        foreach (var entry in entries)
            if (entry.TypeName == "rawfile" && entry.Editable)
                entries[entry.Index] = entry with { Body = entry.Body! with { CanResizeRawFile = true } };
    }

    private static ZoneAssetCatalog Read(byte[] zone) =>
        ZoneAssetCatalog.FromZone(zone, GameVersion.CoD4, false, false, false);

    public static int Save(byte[] source, string zonePath, string? fastFilePath,
        IReadOnlyDictionary<int, byte[]> replacements, IReadOnlyDictionary<int, string>? localized = null)
    {
        var before = Read(source);
        if (!before.HasResizableRawFiles || replacements.Keys.Any(offset => !before.CanResizeRawFile(offset)))
            throw new InvalidDataException("CoD4 PS3 resizing requires a complete inline raw file patch with a verified footer and sizes.");
        if (replacements.Values.Any(bytes => bytes.Length > RawFileScanner.MaxRawFileSize))
            throw new InvalidDataException("The replacement exceeds the raw file size limit.");

        var files = before.Entries.Where(e => replacements.ContainsKey(e.Body!.StartOffset))
            .Select(e => RawFileScanner.ReadBody(source, e.Body!, GameVersion.CoD4, false)
                ?? throw new InvalidDataException($"Invalid raw file at record {e.Index + 1}.")).ToArray();
        byte[] data = source;
        if (localized is { Count: > 0 })
        {
            data = (byte[])source.Clone();
            WaWFixedLayoutSave.ApplyInlineText(source, data, Platform.PS3,
                before.Entries.ToDictionary(e => e.Body!.StartOffset), localized, canResize: false, shrinkLocalizedText: false);
        }
        var updated = InlineRawFileResize.ResizeTail(data, replacements, files, false);
        return VerifiedZoneSave.Save(GameVersion.CoD4, updated, zonePath, fastFilePath, Platform.PS3, false, null,
            reopened => InlineRawFileResize.VerifyTail(before, Read(reopened), source, reopened, replacements, false, GameVersion.CoD4));
    }
}
