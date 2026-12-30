using System.Text;

namespace FastFileLib;

/// <summary>Keep each CFG separate. Alternative control layouts can bind the same key differently.</summary>
internal sealed class WaWControlLayouts
{
    internal sealed record Control(string Key, string Action, string Verb);
    private sealed record Mapping(string File, string Location, Control Control);
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly List<Mapping> _mappings = [];
    private readonly HashSet<string> _keys = new(Names);

    internal void Add(string provider, string file, byte[] bytes)
    {
        var active = new Dictionary<string, Mapping>(Names);
        using var lines = new StringReader(Encoding.Latin1.GetString(bytes).TrimEnd('\0'));
        int line = 0;
        while (lines.ReadLine() is string text)
        {
            line++;
            foreach (var command in Parse(text))
            {
                if (command.Verb == "unbindall") active.Clear();
                else if (command.Verb == "unbind") active.Remove(command.Key);
                else if (command.Action.Length > 0)
                    active[command.Key] = new(file, $"{provider} · {file}:{line}", command);
            }
        }
        _mappings.AddRange(active.Values);
        _keys.UnionWith(active.Keys);
    }

    internal bool HasKey(string key) => _keys.Contains(key);

    internal string Explain(Control input, string? cfg, WaWControlLayouts source, Platform target)
    {
        if (input.Verb == "unbindall") return "This clears existing bindings. Check how controls are restored.";
        Mapping[] Match(IEnumerable<Mapping> all, string? layout)
        {
            var rows = all.ToArray();
            var same = rows.Where(m => Names.Equals(m.File, layout)).ToArray();
            return same.Length > 0 ? same : rows;
        }

        string action = input.Action;
        string origin = "";
        if (action.Length == 0 && input.Verb != "unbind")
        {
            var before = Match(source._mappings.Where(m => Names.Equals(m.Control.Key, input.Key)), cfg);
            var actions = before.Select(m => m.Control.Action).Distinct(Names).ToArray();
            if (actions.Length > 1)
                return $"Source layouts disagree on {input.Key} ({Describe(before)}). Select a layout before remapping.";
            if (actions.Length == 1)
            {
                action = actions[0];
                origin = $"{before[0].Location} binds {input.Key} to {action}. ";
                cfg ??= before[0].File;
            }
        }
        if (action.Length > 0)
        {
            var after = Match(_mappings.Where(m => Names.Equals(m.Control.Action, action)), cfg);
            var keys = after.Select(m => m.Control.Key).Distinct(Names).ToArray();
            if (keys.Length > 1)
                return origin + $"{target} has multiple bindings for {action} ({Describe(after)}). Check the active layout.";
            if (keys.Length == 1)
                return origin + $"{target} binds {action} to {keys[0]} in {after[0].Location}." +
                    (input.Key.Length == 0 ? "" : Names.Equals(input.Key, keys[0])
                        ? " Same key." : $" Review {input.Key} → {keys[0]}.");
        }
        var existing = Match(_mappings.Where(m => Names.Equals(m.Control.Key, input.Key)), cfg);
        if (existing.Length > 0) return origin + $"{target} uses {input.Key} in {Describe(existing)}.";
        return origin + $"No matching {target} binding verified. Add a reference FastFile containing the controller CFG.";

        static string Describe(Mapping[] mappings)
        {
            var choices = mappings.DistinctBy(m => $"{m.Control.Key} {m.Control.Action}", Names).ToArray();
            return string.Join(", ", choices.Take(4).Select(m => $"{m.Control.Key} {m.Control.Action} · {m.Location}"))
                + (choices.Length > 4 ? ", …" : "");
        }
    }

    internal static IEnumerable<Control> Parse(string value)
    {
        foreach (var command in Commands(value))
        {
            var words = command.Split([' ', '\t'], 3, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            string verb = words[0].ToLowerInvariant();
            if (verb == "unbindall") yield return new("", "", verb);
            else if (words.Length >= 2 && verb is ("bind" or "bind2" or "unbind"))
                yield return new(words[1].Trim('"'), words.Length == 3 ? words[2].Trim().Trim('"') : "", verb);
        }
    }

    private static IEnumerable<string> Commands(string value)
    {
        bool quoted = false;
        int start = 0;
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '"') quoted = !quoted;
            if (quoted) continue;
            if (value[i] == '/' && i + 1 < value.Length && value[i + 1] == '/')
            {
                yield return value[start..i];
                yield break;
            }
            if (value[i] != ';') continue;
            yield return value[start..i];
            start = i + 1;
        }
        yield return value[start..];
    }
}
