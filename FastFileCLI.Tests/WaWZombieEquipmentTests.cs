using FastFileLib;
using System.Numerics;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWZombieEquipmentTests
{
    private const string Weapons = "maps/_zombiemode_weapons.gsc", Map = "maps/custom.gsc", Power = "maps/_zombiemode_powerups.gsc";
    private const string Register = """
        init_weapons() {
            add_zombie_weapon("sample", &"PROMPT", 750, "vo", 1);
            add_zombie_weapon("second", &"PROMPT", 800, "vo", 2, 300);
            add_zombie_weapon("dynamic", &"PROMPT", level.cost, "vo", 1);
        }
        add_zombie_weapon(weapon_name,hint,cost,weaponVO,variation_count,ammo_cost) {
            table_cost = TableLookUp("mp/zombiemode.csv",0,weapon_name,1);
            if(table_cost != "") cost = int(table_cost);
            PrecacheItem(weapon_name);
            struct = SpawnStruct();
            struct.cost = cost;
            struct.ammo_cost = ammo_cost;
        }
        """;
    private const string Include = """
        include_weapons(){
            // include_weapon("comment");
            include_weapon("sample");
            include_weapon("second", false, ::sample_weighting_func);
            include_weapon(level.random);
        }
        sample_weighting_func(){
            num_to_add = 1;
            if(level.pulls > 7) num_to_add += int(.2 * level.zombie_include_weapons.size);
            return num_to_add;
        }
        include_powerups(){
            include_powerup("custom");
            include_powerup("extra");
            include_powerup("carpenter");
            if(level.special) include_powerup("conditional");
        }
        """;

    private static string Edit(string file, string source, params (string Key, string Value)[] updates)
    {
        var settings = WaWZombieGameplay.Read(file, source);
        return WaWZombieGameplay.Apply(source, updates.ToDictionary(u => Assert.Single(settings, s => s.Key == u.Key), u => u.Value));
    }

    [Fact]
    public void OverridesPricesAfterTableAndBeforeRegistration()
    {
        var rows = WaWZombieGameplay.Read(Weapons, Register);
        Assert.DoesNotContain(rows, s => s.Weapon == "dynamic");
        Assert.Null(Assert.Single(rows, s => s.Key == "ammo_cost:sample").Value);
        string result = Edit(Weapons, Register, ("ammo_cost:sample", "110"), ("cost:sample", "225"), ("cost:second", "315"));
        result = Edit(Weapons, result, ("cost:sample", "424"));
        Assert.Contains("if (weapon_name == \"sample\") cost = 424;", result);
        Assert.DoesNotContain("225", result);
        Assert.True(result.IndexOf("cost = int", StringComparison.Ordinal) < result.IndexOf("cost = 424", StringComparison.Ordinal));
        Assert.True(result.IndexOf("ammo_cost = 110", StringComparison.Ordinal) < result.IndexOf("PrecacheItem", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => Edit(Weapons, result, ("cost:sample", "-1")));
    }

    [Fact]
    public void TogglesEligibilityWithoutUnregisteringOrDroppingWeightCallback()
    {
        var result = Edit(Map, Include, ("pool:sample", "false"), ("pool:second", "true"),
            ("factor:sample_weighting_func:2", "0.15"), ("copies:sample_weighting_func:1", "3"));
        Assert.Contains("include_weapon(\"sample\", false)", result);
        Assert.Contains("include_weapon(\"second\", true, ::sample_weighting_func)", result);
        Assert.Contains("int(0.15 *", result);
        Assert.Contains("num_to_add = 3;", result);
        Assert.Throws<InvalidDataException>(() => Edit(Map, result, ("pool:second", "false")));
        Assert.DoesNotContain(WaWZombieGameplay.Read(Map, Include), s => s.Weapon == "comment" || s.Key.Contains("conditional"));
    }

    [Fact]
    public void LegacyFiltersOnlyTheFinalDrawAndCanBeReenabled()
    {
        const string chooser = """
            treasure_chest_ChooseRandomWeapon(player) {
                keys = GetArrayKeys(level.zombie_weapons);
                filtered = [];
                for(i=0;i<keys.size;i++){ filtered[filtered.size] = keys[i]; }
                filtered[filtered.size] = "sample";
                return filtered[RandomInt(filtered.size)];
            }
            """;
        string source = Register.Replace("level.cost", "300") + "\n" + chooser;
        var result = Edit(Weapons, source, ("legacy:sample", "false"), ("legacy:second", "false"));
        Assert.Contains("filtered[i] == \"sample\"", result);
        Assert.True(result.IndexOf("ff_box_choices", StringComparison.Ordinal) > result.IndexOf("= \"sample\";", StringComparison.Ordinal));
        result = Edit(Weapons, result, ("legacy:sample", "true"));
        Assert.Equal(1, result.Split("ff_box_choices = [];").Length - 1);
        Assert.Contains("!(true)", result);
        Assert.Equal("false", Assert.Single(WaWZombieGameplay.Read(Weapons, result), s => s.Key == "legacy:second").Value);
    }

    [Fact]
    public void OnlyOffersRegisteredAndIncludedStartingWeapons()
    {
        const string mode = "maps/_zombiemode.gsc";
        const string start = """
            round_start(){
                players = get_players();
                for(i=0;i<players.size;i++){
                    players[i] setweaponammoclip("stielhandgranate", 0);
                }
            }
            """;
        var loadout = Assert.Single(WaWZombieGameplay.Read(mode, start));
        var all = WaWZombieGameplay.Read(Weapons, Register).Concat(WaWZombieGameplay.Read(Map, Include)).Append(loadout).ToArray();
        Assert.Equal(new[] { "sample", "second" }, WaWZombieGameplay.StartingWeapons(all));
        Assert.Throws<InvalidDataException>(() => WaWZombieGameplay.ValidateSelection(all, new Dictionary<WaWZombieSetting,string> { [loadout] = "unknown" }));
        Assert.Throws<InvalidDataException>(() => Edit(mode, start, ("starting_weapon", "test();")));
        string changed = Edit(mode, start, ("starting_weapon", "sample"));
        Assert.Contains("players[i] GiveWeapon(ff_start_weapon)", changed);
        Assert.Contains("players[i] SwitchToWeapon(ff_start_weapon)", changed);
        Assert.DoesNotContain("\"sample\"", Edit(mode, changed, ("starting_weapon", "second")));
    }

    [Fact]
    public void PowerupGuardPreservesOtherCallsAndRejectsCarpenterOnly()
    {
        var next = Edit(Map, Include, ("powerup:extra", "false"));
        Assert.Contains("if (false) include_powerup(\"extra\");", next);
        Assert.Throws<InvalidDataException>(() => Edit(Map, next, ("powerup:custom", "false")));
        Assert.Contains("if (true) include_powerup(\"extra\");", Edit(Map, next, ("powerup:extra", "true")));
    }

    [Theory]
    [InlineData("=")]
    [InlineData("*=")]
    public void LinksGameplayAndHudTimersAndConvertsInclusiveRandomThreshold(string operation)
    {
        string text = $$"""
            init(){ set_zombie_var("zombie_powerup_point_doubler_time", 30); }
            double_points_powerup(item){ level.zombie_vars["zombie_point_scalar"] {{operation}} 2; wait 30; }
            point_doubler_on_hud(item){
                if(level.active){level.zombie_vars["zombie_powerup_point_doubler_time"]=30;return;}
                level thread time_remaining_on_point_doubler_powerup();
            }
            time_remaining_on_point_doubler_powerup(){level.zombie_vars["zombie_powerup_point_doubler_time"]=30;}
            powerup_drop(point){
                rand_drop = randomint(100);
                if(rand_drop > 2){ if(!level.zombie_vars["zombie_drop_item"]) return; }
            }
            """;
        Assert.Equal("3", Assert.Single(WaWZombieGameplay.Read(Power, text), s => s.Key == "drop_roll").Value);
        var next = Edit(Power, text, ("zombie_powerup_point_doubler_time", "45"), ("drop_roll", "0"));
        Assert.Contains("rand_drop >= 0", next);
        Assert.Equal(4, next.Split("45").Length - 1);
        Assert.Contains("wait 45;", next);
        Assert.Contains("rand_drop >= 100", Edit(Power, next, ("drop_roll", "100")));
        Assert.Throws<InvalidDataException>(() => Edit(Power, next, ("drop_roll", "101")));
    }

    [Fact]
    public void WallBuyRequiresUniqueLinksAndPreservesRelativePositions()
    {
        var group = new Dictionary<string, string>[]
        {
            new() { ["classname"]="trigger_use", ["targetname"]="weapon_upgrade", ["zombie_weapon_upgrade"]="sample", ["target"]="model", ["origin"]="1 2 3" },
            new() { ["classname"]="script_model", ["targetname"]="model", ["target"]="chalk", ["origin"]="2 4 1" },
            new() { ["classname"]="script_brushmodel", ["targetname"]="chalk", ["origin"]="3 5 7" },
            new()
        };
        var wall = Assert.Single(WaWWallBuy.Read(group));
        var moved = wall.Move(group, new(2, 1, 4));
        Assert.Equal(new Vector3(3, 3, 2), moved[1]);
        Assert.Equal(new Vector3(4, 4, 8), moved[2]);
        Assert.Throws<InvalidDataException>(() => wall.Move(group, new(float.NaN, 0, 0)));
        group[3]["target"] = "model";
        Assert.NotNull(Assert.Single(WaWWallBuy.Read(group)).Problem);
        Assert.Throws<InvalidOperationException>(() => wall.Move(group, Vector3.One));
        Assert.Equal("1 2 3", group[0]["origin"]);
    }
}
