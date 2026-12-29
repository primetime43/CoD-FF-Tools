namespace FastFileLib;

/// <summary>Reviewable source changes for the PS3 DLC scripts. No native DevGui or console commands.</summary>
public sealed record WaWZombieMenu(string Mode, bool Removing)
{
    public const string ModeFile = "maps/_zombiemode.gsc";
    public const string DeveloperFile = "maps/_zombiemode_devgui.gsc";
    private const string Marker = "// FF Tools solo menu";
    private const string Start = "if ( fftools_offline() ) level thread fftools_solo_menu();";
    private const string Stop = "level endon( \"kill_round\" );";
    private const string StopSolo = "if ( fftools_offline() ) " + Stop;

    public IReadOnlyList<string> Commands { get; init; } = [];

    // A display identifier for round-trip removal only. Never use script text as a disk path.
    public static string? SourceMap(string mode)
    {
        const string prefix = Marker + " from ";
        int index = mode.IndexOf(prefix, StringComparison.Ordinal);
        if (index < 0) return null;
        string map = mode[(index + prefix.Length)..].Split(['\r', '\n'], 2)[0];
        return ValidId(map) ? map : null;
    }

    private static bool ValidId(string name) => name.Length is > 0 and <= 256 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    public static string ReadDeveloperSource(string path, string script)
    {
        var (zone, references) = WaWPs3Validator.ReadProvider(path);
        var matches = RawFileScanner.ReadWaWPs3RawFiles(zone, references)
            .Where(f => WaWScriptDocument.Normalize(f.Name).Equals(script, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException($"Expected one definition of {script} in the selected file.");
        return new System.Text.UTF8Encoding(false, true).GetString(matches[0].Data).TrimEnd('\0');
    }

    internal static string? HookSource(WaWScriptDocument doc, int start, WaWDeveloperContent.Section section, WaWScriptCall call)
    {
        if (!doc.Name.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase) ||
            doc.FunctionAt(start)?.Name.Equals("main", StringComparison.OrdinalIgnoreCase) != true ||
            call.Arguments != 0 || !WaWDeveloperContent.IsInitializer(call.Function) ||
            section.Document.Reader.Diagnostics.Count != 0) return null;
        if (call.Path == null && !WaWDeveloperContent.IsDebugName(call.Function)) return null;
        string statement = section.Document.Reader.Tokens(start + 2 - section.Offset, section.Document.Text.Length - 2)
            .Replace('\\', '/');
        string init = (call.Path == null ? "" : call.Path + "::") + call.Function + "();";
        return statement == init || statement == "thread" + init || statement == "levelthread" + init
            ? call.Path == null ? doc.Name : call.Path + ".gsc" : null;
    }

    public static WaWZombieMenu Toggle(string mode, string developer, string map, string modeFile = ModeFile,
        string developerFile = DeveloperFile)
    {
        if (!ValidId(map)) throw new InvalidDataException("Invalid source identifier.");
        string nl = NewLine(mode);
        string InMode(string line) => nl + "\t" + line + " " + Marker + nl;
        var dev = Parse(developerFile, developer);
        var sections = dev.Reader.DeveloperBlocks.Where(b => dev.FunctionAt(b.Start) == null)
            .Select(b => Parse(dev.Name, developer[(b.Start + 2)..(b.End - 2)])).ToArray();
        var functions = sections.SelectMany(d => d.Functions.Select(f => (Document: d, Function: f))).ToArray();
        if (functions.GroupBy(x => x.Function.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            throw new InvalidDataException("Multiple disabled functions share a name in the developer script.");
        var commands = new List<(string Label, string Statement)>();
        var selected = new List<string>();
        var active = Parse(modeFile, mode);
        static int[] RoundHooks(WaWScriptDocument doc) => doc.Reader.DeveloperBlocks.Where(b =>
            doc.FunctionAt(b.Start)?.Name.Equals("round_spawning", StringComparison.OrdinalIgnoreCase) == true &&
            doc.Reader.Tokens(b.Start + 2, b.End - 2) == "levelendon(\"kill_round\");").Select(b => b.End).ToArray();
        var stops = RoundHooks(active);

        // Case labels are evidence for the action and the argument. A handler's name alone
        // cannot tell us which perk identifiers or parameter values the dispatcher accepts.
        var dispatch = (from document in sections
                        from branches in document.Reader.StringCases.GroupBy(c => c.Switch)
                        let selector = document.Reader.DvarSwitch(branches.Key)
                        where selector != null
                        from entry in branches
                        select (Document: document, Case: entry, selector!.Value.Variable)).ToArray();
        bool noCases = sections.All(d => d.Reader.StringCases.Count == 0);
        foreach (var (doc, f) in functions)
        {
            // Do not transplant calls into a different mode namespace or leave disabled helpers behind.
            var dependencies = doc.Reader.Calls.Where(c => c.Position >= f.Offset && c.Position < f.End);
            if (dependencies.Any(c => c.Path == null
                ? functions.Any(other => other.Function.Name.Equals(c.Function, StringComparison.OrdinalIgnoreCase)) ||
                    c.Function.Equals("get_players", StringComparison.OrdinalIgnoreCase) &&
                    !active.Reader.Includes.ContainsKey("maps/_utility") && !active.Reader.Functions.ContainsKey("get_players")
                : (c.Path + ".gsc").Equals(ModeFile, StringComparison.OrdinalIgnoreCase) &&
                    !active.Name.Equals(ModeFile, StringComparison.OrdinalIgnoreCase))) continue;
            int before = commands.Count;
            string name = f.Name;
            var cases = dispatch.Where(x => x.Document.Reader.Calls.Any(c => c.Position >= x.Case.Body &&
                c.Position < x.Case.End && c.Path == null && c.Function.Equals(name, StringComparison.OrdinalIgnoreCase)))
                .Select(x => (x.Case.Label, Body: x.Document.Reader.Tokens(x.Case.Body, x.Case.End), x.Variable)).ToArray();
            bool Uses(string expression) => cases.Any(c => c.Body == expression + ";break;");
            bool stock = name.StartsWith("zombie_devgui_", StringComparison.OrdinalIgnoreCase);
            bool standalone = stock && noCases;
            if (name.EndsWith("_give_money", StringComparison.OrdinalIgnoreCase) && f.Parameters.Count == 0 &&
                (standalone || Uses($"array_thread(get_players(),::{name})")))
                commands.Add(("Give points", $"player {name}();"));
            else if (name.EndsWith("_give_power", StringComparison.OrdinalIgnoreCase) && f.Parameters.Count == 0 &&
                (standalone || Uses(name + "()")))
                commands.Add(("Activate power", name + "();"));
            else if (name.EndsWith("_give_perk", StringComparison.OrdinalIgnoreCase) && f.Parameters.Count == 1)
            {
                foreach (var (label, body, variable) in cases.Distinct())
                {
                    if (variable == null || !ValidId(label) || body != $"{name}({variable});break;") continue;
                    string title = label switch
                    {
                        "specialty_armorvest" => "Juggernog machine",
                        "specialty_quickrevive" => "Quick Revive machine",
                        "specialty_fastreload" => "Speed Cola machine",
                        "specialty_rof" => "Double Tap machine",
                        _ => label
                    };
                    commands.Add((title, $"{name}( \"{label}\" );"));
                }
            }
            else if (name.EndsWith("_goto_round", StringComparison.OrdinalIgnoreCase) && f.Parameters.Count == 1 &&
                stops.Length == 1 && (standalone || Uses($"{name}(level.round_number+1)")))
                commands.Add(("Next round", $"{name}( level.round_number + 1 );"));
            else if (!stock && f.Parameters.Count == 0 && Uses(name + "()") && SimpleTest(doc, f))
            {
                var entry = cases.First(c => c.Body == name + "();break;");
                if (ValidId(entry.Label)) commands.Add((entry.Label, name + "();"));
            }
            if (before != commands.Count)
                selected.Add(doc.Text[f.Offset..f.End].ReplaceLineEndings(nl));
        }
        if (commands.Count is 0 or > 512)
            throw new InvalidDataException("No compatible solo command set was found. Inspect the disabled functions and commands in Developer Content.");
        bool rounds = commands.Any(c => c.Label == "Next round");
        string labels = string.Join("\n    ", commands.Select((c, i) => $"labels[{i}] = \"{c.Label}\";"));
        string actions = string.Join("\n                    ", commands.Select((c, i) => $"case {i}: {c.Statement} break;"));
        string controller = Controller.Replace("LABELS", labels).Replace("ACTIONS", actions);
        if (!active.Reader.Includes.ContainsKey("maps/_utility") && !active.Reader.Functions.ContainsKey("is_coop"))
            controller = controller.Replace("is_coop()", "GetPlayers().size > 1");
        string menu = nl + Marker + " from " + map.ToLowerInvariant() + nl + controller.ReplaceLineEndings(nl) + nl + string.Join(nl, selected) + nl;
        bool removing = mode.Contains(Marker);
        if (removing && !mode.EndsWith(menu, StringComparison.Ordinal)) throw Modified();
        string original = removing ? mode[..^menu.Length].Replace(InMode(Start), "").Replace(InMode(StopSolo), "") : mode;
        if (original.Contains(Marker)) throw Modified();
        var source = removing ? Parse(modeFile, original) : active;
        var hooks = new List<(int Position, string Line)>();
        foreach (var (start, end) in source.Reader.DeveloperBlocks)
        {
            if (source.FunctionAt(start)?.Name.Equals("main", StringComparison.OrdinalIgnoreCase) != true) continue;
            var section = WaWDeveloperContent.ReadSection(source, start, end);
            if (section.Document.Reader.Calls.Any(c => dev.Name.Equals(HookSource(source, start, section, c), StringComparison.OrdinalIgnoreCase)))
                hooks.Add((end, Start));
        }
        if (hooks.Count != 1) throw new InvalidDataException($"Expected one disabled initialization of {dev.Name} in main().");
        if (rounds) hooks.Add((RoundHooks(source).Single(), StopSolo));
        string installed = original;
        foreach (var (position, line) in hooks.OrderByDescending(h => h.Position))
            installed = installed.Insert(position, InMode(line));
        installed += menu;
        if (removing && installed != mode) throw Modified();
        var enabled = Parse(modeFile, installed);
        if (enabled.Functions.Count != source.Functions.Count + selected.Count + 2)
            throw new InvalidDataException("Unexpected active functions after restoring the menu.");
        return new(removing ? original : installed, removing) { Commands = commands.Select(c => c.Label).ToArray() };
    }

    private static bool SimpleTest(WaWScriptDocument doc, WaWScriptFunction f)
    {
        var calls = doc.Reader.Calls.Where(c => c.Position >= f.Offset && c.Position < f.End).ToArray();
        if (calls is not [{ Path: null, Method: false, Arguments: 1 } call] ||
            call.Function.ToLowerInvariant() is not ("print" or "println" or "iprintln" or "iprintlnbold") ||
            doc.Reader.LeadingStrings(call).FirstOrDefault() is not { } message) return false;
        return doc.Reader.Tokens(f.Offset, f.End) == $"{f.Name}(){{{call.Function}(\"{message}\");}}";
    }

    private static InvalidDataException Modified() => new("The menu or its source functions have changed. Review the script before removing it.");
    private static string NewLine(string text) => text.Contains("\r\n") ? "\r\n" : "\n";

    private static WaWScriptDocument Parse(string name, string text)
    {
        var doc = new WaWScriptDocument(name, text);
        if (text.Contains('\0') || doc.Reader.Diagnostics.Count > 0)
            throw new InvalidDataException($"Cannot safely modify {name}. {doc.Reader.Diagnostics.FirstOrDefault()?.Message ?? "Unexpected null byte."}");
        return doc;
    }

    private const string Controller = """
        fftools_offline()
        {
            if ( is_coop() || IsSplitScreen() || GetDvar( "onlinegame" ) != "0" || GetDvar( "systemlink" ) != "0" )
                return false;
            return true;
        }

        fftools_solo_menu()
        {
            level endon( "intermission" );
            labels = [];
            LABELS
            choice = -1;
            held = 0;
            for ( ;; )
            {
                wait 0.05;
                if ( !fftools_offline() )
                    return;
                players = GetPlayers();
                if ( players.size > 1 )
                    return;
                if ( players.size == 0 || !IsAlive( players[0] ) || !players[0] AdsButtonPressed() )
                {
                    choice = -1;
                    held = 0;
                    continue;
                }
                player = players[0];
                if ( player UseButtonPressed() )
                {
                    held++;
                    if ( held != 12 )
                        continue;
                    if ( choice < 0 )
                        choice = 0;
                    else
                    {
                        switch ( choice )
                        {
                            ACTIONS
                        }
                        choice = -1;
                        continue;
                    }
                }
                else
                {
                    advance = choice >= 0 && held > 0 && held < 12;
                    held = 0;
                    if ( !advance )
                        continue;
                    choice = (choice + 1) % labels.size;
                }
                iprintlnbold( labels[choice] + "  |  Tap Use: next  Hold: run" );
            }
        }
        """;
}
