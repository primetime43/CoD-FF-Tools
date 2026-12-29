using System.Text;
using FastFileLib;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWBootDiagnosticsTests
{
    private static byte[] Zone(Platform platform, params (string Name, string Source)[] scripts)
    {
        var builder = new ZoneBuilder(GameVersion.WaW, "patch_mp", platform.ToString());
        foreach (var (name, source) in scripts)
            builder.AddRawFile(new RawFile(name, Encoding.Latin1.GetBytes(source)));
        return builder.Build();
    }

    [Theory]
    [InlineData(Platform.PS3, Platform.Xbox360)]
    [InlineData(Platform.Xbox360, Platform.PS3)]
    public void ChecksSavedConsoleAndContainer(Platform platform, Platform other)
    {
        using var dir = new TempDir();
        var bytes = Zone(platform, ("maps/main.gsc", "main() {}\0\0"));
        var zone = dir.Write("patch_mp.zone", bytes);
        string output = Path.ChangeExtension(zone, ".ff");
        FastFileSaveService.Save(zone, output, GameVersion.WaW, platform.ToString());
        foreach (string input in new[] { zone, output })
        {
            var result = WaWBootDiagnostics.Validate(input, target: platform);
            Assert.True(result.Status == WaWValidationStatus.Incomplete, result.Boot!.Format());
            Assert.Equal(platform, result.Platform);
            Assert.Equal(1, result.ParsedScripts);
            Assert.Equal(result.Structure!.DeclaredAssets, (uint)result.Structure.VerifiedAssets);
            var mismatch = WaWBootDiagnostics.Validate(input, target: other);
            Assert.Equal(WaWValidationStatus.Failed, mismatch.Status);
            Assert.Equal("platform", mismatch.Boot!.Findings.First().Code);
        }
        var ff = File.ReadAllBytes(output);
        File.WriteAllBytes(output, ff[..(ff.Length / 2)]);
        var corrupt = WaWBootDiagnostics.Validate(output);
        Assert.Equal(WaWValidationStatus.Failed, corrupt.Status);
        Assert.Equal("fastfile-container", corrupt.Boot!.Findings.First().Code);
    }

    [Theory]
    [InlineData(Platform.PS3)]
    [InlineData(Platform.Xbox360)]
    public void TracksRemovedDependencyAndSeparatesMissingFromUnverified(Platform platform)
    {
        using var dir = new TempDir();
        var main = ("main.gsc", @"#include maps\helper; main() {}");
        var helper = ("maps/helper.gsc", "run() {}");
        var original = dir.Write("original.zone", Zone(platform, main, helper));
        var current = dir.Write("patch_mp.zone", Zone(platform, main));
        var result = WaWBootDiagnostics.Validate(current, original: original);
        Assert.Equal(WaWValidationStatus.Incomplete, result.Status);
        Assert.Contains(result.Boot!.Findings, f => f.Evidence == WaWBootEvidence.LikelyCause &&
            f.Code == "script-dependency" && f.Detail.Contains("maps/helper.gsc"));
        Assert.Contains(result.Boot.Comparison!.Changes, c => c.StartsWith("Removed") && c.Contains("maps/helper.gsc"));
        Assert.DoesNotContain(result.Boot.Comparison.Changes, c => c.Contains("main.gsc"));
        Assert.Equal(WaWValidationStatus.Failed, WaWBootDiagnostics.Validate(current, completeLoadSet: true).Status);
        var provider = dir.Write("common.zone", Zone(platform, helper));
        var supplied = WaWBootDiagnostics.Validate(current, [provider], completeLoadSet: true, original: original);
        Assert.DoesNotContain(supplied.Boot!.Findings, f => f.Code == "script-dependency");
        Assert.Equal(1, supplied.ProviderScripts);
    }

    [Fact]
    public void RejectsInvalidHeaderAndDoesNotMistakeAnUnavailableBaselineForACleanComparison()
    {
        using var dir = new TempDir();
        var bad = dir.Write("invalid.ff", "IWff"u8.ToArray());
        var result = WaWBootDiagnostics.Validate(bad);
        Assert.Equal(WaWValidationStatus.Failed, result.Status);
        Assert.Equal("fastfile-container", Assert.Single(result.Boot!.Findings).Code);

        var zone = dir.Write("new.zone", Zone(Platform.PS3, ("config.cfg", "value")));
        var wrong = dir.Write("other.zone", Zone(Platform.Xbox360, ("config.cfg", "value")));
        var check = WaWBootDiagnostics.Validate(zone, original: wrong, emulatorLog: wrong);
        Assert.Equal(WaWValidationStatus.Incomplete, check.Status);
        Assert.Empty(check.Boot!.Comparison!.Changes);
        Assert.Contains(check.Boot.Findings, f => f.Code == "original" && f.Evidence == WaWBootEvidence.Unverified);
        Assert.DoesNotContain(check.Boot.Findings, f => f.Evidence == WaWBootEvidence.RuntimeClue);
    }

    [Fact]
    public void PartialWalkNeverInfersRemovals()
    {
        using var dir = new TempDir();
        var bytes = Zone(Platform.PS3, ("main.gsc", "main() {}"));
        var original = dir.Write("original.zone", bytes);
        Array.Clear(bytes, 0x18, 4);
        var file = dir.Write("mod.zone", bytes);
        var result = WaWBootDiagnostics.Validate(file, original: original);
        Assert.Equal(WaWValidationStatus.Failed, result.Status);
        Assert.Contains(result.Boot!.Findings, f => f.Code.StartsWith("block") && f.Evidence == WaWBootEvidence.Error);
        Assert.DoesNotContain(result.Boot.Comparison!.Changes, c => c.StartsWith("Removed"));
        Assert.Contains(result.Boot.Comparison.Changes, c => c.Contains("Block 4"));
    }

    [Theory]
    [InlineData("main() { broken(")]
    [InlineData("main() {}\0more() {}")]
    [InlineData("main() { nonexistent(); }")]
    public void IdentifiesScriptErrorAndLogContext(string source)
    {
        using var dir = new TempDir();
        var input = dir.Write("patch_mp.zone", Zone(Platform.Xbox360, ("maps/main.gsc", source)));
        var log = dir.Write("emulator.log", """
            RPCS3 error reading /dev_hdd0/patch_mp.ff
            !> invalid maps\main.gsc
            error reading other.ff
            Loaded patch_mp.ff
            """u8.ToArray());
        var report = WaWBootDiagnostics.Validate(input, emulatorLog: log);
        Assert.Equal(WaWValidationStatus.Failed, report.Status);
        Assert.Contains(report.Issues, i => i.Severity == WaWValidationSeverity.Error &&
            i.ScriptName == "maps/main.gsc" && i.Line == 1);
        var clue = Assert.Single(report.Boot!.Findings, f => f.Evidence == WaWBootEvidence.RuntimeClue);
        Assert.Contains("RPCS3", clue.Detail);
        Assert.Contains("invalid", clue.Detail);
        Assert.DoesNotContain("other.ff", clue.Detail);
        Assert.DoesNotContain("Loaded", clue.Detail);
        Assert.Contains("runtimeClue", report.ToJson());
    }
}
