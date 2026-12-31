using System.Text;

namespace FastFileLib;

/// <summary>Reflows script source without changing literals, comments or operators.</summary>
public static class GscFormatter
{
    public static string Format(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return source;

        string newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var output = new StringBuilder(source.Length);
        int depth = 0, parentheses = 0, end = 0, breaks = 0;
        bool label = false, directive = false, prefix = false;
        string previous = "";

        foreach (var (token, start) in WaWScriptReader.SourceTokens(source))
        {
            var gap = source.AsSpan(end, start - end);
            bool newLine = gap.ContainsAny('\r', '\n');
            if (previous == "#" && token is "include" or "using_animtree" or "define")
                directive = true;
            if (directive && newLine)
            {
                directive = false;
                breaks = 1;
            }

            if (token == "}") depth = Math.Max(0, depth - 1);
            if (token is "{" or "}" or "/#" or "#/" ||
                (newLine && (previous.StartsWith("/*", StringComparison.Ordinal) || token.StartsWith("/*", StringComparison.Ordinal))))
                breaks = Math.Max(1, breaks);

            if (previous == ";" && breaks > 0 && token == "#") breaks = 1;
            if (previous == "}" && token == ";") breaks = 0;

            if (output.Length > 0 && breaks > 0)
            {
                for (int i = 0; i < breaks; i++) output.Append(newline);
                output.Append('\t', depth);
            }
            else if (directive && previous != "#")
                output.Append(gap);
            else if (output.Length > 0 && NeedsSpace(previous, token, prefix, gap.Length > 0))
                output.Append(' ');

            output.Append(token);
            end = start + token.Length;
            breaks = 0;
            prefix = token is "+" or "-" or "%" && (previous is "(" or "[" or "," or "return" or "wait" or ":" or "?" ||
                previous.EndsWith('=') || previous is "*" or "/" or "%" or ">" or "<" or "+" or "-");

            switch (token)
            {
                case "(": parentheses++; break;
                case ")": parentheses = Math.Max(0, parentheses - 1); break;
                case "{":
                    if (++depth > 256) throw new FormatException("Script nesting is too deep to format.");
                    breaks = 1;
                    break;
                case "}": breaks = depth == 0 ? 2 : 1; break;
                case "case" or "default": label = true; break;
                case ":" when label: label = false; breaks = 1; break;
                case ";" when parentheses == 0:
                    breaks = directive ? 2 : 1;
                    directive = false;
                    label = false;
                    break;
                case "/#" or "#/": breaks = 1; break;
                default:
                    if (token.StartsWith("//", StringComparison.Ordinal)) breaks = 1;
                    break;
            }
            previous = token;
        }

        if (source.EndsWith('\n') || source.EndsWith('\r')) output.Append(newline);
        // Refuse the edit if whitespace removal would merge separate tokens.
        string formatted = output.ToString();
        if (!WaWScriptReader.SourceTokens(source).Select(t => t.Text)
            .SequenceEqual(WaWScriptReader.SourceTokens(formatted).Select(t => t.Text)))
            throw new FormatException("Formatting would change the script tokens.");
        return formatted;
    }

    private static bool NeedsSpace(string left, string right, bool prefix, bool separated)
    {
        if (right is ")" or "]" or "," or ";" || left is "(" or "[" or "#" or "!" or "~") return false;
        if (right is "." or "\\" || left is "." or "\\" or "::") return false;
        if (right == ":") return left == ":";
        if (left == ";") return true;
        if (right == "::" || right == "[") return left is "=" or "," or "return" or "thread" || separated;
        if (right == "(") return left is "if" or "while" or "for" or "switch" or "return" or "wait" ||
            !(char.IsAsciiLetterOrDigit(left[^1]) || left[^1] is '_' or ']' or ')');
        if (left is "++" or "--" || right is "++" or "--") return separated;
        if (prefix) return right is "+" or "-";
        if (left == "&" && right.StartsWith('"')) return false;
        return true;
    }
}
