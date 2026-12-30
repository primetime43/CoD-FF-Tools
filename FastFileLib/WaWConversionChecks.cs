using System.Text;

namespace FastFileLib;

public sealed record WaWConversionFinding(string Category, string File, int Line, string Detail, string Advice)
{
    public override string ToString() => $"{Category} · {File}:{Line} · {Detail} {Advice}";
}

/// <summary>Static portability checks against the scripts that will actually be in the new copy.</summary>
internal sealed class WaWConversionChecks
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly Platform _target;
    private readonly WaWScriptDocument[] _incoming, _retained;
    private readonly HashSet<string> _sourceAssets, _targetAssets;
    private readonly List<WaWConversionFinding> _configs = [];
    private readonly bool _hasBase;
    private readonly WaWCompatibilityDatabase _database;
    private static readonly WaWConversionRules Rules = WaWConversionRules.Default;

    internal WaWConversionChecks(WaWPatch source, WaWPatch? original, Platform target, IEnumerable<string>? references)
    {
        _target = target;
        _hasBase = original != null;
        _incoming = Scripts(source);
        _retained = original == null ? [] : Scripts(original);
        _database = new(source, original, target, references);
        _database.ObserveTarget(_retained);
        _sourceAssets = source.Definitions;
        _targetAssets = _database.TargetAssets;
        if (original != null)
        {
            _targetAssets.UnionWith(original.Definitions);
            foreach (var menu in original.Menus) _targetAssets.Add("menu:" + menu.Name);
        }
        foreach (var file in source.Raw.Where(r => r.Name.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)))
        {
            using var reader = new StringReader(Encoding.Latin1.GetString(file.Data).TrimEnd('\0'));
            int line = 0;
            while (reader.ReadLine() is string command)
                Bindings(_configs, file.Name, ++line, command);
        }

        static WaWScriptDocument[] Scripts(WaWPatch patch) => patch.Raw
            .Where(r => WaWScriptDocument.IsScript(r.Name))
            .Select(r => new WaWScriptDocument(r.Name, Encoding.Latin1.GetString(r.Data))).ToArray();
    }

    internal Dictionary<string, string> ScriptUsers()
    {
        var users = new Dictionary<string, string>(Names);
        foreach (var doc in _incoming)
            foreach (string path in doc.Reader.Includes.Keys.Concat(doc.Reader.Calls.Select(c => c.Path).OfType<string>()))
                users.TryAdd(path + Path.GetExtension(doc.Name), doc.Name);
        return users;
    }

    internal WaWConversionAnalysis Analyze(WaWImportReview? selection = null)
    {
        var selected = selection?.Changes.Where(c => c.Selected && c.Type == "rawfile")
            .Select(c => WaWScriptDocument.Normalize(c.Name)).ToHashSet(Names);
        bool Include(string name) => selected == null || selected.Contains(WaWScriptDocument.Normalize(name));
        var removed = selection?.BaseOnlyScripts.Where(s => s.Remove)
            .Select(s => WaWScriptDocument.Normalize(s.Name)).ToHashSet(Names) ?? new(Names);
        var incoming = _incoming.Where(d => Include(d.Name)).ToArray();
        var retained = _retained.Where(d => !Include(d.Name) && !removed.Contains(d.Name)).ToArray();
        var output = incoming.Concat(retained).ToArray();
        var available = output.Select(d => d.Name).ToHashSet(Names);
        var providers = _database.Providers.Where(d => !available.Contains(d.Name)).ToArray();
        var workspace = new WaWScriptWorkspace(output.Concat(providers));
        available.UnionWith(providers.Select(d => d.Name));
        var functions = new List<WaWConversionFinding>();
        var sourceNames = _incoming.Select(d => d.Name).ToHashSet(Names);
        var findings = new List<WaWConversionFinding>();
        foreach (var doc in output)
        {
            bool imported = Include(doc.Name);
            if (!imported && removed.Count == 0) continue;
            var paths = new HashSet<string>(Names);
            void Reference(string path, int offset)
            {
                string file = path + Path.GetExtension(doc.Name);
                if (!paths.Add(file) || available.Contains(file)) return;
                bool dropped = removed.Contains(file);
                if (!imported && !dropped) return;
                string advice = dropped ? "Keep this base script or provide it in a companion FastFile." :
                    sourceNames.Contains(file) ? "Include the source script or supply it separately." :
                    "Check companion FastFiles for this path.";
                findings.Add(new("Script", doc.Name, doc.LineAt(offset),
                    dropped ? $"References removed script {file}." : $"Cannot find {file} in the planned output.", advice));
            }
            foreach (var (path, offset) in doc.Reader.Includes) Reference(path, offset);
            var classified = new Dictionary<string, WaWConversionFinding>(Names);
            var unknown = new HashSet<int>();
            foreach (var call in doc.Reader.Calls)
            {
                if (call.Path != null) Reference(call.Path, call.Position);
                if (!imported) continue;
                string signature = $"{call.Path}::{call.Function}:{call.Method}:{call.Arguments == null}";
                if (!classified.TryGetValue(signature, out var evidence))
                {
                    evidence = _database.Classify(workspace, doc, call);
                    classified.Add(signature, evidence);
                    functions.Add(evidence);
                    if (evidence.Category == "Incompatible") findings.Add(evidence);
                    if (evidence.Category == "Unknown" && call.Path == null && Rules.PlatformHints.Contains(call.Function, Names))
                        findings.Add(evidence with { Category = "Platform" });
                    else if (evidence.Category == "Unknown") unknown.Add(call.Position);
                }
                if (call.Path != null || call.Arguments == null || evidence.Category == "Script definition") continue;
                string function = call.Function.ToLowerInvariant();
                if (Rules.CommandArguments.TryGetValue(function, out int argument))
                {
                    var action = doc.Reader.LeadingStrings(call).Skip(argument).FirstOrDefault();
                    if (action?.StartsWith('+') == true)
                        findings.Add(new("Binding", doc.Name, doc.LineAt(call.Position), $"{call.Function} uses {action}.",
                            _database.TargetControls.Explain(new("", action, ""), null, _database.SourceControls, _target)));
                }
                if (function is "getdvar" or "getdvarint" or "getdvarfloat" or "getdvarbool")
                {
                    string? dvar = doc.Reader.LeadingStrings(call).FirstOrDefault();
                    if (dvar != null && Rules.PlatformDvars.Contains(dvar, Names))
                        findings.Add(new("Platform", doc.Name, doc.LineAt(call.Position), $"Reads {dvar}.",
                            $"Check which branch runs on {_target}."));
                }
                if (!Rules.AssetCalls.TryGetValue(function, out string? type) || doc.Reader.LeadingStrings(call).FirstOrDefault() is not { Length: > 0 } asset) continue;
                string key = $"{type}:{asset}";
                if (_targetAssets.Contains(key) || !_sourceAssets.Contains(key)) continue;
                findings.Add(new("Asset", doc.Name, doc.LineAt(call.Position),
                    $"{call.Function} uses {type} '{asset}'. Its source definition will be left out.",
                    _hasBase ? "Choose a base or companion with this definition." : "Supply a target base or companion with this definition."));
            }
            if (!imported) continue;
            foreach (var issue in workspace.Check(doc))
            {
                if (issue.Code == "script-function" && issue.ZoneOffset is int pos && unknown.Contains(pos))
                    findings.Add(new("Function", doc.Name, issue.Line ?? 1, issue.ScriptReason ?? issue.Message,
                        "Check target native bindings and companion scripts."));
                if (issue.Code is "script-syntax" or "script-unsupported" or "script-ambiguous")
                    findings.Add(new("Script", doc.Name, issue.Line ?? 1, issue.ScriptReason ?? issue.Message,
                        "Check the source. Analysis of this script may be incomplete."));
            }
            foreach (var (value, position) in doc.StringLiterals())
                Bindings(findings, doc.Name, doc.LineAt(position), value, literal: true);
        }
        findings.AddRange(_configs.Where(c => Include(c.File)));
        return new(findings.Distinct().OrderBy(f => f.Category == "Binding").ThenBy(f => f.File, Names)
            .ThenBy(f => f.Line).ToArray(), functions);
    }

    private void Bindings(List<WaWConversionFinding> findings, string file, int line, string value, bool literal = false)
    {
        if (literal && value.Length > 0 && value.IndexOfAny([' ', '\t', ';', '"']) < 0 &&
            (Rules.KeyPrefixes.Any(p => value.StartsWith(p, StringComparison.OrdinalIgnoreCase)) ||
             _database.SourceControls.HasKey(value) || _database.TargetControls.HasKey(value)))
        {
            Add(new(value, "", ""));
            return;
        }
        foreach (var control in WaWControlLayouts.Parse(value)) Add(control);

        void Add(WaWControlLayouts.Control control)
        {
            var advice = _database.TargetControls.Explain(control, literal ? null : file, _database.SourceControls, _target);
            findings.Add(new("Binding", file, line, $"{control.Verb} {control.Key}".Trim(), advice));
        }
    }
}
