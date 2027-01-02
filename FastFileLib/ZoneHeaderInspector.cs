namespace FastFileLib;

public enum ZoneFieldSeverity { Section, Normal, Good, Warning, Critical }

public sealed class ZoneHeaderField
{
    // Name preserves the field keys used by ffcli zoneheader --json.
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Value { get; init; } = "";
    public string Decimal { get; init; } = "";
    public string Hex { get; init; } = "";
    public int ByteOffset { get; init; } = -1;
    public string Offset { get; init; } = "";
    public string Meaning { get; init; } = "";
    public string Status { get; init; } = "";
    public ZoneFieldSeverity Severity { get; init; }
}

/// <summary>A contiguous range in the decompressed zone. End is exclusive.</summary>
public sealed record ZoneByteSection(string Name, int Start, int End);

public sealed class ZoneHeaderReport
{
    public string Headline { get; set; } = "";
    public string Health { get; set; } = "";
    public ZoneFieldSeverity OverallSeverity { get; set; } = ZoneFieldSeverity.Normal;
    public List<ZoneHeaderField> Fields { get; } = [];
    public List<ZoneByteSection> Sections { get; } = [];
    // Keep the exact stored order alongside the decoded fields without retaining the whole zone.
    public ReadOnlyMemory<byte> HeaderBytes { get; internal set; }
}

/// <summary>Reads XFile and XAssetList words from the decompressed zone for the editor and CLI.</summary>
public static class ZoneHeaderInspector
{
    private static readonly string[] BlockDescriptions =
    [
        "Temporary workspace while loading assets.",
        "Memory reserved for the physical data pool.",
        "Space reserved for data created at load time.",
        "Memory reserved for the virtual data pool.",
        "Large allocations for asset data.",
        "Space reserved for callback and streaming data.",
        "Vertex buffer allocation.",
        "Index buffer allocation."
    ];

    private static readonly string[] WaWDescriptions =
    [
        "Peak space for asset headers and other temporary data.",
        "Space reserved for arrays the game builds while loading.",
        "First image stream, loaded after the asset data.",
        "Second image stream, loaded after the asset data.",
        "Asset table, names, strings, arrays and shared pointer slots.",
        "Image data read alongside the asset that uses it.",
        "Model vertices, world layers, audio buffers and some images."
    ];

    /// <summary>Accepts existing WaW asset walks to avoid reading assets twice in the editor.</summary>
    public static ZoneHeaderReport Build(byte[]? zoneData, GameVersion gv, bool isXbox360, bool isPC,
        bool isWii, bool isGhosts, long zoneFileLength, int? parsedAssetCount = null, WaWZoneValidation? structure = null, ZoneAssetCatalog? catalog = null)
    {
        var report = new ZoneHeaderReport();
        string game = (isGhosts ? GameVersion.Ghosts : gv) switch
        {
            GameVersion.CoD4 => "Call of Duty 4",
            GameVersion.WaW => "World at War",
            GameVersion.MW2 => "Modern Warfare 2",
            GameVersion.MW3 => "Modern Warfare 3",
            GameVersion.Ghosts => "Ghosts",
            _ => "Unknown game"
        };
        string platform = isPC ? "PC" : isWii ? "Wii" : isXbox360 ? "Xbox 360" : "PS3";
        string order = isPC ? "little-endian" : "big-endian";
        report.Headline = $"{game}   ·   {platform} ({order})   ·   {Bytes(zoneFileLength)} zone";
        if (isGhosts || gv is GameVersion.Ghosts or GameVersion.Unknown)
        {
            report.Health = "No verified header layout is available for this format.";
            return report;
        }

        var format = ZoneAssetLayout.Detect(zoneData, gv, isXbox360, isPC, isWii);
        int headerSize = format.HeaderSize;
        if (format.Is64Bit) report.Headline += "   ·   64-bit";
        report.Headline += $"   ·   {headerSize}-byte header";
        if (zoneData == null || zoneData.Length < headerSize)
        {
            report.Health = $"Truncated header. Expected {headerSize} bytes, found {zoneData?.Length ?? 0}.";
            report.OverallSeverity = ZoneFieldSeverity.Critical;
            return report;
        }

        report.HeaderBytes = zoneData[..headerSize];
        int list = format.ScriptCountOffset;
        int assetCountOffset = format.AssetCountOffset;
        uint Read(int offset) => FastFileConstants.ReadUInt32(zoneData, offset, littleEndian: isPC);
        uint assets = Read(assetCountOffset);
        uint scripts = Read(list);
        bool mw2 = gv == GameVersion.MW2 && !isPC && !isWii && !isXbox360;
        bool wawConsole = gv == GameVersion.WaW && !isPC && !isWii;
        var check = wawConsole && !isXbox360 ? structure ?? WaWPs3Validator.VerifyStructure(zoneData) : null;
        bool native = gv == GameVersion.WaW && (isPC || isWii || isXbox360);
        ZoneAssetCatalog? layout = null;
        if (native && zoneFileLength == zoneData.Length)
        {
            catalog ??= ZoneAssetCatalog.FromZone(zoneData, gv, isXbox360, isPC, isWii);
            var target = isPC ? Platform.PC : isWii ? Platform.Wii : Platform.Xbox360;
            if (catalog.MatchesNativeHeader(zoneData, target)) layout = catalog;
        }
        bool traced = layout?.HasNativeLayout == true;
        report.Headline += $"   ·   {assets:N0} assets   ·   {scripts:N0} script string slots";

        void RangeTo(string name, int endOffset)
        {
            int start = report.Sections.Count == 0 ? 0 : report.Sections[^1].End;
            if (endOffset > start)
                report.Sections.Add(new(name, start, endOffset));
        }

        void Section(string title, int endOffset)
        {
            report.Fields.Add(new() { Name = title, DisplayName = title, Severity = ZoneFieldSeverity.Section });
            RangeTo(title, endOffset);
        }

        void Add(string key, string label, int offset, string value, string meaning, string status,
            ZoneFieldSeverity severity = ZoneFieldSeverity.Normal, bool pointer = false)
        {
            ulong word = pointer ? format.ReadPointer(zoneData, offset, isPC) : Read(offset);
            report.Fields.Add(new()
            {
                Name = key, DisplayName = label, ByteOffset = offset, Offset = $"0x{offset:X2}", Value = value,
                Decimal = word.ToString("N0"), Hex = pointer && format.Is64Bit ? $"0x{word:X16}" : $"0x{word:X8}", Meaning = meaning,
                Status = status, Severity = severity
            });
        }

        Section("Zone size", 8);
        uint size = Read(0);
        long end = (long)size + list;
        string meaning = check == null && !traced && !mw2 ? "Payload size declared by the zone header." :
            $"Starts after the {list}-byte XFile header and includes the 16-byte asset list header. End at 0x{end:X}.";
        var sizeIssue = check?.Issues.FirstOrDefault(i => i.Code is "zone-length" or "zone-size-layout" or "zone-size-legacy" or "stream-length");
        var sizeStatus = (Text: "Declared only", Severity: ZoneFieldSeverity.Normal);
        bool padding = false;
        if (mw2 && size < 16)
            sizeStatus = ("Payload cannot hold the asset list", ZoneFieldSeverity.Critical);
        else if (size == 0)
            sizeStatus = ("Empty payload", ZoneFieldSeverity.Critical);
        else if (size > zoneFileLength || (check != null || native || mw2) && end > zoneFileLength)
            sizeStatus = ("Extends beyond the zone", ZoneFieldSeverity.Critical);
        else if (mw2 && zoneFileLength == zoneData.Length)
        {
            long extra = zoneFileLength - end;
            padding = extra > 0 && extra < FastFileConstants.BlockSize &&
                zoneData.Length % FastFileConstants.BlockSize == 0 &&
                !zoneData.AsSpan((int)end).ContainsAnyExcept((byte)0);
            sizeStatus = extra == 0 || padding
                ? (padding ? $"{extra:N0} B of zero padding" : "Matches zone length", ZoneFieldSeverity.Good)
                : ($"{extra:N0} unexplained trailing bytes", ZoneFieldSeverity.Warning);
        }
        else if (sizeIssue != null)
            sizeStatus = (sizeIssue.Message, Severity(sizeIssue));
        else if (traced || check is { AssetDataEnd: > 0 } && check.VerifiedAssets == assets)
        {
            long extra = zoneFileLength - end;
            padding = extra > 0 && (traced || extra <= FastFileConstants.BlockSize && zoneFileLength == zoneData.Length &&
                zoneData.Length % FastFileConstants.BlockSize == 0 && !zoneData.AsSpan((int)end).ContainsAnyExcept((byte)0));
            sizeStatus = (extra == 0 ? "Matches zone length" : padding ? $"Verified · {extra:N0} B of zero padding" :
                $"Verified · {extra:N0} trailing bytes", ZoneFieldSeverity.Good);
        }
        Add("ZoneSize", "Payload", 0, Bytes(size), meaning, sizeStatus.Text, sizeStatus.Severity);
        uint external = Read(4);
        Add("ExternalSize", "External data", 4, Bytes(external), "Space declared for external resources.",
            external == 0 ? "None declared" : "Declared only");

        bool located = ZoneAssetPool.TryLocate(zoneData, gv, isXbox360, isPC, isWii, out int strings, out int table);
        bool standardIw4 = mw2 && located && assets > 0 && end >= table + (long)assets * format.RecordSize &&
            end <= zoneData.Length && zoneFileLength == zoneData.Length &&
            !ZoneAssetCatalog.HasExtendedMw2Header(zoneData, table, (int)assets, false);
        ZoneAssetCatalog.Iw4Coverage? iw4 = null;
        if (standardIw4)
            iw4 = catalog?.GetIw4Coverage(zoneData) ??
                ZoneAssetCatalog.FromTable(zoneData, table, (int)assets, gv, false, false, false).GetIw4Coverage(zoneData);

        Section("Memory blocks", list);
        for (int offset = 8, index = 0; offset < list; offset += 4, index++)
        {
            uint declared = Read(offset);
            var block = check?.Blocks.ElementAtOrDefault(index);
            var key = (ZoneStreamBlock)index;
            string label = check == null ? key.ToString() : WaWZoneStreams.Purposes[index];
            string description = check == null ? BlockDescriptions[index] : WaWDescriptions[index];
            var (status, severity) = BlockStatus(block, check, index, declared);
            if (key == ZoneStreamBlock.Physical && iw4 is { Error: null, StoppedAtType: null } && iw4.EndOffset == end)
            {
                description = "Estimated from PS3 images, world layers, model buffers and loaded sound data with memory alignment.";
                (status, severity) = iw4.PhysicalBytes == declared
                    ? ("Matches allocation walk", ZoneFieldSeverity.Good)
                    : ($"Walk accounts for {iw4.PhysicalBytes:N0} bytes", ZoneFieldSeverity.Warning);
            }
            if (native && (index == 4 || isWii && index == 7))
            {
                label = index == 4 ? "Assets and strings" : "Collision";
                description = index == 4 ? WaWDescriptions[4] :
                    "Collision arrays including brush sides, vertices, triangle indices and partitions.";
                if (traced)
                    (status, severity) = (declared == 0 ? "Unused" : "Matches required size", ZoneFieldSeverity.Good);
            }
            Add("BlockSize" + key, $"{index}  ·  {label}", offset, Bytes(declared), description, status, severity);
        }

        Section("Asset list", headerSize);
        if (located)
        {
            RangeTo("Script string pointers", strings);
            RangeTo("Script strings", table);
            int dataStart = table + (int)assets * format.RecordSize;
            RangeTo("Asset table", dataStart);
            if (standardIw4)
            {
                if (iw4 is { Error: null } && iw4.EndOffset <= end)
                    RangeTo("Walked asset data", iw4.EndOffset);
                RangeTo("Unverified payload", (int)end);
                RangeTo(padding ? "Zero padding" : "Trailing bytes", zoneData.Length);
            }
            if (traced)
            {
                RangeTo("Asset data", (int)end);
                RangeTo("Zero padding", zoneData.Length);
            }
            // Memory allocations are not file ranges. Only split off the delayed streams
            // when the walked asset end and both stream sizes agree with the XFile boundary.
            if (check is { Header: { } header } && check.VerifiedAssets == assets &&
                check.AssetDataEnd >= dataStart && end <= zoneData.Length &&
                (long)check.AssetDataEnd + header.BlockSizes[2] + header.BlockSizes[3] == end &&
                !check.Issues.Any(i => i.Code is "stream-block-allocation" or "stream-image-unknown"))
            {
                RangeTo("Asset data", check.AssetDataEnd);
                RangeTo("Delayed images 2", check.AssetDataEnd + (int)header.BlockSizes[2]);
                RangeTo("Delayed images 3", (int)end);
                RangeTo(padding ? "Zero padding" : "Trailing bytes", zoneData.Length);
            }
        }
        RangeTo("Zone data", zoneData.Length);
        bool impossible = (ulong)scripts * (ulong)format.PointerSize + (ulong)assets * (ulong)format.RecordSize > (ulong)(zoneData.Length - headerSize);
        Add("ScriptStringCount", "Script string slots", list, scripts.ToString("N0"),
            "Entries in the script and tag string table, including empty slots.",
            located ? "Table read" : "Declared only", located ? ZoneFieldSeverity.Good : ZoneFieldSeverity.Normal);
        AddPointer("ScriptStringsPtr", "Script strings", list + format.PointerSize, scripts, "script string table");

        var countStatus = (Text: "Declared only", Severity: ZoneFieldSeverity.Normal);
        if (impossible)
            countStatus = ("Tables exceed the zone length", ZoneFieldSeverity.Critical);
        else if (mw2 && located && table + (long)assets * format.RecordSize > end)
            countStatus = ("Asset table exceeds the declared payload", ZoneFieldSeverity.Critical);
        else if ((wawConsole || mw2 || format.IsMw2Pc64) && !located)
            countStatus = ("Could not read the tables", ZoneFieldSeverity.Warning);
        else if (check != null)
            countStatus = ($"{check.VerifiedAssets:N0} of {assets:N0} records read",
                check.VerifiedAssets == assets && check.AssetDataEnd > 0 ? ZoneFieldSeverity.Good : ZoneFieldSeverity.Warning);
        else if (traced)
            countStatus = ($"{assets:N0} of {assets:N0} records read", ZoneFieldSeverity.Good);
        else if (iw4?.Error is { } error)
            countStatus = (error, ZoneFieldSeverity.Critical);
        else if (iw4?.StoppedAtType is { } stopped)
            countStatus = ($"Walk stopped at #{iw4.StoppedAtIndex} ({stopped})", ZoneFieldSeverity.Warning);
        else if (iw4 != null)
            countStatus = iw4.EndOffset == end
                ? ("Walk reached the declared end", ZoneFieldSeverity.Good)
                : ($"Walk ended at 0x{iw4.EndOffset:X}, expected 0x{end:X}", ZoneFieldSeverity.Critical);
        else if (parsedAssetCount is int parsed)
            countStatus = (parsed == assets ? "Matches asset pool" : $"Pool contains {parsed:N0} records",
                parsed == assets ? ZoneFieldSeverity.Good : ZoneFieldSeverity.Warning);
        else if (located)
            countStatus = ("Table read", ZoneFieldSeverity.Good);
        Add("AssetCount", "Asset count", assetCountOffset, assets.ToString("N0"),
            located ? $"Table at 0x{table:X}. Asset data starts at 0x{table + (long)assets * format.RecordSize:X}." :
                "Number of records in the asset table.", countStatus.Text, countStatus.Severity);
        AddPointer("AssetsPtr", "Asset table", assetCountOffset + format.PointerSize, assets, "asset table");

        Summarize(report, check);
        if (iw4 != null && report.OverallSeverity == ZoneFieldSeverity.Normal)
        {
            if (iw4.PoolBlockOffset is int pool)
            {
                report.Health = $"Walked {assets:N0} pool slots to 0x{end:X}. LARGE pool at 0x{pool:X}, {iw4.ResolvedAliases:N0} aliases bound. PHYSICAL size matches.";
                if (iw4.ReplayedLargeBytes is int bytes)
                    report.Health += $" LARGE replay matched {bytes:N0} bytes with {iw4.LargeDirect:N0} direct references.";
                else if (iw4.LargePrefixEnd is int prefixEnd)
                    report.Health += $" LARGE prefix ends at 0x{prefixEnd:X} with {iw4.LargeDirect:N0} direct references.";
                report.Health += " Other block sizes remain unverified.";
                report.OverallSeverity = ZoneFieldSeverity.Good;
            }
            else
            {
                report.Health = "Could not establish the asset pool range in the declared LARGE block.";
                report.OverallSeverity = ZoneFieldSeverity.Warning;
            }
        }
        if (layout?.NativeLayoutIssue is { } issue && report.OverallSeverity == ZoneFieldSeverity.Normal)
        {
            report.Health = $"Memory layout unverified. {issue}";
            report.OverallSeverity = ZoneFieldSeverity.Warning;
        }
        if (traced && report.OverallSeverity == ZoneFieldSeverity.Normal)
        {
            string blocks = isWii ? "Blocks 4 and 7 checked" : "Block 4 checked";
            report.Health = $"Zone size verified   ·   {blocks}   ·   {assets:N0} asset records read";
            report.OverallSeverity = ZoneFieldSeverity.Good;
        }
        return report;

        void AddPointer(string key, string label, int offset, uint count, string tableName)
        {
            ulong word = format.ReadPointer(zoneData, offset, isPC);
            bool inline = word == format.Inline;
            bool empty = word == 0 && count == 0;
            Add(key, label, offset, inline ? "Inline" : word == 0 ? "Null" : $"0x{word:X8}",
                inline ? $"The {tableName} is stored in this zone." : $"Pointer to the {tableName}.",
                inline ? "Inline marker" : empty ? "Empty table" : "Unexpected pointer",
                inline || empty ? ZoneFieldSeverity.Good : wawConsole ? ZoneFieldSeverity.Critical : ZoneFieldSeverity.Warning, pointer: true);
        }
    }

    private static (string, ZoneFieldSeverity) BlockStatus(WaWBlockUsage? block, WaWZoneValidation? check,
        int index, uint declared)
    {
        if (check == null)
            return ("Declared only", ZoneFieldSeverity.Normal);
        if (check.Issues.Any(i => i.Code == "block-size" && i.ZoneOffset == 8 + index * 4))
            return ("Exceeds address space", ZoneFieldSeverity.Critical);
        if (index == 4 && check.UsesWholeZoneBlock4)
            return ($"Includes headers · {check.DeclaredBlock4 - check.VerifiedBlock4:N0} bytes extra", ZoneFieldSeverity.Warning);
        if (index == 4 && check.UsesLegacyAllocation)
            return ("Legacy allocation", ZoneFieldSeverity.Warning);
        if (index == 4 && check.Issues.Any(i => i.Code == "block4-start"))
            return ("Tables do not fit", ZoneFieldSeverity.Critical);
        if (block == null)
            return ("Unchecked", ZoneFieldSeverity.Normal);
        long spare = declared - block.RequiredBytes;
        if (spare < 0)
            return ($"Short by {-spare:N0} bytes", ZoneFieldSeverity.Critical);
        if (!block.Complete)
            return ("Partial read", ZoneFieldSeverity.Normal);
        if (spare == 0)
            return (declared == 0 ? "Unused" : "Matches required size", ZoneFieldSeverity.Good);
        if (index is 2 or 3 or 4)
            return ($"Expected {block.RequiredBytes:N0} bytes", ZoneFieldSeverity.Critical);
        return ($"{spare:N0} bytes spare", ZoneFieldSeverity.Good);
    }

    private static void Summarize(ZoneHeaderReport report, WaWZoneValidation? check)
    {
        var issue = check?.Issues.MaxBy(i => i.Severity);
        var flagged = report.Fields.Where(f => f.Severity >= ZoneFieldSeverity.Warning)
            .OrderByDescending(f => f.Severity).FirstOrDefault();
        if (issue != null || flagged != null)
        {
            report.OverallSeverity = issue?.Severity == WaWValidationSeverity.Error || flagged?.Severity == ZoneFieldSeverity.Critical
                ? ZoneFieldSeverity.Critical : ZoneFieldSeverity.Warning;
            report.Health = issue != null && (flagged == null || Severity(issue) >= flagged.Severity)
                ? issue.Message : $"{flagged!.DisplayName} — {flagged.Status}";
        }
        else if (check != null && check.Blocks.Count == 7 && check.Blocks.All(b => b.Complete))
        {
            report.OverallSeverity = ZoneFieldSeverity.Good;
            report.Health = $"Zone size verified   ·   7 memory blocks checked   ·   {check.VerifiedAssets:N0} asset records read";
        }
        else
            report.Health = "Header fields only. Memory requirements have not been verified for this layout.";
    }

    private static ZoneFieldSeverity Severity(WaWValidationIssue issue) =>
        issue.Severity == WaWValidationSeverity.Error ? ZoneFieldSeverity.Critical : ZoneFieldSeverity.Warning;

    private static string Bytes(long bytes) => bytes switch
    {
        >= 1024 * 1024 * 1024 => $"{bytes / 1073741824d:0.##} GiB",
        >= 1024 * 1024 => $"{bytes / 1048576d:0.##} MiB",
        >= 1024 => $"{bytes / 1024d:0.##} KiB",
        _ => $"{bytes:N0} B"
    };
}
