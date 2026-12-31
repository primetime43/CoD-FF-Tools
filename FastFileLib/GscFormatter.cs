using System.Text;

namespace FastFileLib;

/// <summary>Reflows script source without changing literals, comments or operators.</summary>
public static class GscFormatter
{
    private static bool IsComment(string text) =>
        text.StartsWith("//", StringComparison.Ordinal) || text.StartsWith("/*", StringComparison.Ordinal);

    public static string RemoveComments(string source)
    {
        var result = new StringBuilder(source.Length);
        int end = 0;
        foreach (var (text, start) in WaWScriptReader.SourceTokens(source))
        {
            if (!IsComment(text)) continue;
            result.Append(source, end, start - end);
            end = start + text.Length;
            // Keep line numbers and avoid joining identifiers or forming a new operator.
            int before = result.Length;
            foreach (char c in text)
                if (c is '\r' or '\n') result.Append(c);
            if (before == result.Length && before > 0 && end < source.Length &&
                !char.IsWhiteSpace(result[^1]) && !char.IsWhiteSpace(source[end]))
                result.Append(' ');
        }
        if (end == 0) return source;
        return VerifyTokens(source, result.Append(source, end, source.Length - end).ToString(), removeComments: true);
    }

    public static string Compress(string source, bool lineOriented = false)
    {
        string code = RemoveComments(source);
        string newline = code.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var output = new StringBuilder(code.Length);
        int end = 0;
        string previous = "";
        bool directive = false;
        foreach (var (text, start) in WaWScriptReader.SourceTokens(code))
        {
            var gap = code.AsSpan(end, start - end);
            bool lineBreak = gap.ContainsAny('\r', '\n');
            // Includes and animation directives end in a semicolon. Other directives can depend on line breaks.
            bool startsDirective = text == "#" && !code.AsSpan(start).StartsWith("#include", StringComparison.OrdinalIgnoreCase) &&
                !code.AsSpan(start).StartsWith("#using_animtree", StringComparison.OrdinalIgnoreCase) &&
                !code.AsSpan(start).StartsWith("#animtree", StringComparison.OrdinalIgnoreCase);
            if (previous.Length > 0 && !gap.IsEmpty)
            {
                if (lineBreak && (lineOriented || directive || startsDirective || previous == "\\"))
                    output.Append(newline);
                else if (lineOriented || directive || NeedsSeparator(previous, text[0]))
                    output.Append(' ');
            }
            if (lineBreak && previous != "\\") directive = false;
            if (startsDirective) directive = true;
            output.Append(text);
            previous = text;
            end = start + text.Length;
        }

        return VerifyTokens(code, output.ToString());
    }

    // Retain separators between words, numbers and adjacent operators (including / * and + +).
    private static bool NeedsSeparator(string previous, char b)
    {
        static bool Word(char c) => char.IsLetterOrDigit(c) || c is '_' or '"';
        char a = previous[^1];
        if (Word(a) && Word(b) || char.IsDigit(previous[0]) && b == '.' || a == '.' && char.IsDigit(b)) return true;
        return previous.Length == 1 && (a == '/' && b is '/' or '*' || WaWScriptReader.IsSymbolPair([a, b]));
    }

    /// <summary>Structural checks for scripts without a game-specific grammar.</summary>
    public static void CheckStructure(string source)
    {
        var expected = new Stack<(string Closing, int Start)>();
        foreach (var (text, start) in WaWScriptReader.SourceTokens(source))
        {
            string? closing = text switch { "(" => ")", "[" => "]", "{" => "}", "/#" => "#/", _ => null };
            if (closing != null) expected.Push((closing, start));
            else if (text is ")" or "]" or "}" or "#/")
            {
                if (!expected.TryPop(out var open) || open.Closing != text)
                    throw new FormatException($"Line {Line(start)}: unexpected '{text}'.");
            }
        }
        if (expected.TryPeek(out var missing))
            throw new FormatException($"Line {Line(missing.Start)}: missing '{missing.Closing}' for this opening delimiter.");

        int Line(int offset) => source.AsSpan(0, offset).Count('\n') + 1;
    }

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
        return VerifyTokens(source, output.ToString());
    }

    private static string VerifyTokens(string source, string formatted, bool removeComments = false)
    {
        var expected = WaWScriptReader.SourceTokens(source).Select(t => t.Text);
        if (removeComments) expected = expected.Where(text => !IsComment(text));
        if (!expected.SequenceEqual(WaWScriptReader.SourceTokens(formatted).Select(t => t.Text)))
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
