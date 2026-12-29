namespace FastFileLib;

public sealed record WaWDiscovery(string Kind, string Name, string File, int Line, int Offset, int Length,
    string Source, IReadOnlyList<string> Targets)
{
    public string? MenuSource { get; init; }
}

/// <summary>Source locations in decoded raw files. No scan of binary asset payloads.</summary>
public static class WaWDeveloperContent
{
    public static bool Supports(string file) => WaWScriptDocument.IsScript(file) ||
        Path.GetExtension(file).Equals(".cfg", StringComparison.OrdinalIgnoreCase) ||
        file.Equals("scriptdebugger/help.txt", StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<WaWDiscovery> Read(string file, string text)
    {
        if (!Supports(file)) yield break;
        if (!WaWScriptDocument.IsScript(file))
        {
            string leaf = Path.GetFileNameWithoutExtension(file.Replace('\\', '/'));
            if (leaf.StartsWith("devgui", StringComparison.OrdinalIgnoreCase) ||
                leaf.EndsWith("_dev", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("developer", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("test", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                yield return new("Developer file", file, file, 1, 0, 0, text, []);
            int start = 0, line = 0;
            foreach (string raw in text.Split('\n'))
            {
                line++;
                string value = raw.Trim();
                int end = value.IndexOfAny([' ', '\t']);
                if (end > 0 && value[..end].ToLowerInvariant() is "devgui_cmd" or "devgui_dvar" or "devgui_menu")
                {
                    string command = value[end..].TrimStart();
                    int close = command.StartsWith('"') ? command.IndexOf('"', 1) : -1;
                    yield return new("DevGui binding", close > 1 ? command[1..close] : command, file,
                        line, start, raw.TrimEnd('\r').Length, value, []);
                }
                start += raw.Length + 1;
            }
            yield break;
        }

        var doc = new WaWScriptDocument(file, text);
        foreach (var (start, end) in doc.Reader.DeveloperBlocks)
        {
            string body = doc.Text[(start + 2)..(end - 2)].Trim();
            string title = doc.FunctionAt(start)?.Name ?? "File scope";
            string first = body.Split(['\r', '\n'], 2)[0].Trim();
            yield return new("Developer block", $"{title} · {first}", file, doc.LineAt(start), start, end - start,
                doc.Text[start..end], []);
            var section = ReadSection(doc, start, end);
            var inner = section.Document;
            int shift = section.Offset;
            if (section.FileScope)
            {
                foreach (var f in inner.Functions.Where(f => f.End <= inner.Text.Length))
                {
                    int offset = shift + f.Offset;
                    yield return new("Disabled function", f.Signature, file, doc.LineAt(offset), offset,
                        f.Name.Length, inner.Text[f.Offset..f.End], []);
                }
            }
            foreach (var call in inner.Reader.Calls.Where(c => c.Arguments != null && IsInitializer(c.Function)))
            {
                int offset = shift + call.Position;
                string name = (call.Path == null ? "" : call.Path + "::") + call.Function;
                yield return new("Disabled initialization", name, file, doc.LineAt(offset), offset,
                    call.Function.Length, doc.Text[start..end], [])
                {
                    MenuSource = WaWZombieMenu.HookSource(doc, start, section, call)
                };
            }
            foreach (var entry in Commands(inner, shift, disabled: true)) yield return entry;
        }
        if (doc.Reader.Diagnostics.Count > 0)
        {
            var error = doc.Reader.Diagnostics[0];
            yield return new("Script diagnostic", error.ScriptReason ?? error.Message, file, error.Line ?? 1,
                error.ZoneOffset ?? 0, 0, error.Message, []);
        }
        foreach (var f in doc.Functions.Where(f => IsDebugName(f.Name) && f.End <= doc.Text.Length))
            yield return new("Developer function", f.Signature, file, doc.LineAt(f.Offset), f.Offset, f.Name.Length,
                doc.Text[f.Offset..f.End], []);
        foreach (var entry in Commands(doc, 0, disabled: false)) yield return entry;

        IEnumerable<WaWDiscovery> Commands(WaWScriptDocument source, int shift, bool disabled)
        {
            foreach (var call in source.Reader.Calls)
            {
                if (call.Arguments == null || call.Path != null) continue;
                string command = call.Function.ToLowerInvariant();
                if (command is not ("getdvar" or "getdvarint" or "getdvarfloat" or "setdvar")) continue;
                string? key = source.Reader.LeadingStrings(call).FirstOrDefault();
                if (key == null || !disabled && !IsDebugName(key)) continue;
                int offset = shift + call.Position;
                yield return new(disabled ? "Disabled setting" : "Debug setting", key, file, doc.LineAt(offset),
                    offset, call.Function.Length, doc.LineText(offset), []);
            }
            foreach (var group in source.Reader.StringCases.GroupBy(c => c.Switch))
            {
                var owner = source.FunctionAt(group.Key);
                var setting = source.Reader.DvarSwitch(group.Key);
                if (owner == null || !disabled && !IsDebugName(setting?.Key ?? "") && !IsDebugName(owner.Name)) continue;
                string kind = setting != null ? (disabled ? "Disabled command" : "Debug command") : "Developer case";
                string title = setting == null ? owner.Signature : $"{owner.Signature}  ·  {setting.Value.Key}";
                foreach (var c in group)
                {
                    int offset = shift + c.Offset;
                    yield return new(kind, c.Label, file, doc.LineAt(offset), offset, c.Label.Length + 2,
                        title + "\n\ncase \"" + c.Label + "\":\n" + source.Text[c.Body..c.End].TrimEnd(), []);
                }
            }
        }
    }

    internal readonly record struct Section(WaWScriptDocument Document, int Offset, bool FileScope);
    internal static Section ReadSection(WaWScriptDocument doc, int start, int end)
    {
        string source = doc.Text[(start + 2)..(end - 2)];
        WaWScriptDocument Parse(string body) => new(doc.Name, body, doc.Provider, doc.Reader.CollectDvars);
        if (doc.FunctionAt(start) == null) return new(Parse(source), start + 2, true);
        // Parse disabled statements in a function context and translate offsets back to the original file.
        const string wrapper = "section_body(){\n";
        return new(Parse(wrapper + source + "\n}"), start + 2 - wrapper.Length, false);
    }

    internal static bool IsInitializer(string name) => name.Equals("init", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("init_", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_init", StringComparison.OrdinalIgnoreCase);

    internal static bool IsDebugName(string name) => name.Contains("debug", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("devgui", StringComparison.OrdinalIgnoreCase) ||
        name.ToLowerInvariant().Split('_').Any(part => part is "developer" or "dev" or "cheat" or "test");

    public static IEnumerable<WaWDiscovery> EasterEggs(string file, string text) =>
        WaWScriptDocument.IsScript(file) ? WaWEasterEggs.Find([new(file, text)]) : [];
}
