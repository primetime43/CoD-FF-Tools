using System.Text;
using FastFileLib.GameDefinitions;
using FastFileLib.Models;

namespace FastFileLib;

/// <summary>
/// Supported platforms for FastFile conversion.
/// </summary>
public enum Platform
{
    PS3,
    Xbox360,
    PC,
    Wii
}

/// <summary>
/// Result of a FastFile conversion operation.
/// </summary>
public class ConversionResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string SourcePlatform { get; set; } = "";
    public string TargetPlatform { get; set; } = "";
    public GameVersion GameVersion { get; set; }
    public bool WasSignedFile { get; set; }
    public int BlocksProcessed { get; set; }
    public long OriginalSize { get; set; }
    public long ConvertedSize { get; set; }
    public List<string> Warnings { get; set; } = new();
    public WaWConversionAnalysis CompatibilityReport { get; internal set; } = new([], []);
    public IReadOnlyList<WaWConversionFinding> Compatibility => CompatibilityReport.Findings;
    public List<string> ReplacedFiles { get; set; } = new();
    public List<string> SkippedFiles { get; set; } = new();
    public int RawFileCount { get; internal set; }
    public int LocalizedCount { get; internal set; }
    public int StringTableCount { get; internal set; }
    public int WeaponCount { get; internal set; }
    public int ImageCount { get; internal set; }
    public int ModelCount { get; internal set; }
    public int AnimationCount { get; internal set; }
    public int RemovedScriptCount { get; internal set; }
    public int MenuCount { get; internal set; }
    public int MenuFieldCount { get; internal set; }
    public int WeaponFieldCount { get; internal set; }
    public bool Cancelled { get; internal set; }
}

/// <summary>
/// Converts FastFiles between platforms (PS3, Xbox 360, PC, Wii).
///
/// Two conversion modes:
///   <see cref="Convert"/> — in-place header patch + asset-type-ID remap. Requires
///     source and target zone-header layouts to match (52-byte ↔ 52-byte, 56-byte ↔
///     56-byte, etc). Refuses cross-layout with a clear error. Preserves per-zone
///     MemAlloc values when targeting PC or Wii (uses magic constants for PS3/Xbox 360).
///   <see cref="ConvertUsingBaseZone"/> — rebuilds the zone from scratch via
///     <see cref="ZoneBuilder"/>. Use this for cross-layout conversions (e.g. MW2 PS3
///     52-byte → MW2 PC 56-byte, or anything to/from Wii's 56-byte from a 52-byte source).
///
/// Asset-type-ID remapping is enum-shift aware: Xbox 360 drops vertexshader (−1 from
/// PS3), CoD4/WaW PC drops both pixelshader and vertexshader (−2), MW2 PC keeps both
/// and adds vertexdecl (+1 from PS3). Wii uses the PC enum.
/// </summary>
public static class FastFileConverter
{
    /// <summary>
    /// Converts a FastFile from one platform to another via in-place header/asset-ID
    /// patching. Throws (returns failure) if the source and target use different
    /// zone-header layouts — use <see cref="ConvertUsingBaseZone"/> for those cases.
    /// </summary>
    /// <param name="inputPath">Path to source FastFile</param>
    /// <param name="outputPath">Path for converted FastFile</param>
    /// <param name="targetPlatform">Target platform</param>
    /// <returns>Conversion result with details</returns>
    public static ConversionResult Convert(string inputPath, string outputPath, Platform targetPlatform)
    {
        var result = new ConversionResult();

        try
        {
            // Read source file info
            var sourceInfo = FastFileInfo.FromFile(inputPath);
            result.GameVersion = sourceInfo.GameVersion;
            result.WasSignedFile = sourceInfo.IsSigned;
            result.SourcePlatform = DetectPlatform(sourceInfo);
            result.TargetPlatform = targetPlatform.ToString();
            result.OriginalSize = new FileInfo(inputPath).Length;

            // Check for signed files
            if (sourceInfo.IsSigned)
            {
                result.Warnings.Add("Source file is signed (Xbox 360 MP). Converting to unsigned format.");
            }

            // Cross-endianness (BE console/Wii ↔ LE PC) is refused inside PatchZoneHeaderForPlatform
            // with a precise, actionable error pointing at ConvertUsingBaseZone — no pre-emptive
            // warning needed here, and the in-place same-endianness paths don't need one either.

            // Create temp file for zone data
            string tempZonePath = Path.GetTempFileName();

            try
            {
                // Decompress to zone
                int blocksDecompressed = DecompressWithSignatureHandling(inputPath, tempZonePath, sourceInfo);
                result.BlocksProcessed = blocksDecompressed;

                // Patch zone header for target platform (memory allocation values, BlockSize
                // block swap, asset-enum shifts). Cross-byte-layout changes (e.g. MW2 PS3 52-byte
                // → MW2 Xbox 360 48-byte, or anything ↔ MW2 PC 56-byte) require shifting bytes
                // around the zone header, which the in-place patcher can't do — that case throws
                // with a clear error and the caller should use ConvertUsingBaseZone instead.
                PatchZoneHeaderForPlatform(tempZonePath, sourceInfo, targetPlatform);
                result.Warnings.Add("Zone header memory allocation values patched for target platform.");

                result.Warnings.Add("Platform-specific references are preserved. Verify that the target game provides those assets.");

                // Recompress for target platform
                CompressForPlatform(tempZonePath, outputPath, sourceInfo.GameVersion, targetPlatform);

                result.ConvertedSize = new FileInfo(outputPath).Length;
                result.Success = true;
                result.Message = $"Successfully converted {Path.GetFileName(inputPath)} from {result.SourcePlatform} to {result.TargetPlatform}";
            }
            finally
            {
                // Clean up temp file
                if (File.Exists(tempZonePath))
                    File.Delete(tempZonePath);
            }
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"Conversion failed: {ex.Message}";
        }

        return result;
    }

    /// <summary>
    /// Rebuilds a portable patch. WaW also carries resolved string tables and refuses
    /// omissions by default. Use ConvertPatch to review a partial conversion.
    /// </summary>
    /// <param name="sourceModPath">Path to the source mod FastFile (any platform)</param>
    /// <param name="basePs3ZonePath">Not used — kept for API compatibility</param>
    /// <param name="outputPath">Path for the converted FastFile</param>
    /// <param name="zoneName">Optional zone name override (if null, auto-detected from filename)</param>
    /// <param name="targetPlatform">Target platform for the rebuilt zone. Defaults to PS3
    /// since that's the historical default behavior of this method.</param>
    public static ConversionResult ConvertUsingBaseZone(
        string sourceModPath,
        string basePs3ZonePath,
        string outputPath,
        string? zoneName = null,
        Platform targetPlatform = Platform.PS3) =>
        ConvertPatch(sourceModPath, outputPath, targetPlatform, zoneName);

    /// <summary>Build a patch for the selected platform. WaW omissions require explicit
    /// acceptance after the source walk and before any output is written. When supplied,
    /// the callback also reviews compatibility findings on otherwise complete patches.</summary>
    public static ConversionResult ConvertPatch(string sourceModPath, string outputPath, Platform targetPlatform,
        string? zoneName = null, Func<ConversionResult, bool>? confirmOmissions = null,
        IEnumerable<string>? referenceFiles = null) =>
        ConvertPatchCore(sourceModPath, outputPath, targetPlatform, zoneName, confirmOmissions, null, null, referenceFiles);

    /// <summary>Import reviewed WaW scripts, portable assets, native data and settings into a copy of a target-platform FastFile.</summary>
    public static ConversionResult ConvertWithBase(string sourceModPath, string baseFastFilePath,
        string outputPath, Platform targetPlatform, Func<WaWImportReview, bool> review,
        IEnumerable<string>? referenceFiles = null) =>
        ConvertPatchCore(sourceModPath, outputPath, targetPlatform, null, null,
            baseFastFilePath ?? throw new ArgumentNullException(nameof(baseFastFilePath)),
            review ?? throw new ArgumentNullException(nameof(review)), referenceFiles);

    private static ConversionResult ConvertPatchCore(string sourceModPath, string outputPath,
        Platform targetPlatform, string? zoneName, Func<ConversionResult, bool>? confirmOmissions,
        string? basePath, Func<WaWImportReview, bool>? review, IEnumerable<string>? referenceFiles)
    {
        var result = new ConversionResult();
        result.TargetPlatform = targetPlatform.ToString();

        try
        {
            // Validate inputs
            if (!File.Exists(sourceModPath))
                throw new FileNotFoundException($"Source mod file not found: {sourceModPath}");
            if (string.Equals(Path.GetFullPath(sourceModPath), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose a different file for the converted patch.");
            if (!Enum.IsDefined(targetPlatform)) throw new ArgumentOutOfRangeException(nameof(targetPlatform));

            var referencePaths = (referenceFiles ?? []).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (new[] { sourceModPath, basePath, outputPath }.OfType<string>().Select(Path.GetFullPath)
                .Intersect(referencePaths, StringComparer.OrdinalIgnoreCase).Any())
                throw new InvalidOperationException("Choose reference files separate from the source, base and output.");

            // Read source mod info
            var sourceInfo = FastFileInfo.FromFile(sourceModPath);
            result.GameVersion = sourceInfo.GameVersion;
            result.WasSignedFile = sourceInfo.IsSigned;
            result.SourcePlatform = DetectPlatform(sourceInfo);
            result.OriginalSize = new FileInfo(sourceModPath).Length;
            if (sourceInfo.GameVersion is not (GameVersion.WaW or GameVersion.CoD4 or GameVersion.MW2) ||
                (targetPlatform == Platform.Wii && sourceInfo.GameVersion == GameVersion.MW2))
                throw new InvalidOperationException($"Unsupported patch target for {sourceInfo.GameName} on {targetPlatform}.");

            if (sourceInfo.IsSigned)
            {
                result.Warnings.Add("The source is signed. The rebuilt patch is unsigned.");
            }

            // Create temp files
            string tempSourceZonePath = Path.GetTempFileName();
            string tempNewZonePath = Path.GetTempFileName();

            try
            {
                // Step 1: Decompress source mod to zone
                result.Warnings.Add("Decompressing source mod...");
                int blocksDecompressed = DecompressWithSignatureHandling(sourceModPath, tempSourceZonePath, sourceInfo);
                result.BlocksProcessed = blocksDecompressed;

                // Step 2: Extract raw files and localized strings from source mod zone
                result.Warnings.Add("Extracting raw files from source mod...");
                byte[] sourceZoneData = File.ReadAllBytes(tempSourceZonePath);
                WaWStringReferences? references = null;
                var catalog = sourceInfo.GameVersion == GameVersion.WaW && sourceInfo.Platform == "PS3"
                    ? WaWPs3Validator.VerifyStructure(sourceZoneData, out references).Catalog
                    : ZoneAssetCatalog.FromZone(sourceZoneData, sourceInfo);
                var patch = sourceInfo.GameVersion == GameVersion.WaW
                    ? WaWPatch.Read(sourceZoneData, catalog, sourceInfo.IsPC, sourceInfo.IsWii, sourceInfo.Platform == "Xbox 360", references,
                        targetBaseMode: basePath != null)
                    : null;
                if (basePath != null)
                {
                    if (patch == null)
                        throw new InvalidOperationException("Target base conversion requires a World at War source.");
                    WaWTargetPatch.Convert(patch, sourceModPath, basePath, outputPath, targetPlatform,
                        tempNewZonePath, review!, result, referencePaths);
                    return result;
                }
                var rawFiles = patch?.Raw ?? RawFileScanner.ReadForRebuild(sourceZoneData, sourceInfo, catalog)
                    .Select(loc => new RawFile(loc.Name, loc.Data)).ToList();
                var localizedEntries = patch?.Localized ?? ExtractLocalizedEntriesFromZone(sourceZoneData, catalog);
                var tables = patch?.Tables ?? [];
                result.RawFileCount = rawFiles.Count;
                result.LocalizedCount = localizedEntries.Count;
                result.StringTableCount = tables.Count;
                result.ReplacedFiles = rawFiles.Select(f => f.Name)
                    .Concat(localizedEntries.Select(e => $"localize:{e.Reference}"))
                    .Concat(tables.Select(t => $"stringtable:{t.Name}")).ToList();
                if (patch != null)
                {
                    result.SkippedFiles.AddRange(patch.Skipped);
                    result.CompatibilityReport = new WaWConversionChecks(patch, null, targetPlatform, referencePaths).Analyze();
                }
                if (result.ReplacedFiles.Count == 0)
                {
                    string stop = catalog.Entries.FirstOrDefault(e => !e.Verified) is { } first
                        ? $" The first unverified record is #{first.Index + 1} ({first.TypeName})." : "";
                    throw new InvalidOperationException("No raw files, localized strings or string tables could be verified for conversion." + stop);
                }
                if (result.SkippedFiles.Count != 0 && confirmOmissions == null)
                    throw new InvalidDataException($"Cannot convert {result.SkippedFiles.Count} records. First omission · {result.SkippedFiles[0]}");
                if ((result.SkippedFiles.Count != 0 || result.Compatibility.Count != 0 || result.CompatibilityReport.Functions.Count != 0) &&
                    confirmOmissions != null && !confirmOmissions(result))
                {
                    result.Cancelled = true;
                    result.Message = "Conversion cancelled. No output was written.";
                    return result;
                }
                if (result.SkippedFiles.Count != 0)
                    result.Warnings.Add($"Partial patch · {result.SkippedFiles.Count} records omitted.");

                // Step 3: Build a fresh zone for the target platform using ZoneBuilder.
                string targetPlatformStr = PlatformToString(targetPlatform);
                result.Warnings.Add($"Building fresh {targetPlatformStr} zone with extracted assets...");
                string effectiveZoneName = !string.IsNullOrWhiteSpace(zoneName)
                    ? zoneName
                    : patch?.Footer ?? FastFileInfo.GetZoneNameFromPath(sourceModPath);
                if (patch != null && (!RawFileScanner.IsSerializedName(effectiveZoneName) ||
                    Path.HasExtension(effectiveZoneName) || effectiveZoneName.StartsWith(',')))
                    throw new InvalidDataException("Enter a printable ASCII zone name without an extension, such as patch_mp.");
                result.Warnings.Add($"Using zone name: {effectiveZoneName}");
                var zoneBuilder = new ZoneBuilder(result.GameVersion, effectiveZoneName, targetPlatformStr);
                zoneBuilder.AddRawFiles(rawFiles);
                zoneBuilder.AddLocalizedEntries(localizedEntries);
                foreach (var table in tables) zoneBuilder.AddStringTable(table);

                // Only carry allocation hints across a same-platform PC or Wii rebuild.
                bool samePlatformPcWii =
                    (targetPlatform == Platform.PC && sourceInfo.IsPC) ||
                    (targetPlatform == Platform.Wii && sourceInfo.IsWii);
                if (samePlatformPcWii)
                {
                    // Same platform here means PC->PC or Wii->Wii (never MW2 Xbox 360), so the
                    // vertex slot is always present; the shared reader handles byte order + bounds.
                    var (memTemp, memVertex) = FastFileConstants.ReadZoneMemAlloc(
                        sourceZoneData, result.GameVersion, isXbox360: false,
                        isPC: sourceInfo.IsPC, isWii: sourceInfo.IsWii);
                    if (memTemp.HasValue) zoneBuilder.WithBlockSizeTemp(memTemp);
                    if (memVertex.HasValue) zoneBuilder.WithBlockSizeVertex(memVertex);
                }
                else if (patch != null && targetPlatform is Platform.PC or Platform.Wii)
                {
                    // Portable patches contain no vertex streams. Match the allocation
                    // seen in raw-only PC and Wii zones instead of copying PS3 constants.
                    zoneBuilder.WithBlockSizeTemp(0x1c).WithBlockSizeVertex(0);
                }
                bool xboxUpdate = sourceInfo.IsWaWXbox360SingleStream && targetPlatform == Platform.Xbox360;
                bool singleStream = patch != null && (targetPlatform is Platform.PC or Platform.Wii || xboxUpdate);
                byte[] newZone = zoneBuilder.Build(padToBlock: !singleStream);
                patch?.Verify(newZone, targetPlatform, effectiveZoneName);
                result.Warnings.Add($"Built {rawFiles.Count} raw files, {localizedEntries.Count} localized strings and {tables.Count} string tables.");

                File.WriteAllBytes(tempNewZonePath, newZone);

                // Step 4: Compress new zone to the target's FastFile format.
                result.Warnings.Add($"Compressing to {targetPlatformStr} FastFile...");
                FastFileSaveService.Save(tempNewZonePath, outputPath, result.GameVersion, targetPlatformStr,
                    originalFfPath: xboxUpdate ? sourceModPath : null);

                result.ConvertedSize = new FileInfo(outputPath).Length;
                result.Success = true;
                result.Message = $"Successfully converted {Path.GetFileName(sourceModPath)}. " +
                                $"Built {targetPlatformStr} patch with {result.ReplacedFiles.Count} assets, omitted {result.SkippedFiles.Count}.";
            }
            finally
            {
                // Clean up temp files
                if (File.Exists(tempSourceZonePath))
                    File.Delete(tempSourceZonePath);
                if (File.Exists(tempNewZonePath))
                    File.Delete(tempNewZonePath);
            }
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"Conversion failed: {ex.Message}";
        }

        return result;
    }

    private static List<LocalizedEntry> ExtractLocalizedEntriesFromZone(byte[] zone, ZoneAssetCatalog catalog)
    {
        var entries = new List<LocalizedEntry>();
        foreach (var entry in catalog.Entries.Where(e => e.TypeName == "localize"))
        {
            if (entry.Body is not { Verified: true, Name: { Length: > 0 } key } body ||
                !ZoneAssetPool.IsEndMarker(zone, body.StartOffset))
                throw new InvalidDataException($"Cannot rebuild shared or unresolved localization #{entry.Index + 1}.");
            int text = body.StartOffset + 8;
            int end = Array.IndexOf(zone, (byte)0, text, body.EndOffset - text);
            if (end < 0 || end + key.Length + 2 != body.EndOffset)
                throw new InvalidDataException($"Invalid localized string range for {key}.");
            entries.Add(new LocalizedEntry(key, Encoding.Latin1.GetString(zone, text, end - text)));
        }
        return entries;
    }

    /// <summary>
    /// Analyzes a FastFile and returns information about it.
    /// </summary>
    public static FastFileAnalysis Analyze(string inputPath)
    {
        var analysis = new FastFileAnalysis();

        try
        {
            var info = FastFileInfo.FromFile(inputPath);
            analysis.IsValid = true;
            analysis.Magic = info.Magic;
            analysis.GameVersion = info.GameVersion;
            analysis.GameName = info.GameName;
            analysis.IsSigned = info.IsSigned;
            analysis.DetectedPlatform = DetectPlatform(info);
            analysis.FileSize = new FileInfo(inputPath).Length;
            analysis.CanConvertToPS3 = true;
            analysis.CanConvertToXbox360 = true;
            analysis.CanConvertToPC = info.GameVersion != GameVersion.Unknown;
            analysis.CanConvertToWii = info.GameVersion is GameVersion.WaW or GameVersion.CoD4;

            // Add notes
            if (info.IsSigned)
            {
                analysis.Notes.Add("Signed Xbox 360 MP file - will be converted to unsigned");
            }

            if (info.GameVersion == GameVersion.WaW)
                analysis.Notes.Add("WaW patch conversion rebuilds raw files, localized text and resolved string tables. Output is unsigned.");

            // Check for unsupported versions
            if (info.GameVersion is not (GameVersion.WaW or GameVersion.CoD4 or GameVersion.MW2))
            {
                analysis.IsValid = false;
                analysis.Notes.Add($"Unsupported game version 0x{info.Version:X}");
                analysis.CanConvertToPS3 = false;
                analysis.CanConvertToXbox360 = false;
                analysis.CanConvertToPC = false;
            }
        }
        catch (Exception ex)
        {
            analysis.IsValid = false;
            analysis.Notes.Add($"Error reading file: {ex.Message}");
        }

        return analysis;
    }

    /// <summary>
    /// Detects the source platform from FastFile info. Thin alias over
    /// <see cref="FastFileInfo.Platform"/> kept for callers that pass a
    /// <see cref="FastFileInfo"/> rather than the raw fields.
    /// </summary>
    private static string DetectPlatform(FastFileInfo info) => info.Platform;

    /// <summary>
    /// Decompresses a FastFile, handling signed file signatures.
    /// </summary>
    private static int DecompressWithSignatureHandling(string inputPath, string outputPath, FastFileInfo info)
    {
        // For signed files, we need to skip the signature data
        // The standard decompressor should handle this via SkipToCompressedData
        return FastFileProcessor.Decompress(inputPath, outputPath);
    }

    /// <summary>
    /// Patches allocation values and declared asset types, preserving the serialized bodies.
    /// </summary>
    private static void PatchZoneHeaderForPlatform(string zonePath, FastFileInfo sourceInfo, Platform targetPlatform)
    {
        byte[] zoneData = File.ReadAllBytes(zonePath);
        GameVersion gameVersion = sourceInfo.GameVersion;
        bool sourceIsPC = sourceInfo.IsPC;
        bool sourceIsWii = sourceInfo.IsWii;
        bool targetIsPC = targetPlatform == Platform.PC;
        bool targetIsWii = targetPlatform == Platform.Wii;

        // Source and target layouts differ for some (game, platform) pairs. The in-place patcher
        // can only shift values within the SAME-size header — anything that needs to insert or
        // remove the BlockSizeIndex slot (MW2 PC's 56-byte vs MW2 Xbox 360's 48-byte vs MW2 PS3's
        // 52-byte) requires rebuilding the zone. Refuse those rather than silently corrupting.
        int sourceHeaderSize = FastFileConstants.GetZoneHeaderSize(gameVersion,
            isXbox360: !sourceIsPC && !sourceIsWii && sourceInfo.Platform == "Xbox 360",
            isPC: sourceIsPC, isWii: sourceIsWii);
        int targetHeaderSize = FastFileConstants.GetZoneHeaderSize(gameVersion,
            isXbox360: targetPlatform == Platform.Xbox360,
            isPC: targetIsPC, isWii: targetIsWii);
        if (sourceHeaderSize != targetHeaderSize)
        {
            throw new InvalidOperationException(
                $"Cross-layout conversion not supported by Convert(): source uses {sourceHeaderSize}-byte zone " +
                $"header, target needs {targetHeaderSize}-byte. Use ConvertUsingBaseZone (rebuilds the zone) " +
                "or the FF Editor's in-place edit flow.");
        }

        // Cross-endianness conversion (BE console/Wii ↔ LE PC) can't be done in-place: the patch
        // only byte-swaps the zone HEADER, but the entire zone BODY (asset pointers, rawfile size
        // headers, string counts, etc.) is also in the source's byte order. Swapping every field
        // in the body requires fully parsing the zone, which is what ZoneBuilder does on rebuild.
        // Refuse rather than emit a header-correct-but-body-wrong-endianness file.
        bool sourceIsLE = sourceIsPC;
        bool targetIsLE = targetIsPC;
        if (sourceIsLE != targetIsLE)
        {
            string srcOrder = sourceIsLE ? "little-endian (PC)" : "big-endian (PS3/Xbox 360/Wii)";
            string tgtOrder = targetIsLE ? "little-endian (PC)" : "big-endian (PS3/Xbox 360/Wii)";
            throw new InvalidOperationException(
                $"Cross-endianness conversion not supported by Convert(): source is {srcOrder}, target is " +
                $"{tgtOrder}. The in-place patcher only byte-swaps the zone header, not the body, so the output " +
                "would be corrupt. Use ConvertUsingBaseZone (rebuilds the zone in the target byte order).");
        }

        if (zoneData.Length < sourceHeaderSize)
            throw new InvalidDataException("The zone header is truncated.");
        ConvertAssetTypeIDs(zoneData, sourceInfo, targetPlatform);

        // Read existing block-size fields in SOURCE endianness so we can preserve them (or use
        // them in subsequent decisions). Endianness is the source's byte order, not the target's.
        bool sourceIsXbox360 = !sourceIsPC && !sourceIsWii && sourceInfo.Platform == "Xbox 360";
        var (srcTemp, srcVertex) = FastFileConstants.ReadZoneMemAlloc(
            zoneData, gameVersion, sourceIsXbox360, sourceIsPC, sourceIsWii);
        uint existingTemp     = srcTemp ?? 0u;
        uint existingVertex   = srcVertex ?? 0u;
        uint existingVirtual  = ReadUInt32(zoneData, 0x14, sourceIsPC);
        uint existingCallback = ReadUInt32(zoneData, 0x1C, sourceIsPC);

        // Pick MemAlloc values to write. For PS3/Xbox 360 targets the documented magic constants
        // are correct; for PC/Wii targets retail uses per-zone values, so preserve from source.
        (uint blockSizeTemp, uint blockSizeVertex) = (targetIsPC || targetIsWii)
            ? (existingTemp, existingVertex)
            : GetMemoryAllocationValues(gameVersion, targetPlatform);

        // Write block-size fields in TARGET endianness.
        WriteUInt32(zoneData, FastFileConstants.BlockSizeTempOffset, blockSizeTemp, targetIsLE);

        // BlockSizeVertex exists in every layout EXCEPT MW2 Xbox 360's 48-byte header (where 0x20
        // is ScriptStringCount instead). Only write the slot for layouts that have it.
        bool targetHasVertexSlot = !(gameVersion == GameVersion.MW2 && targetPlatform == Platform.Xbox360);
        if (targetHasVertexSlot)
        {
            WriteUInt32(zoneData, FastFileConstants.BlockSizeVertexOffset, blockSizeVertex, targetIsLE);
        }

        // BlockSizeVirtual (0x14) vs BlockSizeCallback (0x1C) swap. Some Xbox 360 zones use 0x1C
        // for what PS3 puts at 0x14 (or vice versa). The heuristic: if one slot is zero and the
        // other isn't, move the non-zero value into the slot the target convention uses.
        if (targetPlatform == Platform.PS3 || targetIsPC || targetIsWii)
        {
            if (existingVirtual == 0 && existingCallback != 0)
            {
                WriteUInt32(zoneData, 0x14, existingCallback, targetIsLE);
                WriteUInt32(zoneData, 0x1C, 0, targetIsLE);
            }
            else
            {
                // Already in PS3-style layout — just rewrite in target endianness to handle
                // BE→LE / LE→BE swap when source and target byte orders differ.
                WriteUInt32(zoneData, 0x14, existingVirtual, targetIsLE);
                WriteUInt32(zoneData, 0x1C, existingCallback, targetIsLE);
            }
        }
        else if (targetPlatform == Platform.Xbox360)
        {
            if (existingCallback == 0 && existingVirtual != 0)
            {
                WriteUInt32(zoneData, 0x1C, existingVirtual, targetIsLE);
                WriteUInt32(zoneData, 0x14, 0, targetIsLE);
            }
            else
            {
                WriteUInt32(zoneData, 0x14, existingVirtual, targetIsLE);
                WriteUInt32(zoneData, 0x1C, existingCallback, targetIsLE);
            }
        }

        File.WriteAllBytes(zonePath, zoneData);
    }

    /// <summary>
    /// Converts asset type IDs between platforms.
    /// WaW Xbox 360 doesn't have vertexshader (0x08), so types >= 0x08 are shifted by 1.
    /// Xbox 360: techset=0x08, image=0x09, rawfile=0x21, stringtable=0x22
    /// PS3:      vertexshader=0x08, techset=0x09, image=0x0A, rawfile=0x22, stringtable=0x23
    /// Both platforms use [4-byte type][4-byte ptr] field order - NO swap needed.
    /// </summary>
    private static void ConvertAssetTypeIDs(byte[] zoneData, FastFileInfo sourceInfo, Platform targetPlatform)
    {
        GameVersion gameVersion = sourceInfo.GameVersion;
        bool sourceIsPC = sourceInfo.IsPC;
        bool sourceIsWii = sourceInfo.IsWii;
        bool sourceIsXbox360 = !sourceIsPC && !sourceIsWii && sourceInfo.Platform == "Xbox 360";
        bool targetIsPC = targetPlatform == Platform.PC;
        bool targetIsWii = targetPlatform == Platform.Wii;
        bool targetIsXbox360 = targetPlatform == Platform.Xbox360;

        // No-op when source and target use the same asset enum: nothing to shift.
        int sourceEnumKey = EnumKey(sourceIsXbox360, sourceIsPC, sourceIsWii);
        int targetEnumKey = EnumKey(targetIsXbox360, targetIsPC, targetIsWii);
        if (sourceEnumKey == targetEnumKey) return;

        if (gameVersion == GameVersion.WaW && !sourceInfo.IsSigned && !sourceIsPC && !sourceIsWii &&
            (targetPlatform == Platform.PS3 || targetPlatform == Platform.Xbox360))
        {
            RemapWaWConsoleAssetTable(zoneData, sourceIsXbox360, sourceEnumKey, targetEnumKey);
            return;
        }

        if (ZoneAssetLayout.Detect(zoneData, gameVersion, sourceIsXbox360, sourceIsPC, sourceIsWii).IsMw2Pc64)
            throw new NotSupportedException("64-bit MW2 PC zone conversion is not supported.");
        if (!ZoneAssetPool.TryLocate(zoneData, gameVersion, sourceIsXbox360, sourceIsPC, sourceIsWii, out _, out int pool))
            throw new InvalidDataException("Could not validate the inline script strings and asset table for conversion.");
        int countOffset = FastFileConstants.GetAssetCountOffset(gameVersion, sourceIsXbox360, sourceIsPC, sourceIsWii);
        uint count = ReadUInt32(zoneData, countOffset, sourceIsPC);
        for (int i = 0; i < count; i++)
        {
            int slot = pool + i * ZoneAssetPool.RecordSize;
            if (!ZoneAssetPool.TryReadSlot(zoneData, slot, gameVersion, sourceIsXbox360, sourceIsPC, out uint type, out var order) ||
                RemapAssetTypeId((byte)type, gameVersion, sourceEnumKey, targetEnumKey) is not int target)
                throw new InvalidDataException($"Cannot convert asset #{i + 1} at 0x{slot:X} to {targetPlatform}.");
            int field = order == AssetRecordOrder.TypeFirst ? slot : slot + sizeof(uint);
            WriteUInt32(zoneData, field, (uint)target, targetIsPC);
        }
    }

    private static void RemapWaWConsoleAssetTable(byte[] zoneData, bool sourceIsXbox360,
        int sourceEnumKey, int targetEnumKey)
    {
        if (!WaWZoneAssetList.TryLocate(zoneData, sourceIsXbox360, out _, out int tableStart))
            throw new InvalidDataException("Could not validate the WaW inline script strings and asset table for conversion.");

        int countOffset = FastFileConstants.GetAssetCountOffset(GameVersion.WaW, sourceIsXbox360, isPC: false);
        int assetCount = (int)ReadUInt32(zoneData, countOffset, isLE: false);
        var targetTypes = new byte[assetCount];
        for (int i = 0; i < assetCount; i++)
        {
            int recordOffset = tableStart + i * ZoneAssetPool.RecordSize;
            byte sourceType = (byte)ReadUInt32(zoneData, recordOffset, isLE: false);
            var ps3Type = (CoD5AssetTypePS3)ToPs3Type(sourceType, GameVersion.WaW, sourceEnumKey);
            int? targetType = FromPs3Type((int)ps3Type, GameVersion.WaW, targetEnumKey);
            if (targetType is null || ps3Type is CoD5AssetTypePS3.material or CoD5AssetTypePS3.pixelshader
                or CoD5AssetTypePS3.techset or CoD5AssetTypePS3.image or CoD5AssetTypePS3.loaded_sound
                or CoD5AssetTypePS3.gfx_map)
            {
                throw new InvalidDataException(
                    $"WaW asset #{i} at 0x{recordOffset:X} ({ps3Type}, source type 0x{sourceType:X2}) " +
                    "requires a target-platform asset body. Use the asset from a zone built for the target platform.");
            }
            targetTypes[i] = (byte)targetType.Value;
        }

        for (int i = 0; i < assetCount; i++)
            WriteUInt32(zoneData, tableStart + i * ZoneAssetPool.RecordSize, targetTypes[i], isLE: false);

    }

    /// <summary>
    /// Per-game asset-enum identifier so we can compare source vs target asset enums without
    /// stringly-typed keys. 0=PS3, 1=Xbox360, 2=PC(or Wii — Wii uses PC enum).
    /// </summary>
    private static int EnumKey(bool isXbox360, bool isPC, bool isWii)
        => isPC || isWii ? 2 : isXbox360 ? 1 : 0;

    /// <summary>
    /// Maps a single asset type ID from the source enum to the target enum, per game.
    /// Returns null if the source type doesn't exist on the target (e.g. PS3-only
    /// vertexshader when converting PS3→Xbox 360, or PS3 pixelshader→PC).
    /// </summary>
    private static int? RemapAssetTypeId(byte srcType, GameVersion gv, int srcEnumKey, int dstEnumKey)
    {
        // Decode the source type id to a canonical "asset name" index using the per-game,
        // per-platform enum, then encode it for the target. Implemented as a switch on the
        // few asset types we actually care about (rawfile, localize, menufile, etc.) plus
        // a generic shift for the rest.
        //
        // CoD4 enum shifts (relative to PS3):
        //   PS3:     reference (has pixelshader 0x05, vertexshader 0x06)
        //   Xbox360: drops vertexshader 0x06 → IDs >= 0x06 shift -1
        //   PC:      drops both pixelshader 0x05 AND vertexshader 0x06 → IDs >= 0x05 shift -2
        //
        // WaW enum shifts (relative to PS3):
        //   PS3:     reference (has pixelshader 0x07, vertexshader 0x08)
        //   Xbox360: drops vertexshader 0x08 → IDs >= 0x08 shift -1
        //   PC:      drops both → IDs >= 0x07 shift -2
        //
        // MW2 enum shifts (relative to PS3):
        //   PS3:     reference (has vertexshader 0x07, no vertexdecl)
        //   Xbox360: drops vertexshader 0x07 → IDs >= 0x07 shift -1
        //   PC:      adds vertexdecl at 0x08 → IDs >= 0x08 shift +1
        //
        // To translate src→dst, normalize to PS3, then shift to dst.

        int ps3Type = ToPs3Type(srcType, gv, srcEnumKey);
        if (ps3Type < 0) return null;  // doesn't exist on source (shouldn't happen if input is valid)

        return FromPs3Type(ps3Type, gv, dstEnumKey);
    }

    private static int ToPs3Type(byte srcType, GameVersion gv, int srcEnumKey)
    {
        // srcEnumKey: 0=PS3, 1=Xbox360, 2=PC/Wii
        if (srcEnumKey == 0) return srcType;

        int dropAt = DropAtId(gv);  // first id that PS3 has and Xbox 360 doesn't
        int xboxToPs3Shift = 1;
        int pcDropOffset = gv == GameVersion.MW2 ? -1 : 1;  // MW2 PC ADDS at 0x08 (instead of dropping)

        if (srcEnumKey == 1)
        {
            // Xbox 360 → PS3: IDs >= dropAt shift +1
            return srcType < dropAt ? srcType : srcType + xboxToPs3Shift;
        }
        else
        {
            // PC/Wii → PS3.
            if (gv == GameVersion.MW2)
            {
                // PC adds vertexdecl at 0x08. PC IDs >= 0x09 shift -1 to PS3.
                if (srcType < 0x08) return srcType;
                if (srcType == 0x08) return -1;  // vertexdecl is PC-only
                return srcType - 1;
            }
            // CoD4/WaW PC drops BOTH pixelshader and vertexshader. PC IDs >= dropAt-1 shift +2.
            int pcDropAt = dropAt - 1;  // PC's first shifted id (one earlier than Xbox 360's)
            return srcType < pcDropAt ? srcType : srcType + 2;
        }
    }

    private static int? FromPs3Type(int ps3Type, GameVersion gv, int dstEnumKey)
    {
        if (dstEnumKey == 0) return ps3Type;

        int dropAt = DropAtId(gv);
        if (dstEnumKey == 1)
        {
            // PS3 → Xbox 360: vertexshader (id == dropAt) doesn't exist; IDs > dropAt shift -1.
            if (ps3Type == dropAt) return null;
            return ps3Type < dropAt ? ps3Type : ps3Type - 1;
        }
        // PS3 → PC/Wii.
        if (gv == GameVersion.MW2)
        {
            // PC adds vertexdecl at 0x08; PS3 IDs >= 0x08 shift +1.
            return ps3Type < 0x08 ? ps3Type : ps3Type + 1;
        }
        // CoD4/WaW PC drops pixelshader AND vertexshader; IDs >= pixelshader shift -2.
        int pcDropAt = dropAt - 1;
        if (ps3Type == pcDropAt || ps3Type == dropAt) return null;  // pixelshader/vertexshader
        return ps3Type < pcDropAt ? ps3Type : ps3Type - 2;
    }

    /// <summary>
    /// The id (in the PS3 enum) of the asset type that Xbox 360 drops — i.e. vertexshader.
    /// Used as the pivot point for all enum-shift calculations.
    /// </summary>
    private static int DropAtId(GameVersion gv) => gv switch
    {
        GameVersion.CoD4 => 0x06,
        GameVersion.WaW  => 0x08,
        GameVersion.MW2  => 0x07,
        _ => 0x08,
    };

    /// <summary>
    /// Reads a 32-bit unsigned integer in big-endian format.
    /// </summary>
    private static uint ReadUInt32BE(byte[] data, int offset)
    {
        return (uint)((data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3]);
    }

    /// <summary>
    /// Gets the memory allocation values for a specific game and platform.
    /// </summary>
    private static (uint blockSizeTemp, uint blockSizeVertex) GetMemoryAllocationValues(GameVersion gameVersion, Platform platform)
    {
        // Values from game definitions
        return gameVersion switch
        {
            GameVersion.CoD4 => (CoD4Definition.MemAlloc1Value, CoD4Definition.MemAlloc2Value),
            GameVersion.WaW => platform switch
            {
                Platform.Xbox360 => (CoD5Definition.Xbox360MemAlloc1Value, CoD5Definition.Xbox360MemAlloc2Value),
                _ => (CoD5Definition.MemAlloc1Value, CoD5Definition.MemAlloc2Value)
            },
            GameVersion.MW2 => (MW2Definition.MemAlloc1Value, MW2Definition.MemAlloc2Value),
            _ => (CoD5Definition.MemAlloc1Value, CoD5Definition.MemAlloc2Value) // Default to WaW PS3 values
        };
    }

    // Endian read/write primitives live in FastFileConstants (shared with the editor,
    // CLI, and CompilerGUI). These thin aliases keep the call sites in this file terse.
    private static uint ReadUInt32(byte[] data, int offset, bool isLE)
        => FastFileConstants.ReadUInt32(data, offset, isLE);

    private static void WriteUInt32(byte[] data, int offset, uint value, bool isLE)
        => FastFileConstants.WriteUInt32(data, offset, value, isLE);

    /// <summary>
    /// Compresses zone data for a specific platform. Routes through the canonical
    /// FastFileSaveService.Save (which dispatches to the right compressor internally)
    /// so each (game, platform) combo lands on the right format:
    ///   - CoD4/WaW PS3 + Xbox 360 (unsigned) -> block format
    ///   - CoD4/WaW PC                         -> single zlib stream (Compiler.CompilePc)
    ///   - MW2 PS3                             -> block format + 25-byte extended header
    ///   - MW2 Xbox 360                        -> single zlib stream + extended header
    ///   - MW2 PC                              -> single zlib stream + 9-byte preamble
    /// Always writes unsigned outputs (signed=false) — RSA re-signing is not supported.
    /// </summary>
    private static void CompressForPlatform(string zonePath, string outputPath, GameVersion gameVersion, Platform platform)
    {
        // Route through the canonical save service so every "produce FF on disk" path in the
        // codebase goes through one place (consistent logging, future format fixes apply once).
        FastFileSaveService.Save(zonePath, outputPath, gameVersion, PlatformToString(platform));
    }

    private static string PlatformToString(Platform platform) => platform switch
    {
        Platform.PS3 => "PS3",
        Platform.Xbox360 => "Xbox360",
        Platform.PC => "PC",
        Platform.Wii => "Wii",
        _ => "PS3"
    };

}

/// <summary>
/// Analysis information about a FastFile.
/// </summary>
public class FastFileAnalysis
{
    public bool IsValid { get; set; }
    public string Magic { get; set; } = "";
    public GameVersion GameVersion { get; set; }
    public string GameName { get; set; } = "";
    public bool IsSigned { get; set; }
    public string DetectedPlatform { get; set; } = "";
    public long FileSize { get; set; }
    public bool CanConvertToPS3 { get; set; }
    public bool CanConvertToXbox360 { get; set; }
    public bool CanConvertToPC { get; set; }
    public bool CanConvertToWii { get; set; }
    public List<string> Notes { get; set; } = new();
}
