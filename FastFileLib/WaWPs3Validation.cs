using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

public enum WaWValidationStatus { Passed, Incomplete, Failed }
public enum WaWValidationSeverity { Warning, Incomplete, Error }
public enum WaWDependencyStatus { Resolved, Unverified, Missing }

public sealed record WaWValidationIssue(string Code, WaWValidationSeverity Severity, string Message,
    int? ZoneOffset = null, uint? Pointer = null)
{
    public string? RequiredScript { get; init; }
    public string? ScriptName { get; init; }
    public string? SourceFile { get; init; }
    public int? Line { get; init; }
    public int? Column { get; init; }
    public string? SourceLine { get; init; }
    public int? CaretColumn { get; init; }
    public string? ScriptReason { get; init; }

    public string FormatDiagnostic() => $"{Severity} · {Code} · {FormatDetail()}";

    internal string FormatDetail()
    {
        string location = ZoneOffset is int offset ? $" · Zone offset 0x{offset:X}" : "";
        if (SourceLine == null || CaretColumn is not int column || ScriptReason == null)
            return $"{Message}{location}";
        string newline = Environment.NewLine;
        return $"{Path.GetFileName(SourceFile)} / {ScriptName}({Line},{Column}){location}{newline}" +
            $"    {ScriptReason}{newline}    {SourceLine}{newline}    {new string(' ', column - 1)}^{newline}";
    }
}
public sealed record WaWZoneValidation(uint DeclaredAssets, int VerifiedAssets, int AssetDataEnd,
    uint DeclaredBlock4, int VerifiedBlock4, bool UsesLegacyAllocation, IReadOnlyList<WaWValidationIssue> Issues)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ZoneAssetCatalog Catalog { get; init; } = ZoneAssetCatalog.Empty;
    public AssetCoverage Coverage => Catalog.Total;
    public bool UsesWholeZoneBlock4 { get; init; }
    public WaWZoneHeader? Header { get; init; }
    public WaWStreamedImageSizes? StreamedImages { get; init; }
    public IReadOnlyList<WaWBlockUsage> Blocks { get; init; } = [];
    public int VerifiedAssetAliases { get; init; }
    public int VerifiedNestedAliases { get; init; }
    [JsonIgnore]
    public IReadOnlyList<WaWMaterialLink> MaterialLinks { get; init; } = [];
    public int VerifiedDirectPointers { get; init; }
}
public sealed record WaWZoneHeader(uint ZoneSize, uint ExternalSize, IReadOnlyList<uint> BlockSizes,
    uint ScriptStringCount, uint ScriptStringsPointer, uint AssetCount, uint AssetsPointer);
public sealed record WaWValidationProvider(string Path, bool StructureVerified, string? Error);
public sealed record WaWValidationDependency(WaWAssetDependency Reference, WaWDependencyStatus Status,
    IReadOnlyList<string> Providers);
/// <summary>Counts call sites and function handles across parsed input and provider scripts.</summary>
public sealed record WaWScriptLinkSummary(int ScriptTargets, int NativeNames, int Unresolved, int IndirectCalls);
public sealed record WaWPs3ValidationReport(string Input, WaWValidationStatus Status, WaWZoneValidation? Structure,
    bool? MatchesExpectedZone, int VerifiedPackedPointers, IReadOnlyList<WaWValidationProvider> Providers,
    IReadOnlyList<WaWValidationDependency> Dependencies, int ScriptAssets, bool ScriptsChecked,
    IReadOnlyList<WaWValidationIssue> Issues)
{
    /// <summary>Present for FastFiles with a verified container, absent for raw zones.</summary>
    public int? VerifiedFastFileBlocks { get; init; }
    public Platform? Platform { get; init; }
    public WaWBootReport? Boot { get; init; }
    public WaWCompanionSearch? CompanionSearch { get; init; }
    public int ParsedScripts { get; init; }
    public int ProviderScripts { get; init; }
    public WaWScriptLinkSummary? ScriptLinks { get; init; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public string ToJson() => JsonSerializer.Serialize(new { schemaVersion = 1, report = this }, JsonOptions);
}

/// <summary>Offline structural and dependency validation for World at War PS3.</summary>
public static class WaWPs3Validator
{
    public static WaWPs3ValidationReport Validate(string path, IEnumerable<string>? providers = null,
        string? expectedZone = null, bool completeLoadSet = false, string? gameFolder = null) =>
        ValidateConsole(path, providers, expectedZone, completeLoadSet, gameFolder, false);

    internal static WaWPs3ValidationReport ValidateConsole(string path, IEnumerable<string>? providers,
        string? expectedZone, bool completeLoadSet, string? gameFolder, bool xbox,
        Action<byte[], WaWZoneValidation>? capture = null)
    {
        var issues = new List<WaWValidationIssue>();
        var providerResults = new List<WaWValidationProvider>();
        var dependencies = new List<WaWValidationDependency>();
        bool? matches = null;
        int checkedPointers = 0;
        var scripts = new WaWScriptLoad();
        WaWCompanionSearch? search = null;
        int? fastFileBlocks = null;
        var (zone, error, blocks) = ReadInput(path, xbox);
        if (zone == null)
        {
            issues.Add(new(IsZone(path) ? "input" : "fastfile-container", WaWValidationSeverity.Error, error!));
            return Report(null);
        }
        fastFileBlocks = blocks;

        var structure = Inspect(zone, true, out var ranges, xbox: xbox);
        capture?.Invoke(zone, structure);
        if (xbox && !IsZone(path) && blocks == null)
            issues.Add(new("signed-container", WaWValidationSeverity.Incomplete,
                "Signed Xbox 360 container decompressed. Signature and full framing checks are unavailable."));
        issues.AddRange(structure.Issues);
        if (expectedZone != null)
        {
            try
            {
                matches = zone.AsSpan().SequenceEqual(File.ReadAllBytes(expectedZone));
                if (matches == false)
                    issues.Add(new("zone-mismatch", WaWValidationSeverity.Error,
                        "The input zone bytes differ from the expected zone."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Add(new("expected-zone", WaWValidationSeverity.Error, ex.Message));
            }
        }

        if (ranges != null)
        {
            checkedPointers = structure.VerifiedAssetAliases + structure.VerifiedNestedAliases +
                structure.VerifiedDirectPointers + CheckStringPointers(zone, ranges, structure, issues);
            scripts.Add(path, zone, ranges, provider: false);
            var external = WaWAssetDependencies.Read(ranges).ExternalReferences;
            var providerIndex = new List<(string Path, WaWAssetDependencies Index)>();
            var input = Path.GetFullPath(path);
            var manual = (providers ?? []).Select(Path.GetFullPath)
                .Where(p => !StringComparer.OrdinalIgnoreCase.Equals(p, input))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            int beforeSearch = issues.Count;
            if (gameFolder != null)
                search = WaWValidationCompanions.Find(gameFolder, input, ranges.AssetRanges, manual, issues, xbox);
            bool searchFailed = issues.Skip(beforeSearch).Any(i => i.Severity != WaWValidationSeverity.Warning);
            foreach (string provider in manual.Concat(search?.Selected ?? []))
            {
                var (providerZone, readError, _) = ReadInput(provider, xbox);
                if (providerZone == null)
                {
                    providerResults.Add(new(provider, false, readError));
                    issues.Add(new("provider-read", WaWValidationSeverity.Incomplete, $"{provider}: {readError}"));
                    continue;
                }

                var failure = CheckStructureAndStrings(providerZone, out var providerRanges, xbox: xbox);
                providerResults.Add(new(provider, failure == null, failure?.Message));
                if (failure != null)
                    issues.Add(new WaWValidationIssue("provider-structure", WaWValidationSeverity.Incomplete,
                        $"{provider}: {failure.Message}", failure.ZoneOffset, failure.Pointer) { SourceFile = provider });
                else if (providerRanges != null)
                {
                    providerIndex.Add((provider, WaWAssetDependencies.Read(providerRanges, collectReferences: false)));
                    if (scripts.Count > 0) scripts.Add(provider, providerZone, providerRanges, provider: true);
                }
            }

            bool complete = completeLoadSet && !searchFailed && structure.VerifiedAssets == structure.DeclaredAssets &&
                !issues.Any(i => i.Severity != WaWValidationSeverity.Warning && i.Code is not ("zone-mismatch" or "signed-container")) &&
                providerResults.All(provider => provider.StructureVerified);
            scripts.Check(complete, issues);
            foreach (var reference in external)
            {
                string[] found = providerIndex.Where(provider => provider.Index.Defines(reference.Target))
                    .Select(provider => provider.Path).ToArray();
                var status = found.Length > 0 ? WaWDependencyStatus.Resolved :
                    complete ? WaWDependencyStatus.Missing : WaWDependencyStatus.Unverified;
                dependencies.Add(new(reference, status, found));
            }
        }
        return Report(structure);

        WaWPs3ValidationReport Report(WaWZoneValidation? zoneResult)
        {
            var status = issues.Any(issue => issue.Severity == WaWValidationSeverity.Error) ||
                dependencies.Any(dependency => dependency.Status == WaWDependencyStatus.Missing)
                    ? WaWValidationStatus.Failed
                    : issues.Any(issue => issue.Severity == WaWValidationSeverity.Incomplete) ||
                      dependencies.Any(dependency => dependency.Status == WaWDependencyStatus.Unverified)
                        ? WaWValidationStatus.Incomplete : WaWValidationStatus.Passed;
            return new(path, status, zoneResult, matches, checkedPointers, providerResults.AsReadOnly(),
                dependencies.AsReadOnly(), scripts.Count, false, issues.OrderByDescending(issue => issue.Severity).ToArray())
            {
                Platform = xbox ? Platform.Xbox360 : Platform.PS3,
                VerifiedFastFileBlocks = fastFileBlocks,
                CompanionSearch = search,
                ParsedScripts = scripts.Parsed,
                ProviderScripts = scripts.ProviderScripts,
                ScriptLinks = scripts.Count == 0 ? null : new(scripts.Linked, scripts.Builtins, scripts.Unresolved, scripts.Indirect)
            };
        }
    }

    private static bool IsZone(string path) => Path.GetExtension(path).Equals(".zone", StringComparison.OrdinalIgnoreCase);

    internal static (byte[] Zone, WaWStringReferences References) ReadProvider(string path)
    {
        var (zone, error, _) = ReadInput(path);
        if (zone == null) throw new InvalidDataException($"{path}: {error}");
        var failure = CheckStructureAndStrings(zone, out var ranges);
        if (failure != null || ranges == null)
            throw new InvalidDataException($"{path}: {failure?.Message ?? "Missing PS3 asset metadata."}");
        return (zone, ranges);
    }

    private static WaWValidationIssue? CheckStructureAndStrings(byte[] zone, out WaWStringReferences? ranges,
        bool metadata = true, WaWBlock4Relocation? relocation = null, bool xbox = false)
    {
        var structure = Inspect(zone, metadata, out ranges, relocation, xbox);
        var issues = structure.Issues.ToList();
        if (ranges != null) CheckStringPointers(zone, ranges, structure, issues);
        return issues.Where(issue => issue.Severity != WaWValidationSeverity.Warning).MaxBy(issue => issue.Severity);
    }

    private static (byte[]? Zone, string? Error, int? Blocks) ReadInput(string path, bool xbox = false)
    {
        try
        {
            if (IsZone(path))
                return (File.ReadAllBytes(path), null, null);
            if (xbox)
            {
                var info = FastFileInfo.FromFile(path);
                if (info.GameVersion != GameVersion.WaW || info.Platform != "Xbox 360")
                    return (null, "Expected a WaW Xbox 360 FastFile.", null);
                if (info.IsSigned)
                {
                    var (data, error) = WaWDependencyFiles.TryReadZone(path, Platform.Xbox360);
                    return (data, error, null);
                }
                if (info.IsWaWXbox360SingleStream)
                {
                    using var stream = File.OpenRead(path);
                    stream.Position = 12;
                    using var output = new MemoryStream();
                    int count = WaWConsoleZlib.Decompress(stream, output);
                    return (output.ToArray(), null, count);
                }
            }
            var zone = WaWPs3FastFileReader.ReadZone(path, out int blocks);
            return (zone, null, blocks);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return (null, ex.Message, null);
        }
    }

    public static WaWZoneValidation VerifyStructure(byte[] zone) => Inspect(zone, false, out _);

    /// <summary>Collect asset metadata and the matching memory measurements in one walk.</summary>
    public static WaWZoneValidation VerifyStructure(byte[] zone, out WaWStringReferences? references) =>
        Inspect(zone, true, out references);

    internal static WaWStringReferences InspectForResize(byte[] zone, WaWBlock4Relocation? relocation = null)
    {
        var failure = CheckStructureAndStrings(zone, out var ranges, metadata: false, relocation);
        if (failure != null)
            throw new InvalidDataException($"Cannot resize this zone. {failure.Message}");
        if (ranges == null)
            throw new InvalidDataException("Resizing requires a complete PS3 asset walk.");
        return ranges;
    }

    private static WaWZoneValidation Inspect(byte[] zone, bool metadata, out WaWStringReferences? ranges,
        WaWBlock4Relocation? relocation = null, bool xbox = false)
    {
        const int xFileSize = 0x24;
        const uint maxBlockSize = 0x20000000;
        ranges = null;
        var issues = new List<WaWValidationIssue>();
        if (zone.Length < FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, false))
        {
            issues.Add(new("header-short", WaWValidationSeverity.Error, "The zone header is incomplete."));
            return new(0, 0, 0, 0, 0, false, issues.AsReadOnly());
        }

        // The PS3 controller passes seven XFile block sizes to DB_AllocZoneMemoryBlocks,
        // then initializes its stream cursors before reading the XAssetList.
        var sizes = new uint[7];
        var streams = new WaWZoneStreams(sizes, issues, metadata)
            { Relocation = relocation, ExternalStringUses = xbox ? [] : null };
        for (int index = 0; index < sizes.Length; index++)
            sizes[index] = ReadWord(zone, 8 + index * sizeof(uint));
        var header = new WaWZoneHeader(ReadWord(zone, 0), ReadWord(zone, 4), Array.AsReadOnly(sizes),
            ReadWord(zone, xFileSize), ReadWord(zone, xFileSize + 4),
            ReadWord(zone, xFileSize + 8), ReadWord(zone, xFileSize + 12));
        uint declared = header.AssetCount;
        uint block = sizes[4];
        ulong declaredEnd = (ulong)header.ZoneSize + xFileSize;
        if (declaredEnd > (ulong)zone.Length)
            issues.Add(new("zone-length", WaWValidationSeverity.Error, "The zone is shorter than its declared XFile size."));
        for (int index = 0; index < sizes.Length; index++)
            if (sizes[index] > maxBlockSize)
                issues.Add(new("block-size", WaWValidationSeverity.Error,
                    $"XFile block {index} declares 0x{sizes[index]:X} bytes, beyond the 29-bit stream offset space.",
                    8 + index * sizeof(uint)));
        int pool = 0;
        string console = xbox ? "Xbox 360" : "PS3";
        if (FastFileInfo.IsZoneDataPC(zone) || FastFileInfo.IsZoneDataWii(zone) ||
            (!xbox && FastFileInfo.IsZoneDataXbox360(zone)) || (xbox && sizes[0] == CoD5Definition.MemAlloc1Value))
            issues.Add(new("platform", WaWValidationSeverity.Error, $"Expected a World at War {console} zone."));
        else if (!WaWZoneAssetList.TryLocate(zone, xbox, out _, out pool))
            issues.Add(new("asset-table", WaWValidationSeverity.Error, $"Could not read the {console} script strings and asset table."));
        else
        {
            streams.Allocate(0, 0x10, 4, xFileSize);
            ranges = xbox ? WaWStringReferences.ReadXboxForValidation(zone, streams, metadata, issues) :
                WaWStringReferences.ReadForValidation(zone, metadata, streams);
            if (ranges.VerifiedEndOffset == 0)
                issues.Add(new("block4-start", WaWValidationSeverity.Error,
                    "The script strings and asset table do not fit the declared block 4 allocation.", pool));
            else if (ranges.VerifiedAssetCount != declared)
            {
                int next = ranges.VerifiedAssetCount;
                uint id = ReadWord(zone, pool + next * ZoneAssetPool.RecordSize);
                var type = (CoD5AssetTypePS3)(xbox ? WaWStringReferences.XboxReaderType(id) : id);
                string label = xbox ? ((CoD5AssetTypeXbox360)id).ToString() : type.ToString();
                int start = ranges.VerifiedEndOffset;
                string record = $"Record {next + 1}/{declared} ({label}), block 4 cursor 0x{ranges.VerifiedEndBlockOffset:X}";
                if (type == CoD5AssetTypePS3.rawfile)
                {
                    bool read = RawFileScanner.TryReadWaWRawFile(zone, start, out _, out _, out _, out var failure);
                    issues.Add(new("rawfile-read", read || failure != null ? WaWValidationSeverity.Error : WaWValidationSeverity.Incomplete,
                        $"{record}. " + (read ? "The name and payload exceed the block 4 allocation." :
                            failure ?? "The rawfile layout is unsupported."), start));
                }
                else if (!xbox && type is (CoD5AssetTypePS3.ui_map or CoD5AssetTypePS3.aitype or CoD5AssetTypePS3.mptype
                    or CoD5AssetTypePS3.character or CoD5AssetTypePS3.xmodelalias))
                    issues.Add(new("asset-no-loader", WaWValidationSeverity.Incomplete,
                        $"{record}. The PS3 asset dispatcher has no standalone loader for this ID. " +
                        "Stopped before assigning bytes to this or later records.", pool + next * ZoneAssetPool.RecordSize));
                else if (ranges.ReadFailure is { } readFailure)
                    issues.Add(new("asset-read", WaWValidationSeverity.Error,
                        $"{record}. {readFailure.Message}", readFailure.Offset));
                else if (type == CoD5AssetTypePS3.localize)
                    issues.Add(new("asset-read", WaWValidationSeverity.Error,
                        $"{record}. Could not read the asset within the available zone and block 4 allocation.", start));
                else
                    issues.Add(new("asset-range-unverified", WaWValidationSeverity.Incomplete,
                        $"{record}. The reader could not verify this layout. Stopped before reading subsequent records.", start));
            }
            else if (ranges.UsesWholeZoneBlock4)
                issues.Add(new("block4-whole-zone", WaWValidationSeverity.Warning,
                    $"Block 4 includes the entire unpadded zone (0x{block:X}). The asset table, names and payloads " +
                    $"require 0x{ranges.VerifiedEndBlockOffset:X} bytes. The zone and rawfile headers account for " +
                    $"the extra {block - ranges.VerifiedEndBlockOffset:N0} bytes.", FastFileConstants.BlockSizeLargeOffset));
            else if (ranges.HasLegacyRawAllocation)
                issues.Add(new("block4-legacy", WaWValidationSeverity.Warning,
                    "The zone uses the recognized legacy rawfile allocation layout."));
            else if (ranges.VerifiedEndBlockOffset != block)
                issues.Add(new("block4-end", WaWValidationSeverity.Error,
                    $"Block 4 ends at 0x{ranges.VerifiedEndBlockOffset:X}, and its header declares 0x{block:X}."));
            if (ranges.VerifiedEndOffset != 0 && ranges.VerifiedAssetCount == declared)
            {
                if (xbox && (sizes[2] != 0 || sizes[3] != 0))
                    issues.Add(new("stream-image-unknown", WaWValidationSeverity.Incomplete,
                        "The Xbox 360 allocation for blocks 2 and 3 cannot be verified with the PS3 delayed image layout."));
                if (!xbox && ranges.StreamSizes is { } images)
                {
                    if (images.UnknownDescriptorOffset is int unknown)
                        issues.Add(new("stream-image-unknown", WaWValidationSeverity.Incomplete,
                            "Could not size this streamed image. Delayed reads are only partially verified.", unknown));
                    CheckStream(2, images.Block2);
                    CheckStream(3, images.Block3);

                    void CheckStream(int index, long used)
                    {
                        if (used > sizes[index] || (images.UnknownDescriptorOffset == null && used != sizes[index]))
                            issues.Add(new("stream-block-allocation", WaWValidationSeverity.Error,
                                $"Delayed image reads require 0x{used:X} bytes in block {index}. XFile declares 0x{sizes[index]:X}.",
                                8 + index * sizeof(uint)));
                    }
                }
                ulong assetAndStreamEnd = (ulong)ranges.VerifiedEndOffset + (xbox ? 0UL : (ulong)sizes[2] + sizes[3]);
                if (xbox && assetAndStreamEnd == declaredEnd && declaredEnd < (ulong)zone.Length &&
                    zone.AsSpan((int)declaredEnd).ContainsAnyExcept((byte)0))
                    issues.Add(new("zone-padding", WaWValidationSeverity.Error, "Unexpected data follows the Xbox 360 zone.", (int)declaredEnd));
                if (assetAndStreamEnd != declaredEnd)
                {
                    bool legacySize = !xbox && assetAndStreamEnd == declaredEnd + 0x10 && header.ScriptStringCount == 0 &&
                        sizes[2] == 0 && sizes[3] == 0 && ranges.AssetRanges.Count > 0 &&
                        ranges.AssetRanges.All(asset => asset.TypeId is (uint)CoD5AssetTypePS3.rawfile or (uint)CoD5AssetTypePS3.localize) &&
                        RawFileScanner.TryReadWaWRawFile(zone, ranges.AssetRanges[^1].StartOffset, out _, out _, out int footerLength) &&
                        footerLength == 0;
                    issues.Add(legacySize
                        ? new("zone-size-legacy", WaWValidationSeverity.Warning,
                            "This rawfile-only build uses the legacy XFile size that excludes the entire 52-byte header.", 0)
                        : new("zone-size-layout", WaWValidationSeverity.Error,
                            $"XFile declares zone end 0x{declaredEnd:X}, and the asset bodies and streamed data end at 0x{assetAndStreamEnd:X}.", 0));
                }
                if (assetAndStreamEnd > (ulong)zone.Length)
                    issues.Add(new("stream-length", WaWValidationSeverity.Error,
                        "The streamed data declared after the asset bodies exceeds the available zone bytes.", ranges.VerifiedEndOffset));
            }
        }
        return new(declared, ranges?.VerifiedAssetCount ?? 0, ranges?.VerifiedEndOffset ?? 0, block,
            ranges?.VerifiedEndBlockOffset ?? 0, ranges?.HasLegacyRawAllocation ?? false, issues.AsReadOnly())
        {
            Catalog = ranges == null ? ZoneAssetCatalog.Empty :
                ZoneAssetCatalog.Read(zone, pool, (int)declared, GameVersion.WaW, xbox, bodies: ranges.DescribeBodies(xbox)),
            Header = header,
            UsesWholeZoneBlock4 = ranges?.UsesWholeZoneBlock4 == true,
            VerifiedAssetAliases = streams.CheckedTableAliases,
            VerifiedNestedAliases = streams.CheckedNestedAliases,
            MaterialLinks = ranges?.VerifiedAssetCount == declared ? streams.Materials : [],
            VerifiedDirectPointers = streams.CheckedDirectPointers,
            StreamedImages = ranges?.VerifiedAssetCount == declared ? ranges.StreamSizes : null,
            Blocks = ranges == null ? [] : streams.Finish(ranges, ranges.VerifiedEndOffset != 0 && ranges.VerifiedAssetCount == declared, xbox)
        };
    }

    private static int CheckStringPointers(byte[] zone, WaWStringReferences ranges, WaWZoneValidation structure,
        List<WaWValidationIssue> issues)
    {
        int verified = 0;
        var sizes = structure.Header!.BlockSizes;
        int assetEnd = 0;
        foreach (var asset in ranges.AssetRanges)
        {
            assetEnd = asset.EndOffset;
            if (asset.MatchesType(CoD5AssetTypePS3.localize))
            {
                CheckString(ReadWord(zone, asset.StartOffset), asset.StartOffset, "localized value");
                CheckString(ReadWord(zone, asset.StartOffset + 4), asset.StartOffset + 4, "localization key");
            }
            else if (asset.MatchesType(CoD5AssetTypePS3.rawfile))
            {
                CheckString(ReadWord(zone, asset.StartOffset), asset.StartOffset, "rawfile name");
            }
            else if (asset.UnresolvedNamePointer is uint name)
            {
                Check(name, asset.StartOffset, "asset name", false);
            }

            if (asset.StringTable is { } table)
                for (int index = 0; index < table.Cells.Count; index++)
                    CheckString(table.Cells[index].Pointer, table.CellArrayOffset + index * sizeof(uint), "string table cell");
        }

        return verified;

        void CheckString(uint pointer, int offset, string field)
        {
            if (IsPacked(pointer))
            {
                bool resolved = ranges.TryResolve(pointer, out int location, out _);
                // Cell arrays and localization headers precede their own inline strings.
                if (resolved && location >= assetEnd)
                    issues.Add(new("pointer-before-allocation", WaWValidationSeverity.Error,
                        $"The {field} references a string at 0x{location:X} before it has loaded.", offset, pointer));
                else
                    Check(pointer, offset, field, resolved);
            }
        }

        void Check(uint pointer, int offset, string field, bool resolved)
        {
            uint address = pointer - 1;
            int index = (int)(address >> 29);
            uint target = address & 0x1FFFFFFF;
            uint size = index == 4 && structure.UsesLegacyAllocation ? (uint)structure.VerifiedBlock4 :
                index < sizes.Count ? sizes[index] : 0;
            if (target >= size)
                issues.Add(new("pointer-outside-block", WaWValidationSeverity.Error,
                    $"The {field} pointer 0x{pointer:X8} needs a byte at block {index} + 0x{target:X}. " +
                    (index >= sizes.Count ? "This block does not exist." : $"The block has 0x{size:X} bytes."), offset, pointer));
            else if (resolved)
                verified++;
            else
                issues.Add(new("pointer-unverified", WaWValidationSeverity.Incomplete,
                    $"Could not verify the packed {field} target.", offset, pointer));
        }
    }

    private static bool IsPacked(uint pointer) => pointer != 0 && pointer < uint.MaxValue - 1;
    private static uint ReadWord(byte[] data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
}
