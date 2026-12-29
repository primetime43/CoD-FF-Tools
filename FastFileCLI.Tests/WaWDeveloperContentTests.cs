using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWDeveloperContentTests
{
    private const string Map = "maps/nazi_zombie_factory.gsc";
    private const string Mode = """
        #include maps\_utility;
        main() {
            /# maps\_zombiemode_devgui::init(); #/
        }
        round_spawning() {
            /# level endon("kill_round"); #/
        }
        """;
    private const string Dev = """
        /#
        zombie_devgui_give_money() { self.score += 42; }
        zombie_devgui_give_power() {}
        zombie_devgui_give_perk(key) {}
        zombie_devgui_goto_round(n) {}
        zombie_devgui_think() {}
        #/
        """;

    [Fact]
    public void ReportsDeveloperSectionsAndActiveDvarsWithExactLocations()
    {
        const string text = "main() {\r\n // /# ignored #/\r\n print(\"/# ignored #/\");\r\n /# setdvar(\"debug_a\", 1); #/\r\n getdvar(\"debug_b\");\r\n}";
        var items = WaWDeveloperContent.Read(Map, text).ToArray();
        Assert.Equal(3, items.Length);
        Assert.Equal(4, items[0].Line);
        Assert.Equal("/# setdvar(\"debug_a\", 1); #/", text.Substring(items[0].Offset, items[0].Length));
        Assert.Equal("Disabled setting", items[1].Kind);
        Assert.Equal("debug_a", items[1].Name);
        Assert.Equal("debug_b", items[2].Name);
        Assert.Equal(5, items[2].Line);
        Assert.Equal("getdvar", text.Substring(items[2].Offset, items[2].Length));
        Assert.Equal(5, WaWDeveloperContent.Read(WaWZombieMenu.DeveloperFile, Dev).Count(i => i.Kind == "Disabled function"));
    }

    [Fact]
    public void ReadsBindingsWithoutExecutingCommandsOrScanningBinaryFiles()
    {
        const string text = "// devgui_cmd hidden\n  devgui_dvar \"Camera/Speed\" speed\n";
        var items = WaWDeveloperContent.Read("devgui_camera.cfg", text).ToArray();
        Assert.Equal(["Developer file", "DevGui binding"], items.Select(i => i.Kind));
        Assert.Equal("Camera/Speed", items[1].Name);
        Assert.Equal(2, items[1].Line);
        Assert.Empty(WaWDeveloperContent.Read("devgui.bin", text));
    }

    [Fact]
    public void ResolvesOnlyActiveTargetnameExpressionsRegardlessOfScriptName()
    {
        const string text = """
            main() {
                // level thread hide_and_seek_target("missing", "unused");
                /# level thread hide_and_seek_target("disabled", "unused"); #/
                level thread hide_and_seek_target("bear", "unrelated");
            }
            hide_and_seek_target(name, flag) {
                GetEntArray(name, "targetname");
                GetEnt("trig_" + name, "targetname");
                GetEnt("panel", "targetname");
                GetEnt("wrong", "classname");
                self waittill("trigger");
                self playsound("bell");
            }
            flytrap() {}
            """;
        var item = Assert.Single(WaWDeveloperContent.EasterEggs(Map, text));
        Assert.Equal(["bear", "trig_bear", "panel"], item.Targets);
        Assert.Contains("L4", item.Source);
        Assert.Equal("hide_and_seek_target", text.Substring(item.Offset, item.Length));
        Assert.Equal(item.Targets, Assert.Single(WaWDeveloperContent.EasterEggs("maps/other.gsc", text)).Targets);
        Assert.Empty(WaWDeveloperContent.EasterEggs("maps/other.gsc", text.Replace("waittill", "println")));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void SoloMenuUsesLocalHandlersAndIsReversible(string newline)
    {
        var initial = Mode.ReplaceLineEndings(newline);
        var result = Toggle(initial, Dev);
        Assert.Equal("nazi_zombie_factory", WaWZombieMenu.SourceMap(result.Mode));
        Assert.False(result.Removing);
        Assert.Contains("self.score += 42;", result.Mode);
        Assert.DoesNotContain("zombie_devgui_think", result.Mode);
        Assert.Contains("IsSplitScreen()", result.Mode);
        Assert.Contains("is_coop()", result.Mode);
        Assert.Contains("GetDvar( \"onlinegame\" ) != \"0\"", result.Mode);
        Assert.Contains("GetDvar( \"systemlink\" ) != \"0\"", result.Mode);
        Assert.Contains("players.size > 1", result.Mode);
        Assert.Contains("level endon( \"kill_round\" );", result.Mode);
        var reverted = Toggle(result.Mode, Dev);
        Assert.True(reverted.Removing);
        Assert.Equal(initial, reverted.Mode);
    }

    [Fact]
    public void RejectsMissingOrAmbiguousHooksAndChangedMenuCode()
    {
        Assert.Throws<InvalidDataException>(() => Toggle(Mode.Replace("main()", "other()"), Dev));
        Assert.DoesNotContain("Next round", Toggle(Mode.Replace("kill_round", "other"), Dev).Commands);
        Assert.DoesNotContain("give_perk", Toggle(Mode, Dev.Replace("give_perk(key)", "give_perk()")).Mode);
        Assert.Throws<InvalidDataException>(() => Toggle(Mode, Dev + Dev));
        var result = Toggle(Mode, Dev);
        Assert.Throws<InvalidDataException>(() => Toggle(result.Mode.Replace("42", "43"), Dev));
        Assert.Throws<InvalidDataException>(() => Toggle(result.Mode.Replace("level thread", "thread"), Dev));
        Assert.Throws<InvalidDataException>(() => WaWZombieMenu.Toggle(result.Mode, Dev, "nazi_zombie_asylum"));
    }

    [Fact]
    public void FollowsQualifiedAndIncludedCallsAndLinksTriggerEvents()
    {
        var entry = new WaWScriptDocument("missions/start.gsc", """
            #include custom\scene;
            main() { thread custom\scene::activate("button"); thread finish(); }
            """);
        var scene = new WaWScriptDocument("custom/scene.gsc", """
            activate(key) {
                obj = getent(key, "targetname");
                obj waittill("damage");
                level notify("complete");
            }
            finish() { level waittill("complete"); level playsound("chime"); }
            secret_unreferenced() { }
            """);
        var entries = WaWEasterEggs.Find([entry, scene]).ToArray();
        Assert.Equal(2, entries.Length);
        Assert.All(entries, e => Assert.Equal("Event candidate", e.Kind));
        Assert.Equal("button", Assert.Single(entries[0].Targets));
        Assert.Contains("missions/start.gsc", entries[0].Source);
        Assert.Contains("complete", entries[1].Source);
        Assert.Empty(WaWEasterEggs.Find([scene]));
    }

    [Fact]
    public void CataloguesCustomDisabledCommandsAndBuildsOnlyCompatibleActions()
    {
        const string file = "custom/tools.gsc";
        const string text = """
            /#
            init() { thread listen(); }
            listen() {
                action = GetDvar("my_tools");
                switch(action) {
                    case "print_test": diagnostic(); break;
                    case "other": complex(); break;
                    case "perk_a":
                    case "perk_b": custom_give_perk(action); break;
                }
            }
            #/
            /#
            diagnostic(){ iprintlnbold("testing"); }
            complex(){ another_func(); }
            custom_give_perk(id){ println(id); }
            #/
            """;
        const string mode = @"main(){ /# /* test */ level thread custom\tools::init(); #/ }";
        var script = Assert.Single(WaWDeveloperContent.Read("custom/level.gsc", mode), e => e.MenuSource != null);
        Assert.Equal(file, script.MenuSource);
        var items = WaWDeveloperContent.Read(file, text).ToArray();
        Assert.Equal(5, items.Count(e => e.Kind == "Disabled function"));
        Assert.Equal(["print_test", "other", "perk_a", "perk_b"], items.Where(e => e.Kind == "Disabled command").Select(e => e.Name));
        foreach (var item in items.Where(x => x.Kind == "Disabled command"))
            Assert.Equal($"\"{item.Name}\"", text.Substring(item.Offset, item.Length));
        var result = WaWZombieMenu.Toggle(mode, text, "custom", "custom/level.gsc", file);
        Assert.Equal(["print_test", "perk_a", "perk_b"], result.Commands);
        Assert.DoesNotContain("complex", result.Mode);
        Assert.DoesNotContain("kill_round", result.Mode);
        Assert.Contains("GetPlayers().size > 1", result.Mode);
        Assert.Equal(mode, WaWZombieMenu.Toggle(result.Mode, text, "custom", "custom/level.gsc", file).Mode);
        Assert.Throws<InvalidDataException>(() => WaWZombieMenu.Toggle(mode, text, "custom", "custom/level.gsc", "other.gsc"));
    }

    [Fact]
    public void ASettingReadDoesNotMakeEverySwitchACommand()
    {
        const string text = """
            /#
            listen(other) {
                value = GetDvar("debug_action");
                switch(other) { case "unrelated": diagnostic(); break; }
                switch(GetDvar("custom_action")) { case "status": diagnostic(); break; }
            }
            diagnostic() { println("ready"); }
            #/
            """;
        var command = Assert.Single(WaWDeveloperContent.Read("custom.gsc", text), item => item.Kind == "Disabled command");
        Assert.Equal("status", command.Name);
        Assert.Contains("custom_action", command.Source);
        Assert.Equal(["status"], Toggle(Mode, text).Commands);
        Assert.Throws<InvalidDataException>(() => Toggle(Mode, text.Replace("println", "while(true) println")));
    }

    [Fact]
    public void SupportsLocalDeveloperInitializationAndRemovalWithoutMapNames()
    {
        const string mode = """
            main() { /# init_debug(); #/ }
            /#
            init_debug() { switch(getdvar("test")) { case "report": report(); break; } }
            report() { println("ready"); }
            #/
            """;
        const string file = "campaign/mission.gsc";
        var hook = Assert.Single(WaWDeveloperContent.Read(file, mode), e => e.MenuSource != null);
        Assert.Equal(file, hook.MenuSource);
        var result = WaWZombieMenu.Toggle(mode, mode, "local", file, file);
        Assert.Equal(["report"], result.Commands);
        Assert.Equal(mode, WaWZombieMenu.Toggle(result.Mode, result.Mode, "local", file, file).Mode);
    }

    [Fact]
    public void IgnoresCommentsAndNonStandaloneMenuCalls()
    {
        const string mode = """
            main() {
                // /# maps\tools::init(); #/
                /# if (true) maps\tools::init(); #/
                /# maps\tools::init(); println(1); #/
            }
            """;
        var items = WaWDeveloperContent.Read("any.gsc", mode).ToArray();
        Assert.Equal(2, items.Count(i => i.Kind == "Disabled initialization"));
        Assert.DoesNotContain(items, i => i.MenuSource != null);
        Assert.Throws<InvalidDataException>(() => Toggle(Mode, "/# unused() {} #/"));
    }

    private static WaWZombieMenu Toggle(string mode, string developer) =>
        WaWZombieMenu.Toggle(mode, developer, "nazi_zombie_factory");
}
