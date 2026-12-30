using System.Text;

namespace FastFileLib;

public sealed record WaWScriptFunction(string Name, int Offset, IReadOnlyList<string> Parameters)
{
    public int End { get; internal set; }
    public string Signature => $"{Name}({string.Join(", ", Parameters)})";
    internal Dictionary<string, int> Locals { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A parsed snapshot. Positions are character offsets into Text, never zone offsets.</summary>
public sealed class WaWScriptDocument
{
    private readonly List<WaWScriptFunction> _functions = [];
    private readonly Dictionary<string, WaWScriptFunction> _declarations = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(int Start, int End)> _ignored = [];
    private readonly List<int> _lines = [0];
    internal WaWScriptReader Reader { get; }
    public string? Provider { get; }
    public string Name => Reader.Name;
    public string Text => Reader.Source;
    public IReadOnlyList<WaWScriptFunction> Functions => _functions;

    public static bool IsScript(string? path) => Path.GetExtension(path)?.ToLowerInvariant() is ".gsc" or ".csc";

    internal static string Normalize(string name) =>
        string.Join('/', name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries));

    public WaWScriptDocument(string name, string text, string? provider = null) : this(name, text, provider, false) { }

    internal WaWScriptDocument(string name, string text, string? provider, bool collectDvars, bool collectZombies = false)
    {
        if (!IsScript(name)) throw new ArgumentException("Expected a GSC or CSC script.", nameof(name));
        Provider = provider;
        Reader = new(Normalize(name), text.TrimEnd('\0'), 0, provider ?? "", this)
            { CollectDvars = collectDvars, CollectZombies = collectZombies };
        for (int i = 0; i < Text.Length; i++)
            if (Text[i] == '\n' || Text[i] == '\r' && (i + 1 == Text.Length || Text[i + 1] != '\n'))
                _lines.Add(i + 1);
        if (Reader.Check() is { } error) Reader.Diagnostics.Add(error);
    }

    public static WaWScriptDocument[] ReadProvider(string path) => ReadProvider(path, Platform.PS3);

    public static WaWScriptDocument[] ReadProvider(string path, Platform platform)
    {
        if (platform == Platform.PS3)
        {
            var (zone, refs) = WaWPs3Validator.ReadProvider(path);
            return Documents(RawFileScanner.ReadWaWPs3RawFiles(zone, refs));
        }

        var (data, error) = WaWDependencyFiles.TryReadZone(path, platform);
        if (data == null) throw new InvalidDataException(error);
        var catalog = ZoneAssetCatalog.FromZone(data, GameVersion.WaW, platform == Platform.Xbox360,
            platform == Platform.PC, platform == Platform.Wii);
        return Documents(RawFileScanner.ReadVerified(data, catalog, GameVersion.WaW, platform == Platform.PC, includeFooter: false));

        WaWScriptDocument[] Documents(IEnumerable<RawFileLocation> files) =>
            files.Where(r => IsScript(r.Name))
                .Select(r => new WaWScriptDocument(r.Name, Encoding.UTF8.GetString(r.Data), path)).ToArray();
    }

    internal void BeginFunction(string name, int offset, List<string> parameters)
    {
        var function = new WaWScriptFunction(name, offset, parameters) { End = Text.Length + 1 };
        _functions.Add(function);
        _declarations.Add(name, function);
    }

    internal WaWScriptFunction Function(string name) => _declarations[name];

    internal void EndFunction(int end)
    {
        if (_functions.Count > 0) _functions[^1].End = end;
    }

    internal void Declare(string name, int offset)
    {
        if (_functions.Count > 0 && _functions[^1].End > offset)
            _functions[^1].Locals.TryAdd(name, offset);
    }

    internal void Ignore(int start, int end) => _ignored.Add((start, end));
    internal bool IsIgnored(int offset) => _ignored.Any(s => s.Start < offset && offset < s.End);

    // The lexer records both comments and quoted literals. Ignore unfinished tokens.
    internal IEnumerable<(string Value, int Position)> StringLiterals()
    {
        foreach (var (start, end) in _ignored)
            if (Text[start] == '"' && end <= Text.Length && end > start + 1 && Text[end - 1] == '"' &&
                !Reader.DeveloperBlocks.Any(block => start >= block.Start && start < block.End))
                yield return (Text[(start + 1)..(end - 1)], start);
    }

    public WaWScriptFunction? FunctionAt(int offset) => _functions.LastOrDefault(f => f.Offset <= offset && offset < f.End);

    public int LineAt(int offset)
    {
        int index = _lines.BinarySearch(offset);
        return index < 0 ? ~index : index + 1;
    }

    public string LineText(int offset)
    {
        int line = LineAt(offset);
        int end = line < _lines.Count ? _lines[line] : Text.Length;
        return Text[_lines[line - 1]..end].Trim();
    }
}
