using System.Globalization;
using System.Text;

namespace FastFileLib;

public static partial class WaWZombieGameplay
{
    private static bool MayHaveAssignments(string text) =>
        text.Contains("level", StringComparison.OrdinalIgnoreCase) || text.Contains('[');

    public static bool HasAssignments(string file, string text) => Supports(file) && MayHaveAssignments(text) &&
        text.Contains('=') && Inspect(file, text, includeAssignments: true).Settings.Any(s => s.AssignmentFunction != null);

    private static string Access(string op) => op switch
    {
        "=" => "Write",
        "+=" or "-=" or "*=" or "/=" or "%=" or "|=" or "&=" or "^=" or "++" or "--" => "Read + write",
        _ => "Read"
    };

    // A path may have several assignments. Keep the statement identity separate from the reference identity.
    private static void Discover(WaWScriptDocument doc, string file, WaWScriptFunction function,
        (string Text, int Offset)[] tokens, List<WaWZombieUse> uses, List<WaWZombieSetting> settings)
    {
        string Tok(int n) => (uint)n < tokens.Length ? tokens[n].Text : "";
        for (int i = 0; i < tokens.Length; i++)
        {
            var (root, at) = tokens[i];
            if (Tok(i - 1) is "." or "::" or "\\") continue;
            bool level = root.Equals("level", StringComparison.OrdinalIgnoreCase);
            if (level ? Tok(i + 1) != "." : Tok(i + 1) != "[" || !Identifier(root) ||
                root.ToLowerInvariant() is "game" or "self" or "anim") continue;
            var path = new StringBuilder(root.ToLowerInvariant());
            int next = i + 1;
            bool indexed = false;
            while (Tok(next) is "." or "[")
            {
                string part = Tok(next + 1);
                if (Tok(next) == ".")
                {
                    if (!Identifier(part)) break;
                    path.Append('.').Append(part.ToLowerInvariant());
                    next += 2;
                }
                else
                {
                    if (Tok(next + 2) != "]" || !(PlainString(part) ||
                        int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _))) break;
                    path.Append('[').Append(part).Append(']');
                    indexed = true;
                    next += 3;
                }
            }
            // Never identify a computed subscript by the constant prefix that precedes it.
            if (Tok(next) is "." or "[" || next == i + 1) continue;
            string name = path.ToString();
            bool zombie = level && next == i + 6 && Tok(i + 2).Equals("zombie_vars", StringComparison.OrdinalIgnoreCase)
                && PlainString(Tok(i + 4));
            string variable = zombie ? Tok(i + 4)[1..^1] : name;
            string? id = zombie ? null : level ? Path.GetExtension(file).ToLowerInvariant() + ":" + name :
                $"{file}:{function.Name}:{name}";
            if (!zombie)
            {
                var last = tokens[next - 1];
                uses.Add(new(file, function.Name, name, Access(Tok(next)), at, doc.LineAt(at), doc.LineText(at))
                    { ReferenceId = id, Length = last.Offset + last.Text.Length - at });
            }

            if (Tok(next) != "=" || doc.Reader.Assignments?.TryGetValue(at, out var span) != true) continue;
            string literal = doc.Text[span.Start..span.End];
            WaWZombieValueKind kind;
            if (literal is "true" or "false") kind = WaWZombieValueKind.Boolean;
            else if (PlainString(literal)) kind = WaWZombieValueKind.Text;
            else if (SignedNumber(literal, out _))
                kind = literal.Contains('.') ? WaWZombieValueKind.Decimal : WaWZombieValueKind.Integer;
            else continue;

            // These have special validation and linked edits in the Zombies editor, including timer resets.
            if (zombie && Variables.ContainsKey(variable)) continue;
            string key = "assignment:" + name;
            string group = !level ? "Local arrays" : indexed ? "Level arrays" : "Level variables";
            settings.Add(new(file, key, group, name,
                $"Literal assignment in {function.Name}(). This can run more than once or reset a value during play.",
                kind == WaWZombieValueKind.Text ? literal[1..^1] : literal, doc.LineAt(span.Start), span.Start,
                doc.LineText(span.Start), int.MinValue, int.MaxValue, kind == WaWZombieValueKind.Integer)
            {
                Edit = new(span.Start, span.End - span.Start), Kind = kind, Variable = variable, ReferenceId = id,
                AssignmentFunction = function.Name, Origin = function.Name + "()"
            });
        }
    }
}
