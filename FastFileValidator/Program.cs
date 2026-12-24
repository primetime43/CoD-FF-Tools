using FastFileLib;

const string usage = """
    ffvalidate <file.ff|file.zone> [--expect-zone <file.zone>] [--provider <file.ff|file.zone>]...
               [--complete-load-set] [--json]
    Check one saved World at War PS3 file with ffvalidate patch_mp.ff
    Only the file to check is required. Zone reads and GSC/CSC checks run offline.
    --provider adds a companion file to look up external assets and scripts.
    --complete-load-set treats missing references as errors. Use only with all companion files available.
    --expect-zone compares the decompressed bytes with the zone used to build the FastFile.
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
var providers = new List<string>();
bool complete = false, json = false;
for (int index = 1; index < args.Length; index++)
{
    switch (args[index])
    {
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
        default:
            return UsageError($"Invalid argument: {args[index]}");
    }
}

var report = WaWPs3Validator.Validate(args[0], providers, expected, complete);
if (json)
{
    Console.WriteLine(report.ToJson());
}
else
{
    Console.WriteLine($"{report.Status} · {report.Input}");
    if (report.VerifiedFastFileBlocks is int blocks)
        Console.WriteLine($"FastFile header and framing verified: {blocks:N0} blocks");
    if (report.Structure is { } structure)
    {
        if (structure.Header is { } header)
            Console.WriteLine($"XFile size: 0x{header.ZoneSize:X} · XAssetList script strings: {header.ScriptStringCount:N0}");
        Console.WriteLine($"Asset records read: {structure.VerifiedAssets}/{structure.DeclaredAssets}");
        foreach (var block in structure.Blocks)
            Console.WriteLine($"Block {block.Index} · {block.Purpose} · 0x{block.RequiredBytes:X} required / 0x{block.DeclaredBytes:X} declared" +
                (block.Complete ? "" : " · partial read"));
        Console.WriteLine($"Verified packed pointers: {report.VerifiedPackedPointers}");
        Console.WriteLine($"Of these, asset table aliases: {structure.VerifiedAssetAliases:N0}");
        Console.WriteLine($"Script sources parsed: {report.ParsedScripts}/{report.ScriptAssets} · Provider scripts visited: {report.ProviderScripts}");
        if (report.ScriptLinks is { } links)
        {
            Console.WriteLine($"Script targets linked: {links.ScriptTargets:N0} · Native names matched: {links.NativeNames:N0} · Unresolved: {links.Unresolved:N0} · Indirect calls: {links.IndirectCalls:N0}");
            Console.WriteLine("Retail script compiler: not run");
        }
    }
    if (report.MatchesExpectedZone is bool matches)
        Console.WriteLine($"Expected zone bytes: {(matches ? "match" : "differ")}");
    foreach (var issue in report.Issues)
        Console.WriteLine($"{issue.Severity} {issue.Code}{(issue.ZoneOffset is int offset ? $" at 0x{offset:X}" : "")}: {issue.Message}");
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
