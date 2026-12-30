using System.Text;
using FastFileLib;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWConversionChecksTests
{
    private static string Patch(TempDir dir, string name, Platform platform, params (string Name, string Source)[] files)
    {
        var zone = new ZoneBuilder(GameVersion.WaW, "patch_mp", platform.ToString());
        foreach (var file in files)
            zone.AddRawFile(new RawFile(file.Name, Encoding.Latin1.GetBytes(file.Source)));
        var output = Path.Combine(dir.Path, name + ".ff");
        FastFileSaveService.Save(dir.Write(name + ".zone", zone.Build()), output, GameVersion.WaW, platform.ToString());
        return output;
    }

    [Theory]
    [InlineData(Platform.Xbox360, Platform.PS3)]
    [InlineData(Platform.PS3, Platform.Xbox360)]
    [InlineData(Platform.PC, Platform.Wii)]
    public void ChecksParsedCallsControlsAndQualifiedReferencesBeforeWriting(Platform source, Platform target)
    {
        using var dir = new TempDir();
        const string script = """
            main() {
                // isps3(); self buttonPressed("BUTTON_COMMENT");
                if (isXenon()) self buttonPressed("BUTTON_A");
                if (getDvar("ps3Game") == "true") self useButtonPressed();
                self setClientDvar("menu", "bind DPAD_UP +actionslot 1;bind BUTTON_BACK +scores");
                self thread maps\missing::start();
                level.callback = maps\callbacks::run;
                self iPrintLn("Not a bind BUTTON_TEST or isXbox()");
                /# self buttonPressed("BUTTON_COMMENT"); #/
                self notifyOnPlayerCommand("menu", "+actionslot 1");
                getXuid();
            }
            getXuid() { return 0; }
            """;
        var path = Patch(dir, "src", source, ("maps/demo.gsc", script),
            ("menu.cfg", "// bind BUTTON_COMMENT +use\nbind BUTTON_CROSS +use // comment"),
            ("ignored.bin", "bind BUTTON_COMMENT +use"));
        var output = dir.Write("out.ff", [0x5a]);
        var cancelled = FastFileConverter.ConvertPatch(path, output, target, confirmOmissions: _ => false);
        Assert.True(cancelled.Cancelled, cancelled.Message);
        Assert.Equal(new byte[] { 0x5a }, File.ReadAllBytes(output));
        Assert.Empty(cancelled.SkippedFiles);
        var rows = cancelled.Compatibility;
        Assert.Contains(rows, r => r.Category == "Platform" && r.Line == 3 && r.Detail.Contains("isXenon"));
        Assert.Contains(rows, r => r.Category == "Platform" && r.Line == 4 && r.Detail.Contains("ps3Game"));
        Assert.Contains(rows, r => r.Category == "Binding" && r.Line == 3 && r.Detail == "BUTTON_A");
        Assert.Equal(2, rows.Count(r => r.Category == "Binding" && r.Line == 5));
        Assert.Contains(rows, r => r.Category == "Binding" && r.Line == 10 && r.Detail.Contains("+actionslot 1"));
        Assert.Contains(rows, r => r.File == "menu.cfg" && r.Line == 2 && r.Detail.Contains("BUTTON_CROSS"));
        Assert.Contains(rows, r => r.Line == 6 && r.Detail.Contains("maps/missing.gsc"));
        Assert.Contains(rows, r => r.Line == 7 && r.Detail.Contains("maps/callbacks.gsc"));
        Assert.DoesNotContain(rows, r => r.Detail.Contains("COMMENT") || r.Detail.Contains("BUTTON_TEST") ||
            r.Detail.Contains("getXuid") || r.Detail.Contains("useButtonPressed"));
    }

    [Fact]
    public void RechecksSelectedScriptsAndBaseRemovalsWithoutChangingSourceBytes()
    {
        using var dir = new TempDir();
        const string script = """
            #include maps\shared;
            main() { isXenon(); maps\helper::run(); }
            """;
        var input = Patch(dir, "src", Platform.Xbox360, ("main.gsc", script), ("maps/helper.gsc", "run() {}"),
            ("menu.cfg", "bind BUTTON_X +use"));
        var target = Patch(dir, "base", Platform.PS3, ("maps/SHARED.gsc", "isXenon() { return 1; }"),
            ("base.csc", "run() {}"));
        var output = Path.Combine(dir.Path, "new.ff");
        var result = FastFileConverter.ConvertWithBase(input, target, output, Platform.PS3, preview =>
        {
            Assert.Single(preview.CheckCompatibility(), f => f.Category == "Binding");
            Assert.DoesNotContain(preview.CheckCompatibility(), f => f.Category == "Platform" || f.Category == "Script");
            preview.BaseOnlyScripts.Single(s => s.ReferencedBy != null).Remove = true;
            Assert.Contains(preview.CheckCompatibility(), f => f.Detail.Contains("removed script"));
            foreach (var file in preview.BaseOnlyScripts) file.Remove = false;
            foreach (var item in preview.Changes) item.Selected = item.Name == "main.gsc";
            return true;
        });
        Assert.True(result.Success, result.Message);
        var finding = Assert.Single(result.Compatibility);
        Assert.Contains("maps/helper.gsc", finding.Detail);
        Assert.Contains("Include the source", finding.Advice);
        var saved = WaWScriptDocument.ReadProvider(output).Single(d => d.Name == "main.gsc");
        Assert.Equal(script, saved.Text);
    }

    [Fact]
    public void UsesCompanionsAndContextSpecificResearchWithoutCopyingThem()
    {
        using var dir = new TempDir();
        const string script = """
            #include maps\shared;
            main() { helper(); self customApi(); customApi(); observed(); self useButtonPressed(); }
            """;
        var input = Patch(dir, "src", Platform.PS3, ("main.gsc", script),
            ("main.csc", "main() { self customApi(); }"));
        var reference = Patch(dir, "companion", Platform.Xbox360, ("maps/shared.gsc", "helper() {}"),
            ("other.gsc", "test() { observed(); }"));
        var profile = dir.Write("native.json", """
            {"game":"WaW","platform":"Xbox360","functions":[
              {"kind":"gsc.method","name":"customApi","status":"incompatible","evidence":"test build"},
              {"kind":"gsc.global","name":"customApi","status":"supported","evidence":"test global table"}]}
            """u8.ToArray());
        var output = Path.Combine(dir.Path, "out.ff");
        var result = FastFileConverter.ConvertPatch(input, output, Platform.Xbox360, referenceFiles: [reference, profile]);
        Assert.True(result.Success, result.Message);
        var calls = result.CompatibilityReport.Functions;
        Assert.Contains(calls, f => f.Category == "Script definition" && f.Advice.Contains("companion.ff") &&
            f.Advice.Contains("maps/shared.gsc:1"));
        Assert.Contains(calls, f => f.Category == "Observed call" && f.Advice.Contains("other.gsc:1"));
        Assert.Contains(calls, f => f.Category == "Unknown" && f.Detail.Contains("useButtonPressed"));
        Assert.Contains(calls, f => f.Category == "Unknown" && f.Detail.Contains("customApi · csc.method"));
        Assert.Contains(calls, f => f.Category == "Native name" && f.Advice.Contains("test global table"));
        Assert.Contains(result.Compatibility, f => f.Category == "Incompatible" && f.Advice.Contains("test build"));
        Assert.DoesNotContain(result.Compatibility, f => f.Category == "Script" || f.Detail.Contains("observed"));
        Assert.Equal(2, WaWScriptDocument.ReadProvider(output, Platform.Xbox360).Length);
    }

    [Fact]
    public void UsesPs3TableAndReportsMissingQualifiedFunction()
    {
        using var dir = new TempDir();
        var input = Patch(dir, "source", Platform.Xbox360,
            ("demo.gsc", @"main() { self useButtonPressed(); maps\test::absent(); }"),
            ("maps/test.gsc", "exists() {}"));
        var result = FastFileConverter.ConvertPatch(input, Path.Combine(dir.Path, "out.ff"), Platform.PS3);
        Assert.True(result.Success, result.Message);
        Assert.Contains(result.CompatibilityReport.Functions, f => f.Category == "Native name" && f.Advice.Contains("BLUS30192"));
        Assert.Contains(result.Compatibility, f => f.Category == "Function" && f.Detail.Contains("absent"));
    }

    [Fact]
    public void MatchesActualControlsAndReportsAmbiguousLayouts()
    {
        using var dir = new TempDir();
        var input = Patch(dir, "src", Platform.PS3, ("demo.gsc", "main() { key = \"CUSTOM_ONE\"; }"));
        var source = Patch(dir, "srccontrols", Platform.PS3, ("buttons.cfg", "bind CUSTOM_ONE \"+attack\""));
        var target = Patch(dir, "controls", Platform.Xbox360,
            ("buttons.cfg", "bind OLD +attack; unbindall; bind ALT +attack; unbind ALT\nbind CUSTOM_TWO +attack // comment"));
        var alternate = Patch(dir, "alternate", Platform.PS3, ("alternative.cfg", "bind CUSTOM_ONE +jump"));
        var output = Path.Combine(dir.Path, "new.ff");
        var result = FastFileConverter.ConvertPatch(input, output, Platform.Xbox360, referenceFiles: [source, target]);
        Assert.True(result.Success, result.Message);
        var row = Assert.Single(result.Compatibility, f => f.Category == "Binding");
        Assert.Contains("CUSTOM_ONE → CUSTOM_TWO", row.Advice);
        Assert.Contains("buttons.cfg:2", row.Advice);
        var conflict = FastFileConverter.ConvertPatch(input, output, Platform.Xbox360, referenceFiles: [source, target, alternate]);
        Assert.True(conflict.Success, conflict.Message);
        Assert.Contains(conflict.Compatibility, f => f.Advice.Contains("disagree") && f.Advice.Contains("+jump"));
    }

    [Fact]
    public void RejectsConflictingProfilesBeforeWriting()
    {
        using var dir = new TempDir();
        var input = Patch(dir, "source", Platform.Xbox360, ("demo.gsc", "main() { customApi(); }"));
        const string json = """
            {"game":"WaW","platform":"PS3","functions":[
              {"kind":"gsc.global","name":"customApi","status":"supported","evidence":"fixture"}]}
            """;
        var first = dir.Write("first.json", Encoding.UTF8.GetBytes(json));
        var second = dir.Write("second.json", Encoding.UTF8.GetBytes(json.Replace("supported", "incompatible")));
        var output = Path.Combine(dir.Path, "new.ff");
        var result = FastFileConverter.ConvertPatch(input, output, Platform.PS3, referenceFiles: [first, second]);
        Assert.False(result.Success);
        Assert.Contains("Conflicting research profiles", result.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void BadReferencesPreserveExistingOutput()
    {
        using var dir = new TempDir();
        var input = Patch(dir, "source", Platform.PS3, ("main.gsc", "main() {}"));
        var wrong = dir.Write("ps3.json", """
            {"game":"WaW","platform":"PS3","functions":[
              {"kind":"gsc.method","name":"example","status":"supported","evidence":"table"}]}
            """u8.ToArray());
        var output = dir.Write("out.ff", [42]);
        foreach (var reference in new[] { wrong, output, input })
        {
            var result = FastFileConverter.ConvertPatch(input, output, Platform.Xbox360, referenceFiles: [reference]);
            Assert.False(result.Success);
            Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(output));
        }
    }

    [Fact]
    public void KeepsClientAndServerDependenciesSeparate()
    {
        using var dir = new TempDir();
        var input = Patch(dir, "src", Platform.PS3, ("demo.csc", "#include shared;\nmain() {}"),
            ("shared.gsc", "run() {}"));
        var output = Path.Combine(dir.Path, "new.ff");
        var result = FastFileConverter.ConvertPatch(input, output, Platform.Xbox360);
        Assert.True(result.Success, result.Message);
        Assert.Contains(result.Compatibility, f => f.Line == 1 && f.Detail.Contains("shared.csc"));
    }
}
