using System.Globalization;

namespace FastFileLib;

public sealed record WaWZombieUse(string File, string Function, string Variable, string Access, int Offset, int Line, string Source)
{
    public string? ReferenceId { get; init; }
    public int Length { get; init; } = Variable.Length;
}

public sealed record WaWZombieScript(IReadOnlyList<WaWZombieSetting> Settings, IReadOnlyList<WaWZombieUse> Uses,
    bool Invalid = false);

public static partial class WaWZombieGameplay
{
    // Avoid parsing unrelated raw files when opening a map. Only the parser can confirm a declaration.
    public static bool HasSettings(string file, string text) => Supports(file) &&
        (Script(file) is Mode or Perks or Weapons or Powerups || HasCalls(text) &&
            new WaWScriptDocument(file, text).Reader.Calls.Any(c => c.Arguments.HasValue &&
                !c.Method && TracksCall(c.Function)));

    public static WaWZombieScript Inspect(string file, string text, WaWStringTable? table = null, bool includeAssignments = false)
    {
        bool specialized = Script(file) is Mode or Perks or Weapons or Powerups;
        if (!Supports(file) || !specialized && !HasCalls(text) && !(includeAssignments && MayHaveAssignments(text)) &&
            !text.Contains("zombie_vars", StringComparison.OrdinalIgnoreCase)) return new([], []);

        var doc = new WaWScriptDocument(file, text, null, collectDvars: false, collectZombies: true);
        if (doc.Reader.Diagnostics.Count != 0) return new([], [], Invalid: true);
        var settings = new List<WaWZombieSetting>();
        var uses = new List<WaWZombieUse>();
        var discovered = new List<WaWZombieSetting>();
        int ordinal = 0;
        foreach (var function in doc.Functions)
        {
            var tokens = doc.Reader.FunctionTokens(function);
            if (includeAssignments)
                Discover(doc, file, function, tokens, uses, discovered);
            string Token(int n) => (uint)n < tokens.Length ? tokens[n].Text : "";
            void Use(string variable, string access, int at) =>
                uses.Add(new(file, function.Name, variable, access, at, doc.LineAt(at), doc.LineText(at)));

            for (int i = 0; i < tokens.Length; i++)
            {
                var (token, offset) = tokens[i];
                if (token.Equals("set_zombie_var", StringComparison.OrdinalIgnoreCase) &&
                    doc.Reader.ZombieArguments?.TryGetValue(offset, out var args) == true)
                {
                    var setting = Declaration(doc, file, args, tokens, i, ++ordinal, table);
                    settings.Add(setting);
                    if (setting.Variable != null) Use(setting.Variable, "Declaration", args[0].Start + 1);
                }
                if (!token.Equals("level", StringComparison.OrdinalIgnoreCase) || Token(i - 1) == "." ||
                    Token(i + 1) != "." || !Token(i + 2).Equals("zombie_vars", StringComparison.OrdinalIgnoreCase) ||
                    Token(i + 3) != "[" || !PlainString(Token(i + 4)) || Token(i + 5) != "]") continue;
                Use(Token(i + 4)[1..^1], Access(Token(i + 6)), tokens[i + 4].Offset + 1);
            }
        }
        if (specialized) settings.AddRange(Specialized(doc, file));
        ReadEquipment(doc, file, settings, table);
        if (discovered.Count > 0)
        {
            // A dedicated editor can constrain a value or coordinate several writes. Never offer a second edit there.
            var owned = settings.SelectMany(s => new[] { s.Edit, s.Linked, s.RefreshTimer, s.ResetTimer })
                .Where(t => t != null).Select(t => t!.Offset).ToHashSet();
            // Newly inserted helper overrides must not renumber unrelated writes during verification.
            var occurrences = new Dictionary<string, int>();
            foreach (var row in discovered)
            {
                if (owned.Contains(row.Offset)) continue;
                int index = occurrences[row.Key] = occurrences.GetValueOrDefault(row.Key) + 1;
                settings.Add(row with { Declaration = index });
            }
        }
        return new(settings, uses);
    }

    public static WaWStringTableCell? TableValue(WaWStringTable? table, string key, int column = 1)
    {
        if (table == null || column < 1 || table.ColumnCount <= column || !table.Name.Equals("mp/zombiemode.csv", StringComparison.OrdinalIgnoreCase)) return null;
        for (int i = 0; i + column < table.Cells.Count; i += table.ColumnCount)
            if (table.Cells[i].Value == key) return table.Cells[i + column];
        return null;
    }

    private static WaWZombieSetting Declaration(WaWScriptDocument doc, string file, List<(int Start, int End)> args,
        (string Text, int Offset)[] tokens, int i, int ordinal, WaWStringTable? table)
    {
        string Argument(int index) => index < args.Count ? doc.Text[args[index].Start..args[index].End] : "";
        string name = Argument(0), literal = Argument(1);
        string? variable = PlainString(name) && name.Length > 2 ? name[1..^1] : null;
        string key = variable ?? (name.Length == 0 ? "(missing name)" : name);
        int at = args.Count >= 2 ? args[1].Start : tokens[i].Offset;
        string? divisor = args.Count < 3 || Argument(2) == "undefined" ? null : Argument(2);
        bool numeric = SignedNumber(literal, out _);
        Variables.TryGetValue(variable ?? "", out var rule);
        bool whole = rule?.Whole ?? (!literal.Contains('.') && Argument(3) != "true");
        var kind = literal switch
        {
            "true" or "false" => WaWZombieValueKind.Boolean,
            _ when PlainString(literal) => WaWZombieValueKind.Text,
            _ when numeric => whole ? WaWZombieValueKind.Integer : WaWZombieValueKind.Decimal,
            _ => WaWZombieValueKind.Expression
        };
        bool supported = variable != null && args.Count is >= 2 and <= 4 && kind != WaWZombieValueKind.Expression &&
            (args.Count < 4 || Argument(3) is "true" or "false" or "undefined") &&
            (divisor == null || numeric && SignedNumber(divisor, out var scale) && scale != 0);
        string value = kind == WaWZombieValueKind.Text ? literal[1..^1] : literal;
        WaWZombieSetting.Target? target = supported ? new(at, literal.Length) : null;

        // Only add a second statement for a standalone call. A bare if/else, thread, method
        // or nested call must keep its original control flow. Custom defaults normally edit in place.
        int next = i + 1;
        if (args.Count > 0)
            while (next < tokens.Length && tokens[next].Offset < args[^1].End) next++;
        bool standalone = i > 0 && tokens[i - 1].Text is ";" or "{" or "}" &&
            next + 1 < tokens.Length && tokens[next].Text == ")" && tokens[next + 1].Text == ";";
        bool pinned = false;
        if (standalone && supported && numeric)
        {
            int start = tokens[next + 1].Offset + 1;
            string before = $" level.zombie_vars[{name}] = ";
            string after = divisor == null ? ";" : " / " + (divisor.Contains('.') ? divisor : divisor + ".0") + ";";
            int p = next + 2;
            if (p + 6 < tokens.Length && tokens[p].Text.Equals("level", StringComparison.OrdinalIgnoreCase) &&
                tokens[p + 1].Text == "." && tokens[p + 2].Text.Equals("zombie_vars", StringComparison.OrdinalIgnoreCase) &&
                tokens[p + 3].Text == "[" && tokens[p + 4].Text == name && tokens[p + 5].Text == "]" && tokens[p + 6].Text == "=")
            {
                int first = p + 7;
                int last = first + (first < tokens.Length && tokens[first].Text is "-" or "+" ? 1 : 0);
                if (last + 1 < tokens.Length && Number(tokens[last].Text, out _) &&
                    (divisor == null ? tokens[last + 1].Text == ";" :
                    last + 3 < tokens.Length && tokens[last + 1].Text == "/" && tokens[last + 3].Text == ";" &&
                    Number(tokens[last + 2].Text, out var denominator) && Number(divisor, out var expected) && denominator == expected))
                {
                    at = tokens[first].Offset;
                    int end = tokens[last].Offset + tokens[last].Text.Length;
                    value = doc.Text[at..end];
                    target = SignedNumber(value, out _) ? new(at, value.Length) : null;
                    pinned = true;
                }
                else target = null;
            }
            else if ((divisor == null || Number(divisor, out _)) &&
                (rule != null || TableValue(table, key)?.Value is { Length: > 0 }))
                target = new(start, 0, before, after);
        }

        return new(file, key, rule?.Group ?? (variable == null ? "Dynamic" : "Script variables"),
            rule?.Label ?? key, rule?.Description ?? $"Declared in {doc.FunctionAt(at)?.Name}().",
            value, doc.LineAt(at), at, doc.LineText(at), rule?.Min ?? int.MinValue, rule?.Max ?? int.MaxValue, whole,
            Fallback: !pinned && variable != null)
            { Variable = variable, Declaration = ordinal, Divisor = divisor, Edit = target, Kind = kind };
    }

    private static bool PlainString(string s) => s.Length >= 2 && s[0] == '"' && s[^1] == '"' &&
        !s.AsSpan(1, s.Length - 2).ContainsAny('"', '\\');

    private static bool SignedNumber(string s, out decimal n) =>
        decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n);

    private static string Encode(WaWZombieSetting setting, string value)
    {
        if (setting.Kind == WaWZombieValueKind.Boolean)
            return value is "true" or "false" ? value : throw new InvalidDataException($"{setting.Label} requires true or false.");
        if (setting.Kind == WaWZombieValueKind.Text)
        {
            if (value.Contains('"') || value.Contains('\\') || value.Any(char.IsControl))
                throw new InvalidDataException($"{setting.Label} cannot contain quotes, backslashes or control characters.");
            return $"\"{value}\"";
        }
        if (value.Length > 24 || !SignedNumber(value, out decimal number) || number < setting.Minimum || number > setting.Maximum ||
            setting.Whole && value.Contains('.'))
            throw new InvalidDataException($"{setting.Label} requires a {(setting.Whole ? "whole " : "")}number from {setting.Minimum} to {setting.Maximum}.");
        // Keep the numeric type of a float literal when the user types an integral value.
        return setting.Kind == WaWZombieValueKind.Decimal && setting.Value?.Contains('.') == true && !value.Contains('.')
            ? value + ".0" : value;
    }
}
