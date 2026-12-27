using FastFileLib;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWScriptWorkspaceTests
{
    [Fact]
    public void CheckRecoversAtTheNextFunctionAndUsesCharacterOffsets()
    {
        const string text = "broken(x) { wait ; }\r\nvalid() { println(\"// } é\"); }\r\nlater() { wait missing; }\0\0";
        var doc = new WaWScriptDocument("test.gsc", text);
        var workspace = new WaWScriptWorkspace([doc]);
        Assert.Equal(["broken(x)", "valid()", "later()"], doc.Functions.Select(f => f.Signature));
        var issues = workspace.Check(doc);
        Assert.Equal(["script-syntax", "script-variable"], issues.Select(i => i.Code));
        Assert.Equal(text.IndexOf(';'), issues[0].ZoneOffset);
        Assert.Equal(3, issues[1].Line);
        Assert.Equal(text.IndexOf("missing", StringComparison.Ordinal), issues[1].ZoneOffset);
        Assert.Equal("later() { wait missing; }", doc.LineText(issues[1].ZoneOffset!.Value));
    }

    [Fact]
    public void IncludesQualifiedCallsAndHandlesResolveWithoutMatchingOtherNamesakes()
    {
        const string text = """
            #include maps\helper;
            main(player) { self thread GO(player); cb = ::go; maps/HELPER::go(player); }
            """;
        var main = new WaWScriptDocument("main.gsc", text);
        var helper = new WaWScriptDocument(@"maps\helper.gsc", "#include main; go(item) { wait item; }", "common.ff");
        var other = new WaWScriptDocument("other.gsc", "go() {} test() { go(); }");
        var client = new WaWScriptDocument("maps/helper.csc", "go() { go(); }");
        var workspace = new WaWScriptWorkspace([main, helper, other, client]);
        Assert.Empty(workspace.Check(main));
        var target = workspace.Definition(main, text.IndexOf("GO", StringComparison.Ordinal) + 1)!;
        Assert.Same(helper, target.Document);
        Assert.Equal("go", helper.Text.Substring(target.Offset, target.Length));
        Assert.Equal(3, workspace.References(target).Count());
        Assert.All(workspace.References(target), r => Assert.Same(main, r.Document));
        var include = workspace.Definition(main, text.IndexOf("maps", StringComparison.Ordinal))!;
        Assert.Same(helper, include.Document);
        Assert.Single(workspace.References(include));
        Assert.Same(other, workspace.Definition(other, other.Text.LastIndexOf("go", StringComparison.Ordinal))!.Document);
    }

    [Fact]
    public void MissingAndConflictingProvidersAreUnverified()
    {
        var doc = new WaWScriptDocument("main.gsc", "main() { lib::run(); }");
        var a = new WaWScriptDocument("LIB.gsc", "run(){}", "a.ff");
        var b = new WaWScriptDocument("lib.gsc", "run(x){}", "b.ff");
        var workspace = new WaWScriptWorkspace([doc, a, b]);
        Assert.Null(workspace.Definition(doc, doc.Text.IndexOf("run", StringComparison.Ordinal)));
        var issue = Assert.Single(workspace.Check(doc));
        Assert.Equal("script-ambiguous", issue.Code);
        Assert.Equal(WaWValidationSeverity.Incomplete, issue.Severity);
        Assert.Equal("script-dependency", Assert.Single(new WaWScriptWorkspace([doc]).Check(doc)).Code);
        Assert.Empty(new WaWScriptWorkspace([doc, b]).Check(doc));
    }

    [Fact]
    public void DuplicateImportsStayAmbiguousAndArgumentChecksRespectNativeMethods()
    {
        var main = new WaWScriptDocument("main.gsc",
            "#include a; #include b; main(){ go(); a::go(1); self endon(); }");
        var workspace = new WaWScriptWorkspace([main, new("a.gsc", "go(){}"), new("b.gsc", "go(){}")]);
        Assert.Null(workspace.Definition(main, main.Text.IndexOf("go", StringComparison.Ordinal)));
        Assert.DoesNotContain(workspace.Complete(main, main.Text.IndexOf("go", StringComparison.Ordinal) + 1),
            choice => choice.Text == "go");
        var issues = workspace.Check(main);
        Assert.Equal(["script-function-unverified", "script-arguments", "script-arguments"], issues.Select(i => i.Code));
        Assert.Equal(WaWValidationSeverity.Warning, issues[1].Severity);
        Assert.Equal(WaWValidationSeverity.Error, issues[2].Severity);
    }

    [Fact]
    public void CompletionUsesScopePrefixesAndQualifiedSourcesDuringTyping()
    {
        var helper = new WaWScriptDocument("maps/helper.gsc", "restore(value) {}");
        IReadOnlyList<WaWScriptSuggestion> At(string text)
        {
            var doc = new WaWScriptDocument("main.gsc", text);
            return new WaWScriptWorkspace([doc, helper]).Complete(doc, text.Length);
        }

        Assert.Contains(At("main(){ self giveWe"), s => s.Text == "giveweapon");
        Assert.Contains(At("main(){ isDef"), s => s.Text == "isdefined");
        Assert.Contains(At("main(){ self waitti"), s => s.Text == "waittill");
        Assert.Contains(At("main(){ testVar = 1; te"), s => s.Text == "testVar");
        Assert.DoesNotContain(At("old(){ testVar = 1; } main(){ te"), s => s.Text == "testVar");
        Assert.Contains(At("main(input){ inp"), s => s.Text == "input");
        Assert.Contains(At(@"#include maps\helper; main(){ res"), s => s.Text == "restore");
        Assert.Equal(@"maps\helper", Assert.Single(At(@"#include maps\he")).Text);
        var qualified = Assert.Single(At(@"main(){ MAPS\helper::re"));
        Assert.Equal("restore", qualified.Text);
        Assert.Contains("restore(value)", qualified.Detail);
        Assert.Equal(@"main(){ MAPS\helper::".Length, qualified.Start);
        Assert.Empty(At("main(){ // isDef"));
        Assert.Empty(At("main(){ /* isDef"));
        Assert.Empty(At("main(){ /# isDef"));
        Assert.Empty(At("main(){ println(\"isDef"));
        Assert.Empty(At("main(){ self.isDef"));
    }

    [Fact]
    public void NativeCompletionUsesTheScriptExtensionAndUnverifiedNamesAreGrouped()
    {
        var server = new WaWScriptDocument("server.gsc", "main(){ addtest");
        var client = new WaWScriptDocument("client.csc", "main(){ addtest");
        var pending = new WaWScriptDocument("pending.gsc", "#include other; main(){ test(); TEST(); }");
        var workspace = new WaWScriptWorkspace([server, client, pending]);
        Assert.Contains(workspace.Complete(server, server.Text.Length), s => s.Text == "addtestclient");
        Assert.DoesNotContain(workspace.Complete(client, client.Text.Length), s => s.Text == "addtestclient");
        var issues = workspace.Check(pending);
        Assert.Equal(["script-dependency", "script-function-unverified"], issues.Select(i => i.Code));
        Assert.All(issues, issue => Assert.Equal(WaWValidationSeverity.Incomplete, issue.Severity));
    }

    [Fact]
    public void VerifiedZoneProvidesReadOnlyScriptSources()
    {
        using var dir = new TempDir();
        var builder = new ZoneBuilder(GameVersion.WaW, "patch_test", "PS3");
        builder.AddRawFile(new RawFile("lib.gsc", "run(){}"u8.ToArray()));
        builder.AddRawFile(new RawFile("settings.cfg", "not a script"u8.ToArray()));
        var path = dir.Write("lib.zone", builder.Build());
        var doc = Assert.Single(WaWScriptDocument.ReadProvider(path));
        Assert.Equal(path, doc.Provider);
        Assert.Equal("run", Assert.Single(doc.Functions).Name);
    }
}
