using System.Numerics;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWModProjectTests
{
    private static readonly string Digest = new('A', 64);

    [Fact]
    public void RoundTripsAllEditKindsAndAnUnchangedProvider()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "example.ffmod");
        var patch = new WaWModFile("patch.ff", Digest)
        {
            Raw = [new(100, "maps/test.gsc", "main() {}\r\n", 128), new(200, "padding.bin", null, 0)],
            Localized = new() { [20] = "Café" }, Menus = new() { [310] = "menuDef {}" },
            Cells = [new(52, 7, "1000", "250"), new(60, 3, null, "é")],
            Values = [new(400, [1, 2], "Weapon", "gun", "Weapon", "old", "new", 55, 22, "base.ff"),
                new(500, [0, 255], "Effect", "smoke", "Effect", EmitterPool: 42)],
            Lights = new() { [800] = [1, 17, 255] },
            Clips = new() { [50] = new(false, new(-1, -2, -3), Vector3.One) },
            Entities = [new(35, 15, "1.5 0 5")], Links = [new(25, 12, 8, true)],
            DoorCosts = [new(35, "gate", 1250)],
            Props = [new(101, 20, new(new(-10.5f, 22, 34), new(10, -90, 0), 1.2f), false), new(101, 21, null, true)]
        };
        new WaWModProject(1, "patch.ff", [patch, new("base.ff", Digest)]).Save(path);
        var read = WaWModProject.Read(path);
        Assert.Equal("patch.ff", read.Active);
        Assert.Equal(2, read.Files.Length);
        var restored = read.Files[0];
        Assert.Equal(patch.Raw, restored.Raw);
        Assert.Equal(patch.Localized, restored.Localized);
        Assert.Equal(patch.Cells, restored.Cells);
        Assert.Equal(patch.Menus, restored.Menus);
        Assert.Equal(patch.Values[0].Bytes, restored.Values[0].Bytes);
        Assert.Equal("base.ff", restored.Values[0].Provider);
        Assert.Equal(42, restored.Values[1].EmitterPool);
        Assert.Equal(patch.Lights[800], restored.Lights[800]);
        Assert.Equal(patch.Clips, restored.Clips);
        Assert.Equal(patch.Entities, restored.Entities);
        Assert.Equal(patch.DoorCosts, restored.DoorCosts);
        Assert.Equal(patch.Links, restored.Links);
        Assert.Equal(patch.Props, restored.Props);
        Assert.Empty(read.Files[1].Raw);
        Assert.DoesNotContain(dir.Path, File.ReadAllText(path));
    }

    [Fact]
    public void RequiresExactZoneEvenIfNamesAndLengthsMatch()
    {
        using var dir = new TempDir();
        string zone = dir.Write("base.zone", [1, 2, 3]);
        var file = new WaWModFile("base.ff", WaWModProject.Fingerprint(zone));
        file.CheckOriginal(WaWModProject.Fingerprint(zone));
        File.WriteAllBytes(zone, [1, 2, 4]);
        Assert.Throws<InvalidDataException>(() => file.CheckOriginal(WaWModProject.Fingerprint(zone)));
    }

    [Theory]
    [InlineData("../base.ff")]
    [InlineData(@"C:\game\base.ff")]
    [InlineData("base.zone")]
    [InlineData("BASE.ff")]
    public void RejectsNonportableOrDuplicateMembersWithoutReplacingProject(string name)
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "test.ffmod");
        var original = new WaWModProject(1, "base.ff", [new("base.ff", Digest)]);
        original.Save(path);
        var invalid = original with { Files = [.. original.Files, new(name, Digest)] };
        Assert.Throws<InvalidDataException>(() => invalid.Save(path));
        Assert.Single(WaWModProject.Read(path).Files);
    }

    [Fact]
    public void RejectsUnsupportedVersionMissingActiveMemberAndInvalidPatches()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "test.ffmod");
        var file = new WaWModFile("base.ff", Digest);
        var project = new WaWModProject(1, file.Name, [file]);
        Assert.Throws<InvalidDataException>(() => (project with { Version = 2 }).Save(path));
        Assert.Throws<InvalidDataException>(() => (project with { Active = "other.ff" }).Save(path));
        var patch = new WaWModValue(4, [1, 2], "Weapon", "value", "Weapon");
        foreach (var bad in new[] {
            file with { Values = [patch, patch with { Offset = 5 }] },
            file with { Values = [patch with { Provider = "../external.ff", WeaponPool = 0, WeaponField = 4 }] },
            file with { Raw = [new(8, "test.gsc", "test", int.MaxValue)] } })
            Assert.Throws<InvalidDataException>(() => (project with { Files = [bad] }).Save(path));
        Assert.False(File.Exists(path));
    }
}
