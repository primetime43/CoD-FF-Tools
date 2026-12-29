using System.Text;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>Follows statically named scripts through the supplied rawfile definitions.</summary>
internal sealed class WaWScriptLoad
{
    private readonly Dictionary<string, List<WaWScriptReader>> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WaWScriptReader> _roots = [];
    public int Count => _roots.Count;
    public int Parsed { get; private set; }
    public int ProviderScripts { get; private set; }

    public void Add(string file, byte[] zone, WaWStringReferences ranges, bool provider)
    {
        foreach (var asset in ranges.AssetRanges)
        {
            if (!asset.MatchesType(CoD5AssetTypePS3.rawfile) || asset.Name is not string name ||
                !WaWScriptDocument.IsScript(name))
                continue;
            // The range already verified length + 1 including the final NUL.
            int length = (int)FastFileConstants.ReadUInt32(zone, asset.StartOffset + 4, littleEndian: false);
            int start = asset.EndOffset - length - 1;
            string path = WaWScriptDocument.Normalize(name);
            // Fixed-capacity patches can pad a shorter script with zeros. Preserve
            // embedded NULs so a truncated declaration is still diagnosed.
            var source = zone.AsSpan(start, length).TrimEnd((byte)0);
            var script = new WaWScriptReader(path, Encoding.Latin1.GetString(source), start, file);
            if (!_files.TryGetValue(path, out var candidates))
                _files[path] = candidates = [];
            candidates.Add(script);
            if (!provider)
                _roots.Add(script);
        }
    }

    public int Linked { get; private set; }
    public int Builtins { get; private set; }
    public int Unresolved { get; private set; }
    public int Indirect { get; private set; }

    public void Check(bool complete, List<WaWValidationIssue> issues)
    {
        if (Count == 0) return;

        // Discover the closure first. Forward references and cyclic includes must see
        // all declarations before any call sites are checked.
        var pending = new Queue<WaWScriptReader>();
        var loaded = new Dictionary<WaWScriptReader, bool>();
        var imports = new Dictionary<WaWScriptReader, Dictionary<string, WaWScriptReader?>>();
        foreach (var root in _roots)
            if (Load(root)) Parsed++;
        while (pending.TryDequeue(out var script))
        {
            var targets = imports[script];
            foreach (var (path, position) in script.Includes)
                Resolve(path, position);
            foreach (var call in script.Calls)
                if (call.Path != null)
                    Resolve(call.Path, call.Position);

            void Resolve(string path, int position)
            {
                if (!targets.TryAdd(path, null)) return;
                string target = path + Path.GetExtension(script.Name);
                if (!_files.TryGetValue(target, out var candidates))
                {
                    issues.Add(script.Issue(position, "script-dependency",
                        $"Cannot find '{target}' in the supplied files.", incomplete: !complete) with { RequiredScript = target });
                    return;
                }

                var other = candidates[0];
                if (candidates.Any(candidate => candidate.Source != other.Source))
                {
                    issues.Add(script.Issue(position, "script-ambiguous",
                        $"Multiple different versions of '{target}' are available. Load precedence is unknown.", true));
                    return;
                }
                if (!loaded.ContainsKey(other)) ProviderScripts++;
                if (Load(other)) targets[path] = other;
            }
        }

        foreach (var script in imports.Keys)
        {
            var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var call in script.Calls)
            {
                var target = call.Path == null ? script : imports[script][call.Path];
                if (target == null)
                {
                    Unresolved++;
                    continue;
                }
                if (call.Path == null && call.Arguments != null && IsBuiltin(script, call, issues))
                {
                    Builtins++;
                    continue;
                }

                var definition = FindFunction(target, call.Function, path => imports[target][path], out string? uncertainty);
                if (definition == null)
                {
                    Unresolved++;
                    ReportUnresolved(script, target, call, uncertainty, reported, issues);
                    continue;
                }
                Linked++;
                CheckArguments(script, call, definition, issues);
            }
        }

        issues.Add(new("script-compile-unverified", WaWValidationSeverity.Incomplete,
            "Offline checks do not run the retail compiler or execute scripts. Native bindings and indirect calls require runtime verification."));

        bool Load(WaWScriptReader script)
        {
            if (loaded.TryGetValue(script, out bool success)) return success;
            var error = script.Check();
            if (error != null)
                issues.Add(error);
            else
            {
                issues.AddRange(script.Diagnostics);
                Indirect += script.IndirectCalls;
                imports.Add(script, new(StringComparer.OrdinalIgnoreCase));
                pending.Enqueue(script);
            }
            return loaded[script] = error == null;
        }
    }

    internal static void ReportUnresolved(WaWScriptReader script, WaWScriptReader target, WaWScriptCall call,
        string? uncertainty, HashSet<string> reported, List<WaWValidationIssue> issues)
    {
        if (!reported.Add($"{call.Path}::{call.Function}")) return;
        string code = uncertainty == null ? "script-function" : "script-function-unverified";
        issues.Add(script.Issue(call.Position, code,
            $"Cannot resolve '{call.Function}' in '{target.Name}'. {uncertainty ?? "No matching declaration was found."}",
            incomplete: uncertainty != null));
    }

    internal static void CheckArguments(WaWScriptReader script, WaWScriptCall call, WaWScriptReader definition,
        List<WaWValidationIssue> issues)
    {
        int parameters = definition.Functions[call.Function];
        // Retail scripts also supply extra arguments (e.g. challengeNotify).
        if (call.Arguments > parameters)
            issues.Add(script.Issue(call.Position, "script-arguments",
                $"'{call.Function}' received {call.Arguments} arguments but declares {parameters} in '{definition.Name}'.")
                with { Severity = WaWValidationSeverity.Warning });
    }

    internal static WaWScriptReader? FindFunction(WaWScriptReader script, string name,
        Func<string, WaWScriptReader?> lookup, out string? uncertainty)
    {
        uncertainty = null;
        if (script.Functions.ContainsKey(name)) return script;
        WaWScriptReader? match = null;
        foreach (string path in script.Includes.Keys)
        {
            var included = lookup(path);
            if (included == null)
                uncertainty ??= $"Include '{path}' could not be verified.";
            else if (included.Functions.ContainsKey(name))
            {
                if (match != null)
                {
                    uncertainty = $"Both '{match.Name}' and '{included.Name}' declare this function.";
                    return null;
                }
                match = included;
            }
        }
        return match;
    }

    internal static bool IsBuiltin(WaWScriptReader script, WaWScriptCall call, List<WaWValidationIssue>? issues)
    {
        if (call.Method && call.Function.ToLowerInvariant() is "waittill" or "waittillmatch" or "notify" or "endon")
        {
            if (call.Function.Equals("endon", StringComparison.OrdinalIgnoreCase) && call.Arguments != 1)
                issues?.Add(script.Issue(call.Position, "script-arguments", "'endon' requires exactly one event name."));
            else if (call.Arguments == 0)
                issues?.Add(script.Issue(call.Position, "script-arguments", $"'{call.Function}' requires an event name."));
            return true;
        }
        return WaWScriptBindings.Contains(call.Function, script.Name.EndsWith(".csc", StringComparison.OrdinalIgnoreCase), call.Method);
    }
}
