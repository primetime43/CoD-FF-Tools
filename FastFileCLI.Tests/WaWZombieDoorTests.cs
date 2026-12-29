using System.Text;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWZombieDoorTests
{
    private static Dictionary<string, string> Entity(string type, string name, string target = "", string cost = "750") =>
        new() { ["classname"] = type, ["targetname"] = name, ["target"] = target, ["zombie_cost"] = cost };

    [Fact]
    public void GroupsBothSidesAndFollowsDoubleDoorLeavesOnlyForDoubleDoors()
    {
        var doors = WaWZombieDoor.Read([
            Entity("trigger_use", "zombie_door", "entry"),
            Entity("script_brushmodel", "entry"),
            Entity("trigger_use", "zombie_door", "entry", "1250"),
            Entity("script_model", "entry_door"),
            Entity("trigger_use", "zombie_double_door", "hut"),
            Entity("script_model", "hut"),
            Entity("script_brushmodel", "hut_door"),
            Entity("trigger_use", "treasure_chest_use", "box"),
            Entity("trigger_use", "zombie_debris")
        ]).ToArray();
        Assert.Equal(2, doors.Length);
        Assert.Null(doors[0].ReadOnlyReason);
        Assert.Equal([0, 2], doors[0].Triggers);
        Assert.Equal([1], doors[0].Parts);
        Assert.Equal([5, 6], doors[1].Parts);
        Assert.Equal(WaWDoorKind.DoubleDoor, doors[1].Kind);
    }

    [Fact]
    public void RestrictsEditingToUnambiguousPurchasesWithStoredCosts()
    {
        var power = Entity("trigger_use", "zombie_door", "power");
        power["script_noteworthy"] = "electric_door";
        var doors = WaWZombieDoor.Read([
            power, Entity("script_model", "power"),
            Entity("script_struct", "exterior_goal", "boards"), Entity("script_brushmodel", "boards"),
            Entity("trigger_use", "zombie_door", "orphan"),
            Entity("trigger_use", "zombie_debris", "stairs", "abc"), Entity("script_model", "stairs"),
            Entity("trigger_use", "zombie_door", "shared"), Entity("trigger_use", "weapon_upgrade", "shared"),
            Entity("script_model", "shared"),
            Entity("trigger_use", "zombie_debris", "rubble"), Entity("script_model", "rubble")
        ]).ToArray();
        Assert.Equal(6, doors.Length);
        Assert.Equal("rubble", Assert.Single(doors, d => d.ReadOnlyReason == null).Target);
    }

    [Fact]
    public void ReadsPriceChoicesFromActualHintCalls()
    {
        var hints = WaWZombieDoor.ReadPrompts([("custom.gsc", """
            init(){
                // add_zombie_hint("default_buy_door_200", &"COMMENT");
                add_zombie_hint("default_buy_door_875", &"DOOR");
                add_zombie_hint("default_buy_debris_250", &"DEBRIS");
                other("default_buy_door_500", &"UNRELATED");
            }
            """)]);
        Assert.Equal([875], hints["door"]);
        Assert.Equal([250], hints["debris"]);
    }

    [Fact]
    public void MergesPriceAndPositionChangesAtOriginalOffsets()
    {
        const string first = "{\n\"zombie_cost\" \"750\"\n\"origin\" \"0 0 0\"\n}\n";
        const string second = "{\n\"origin\" \"1 1 1\"\n\"zombie_cost\" \"1000\"\n}\n";
        byte[] payload = Encoding.Latin1.GetBytes(first + second + first + "\0");
        byte[] result = WaWMapEntityOriginEditor.Replace(payload, new Dictionary<int, string> { [0] = "9 8 7" },
            new Dictionary<int, int> { [0] = 1250, [first.Length] = 250 });
        Assert.Equal(payload.Length, result.Length);
        Assert.Equal(first.Replace("750", "1250").Replace("0 0 0", "9 8 7") + second.Replace("1000", "250") + first + "\0",
            Encoding.Latin1.GetString(result));
    }

    [Theory]
    [InlineData("{\n}\n{\n\"zombie_cost\" \"750\"\n}\n\0", 500)]
    [InlineData("{\n\"zombie_cost\" \"750\"\n\"zombie_cost\" \"250\"\n}\n\0", 500)]
    [InlineData("{\n\"zombie_cost\" \"750\"\n}\n\0", -1)]
    [InlineData("{\n\"zombie_cost\" \"abc\"\n}\n\0", 500)]
    public void RejectsInvalidTriggerEdits(string text, int cost)
    {
        Assert.Throws<InvalidDataException>(() => WaWMapEntityOriginEditor.Replace(Encoding.Latin1.GetBytes(text),
            new Dictionary<int, string>(), new Dictionary<int, int> { [0] = cost }));
    }
}
