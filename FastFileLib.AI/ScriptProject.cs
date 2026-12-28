using System.Text;
using System.Text.Json;

namespace FastFileLib.AI;

public sealed record ScriptSource(string Name, string Text, bool ReadOnly = false, int Start = 0, int? Length = null,
    int? Allocation = null);

public sealed record ScriptEdit(int File, string Before, string After);
public sealed record ScriptUpdate(int File, string Name, string Original, string Pending);
public sealed record AssistantReply(string Message, IReadOnlyList<ScriptUpdate> Updates, IReadOnlyList<string> Diagnostics);

/// <summary>Only the scoped text is exposed to tools. File numbers are local to a single request.</summary>
public sealed class ScriptProject
{
    private readonly ScriptSource[] _files;
    private readonly string[] _visible;
    public GameVersion Game { get; }
    public string Platform { get; }
    internal string Context { get; }
    internal string ActiveScript => _files[0].Name;
    internal bool CanEdit => Game is GameVersion.CoD4 or GameVersion.WaW or GameVersion.MW2 && !_files[0].ReadOnly;

    public ScriptProject(IEnumerable<ScriptSource> files, GameVersion game, string platform)
    {
        Game = game;
        Platform = platform;
        _files = files.ToArray();
        if (_files.Length == 0) throw new ArgumentException("Open a script first.");
        _visible = _files.Select(file =>
        {
            if (!WaWScriptDocument.IsScript(file.Name)) throw new ArgumentException("Only GSC and CSC scripts are supported.");
            var text = file.Text.Substring(file.Start, file.Length ?? (file.Text.Length - file.Start)).TrimEnd('\0');
            if (text.Contains('\0')) throw new InvalidDataException($"Embedded zero byte in {file.Name}.");
            return text;
        }).ToArray();
        Context = ScriptChat.ContextKey(_files);
    }

    internal bool TryGetLocation(int id, int line, out string name, out int absolute)
    {
        name = "";
        absolute = line;
        if ((uint)id >= _files.Length || line < 1) return false;
        using var reader = new StringReader(_visible[id]);
        for (int i = 0; i < line; i++)
            if (reader.ReadLine() == null) return false;
        var source = _files[id];
        name = source.Name;
        for (int i = 0; i < source.Start; i++)
            if (source.Text[i] == '\n' || source.Text[i] == '\r' && source.Text[i + 1] != '\n') absolute++;
        return true;
    }

    internal string List(int start) => JsonSerializer.Serialize(new
    {
        count = _files.Length,
        files = _files.Select((file, id) => new { id, name = file.Name, readOnly = file.ReadOnly,
            selection = file.Length.HasValue }).Skip(Math.Max(0, start)).Take(100)
    });

    internal string ReadActive(out bool entireProject)
    {
        string text = Read(0, 1, out bool complete);
        entireProject = complete && _files.Length == 1;
        return text;
    }

    internal string Read(int file, int line) => Read(file, line, out _);

    private string Read(int file, int line, out bool complete)
    {
        complete = false;
        if ((uint)file >= _files.Length || line < 1) return "Unknown file or invalid starting line.";
        using var reader = new StringReader(_visible[file]);
        var lines = new List<string>();
        int size = 0;
        complete = true;
        for (int i = 1; reader.ReadLine() is { } value; i++)
        {
            if (i < line) continue;
            if ((size += value.Length) > 16000 || lines.Count == 200)
            {
                complete = false;
                if (lines.Count == 0) return "Line exceeds the 16,000 character limit.";
                break;
            }
            lines.Add(value);
        }
        return JsonSerializer.Serialize(new { file, line, lines });
    }

    internal string Search(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return "Enter a literal search term.";
        var matches = new List<object>();
        for (int file = 0; file < _files.Length && matches.Count < 40; file++)
        {
            using var reader = new StringReader(_visible[file]);
            for (int line = 1; matches.Count < 40 && reader.ReadLine() is { } text; line++)
            {
                int index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (index < 0) continue;
                int start = Math.Max(0, index - 80);
                matches.Add(new { file, line, text = text[start..Math.Min(text.Length, start + 240)] });
            }
        }
        return JsonSerializer.Serialize(matches);
    }

    public AssistantReply Propose(string message, IReadOnlyList<ScriptEdit> edits)
    {
        if (!CanEdit) throw new InvalidDataException("This script is read-only.");
        if (edits.Count is 0 or > 100) throw new InvalidDataException("A proposal must contain 1 to 100 edits.");
        var updates = new List<ScriptUpdate>();
        foreach (var group in edits.GroupBy(e => e.File))
        {
            int id = group.Key;
            if ((uint)id >= _files.Length || _files[id].ReadOnly)
                throw new InvalidDataException("The proposal targets an unknown or read-only script.");
            var file = _files[id];
            string source = _visible[id];
            var replacements = new List<(int Start, int Length, string Text)>();
            string newline = file.Text.Contains("\r\n") ? "\r\n" : file.Text.Contains('\r') ? "\r" : "\n";
            foreach (var edit in group)
            {
                if (edit.Before == null || edit.After == null || edit.After.Contains('\0') || edit.Before.Contains('\0') ||
                    (edit.Before.Length == 0 && source.Length != 0))
                    throw new InvalidDataException($"Invalid replacement in {file.Name}.");
                string before = edit.Before.ReplaceLineEndings(newline);
                int start = source.IndexOf(before, StringComparison.Ordinal);
                if (start < 0 || before.Length > 0 && source.IndexOf(before, start + 1, StringComparison.Ordinal) >= 0)
                    throw new InvalidDataException($"An edit in {file.Name} needs a unique, exact text match.");
                replacements.Add((file.Start + start, before.Length, edit.After.ReplaceLineEndings(newline)));
            }
            var result = new StringBuilder(file.Text);
            int end = file.Text.Length;
            foreach (var change in replacements.OrderByDescending(c => c.Start))
            {
                if (change.Start + change.Length > end || change.Length == 0 && replacements.Count > 1)
                    throw new InvalidDataException($"Overlapping edits in {file.Name}.");
                result.Remove(change.Start, change.Length).Insert(change.Start, change.Text);
                end = change.Start;
            }
            string pending = result.ToString();
            if (file.Allocation is int size && Encoding.UTF8.GetByteCount(pending.AsSpan().TrimEnd('\0')) > size)
                throw new InvalidDataException($"Increase the reserved size of {file.Name} before applying these edits.");
            if (pending != file.Text) updates.Add(new(id, file.Name, file.Text, pending));
        }
        if (updates.Count == 0) throw new InvalidDataException("No script content would change.");
        if (Game != GameVersion.WaW)
            return new(message, updates, ["Review the script carefully. Game-specific syntax checks are unavailable."]);

        // Compare against the same loaded workspace so existing issues don't block unrelated fixes.
        var originals = _files.Select(f => new WaWScriptDocument(f.Name, f.Text)).ToArray();
        var revised = originals.ToArray();
        foreach (var change in updates) revised[change.File] = new(change.Name, change.Pending);
        var baseline = new WaWScriptWorkspace(originals);
        var workspace = new WaWScriptWorkspace(revised);
        var diagnostics = new List<string>();
        for (int i = 0; i < revised.Length; i++)
        {
            var issues = workspace.Check(revised[i]);
            if (issues.Count == 0) continue;
            var existing = baseline.Check(originals[i]).Where(x => x.Severity == WaWValidationSeverity.Error)
                .Select(x => x.ScriptReason ?? x.Message).ToList();
            foreach (var issue in issues)
            {
                string reason = issue.ScriptReason ?? issue.Message;
                string detail = $"{revised[i].Name} ({revised[i].LineAt(issue.ZoneOffset ?? 0)})  {reason}";
                if (issue.Severity == WaWValidationSeverity.Error && !existing.Remove(reason))
                    throw new InvalidDataException($"Script check failed at {detail}");
                if (revised[i] != originals[i] && diagnostics.Count < 12) diagnostics.Add(detail);
            }
        }
        return new(message, updates, diagnostics);
    }
}
