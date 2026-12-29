using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWZombieGameplayTests
{
    private const string Mode = "maps/_zombiemode.gsc";
    private const string Perks = "maps/_zombiemode_perks.gsc";
    private const string Weapons = "maps/_zombiemode_weapons.gsc";
    private const string Setup = """
        init_levelvars()
        {
            set_zombie_var("zombie_score_start", 500); // leave this intact
            /# set_zombie_var("zombie_score_start", 99999); #/
            set_zombie_var("zombie_health_increase_percent", 10, 100);
            set_zombie_var("zombie_spawn_delay", 2);
            set_zombie_var("zombie_health_start", 150);
        }
        init_dvars(){ if(getDvar("magic_chest_movable") == "") SetDvar("magic_chest_movable", "1"); }
        round_start(){ level.round_number = 1; }
        round_think(timer){ level.zombie_vars["zombie_spawn_delay"] = timer * 0.95; }
        """;
    private const string Chest = """
        treasure_chest_think(){
            cost = 950;
            if(isDefined(level.zombie_treasure_chest_cost)){cost = level.zombie_treasure_chest_cost;}
            else {cost = self.zombie_cost;}
            self set_hint_string(self, "default_treasure_chest_" + cost);
            self setCursorHint("HINT_NOICON");
            self maps\_zombiemode_score::minus_to_player_score(cost);
        }
        treasure_chest_weapon_spawn(player){
            random = RandomInt(100);
            if(level.chest_accessed >= 4 && level.chest_accessed < 8){
                if(random < 15){chance_of_joker = 100;}
            }
            level.chest_accessed = 0;
            player maps\_zombiemode_score::add_to_player_score(950);
        }
        unrelated(){ cost = 950; }
        """;

    private static string Edit(string file, string text, params (string Key, string Value)[] updates)
    {
        var settings = WaWZombieGameplay.Read(file, text);
        var changes = updates.ToDictionary(u => Assert.Single(settings, s => s.Key == u.Key), u => u.Value);
        return WaWZombieGameplay.Apply(text, changes);
    }

    [Fact]
    public void PinsAfterTableLookupAndReeditsWithoutAddingMoreAssignments()
    {
        string source = Setup.ReplaceLineEndings("\r\n") + "\0\0";
        string result = Edit(Mode, source, ("zombie_score_start", "1000"), ("zombie_health_increase_percent", "12.5"),
            ("zombie_spawn_delay", "1.2"), ("start", "3"), ("magic_chest_movable", "0"), ("delay_factor", "0.88"));
        Assert.Contains("level.zombie_vars[\"zombie_score_start\"] = 1000; // leave this intact", result);
        Assert.Contains("= 12.5 / 100.0;", result);
        Assert.Contains("level.round_number = 3;", result);
        Assert.Contains("timer * 0.88;", result);
        Assert.Contains("SetDvar(\"magic_chest_movable\", \"0\")", result);
        Assert.Contains("/# set_zombie_var(\"zombie_score_start\", 99999); #/", result);
        Assert.EndsWith("\0\0", result);
        Assert.Equal(result.Replace("1000", "1200"), Edit(Mode, result, ("zombie_score_start", "1200")));
    }

    [Fact]
    public void PairsBoxOverridesWithRefundAfterTheLocalizedLookup()
    {
        var price = Assert.Single(WaWZombieGameplay.Read(Weapons, Chest), s => s.Key == "price");
        Assert.Null(price.Value);
        var changed = Edit(Weapons, Chest, ("price", "775"), ("roll_4–7", "20"));
        Assert.Contains("+ cost); cost = 775;", changed);
        Assert.Contains("add_to_player_score(775)", changed);
        Assert.Contains("unrelated(){ cost = 950; }", changed);
        Assert.Contains("if(random < 20)", changed);
        Assert.Equal(changed.Replace("775", "625"), Edit(Weapons, changed, ("price", "625")));
        Assert.DoesNotContain(WaWZombieGameplay.Read(Weapons, Chest.Replace("950);", "amount);")), s => s.Key == "price");
        Assert.DoesNotContain(WaWZombieGameplay.Read(Weapons, Chest.Replace("RandomInt(100)", "RandomInt(50)")), s => s.Key.StartsWith("roll_"));
        Assert.DoesNotContain(WaWZombieGameplay.Read(Weapons, Chest.Replace("minus_to_player_score(cost)", "spend()")), s => s.Key == "price");
    }

    [Fact]
    public void PairsJuggernogHealthAndEditsOnlyTheSelectedPrice()
    {
        const string source = """
            vending_trigger_think(perk, player){
                switch(perk){
                    case "specialty_armorvest": cost = 2500; break;
                    case "specialty_rof": cost = 2000; break;
                }
                if(perk == "specialty_armorvest"){player.maxhealth = 160; player.health = 160;}
            }
            vending_upgrade(){cost = 5000;}
            """;
        Assert.Equal(source.Replace("160", "220").Replace("2500", "1950").Replace("5000", "4500"),
            Edit(Perks, source, ("jug_health", "220"), ("Juggernog", "1950"), ("pack", "4500")));
    }

    [Theory]
    [InlineData("start", "0")]
    [InlineData("start", "1.5")]
    [InlineData("zombie_health_start", "-100")]
    [InlineData("zombie_score_start", "9;evil()")]
    [InlineData("zombie_spawn_delay", "0")]
    [InlineData("delay_factor", "1.1")]
    [InlineData("magic_chest_movable", "2")]
    public void RejectsInvalidInputsBeforeApplying(string key, string value)
    {
        Assert.Throws<InvalidDataException>(() => Edit(Mode, Setup, (key, value)));
    }

    [Fact]
    public void RejectsStaleSettingsAndKeepsRepeatedCallsIndependent()
    {
        var old = Assert.Single(WaWZombieGameplay.Read(Mode, Setup), s => s.Key == "zombie_score_start");
        Assert.Throws<InvalidOperationException>(() => WaWZombieGameplay.Apply(Setup.Replace("500", "550"),
            new Dictionary<WaWZombieSetting, string> { [old] = "1500" }));
        Assert.Contains(WaWZombieGameplay.Read("other.gsc", Setup), s => s.Key == "zombie_score_start");
        Assert.Empty(WaWZombieGameplay.Read(Mode, Setup + "\nbad(){"));
        const string source = """
            unrelated(){level.round_number = 10;}
            init_levelvars(health){
                // set_zombie_var("zombie_health_start", 10);
                set_zombie_var("zombie_health_start", health * 2);
                set_zombie_var("zombie_score_start", 500);
                set_zombie_var("zombie_score_start", 700);
            }
            """;
        var rows = WaWZombieGameplay.Read(Mode, source);
        Assert.Equal(3, rows.Count);
        Assert.False(rows[0].Editable);
        var changed = WaWZombieGameplay.Apply(source, new Dictionary<WaWZombieSetting, string> { [rows[2]] = "900" });
        Assert.Equal(new[] { "health * 2", "500", "900" }, WaWZombieGameplay.Read(Mode, changed).Select(s => s.Value));
    }

    [Fact]
    public void DiscoversCustomTypesAndKeepsStructureAndComments()
    {
        const string file = "mods/odd_path.csc";
        const string script = """
            configure(flag){
                /# set_zombie_var("hidden", 44); #/
                if(flag) set_zombie_var("custom_gravity", -17);
                else maps\custom::Set_Zombie_Var("show_fx", false);
                set_zombie_var("blip", "welcome");
                set_zombie_var("travel", 0.5, undefined, true); // keep
                set_zombie_var("ratio", 25, 100);
            }
            """;
        Assert.True(WaWZombieGameplay.HasSettings(file, script));
        Assert.False(WaWZombieGameplay.HasSettings(file, "main(){ /* set_zombie_var(\"a\",1); */ }"));
        var rows = WaWZombieGameplay.Read(file, script);
        Assert.Equal(new[] { WaWZombieValueKind.Integer, WaWZombieValueKind.Boolean, WaWZombieValueKind.Text,
            WaWZombieValueKind.Decimal, WaWZombieValueKind.Integer }, rows.Select(r => r.Kind));
        Assert.Equal("100", rows[4].Divisor);
        string updated = Edit(file, script, ("show_fx", "true"), ("custom_gravity", "-30"), ("blip", "hello world"),
            ("travel", "0.25"), ("ratio", "35"));
        Assert.Equal(script.Replace("false", "true").Replace("-17", "-30").Replace("welcome", "hello world")
            .Replace("0.5", "0.25").Replace(", 25,", ", 35,"), updated);
        Assert.Throws<InvalidDataException>(() => Edit(file, script, ("show_fx", "1")));
        Assert.Throws<InvalidDataException>(() => Edit(file, script, ("blip", "x\");bad();")));
        Assert.Throws<InvalidDataException>(() => Edit(file, script, ("custom_gravity", "1.5")));
        Assert.Contains("1.0, undefined", Edit(file, script, ("travel", "1")));
    }

    [Fact]
    public void LinksOnlyLiteralLevelReferencesAcrossScripts()
    {
        var first = WaWZombieGameplay.Inspect("custom.gsc", "boot(){set_zombie_var(\"bonus\", 10);}");
        var other = WaWZombieGameplay.Inspect("another.gsc", """
            score(key){
                // level.zombie_vars["bonus"] = 20;
                /# level.zombie_vars["bonus"] = 3; #/
                x = level.zombie_vars["bonus"];
                level.zombie_vars["bonus"] += x;
                level.zombie_vars["bonus"] = level.zombie_vars[key];
                self.zombie_vars["bonus"] = 5;
                set_zombie_var(key, 1);
                set_zombie_var("bonus", getDvarInt("a") + 1);
            }
            """);
        Assert.Equal(new[] { "Declaration", "Read", "Read + write", "Write", "Declaration" },
            first.Uses.Concat(other.Uses).Where(u => u.Variable == "bonus").Select(u => u.Access));
        Assert.Equal(2, other.Settings.Count);
        Assert.All(other.Settings, row => Assert.False(row.Editable));
        Assert.Null(other.Settings[0].Variable);
        Assert.Equal("score", other.Uses[0].Function);
        Assert.Equal(4, other.Uses[0].Line);
        const string dynamicName = "boot(k){set_zombie_var(k,1);}";
        var readOnly = Assert.Single(WaWZombieGameplay.Read("custom.gsc", dynamicName));
        Assert.Throws<InvalidOperationException>(() => WaWZombieGameplay.Apply(dynamicName,
            new Dictionary<WaWZombieSetting, string> { [readOnly] = "3" }));
        Assert.Throws<InvalidOperationException>(() => WaWZombieGameplay.Apply(dynamicName,
            new Dictionary<WaWZombieSetting, string> { [other.Settings[0]] = "3" }));
    }

    [Fact]
    public void PinsLocalTableOverridesOnlyAtStandaloneCalls()
    {
        var table = new WaWStringTable("mp/zombiemode.csv", 1, 2, 0, 0, 0, 0,
            [new(0, 1, "custom"), new(0, 2, "15")]);
        const string script = "boot(flag){set_zombie_var(\"custom\", 5, 10); if(flag) set_zombie_var(\"custom\", 2);}";
        var rows = WaWZombieGameplay.Inspect("custom.gsc", script, table).Settings;
        Assert.True(rows[0].PinsValue);
        Assert.False(rows[1].PinsValue);
        var result = WaWZombieGameplay.Apply(script, new Dictionary<WaWZombieSetting, string> { [rows[0]] = "30" }, table);
        Assert.Contains("level.zombie_vars[\"custom\"] = 30 / 10.0;", result);
        Assert.EndsWith("if(flag) set_zombie_var(\"custom\", 2);}", result);
    }
}
