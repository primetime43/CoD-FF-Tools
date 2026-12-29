namespace FastFileLib;

/// <summary>Static clues in parsed script calls. The engine may take a different path at runtime.</summary>
public static class WaWEasterEggs
{
    private sealed class Routine(WaWScriptDocument doc, WaWScriptFunction function)
    {
        public WaWScriptDocument Doc => doc;
        public WaWScriptFunction Function => function;
        public List<(WaWScriptDocument Doc, WaWScriptCall Call)> Callers { get; } = [];
        public List<(string Prefix, string? Parameter)> Lookups { get; } = [];
        public HashSet<string> Targets { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Waits { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Signals { get; } = new(StringComparer.Ordinal);
        public List<string> Evidence { get; } = [];
        public bool Named { get; set; } = Clue(function.Name);
        public bool Input { get; set; }
        public bool Response { get; set; }
        public string Location => $"{doc.Name}  L{doc.LineAt(function.Offset)}  {function.Name}";

        public void Inspect(WaWScriptCall call)
        {
            string name = call.Function.ToLowerInvariant();
            if (call.Path != null) return;
            switch (name)
            {
                case "getent" or "getentarray":
                    if (doc.Reader.TargetName(call) is { } lookup) Lookups.Add(lookup);
                    break;
                case "waittill" or "waittillmatch" or "notify" or "flag_set" or "flag_wait":
                    string? key = doc.Reader.LeadingStrings(call).FirstOrDefault();
                    if (string.IsNullOrEmpty(key)) break;
                    if (Clue(key)) Named = true;
                    bool signal = name is "notify" or "flag_set";
                    if (!signal && key is "trigger" or "damage" or "use" or "touch")
                    {
                        Input = true;
                        Evidence.Add($"Waits for {key}");
                    }
                    else
                    {
                        string channel = (name.StartsWith("flag_", StringComparison.Ordinal) ? "flag " : "event ") + key;
                        (signal ? Signals : Waits).Add(channel);
                    }
                    break;
                case "usetriggerrequirelookat" or "usebuttonpressed":
                    Input = true;
                    Evidence.Add(call.Function);
                    break;
                case "playsound" or "playloopsound" or "playsoundatposition" or "play_sound_2d" or "musicplay" or
                     "achievement_notify" or "playfx" or "playfxontag" or "iprintlnbold" or "clientnotify":
                    Response = true;
                    Evidence.Add(call.Function);
                    break;
            }
        }

        public void ResolveTargets()
        {
            foreach (var (prefix, parameter) in Lookups)
            {
                if (parameter == null) Targets.Add(prefix);
                else
                {
                    int index = function.Parameters.ToList().FindIndex(p => p.Equals(parameter, StringComparison.OrdinalIgnoreCase));
                    if (index < 0) continue;
                    foreach (var (source, start) in Callers)
                        if (source.Reader.LeadingStrings(start).ElementAtOrDefault(index) is { } literal)
                            Targets.Add(prefix + literal);
                }
            }
            Targets.Remove("");
            Named |= Targets.Any(Clue);
        }
    }

    private static bool Clue(string name) =>
        name.Contains("easteregg", StringComparison.OrdinalIgnoreCase) ||
        name.ToLowerInvariant().Split('_').Any(s => s is "egg" or "eggs" or "ee" or "secret");

    public static IEnumerable<WaWDiscovery> Find(IReadOnlyList<WaWScriptDocument> scripts) =>
        FindWithSource(scripts).Select(x => x.Item);

    public static IEnumerable<(WaWScriptDocument Document, WaWDiscovery Item)> FindWithSource(IReadOnlyList<WaWScriptDocument> scripts)
    {
        var workspace = new WaWScriptWorkspace(scripts);
        var routines = scripts.SelectMany(doc => doc.Functions.Where(f => f.End <= doc.Text.Length)
            .Select(f => new Routine(doc, f))).ToArray();
        var byFunction = routines.ToDictionary(r => r.Function);
        var names = routines.Select(r => r.Function.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in routines.GroupBy(r => r.Doc))
        {
            var doc = group.Key;
            var calls = doc.Reader.Calls.Where(c => c.Arguments.HasValue).OrderBy(c => c.Position).ToArray();
            int index = 0;
            foreach (var routine in group)
            {
                while (index < calls.Length && calls[index].Position < routine.Function.End)
                {
                    var call = calls[index++];
                    if (call.Position < routine.Function.Offset) continue;
                    routine.Inspect(call);
                    if (names.Contains(call.Function) && workspace.Resolve(doc, call, out _) is { } target &&
                        byFunction.TryGetValue(target, out var callee) && callee != routine)
                        callee.Callers.Add((doc, call));
                }
            }
        }

        var active = routines.Where(r => r.Callers.Count != 0 || r.Function.Name.Equals("main", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var r in active) r.ResolveTargets();
        var listeners = active.SelectMany(r => r.Waits.Select(key => (r, key))).ToLookup(x => (x.r.Doc, x.key), x => x.r);
        var linked = new HashSet<Routine>();
        foreach (var r in active.Where(r => r.Input && r.Targets.Count > 0))
        {
            foreach (string key in r.Signals)
            {
                foreach (var other in listeners[(r.Doc, key)].Where(o => o != r && (o.Response || o.Named)))
                {
                    r.Evidence.Add($"Signals {key}  →  {other.Location}");
                    other.Evidence.Add($"Waits for {key}  ←  {r.Location}");
                    linked.Add(r);
                    linked.Add(other);
                }
            }
        }

        foreach (var r in active.OrderByDescending(r => r.Named).ThenByDescending(r => linked.Contains(r)))
        {
            string? kind = r.Named ? "Name clue" : linked.Contains(r) ? "Event candidate" :
                r.Targets.Count > 0 && r.Input && (r.Response || r.Signals.Count > 0) ? "Trigger candidate" : null;
            if (kind == null) continue;
            var f = r.Function;
            var doc = r.Doc;
            var lines = r.Callers.Select(c => $"{c.Doc.Name}  L{c.Doc.LineAt(c.Call.Position)}   {c.Doc.LineText(c.Call.Position)}");
            string evidence = string.Join("\n", r.Evidence.Distinct().Concat(lines));
            yield return (doc, new(kind, f.Name.Replace('_', ' '), doc.Name, doc.LineAt(f.Offset), f.Offset, f.Name.Length,
                evidence + "\n\n" + doc.Text[f.Offset..f.End], r.Targets.ToArray()));
        }
    }
}
