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
            if (asset.TypeId != (uint)CoD5AssetTypePS3.rawfile || asset.Name is not string name ||
                !(name.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase) ||
                  name.EndsWith(".csc", StringComparison.OrdinalIgnoreCase)))
                continue;
            // The range already verified length + 1 including the final NUL.
            int length = (int)FastFileConstants.ReadUInt32(zone, asset.StartOffset + 4, littleEndian: false);
            int start = asset.EndOffset - length - 1;
            string path = string.Join('/', name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries));
            var script = new WaWScriptReader(path, Encoding.Latin1.GetString(zone, start, length), start, file);
            if (!_files.TryGetValue(path, out var candidates))
                _files[path] = candidates = [];
            candidates.Add(script);
            if (!provider)
                _roots.Add(script);
        }
    }

    public void Check(bool complete, List<WaWValidationIssue> issues)
    {
        if (Count == 0) return;

        // Register before following dependencies. A cycle must not recompile a script.
        var pending = new Queue<WaWScriptReader>();
        var loaded = new Dictionary<WaWScriptReader, bool>();
        foreach (var root in _roots)
            if (Load(root)) Parsed++;
        while (pending.TryDequeue(out var script))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var reference in script.References)
            {
                string target = reference.Path + Path.GetExtension(script.Name);
                if (!seen.Add(target + "::" + reference.Function))
                    continue;
                if (!_files.TryGetValue(target, out var candidates))
                {
                    if (seen.Add(target))
                        issues.Add(script.Issue(reference.Position, "script-dependency",
                            $"Cannot find '{target}' in the supplied files.", incomplete: !complete));
                    continue;
                }
                var other = candidates[0];
                if (candidates.Any(candidate => candidate.Source != other.Source))
                {
                    if (seen.Add(target))
                        issues.Add(script.Issue(reference.Position, "script-ambiguous",
                            $"Multiple different versions of '{target}' are available. Load precedence is unknown.", true));
                    continue;
                }
                if (!loaded.ContainsKey(other)) ProviderScripts++;
                if (Load(other) && reference.Function is string function && !other.Defines(function))
                    issues.Add(script.Issue(reference.Position, "script-function",
                        $"'{target}' does not directly define '{function}'.", incomplete: other.HasIncludes));
            }
        }
        issues.Add(new("script-compile-unverified", WaWValidationSeverity.Incomplete,
            "Offline source checks do not run the retail compiler, bind engine functions or execute scripts."));

        bool Load(WaWScriptReader script)
        {
            if (loaded.TryGetValue(script, out bool success)) return success;
            var error = script.Check();
            if (error != null) issues.Add(error);
            else pending.Enqueue(script);
            return loaded[script] = error == null;
        }
    }
}
