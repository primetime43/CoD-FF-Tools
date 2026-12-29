namespace FastFileLib;

public enum WaWSpawnKind { Zombie, Riser, Dog }

public sealed record WaWSpawnPoint(int Entity, WaWSpawnKind Kind, string Group);
public sealed record WaWSpawnCondition(string Description, string? File = null, int Offset = 0, int Line = 0,
    int? Trigger = null, string? FromZone = null);

/// <summary>Entity indices refer to one verified map_ents list. A link is evidence, not a simulated game state.</summary>
public sealed record WaWSpawnZone(string Name, IReadOnlyList<int> Volumes, IReadOnlyList<WaWSpawnPoint> Points,
    IReadOnlyList<WaWSpawnCondition> Conditions);

public sealed record WaWZombieSpawns(IReadOnlyList<WaWSpawnZone> Zones, IReadOnlyList<string> SkippedScripts)
{
    private static WaWSpawnKind? Kind(IReadOnlyDictionary<string, string> entity)
    {
        string? type = entity.GetValueOrDefault("classname");
        if (type?.StartsWith("actor_", StringComparison.OrdinalIgnoreCase) == true)
            return entity.GetValueOrDefault("script_noteworthy") switch
            {
                "zombie_spawner" => WaWSpawnKind.Zombie,
                "zombie_dog_spawner" => WaWSpawnKind.Dog,
                _ => null
            };
        if (type != "script_struct") return null;
        string name = entity.GetValueOrDefault("targetname") ?? "";
        if (name == "zombie_rise" || name.EndsWith("_zombie_rise") || entity.GetValueOrDefault("script_noteworthy") == "riser_door")
            return WaWSpawnKind.Riser;
        return null;
    }

    public static bool IsSpawn(IReadOnlyDictionary<string, string> entity) => Kind(entity) != null;

    public static WaWZombieSpawns Read(IReadOnlyList<IReadOnlyDictionary<string, string>> entities,
        IEnumerable<(string File, string Text)> scripts)
    {
        var indices = Enumerable.Range(0, entities.Count).ToArray();
        string Field(int index, string key) => entities[index].GetValueOrDefault(key) ?? "";
        string Name(int index) => Field(index, "targetname");
        var volumes = indices.Where(i => Field(i, "classname") == "info_volume" && Name(i) != "" && Field(i, "target") != "").ToArray();
        var byTarget = volumes.ToLookup(i => Field(i, "target"));
        var triggers = indices.Where(i => Field(i, "classname").StartsWith("trigger_", StringComparison.Ordinal)).ToArray();
        var byFlag = triggers.Where(i => Field(i, "script_flag") != "").ToLookup(i => Field(i, "script_flag"));
        var targets = indices.Where(i => Field(i, "target") != "").ToLookup(i => Field(i, "target"));
        var groups = new Dictionary<(string Name, bool Volume), List<WaWSpawnPoint>>();
        var rules = new List<Rule>();
        var skipped = new List<string>();
        foreach (var script in scripts.GroupBy(s => s.File, StringComparer.OrdinalIgnoreCase))
        {
            var (file, text) = script.First();
            if (!file.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase) ||
                !file.EndsWith("_zombiemode.gsc", StringComparison.OrdinalIgnoreCase) &&
                !Operations.Any(op => text.Contains(op, StringComparison.OrdinalIgnoreCase))) continue;
            if (script.Count() != 1) { skipped.Add(file); continue; }
            var doc = new WaWScriptDocument(file, text);
            if (doc.Reader.Diagnostics.Count > 0) { skipped.Add(file); continue; }
            ReadRules(doc, file, rules);
        }
        if (rules.Any(r => r.Operation == "main"))
            rules.RemoveAll(r => r.Operation == "default_start");
        bool managed = rules.Any(r => r.Operation == "manage_zones");
        foreach (int i in indices)
        {
            if (!WaWMapEntities.TryReadVector(Field(i, "origin"), out _)) continue;
            string name = Name(i);
            var kind = Kind(entities[i]);
            var links = byTarget[name].Select(Name);
            if (Field(i, "classname") == "script_struct")
            {
                // These suffixes are used by the zone manager's GetStructArray calls.
                if (managed && name.EndsWith("_dog", StringComparison.Ordinal) && byTarget.Contains(name[..^4]))
                {
                    kind = WaWSpawnKind.Dog;
                    links = byTarget[name[..^4]].Select(Name);
                }
                else if (managed && name.EndsWith("_rise", StringComparison.Ordinal) && byTarget.Contains(name[..^5]))
                {
                    kind = WaWSpawnKind.Riser;
                    links = byTarget[name[..^5]].Select(Name);
                }
                else if (kind == WaWSpawnKind.Riser && name.EndsWith("_zombie_rise", StringComparison.Ordinal))
                    links = volumes.Where(v => Name(v) == name[..^12]).Select(Name);
            }
            if (!kind.HasValue) continue;
            var names = links.Distinct().ToArray();
            foreach (var zone in names.DefaultIfEmpty(name))
            {
                var key = (zone, names.Length > 0);
                if (!groups.TryGetValue(key, out var points)) groups[key] = points = [];
                points.Add(new(i, kind.Value, name));
            }
        }

        var zones = new List<WaWSpawnZone>();
        foreach (var ((name, hasVolume), points) in groups.OrderByDescending(g => g.Key.Volume).ThenBy(g => g.Key.Name))
        {
            int[] bounds = hasVolume ? volumes.Where(i => Name(i) == name).ToArray() : [];
            var conditions = new List<WaWSpawnCondition>();
            var names = points.Select(p => p.Group).Where(n => n != "").Distinct().ToArray();
            if (hasVolume) conditions.Add(new(managed
                ? "An occupied enabled zone can activate its own spawners and connected neighbors."
                : "A volume targets this group. Map scripts control when it is monitored."));
            var gates = new HashSet<int>();
            foreach (var rule in rules)
            {
                if (rule.Group ? !names.Contains(rule.Name) : !hasVolume || rule.Name != name) continue;
                conditions.Add(rule.Condition);
                foreach (string flag in rule.Flags) gates.UnionWith(byFlag[flag]);
            }
            // Legacy doors target one or more door models which in turn target the actors.
            foreach (string group in names)
            foreach (int link in targets[group])
            {
                if (triggers.Contains(link)) gates.Add(link);
                else if (Name(link) != "" && Field(link, "classname") is "script_model" or "script_brushmodel")
                    gates.UnionWith(targets[Name(link)].Where(triggers.Contains));
            }
            foreach (var gate in gates)
            {
                string flag = Field(gate, "script_flag"), cost = Field(gate, "zombie_cost");
                string label = Name(gate) == "" ? Field(gate, "classname") : Name(gate);
                conditions.Add(new(label + (cost == "" ? "" : $" · {cost} points") + (flag == "" ? "" : $" · {flag}"), Trigger: gate));
            }
            zones.Add(new(name == "" ? "Unnamed spawners" : name, bounds, points, conditions.Distinct().ToArray()));
        }
        return new(zones, skipped);
    }

    private sealed record Rule(string Name, bool Group, string Operation, WaWSpawnCondition Condition, string[] Flags);
    private static readonly HashSet<string> Operations = new(StringComparer.OrdinalIgnoreCase)
    {
        "manage_zones", "add_adjacent_zone", "connect_zones", "enable_zone", "activate_building_zones",
        "deactivate_building_zones", "spawn_initial_outside_zombies", "_zombiemode", "manage_zone"
    };

    private static void ReadRules(WaWScriptDocument doc, string file, List<Rule> result)
    {
        bool mode = file.Replace('\\', '/').Equals("maps/_zombiemode.gsc", StringComparison.OrdinalIgnoreCase);
        var calls = doc.Reader.Calls.Where(c => c.Arguments.HasValue && (Operations.Contains(c.Function) ||
            mode && c.Function.Equals("getentarray", StringComparison.OrdinalIgnoreCase) ||
            c.Function.Equals("main", StringComparison.OrdinalIgnoreCase) &&
            c.Path?.Replace('\\','/').Equals("maps/_zombiemode", StringComparison.OrdinalIgnoreCase) == true))
            .ToDictionary(c => c.Position);
        foreach (var function in doc.Functions)
        {
            if (!calls.Keys.Any(p => p >= function.Offset && p < function.End)) continue;
            var t = doc.Reader.FunctionTokens(function);
            string Tok(int i) => (uint)i < t.Length ? t[i].Text : "";
            string? Literal(int i) => Tok(i) is { Length: > 2 } value && value[0] == '"' && value[^1] == '"' ? value[1..^1] : null;
            var arrays = new Dictionary<string, List<string>>();
            string? wait = null;
            int depth = 0;
            for (int i = 0; i < t.Length; i++)
            {
                if (Tok(i) == "{") depth++;
                if (Tok(i) == "}") depth--;
                if (Tok(i + 1) == "=") arrays.Remove(Tok(i));
                if (Tok(i + 1) == "[" && Tok(i + 3) == "]" && Tok(i + 4) == "=")
                {
                    if (depth != 1) { arrays.Remove(Tok(i)); continue; }
                    if (Tok(i + 2) == "0") arrays[Tok(i)] = [];
                    if (arrays.TryGetValue(Tok(i), out var values) && int.TryParse(Tok(i + 2), out int index) &&
                        index == values.Count && Literal(i + 5) is { } flag && Tok(i + 6) == ";") values.Add(flag);
                    else arrays.Remove(Tok(i));
                }
                if (depth == 1 && Tok(i) == "flag_wait" && Literal(i + 2) is { } waited && Tok(i + 3) == ")" && Tok(i + 4) == ";")
                    wait = waited;
                if (!calls.TryGetValue(t[i].Offset, out var call)) continue;
                string op = call.Function.ToLowerInvariant();
                int at = t[i].Offset;
                void Add(string zone, string text, string[] flags, string? from = null, bool group = false) =>
                    result.Add(new(zone, group, op, new(text, file, at, doc.LineAt(at), FromZone: from), flags));
                if (op == "getentarray" && function.Name.Equals("main", StringComparison.OrdinalIgnoreCase) &&
                    Tok(i - 4) == "level" && Tok(i - 3) == "." && Tok(i - 1) == "=" &&
                    Literal(i + 2) is { } initialGroup && Literal(i + 4) == "targetname" && Tok(i + 5) == ")")
                {
                    if (Tok(i - 2) is "enemy_spawns" or "enemy_dog_spawns")
                        result.Add(new(initialGroup, true, Tok(i - 2) == "enemy_spawns" ? "default_start" : "dog_start",
                            new("Initial group · mode default", file, at, doc.LineAt(at)), []));
                    continue;
                }
                if (op == "manage_zone" && Tok(i - 1) == "thread" && Tok(i - 7).Equals("getent", StringComparison.OrdinalIgnoreCase)
                    && Literal(i - 5) is { } volume && Literal(i - 3) == "targetname" && Tok(i - 2) == ")")
                    Add(volume, $"Monitor volume · {function.Name}()", []);
                if (op == "main")
                {
                    if (Literal(i + 2) is { } initial && Tok(i + 3) is ")" or ",")
                        Add(initial, "Initial group passed to Zombies mode", [], group: true);
                    continue;
                }
                if (Literal(i + 2) is not { } a || Tok(i + 3) is not ("," or ")")) continue;
                if (op is "add_adjacent_zone" or "connect_zones")
                {
                    if (Literal(i + 4) is not { } b || Tok(i + 5) is not ("," or ")")) continue;
                    bool adjacency = op == "add_adjacent_zone";
                    string[] flags = [];
                    string condition = $"script call in {function.Name}()";
                    if (adjacency)
                    {
                        if (Tok(i + 5) != ",") continue;
                        if (Tok(i + 7) is ")" or ",")
                        {
                            if (Literal(i + 6) is { } single) flags = [single];
                            else if (arrays.TryGetValue(Tok(i + 6), out var values)) flags = values.ToArray();
                        }
                        condition = flags.Length > 0 ? string.Join(" AND ", flags) : "computed flags";
                    }
                    int direction = i + (adjacency ? 8 : 6);
                    if (wait != null && depth == 1) { condition += $" after {wait}"; flags = [.. flags, wait]; }
                    Add(b, $"From {a} · {condition}", flags, a);
                    if (call.Arguments == (adjacency ? 3 : 2) ||
                        Tok(direction) == "false" && Tok(direction + 1) == ")")
                        Add(a, $"From {b} · {condition}", flags, b);
                    continue;
                }
                string? label = op switch
                {
                    "manage_zones" => "Initial zone",
                    "enable_zone" => "Enable",
                    "activate_building_zones" => "Monitor volume",
                    "deactivate_building_zones" => "Stop monitoring",
                    "spawn_initial_outside_zombies" => "Outside spawn call",
                    _ => null
                };
                if (label != null)
                    Add(a, $"{label} · {function.Name}()" + (wait == null ? "" : $" after {wait}"),
                        wait == null ? [] : [wait], group: op == "spawn_initial_outside_zombies");
            }
        }
    }
}
