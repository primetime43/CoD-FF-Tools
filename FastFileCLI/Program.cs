using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FastFileLib;

namespace FastFileCLI;

/// <summary>
/// FastFile CLI - a text-based debugging and batch-processing tool for CoD FastFiles.
///
/// Design philosophy: this is NOT a second GUI. It exists to do things the GUIs can't:
///   - paste-into-a-bug-report style diagnostics  (`ffcli report file.ff`)
///   - shell-loop batch operations               (`ffcli info *.ff`)
///   - machine-readable output for scripts       (`ffcli info file.ff --json`)
/// Interactive prompts have been removed in favor of these focused use cases.
/// </summary>
class Program
{
    // Set when we detect a drag-and-drop launch (a file was dropped onto ffcli.exe in
    // Windows Explorer). Used to decide whether to pause at the end so the user can
    // read the report before the auto-launched console window closes.
    private static bool _dragDropMode;

    static int Main(string[] args)
    {
        try
        {
            return Dispatch(args);
        }
        finally
        {
            // Pause when:
            //   - debugger attached (F5 in VS),
            //   - launched via drag-and-drop and the output isn't redirected.
            // Ctrl+F5 in VS injects its own pause, so we don't need to handle that.
            // Terminal use and piped output stay clean.
            bool shouldPause = Debugger.IsAttached
                            || (_dragDropMode && !Console.IsOutputRedirected);
            if (shouldPause)
            {
                Console.WriteLine();
                Console.Write("Press any key to continue...");
                Console.ReadKey(intercept: true);
            }
        }
    }

    static int Dispatch(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 0;
        }

        // Drag-and-drop shortcut: if every arg looks like a FastFile/zone path, run
        // 'report' on them. Windows passes dropped files as positional args, so
        // dropping patch_mp.ff onto ffcli.exe lands here as `ffcli "C:\...\patch_mp.ff"`.
        if (args.All(LooksLikeDroppedFile))
        {
            _dragDropMode = true;
            Console.WriteLine($"Detected {args.Length} dropped file(s) - running 'report'");
            Console.WriteLine();
            return ReportCommand(args);
        }

        string command = args[0].ToLower();
        try
        {
            return command switch
            {
                "info"                       => InfoCommand(args.Skip(1).ToArray()),
                "zoneheader" or "zh"         => ZoneHeaderCommand(args.Skip(1).ToArray()),
                "assets"                     => AssetsCommand(args.Skip(1).ToArray()),
                "report" or "r"              => ReportCommand(args.Skip(1).ToArray()),
                "decompress" or "d"          => DecompressCommand(args.Skip(1).ToArray()),
                "compress"   or "c"          => CompressCommand(args.Skip(1).ToArray()),
                "list"       or "ls"         => ListCommand(args.Skip(1).ToArray()),
                "extract"    or "x"          => ExtractCommand(args.Skip(1).ToArray()),
                "patch"      or "p"          => PatchCommand(args.Skip(1).ToArray()),
                "help"       or "-h" or "--help" => Help(args.Skip(1).ToArray()),
                _                            => UnknownCommand(command)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            if (Environment.GetEnvironmentVariable("FFCLI_DEBUG") != null)
                Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    /// <summary>
    /// True if the arg is the absolute or relative path to an existing file with
    /// a FastFile-ish extension. Used to detect Windows Explorer drag-and-drop launches.
    /// </summary>
    static bool LooksLikeDroppedFile(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg)) return false;
        string ext = Path.GetExtension(arg).ToLowerInvariant();
        if (ext != ".ff" && ext != ".ffm" && ext != ".zone") return false;
        return File.Exists(arg);
    }

    // -----------------------------------------------------------------
    //  Help / usage
    // -----------------------------------------------------------------

    static void PrintUsage()
    {
        Console.WriteLine("FastFile CLI - CoD FastFile debugging & batch tool");
        Console.WriteLine();
        Console.WriteLine("Usage: ffcli <command> [options]");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        Console.WriteLine("  info <file.ff> [--json]                Print FastFile header info");
        Console.WriteLine("  zoneheader, zh <file.ff|.zone> [--json] Validate the zone header (MemAlloc, counts)");
        Console.WriteLine("  assets <file.ff|.zone> [--mw2-ps3] [--image-streams]     Walk the IW4/MW2 PS3 asset pool (types, script strings)");
        Console.WriteLine("  report, r <file.ff> [--asset-ranges]    Full diagnostic report (for bug reports)");
        Console.WriteLine("  decompress, d <file.ff> [out.zone]     Decompress to a zone file");
        Console.WriteLine("  compress, c <file.zone> <out.ff>       Compress a zone into a FastFile");
        Console.WriteLine("  list, ls <file.ff|.zone> [-v]          List raw files in a FF/zone");
        Console.WriteLine("  extract, x <file> <dir> [--filter X]   Extract raw files");
        Console.WriteLine("  patch, p <file.zone> <name> <content> [--keep-allocation | --add]  Patch a raw file");
        Console.WriteLine("  help [command]                         Detailed help for a command");
        Console.WriteLine();
        Console.WriteLine("Globs: most read commands accept shell-style wildcards.");
        Console.WriteLine("  ffcli info *.ff");
        Console.WriteLine("  ffcli report patch_*.ff");
        Console.WriteLine();
        Console.WriteLine("Bug reports: include the output of `ffcli report your.ff`.");
        Console.WriteLine("Debug: set FFCLI_DEBUG=1 for stack traces.");
    }

    static int Help(string[] args)
    {
        if (args.Length == 0) { PrintUsage(); return 0; }

        switch (args[0].ToLower())
        {
            case "info":
                Console.WriteLine("Usage: ffcli info <file.ff> [--json]");
                Console.WriteLine();
                Console.WriteLine("Prints header info: magic, version, game, platform, signed status, file size.");
                Console.WriteLine("--json emits a machine-readable object (array if multiple files).");
                Console.WriteLine("File argument accepts globs: ffcli info *.ff");
                break;

            case "assets":
                Console.WriteLine("Usage: ffcli assets <file.ff|.zone> [--mw2-ps3] [--image-streams]");
                Console.WriteLine();
                Console.WriteLine("Walks an IW4 (MW2 PS3) zone the engine's way — following the IW pointer");
                Console.WriteLine("conventions instead of pattern-scanning. Prints the XFile header, script");
                Console.WriteLine("strings, and the full asset-pool type counts. Asset *bodies* are read in");
                Console.WriteLine("pool order until an unsupported layout. MW2 PS3 only.");
                Console.WriteLine("Use --mw2-ps3 for a known PS3 .zone when detection returns Unknown.");
                break;

            case "zoneheader":
            case "zh":
                Console.WriteLine("Usage: ffcli zoneheader <file.ff|.zone> [--json] [--mw2-ps3]");
                Console.WriteLine();
                Console.WriteLine("Validates the decompressed zone's XFile / XAssetList header and flags the");
                Console.WriteLine("fields that black-screen the game when wrong:");
                Console.WriteLine("  - MemAlloc magic values (BlockSizeTemp / BlockSizeVertex)");
                Console.WriteLine("  - AssetCount and the asset/script pointer placeholders");
                Console.WriteLine("Each field is marked [ OK ] / [WARN] / [CRIT]. --json emits a machine-readable");
                Console.WriteLine("object (array if multiple files). File argument accepts globs.");
                break;

            case "report":
            case "r":
                Console.WriteLine("Usage: ffcli report <file.ff> [--asset-ranges]");
                Console.WriteLine();
                Console.WriteLine("Prints a full diagnostic report including:");
                Console.WriteLine("  - FastFile header (magic, version, detected game/platform)");
                Console.WriteLine("  - MW2 extended header (if MW2)");
                Console.WriteLine("  - Xbox 360 streaming header + hash table layout (if signed)");
                Console.WriteLine("  - Compressed data stream start/length/end-marker");
                Console.WriteLine("  - Zone header (if decompression succeeds), with MemAlloc validation");
                Console.WriteLine("  - Asset pool type counts");
                Console.WriteLine("  - Asset coverage by type (--asset-ranges lists each verified range)");
                Console.WriteLine("  - Detected format issues");
                Console.WriteLine();
                Console.WriteLine("Designed to be pasted into bug reports - it tells you everything a maintainer");
                Console.WriteLine("would need to ask for before diagnosing a decompression or format problem.");
                Console.WriteLine("File argument accepts globs: ffcli report patch_*.ff");
                break;

            case "decompress":
            case "d":
                Console.WriteLine("Usage: ffcli decompress <file.ff> [output.zone]");
                Console.WriteLine("Default output: <inputname>.zone");
                break;

            case "compress":
            case "c":
                Console.WriteLine("Usage: ffcli compress <file.zone> <output.ff> [options]");
                Console.WriteLine();
                Console.WriteLine("Options:");
                Console.WriteLine("  --game <cod4|waw|mw2>      Target game (default: waw)");
                Console.WriteLine("  --platform <ps3|xbox|pc>   Target platform (default: ps3)");
                Console.WriteLine("  --signed                   Use Xbox 360 signed format (requires --original)");
                Console.WriteLine("  --original <file.ff>       Original FF for signed-format hash table preservation");
                break;

            case "list":
            case "ls":
                Console.WriteLine("Usage: ffcli list <file.ff|.zone> [-v|--verbose]");
                Console.WriteLine("Lists raw files; -v adds offset + size columns.");
                break;

            case "extract":
            case "x":
                Console.WriteLine("Usage: ffcli extract <file.ff|.zone> <output_dir> [options]");
                Console.WriteLine();
                Console.WriteLine("Options:");
                Console.WriteLine("  --filter <pattern>    Only extract files whose name contains <pattern>");
                Console.WriteLine("  --flat                Don't preserve directory structure");
                break;

            case "patch":
            case "p":
                Console.WriteLine("Usage: ffcli patch <file.zone> <rawfile_name> <content_file> [--keep-allocation | --add]");
                Console.WriteLine();
                Console.WriteLine("Replaces a raw file in the zone. WaW supports resizing when the loader");
                Console.WriteLine("layout is verified or the file is in a safe PC or Wii raw file suffix.");
                Console.WriteLine("Use --keep-allocation on WaW to pad shorter content and reject growth.");
                Console.WriteLine("MW2 PS3 resizes inline raw file tails. --keep-allocation preserves the stored size.");
                Console.WriteLine("Use --add to insert a new game path in a raw-only MW2 PS3 zone.");
                break;

            default:
                Console.WriteLine($"Unknown command: {args[0]}");
                return 1;
        }
        return 0;
    }

    static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        Console.Error.WriteLine("Run 'ffcli help' for usage.");
        return 1;
    }

    // -----------------------------------------------------------------
    //  info
    // -----------------------------------------------------------------

    static int InfoCommand(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: ffcli info <file.ff> [--json]");
            return 1;
        }

        bool json = args.Any(a => a == "--json");
        var paths = ExpandFileArgs(args.Where(a => !a.StartsWith("--")));
        if (paths.Count == 0)
        {
            Console.Error.WriteLine("No files matched.");
            return 1;
        }

        if (json)
        {
            var results = paths.Select(BuildInfoObject).ToList();
            // Single file: emit object. Multiple: emit array.
            object output = results.Count == 1 ? (object)results[0] : results;
            Console.WriteLine(JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        bool first = true;
        foreach (var path in paths)
        {
            if (!first) Console.WriteLine();
            first = false;
            PrintInfoText(path);
        }
        return 0;
    }

    static object BuildInfoObject(string path)
    {
        var info = FastFileInfo.FromFile(path);
        var fi = new FileInfo(path);
        return new
        {
            file = Path.GetFileName(path),
            path,
            size_bytes = fi.Length,
            size_pretty = FastFileInfo.FormatFileSize(fi.Length),
            magic = info.Magic,
            version_hex = $"0x{info.Version:X8}",
            game = info.GameName,
            platform = info.Platform,
            studio = info.Studio,
            signed = info.IsSigned,
            is_pc = info.IsPC,
            is_wii = info.IsWii
        };
    }

    static void PrintInfoText(string path)
    {
        var info = FastFileInfo.FromFile(path);
        var fi = new FileInfo(path);
        Console.WriteLine($"File:      {Path.GetFileName(path)}");
        Console.WriteLine($"Size:      {FastFileInfo.FormatFileSize(fi.Length)} ({fi.Length:N0} bytes)");
        Console.WriteLine($"Magic:     {info.Magic}");
        Console.WriteLine($"Version:   0x{info.Version:X8}");
        Console.WriteLine($"Game:      {info.GameName}");
        Console.WriteLine($"Platform:  {info.Platform}");
        Console.WriteLine($"Studio:    {info.Studio}");
        Console.WriteLine($"Signed:    {(info.IsSigned ? "Yes" : "No")}");
    }

    // -----------------------------------------------------------------
    //  assets — walk the IW4 (MW2 PS3) asset pool the engine's way
    // -----------------------------------------------------------------

    static int AssetsCommand(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: ffcli assets <file.ff|.zone> [--mw2-ps3] [--image-streams]");
            return 1;
        }

        var paths = ExpandFileArgs(args.Where(a => !a.StartsWith("--")));
        if (paths.Count == 0)
        {
            Console.Error.WriteLine("No files matched.");
            return 1;
        }

        bool first = true;
        foreach (var path in paths)
        {
            if (!first) Console.WriteLine();
            first = false;

            var (data, gv, isPC, xbox, wii) = LoadZoneContext(path, args.Contains("--mw2-ps3"));
            Console.WriteLine($"File: {Path.GetFileName(path)}");
            if (gv != GameVersion.MW2 || isPC || xbox || wii)
            {
                string platform = isPC ? " PC" : xbox ? " Xbox 360" : wii ? " Wii" : "";
                Console.WriteLine($"  The IW4 zone reader is MW2 PS3 only (detected {gv}{platform}). Skipping.");
                continue;
            }

            var result = new FastFileLib.Iw4.Iw4ZoneReader(data).Read();
            PrintAssets(result);
            if (Path.GetExtension(path).ToLowerInvariant() is ".ff" or ".ffm" && result.ReachedPayloadEnd)
            {
                if (FastFileLib.Iw4.Iw4ImageStreams.AttachFile(result, path) is { } error)
                    Console.WriteLine($"  Image stream table unavailable: {error}");
                else
                {
                    var levels = result.Images.SelectMany(i => i.StreamLevels.Select(l => (Image: i, Level: l)))
                        .Where(x => x.Level.Range != null).ToArray();
                    foreach (var group in levels.GroupBy(x => x.Level.Range!.ArchiveId).OrderBy(g => g.Key))
                        Console.WriteLine($"  Inferred archive {group.Key}: {group.Count():N0} levels, {group.Sum(x => (long)x.Level.Range!.AddedBytes):N0} logical bytes.");
                    if (args.Contains("--image-streams"))
                        foreach (var (image, level) in levels)
                        {
                            var range = level.Range!;
                            Console.WriteLine($"  {image.DisplayName} {level.Width}x{level.Height} archive {range.ArchiveId} stored [0x{range.StoredStart:X},0x{range.StoredEnd:X}) skip 0x{range.BlockSkip:X} logical 0x{range.LogicalStart:X} +{range.AddedBytes}");
                        }
                }
            }
        }
        return 0;
    }

    static void PrintAssets(FastFileLib.Iw4.Iw4ZoneReadResult r)
    {
        var assets = r.AssetList.Assets;
        var scriptStrings = r.AssetList.ScriptStrings.Where(s => s != null).ToList();

        Console.WriteLine($"  XFile.Size: {r.Header.Size:N0}   LARGE block base: {(r.Layout?.BaseOf(FastFileLib.ZoneStreamBlock.Large) ?? -1):N0}");
        Console.WriteLine($"  Script strings: {scriptStrings.Count}" +
                          (scriptStrings.Count > 0 ? $"  (e.g. {string.Join(", ", scriptStrings.Take(4))})" : ""));
        Console.WriteLine($"  Assets: {assets.Length}");

        var bodies = assets.Where(a => a.XAssetPtr is { IsResolved: true, Result: not null }).ToList();
        Console.WriteLine($"  Bodies walked: {bodies.Count} / {assets.Length}");
        Console.WriteLine($"  Walk end: 0x{r.EndOffset:X}   Declared end: 0x{r.PayloadEnd:X}" +
            (r.ReachedPayloadEnd ? " [match]" : r.Error == null && r.StoppedAtType == null ? " [mismatch]" : " [incomplete]"));

        var aliases = bodies.Select(b => b.XAssetPtr!.Result).OfType<FastFileLib.Iw4.SoundList>()
            .SelectMany(s => s.Aliases.Aliases).ToArray();
        if (aliases.Length > 0)
            Console.WriteLine($"  Sound aliases: {aliases.Length:N0}, embedded buffers: {aliases.Count(a => a.File?.EmbeddedBytes > 0):N0}, inferred archive ranges: {aliases.Count(a => a.File?.Iw4Stream != null):N0}.");
        var animations = bodies.Select(b => b.XAssetPtr!.Result).OfType<FastFileLib.Iw4.XAnimParts>().ToArray();
        if (animations.Length > 0)
            Console.WriteLine($"  XAnims: {animations.Length}, with bone tracks: {animations.Count(a => a.BoneNameIds.Length > 0)}, notifications: {animations.Sum(a => a.Notifications.Length)}.");
        var allocations = r.Allocations;
        if (allocations.PoolBlockOffset is int pool)
            Console.WriteLine($"  LARGE pool: 0x{pool:X} to 0x{pool + allocations.PoolBytes:X} (exclusive).");
        if (allocations.ReplayedLargeBytes is int large)
            Console.WriteLine($"  LARGE replay: {large:N0} bytes, {allocations.ResolvedLargeDirect:N0} direct references, {allocations.ResolvedLargeAliases:N0} non-pool aliases");
        if (allocations.LargePrefixEnd is int prefixEnd)
            Console.WriteLine($"  LARGE prefix through 0x{prefixEnd:X} (exclusive).");
        if (allocations.CheckedSoundLists > 0 || allocations.CheckedTableCells > 0 || allocations.LargePrefixEnd != null)
            Console.WriteLine($"  LARGE checked regions: {allocations.CheckedSoundLists:N0} sound lists, {allocations.CheckedTableCells:N0} suffix cell links, {allocations.CheckedIntermediateBytes:N0} bytes between boundaries. Total direct references: {allocations.ResolvedLargeDirect:N0}.");
        if (allocations.AliasCount > 0)
            Console.WriteLine($"  Typed aliases bound to pool slots: {allocations.ResolvedAliases:N0} / {allocations.AliasCount:N0} tracked ({allocations.ResolvedLargeAliases:N0} bound outside the pool)");
        Console.WriteLine($"  PHYSICAL: {allocations.PhysicalBytes:N0} / {r.Header.BlockSize[1]:N0} bytes. Shared attributes: {allocations.ResolvedAttributes:N0} / {allocations.SharedAttributeCount:N0}.");
        if (r.Images.Count > 0)
        {
            int streamed = r.Images.Count(i => i.StreamLevels.Count > 0);
            Console.WriteLine($"  Image headers: {r.Images.Count:N0}, previews: {r.Images.Count(i => i.Preview != null):N0}, streamed: {streamed:N0} ({r.Images.Sum(i => i.StreamLevels.Count):N0} levels), material links: {r.Images.Sum(i => i.MaterialUses.Count) - allocations.InferredImageLinks:N0} confirmed, {allocations.InferredImageLinks:N0} inferred.");
        }
        if (r.Models.Count > 0)
        {
            var lods = r.Models.SelectMany(model => model.Lods).ToArray();
            if (allocations.ResolvedLargeBuffers > 0)
                Console.WriteLine($"  Shared LARGE surface buffers resolved by address and layout: {allocations.ResolvedLargeBuffers:N0}.");
            if (allocations.InferredLargeBuffers > 0 || allocations.InferredLodGroups > 0)
                Console.WriteLine($"  Inferred LARGE buffers: {allocations.InferredLargeBuffers:N0}, LOD groups: {allocations.InferredLodGroups:N0}. Surfaces using inferred geometry: {lods.Sum(l => l.InferredSurfaces):N0}.");
            var materials = lods.SelectMany(l => l.Materials).ToArray();
            if (materials.Length > 0)
                Console.WriteLine($"  Model material slots: {materials.Count(h => h.DefinitionOffset.HasValue):N0} confirmed, {materials.Count(h => h.InferredProvider != null):N0} inferred, {materials.Count(h => !h.DefinitionOffset.HasValue && h.InferredProvider == null):N0} unresolved.");
            int available = r.Models.Count(model => model.Lods.Any(lod => lod.AvailableSurfaces > 0));
            Console.WriteLine($"  XModels with preview geometry: {available:N0} / {r.Models.Count:N0} including nested models. Surfaces: {lods.Sum(l => l.AvailableSurfaces):N0} / {lods.Sum(l => l.SurfaceCount):N0}.");
        }

        foreach (var body in bodies)
        {
            if (body.XAssetPtr!.Result is FastFileLib.Iw4.GfxWorld { Header: var world })
            {
                Console.WriteLine($"  GfxWorld at 0x{world.Offset:X}: {world.SurfaceCount:N0} surfaces, {world.VertexCount:N0} vertices, {world.IndexCount:N0} indices.");
                Console.WriteLine($"    Reflection probes: {world.ProbeOrigins.Length:N0} origins, {world.ProbeImages.Count(p => p.Result?.Preview?.IsCubemap == true):N0} cubemaps.");
                Console.WriteLine($"    Light grid: {world.LightGridEntryCount:N0} entries, {world.LightGridColorCount:N0} palette records.");
                int surfaces = world.Surfaces.Count(s => s.Material.Result != null);
                int models = world.Placements.Count(p => p.Model.Result != null);
                int inferred = world.Placements.Count(p => p.InferredModelIndex.HasValue);
                Console.WriteLine($"    Placement transforms: {world.Placements.Count(p => p.Transform.HasValue):N0} valid. Instance records: {world.Placements.Count(p => p.Instance.HasValue):N0}.");
                Console.WriteLine($"    Surface materials: {surfaces:N0} resolved, {world.Surfaces.Count(s => s.InferredMaterialIndex.HasValue):N0} inferred.");
                Console.WriteLine($"    Model placements: {models:N0} resolved, {inferred:N0} inferred, {world.Placements.Length - models - inferred:N0} unresolved.");
            }
            if (body.XAssetPtr.Result is FastFileLib.Iw4.CollisionMap collision)
            {
                Console.WriteLine($"  Collision at 0x{collision.Offset:X}: {collision.TriangleCount:N0} triangles, {collision.BrushCount:N0} brushes, {collision.EntityTextLength:N0} entity text bytes.");
                Console.WriteLine($"    {collision.Triggers.Count} triggers, {collision.Hulls.Count} hulls, {collision.Slabs.Count} slabs, {collision.Stages.Count} stages.");
                var entities = collision.DynamicEntities;
                Console.WriteLine($"    {collision.StaticInstances.Count(m => m.HasBounds):N0} static bounds ({collision.MatchedStaticCount:N0} paired), {entities.Count:N0} dynamic entities " +
                    $"({entities.Count(e => e.ModelOffset.HasValue)} direct models, {entities.Count(e => e.InferredModelOffset.HasValue)} inferred links).");
            }
        }

        // Per-type: count + a couple of sample names from the parsed bodies.
        var counts = assets
            .GroupBy(a => a.Type)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key.ToString());
        foreach (var g in counts)
        {
            var samples = g
                .Where(a => a.XAssetPtr is { IsResolved: true, Result: not null })
                .Select(a => a.XAssetPtr!.Result!.GetDisplayName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Take(2)
                .ToList();
            string sample = samples.Count > 0 ? "  e.g. " + string.Join(", ", samples) : "";
            Console.WriteLine($"    {g.Key,-18} {g.Count(),5}{sample}");
        }

        if (r.Error != null)
            Console.WriteLine($"  Body walk error: {r.Error}");
        if (r.StoppedAtType is { } stopped)
        {
            Console.WriteLine($"  Body walk stopped at asset #{r.StoppedAtIndex} ({stopped}) — unsupported body layout.");
            if (assets[r.StoppedAtIndex].PartialModel is { } model)
            {
                string name = model.NamePtr!.Result ?? $"name pointer 0x{model.NamePtr.Raw:X8}";
                Console.WriteLine($"  Partial XModel at 0x{model.Offset:X}: {name}, {model.NumBones} bones ({model.NumRootBones} roots), {model.NumSurfs} surfaces, {model.NumLods} LODs. Partial body ends at 0x{r.EndOffset:X}.");
            }
        }
    }

    // -----------------------------------------------------------------
    //  zoneheader — validate the decompressed zone header
    // -----------------------------------------------------------------

    static int ZoneHeaderCommand(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: ffcli zoneheader <file.ff|.zone> [--json] [--mw2-ps3]");
            return 1;
        }

        bool json = args.Any(a => a == "--json");
        var paths = ExpandFileArgs(args.Where(a => !a.StartsWith("--")));
        if (paths.Count == 0)
        {
            Console.Error.WriteLine("No files matched.");
            return 1;
        }

        var jsonResults = new List<object>();
        bool first = true;
        foreach (var path in paths)
        {
            var report = BuildZoneHeaderReport(path, args.Contains("--mw2-ps3"));
            if (json) { jsonResults.Add(BuildZoneHeaderJson(path, report)); continue; }

            if (!first) Console.WriteLine();
            first = false;
            Console.WriteLine($"File: {Path.GetFileName(path)}");
            PrintZoneHeaderReport(report);
        }

        if (json)
        {
            object output = jsonResults.Count == 1 ? jsonResults[0] : jsonResults;
            Console.WriteLine(JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true }));
        }
        return 0;
    }

    /// <summary>
    /// Decompresses (if needed), detects game/platform, and runs the shared
    /// <see cref="ZoneHeaderInspector"/> with per-file measurements for WaW PS3, PC and Wii.
    /// </summary>
    static ZoneHeaderReport BuildZoneHeaderReport(string path, bool mw2Ps3)
    {
        var (data, gv, isPC, isXbox360, isWii) = LoadZoneContext(path, mw2Ps3);
        bool isGhosts = gv == GameVersion.Ghosts;
        return ZoneHeaderInspector.Build(data, gv, isXbox360, isPC, isWii, isGhosts, data.LongLength, parsedAssetCount: null);
    }

    static string SeverityMarker(ZoneFieldSeverity sev) => sev switch
    {
        ZoneFieldSeverity.Good => "[ OK ]",
        ZoneFieldSeverity.Warning => "[WARN]",
        ZoneFieldSeverity.Critical => "[CRIT]",
        _ => "      "
    };

    static void PrintZoneHeaderReport(ZoneHeaderReport report)
    {
        Console.WriteLine(report.Headline);
        Console.WriteLine($"{SeverityMarker(report.OverallSeverity)} {report.Health}");
        Console.WriteLine();
        foreach (var f in report.Fields)
        {
            if (f.Severity == ZoneFieldSeverity.Section)
            {
                Console.WriteLine(f.Name);
                continue;
            }
            string line = $"  {SeverityMarker(f.Severity)} {f.Offset,-5} {f.DisplayName,-25} {f.Hex,-12} {f.Decimal,15}";
            if (!string.IsNullOrWhiteSpace(f.Status))
                line += $"  {f.Status}";
            Console.WriteLine(line);
        }
    }

    static object BuildZoneHeaderJson(string path, ZoneHeaderReport report) => new
    {
        file = Path.GetFileName(path),
        headline = report.Headline,
        severity = report.OverallSeverity.ToString(),
        health = report.Health,
        fields = report.Fields
            .Where(f => f.Severity != ZoneFieldSeverity.Section)
            .Select(f => new
            {
                name = f.Name,
                label = f.DisplayName,
                value = f.Value,
                hex = f.Hex,
                dec = f.Decimal,
                offset = f.Offset,
                meaning = f.Meaning,
                status = f.Status,
                severity = f.Severity.ToString()
            })
            .ToList()
    };

    // -----------------------------------------------------------------
    //  report — the bug-report-friendly diagnostic dump
    // -----------------------------------------------------------------

    static int ReportCommand(string[] args)
    {
        bool showAssetRanges = args.Contains("--asset-ranges");
        var files = args.Where(arg => arg != "--asset-ranges").ToArray();
        if (files.Length == 0)
        {
            Console.Error.WriteLine("Usage: ffcli report <file.ff> [--asset-ranges]");
            return 1;
        }

        var paths = ExpandFileArgs(files);
        if (paths.Count == 0)
        {
            Console.Error.WriteLine("No files matched.");
            return 1;
        }

        bool first = true;
        foreach (var path in paths)
        {
            if (!first) { Console.WriteLine(); Console.WriteLine(new string('=', 70)); Console.WriteLine(); }
            first = false;
            PrintReport(path, showAssetRanges);
        }
        return 0;
    }

    static void PrintReport(string path, bool showAssetRanges)
    {
        byte[] ff;
        try { ff = File.ReadAllBytes(path); }
        catch (Exception ex) { Console.Error.WriteLine($"Cannot read {path}: {ex.Message}"); return; }

        Console.WriteLine($"=== FastFile Report ===");
        Console.WriteLine($"File: {Path.GetFileName(path)}");
        Console.WriteLine($"Path: {path}");
        Console.WriteLine($"Size: 0x{ff.Length:X} ({ff.Length:N0} bytes)");
        Console.WriteLine();

        // --- FastFile header ---
        Console.WriteLine("== FastFile Header ==");
        if (ff.Length < 12)
        {
            Console.WriteLine("  ERROR: file too small to contain a header (< 12 bytes).");
            return;
        }

        FastFileInfo info;
        try { info = FastFileInfo.FromFile(path); }
        catch (Exception ex)
        {
            Console.WriteLine($"  ERROR parsing header: {ex.Message}");
            Console.WriteLine($"  First 16 bytes: {HexBytes(ff, 0, Math.Min(16, ff.Length))}");
            return;
        }

        Console.WriteLine($"  Magic:    {info.Magic}");
        Console.WriteLine($"  Version:  0x{info.Version:X8}");
        Console.WriteLine($"  Game:     {info.GameName}");
        Console.WriteLine($"  Platform: {info.Platform}");
        Console.WriteLine($"  Studio:   {info.Studio}");
        Console.WriteLine($"  Signed:   {(info.IsSigned ? "Yes" : "No")}");
        Console.WriteLine($"  First 16 bytes: {HexBytes(ff, 0, 16)}");
        Console.WriteLine();

        var issues = new List<string>();

        if (info.Version == FastFileInfo.MW2_Console_Version && !info.IsPC)
        {
            Console.WriteLine("== MW2 Extended Header (DB_Header) ==");
            var db = info.Mw2Header;
            if (db == null)
            {
                Console.WriteLine("  Invalid or truncated console header or entry table.");
                return;
            }
            Console.WriteLine($"  allowOnlineUpdate: 0x{db.AllowOnlineUpdate:X2}");
            Console.WriteLine($"  fileCreationTime:  0x{db.CreationTime:X16}");
            Console.WriteLine($"  region:            0x{db.Region:X8}");
            Console.WriteLine($"  entryCount:        {db.EntryCount}");
            Console.WriteLine($"  fileSize (stored): 0x{db.FileSize:X} ({db.FileSize:N0} bytes)");
            Console.WriteLine($"  maxFileSize:       0x{db.MaxFileSize:X}");
            if (db.FileSize != 0 && db.FileSize != ff.Length)
                issues.Add($"MW2 stored fileSize (0x{db.FileSize:X}) != actual FF size (0x{ff.Length:X})");
            Console.WriteLine();
        }

        // --- Xbox 360 streaming header (IWff0100 + IWffs100) ---
        bool hasStreaming = ff.Length >= FastFileConstants.Xbox360SignedZlibStart
                         && Encoding.ASCII.GetString(ff, 0x0C, 8) == FastFileConstants.StreamingHeader;
        if (hasStreaming)
        {
            Console.WriteLine("== Xbox 360 Streaming Header ==");
            Console.WriteLine($"  IWffs100 magic at:    0x0C");
            Console.WriteLine($"  Hash table:           0x{FastFileConstants.Xbox360SignedHashTableStart:X} .. 0x{FastFileConstants.Xbox360SignedHashTableEnd:X}");
            Console.WriteLine($"  Auth data:            0x{FastFileConstants.Xbox360SignedHashTableEnd:X} .. 0x{FastFileConstants.Xbox360SignedAuthDataEnd:X}");
            Console.WriteLine($"  Compressed stream at: 0x{FastFileConstants.Xbox360SignedZlibStart:X}");
            int s = FastFileConstants.Xbox360SignedZlibStart;
            if (s + 2 <= ff.Length)
            {
                Console.WriteLine($"  Stream first 2 bytes: 0x{ff[s]:X2} 0x{ff[s + 1]:X2}" +
                    $" {(FastFileConstants.HasZlibHeader(ff, s) ? "(zlib header)" : "(raw deflate or other)")}");
            }
            Console.WriteLine();
        }

        // --- Compressed data ---
        int dataStart;
        if (hasStreaming) dataStart = FastFileConstants.Xbox360SignedZlibStart;
        else if (info.GameVersion == GameVersion.MW2)
        {
            var layout = FastFileProcessor.GetStoredLayout(ff, info.GameVersion, info.IsPC, info.IsSigned);
            dataStart = layout.DataStart ?? layout.HeaderEnd;
        }
        else dataStart = FastFileConstants.HeaderSize;

        Console.WriteLine("== Compressed Data ==");
        Console.WriteLine($"  Stream start:  0x{dataStart:X}");
        Console.WriteLine($"  Stream length: 0x{ff.Length - dataStart:X} ({ff.Length - dataStart:N0} bytes)");
        if (info.IsWaWXbox360SingleStream)
            Console.WriteLine("  Format:        Single zlib stream (WaW Xbox 360 update)");
        else if (ff.Length >= 2)
        {
            byte b0 = ff[^2], b1 = ff[^1];
            string marker = b0 == 0x00 && b1 == 0x01 ? "block-format end marker" : "(no end marker)";
            Console.WriteLine($"  Last 2 bytes:  0x{b0:X2} 0x{b1:X2}  {marker}");
        }

        // --- Decompression attempt ---
        byte[]? zone = null;
        string? decompressError = null;
        try { zone = DecompressFf(path); }
        catch (Exception ex) { decompressError = ex.Message; }

        if (zone != null)
            Console.WriteLine($"  Decompressed:  0x{zone.Length:X} ({zone.Length:N0} bytes) [OK]");
        else
            Console.WriteLine($"  Decompressed:  FAILED - {decompressError}");
        Console.WriteLine();

        if (zone == null)
        {
            Console.WriteLine("Cannot report on zone contents because decompression failed.");
            if (issues.Count > 0) PrintIssues(issues);
            return;
        }

        // --- Zone header ---
        Console.WriteLine("== Zone Header ==");
        bool isXbox360 = info.Platform == "Xbox 360";
        bool isPC = info.IsPC;
        bool isWii = info.IsWii;
        var gv = info.GameVersion;
        var format = ZoneAssetLayout.Detect(zone, gv, isXbox360, isPC, isWii);
        int hdrSize = format.HeaderSize;

        if (zone.Length < hdrSize)
        {
            Console.WriteLine($"  ERROR: zone too small for expected header size {hdrSize}");
        }
        else
        {
            // PC zones store everything little-endian; console zones are big-endian.
            Func<byte[], int, uint> readU32 = isPC ? (Func<byte[], int, uint>)ReadU32LE : ReadU32BE;

            uint zoneSize     = readU32(zone, 0x00);
            uint blockTemp    = readU32(zone, 0x08);
            uint blockLarge   = readU32(zone, 0x18);
            uint blockVertex  = hdrSize >= 0x34 ? readU32(zone, 0x20) : 0;
            int  slOffset     = format.ScriptCountOffset;
            uint scriptCount  = readU32(zone, slOffset);
            uint assetCount   = readU32(zone, format.AssetCountOffset);

            if (format.Is64Bit) Console.WriteLine("  Zone layout:        64-bit (16-byte pool records)");
            Console.WriteLine($"  Header size:        {hdrSize} (0x{hdrSize:X})");
            Console.WriteLine($"  Endianness:         {(isPC ? "little-endian (PC)" : "big-endian (console)")}");
            Console.WriteLine($"  ZoneSize:           0x{zoneSize:X8} ({zoneSize:N0})");
            Console.WriteLine($"  BlockSizeTemp:      0x{blockTemp:X8}");
            Console.WriteLine($"  BlockSizeLarge:     0x{blockLarge:X8}");
            if (hdrSize >= 0x34)
                Console.WriteLine($"  BlockSizeVertex:    0x{blockVertex:X8}");
            Console.WriteLine($"  ScriptStringCount:  {scriptCount}");
            Console.WriteLine($"  AssetCount:         {assetCount}");

            // PC and Wii allocations are zone-specific.
            if (!isPC && !isWii)
            {
                uint expected = ExpectedMemAlloc1(gv, isXbox360);
                if (expected != 0 && blockTemp != expected)
                    issues.Add($"Zone BlockSizeTemp 0x{blockTemp:X} != expected 0x{expected:X} for {info.GameName} {info.Platform}");
            }

            bool wawConsole = gv == GameVersion.WaW && !isPC && !isWii;
            bool located = ZoneAssetPool.TryLocate(zone, gv, isXbox360, isPC, isWii, out _, out int poolStart);
            if (gv == GameVersion.Ghosts)
            {
                assetCount = GhostsZoneLayout.ReadHeaderCounts(zone).assetCount;
                poolStart = GhostsZoneLayout.LocatePool(zone);
                located = poolStart >= 0;
            }
            if (!located && assetCount != 0)
                issues.Add(wawConsole ? "Could not locate the WaW asset table from the inline script-string list." :
                    "Could not locate the asset table after the script strings.");
            else if (located && assetCount > 0 && assetCount <= 100_000 &&
                assetCount <= (zone.Length - poolStart) / format.RecordSize)
            {
                WaWStringReferences? references = null;
                var catalog = wawConsole
                    ? isXbox360
                        ? ZoneAssetCatalog.ReadWaWXbox360(zone, poolStart, (int)assetCount, out references)
                        : WaWPs3Validator.VerifyStructure(zone, out references).Catalog
                    : ZoneAssetCatalog.FromTable(zone, poolStart, (int)assetCount, gv, isXbox360, isPC, isWii);

                int poolEnd = poolStart + (int)assetCount * format.RecordSize;
                Console.WriteLine();
                Console.WriteLine("== Asset Pool ==");
                Console.WriteLine($"  Range:    0x{poolStart:X} .. 0x{poolEnd:X}");
                Console.WriteLine($"  Entries:  {assetCount}");
                var layouts = catalog.Entries.Select(entry => entry.Order).Distinct().Select(order => order switch
                {
                    AssetRecordOrder.TypeFirst => "[type][ptr]",
                    AssetRecordOrder.PointerFirst => "[ptr][type]",
                    _ => "invalid"
                });
                Console.WriteLine($"  Layout:   {string.Join(", ", layouts)}");
                Console.WriteLine("  Type counts:");
                foreach (var group in catalog.Entries.GroupBy(row => row.TypeId).OrderByDescending(g => g.Count()))
                    Console.WriteLine($"    0x{group.Key:X2}  count={group.Count()}  {group.First().TypeName}");
                Console.WriteLine();
                Console.WriteLine(catalog.FormatCoverage());
                if (references != null)
                    PrintWaWConsoleAssetRanges(zone, poolStart, assetCount, blockLarge, references, isXbox360);
                if (showAssetRanges && catalog.Total.Verified > 0)
                    PrintAssetRanges(catalog, gv == GameVersion.MW2 && !isPC && !isXbox360 && !isWii);
            }
        }

        if (issues.Count > 0)
        {
            Console.WriteLine();
            PrintIssues(issues);
        }
    }

    static void PrintWaWConsoleAssetRanges(byte[] zone, int poolStart, uint assetCount, uint blockLarge, WaWStringReferences references, bool xbox)
    {
        Console.WriteLine();
        Console.WriteLine($"== WaW {(xbox ? "Xbox 360" : "PS3")} Asset Range Verification ==");
        if (references.VerifiedEndOffset == 0)
        {
            Console.WriteLine("  Could not begin range verification using the inline asset table and block sizes.");
            return;
        }

        Console.WriteLine($"  {references.VerifiedAssetCount} of {assetCount} asset ranges verified");
        Console.WriteLine($"  Verified data end: 0x{references.VerifiedEndOffset:X}");
        string blockStatus = references.VerifiedEndBlockOffset == blockLarge
            ? " [matches header]"
            : references.VerifiedAssetCount == assetCount ? " [differs from header]" : "";
        Console.WriteLine($"  Block 4 cursor:    0x{references.VerifiedEndBlockOffset:X} / 0x{blockLarge:X}{blockStatus}");
        if (!xbox) Console.WriteLine($"  TechSets read:     {references.TechSets.Count}");
        if (references.VerifiedAssetCount < assetCount)
        {
            int index = references.VerifiedAssetCount;
            uint type = ReadU32BE(zone, poolStart + index * ZoneAssetPool.RecordSize);
            var assetType = ZoneAssetCatalog.TypeName(type, GameVersion.WaW, xbox, false, false);
            Console.WriteLine($"  Stopped before record {index + 1} ({assetType}, type 0x{type:X2}).");
        }

    }

    static void PrintAssetRanges(ZoneAssetCatalog catalog, bool iw4)
    {
        Console.WriteLine();
        Console.WriteLine("  Record  Type                      Pool offset  Start        End (excl.)  Size        Name");
        foreach (var entry in catalog.Entries)
        {
            if (entry.Body is not { Verified: true } range)
            {
                if (iw4) Console.WriteLine($"  {entry.Index + 1,6}  {entry.TypeName,-24}  0x{entry.PoolOffset:X8}   {entry.Level} · {entry.Detail}");
                continue;
            }
            string size = $"0x{range.EndOffset - range.StartOffset:X}";
            string name = (range.Name ?? entry.DisplayName).Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
            Console.WriteLine($"  {entry.Index + 1,6}  {entry.TypeName,-24}  0x{entry.PoolOffset:X8}   0x{range.StartOffset:X8}   0x{range.EndOffset:X8}   {size,-10}  {name}");
            if (iw4)
            {
                Console.WriteLine($"          {entry.Level} · {entry.Detail}");
                foreach (var field in range.MissingFields)
                    Console.WriteLine($"          {field}");
            }
        }
    }

    static void PrintIssues(List<string> issues)
    {
        Console.WriteLine("== Issues Detected ==");
        foreach (var s in issues)
            Console.WriteLine($"  ! {s}");
    }

    static uint ExpectedMemAlloc1(GameVersion gv, bool isXbox360)
    {
        return gv switch
        {
            GameVersion.CoD4 => FastFileLib.GameDefinitions.CoD4Definition.MemAlloc1Value,
            GameVersion.WaW  => isXbox360 ? FastFileLib.GameDefinitions.CoD5Definition.Xbox360MemAlloc1Value
                                          : FastFileLib.GameDefinitions.CoD5Definition.MemAlloc1Value,
            // MW2 (IW4) computes MemAlloc per zone — no fixed value to validate against.
            _ => 0
        };
    }

    // -----------------------------------------------------------------
    //  decompress / compress
    // -----------------------------------------------------------------

    static int DecompressCommand(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: ffcli decompress <file.ff> [output.zone]");
            return 1;
        }

        string inputPath = args[0];
        if (!File.Exists(inputPath))
        {
            Console.Error.WriteLine($"File not found: {inputPath}");
            return 1;
        }

        string outputPath = args.Length > 1 ? args[1] : Path.ChangeExtension(inputPath, ".zone");

        Console.WriteLine($"Decompressing: {Path.GetFileName(inputPath)}");
        var info = FastFileInfo.FromFile(inputPath);
        Console.WriteLine($"  Game: {info.GameName}, Platform: {info.Platform}");

        // Use FastFileProcessor (writes to file directly) - handles all platforms
        FastFileProcessor.Decompress(inputPath, outputPath);
        long outputSize = new FileInfo(outputPath).Length;

        Console.WriteLine($"  Output: {outputPath}");
        Console.WriteLine($"  Zone size: {FastFileInfo.FormatFileSize(outputSize)}");
        return 0;
    }

    static int CompressCommand(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: ffcli compress <file.zone> <output.ff> [options]");
            return 1;
        }

        string inputPath = args[0];
        string outputPath = args[1];
        if (!File.Exists(inputPath))
        {
            Console.Error.WriteLine($"File not found: {inputPath}");
            return 1;
        }

        // Auto-detect game + platform via the lib's shared DetectFromZone (same detection
        // the editor's "Compress Zone to FF" flow uses). --game / --platform / --signed
        // overrides applied below — explicit user choice always wins.
        byte[] zoneBytes = File.ReadAllBytes(inputPath);
        var (gameVersion, platform) = FastFileSaveService.DetectFromZone(zoneBytes);
        bool signed = false;
        string? originalFf = null;

        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i].ToLower())
            {
                case "--game":
                    if (i + 1 >= args.Length) { Console.Error.WriteLine("--game requires a value"); return 1; }
                    gameVersion = args[++i].ToLower() switch
                    {
                        "cod4" => GameVersion.CoD4,
                        "waw" or "cod5" => GameVersion.WaW,
                        "mw2" => GameVersion.MW2,
                        _ => throw new ArgumentException($"Unknown game: {args[i]}")
                    };
                    break;
                case "--platform":
                    if (i + 1 >= args.Length) { Console.Error.WriteLine("--platform requires a value"); return 1; }
                    platform = args[++i].ToLower() switch
                    {
                        "ps3" => "PS3",
                        "xbox" or "xbox360" => "Xbox360",
                        "pc" => "PC",
                        "wii" => "Wii",
                        _ => throw new ArgumentException($"Unknown platform: {args[i]}")
                    };
                    break;
                case "--signed":
                    signed = true;
                    platform = "Xbox360";
                    break;
                case "--original":
                    if (i + 1 >= args.Length) { Console.Error.WriteLine("--original requires a file path"); return 1; }
                    originalFf = args[++i];
                    break;
            }
        }

        if (signed && string.IsNullOrEmpty(originalFf))
        {
            Console.Error.WriteLine("Signed format requires --original <file.ff>");
            return 1;
        }

        Console.WriteLine($"Compressing: {Path.GetFileName(inputPath)}");
        Console.WriteLine($"  Game: {gameVersion}, Platform: {platform}");

        // The lib's save service is the single canonical entry point — it routes through
        // FastFileProcessor.Recompress which handles every platform variant (single zlib
        // for PC/Wii and WaW Xbox 360 updates, console block framing, and MW2 headers).
        // Editor uses the same call.
        FastFileSaveService.Save(inputPath, outputPath, gameVersion, platform, signed, originalFf);
        Console.WriteLine("  Verified all reopened bytes against the input zone.");

        Console.WriteLine($"  Output: {outputPath}");
        Console.WriteLine($"  FF size: {FastFileInfo.FormatFileSize(new FileInfo(outputPath).Length)}");
        return 0;
    }

    // -----------------------------------------------------------------
    //  list / extract / patch
    // -----------------------------------------------------------------

    static int ListCommand(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: ffcli list <file.ff|.zone>");
            return 1;
        }

        string inputPath = args[0];
        if (!File.Exists(inputPath))
        {
            Console.Error.WriteLine($"File not found: {inputPath}");
            return 1;
        }

        bool verbose = args.Any(a => a == "-v" || a == "--verbose");

        byte[] zoneData = LoadZoneData(inputPath);
        var rawFiles = ReadRawFiles(inputPath, zoneData, out _, out _);

        Console.WriteLine();
        Console.WriteLine($"Found {rawFiles.Count} raw file(s):");
        Console.WriteLine();

        if (verbose)
        {
            Console.WriteLine($"{"Name",-50} {"Offset",10} {"Size",10} {"OnDisk",10}");
            Console.WriteLine(new string('-', 83));
            foreach (var rf in rawFiles)
            {
                int onDisk = rf.CompressedSize > 0 ? rf.CompressedSize : rf.DataSize;
                Console.WriteLine($"{rf.Name,-50} {rf.DataOffset,10} {rf.DataSize,10} {onDisk,10}");
            }
        }
        else
        {
            foreach (var rf in rawFiles) Console.WriteLine($"  {rf.Name}");
        }
        return 0;
    }

    static int ExtractCommand(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: ffcli extract <file.ff|.zone> <output_dir>");
            return 1;
        }

        string inputPath = args[0];
        string outputDir = args[1];
        if (!File.Exists(inputPath))
        {
            Console.Error.WriteLine($"File not found: {inputPath}");
            return 1;
        }

        string? filter = null;
        bool flat = false;
        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i].ToLower())
            {
                case "--filter":
                    if (i + 1 >= args.Length) { Console.Error.WriteLine("--filter requires a pattern"); return 1; }
                    filter = args[++i];
                    break;
                case "--flat":
                    flat = true;
                    break;
            }
        }

        byte[] zoneData = LoadZoneData(inputPath);
        var rawFiles = ReadRawFiles(inputPath, zoneData, out _, out _);
        if (!string.IsNullOrEmpty(filter))
            rawFiles = rawFiles.Where(rf => rf.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        Console.WriteLine($"Extracting {rawFiles.Count} file(s) to {outputDir}");
        Directory.CreateDirectory(outputDir);

        // Duplicate pool names and --flat can both collapse distinct records.
        var outputs = new RawFileExportPaths(outputDir);
        int extracted = 0;
        foreach (var rf in rawFiles)
        {
            string name = rf.Name.Replace('\\', '/');
            if (flat) name = Path.GetFileName(name);
            string outputPath = outputs.Reserve(name, rf.HeaderOffset);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            File.WriteAllBytes(outputPath, rf.Data);
            Console.WriteLine($"  {Path.GetRelativePath(outputDir, outputPath)}");
            extracted++;
        }

        Console.WriteLine($"Extracted {extracted} file(s).");
        return 0;
    }

    static int PatchCommand(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: ffcli patch <file.zone> <rawfile_name> <content_file> [--keep-allocation | --add]");
            return 1;
        }

        string zonePath = args[0];
        string rawFileName = args[1];
        string contentPath = args[2];

        if (!File.Exists(zonePath)) { Console.Error.WriteLine($"Zone file not found: {zonePath}"); return 1; }
        if (!File.Exists(contentPath)) { Console.Error.WriteLine($"Content file not found: {contentPath}"); return 1; }

        if (Path.GetExtension(zonePath).ToLowerInvariant() is ".ff" or ".ffm")
            throw new InvalidDataException("Patch requires a decompressed zone. Decompress the FastFile first.");
        var zoneData = File.ReadAllBytes(zonePath);
        bool isPC = FastFileInfo.IsZoneDataPC(zoneData);
        byte[] newContent = File.ReadAllBytes(contentPath);
        var rawFiles = ReadRawFiles(zonePath, zoneData, out Platform? wawPlatform, out var catalog);
        var format = FastFileSaveService.DetectFromZone(zoneData, GameVersion.Unknown);
        bool mw2Ps3 = format == (GameVersion.MW2, "PS3");
        if (args.Skip(3).Contains("--add"))
        {
            if (!mw2Ps3 || args.Length != 4)
                throw new InvalidDataException("--add requires an MW2 PS3 zone and cannot be combined with other options.");
            var added = Mw2Ps3RawFileEditor.Add(zoneData, rawFileName, newContent);
            Mw2Ps3RawFileEditor.Save(added, zonePath, null);
            Console.WriteLine($"Added: {rawFileName} ({newContent.Length} bytes).");
            return 0;
        }
        var matches = rawFiles.Where(rf => rf.Name.Equals(rawFileName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0)
            matches = rawFiles.Where(rf => rf.Name.EndsWith("/" + rawFileName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length > 1)
            throw new InvalidDataException($"Raw file name is ambiguous: {string.Join(", ", matches.Select(file => file.Name))}.");
        var target = matches.SingleOrDefault();

        if (target == null)
        {
            Console.Error.WriteLine($"Raw file not found: {rawFileName}");
            Console.Error.WriteLine("Available files:");
            foreach (var rf in rawFiles.Take(10)) Console.Error.WriteLine($"  {rf.Name}");
            if (rawFiles.Count > 10) Console.Error.WriteLine($"  ... and {rawFiles.Count - 10} more");
            return 1;
        }

        if (mw2Ps3)
        {
            var updated = Mw2Ps3RawFileEditor.Replace(zoneData,
                new Dictionary<int, byte[]> { [target.HeaderOffset] = newContent }, args.Skip(3).Contains("--keep-allocation"));
            Mw2Ps3RawFileEditor.Save(updated, zonePath, null);
            Console.WriteLine($"Patched: {target.Name} ({target.DataSize} -> {newContent.Length} bytes).");
            return 0;
        }

        bool cod4Ps3 = format == (GameVersion.CoD4, "PS3");
        if (wawPlatform != null || cod4Ps3)
        {
            int contentLength = newContent.Length;
            if (args.Skip(3).Contains("--keep-allocation"))
            {
                if (newContent.Length > target.DataSize)
                    throw new InvalidDataException("The replacement is larger than the current allocation.");
                Array.Resize(ref newContent, target.DataSize);
            }
            if (cod4Ps3)
            {
                CoD4Ps3RawFileEditor.Save(zoneData, zonePath, null,
                    new Dictionary<int, byte[]> { [target.HeaderOffset] = newContent });
            }
            else if (wawPlatform is { } platform && platform != Platform.PS3)
            {
                WaWFixedLayoutSave.Save(zoneData, platform, zonePath, null,
                    new Dictionary<int, byte[]> { [target.HeaderOffset] = newContent },
                    new Dictionary<int, string>(), [],
                    rawAllocations: new Dictionary<int, int> { [target.HeaderOffset] = newContent.Length });
            }
            else
            {
                byte[] updated = WaWPs3RawFileEditor.Replace(zoneData, target.HeaderOffset, newContent);
                File.WriteAllBytes(zonePath, updated);
            }
            Console.WriteLine($"Patched: {target.Name} ({contentLength} content bytes, allocation {target.DataSize} -> {newContent.Length}).");
            return 0;
        }

        // Compute the on-disk payload for the new content. MW2 entries store payloads
        // zlib-compressed; preserve that compression state so the engine can read it.
        byte[] newPayload;
        uint newCompressedLen;
        if (target.WasCompressed)
        {
            newPayload = FastFileLib.CompressionHelper.CompressZlib(newContent);
            newCompressedLen = (uint)newPayload.Length;
        }
        else
        {
            newPayload = newContent;
            newCompressedLen = 0;  // 0 = stored uncompressed (engine reads len bytes raw)
        }

        int oldOnDiskSize = target.CompressedSize > 0 ? target.CompressedSize : target.DataSize;
        int newOnDiskSize = newPayload.Length;
        int delta = newOnDiskSize - oldOnDiskSize;

        if (delta != 0 && catalog.Total.Verified != catalog.Total.Total)
            throw new InvalidDataException("Cannot move data past an unverified asset. Use a replacement with the same stored length.");

        Console.WriteLine($"Patching: {target.Name}");
        Console.WriteLine($"  Old uncompressed: {target.DataSize}  on-disk: {oldOnDiskSize}");
        Console.WriteLine($"  New uncompressed: {newContent.Length}  on-disk: {newOnDiskSize}  delta: {delta:+#;-#;0}");

        // Build the new zone with the payload swapped in. Tail (everything after the
        // old payload) shifts by `delta` so other rawfiles + footer stay intact.
        byte[] newZone;
        if (delta == 0)
        {
            newZone = zoneData;
            Buffer.BlockCopy(newPayload, 0, newZone, target.DataOffset, newOnDiskSize);
        }
        else
        {
            newZone = new byte[zoneData.Length + delta];
            Buffer.BlockCopy(zoneData, 0, newZone, 0, target.DataOffset);
            Buffer.BlockCopy(newPayload, 0, newZone, target.DataOffset, newOnDiskSize);
            int tailStart = target.DataOffset + oldOnDiskSize;
            Buffer.BlockCopy(zoneData, tailStart, newZone, target.DataOffset + newOnDiskSize, zoneData.Length - tailStart);
        }

        // Update the rawfile entry's size field(s). For MW2 (HeaderSize >= 16) we also
        // need to update compressedLen at SizeOffset - 4. Endianness is LE on PC.
        WriteSizeField(newZone, target.SizeOffset, (uint)newContent.Length, isPC);
        if (target.HeaderSize >= 16)
            WriteSizeField(newZone, target.SizeOffset - 4, newCompressedLen, isPC);

        // Update zone-level ZoneSize @ 0x00 and BlockSizeLarge @ 0x18 by delta.
        // Other XFile block sizes are pool hints for non-rawfile asset categories —
        // don't need to change when a rawfile grows/shrinks.
        if (delta != 0)
        {
            uint zoneSize = ReadSizeField(newZone, 0x00, isPC);
            uint blockLarge = ReadSizeField(newZone, 0x18, isPC);
            WriteSizeField(newZone, 0x00, (uint)((long)zoneSize + delta), isPC);
            WriteSizeField(newZone, 0x18, (uint)((long)blockLarge + delta), isPC);
        }

        var reopened = ReadRawFiles(zonePath, newZone, out _, out var updatedCatalog);
        if (updatedCatalog.Total.Verified != catalog.Total.Verified || reopened.Count != rawFiles.Count ||
            !reopened.Any(file => file.HeaderOffset == target.HeaderOffset && file.Name == target.Name &&
                file.Data.AsSpan().SequenceEqual(newContent)))
            throw new InvalidDataException("The patched zone did not pass the structural re-read. The original was left unchanged.");
        File.WriteAllBytes(zonePath, newZone);
        Console.WriteLine($"  Patched successfully. Zone size: {zoneData.Length} -> {newZone.Length}");
        return 0;
    }

    /// <summary>
    /// Writes a 32-bit unsigned int to <paramref name="data"/> at <paramref name="offset"/>
    /// using little-endian for PC zones, big-endian otherwise. The rawfile scanner reads
    /// sizes with the same rule — keeps reads and writes in sync.
    /// </summary>
    static void WriteSizeField(byte[] data, int offset, uint value, bool isPC)
        => FastFileConstants.WriteUInt32(data, offset, value, littleEndian: isPC);

    static uint ReadSizeField(byte[] data, int offset, bool isPC)
        => FastFileConstants.ReadUInt32(data, offset, littleEndian: isPC);

    // -----------------------------------------------------------------
    //  Helpers
    // -----------------------------------------------------------------

    /// <summary>
    /// Expands shell-style globs (* and ?) in file path arguments. Non-glob paths are
    /// passed through unchanged. Resolves relative to the current working directory.
    /// </summary>
    static List<string> ExpandFileArgs(IEnumerable<string> patterns)
    {
        var results = new List<string>();
        foreach (var pat in patterns)
        {
            if (!pat.Contains('*') && !pat.Contains('?'))
            {
                if (File.Exists(pat)) results.Add(pat);
                else Console.Error.WriteLine($"File not found: {pat}");
                continue;
            }

            string dir = Path.GetDirectoryName(pat) ?? "";
            string filePattern = Path.GetFileName(pat);
            if (string.IsNullOrEmpty(dir)) dir = ".";
            if (!Directory.Exists(dir))
            {
                Console.Error.WriteLine($"Directory not found: {dir}");
                continue;
            }
            foreach (var f in Directory.EnumerateFiles(dir, filePattern))
                results.Add(f);
        }
        return results;
    }

    static byte[] LoadZoneData(string inputPath)
    {
        string ext = Path.GetExtension(inputPath).ToLower();
        if (ext == ".ff" || ext == ".ffm")
        {
            Console.WriteLine($"Decompressing {Path.GetFileName(inputPath)}...");
            return DecompressFf(inputPath);
        }
        return File.ReadAllBytes(inputPath);
    }

    static (byte[] data, GameVersion game, bool pc, bool xbox, bool wii) LoadZoneContext(string path, bool mw2Ps3)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".ff" or ".ffm")
        {
            var info = FastFileInfo.FromFile(path);
            return (DecompressFf(path), info.GameVersion, info.IsPC, info.Platform == "Xbox 360", info.IsWii);
        }
        var data = File.ReadAllBytes(path);
        var game = FastFileInfo.DetectGameFromZoneData(data);
        bool pc = FastFileInfo.IsZoneDataPC(data);
        if (mw2Ps3 && ext == ".zone" && game == GameVersion.Unknown && !pc)
            return (data, GameVersion.MW2, false, false, false);
        return (data, game, pc, FastFileInfo.IsZoneDataXbox360(data), FastFileInfo.IsZoneDataWii(data));
    }

    static IReadOnlyList<RawFileLocation> ReadRawFiles(string inputPath, byte[] zone, out Platform? wawPlatform,
        out ZoneAssetCatalog catalog)
    {
        var info = Path.GetExtension(inputPath).ToLowerInvariant() is ".ff" or ".ffm"
            ? FastFileInfo.FromFile(inputPath) : null;
        var (game, platform) = info == null ? FastFileSaveService.DetectFromZone(zone, GameVersion.Unknown)
            : (info.GameVersion, info.Platform);
        bool pc = platform == "PC";
        bool xbox = platform is "Xbox360" or "Xbox 360";
        // Retail PS3 maps may have per-zone allocation sizes. Require a complete walk
        // and exact block accounting before identifying an otherwise unknown zone.
        if (game == GameVersion.Unknown && info == null && platform == "PS3")
        {
            var refs = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
            if (refs.VerifiedEndOffset > 0 &&
                refs.VerifiedAssetCount == ReadU32BE(zone, FastFileConstants.GetAssetCountOffset(GameVersion.WaW, false, false)) &&
                refs.VerifiedEndBlockOffset == ReadU32BE(zone, FastFileConstants.BlockSizeLargeOffset))
                game = GameVersion.WaW;
        }
        wawPlatform = game != GameVersion.WaW ? null :
            xbox ? Platform.Xbox360 : pc ? Platform.PC : platform == "Wii" ? Platform.Wii :
            platform == "PS3" ? Platform.PS3 : null;
        catalog = ZoneAssetCatalog.FromZone(zone, game, xbox, pc, platform == "Wii");
        var files = RawFileScanner.ReadVerified(zone, catalog, game, pc, includeFooter: false);
        var first = catalog.Entries.FirstOrDefault(e => !e.Verified);
        if (first != null)
            Console.Error.WriteLine($"Partial parse. First unverified record #{first.Index + 1} ({first.TypeName}) at 0x{first.PoolOffset:X}. Only verified raw files are shown.");
        else if (catalog.Entries.Count == 0)
            Console.Error.WriteLine("No readable asset table. No raw files were verified.");
        if (catalog.Entries.Any(e => e.TypeName == "rawfile" && e.Verified && !e.IsReference && !e.IsZoneFooter &&
            e.Level != AssetParseLevel.Full))
            Console.Error.WriteLine("Some raw file ranges have undecoded payloads. Those files are omitted.");
        return files;
    }

    /// <summary>
    /// Decompresses an FF using FastFileProcessor (handles all platforms: PS3 blocks,
    /// PC single-stream, MW2, signed Xbox 360 streaming, Wii). The older Decompressor
    /// class only handles block format and chokes on PC files.
    /// </summary>
    static byte[] DecompressFf(string inputPath)
    {
        string tempZone = Path.GetTempFileName();
        try
        {
            FastFileProcessor.Decompress(inputPath, tempZone);
            return File.ReadAllBytes(tempZone);
        }
        finally
        {
            try { File.Delete(tempZone); } catch { /* ignore */ }
        }
    }

    static uint ReadU32BE(byte[] data, int offset) => FastFileConstants.ReadUInt32BigEndian(data, offset);

    static uint ReadU32LE(byte[] data, int offset) => FastFileConstants.ReadUInt32LittleEndian(data, offset);

    static string HexBytes(byte[] data, int offset, int length)
    {
        var sb = new StringBuilder(length * 3);
        for (int i = 0; i < length && offset + i < data.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(data[offset + i].ToString("X2"));
        }
        return sb.ToString();
    }

}
