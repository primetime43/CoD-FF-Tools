using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWGameplayAssignmentTests
{
    private static WaWZombieScript Inspect(string source, string file = "custom.gsc") =>
        WaWZombieGameplay.Inspect(file, source, includeAssignments: true);

    [Fact]
    public void EditsTypedAssignmentsIndividuallyAndPreservesTrivia()
    {
        const string source = """
            main(){
                level.dogs_enabled = true; // original
                level.cost = 750;
                level.delay = -0.25;
                level.rules[ "night" ][0].speed = 1.25;
                level.chests[4] = "chest4";
                flags = [];
                flags[0] = "gate";
            }
            reset(){ level.cost = 750; }
            """;
        Assert.True(WaWZombieGameplay.HasAssignments("custom.gsc", source));
        var rows = Inspect(source).Settings;
        Assert.Equal(7, rows.Count);
        Assert.Equal("level.rules[\"night\"][0].speed", rows[3].Label);
        Assert.Equal("Local arrays", rows[5].Group);
        Assert.Equal("reset", rows[6].AssignmentFunction);
        var changed = WaWZombieGameplay.Apply(source, new Dictionary<WaWZombieSetting, string>
        {
            [rows[0]] = "false", [rows[2]] = "2", [rows[3]] = "1.75", [rows[4]] = "start_chest",
            [rows[5]] = "new_gate", [rows[6]] = "1250"
        });
        Assert.Equal(source.Replace("true", "false").Replace("-0.25", "2.0").Replace("1.25", "1.75")
            .Replace("chest4", "start_chest").Replace("gate", "new_gate").Replace("750; }", "1250; }"), changed);
        Assert.Throws<InvalidOperationException>(() => WaWZombieGameplay.Apply(changed,
            new Dictionary<WaWZombieSetting, string> { [rows[6]] = "500" }));
        foreach (var (row, value) in new[] { (0, "1"), (1, "0.5"), (2, "NaN"), (4, "x\"; foo();") })
            Assert.Throws<InvalidDataException>(() => WaWZombieGameplay.Apply(source,
                new Dictionary<WaWZombieSetting, string> { [rows[row]] = value }));
    }

    [Fact]
    public void SkipsComputedAssignmentsAndNonSettings()
    {
        const string source = """
            test(i) {
                // level.debug = true;
                /# level.experiment = true; #/
                self.level.speed = 4;
                self.values[0] = 4;
                level.vars[i] = 1;
                level.vars["known"][i] = 3;
                level.factor = 2 * 5;
                level.time += 50;
                level.time++;
                level.start = (1, 2, 3);
                level.values = [];
                for (level.index = 0; level.index < 2; level.index++) {}
                text = "level.cost = 123;";
            }
            """;
        var result = Inspect(source);
        Assert.False(result.Invalid);
        Assert.Empty(result.Settings);
        Assert.False(WaWZombieGameplay.HasAssignments("custom.gsc", source));
        Assert.True(Inspect("main(){level.price = 1;").Invalid);
    }

    [Fact]
    public void TracesCrossFileFieldsAndKeepsLocalArraysScoped()
    {
        var a = Inspect("one(){level.Test[\"X\"] = 1; flags[0] = true;} two(){flags[0] = false;}");
        const string other = "one(){x = level.test [ \"X\" ]; level.test[\"X\"] += x; flags[0] = true;}";
        var b = Inspect(other, "other.gsc");
        var key = a.Settings[0].ReferenceId;
        var refs = a.Uses.Concat(b.Uses).Where(u => u.ReferenceId == key).ToArray();
        Assert.Equal(["Write", "Read", "Read + write"], refs.Select(u => u.Access));
        Assert.Equal("level.test [ \"X\" ]", other.Substring(refs[1].Offset, refs[1].Length));
        Assert.DoesNotContain(Inspect(other, "other.csc").Uses, u => u.ReferenceId == key);
        Assert.Equal(3, a.Settings.Concat(b.Settings).Where(s => s.Group == "Local arrays").Select(s => s.ReferenceId).Distinct().Count());
    }

    [Fact]
    public void KeepsResetSeparateWhenInsertingATableOverride()
    {
        var table = new WaWStringTable("mp/zombiemode.csv", 1, 2, 0, 0, 0, 0,
            [new(0, 1, "custom"), new(0, 2, "15")]);
        const string script = """boot(){set_zombie_var("custom", 5);} reset(){level.zombie_vars["custom"] = 0;}""";
        var rows = WaWZombieGameplay.Inspect("custom.gsc", script, table, includeAssignments: true).Settings;
        var result = WaWZombieGameplay.Apply(script, new Dictionary<WaWZombieSetting, string>
            { [rows[0]] = "30", [rows[1]] = "1" }, table);
        Assert.Contains("""level.zombie_vars["custom"] = 30;} reset(){level.zombie_vars["custom"] = 1;}""", result);
    }

    [Fact]
    public void PreservesSpecializedSettingsAndHelperOverridesInMixedReviews()
    {
        const string file = "maps/_zombiemode.gsc";
        const string source = """
            round_start(){
                level.round_number = 1;
                set_zombie_var("zombie_score_start",500);
                level.custom_cost = 100;
                set_zombie_var("custom", 4); level.zombie_vars["custom"] = 10;
            }
            """;
        var rows = Inspect(source, file).Settings;
        Assert.Equal(4, rows.Count);
        var start = Assert.Single(rows, r => r.Key == "start");
        var score = Assert.Single(rows, r => r.Key == "zombie_score_start");
        var custom = Assert.Single(rows, r => r.AssignmentFunction != null);
        string changed = WaWZombieGameplay.Apply(source, new Dictionary<WaWZombieSetting, string>
            { [score] = "750", [start] = "3", [custom] = "50" });
        Assert.Equal(4, Inspect(changed, file).Settings.Count);
        Assert.Contains("level.custom_cost = 50;", changed);
        Assert.Contains("level.round_number = 3;", changed);
        Assert.Contains("level.zombie_vars[\"zombie_score_start\"] = 750;", changed);
    }
}
