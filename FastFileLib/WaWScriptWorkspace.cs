namespace FastFileLib;

public sealed record WaWScriptLocation(WaWScriptDocument Document, int Offset, int Length);
public sealed record WaWScriptSuggestion(string Text, string Detail, int Start);

/// <summary>Static navigation and completion for a set of WaW scripts, including pending edits.</summary>
public sealed class WaWScriptWorkspace
{
    private readonly Dictionary<string, WaWScriptDocument?> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<WaWScriptReader, WaWScriptDocument> _documents = [];
    public static IReadOnlyList<string> Keywords { get; } = ["if", "else", "for", "while", "switch", "case", "default",
        "break", "continue", "return", "thread", "wait", "waittillframeend", "self", "level", "game", "anim",
        "undefined", "true", "false"];
    public static IReadOnlyList<string> Events { get; } = ["notify", "endon", "waittill", "waittillmatch"];

    public WaWScriptWorkspace(IEnumerable<WaWScriptDocument> documents)
    {
        foreach (var doc in documents)
        {
            if (!_paths.TryAdd(doc.Name, doc) && _paths[doc.Name]?.Text != doc.Text)
                _paths[doc.Name] = null; // Conflicting providers have no known load order.
            _documents[doc.Reader] = doc;
        }
    }

    private WaWScriptDocument? Lookup(WaWScriptDocument from, string path) =>
        _paths.GetValueOrDefault(path + Path.GetExtension(from.Name));

    internal WaWScriptFunction? Resolve(WaWScriptDocument from, WaWScriptCall call, out WaWScriptDocument? owner,
        List<WaWValidationIssue>? issues = null, HashSet<string>? reported = null, bool checkBuiltins = true)
    {
        owner = null;
        if (checkBuiltins && call.Path == null && call.Arguments != null && WaWScriptLoad.IsBuiltin(from.Reader, call, issues))
            return null;
        var target = call.Path == null ? from : Lookup(from, call.Path);
        if (target == null) return null;
        var definition = WaWScriptLoad.FindFunction(target.Reader, call.Function,
            path => Lookup(target, path)?.Reader, out var uncertainty);
        if (definition == null)
        {
            if (issues != null && reported != null)
                WaWScriptLoad.ReportUnresolved(from.Reader, target.Reader, call, uncertainty, reported, issues);
            return null;
        }
        if (issues != null) WaWScriptLoad.CheckArguments(from.Reader, call, definition, issues);
        owner = _documents[definition];
        return owner.Function(call.Function);
    }

    public IReadOnlyList<WaWValidationIssue> Check(WaWScriptDocument doc)
    {
        var issues = doc.Reader.Diagnostics.ToList();
        var checkedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, offset) in doc.Reader.Includes) CheckPath(path, offset);
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var call in doc.Reader.Calls)
        {
            if (call.Path != null) CheckPath(call.Path, call.Position);
            Resolve(doc, call, out _, issues, reported);
        }
        return issues.OrderBy(i => i.ZoneOffset).ToArray();

        void CheckPath(string path, int offset)
        {
            if (!checkedPaths.Add(path) || Lookup(doc, path) != null) return;
            string name = path + Path.GetExtension(doc.Name);
            issues.Add(_paths.ContainsKey(name)
                ? doc.Reader.Issue(offset, "script-ambiguous", $"Conflicting versions of '{name}'. Check the reference files.", true)
                : doc.Reader.Issue(offset, "script-dependency", $"Missing '{name}'. Add a FastFile containing this script.", true));
        }
    }

    public WaWScriptLocation? Definition(WaWScriptDocument doc, int offset)
    {
        foreach (var (path, start) in doc.Reader.Includes)
            if (offset >= start && offset <= start + path.Length && Lookup(doc, path) is { } included)
                return new(included, 0, 0);
        foreach (var function in doc.Functions)
            if (offset >= function.Offset && offset <= function.Offset + function.Name.Length)
                return new(doc, function.Offset, function.Name.Length);
        foreach (var call in doc.Reader.Calls)
            if (offset >= call.Position && offset <= call.Position + call.Function.Length &&
                Resolve(doc, call, out var owner) is { } match)
                return new(owner!, match.Offset, match.Name.Length);
        return null;
    }

    public IEnumerable<WaWScriptLocation> References(WaWScriptLocation definition)
    {
        string name = definition.Document.Text.Substring(definition.Offset, definition.Length);
        foreach (var doc in _documents.Values)
        {
            if (definition.Length == 0)
            {
                foreach (var (path, start) in doc.Reader.Includes)
                    if (Lookup(doc, path) == definition.Document) yield return new(doc, start, path.Length);
                continue;
            }
            foreach (var call in doc.Reader.Calls)
                if (name.Equals(call.Function, StringComparison.OrdinalIgnoreCase) &&
                    Resolve(doc, call, out var owner)?.Offset == definition.Offset && owner == definition.Document)
                    yield return new(doc, call.Position, call.Function.Length);
        }
    }

    public IReadOnlyList<WaWScriptSuggestion> Complete(WaWScriptDocument doc, int offset, bool automatic = false)
    {
        string text = doc.Text;
        if (offset < 0 || offset > text.Length || doc.IsIgnored(offset)) return [];
        int start = offset;
        while (start > 0 && Identifier(text[start - 1])) start--;
        if (start < offset && char.IsAsciiDigit(text[start]) || start > 0 && text[start - 1] == '.') return [];
        int pathStart = PathStart(start);
        string extension = Path.GetExtension(doc.Name);
        var suggestions = new Dictionary<string, WaWScriptSuggestion>(StringComparer.OrdinalIgnoreCase);
        bool qualified = text.AsSpan(0, start).EndsWith("::");
        var beforePath = text.AsSpan(0, pathStart).TrimEnd();
        if (beforePath.EndsWith("#include") || pathStart < start && text[start - 1] == '\\')
        {
            start = pathStart;
            foreach (var (name, candidate) in _paths)
                if (candidate != null && candidate != doc && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    char separator = text.AsSpan(start, offset - start).Contains('/') ? '/' : '\\';
                    Add(name[..^extension.Length].Replace('/', separator), "Script");
                }
        }
        else if (qualified && PathStart(start - 2) < start - 2)
        {
            string path = WaWScriptDocument.Normalize(text[PathStart(start - 2)..(start - 2)]);
            if (Lookup(doc, path) is { } other) AddFunctions(other);
        }
        else
        {
            if (automatic && !qualified && offset - start < 2) return [];
            if (!qualified && doc.FunctionAt(offset) is { } function)
            {
                foreach (var p in function.Parameters) Add(p, "Parameter");
                foreach (var (variable, position) in function.Locals)
                    if (position < offset) Add(variable, "Local");
            }
            AddFunctions(doc);
            foreach (string path in doc.Reader.Includes.Keys)
                if (Lookup(doc, path) is { } included) AddFunctions(included, imported: true);
            if (!qualified)
            {
                var previous = text.AsSpan(0, start).TrimEnd();
                int word = previous.Length;
                while (word > 0 && Identifier(previous[word - 1])) word--;
                bool method = previous.Length > 0 && (word < previous.Length || previous[^1] is ']' or ')') &&
                    previous[word..] is not ("return" or "thread" or "wait" or "case");
                if (method)
                    foreach (var eventName in Events) Add(eventName, "Event");
                foreach (string native in WaWScriptBindings.NamesFor(extension.Equals(".csc", StringComparison.OrdinalIgnoreCase), method))
                    Add(native, method ? "Native method" : "Native function");
                foreach (var keyword in Keywords) Add(keyword, "Keyword");
            }
        }
        return suggestions.Values.OrderBy(s => s.Text, StringComparer.OrdinalIgnoreCase).ToArray();

        static bool Identifier(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
        int PathStart(int end)
        {
            while (end > 0 && (Identifier(text[end - 1]) || text[end - 1] is '/' or '\\')) end--;
            return end;
        }
        void AddFunctions(WaWScriptDocument script, bool imported = false)
        {
            foreach (var f in script.Functions)
            {
                if (!f.Name.AsSpan().StartsWith(text.AsSpan(start, offset - start), StringComparison.OrdinalIgnoreCase)) continue;
                if (imported && WaWScriptLoad.FindFunction(doc.Reader, f.Name, p => Lookup(doc, p)?.Reader, out _) != script.Reader)
                    continue;
                Add(f.Name, $"{f.Signature}  ·  {script.Name}");
            }
        }
        void Add(string value, string detail)
        {
            if (value.AsSpan().StartsWith(text.AsSpan(start, offset - start), StringComparison.OrdinalIgnoreCase))
                suggestions.TryAdd(value, new(value, detail, start));
        }
    }
}
