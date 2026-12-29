using System.Globalization;

namespace FastFileLib;

public enum WaWZombieValueKind { Integer, Decimal, Boolean, Text, Expression }

/// <summary>One supported GSC setting. All positions are character offsets in the current script.</summary>
public sealed record WaWZombieSetting(string File, string Key, string Group, string Label, string Description,
    string? Value, int Line, int Offset, string Source, decimal Minimum, decimal Maximum, bool Whole,
    bool Fallback = false)
{
    internal sealed record Target(int Offset, int Length, string Before = "", string After = "", bool NewBoxFilter = false);
    internal Target? Edit { get; init; }
    internal Target? Linked { get; init; }
    internal Target? RefreshTimer { get; init; }
    internal Target? ResetTimer { get; init; }
    public string? Weapon { get; init; }
    public string? Origin { get; init; }
    public bool Editable => Edit != null;
    public WaWZombieValueKind Kind { get; init; } = Whole ? WaWZombieValueKind.Integer : WaWZombieValueKind.Decimal;
    public int Declaration { get; init; }
    public string? Variable { get; init; }
    public string? AssignmentFunction { get; init; }
    public string? ReferenceId { get; init; }
    public string? Divisor { get; init; }
    public bool PinsValue => Edit?.Length == 0 && Fallback;
}

/// <summary>Scoped edits for the WaW Zombies gameplay scripts. No VM execution or zone-byte searches.</summary>
public static partial class WaWZombieGameplay
{
    private const string Mode = "_zombiemode.gsc", Perks = "_zombiemode_perks.gsc", Weapons = "_zombiemode_weapons.gsc";
    private const string Box = "Mystery box", Health = "Zombie health", Spawn = "Spawning", Rounds = "Rounds", Points = "Points";
    private sealed record Rule(string Group, string Label, string Description, decimal Min = 0, decimal Max = int.MaxValue, bool Whole = true);
    private static readonly Dictionary<string, Rule> Variables = new()
    {
        ["zombie_powerup_drop_increment"] = new(Drops, "Points between drops", "Initial score increment. Smaller values earn drops sooner.", 1),
        ["zombie_powerup_drop_max_per_round"] = new(Drops, "Maximum drops per round", "Map initialization may set this again. Zero blocks normal drops."),
        ["zombie_powerup_point_doubler_time"] = new(Drops, "Double Points (s)", "Initial HUD timer. Matching effect and reset timers are changed together.", 1),
        ["zombie_powerup_insta_kill_time"] = new(Drops, "Insta-Kill (s)", "Initial HUD timer. Matching effect and reset timers are changed together.", 1),
        ["zombie_between_round_time"] = new(Rounds, "Between rounds (s)", "Delay before the next round.", 0.05m, Whole: false),
        ["zombie_round_time"] = new(Rounds, "Round timer (s)", "Initial timer value. Other round conditions can still apply.", 1),
        ["zombie_intermission_time"] = new(Rounds, "Intermission (s)", "Delay during the end-of-game intermission.", 0.05m, Whole: false),
        ["zombie_health_start"] = new(Health, "Starting health", "Base health before round increases.", 1),
        ["zombie_health_increase"] = new(Health, "Early increase (HP)", "Flat health increase in early rounds."),
        ["zombie_health_increase_percent"] = new(Health, "Late increase (%)", "Growth per round after the health formula switches to percentages.", 0, 100, false),
        ["zombie_spawn_delay"] = new(Spawn, "Initial spawn delay (s)", "Lower values spawn zombies faster.", 0.05m, Whole: false),
        ["zombie_spawn_dog_delay"] = new(Spawn, "Dog spawn delay (s)", "Initial delay for dog spawns.", 0.05m, Whole: false),
        ["zombie_max_ai"] = new(Spawn, "Base zombies per round", "Starting count before player and round scaling. Simultaneous AI limits are separate.", 1),
        ["zombie_ai_per_player"] = new(Spawn, "Zombies per player", "Factor used with the round multiplier to increase the spawn count."),
        ["zombie_score_start"] = new(Points, "Starting points", "Score assigned to a new player."),
        ["zombie_score_kill"] = new(Points, "Kill points", "Base score for a kill."),
        ["zombie_score_damage"] = new(Points, "Damage points", "Points for damaging a zombie."),
        ["zombie_score_bonus_melee"] = new(Points, "Melee bonus", "Additional score for a melee kill."),
        ["zombie_score_bonus_head"] = new(Points, "Headshot bonus", "Additional score for a headshot."),
        ["zombie_score_bonus_neck"] = new(Points, "Neck bonus", "Additional score for a neck hit."),
        ["zombie_score_bonus_torso"] = new(Points, "Torso bonus", "Additional score for a torso hit."),
        ["zombie_score_bonus_burn"] = new(Points, "Burn bonus", "Additional score for burning a zombie."),
        ["zombie_perk_juggernaut_health"] = new("Perks", "Juggernog health", "Player health and maximum health after drinking Juggernog.", 1)
    };

    private static string Script(string file) => WaWScriptDocument.Normalize(file).Split('/')[^1].ToLowerInvariant();
    public static bool Supports(string file) => WaWScriptDocument.IsScript(file);

    public static IReadOnlyList<WaWZombieSetting> Read(string file, string text) => Inspect(file, text).Settings;

    private static List<WaWZombieSetting> Specialized(WaWScriptDocument doc, string file)
    {
        var results = new List<WaWZombieSetting>();
        string script = Script(file);
        var t = Array.Empty<(string Text, int Offset)>();
        bool Match(int i, params string[] words)
        {
            if (i < 0 || i + words.Length > t.Length) return false;
            foreach (string word in words)
            {
                string token = t[i++].Text;
                if (word == "#" ? !Number(token, out _) : !word.Equals(token, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        WaWZombieSetting.Target Literal(int i) => new(t[i].Offset, t[i].Text.Length);
        void Add(string key, Rule rule, int i, WaWZombieSetting.Target? edit = null,
            WaWZombieSetting.Target? linked = null, bool dynamicPrice = false)
        {
            int at = t[i].Offset;
            results.Add(new(file, key, rule.Group, rule.Label, rule.Description, dynamicPrice ? null : t[i].Text,
                doc.LineAt(at), at, doc.LineText(at), rule.Min, rule.Max, rule.Whole)
                { Edit = edit ?? Literal(i), Linked = linked });
        }

        foreach (var function in doc.Functions)
        {
            string fn = function.Name.ToLowerInvariant();
            if ((script, fn) is not ((Mode, "round_start" or "round_think" or "ai_calculate_health" or "round_spawning")
                or (Perks, "vending_trigger_think" or "vending_upgrade")
                or (Weapons, "treasure_chest_think" or "treasure_chest_weapon_spawn"))) continue;
            t = doc.Reader.FunctionTokens(function);
            int depth = 0;
            bool percentRoll = false;
            for (int i = 0; i < t.Length; i++)
            {
                if (t[i].Text == "{") depth++;
                if (t[i].Text == "}") depth--;
                switch (fn)
                {
                    case "round_start" when depth == 1 && Match(i, "level", ".", "round_number", "=", "#", ";"):
                        Add("start", new(Rounds, "Starting round", "Sets the initial counter. First-round rules still run and prior health increases are not simulated.", 1), i + 4);
                        break;
                    case "round_think":
                        if (Match(i, "level", ".", "zombie_vars", "[", "\"zombie_spawn_delay\"", "]", "=", "timer", "*", "#", ";"))
                            Add("delay_factor", new(Spawn, "Delay multiplier", "Each round multiplies the delay by this factor after the script's minimum check. 1 keeps it steady.", 0.01m, 1, false), i + 9);
                        if (Match(i, "level", ".", "zombie_move_speed", "=", "level", ".", "round_number", "*", "#", ";"))
                            Add("speed", new(Rounds, "Movement speed factor", "The script multiplies the round number by this value."), i + 8);
                        break;
                    case "round_spawning" when Match(i, "multiplier", "*=", "level", ".", "round_number", "*", "#", ";"):
                        Add("count_factor", new(Spawn, "Late round multiplier", "Scales the late round spawn count by round number times this factor.", 0.001m, Whole: false), i + 6);
                        break;
                    case "ai_calculate_health" when Match(i, "if", "(", "level", ".", "round_number", ">=", "#", ")", "{", "level", ".", "zombie_health", "+="):
                        Add("health_switch", new(Health, "Percentage starts at round", "First round to use percentage growth instead of the flat health increase.", 1), i + 6);
                        break;
                    case "vending_upgrade" when Match(i, "cost", "=", "#", ";"):
                        Add("pack", Price("Pack-a-Punch"), i + 2);
                        break;
                    case "vending_trigger_think":
                        if (Match(i, "case") && Match(i + 2, ":", "cost", "=", "#", ";", "break", ";"))
                        {
                            string? perk = t[i + 1].Text switch
                            {
                                "\"specialty_armorvest\"" => "Juggernog",
                                "\"specialty_quickrevive\"" => "Quick Revive",
                                "\"specialty_fastreload\"" => "Speed Cola",
                                "\"specialty_rof\"" => "Double Tap",
                                _ => null
                            };
                            if (perk != null) Add(perk, Price(perk), i + 5);
                        }
                        if (Match(i, "if", "(", "perk", "==", "\"specialty_armorvest\"", ")", "{",
                            "player", ".", "maxhealth", "=", "#", ";", "player", ".", "health", "=", "#", ";") &&
                            t[i + 11].Text == t[i + 17].Text)
                            Add("jug_health", Variables["zombie_perk_juggernaut_health"], i + 11, linked: Literal(i + 17));
                        break;
                    case "treasure_chest_think" when depth == 1 && Match(i, "self", "set_hint_string", "(", "self", ",", "\"default_treasure_chest_\"", "+", "cost", ")", ";"):
                        BoxPrice(i);
                        break;
                    case "treasure_chest_weapon_spawn":
                        if (Match(i, "random", "="))
                            percentRoll = Match(i + 2, "RandomInt", "(", "100", ")", ";");
                        if (Match(i, "level", ".", "chest_min_move_usage", "=", "#", ";"))
                            Add("min_uses", new(Box, "Minimum uses fallback", "Minimum use threshold when the map has no override.", 1), i + 4);
                        if (Match(i, "if", "(", "level", ".", "chest_accessed", "<", "#", ")", "{", "chance_of_joker", "="))
                            Add("min_uses", new(Box, "Move threshold", "Use count before the script increases the teddy bear chance.", 1), i + 6);
                        if (Match(i, "chance_of_joker", "=", "level", ".", "chest_accessed", "+", "#", ";"))
                            Add("chance_bonus", new(Box, "Teddy roll bonus", "Added to the use count. Later conditional rolls may replace this threshold.", 0, 100), i + 6);
                        if (percentRoll && Match(i, "if", "(", "random", "<", "#", ")", "{", "chance_of_joker", "=", "100", ";"))
                            BoxChance(i);
                        if (Match(i - 6, "level", ".", "chest_accessed", "=", "0", ";", "player", "maps", "\\",
                            "_zombiemode_score", "::", "add_to_player_score", "(", "#", ")", ";"))
                            Add("refund", new(Box, "Teddy refund", "Refund if the box moves."), i + 7);
                        break;
                }
            }
        }

        if (script == Mode)
        {
            foreach (var use in WaWDvars.Read(file, doc.Text))
            {
                if (use.Disabled || use.Kind != "Script fallback" || use.Name != "magic_chest_movable" ||
                    use.Literal != WaWDvarLiteral.ScriptString || use.Value is not ("0" or "1") ||
                    doc.FunctionAt(use.Offset)?.Name != "init_dvars") continue;
                int at = use.ValueOffset + 1;
                results.Add(new(file, use.Name, Box, "Movement fallback", "0 disables movement and 1 allows it when the Dvar is empty. An existing Dvar or map rule can override it.",
                    use.Value, use.Line, at, doc.LineText(at), 0, 1, true) { Edit = new(at, 1) });
            }
        }

        // A price override also changes the fixed teddy refund, but never an unrelated score award.
        var unique = results.GroupBy(s => s.Key).Where(g => g.Count() == 1).Select(g => g.Single()).ToList();
        int price = unique.FindIndex(s => s.Key == "price");
        var refund = unique.Find(s => s.Key == "refund");
        if (price >= 0 && refund != null) unique[price] = unique[price] with { Linked = refund.Edit };
        unique.RemoveAll(s => s.Key == "refund" || s.Key == "price" && refund == null);
        return unique;

        static Rule Price(string name) => new("Perks", name + " price", "Purchase cost in points. Existing artwork and localized price text may still show the old price.");

        void BoxPrice(int i)
        {
            if (!Match(i - 9, "else", "{", "cost", "=", "self", ".", "zombie_cost", ";", "}")) return;
            if (!Enumerable.Range(i, t.Length - i).Any(j => Match(j, "minus_to_player_score", "(", "cost", ")", ";"))) return;
            // The localized hint lookup may have only the stock price key. Change the charge after that lookup.
            bool pinned = Match(i + 10, "cost", "=", "#", ";");
            if (!Match(i + (pinned ? 14 : 10), "self", "setCursorHint", "(")) return;
            if (pinned) Add("price", BoxRule(), i + 12);
            else Add("price", BoxRule(), i, new(t[i + 9].Offset + 1, 0, " cost = ", ";"), dynamicPrice: true);
        }
        static Rule BoxRule() => new(Box, "Box price and refund",
            "Overrides the map and entity price after the hint lookup and sets the teddy refund to match. The purchase prompt can still show the old price.", 1);

        void BoxChance(int i)
        {
            string? band = Match(i - 15, "if", "(", "level", ".", "chest_accessed", ">=", "4", "&&", "level", ".", "chest_accessed", "<", "8", ")", "{") ? "4–7" :
                Match(i - 15, "if", "(", "level", ".", "chest_accessed", ">=", "8", "&&", "level", ".", "chest_accessed", "<", "13", ")", "{") ? "8–12 after move" :
                Match(i - 9, "if", "(", "level", ".", "chest_accessed", ">=", "13", ")", "{") ? "13+ after move" : null;
            if (band != null) Add("roll_" + band, new(Box, $"Teddy roll {band} (%)",
                "Random roll threshold when this use-count branch runs. Forced moves and map rules still apply.", 0, 100), i + 4);
        }
    }

    private static bool Number(string text, out decimal value) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);

    public static string Apply(string text, IReadOnlyDictionary<WaWZombieSetting, string> changes, WaWStringTable? table = null)
    {
        if (changes.Count == 0) return text;
        string file = changes.Keys.First().File;
        bool discover = changes.Keys.Any(s => s.AssignmentFunction != null);
        var current = Inspect(file, text, table, discover).Settings;
        ValidatePools(current, changes);
        var replacements = new Dictionary<WaWZombieSetting.Target, string>();
        foreach (var (setting, value) in changes)
        {
            if (!current.Contains(setting)) throw new InvalidOperationException($"Refresh {file} before editing {setting.Label}.");
            if (setting.Edit == null) throw new InvalidOperationException($"{setting.Label} is read-only.");
            replacements.Add(setting.Edit, Encode(setting, value));
            if (setting.Linked != null) replacements.Add(setting.Linked, value);
            if (setting.RefreshTimer != null) replacements.Add(setting.RefreshTimer, value);
            if (setting.ResetTimer != null) replacements.Add(setting.ResetTimer, value);
        }
        foreach (var group in replacements.GroupBy(e => e.Key.Offset).OrderByDescending(g => g.Key))
        {
            var first = group.First().Key;
            if (group.Count() > 1 && group.Any(e => e.Key.Length != 0))
                throw new InvalidDataException("Multiple edits target the same script value.");
            string replacement = string.Concat(group.Select(e => e.Key.Before + e.Value + e.Key.After));
            if (first.NewBoxFilter) replacement = WrapBoxFilter(replacement);
            text = text.Remove(first.Offset, first.Length).Insert(first.Offset, replacement);
        }
        var updated = Inspect(file, text, table, discover).Settings;
        foreach (var (setting, value) in changes)
        {
            var after = updated.SingleOrDefault(s => s.Key == setting.Key && s.Declaration == setting.Declaration &&
                s.AssignmentFunction == setting.AssignmentFunction);
            string expected = setting.Kind == WaWZombieValueKind.Text ? value : replacements[setting.Edit!];
            if (after == null || !after.Editable || after.Value != expected || setting.PinsValue && after.Fallback ||
                new[] { after.Linked, after.RefreshTimer, after.ResetTimer }.Any(other =>
                    other != null && text.Substring(other.Offset, other.Length) != value))
                throw new InvalidDataException($"Could not verify {setting.Label} in {file} after editing.");
        }
        return text;
    }
}
