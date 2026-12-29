using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWZombieSpawnTests
{
    private static Dictionary<string, string> Entity(string type, string name, string target = "", string note = "") =>
        new() { ["classname"] = type, ["targetname"] = name, ["origin"] = "1 2 3", ["target"] = target, ["script_noteworthy"] = note };

    [Fact]
    public void LinksMultipleVolumesAndRecognizesDirectionalFlagsWithoutInferringMisspelledNames()
    {
        const string script = """
            setup(){
                level thread maps\_zombiemode_zone_manager::manage_zones("entry");
                // add_adjacent_zone("entry","yard","comment");
                flags[0] = "open";
                flags[1] = "power";
                add_adjacent_zone("entry","yard",flags,true);
                flags[0] = "other";
                add_adjacent_zone("yard","hall","second");
            }
            """;
        var gate = Entity("trigger_use", "zombie_door");
        gate["script_flag"] = "open";
        gate["zombie_cost"] = "950";
        var result = WaWZombieSpawns.Read([
            Entity("info_volume", "entry", "first"), Entity("info_volume", "yard", "second"),
            Entity("info_volume", "yard", "second"), Entity("info_volume", "hall", "third"),
            Entity("actor_custom", "first", note: "zombie_spawner"), Entity("actor_custom", "second", note: "zombie_spawner"),
            Entity("actor_custom", "third", note: "zombie_spawner"), Entity("script_struct", "second_rise"),
            Entity("script_struct", "second_dog"), Entity("script_struct", "secon_rise", note: "riser_door"), gate,
            Entity("node_pathnode", "second"), Entity("actor_other", "second")
        ], [("maps/custom.gsc", script)]);
        Assert.Empty(result.SkippedScripts);
        var yard = Assert.Single(result.Zones, z => z.Name == "yard");
        Assert.Equal(new[] { 1, 2 }, yard.Volumes);
        Assert.Equal(new[] { WaWSpawnKind.Zombie, WaWSpawnKind.Riser, WaWSpawnKind.Dog }, yard.Points.Select(p => p.Kind));
        var incoming = Assert.Single(yard.Conditions, c => c.FromZone == "entry");
        Assert.Contains("open AND power", incoming.Description);
        Assert.StartsWith("add_adjacent_zone", script[incoming.Offset..]);
        Assert.Contains(yard.Conditions, c => c.Trigger == 10 && c.Description.Contains("950 points"));
        Assert.Contains(yard.Conditions, c => c.FromZone == "hall");
        var entry = Assert.Single(result.Zones, z => z.Name == "entry");
        Assert.DoesNotContain(entry.Conditions, c => c.FromZone != null);
        Assert.Contains(entry.Conditions, c => c.Description.Contains("Initial zone"));
        Assert.Empty(Assert.Single(result.Zones, z => z.Name == "secon_rise").Volumes);
    }

    [Fact]
    public void TracesOlderDoorChainsAndKeepsIncompleteGroupsVisible()
    {
        var broken = Entity("actor_zombie", "bad", note: "zombie_spawner");
        broken["origin"] = "infinite";
        var result = WaWZombieSpawns.Read([
            Entity("trigger_use", "zombie_debris", "barrier"), Entity("script_model", "barrier", "upper"),
            Entity("script_brushmodel", "barrier", "upper"), Entity("actor_enemy", "upper", note: "zombie_spawner"),
            Entity("actor_dog", "dogs", note: "zombie_dog_spawner"), broken
        ], [("maps/invalid.gsc", "setup(){ manage_zones(\"bad\");")]);
        Assert.Equal("maps/invalid.gsc", Assert.Single(result.SkippedScripts));
        Assert.Equal(2, result.Zones.Count);
        var upper = Assert.Single(result.Zones, z => z.Name == "upper");
        Assert.Empty(upper.Volumes);
        Assert.Equal(0, Assert.Single(upper.Conditions).Trigger);
        Assert.Empty(Assert.Single(result.Zones, z => z.Name == "dogs").Conditions);
    }

    [Fact]
    public void UsesScriptDefaultAndResolvesWaitConditionsFromCurrentSource()
    {
        const string mode = """
            main(){ level.enemy_spawns = getEntArray("first","targetname"); }
            """;
        const string script = """
            activate(){
                flag_wait("gate");
                activate_building_zones("base","targetname");
                connect_zones("base","west",true);
            }
            """;
        var entities = new[] { Entity("info_volume", "base", "first"), Entity("actor_custom", "first", note:"zombie_spawner"),
            Entity("info_volume", "west", "later"), Entity("actor_custom", "later", note:"zombie_spawner") };
        var starts = WaWZombieSpawns.Read(entities, [("maps/_zombiemode.gsc", mode), ("maps/map.gsc", script)]);
        var first = starts.Zones.Single(z => z.Name == "base");
        Assert.Contains(first.Conditions, c => c.Description.Contains("mode default"));
        Assert.Contains(first.Conditions, c => c.Description.Contains("after gate"));
        Assert.DoesNotContain(first.Conditions, c => c.FromZone == "west");
        var changed = WaWZombieSpawns.Read(entities, [("maps/_zombiemode.gsc", mode),
            ("maps/map.gsc", """main(){maps\_zombiemode::main("later");}""")]);
        Assert.DoesNotContain(changed.Zones.SelectMany(z => z.Conditions), c => c.Description.Contains("mode default"));
        Assert.Contains(changed.Zones.Single(z => z.Name == "west").Conditions, c => c.Description.Contains("Initial group"));
    }
}
