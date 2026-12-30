using System.Text;
using System.Text.Json;

namespace FastFileLib;

internal sealed record WaWConversionRules(string[] PlatformHints, string[] PlatformDvars,
    Dictionary<string, int> CommandArguments, Dictionary<string, string> AssetCalls, string[] KeyPrefixes)
{
    public static WaWConversionRules Default { get; } = Read();

    private static WaWConversionRules Read()
    {
        using var stream = typeof(WaWConversionRules).Assembly.GetManifestResourceStream("FastFileLib.WaWConversionRules.json");
        return JsonSerializer.Deserialize<WaWConversionRules>(stream!, JsonSerializerOptions.Web)!;
    }
}

public sealed record WaWConversionAnalysis(IReadOnlyList<WaWConversionFinding> Findings,
    IReadOnlyList<WaWConversionFinding> Functions);

/// <summary>Per-conversion evidence. An observed call is never treated as a native registration.</summary>
internal sealed class WaWCompatibilityDatabase
{
    private sealed record NativeRow(string Kind, string Name, string Status, string Evidence);
    private sealed record Profile(string Game, string Platform, NativeRow[] Functions);
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, NativeRow> _native = new(Names);
    private readonly Dictionary<string, string> _observed = new(Names);
    private readonly Platform _target;
    internal readonly List<WaWScriptDocument> Providers = [];
    internal readonly HashSet<string> TargetAssets = new(Names);
    internal readonly WaWControlLayouts SourceControls = new(), TargetControls = new();

    internal WaWCompatibilityDatabase(WaWPatch source, WaWPatch? original, Platform target,
        IEnumerable<string>? references)
    {
        _target = target;
        foreach (var cfg in source.Raw.Where(f => IsConfig(f.Name)))
            SourceControls.Add("Source", cfg.Name, cfg.Data);
        if (original != null)
            foreach (var cfg in original.Raw.Where(f => IsConfig(f.Name)))
                TargetControls.Add("Target base", cfg.Name, cfg.Data);

        foreach (string path in references ?? [])
        {
            if (Names.Equals(Path.GetExtension(path), ".json"))
            {
                ReadProfile(path);
                continue;
            }
            var info = FastFileInfo.FromFile(path);
            if (info.GameVersion != GameVersion.WaW || !Enum.TryParse<Platform>(info.Platform.Replace(" ", ""), out var platform)
                || platform != target && platform != source.Platform)
                throw new InvalidDataException($"{Path.GetFileName(path)} must be a WaW reference for {source.Platform} or {target}.");
            var (zone, error) = WaWDependencyFiles.TryReadZone(path, platform);
            if (zone == null) throw new InvalidDataException($"{Path.GetFileName(path)} · {error}");
            var catalog = ZoneAssetCatalog.FromZone(zone, info);
            if (catalog.Entries.Count == 0 || catalog.Entries.Any(e => e.TypeName == "rawfile" && !e.Verified))
                throw new InvalidDataException($"Cannot verify the raw file records in {Path.GetFileName(path)}.");
            if (platform == target)
                TargetAssets.UnionWith(catalog.Entries.Select(WaWPatch.DefinitionKey).OfType<string>());
            foreach (var raw in RawFileScanner.ReadVerified(zone, catalog, GameVersion.WaW, info.IsPC, includeFooter: false))
            {
                string name = Path.GetFileName(path);
                if (IsConfig(raw.Name))
                {
                    if (platform == source.Platform) SourceControls.Add(name, raw.Name, raw.Data);
                    if (platform == target) TargetControls.Add(name, raw.Name, raw.Data);
                }
                else if (platform == target && WaWScriptDocument.IsScript(raw.Name))
                    Providers.Add(new(raw.Name, Encoding.Latin1.GetString(raw.Data), name));
            }
        }

        static bool IsConfig(string name) => name.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase);
    }

    private void ReadProfile(string path)
    {
        using var file = File.OpenRead(path);
        var profile = JsonSerializer.Deserialize<Profile>(file, JsonSerializerOptions.Web);
        if (profile?.Game != "WaW" || !Names.Equals(profile.Platform, _target.ToString()) ||
            profile.Functions is not { Length: > 0 })
            throw new InvalidDataException($"Choose a WaW {_target} function profile with a nonempty functions list.");
        foreach (var row in profile.Functions)
        {
            if (row == null || row.Kind is not ("gsc.global" or "gsc.method" or "csc.global" or "csc.method") ||
                row.Status is not ("supported" or "incompatible") || string.IsNullOrWhiteSpace(row.Evidence) ||
                string.IsNullOrWhiteSpace(row.Name) || !row.Name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                throw new InvalidDataException($"Invalid function evidence in {Path.GetFileName(path)}.");
            string key = $"{row.Kind}:{row.Name}";
            if (_native.TryGetValue(key, out var previous) && previous.Status != row.Status)
                throw new InvalidDataException($"Conflicting research profiles for {key}.");
            _native[key] = row with { Evidence = $"User profile {Path.GetFileName(path)} · {row.Evidence}" };
        }
    }

    private static string Kind(WaWScriptDocument doc, WaWScriptCall call) =>
        (doc.Name.EndsWith(".csc", StringComparison.OrdinalIgnoreCase) ? "csc" : "gsc") +
        (call.Method ? ".method" : ".global");

    internal void ObserveTarget(IEnumerable<WaWScriptDocument> scripts)
    {
        foreach (var doc in scripts.Concat(Providers))
            foreach (var call in doc.Reader.Calls)
                if (call.Path == null && call.Arguments != null)
                    _observed.TryAdd($"{Kind(doc, call)}:{call.Function}",
                        $"{doc.Provider ?? "Target base"} · {doc.Name}:{doc.LineAt(call.Position)}");
    }

    internal WaWConversionFinding Classify(WaWScriptWorkspace workspace, WaWScriptDocument doc, WaWScriptCall call)
    {
        string kind = Kind(doc, call);
        string label = call.Path == null ? call.Function : $"{call.Path}::{call.Function}";
        WaWConversionFinding Describe(string category, string evidence) =>
            new(category, doc.Name, doc.LineAt(call.Position), $"{label} · {kind}", evidence);

        if (workspace.Resolve(doc, call, out var owner, checkBuiltins: false) is { } definition)
            return Describe("Script definition",
                $"{owner!.Provider ?? "Planned patch"} · {owner.Name}:{owner.LineAt(definition.Offset)}");
        if (call.Path != null || call.Arguments == null)
            return Describe("Unknown", "No unique script declaration in the patch or target references.");

        string key = $"{kind}:{call.Function}";
        if (_native.TryGetValue(key, out var row))
            return Describe(row.Status == "supported" ? "Native name" : "Incompatible", $"{_target} · {row.Evidence}");
        if (call.Method && WaWScriptWorkspace.Events.Contains(call.Function, Names))
            return Describe("Script event", "Built-in script event syntax.");
        if (_target == Platform.PS3 && kind != "csc.method" &&
            WaWScriptBindings.Contains(call.Function, kind == "csc.global", call.Method))
            return Describe("Native name", "PS3 BLUS30192 SP/MP binding tables. The exact mode and signature still need verification.");
        if (_observed.TryGetValue(key, out var site))
            return Describe("Observed call", $"Used in {site}. A call site alone cannot confirm native support.");
        return Describe("Unknown", $"No registration or target example verified for {_target}. Check includes and native bindings.");
    }
}
