using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FastFileLib.AI;

public sealed record ScriptLink(int Start, int Length, string Name, int Line, bool Companion);
public sealed record ChatTurn(string Context, string Script, string Prompt, string Answer, ScriptLink[] Links);

/// <summary>Keep chat text separate from script snapshots and provider tool calls.</summary>
public sealed class ScriptChat
{
    private readonly List<ChatTurn> _turns;

    public ScriptChat(IEnumerable<ChatTurn>? turns = null) => _turns = turns?.TakeLast(24).ToList() ?? [];
    public IReadOnlyList<ChatTurn> Turns => _turns;
    public void Clear() => _turns.Clear();

    public void Add(ChatTurn turn)
    {
        _turns.Add(turn);
        while (_turns.Count > 1 && (_turns.Count > 24 || _turns.Sum(t => t.Prompt.Length + t.Answer.Length) > 120000))
            _turns.RemoveAt(0);
    }

    internal static IEnumerable<ChatTurn> Recent(IReadOnlyList<ChatTurn>? turns, string context)
    {
        if (turns == null) return [];
        int remaining = 16000;
        return turns.Reverse().Where(t => t.Context == context).Take(6)
            .TakeWhile(t => (remaining -= t.Prompt.Length + t.Answer.Length) >= 0).Reverse().ToArray();
    }

    // Restrict follow-ups to the same access boundary, including the exact selected text.
    internal static string ContextKey(ScriptSource[] files)
    {
        var scope = files.OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => new { f.Name, f.ReadOnly, f.Start, f.Length,
            selection = f.Length is int length ? f.Text.Substring(f.Start, length) : null });
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope)));
    }

    private static readonly Regex Citation = new(@"\[\[(\d{1,6}):(\d{1,8})\]\]", RegexOptions.CultureInvariant);

    public static ChatTurn Resolve(string prompt, string answer, ScriptProject project, int localCount)
    {
        var links = new List<ScriptLink>();
        var result = new StringBuilder();
        answer = answer.ReplaceLineEndings("\n");
        int last = 0;
        foreach (Match match in Citation.Matches(answer))
        {
            if (links.Count == 80) break;
            if (!int.TryParse(match.Groups[1].Value, out int id) || !int.TryParse(match.Groups[2].Value, out int line) ||
                !project.TryGetLocation(id, line, out string name, out int absolute)) continue;
            result.Append(answer, last, match.Index - last);
            string label = $"{name}:{absolute}";
            links.Add(new(result.Length, label.Length, name, absolute, id >= localCount));
            result.Append(label);
            last = match.Index + match.Length;
        }
        result.Append(answer, last, answer.Length - last);
        return new(project.Context, project.ActiveScript, prompt, result.ToString(), links.ToArray());
    }
}
