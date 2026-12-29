using System.Globalization;

namespace FastFileLib;

public enum WaWDvarLiteral { None, ScriptString, Number, Boolean, ConfigString, ConfigWord }

/// <summary>Offsets are character positions in the current raw file, not serialized zone addresses.</summary>
public sealed record WaWDvarUse(string Name, string Kind, string File, int Line, int Offset, string Context,
    string? Value = null, bool Disabled = false, WaWDvarLiteral Literal = WaWDvarLiteral.None,
    int ValueOffset = -1, int ValueLength = 0, string? Type = null, string? Minimum = null, string? Maximum = null)
{
    public bool Editable => Literal != WaWDvarLiteral.None;
    public bool IsDefault => Kind is "Declaration" or "Script fallback" or "Slider default";
}

/// <summary>Read named Dvar operations from verified raw-file text. Never evaluate an expression.</summary>
public static class WaWDvars
{
    internal static bool IsOperation(string name) => name.ToLowerInvariant() is
        "getdvar" or "getdvarint" or "getdvarfloat" or "getdebugdvar" or "getdebugdvarint" or "getdebugdvarfloat" or
        "setdvar" or "setclientdvar" or "setclientdvars" or "setmissiondvar" or "setsaveddvar" or "setdvarbool" or "makedvarserverinfo";

    public static bool Supports(string file) => WaWScriptDocument.IsScript(file) ||
        Path.GetExtension(file).Equals(".cfg", StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<WaWDvarUse> Read(string file, string text)
    {
        if (!Supports(file)) yield break;
        text = text.TrimEnd('\0');
        if (text.Contains('\0')) yield break;
        if (!WaWScriptDocument.IsScript(file))
        {
            foreach (var use in ReadConfig(file, text)) yield return use;
            yield break;
        }

        var main = new WaWScriptDocument(file, text, null, collectDvars: true);
        foreach (var use in ReadScript(main, 0, false)) yield return use;
        foreach (var (start, end) in main.Reader.DeveloperBlocks)
        {
            var section = WaWDeveloperContent.ReadSection(main, start, end);
            foreach (var use in ReadScript(section.Document, section.Offset, true)) yield return use;
        }

        IEnumerable<WaWDvarUse> ReadScript(WaWScriptDocument doc, int shift, bool disabled)
        {
            foreach (var call in doc.Reader.Calls)
            {
                if (!doc.Reader.DvarArguments.TryGetValue(call.Position, out var args)) continue;
                string op = call.Function.ToLowerInvariant();
                bool write = op.StartsWith("set", StringComparison.Ordinal);
                bool pairs = op == "setclientdvars";
                for (int i = 0; i < args.Count; i += 2)
                {
                    if (i > 0 && !pairs) break;
                    string token = doc.Text[args[i].Start..args[i].End];
                    if (!Quoted(token) || !ValidName(token[1..^1])) continue;
                    string name = token[1..^1];
                    int at = shift + args[i].Start + 1;
                    string kind = op == "makedvarserverinfo" ? "Server info" : !write ? "Read" :
                        op == "setdvar" && token.Equals(doc.Reader.EmptyDvarGuards.GetValueOrDefault(call.Position),
                            StringComparison.OrdinalIgnoreCase) ? "Script fallback" : "Write";
                    string? value = null;
                    int offset = -1, length = 0;
                    var literal = WaWDvarLiteral.None;
                    if (write && i + 1 < args.Count)
                    {
                        var span = args[i + 1];
                        value = doc.Text[span.Start..span.End];
                        offset = shift + span.Start;
                        length = value.Length;
                        if (Quoted(value))
                        {
                            value = value[1..^1];
                            if (!value.Contains('\\')) literal = WaWDvarLiteral.ScriptString;
                        }
                        else if (value is "true" or "false") literal = WaWDvarLiteral.Boolean;
                        else if (Number(value)) literal = WaWDvarLiteral.Number;
                        if ((pairs ? args.Count % 2 != 0 : args.Count != 2) || main.Reader.Diagnostics.Count != 0 ||
                            doc.Reader.Diagnostics.Count != 0) literal = WaWDvarLiteral.None;
                    }
                    string owner = main.FunctionAt(at)?.Name ?? doc.FunctionAt(call.Position)?.Name ?? "";
                    yield return new(name, kind, file, main.LineAt(at), at, $"{owner}()  ·  {call.Function}\n{main.LineText(at)}",
                        value, disabled, literal, offset, length);
                }
            }
        }
    }

    private static bool Quoted(string s) => s.Length >= 2 && s[0] == '"' && s[^1] == '"' && !s.AsSpan(1, s.Length - 2).Contains('"');
    private static bool ValidName(string s) => s.Length > 0 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');
    private static bool Number(string s) => float.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
        CultureInfo.InvariantCulture, out var n) && float.IsFinite(n);

    private readonly record struct Word(string Text, int Offset, int Line, bool Quoted);

    private static IEnumerable<WaWDvarUse> ReadConfig(string file, string source)
    {
        int line = 1, start = 0;
        var words = new List<Word>();
        bool invalid = false;
        for (int i = 0; i <= source.Length;)
        {
            if (i == source.Length || source[i] is ';' or '\r' or '\n')
            {
                if (!invalid && words.Count >= 2 && ParseCommand(source[start..i].Trim()) is { } use) yield return use;
                words.Clear();
                invalid = false;
                if (i == source.Length) yield break;
                if (source[i] is '\r' or '\n')
                {
                    line++;
                    if (source[i] == '\r' && i + 1 < source.Length && source[i + 1] == '\n') i++;
                }
                start = ++i;
            }
            else if (char.IsWhiteSpace(source[i])) i++;
            else if (source.AsSpan(i).StartsWith("//"))
            {
                while (i < source.Length && source[i] is not ('\r' or '\n')) i++;
            }
            else if (source.AsSpan(i).StartsWith("/*"))
            {
                int close = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (close < 0) yield break;
                for (; i < close + 2; i++)
                    if (source[i] == '\n' || source[i] == '\r' && source[i + 1] != '\n') line++;
                if (words.Count == 0) start = i;
            }
            else
            {
                bool quoted = source[i] == '"';
                if (quoted) i++;
                int token = i;
                while (i < source.Length && source[i] is not ('"' or '\r' or '\n') &&
                    (quoted || !char.IsWhiteSpace(source[i]) && source[i] != ';' &&
                     !source.AsSpan(i).StartsWith("//") && !source.AsSpan(i).StartsWith("/*")))
                    i++;
                words.Add(new(source[token..i], token, line, quoted));
                if (quoted)
                {
                    if (i < source.Length && source[i] == '"') i++;
                    else invalid = true;
                }
            }
        }

        WaWDvarUse? ParseCommand(string context)
        {
            string op = words[0].Text.ToLowerInvariant();
            string kind = op switch
            {
                "set" or "seta" or "sets" or "setu" => "Write",
                "dvar_int" or "dvar_float" or "dvar_bool" or "dvar_string" => "Declaration",
                "reset" => "Reset",
                "toggle" or "togglep" => "Toggle",
                "devgui_dvar" when words.Count >= 3 => "DevGui binding",
                _ => ""
            };
            if (kind.Length == 0) return null;
            var name = words[op == "devgui_dvar" ? 2 : 1];
            if (!ValidName(name.Text)) return null;
            if (kind is not ("Write" or "Declaration"))
                return new(name.Text, kind, file, name.Line, name.Offset, context);
            if (words.Count < 3) return null;
            var value = words[2];
            string? type = kind == "Declaration" ? op[5..] : null;
            bool range = type is "int" or "float";
            if (kind == "Declaration" && words.Count != (range ? 5 : 3)) return null;
            var literal = kind == "Write" && words.Count != 3 ? WaWDvarLiteral.None :
                value.Quoted ? WaWDvarLiteral.ConfigString : WaWDvarLiteral.ConfigWord;
            return new(name.Text, kind, file, name.Line, name.Offset, context,
                literal == WaWDvarLiteral.None ? string.Join(' ', words.Skip(2).Select(w => w.Text)) : value.Text,
                false, literal, value.Offset - (value.Quoted ? 1 : 0), value.Text.Length + (value.Quoted ? 2 : 0),
                type, range ? words[3].Text : null, range ? words[4].Text : null);
        }
    }

    public static string Replace(string text, WaWDvarUse use, string value)
    {
        if (!use.Editable || !Read(use.File, text).Contains(use))
            throw new InvalidOperationException("The assignment changed or is read-only. Select a current literal assignment.");
        if (value.Any(char.IsControl) || value.Contains('"') || value.Contains('\\') || value.Contains(';'))
            throw new InvalidDataException("Enter one value without quotes, backslashes, control characters or semicolons.");
        if (use.Literal == WaWDvarLiteral.Number && !Number(value))
            throw new InvalidDataException("Enter a finite number using a decimal point.");
        if (use.Literal == WaWDvarLiteral.Boolean && value is not ("true" or "false"))
            throw new InvalidDataException("Enter true or false.");
        if (use.Type == "bool" && value is not ("0" or "1")) throw new InvalidDataException("Enter 0 or 1.");
        if (use.Type is "int" or "float")
        {
            if (!Number(value) || use.Type == "int" && !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ||
                !double.TryParse(use.Minimum, CultureInfo.InvariantCulture, out var min) || !double.IsFinite(min) ||
                !double.TryParse(use.Maximum, CultureInfo.InvariantCulture, out var max) || !double.IsFinite(max) ||
                !double.TryParse(value, CultureInfo.InvariantCulture, out var n) || n < min || n > max)
                throw new InvalidDataException($"Enter a valid {use.Type} between {use.Minimum} and {use.Maximum}.");
        }
        bool quote = use.Literal is WaWDvarLiteral.ScriptString or WaWDvarLiteral.ConfigString ||
            use.Literal == WaWDvarLiteral.ConfigWord && (value.Length == 0 || value.Any(char.IsWhiteSpace) || value.Contains('/'));
        string replacement = quote ? $"\"{value}\"" : value;
        string result = text.Remove(use.ValueOffset, use.ValueLength).Insert(use.ValueOffset, replacement);
        if (!Read(use.File, result).Any(x => x.Offset == use.Offset && x.Name == use.Name && x.Editable && x.Value == value))
            throw new InvalidDataException("The edited source could not be read back as a single literal assignment.");
        return result;
    }
}
