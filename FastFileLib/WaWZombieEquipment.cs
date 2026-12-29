using System.Globalization;
using Target = FastFileLib.WaWZombieSetting.Target;

namespace FastFileLib;

public static partial class WaWZombieGameplay
{
    private const string Powerups = "_zombiemode_powerups.gsc", Drops = "Power-ups", Pool = "Box pool",
        Weight = "Box weights", Prices = "Weapon prices", Ammo = "Ammo prices", Enabled = "Enabled power-ups";
    private static readonly HashSet<string> Calls = new(StringComparer.OrdinalIgnoreCase)
    {
        "set_zombie_var", "add_zombie_weapon", "include_weapon", "include_zombie_weapon",
        "add_limited_weapon", "include_powerup", "include_zombie_powerup"
    };

    internal static bool TracksCall(string name) => Calls.Contains(name);
    private static bool HasCalls(string text) => Calls.Any(name => text.Contains(name, StringComparison.OrdinalIgnoreCase));
    private static bool Identifier(string name) => name.Length is > 0 and <= 128 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    // Preserve the distinction between a registration, a map inclusion and eligibility for a roll.
    public static string[] StartingWeapons(IEnumerable<WaWZombieSetting> settings)
    {
        var included = settings.Where(s => (s.Group is Pool or "Map weapons") && s.Key.StartsWith("pool:", StringComparison.Ordinal))
            .Select(s => s.Weapon).ToHashSet();
        return settings.Where(s => s.Group == Prices && s.Weapon != null && included.Contains(s.Weapon))
            .Select(s => s.Weapon!).Distinct().Order().ToArray();
    }

    public static WaWZombieSetting[] ForMap(IReadOnlyList<WaWZombieSetting> settings)
    {
        var active = StartingWeapons(settings).ToHashSet();
        var hasMap = settings.Any(s => s.Group == "Map weapons" || s.Group == Pool && s.Key.StartsWith("pool:", StringComparison.Ordinal));
        return settings.Where(s => !hasMap || s.Weapon == null || s.Group is not (Pool or Prices or Ammo) || active.Contains(s.Weapon))
            .Select(s => s.Group == "Loadout" && active.Count == 0
                ? s with { Edit = null, Description = "Open a map with both weapon registrations and its inclusion list to choose a starting weapon." }
                : s).ToArray();
    }

    public static void ValidateSelection(IReadOnlyList<WaWZombieSetting> settings, IReadOnlyDictionary<WaWZombieSetting, string> edits)
    {
        foreach (var (s, value) in edits)
        {
            if (!settings.Contains(s) || !s.Editable) throw new InvalidDataException($"Refresh {s.Label} before editing.");
            if (s.Group == "Loadout" && !StartingWeapons(settings).Contains(value))
                throw new InvalidDataException("Select a weapon registered and included by this map.");
        }
        ValidatePools(settings, edits);
    }

    private static void ValidatePools(IReadOnlyList<WaWZombieSetting> settings, IReadOnlyDictionary<WaWZombieSetting, string> edits)
    {
        string? Value(WaWZombieSetting s) => edits.TryGetValue(s, out var change) ? change : s.Value;
        if (edits.Keys.Any(s => s.Group == Enabled) &&
            !settings.Any(s => s.Group == Enabled && s.Key != "powerup:carpenter" && Value(s) == "true"))
            throw new InvalidDataException("Keep a regular power-up enabled. Carpenter can be rerolled until enough windows are damaged.");
        if (edits.Keys.Any(s => s.Group is Pool or "Box limits") && settings.Any(s => s.Group == Pool))
        {
            var blocked = settings.Where(s => s.Group == "Box limits" && Value(s) == "0").Select(s => s.Weapon).ToHashSet();
            int count = settings.Count(s => s.Group == Pool && Value(s) == "true" && !blocked.Contains(s.Weapon));
            if (count == 0)
                throw new InvalidDataException("Keep eligible box weapons enabled. The script filters held and limited weapons before rolling.");
        }
        foreach (var (s, value) in edits)
            if (s.Group == "Loadout" && !Identifier(value))
                throw new InvalidDataException("Choose a registered weapon identifier.");
    }

    private sealed class Body((string Text, int Offset)[] tokens)
    {
        public int Length => tokens.Length;
        public string this[int i] => (uint)i < tokens.Length ? tokens[i].Text : "";
        public int At(int i) => tokens[i].Offset;
        public Target Literal(int i) => new(At(i), this[i].Length);
        public bool Is(int i, params string[] words)
        {
            if (i < 0 || i + words.Length > Length) return false;
            foreach (var w in words)
            {
                var token = this[i++];
                if (w == "#" ? !Number(token, out _) : !token.Equals(w, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }
        public int Find(params string[] words)
        {
            for (int i = 0; i < Length; i++) if (Is(i, words)) return i;
            return -1;
        }
    }

    private static void ReadEquipment(WaWScriptDocument doc, string file, List<WaWZombieSetting> settings, WaWStringTable? table)
    {
        var found = new List<WaWZombieSetting>();
        string script = Script(file);
        var bodies = new Dictionary<string, Body>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in doc.Functions)
            if (f.Name.ToLowerInvariant() is "add_zombie_weapon" or "treasure_chest_chooserandomweapon" or
                "insta_kill_on_hud" or "point_doubler_on_hud" or "insta_kill_powerup" or "double_points_powerup" or
                "time_remaning_on_insta_kill_powerup" or "time_remaining_on_point_doubler_powerup")
                bodies[f.Name] = new(doc.Reader.FunctionTokens(f));

        void Add(string key, string group, string label, string description, string? value, int at, Target? edit,
            int min = 0, int max = int.MaxValue, WaWZombieValueKind kind = WaWZombieValueKind.Integer,
            string? weapon = null, string? origin = null)
        {
            found.Add(new(file, key, group, label, description, value, doc.LineAt(at), at, doc.LineText(at), min, max,
                kind == WaWZombieValueKind.Integer) { Edit = edit, Kind = kind, Weapon = weapon, Origin = origin });
        }

        bool legacy = doc.Functions.Any(f => f.Name.Equals("include_weapon", StringComparison.OrdinalIgnoreCase) && f.Parameters.Count == 1);
        var inclusions = doc.Reader.Calls.Where(c => !c.Method && (c.Function.ToLowerInvariant() is "include_weapon" or "include_zombie_weapon")).ToArray();
        bool flags = !legacy && (doc.Functions.Any(f => f.Name.Equals("include_weapon", StringComparison.OrdinalIgnoreCase) && f.Parameters.Count >= 2) ||
            inclusions.Any(c => c.Arguments >= 2));
        var callbacks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var call in inclusions)
            if (doc.Reader.ZombieArguments?.TryGetValue(call.Position, out var span) == true && span.Count == 3)
            {
                string reference = doc.Text[span[2].Start..span[2].End];
                if (reference.StartsWith("::", StringComparison.Ordinal)) callbacks.Add(reference[2..].Trim());
            }
        var limits = doc.Reader.Calls.Where(c => c.Function.Equals("add_limited_weapon", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var f in doc.Functions)
        {
            string fn = f.Name.ToLowerInvariant();
            bool weighting = callbacks.Contains(fn) || script == Weapons && fn.EndsWith("_weighting_func", StringComparison.Ordinal);
            if (!weighting && fn is not ("include_weapons" or "include_powerups" or "init_weapons" or "round_start" or
                "watch_for_drop" or "powerup_drop" or "powerup_timeout" or "weapon_spawn_think" or "treasure_chest_chooserandomweapon") &&
                !limits.Any(c => c.Position > f.Offset && c.Position < f.End)) continue;
            var t = new Body(doc.Reader.FunctionTokens(f));
            int depth = 0, branch = 0;
            for (int i = 0; i < t.Length; i++)
            {
                if (t[i] == "{") depth++;
                if (t[i] == "}") depth--;
                if (doc.Reader.ZombieArguments?.TryGetValue(t.At(i), out var args) == true && args.Count > 0)
                {
                    string Arg(int n) => args.Count > n ? doc.Text[args[n].Start..args[n].End] : "";
                    if (!PlainString(Arg(0)) || !Identifier(Arg(0)[1..^1])) continue;
                    string id = Arg(0)[1..^1];
                    string call = t[i].ToLowerInvariant();
                    bool standalone = t[i - 1] is ";" or "{" or "}";
                    if (call == "add_limited_weapon" && args.Count == 2 && Number(Arg(1), out _))
                        Add("limit:" + id, "Box limits", id, "Threshold for filtering a weapon held by players. The script may compare for equality or use a minimum. Other rules still apply.",
                            Arg(1), args[1].Start, new(args[1].Start, Arg(1).Length), 0, 4, weapon: id);
                    if (fn == "include_weapons" && (call is "include_weapon" or "include_zombie_weapon") &&
                        args.Count <= 3 && depth == 1 && (standalone || t[i - 1] == "::"))
                    {
                        bool toggle = flags && (args.Count == 1 || Arg(1) is "true" or "false");
                        var target = args.Count == 1 ? new Target(args[0].End, 0, ", ") : new Target(args[1].Start, Arg(1).Length);
                        Add("pool:" + id, toggle ? Pool : "Map weapons", id,
                            toggle ? "Allow this registered weapon in the mystery box. Holding limits and weighting still apply. " + Arg(2)
                                : "Map registration. This call has no verified editable eligibility flag.",
                            args.Count == 1 ? "true" : Arg(1), t.At(i), toggle ? target : null, kind: WaWZombieValueKind.Boolean, weapon: id);
                    }
                    if (fn == "include_powerups" && (call is "include_powerup" or "include_zombie_powerup") &&
                        args.Count == 1 && depth == 1 && t.Is(i + 3, ")", ";"))
                    {
                        int start = t.Is(i - 4, "maps", "\\", "_zombiemode_powerups", "::") ? i - 4 : i;
                        bool guarded = t.Is(start - 4, "if", "(") && (t[start - 2] is "true" or "false") && t[start - 1] == ")";
                        if (t[start - (guarded ? 5 : 1)] is "{" or ";" or "}")
                            Add("powerup:" + id, Enabled, id, "Controls this map's power-up inclusion call. Scripted rewards can have separate rules.",
                                guarded ? t[start - 2] : "true", t.At(i), guarded ? t.Literal(start - 2) : new(t.At(start), 0, "if (", ") "),
                                kind: WaWZombieValueKind.Boolean);
                    }
                    if (fn == "init_weapons" && call == "add_zombie_weapon" && script == Weapons && args.Count is >= 3 and <= 6 &&
                        Number(Arg(2), out _) && bodies.TryGetValue("add_zombie_weapon", out var helper))
                    {
                        Registration(helper, t.At(i), id, Arg(2), args.Count < 6 ? null : Arg(5));
                    }
                }

                if (script == Mode && fn == "round_start" && depth == 2 &&
                    t.Is(i, "players", "[", "i", "]", "setweaponammoclip", "(", "\"stielhandgranate\"", ",", "0", ")", ";"))
                {
                    int p = i + 11;
                    bool existing = t.Is(p, "ff_start_weapon", "=") && PlainString(t[p + 2]) && t[p + 3] == ";";
                    if (!existing && t.Find("ff_start_weapon") >= 0) continue;
                    Add("starting_weapon", "Loadout", "Starting weapon", "Grant and equip a registered weapon during round initialization. Keeps the existing inventory and grenades.",
                        existing ? t[p + 2][1..^1] : null, existing ? t.At(p + 2) : t.At(i),
                        existing ? t.Literal(p + 2) : new(t.At(i + 10) + 1, 0, " ff_start_weapon = ",
                            "; if (IsDefined(level.zombie_weapons[ff_start_weapon])) { players[i] GiveWeapon(ff_start_weapon); players[i] SwitchToWeapon(ff_start_weapon); }"),
                        kind: WaWZombieValueKind.Text);
                }
                if (script == Weapons && fn == "weapon_spawn_think" && t.Is(i, "if", "(", "player", "has_upgrade", "(", "self", ".",
                    "zombie_weapon_upgrade", ")", ")", "{", "ammo_cost", "=", "#", ";"))
                    Numeric("upgraded_ammo", Ammo, "Upgraded refill", "Shared price when the player owns the upgraded weapon.", i + 13);

                if (script == Powerups)
                {
                    if (fn == "watch_for_drop" && t.Is(i, "level", ".", "zombie_vars", "[", "\"zombie_powerup_drop_increment\"", "]", "*=", "#", ";"))
                        Numeric("drop_growth", Drops, "Score increment multiplier", "Multiplies the score gap after a drop. 1 keeps the gap constant.", i + 7, 1, 100, true);
                    if (fn == "powerup_timeout" && depth == 1 && t.Is(i, "wait", "#", ";"))
                        Numeric("pickup_wait", Drops, "Pickup before flashing (s)", "Ground time before the flashing countdown.", i + 1, 1);
                    if (fn == "powerup_drop" && t.Is(i, "if", "(", "rand_drop") && t[i + 3] is ">" or ">=" &&
                        t.Is(i + 4, "#", ")", "{", "if", "(", "!", "level", ".", "zombie_vars", "[", "\"zombie_drop_item\"", "]") &&
                        int.TryParse(t[i + 4], out int threshold) && threshold is >= 0 and <= 100 &&
                        t.Find("rand_drop", "=", "randomint", "(", "100", ")", ";") is int roll && roll >= 0 && roll < i)
                    {
                        // RandomInt(100) gives 0..99. '> 2' and '>= 3' both let three rolls through.
                        int chance = Math.Min(100, threshold + (t[i + 3] == ">" ? 1 : 0));
                        Add("drop_roll", Drops, "Random drop chance (%)", "Chance to bypass the score check. Score-earned drops and the round cap still apply.",
                            chance.ToString(CultureInfo.InvariantCulture), t.At(i + 4),
                            new(t.At(i + 3), t.At(i + 4) + t[i + 4].Length - t.At(i + 3),
                                ">=" + doc.Text[(t.At(i + 3) + t[i + 3].Length)..t.At(i + 4)]), 0, 100);
                    }
                }
                if (weighting)
                {
                    if (t.Is(i, "num_to_add", "=", "#", ";")) Copies(i + 2);
                    if (t.Is(i, "return", "#", ";") && t[i + 1] != "0") Copies(i + 1);
                    if (t.Is(i, "num_to_add", "+=", "int", "(", "#", "*", "level", ".", "zombie_include_weapons", ".", "size", ")", ";")) Factor(i + 4);
                    if (t.Is(i, "num_to_add", "+=", "int", "(", "level", ".", "zombie_include_weapons", ".", "size", "*", "#", ")", ";")) Factor(i + 10);
                }
                if (fn == "treasure_chest_chooserandomweapon" && t.Is(i, "number_to_add", "=", "#", "*", "filtered", ".", "size", ";"))
                {
                    int j = i + 8;
                    while (j < t.Length && j < i + 35 && t[j] != "filtered") j++;
                    if (t.Is(j, "filtered", "[", "filtered", ".", "size", "]", "=") && PlainString(t[j + 7]))
                        Factor(i + 2, t[j + 7][1..^1]);
                }
            }
            void Numeric(string key, string group, string label, string description, int n, int min = 0, int max = int.MaxValue, bool fraction = false) =>
                Add(key, group, label, description, t[n], t.At(n), t.Literal(n), min, max,
                    fraction ? WaWZombieValueKind.Decimal : WaWZombieValueKind.Integer);
            void Copies(int n) => Numeric($"copies:{fn}:{++branch}", Weight, $"{fn} · entries {branch}",
                "Relative entries returned by this branch. Actual odds depend on other eligible weapons.", n, 1, 100);
            void Factor(int n, string? weapon = null) => Numeric($"factor:{fn}:{++branch}", Weight, $"{weapon ?? fn} · branch {branch}",
                "Extra entries as a fraction of the pool size in this branch. 0.1 is a multiplier, not fixed 10% odds.", n, 0, 1, true);
        }

        if (script == Powerups) LinkTimers(settings, bodies);
        settings.AddRange(found.GroupBy(s => s.Key).Where(g => g.Count() == 1).Select(g => g.Single()));

        void Registration(Body helper, int at, string id, string price, string? ammoValue)
        {
            string name = $"\"{id}\"";
            int anchor = helper.Find("PrecacheItem", "(", "weapon_name", ")", ";");
            if (anchor < 0 || helper[anchor - 1] is not ("{" or "}" or ";") ||
                helper.Find("struct", ".", "cost", "=", "cost", ";") <= anchor ||
                helper.Find("struct", ".", "ammo_cost", "=", "ammo_cost", ";") <= anchor) return;
            Price(false);
            if (ammoValue == null || Number(ammoValue, out _)) Price(true);
            if (bodies.TryGetValue("treasure_chest_chooserandomweapon", out var chooser))
                LegacyChoice(chooser, id, at);
            void Price(bool ammo)
            {
                string field = ammo ? "ammo_cost" : "cost";
                string? value = ammo ? ammoValue : price;
                string origin = value == null ? "Automatic" : "Script fallback";
                var cell = TableValue(table, id, ammo ? 2 : 1);
                if (cell?.IsUnresolved == true) { value = null; origin = "CSV reference"; }
                else if (cell?.Value is { } csv && Number(csv, out decimal n) && n <= int.MaxValue)
                {
                    value = (decimal.Ceiling(decimal.Truncate(n) / 10) * 10).ToString(CultureInfo.InvariantCulture);
                    origin = "Local CSV";
                }
                int pinned = helper.Find("if", "(", "weapon_name", "==", name, ")", field, "=", "#", ";");
                string separator = doc.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n\t" : "\n\t";
                Target target = new(helper.At(anchor), 0, $"if (weapon_name == {name}) {field} = ", ";" + separator);
                if (pinned >= 0)
                {
                    target = helper.Literal(pinned + 8);
                    value = helper[pinned + 8];
                    origin = "Override";
                }
                Add(field + ":" + id, ammo ? Ammo : Prices, id,
                    (ammo ? "Normal refill in points. Automatic ammo uses half the price rounded up to ten. Grenade and upgraded ammo can use other rules."
                        : "Weapon purchase in points. A registration alone does not guarantee a wall placement.") +
                    " Edits override the table before registration. Hint text is separate.",
                    value, pinned < 0 ? at : target.Offset, target, weapon: id, origin: origin);
            }
        }

        void LegacyChoice(Body chooser, string id, int at)
        {
            int end = chooser.Find("return", "filtered", "[", "randomint", "(", "filtered", ".", "size", ")", "]", ";");
            if (end < 0 || chooser.Find("get_is_in_box", "(") >= 0 || chooser.Find("filtered", "[", "filtered", ".", "size", "]", "=", "keys", "[", "i", "]", ";") < 0) return;
            int depth = 0;
            for (int i = 0; i < end; i++)
            {
                if (chooser[i] == "{") depth++;
                if (chooser[i] == "}") depth--;
                if (depth == 2 && chooser.Is(i, "if", "(", "keys", "[", "i", "]", "==", $"\"{id}\"", ")", "{", "continue", ";", "}")) return;
            }
            // Legacy maps append bonus copies separately. Filter the final array so these are covered too.
            int Flag(string value) => chooser.Find("if", "(", "!", "(", value, ")", "&&", "filtered", "[", "i", "]", "==", $"\"{id}\"", ")", "continue", ";");
            int flag = Math.Max(Flag("false"), Flag("true"));
            int guard = chooser.Find("ff_box_choices", "[", "ff_box_choices", ".", "size", "]", "=", "filtered", "[", "i", "]", ";");
            int insert = chooser.At(guard < 0 ? end : guard);
            if (guard < 0 && chooser.Find("ff_box_choices") >= 0) return;
            Add("legacy:" + id, Pool, id, "Filters the final legacy box draw, including bonus entries. Existing script exclusions and limits still apply.",
                flag < 0 ? "true" : chooser[flag + 4], flag < 0 ? at : chooser.At(flag),
                flag < 0 ? new(insert, 0, "if (!(", $") && filtered[i] == \"{id}\") continue; ", NewBoxFilter: guard < 0) : chooser.Literal(flag + 4),
                kind: WaWZombieValueKind.Boolean, weapon: id);
        }
    }

    private static string WrapBoxFilter(string rules) =>
        "ff_box_choices = []; for (i = 0; i < filtered.size; i++) { " + rules +
        "ff_box_choices[ff_box_choices.size] = filtered[i]; } filtered = ff_box_choices; ";

    private static void LinkTimers(List<WaWZombieSetting> settings, Dictionary<string, Body> bodies)
    {
        Link("insta_kill", "insta_kill_powerup", "zombie_insta_kill");
        Link("point_doubler", "double_points_powerup", "zombie_point_scalar");
        void Link(string name, string function, string state)
        {
            string variable = $"zombie_powerup_{name}_time";
            if (!bodies.TryGetValue(name + "_on_hud", out var hud) || !bodies.TryGetValue(function, out var effect)) return;
            var resets = bodies.Where(b => b.Value == hud || hud.Find("thread", b.Key, "(") >= 0)
                .SelectMany(b => Enumerable.Range(0, b.Value.Length).Where(i =>
                    b.Value.Is(i, "level", ".", "zombie_vars", "[", $"\"{variable}\"", "]", "=", "#", ";"))
                    .Select(i => b.Value.Literal(i + 7))).ToArray();
            int wait = effect.Find("level", ".", "zombie_vars", "[", $"\"{state}\"", "]", "=", "#", ";", "wait");
            if (wait < 0 && name == "point_doubler")
                wait = effect.Find("level", ".", "zombie_vars", "[", $"\"{state}\"", "]", "*=", "#", ";", "wait");
            int seconds = wait + (effect[wait + 10] == "(" ? 11 : 10);
            for (int i = 0; i < settings.Count; i++)
            {
                var s = settings[i];
                if (s.Variable != variable) continue;
                settings[i] = resets.Length == 2 && wait >= 0 &&
                    (effect.Is(wait + 10, "(", "#", ")", ";") || effect.Is(wait + 10, "#", ";"))
                    ? s with { Linked = effect.Literal(seconds), RefreshTimer = resets[0],
                        ResetTimer = resets[1], Value = effect[seconds], Origin = "Effect + HUD" }
                    : s with { Edit = null, Description = "Could not verify both the effect timer and HUD resets." };
            }
        }
    }
}
