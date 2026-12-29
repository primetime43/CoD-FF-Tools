using FastFileLib;

const string usage = """
    ffvalidate <file.ff|file.zone> [--expect-zone <file.zone>] [--provider <file.ff|file.zone>]...
               [--game-folder <directory>] [--complete-load-set] [--json]
               [--original <working.ff|working.zone>] [--log <emulator.log>] [--target ps3|xbox360]
    Check one saved World at War PS3 or Xbox 360 file with ffvalidate patch_mp.ff
    Only the file to check is required. Zone reads and GSC/CSC checks run offline.
    --game-folder searches subfolders for matching console FastFiles to resolve assets and scripts.
    --provider adds a companion file and overrides automatic selection for the same zone name.
    --complete-load-set treats missing references as errors. Use only with all companion files available.
    --expect-zone compares the decompressed bytes with the zone used to build the FastFile.
    --original compares asset changes with a working copy. --target checks the intended platform.
    --log correlates the last 4 MiB of an RPCS3 or Xenia text log with file and script names.
    Retail compilation remains unverified.
    Exit codes: 0 passed, 1 failed, 2 usage error, 3 incomplete.
    """;

if (args.Length == 1 && args[0] is "--help" or "-h")
{
    Console.WriteLine(usage);
    return 0;
}
if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
    return UsageError("Supply an input FastFile or zone.");

string? expected = null;
string? gameFolder = null, original = null, log = null;
Platform? target = null;
var providers = new List<string>();
bool complete = false, json = false;
for (int index = 1; index < args.Length; index++)
{
    switch (args[index])
    {
        case "--original" when original == null && HasValue(index):
            original = args[++index];
            break;
        case "--log" when log == null && HasValue(index):
            log = args[++index];
            break;
        case "--target" when target == null && HasValue(index):
            target = args[++index].ToLowerInvariant() switch
            {
                "ps3" => Platform.PS3, "xbox360" => Platform.Xbox360, _ => null
            };
            if (target == null) return UsageError("Use --target ps3 or xbox360.");
            break;
        case "--json":
            json = true;
            break;
        case "--complete-load-set":
            complete = true;
            break;
        case "--expect-zone" when expected == null && HasValue(index):
            expected = args[++index];
            break;
        case "--provider" when HasValue(index):
            providers.Add(args[++index]);
            break;
        case "--game-folder" when gameFolder == null && HasValue(index):
            gameFolder = args[++index];
            break;
        default:
            return UsageError($"Invalid argument: {args[index]}");
    }
}

var report = WaWBootDiagnostics.Validate(args[0], providers, expected, complete, gameFolder, original, log, target);
if (json)
{
    Console.WriteLine(report.ToJson());
}
else
{
    Console.WriteLine($"{report.Status} · {report.Input}");
    Console.WriteLine($"Boot diagnostics · {report.Platform?.ToString() ?? "Unknown platform"}");
    Console.WriteLine(report.Boot!.Format());
    Console.WriteLine("\nValidation details");
    if (report.VerifiedFastFileBlocks is int blocks)
        Console.WriteLine($"FastFile header and framing verified: {blocks:N0} blocks");
    if (report.Structure is { } structure)
    {
        if (structure.Header is { } header)
            Console.WriteLine($"XFile size: 0x{header.ZoneSize:X} · XAssetList script strings: {header.ScriptStringCount:N0}");
        Console.WriteLine($"Asset records read: {structure.VerifiedAssets}/{structure.DeclaredAssets}");
        if (structure.Coverage.Total > 0)
            Console.WriteLine(structure.Catalog.FormatCoverage());
        foreach (var block in structure.Blocks)
            Console.WriteLine($"Block {block.Index} · {block.Purpose} · 0x{block.RequiredBytes:X} required / 0x{block.DeclaredBytes:X} declared" +
                (block.Complete ? "" : " · partial read"));
        Console.WriteLine($"Verified packed pointers: {report.VerifiedPackedPointers}");
        Console.WriteLine($"Asset table aliases: {structure.VerifiedAssetAliases:N0} · Nested aliases: {structure.VerifiedNestedAliases:N0} · Direct data pointers: {structure.VerifiedDirectPointers:N0}");
        Console.WriteLine($"Script sources parsed: {report.ParsedScripts}/{report.ScriptAssets} · Provider scripts visited: {report.ProviderScripts}");
        if (report.ScriptLinks is { } links)
        {
            Console.WriteLine($"Script targets linked: {links.ScriptTargets:N0} · Native names matched: {links.NativeNames:N0} · Unresolved: {links.Unresolved:N0} · Indirect calls: {links.IndirectCalls:N0}");
            Console.WriteLine("Retail script compiler: not run");
        }
    }
    if (report.MatchesExpectedZone is bool matches)
        Console.WriteLine($"Expected zone bytes: {(matches ? "match" : "differ")}");
    if (report.CompanionSearch is { } search)
    {
        Console.WriteLine($"Game folder: {search.Folder} · {search.Profile ?? "Unknown mode"} · {search.Selected.Count} selected automatically");
        if (search.NotFound.Count > 0)
            Console.WriteLine($"No compatible copy found: {string.Join(", ", search.NotFound)}");
        foreach (var skipped in search.Incompatible)
            Console.WriteLine($"Skipped incompatible file · {skipped}");
        foreach (var provider in report.Providers)
            Console.WriteLine($"{(provider.StructureVerified ? "Verified" : "Excluded")} · {provider.Path}");
    }
    foreach (var dependency in report.Dependencies.Where(item => item.Status != WaWDependencyStatus.Resolved))
        Console.WriteLine($"{dependency.Status} {dependency.Reference.Target.Type} {dependency.Reference.Target.Name} " +
            $"(from {dependency.Reference.SourceName} at 0x{dependency.Reference.SourceOffset:X})");
    int resolved = report.Dependencies.Count(item => item.Status == WaWDependencyStatus.Resolved);
    Console.WriteLine($"Named dependencies: {resolved}/{report.Dependencies.Count} resolved with {report.Providers.Count} provider files checked");
}
return report.Status switch { WaWValidationStatus.Passed => 0, WaWValidationStatus.Failed => 1, _ => 3 };

bool HasValue(int index) => index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal);
int UsageError(string error)
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine(usage);
    return 2;
}
