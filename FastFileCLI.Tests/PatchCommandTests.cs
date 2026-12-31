using System.Text;
using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.Models;
using Xunit;

namespace FastFileCLI.Tests;

/// <summary>
/// CLI patch command tests. Builds zones via ZoneBuilder (the lib's canonical
/// writer), runs `ffcli patch` against them, then re-scans with RawFileScanner
/// to confirm the patched payload + size fields round-trip correctly. Covers
/// CoD4/WaW console BE, WaW PC LE, and MW2 PS3 zlib-compressed entries.
/// </summary>
public class PatchCommandTests
{
    [Fact]
    public void CoD4Ps3BuilderPatchMovesLocalizedTextAndPreservesItsAllocation()
    {
        using var dir = new TempDir();
        var zone = new ZoneBuilder(GameVersion.CoD4, "patch_mp", "PS3")
            .AddRawFile(new RawFile("a.cfg", [0, 1, 2]))
            .AddLocalizedEntry(new LocalizedEntry("KEY", "hello")).Build();
        var before = ZoneAssetCatalog.FromZone(zone, GameVersion.CoD4, false, false, false);
        int text = before.Entries[1].Body!.StartOffset;
        var path = dir.Write("patch.zone", zone);
        var edits = new Dictionary<int, byte[]> { [before.Entries[0].Body!.StartOffset] = [1, 2, 3, 4] };
        var values = new Dictionary<int, string> { [text] = "too long" };
        Assert.Throws<InvalidDataException>(() => CoD4Ps3RawFileEditor.Save(zone, path, null, edits, values));
        Assert.Equal(zone, File.ReadAllBytes(path));
        values[text] = "café";
        CoD4Ps3RawFileEditor.Save(zone, path, null, edits, values);
        var saved = File.ReadAllBytes(path);
        Assert.Equal("café \0KEY\0", Encoding.Latin1.GetString(saved, text + 9, 10));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CoD4Ps3ResizesAndReopensBothPatchLayouts(bool modified)
    {
        using var dir = new TempDir();
        var path = WriteZone(dir, GameVersion.CoD4, "PS3", ("maps/a.gsc", "abc"), ("b.cfg", "tail"));
        var zone = File.ReadAllBytes(path);
        if (modified)
        {
            uint end = BinaryPrimitives.ReadUInt32BigEndian(zone) + 0x34;
            BinaryPrimitives.WriteUInt32BigEndian(zone, end - 0x24);
            BinaryPrimitives.WriteUInt32BigEndian(zone.AsSpan(0x18), end);
            zone.AsSpan(0x28, 4).Clear();
        }
        var before = ZoneAssetCatalog.FromZone(zone, GameVersion.CoD4, false, false, false);
        Assert.True(before.HasResizableRawFiles);
        Assert.True(before.Entries[^1].IsZoneFooter);
        Assert.False(before.CanResizeRawFile(before.Entries[^1].Body!.StartOffset));
        int header = before.Entries[0].Body!.StartOffset;
        var ff = Path.ChangeExtension(path, ".ff");
        byte[] bytes = [0, 255, 1, 0, 2];
        Assert.Equal(3, CoD4Ps3RawFileEditor.Save(zone, path, ff,
            new Dictionary<int, byte[]> { [header] = bytes }));
        var reopened = dir.Write("reopened.zone", []);
        FastFileProcessor.Decompress(ff, reopened);
        var saved = File.ReadAllBytes(reopened);
        Assert.Equal(zone.Length + 2, saved.Length);
        var catalog = ZoneAssetCatalog.FromZone(saved, FastFileInfo.FromFile(ff));
        var raw = RawFileScanner.ReadVerified(saved, catalog, GameVersion.CoD4, false, false);
        Assert.Equal(bytes, raw[0].Data);
        Assert.Equal("tail"u8.ToArray(), raw[1].Data);
        Assert.Equal(before.Entries[^1].Body!.EndOffset + 2, catalog.Entries[^1].Body!.EndOffset);
        var original = dir.Write("original", "abc"u8.ToArray());
        Assert.Equal(0, CliRunner.Run("patch", reopened, "maps/a.gsc", original).ExitCode);
        Assert.Equal(zone, File.ReadAllBytes(reopened));
    }

    [Theory]
    [InlineData(0x18)]
    [InlineData(0x3F)]
    [InlineData(-1)]
    public void CoD4Ps3RejectsInvalidAllocationUnknownRecordOrNonzeroTail(int offset)
    {
        using var dir = new TempDir();
        var path = WriteZone(dir, GameVersion.CoD4, "PS3", ("a.gsc", "abc"), ("b.cfg", "tail"));
        var zone = File.ReadAllBytes(path);
        zone[offset < 0 ? zone.Length - 1 : offset] ^= 1;
        File.WriteAllBytes(path, zone);
        var content = dir.Write("replacement", "changed"u8.ToArray());
        Assert.NotEqual(0, CliRunner.Run("patch", path, "a.gsc", content).ExitCode);
        Assert.Equal(zone, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("Xbox360")]
    [InlineData("PC")]
    [InlineData("Wii")]
    public void WaWPatchResizesThroughVerifiedPoolAndHonorsKeepAllocation(string platform)
    {
        using var dir = new TempDir();
        var path = WriteZone(dir, GameVersion.WaW, platform, ("first.gsc", "abc"), ("later.cfg", "tail"));
        var baseline = File.ReadAllBytes(path);
        var content = dir.Write("script.txt", "abcdefg"u8.ToArray());
        Assert.NotEqual(0, CliRunner.Run("patch", path, "first.gsc", content, "--keep-allocation").ExitCode);
        Assert.Equal(baseline, File.ReadAllBytes(path));
        var result = CliRunner.Run("patch", path, "first.gsc", content);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(baseline.Length + 4, File.ReadAllBytes(path).Length);
        File.WriteAllBytes(content, "abc"u8.ToArray());
        Assert.Equal(0, CliRunner.Run("patch", path, "first.gsc", content, "--keep-allocation").ExitCode);
        var data = File.ReadAllBytes(path);
        var catalog = ZoneAssetCatalog.FromZone(data, GameVersion.WaW, platform == "Xbox360", platform == "PC", platform == "Wii");
        var raw = RawFileScanner.ReadVerified(data, catalog, GameVersion.WaW, platform == "PC", false);
        Assert.Equal("abc\0\0\0\0"u8.ToArray(), raw[0].Data);
        Assert.Equal("tail"u8.ToArray(), raw[1].Data);
        Assert.Equal(0, CliRunner.Run("patch", path, "first.gsc", content).ExitCode);
        Assert.Equal(baseline, File.ReadAllBytes(path));
    }

    [Fact]
    public void Validator_RejectsTruncatedChecksumEvenWithCorrectFrameLengthAndDecodedBytes()
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3", ("test.txt", "test"));
        string fastFile = dir.Write("valid.ff", []);
        FastFileSaveService.Save(zone, fastFile, GameVersion.WaW, "PS3");
        byte[] bytes = File.ReadAllBytes(fastFile);
        ushort size = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(12));
        int end = 14 + size;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(12), (ushort)(size - 1));
        string broken = dir.Write("short.ff", [.. bytes[..(end - 1)], .. bytes[end..]]);
        var report = WaWPs3Validator.Validate(broken, expectedZone: zone);
        Assert.Equal(WaWValidationStatus.Failed, report.Status);
        Assert.Contains(report.Issues, i => i.Code == "fastfile-container" && i.Message.Contains("block 1"));
    }

    [Fact]
    public void Validator_ChecksContainerAndXFileIndependentlyOfByteComparison()
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3", ("test.txt", "test"));
        string fastFile = dir.Write("valid.ff", []);
        FastFileSaveService.Save(zone, fastFile, GameVersion.WaW, "PS3");
        var valid = WaWPs3Validator.Validate(fastFile);
        Assert.Equal(WaWValidationStatus.Passed, valid.Status);
        Assert.Equal(1, valid.VerifiedFastFileBlocks);
        Assert.Null(valid.MatchesExpectedZone);

        byte[] bytes = File.ReadAllBytes(fastFile);
        string missingEnd = dir.Write("missing-end.ff", bytes[..^6]);
        var missingEndResult = WaWPs3Validator.Validate(missingEnd, expectedZone: zone);
        Assert.Contains(missingEndResult.Issues, issue => issue.Code == "fastfile-container" &&
            issue.Message.Contains("end marker"));

        bytes[^7] ^= 1;
        string badChecksum = dir.Write("bad-frame.ff", bytes);
        Assert.Contains(WaWPs3Validator.Validate(badChecksum).Issues,
            issue => issue.Code == "fastfile-container" && issue.Message.Contains("block 1"));

        byte[] zoneBytes = File.ReadAllBytes(zone);
        zoneBytes[3] ^= 1;
        string badHeader = dir.Write("bad-header.zone", zoneBytes);
        string recompiled = dir.Write("bad-header.ff", []);
        FastFileSaveService.Save(badHeader, recompiled, GameVersion.WaW, "PS3");
        var equalButInvalid = WaWPs3Validator.Validate(recompiled, expectedZone: badHeader);
        Assert.True(equalButInvalid.MatchesExpectedZone);
        Assert.Equal(WaWValidationStatus.Failed, equalButInvalid.Status);
        Assert.Contains(equalButInvalid.Issues, issue => issue.Code == "zone-size-layout");
    }

    [Fact]
    public void Validator_FindsSourceErrorEvenWhenRecompiledBytesMatch()
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3", ("bad.gsc", "main()\r\n{\r\n  x = ;\r\n}"));
        string ff = dir.Write("bad.ff", []);
        FastFileSaveService.Save(zone, ff, GameVersion.WaW, "PS3");
        var report = WaWPs3Validator.Validate(ff, expectedZone: zone);
        Assert.True(report.MatchesExpectedZone);
        Assert.Empty(report.Structure!.Issues);
        Assert.Equal(WaWValidationStatus.Failed, report.Status);
        var issue = Assert.Single(report.Issues, i => i.Code == "script-syntax");
        Assert.Equal("bad.gsc", issue.ScriptName);
        Assert.Equal(3, issue.Line);
        Assert.Equal(7, issue.Column);
        Assert.Equal("  x = ;", issue.SourceLine);
        Assert.Equal(7, issue.CaretColumn);
        Assert.Contains($"    x = ;{Environment.NewLine}          ^", issue.FormatDiagnostic());
        Assert.Equal((byte)';', File.ReadAllBytes(zone)[issue.ZoneOffset!.Value]);
    }

    [Theory]
    [InlineData("42 = 7;", "Invalid assignment target")]
    [InlineData("self = 7;", "Invalid assignment target")]
    [InlineData("undefined++;", "Invalid assignment target")]
    [InlineData("func() += 1;", "Invalid assignment target")]
    [InlineData("-value = 1;", "Invalid assignment target")]
    [InlineData("::callback = 1;", "Invalid assignment target")]
    [InlineData("self waittill(\"event\", level);", "cannot be used as a local")]
    [InlineData("x = (1, 2);", "third vector component")]
    [InlineData("x = (1, 2, 3, 4);", "exactly three")]
    [InlineData("x = (1, \"oops\", 3);", "numeric components")]
    [InlineData("x = %walk;", "#using_animtree")]
    [InlineData("tree = #animtree;", "#using_animtree")]
    [InlineData("while (false) wait 1;", "always false")]
    [InlineData("for (; 0; ) break;", "always false")]
    [InlineData("switch(value) { case 02: case 2: break; }", "Duplicate case")]
    [InlineData("switch(value) { case \"x\": case \"x\": break; }", "Duplicate case")]
    [InlineData("switch(value) { default: default: break; }", "Duplicate default")]
    [InlineData("switch(value) { case 1.25: break; }", "integer or string")]
    [InlineData("switch(value) { case value: break; }", "integer or string")]
    [InlineData("switch(value) { case 8388608: break; }", "index out of range")]
    [InlineData("switch(value) { case -8298499: break; }", "index out of range")]
    [InlineData("switch(value) { wait 1; }", "case or default")]
    [InlineData("switch(value) { case 1: if (value) { case 2: break; } }", "nested inside")]
    [InlineData("/# /# #/ #/", "cannot be nested")]
    [InlineData("#/", "no matching")]
    [InlineData("/# #using_animtree(\"test\"); #/", "developer section")]
    [InlineData("x = $debug;", "script debugger")]
    public void Validator_RejectsInvalidScriptStatements(string statement, string diagnostic)
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3", ("test.gsc", $"main(value) {{\n{statement}\n}}"));
        var report = WaWPs3Validator.Validate(zone);
        var issue = Assert.Single(report.Issues, i => i.Code == "script-syntax");
        Assert.Contains(diagnostic, issue.Message);
        Assert.Equal(statement, issue.SourceLine);
        Assert.Equal(2, issue.Line);
        Assert.Equal(issue.Column, issue.CaretColumn);
    }

    [Theory]
    [InlineData("if (flag) v = 1;")]
    [InlineData("if (flag) v = 1; else wait 1;")]
    [InlineData("while (flag) { v = 1; }")]
    [InlineData("while (1) { if (flag) break; v = 1; break; }")]
    [InlineData("for (i=0; i<2; i++) v = i;")]
    [InlineData("switch(flag) { case 1: v = 1; break; }")]
    [InlineData("switch(flag) { case 1: v = 1; break; default: break; }")]
    public void Validator_RequiresAssignmentOnEveryContinuingPath(string statements)
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3",
            ("main.csc", $"test(flag) {{\r{statements}\r\treturn v;\r}}"));
        var issue = Assert.Single(WaWPs3Validator.Validate(zone).Issues, i => i.Code == "script-variable");
        Assert.Equal(3, issue.Line);
        Assert.Equal(9, issue.Column);
        Assert.Equal(12, issue.CaretColumn);
        Assert.Equal("    return v;", issue.SourceLine);
        Assert.Contains("return v;", issue.FormatDiagnostic());
        Assert.Equal((byte)'v', File.ReadAllBytes(zone)[issue.ZoneOffset!.Value]);
    }

    [Theory]
    [InlineData("if (flag) v = 1; else v = 2;")]
    [InlineData("if (flag) return; else v = 2;")]
    [InlineData("if (flag) v = 1; else return;")]
    [InlineData("while (1) { if (flag) continue; v = 2; break; }")]
    [InlineData("for (;;) { v = 1; break; }")]
    [InlineData("for (i = 0; i < 5; i += step) { step = 1; } v = i;")]
    [InlineData("switch(flag) { case 8388607: case -8298498: v = 1; break; default: return; }")]
    [InlineData("switch(flag) { case 1: switch(flag) { case 1: break; } v = 1; break; default: v = 2; }")]
    [InlineData("v = %walk; self.anim = v; level.tree = #animtree;")]
    [InlineData("v[0] = (1, 2, 3); v[0]++; game[\"key\"] = v[0];")]
    [InlineData("/# bad(); text = \"#/\"; /* /# */ #/ v = 2;")]
    public void Validator_AllowsValidAssignmentsAndIndependentScopes(string statements)
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3",
            ("main.gsc", $"#using_animtree(\"test\"); test(flag) {{ {statements} return v; }}"));
        Assert.Equal("script-compile-unverified", Assert.Single(WaWPs3Validator.Validate(zone).Issues).Code);
    }

    [Fact]
    public void Validator_ChecksLocalAndSwitchCapacityAtTheBoundary()
    {
        using var dir = new TempDir();
        string locals = string.Concat(Enumerable.Range(0, 64).Select(i => $"x{i} = 1;"));
        string labels = string.Concat(Enumerable.Range(0, 512).Select(i => $"case {i}: "));
        string zone = WriteZone(dir, GameVersion.WaW, "PS3",
            ("valid.gsc", $"test() {{ {locals} switch(x0) {{ {labels} break; }} }}"),
            ("locals.gsc", $"test() {{ {locals} extra = 1; }}"),
            ("labels.gsc", $"test() {{ switch(1) {{ {labels} default: break; }} }}"));
        var report = WaWPs3Validator.Validate(zone);
        Assert.Equal(1, report.ParsedScripts);
        var issue = Assert.Single(report.Issues, i => i.ScriptName == "locals.gsc");
        Assert.Contains("limit of 64", issue.Message);
        Assert.Contains("extra", issue.SourceLine);
        Assert.True(issue.SourceLine!.Length < 170);
        Assert.Equal('e', issue.SourceLine[issue.CaretColumn!.Value - 1]);
        Assert.Contains(report.Issues, i => i.ScriptName == "labels.gsc" && i.Message.Contains("512"));
    }

    [Fact]
    public void Validator_ShowsTheOffendingProviderSourceAndOriginalOffsetInJson()
    {
        using var dir = new TempDir();
        using var providers = new TempDir();
        string input = WriteZone(dir, GameVersion.WaW, "PS3", ("main.gsc", "main() { helper::run(); }"));
        string other = WriteZone(providers, GameVersion.WaW, "PS3",
            ("helper.gsc", "run() {\r\n\twrongName();\r\n}"));
        var report = WaWPs3Validator.Validate(input, [other]);
        var issue = Assert.Single(report.Issues, i => i.Code == "script-function");
        Assert.Equal(other, issue.SourceFile);
        Assert.Equal("helper.gsc", issue.ScriptName);
        Assert.Equal(2, issue.Line);
        Assert.Equal(2, issue.Column);
        Assert.Equal(5, issue.CaretColumn);
        Assert.Equal((byte)'w', File.ReadAllBytes(other)[issue.ZoneOffset!.Value]);
        Assert.Contains("\"sourceLine\": \"    wrongName();\"", report.ToJson());
        Assert.Contains("\"caretColumn\": 5", report.ToJson());
    }

    [Theory]
    [InlineData("main() { wait 1 }", "Expected ';'")]
    [InlineData("main() {", "Expected '}'")]
    [InlineData("main() { x = \"oops; }", "Unterminated string")]
    [InlineData("main() {} MAIN() {}", "Duplicate function")]
    [InlineData("while() {}", "Illegal function name")]
    [InlineData("main(return) {}", "cannot be used as a local")]
    [InlineData("#include maps\\test;\n#include MAPS/test;", "Duplicate #include")]
    [InlineData("main() { /* unfinished", "Missing '*/'")]
    [InlineData("main() {}\0more() {}", "Early NUL")]
    [InlineData("main() { continue; }", "outside a loop")]
    [InlineData("main() { break; }", "outside a loop or switch")]
    public void Validator_ReportsScriptDiagnostics(string source, string diagnostic)
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3", ("bad.csc", source));
        var report = WaWPs3Validator.Validate(zone);
        Assert.Equal(WaWValidationStatus.Failed, report.Status);
        Assert.Contains(report.Issues, issue => issue.ScriptName == "bad.csc" && issue.Message.Contains(diagnostic));
    }

    [Fact]
    public void Validator_LoadsOnlyReferencedProviderScriptsAndHandlesCycles()
    {
        using var dir = new TempDir();
        using var providers = new TempDir();
        const string source = """
            #include Maps\helper;
            main() {
                // skipped::func();
                self thread maps/helper::go("not::code", (1,2,3));
                for(i=0; i<2; i++) self [[level.callbacks[i]]]();
            }
            """;
        string zone = WriteZone(dir, GameVersion.WaW, "PS3", ("main.gsc", source));
        var partial = WaWPs3Validator.Validate(zone);
        Assert.Equal(WaWValidationStatus.Incomplete, partial.Status);
        Assert.Single(partial.Issues, issue => issue.Code == "script-dependency");
        Assert.Equal(WaWValidationStatus.Failed, WaWPs3Validator.Validate(zone, completeLoadSet: true).Status);
        string companion = WriteZone(providers, GameVersion.WaW, "PS3",
            ("maps/helper.gsc", "go(a,b) { other::test(); }"), ("other.gsc", "#include main; test() {}"),
            ("ignored.gsc", "broken("));
        var report = WaWPs3Validator.Validate(zone, [companion], completeLoadSet: true);
        Assert.Equal(WaWValidationStatus.Incomplete, report.Status);
        Assert.Equal("script-compile-unverified", Assert.Single(report.Issues).Code);
        Assert.Equal(1, report.ParsedScripts);
        Assert.Equal(2, report.ProviderScripts);
        Assert.False(report.ScriptsChecked);
    }

    [Fact]
    public void Validator_FollowsScriptIncludesAcrossAutomaticallyDiscoveredFastFiles()
    {
        using var dir = new TempDir();
        string input = dir.Write("patch_mp.ff", []);
        FastFileSaveService.Save(WriteZone(dir, GameVersion.WaW, "PS3",
            ("main.gsc", @"#include maps\helper; main() { go(); }")), input, GameVersion.WaW, "PS3");
        FastFileSaveService.Save(WriteZone(dir, GameVersion.WaW, "PS3",
            ("maps/helper.gsc", "go() { next::run(); }")), dir.Write("common_mp.ff", []), GameVersion.WaW, "PS3");
        FastFileSaveService.Save(WriteZone(dir, GameVersion.WaW, "PS3",
            ("next.gsc", "run() {}"), ("unused.gsc", "broken(")), dir.Write("code_post_gfx_mp.ff", []), GameVersion.WaW, "PS3");
        var result = WaWPs3Validator.Validate(input, gameFolder: dir.Path);
        Assert.Equal(2, result.ProviderScripts);
        Assert.Equal(2, result.ScriptLinks!.ScriptTargets);
        Assert.Equal(0, result.ScriptLinks.Unresolved);
        Assert.Equal("script-compile-unverified", Assert.Single(result.Issues).Code);
    }

    [Fact]
    public void Validator_LeavesAmbiguousAndUnsupportedSourceIncomplete()
    {
        using var dir = new TempDir();
        using var providers = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3", ("main.gsc", "main() { helper::go(); }"),
            ("helper.gsc", "go() {}"), ("unsupported.gsc", "#custom directive;"));
        string companion = WriteZone(providers, GameVersion.WaW, "PS3", ("helper.gsc", "other() {}"));
        var report = WaWPs3Validator.Validate(zone, [companion], completeLoadSet: true);
        Assert.Equal(WaWValidationStatus.Incomplete, report.Status);
        Assert.Contains(report.Issues, issue => issue.Code == "script-ambiguous");
        Assert.Contains(report.Issues, issue => issue.Code == "script-unsupported");
    }

    [Fact]
    public void Validator_ReportsMissingQualifiedFunctionAndBrokenProviderSource()
    {
        using var dir = new TempDir();
        using var providers = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3", ("main.gsc", "main() { helper::go(); }"));
        string companion = WriteZone(providers, GameVersion.WaW, "PS3", ("helper.gsc", "other() {}"));
        var missing = WaWPs3Validator.Validate(zone, [companion]);
        Assert.Contains(missing.Issues, issue => issue.Code == "script-function" && issue.ScriptName == "main.gsc");
        companion = WriteZone(providers, GameVersion.WaW, "PS3", ("helper.gsc", "go() { wait ; }"));
        var broken = WaWPs3Validator.Validate(zone, [companion]);
        Assert.Contains(broken.Issues, issue => issue.Code == "script-syntax" && issue.SourceFile == companion);
    }

    [Fact]
    public void Validator_LinksCallsHandlesAndNativeNamesAcrossInputAndProviders()
    {
        using var dir = new TempDir();
        using var providers = new TempDir();
        const string source = """
            #include maps\helper;
            main(player) {
                player waittill("ready", item);
                items[0] = ITEM;
                if (isDefined(items[0])) player giveWeapon(items[0]);
                self thread GO(item);
                callback = ::later;
                [[callback]]();
                level.callback = MAPS/helper::go;
            }
            later() { game["ready"] = true; }
            """;
        string zone = WriteZone(dir, GameVersion.WaW, "PS3",
            ("main.gsc", source), ("main.csc", "main() { println(\"ok\"); }"));
        string companion = WriteZone(providers, GameVersion.WaW, "PS3",
            ("maps/helper.gsc", "go(item, optional) { self notify(\"got\", item); }"));
        var report = WaWPs3Validator.Validate(zone, [companion]);
        Assert.Equal("script-compile-unverified", Assert.Single(report.Issues).Code);
        Assert.Equal(new WaWScriptLinkSummary(3, 5, 0, 1), report.ScriptLinks);
        Assert.Contains("\"indirectCalls\": 1", report.ToJson());
    }

    [Fact]
    public void Validator_DistinguishesIncompleteIncludesFromUnknownFunctions()
    {
        using var dir = new TempDir();
        using var providers = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3",
            ("main.gsc", "#include helper;\nmain() { missing(); self thread missing(); cb = ::bad; }"));
        var partial = WaWPs3Validator.Validate(zone);
        Assert.Equal(WaWValidationStatus.Incomplete, partial.Status);
        Assert.Equal(3, partial.ScriptLinks!.Unresolved);
        Assert.Equal(2, partial.Issues.Count(i => i.Code == "script-function-unverified"));
        string companion = WriteZone(providers, GameVersion.WaW, "PS3", ("helper.gsc", "other() {}"));
        var report = WaWPs3Validator.Validate(zone, [companion]);
        Assert.Equal(WaWValidationStatus.Failed, report.Status);
        Assert.Equal(2, report.Issues.Count(i => i.Code == "script-function"));
        Assert.Contains(report.Issues, i => i.Line == 2 && i.Column == 10 && i.Message.Contains("missing"));
        Assert.Contains(report.Issues, i => i.Message.Contains("'bad'"));
    }

    [Fact]
    public void Validator_ReportsAmbiguousIncludesWithoutChoosingAnArbitraryDeclaration()
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3",
            ("main.gsc", "#include a; #include b; main() { go(); a::go(); }"),
            ("a.gsc", "go() {}"), ("b.gsc", "go(arg) {}"));
        var report = WaWPs3Validator.Validate(zone);
        Assert.Equal(WaWValidationStatus.Incomplete, report.Status);
        Assert.Equal(new WaWScriptLinkSummary(1, 0, 1, 0), report.ScriptLinks);
        Assert.Contains(report.Issues, i => i.Message.Contains("Both 'a.gsc' and 'b.gsc'"));
    }

    [Theory]
    [InlineData("v = v + 1;", 7)]
    [InlineData("v++;", 3)]
    [InlineData("v += 1;", 3)]
    [InlineData("if (self.ok) v = 1; else v++;", 28)]
    [InlineData("self.x = v.value;", 12)]
    [InlineData("self waittillmatch(\"event\", v);", 31)]
    public void Validator_ReportsReadBeforeAssignmentInCorrectFunction(string operation, int column)
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3",
            ("main.gsc", $"first(v) {{}}\r\nsecond() {{\r\n  {operation}\r\n}}"));
        var report = WaWPs3Validator.Validate(zone);
        Assert.Equal(WaWValidationStatus.Failed, report.Status);
        var issue = Assert.Single(report.Issues, i => i.Code == "script-variable");
        Assert.Contains("'second'", issue.Message);
        Assert.Equal(3, issue.Line);
        Assert.Equal(column, issue.Column);
        Assert.Equal((byte)'v', File.ReadAllBytes(zone)[issue.ZoneOffset!.Value]);
    }

    [Fact]
    public void Validator_AllowsOmittedParametersAndWarnsOnExtraArguments()
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3",
            ("main.gsc", "main() { go(); go(1); go(1, 2); } go(value) {}"));
        var report = WaWPs3Validator.Validate(zone);
        Assert.Equal(WaWValidationStatus.Incomplete, report.Status);
        var issue = Assert.Single(report.Issues, i => i.Code == "script-arguments");
        Assert.Equal(WaWValidationSeverity.Warning, issue.Severity);
        Assert.Contains("received 2 arguments", issue.Message);
    }

    [Theory]
    [InlineData("self endon(\"one\", \"two\");")]
    [InlineData("level notify();")]
    [InlineData("self waittill();")]
    public void Validator_RejectsInvalidEventArguments(string operation)
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3", ("main.gsc", $"main() {{ {operation} }}"));
        var report = WaWPs3Validator.Validate(zone);
        Assert.Equal(WaWValidationStatus.Failed, report.Status);
        Assert.Contains(report.Issues, i => i.Code == "script-arguments");
    }

    [Fact]
    public void Validator_ReportsRawFileReadFailureAtTheRecord()
    {
        using var dir = new TempDir();
        string zone = WriteZone(dir, GameVersion.WaW, "PS3", ("test.gsc", "main() {}"));
        byte[] data = File.ReadAllBytes(zone);
        var file = RawFileScanner.ReadWaWPs3RawFiles(data)[0];
        data[file.DataOffset + file.DataSize] = 1;
        var result = WaWPs3Validator.Validate(dir.Write("broken.zone", data));
        Assert.Equal(WaWValidationStatus.Failed, result.Status);
        Assert.Contains(result.Issues, i => i.Code == "rawfile-read" && i.ZoneOffset == file.HeaderOffset &&
            i.Message.Contains("terminator"));
    }

    [Fact]
    public void VerifiedWaWPs3Save_ReopensBatchResizeAndPreservesOutputsOnFailure()
    {
        using var dir = new TempDir();
        string zonePath = WriteZone(dir, GameVersion.WaW, "PS3", ("first.gsc", "a"), ("second.gsc", "second"));
        byte[] original = File.ReadAllBytes(zonePath);
        var files = RawFileScanner.ReadWaWPs3RawFiles(original);
        byte[] resized = WaWPs3RawFileEditor.Replace(original, new Dictionary<int, byte[]>
        {
            [files[0].HeaderOffset] = "longer script"u8.ToArray(),
            [files[1].HeaderOffset] = "b"u8.ToArray()
        });
        string fastFilePath = dir.Write("saved.ff", []);

        Assert.Equal(3, WaWPs3VerifiedSave.Save(resized, zonePath, fastFilePath));
        byte[] savedFastFile = File.ReadAllBytes(fastFilePath);
        string reopened = dir.Write("reopened.zone", []);
        Assert.True(FastFileProcessor.TryDecompress(fastFilePath, reopened, out _, out var error), error);
        Assert.Equal(resized, File.ReadAllBytes(reopened));
        var savedFiles = RawFileScanner.ReadWaWPs3RawFiles(File.ReadAllBytes(reopened));
        Assert.Equal("longer script"u8.ToArray(), savedFiles[0].Data);
        Assert.Equal("b"u8.ToArray(), savedFiles[1].Data);

        byte[] invalid = (byte[])resized.Clone();
        invalid[0x2F]++;
        Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(invalid, zonePath, fastFilePath));
        Assert.Equal(resized, File.ReadAllBytes(zonePath));
        Assert.Equal(savedFastFile, File.ReadAllBytes(fastFilePath));
    }

    [Fact]
    public void Patch_WaWPs3_SameSize_OverwritesPayload()
    {
        using var dir = new TempDir();
        var zonePath = WriteZone(dir, GameVersion.WaW, "PS3", ("a.gsc", "AAA"), ("target.gsc", "ORIG"));
        var contentPath = dir.Write("new.txt", Encoding.ASCII.GetBytes("NEW!"));

        var r = CliRunner.Run("patch", zonePath, "target.gsc", contentPath);

        Assert.Equal(0, r.ExitCode);
        var found = RawFileScanner.FindRawFiles(File.ReadAllBytes(zonePath), GameVersion.WaW, isPC: false);
        var target = found.Single(f => f.Name == "target.gsc");
        Assert.Equal("NEW!", Encoding.ASCII.GetString(target.Data));
        // The neighbor must still be parseable — proves the tail shift didn't corrupt it.
        Assert.Equal("AAA", Encoding.ASCII.GetString(found.Single(f => f.Name == "a.gsc").Data));
    }

    [Fact]
    public void Patch_WaWPs3_GrowsZone_AndShiftsTail()
    {
        using var dir = new TempDir();
        var zonePath = WriteZone(dir, GameVersion.WaW, "PS3", ("small.gsc", "hi"), ("after.gsc", "TAIL"));
        long oldZoneSize = new FileInfo(zonePath).Length;

        var grown = new string('X', 200);
        var contentPath = dir.Write("grown.txt", Encoding.ASCII.GetBytes(grown));

        var r = CliRunner.Run("patch", zonePath, "small.gsc", contentPath);

        Assert.Equal(0, r.ExitCode);
        var found = RawFileScanner.FindRawFiles(File.ReadAllBytes(zonePath), GameVersion.WaW, isPC: false);

        var target = found.Single(f => f.Name == "small.gsc");
        Assert.Equal(grown, Encoding.ASCII.GetString(target.Data));
        // Following entry was shifted by +198 bytes; scanner must still find it correctly.
        Assert.Equal("TAIL", Encoding.ASCII.GetString(found.Single(f => f.Name == "after.gsc").Data));
        Assert.True(new FileInfo(zonePath).Length > oldZoneSize, "zone should have grown");
    }

    [Fact]
    public void Patch_WaWPs3_ShiftsLocalizedEntryAndCanKeepTheAllocation()
    {
        using var dir = new TempDir();
        byte[] zone = new ZoneBuilder(GameVersion.WaW, "patch_test", "PS3")
            .AddRawFile(new RawFile("target.gsc", "original"u8.ToArray()))
            .AddLocalizedEntry(new LocalizedEntry("KEY_TEST", "text"))
            .Build();
        string zonePath = dir.Write("test.zone", zone);
        string contentPath = dir.Write("short.txt", "new"u8.ToArray());

        var moved = CliRunner.Run("patch", zonePath, "target.gsc", contentPath);
        Assert.True(moved.ExitCode == 0, moved.Stderr);
        byte[] shorter = File.ReadAllBytes(zonePath);
        Assert.Equal(zone.Length - 5, shorter.Length);
        var before = WaWPs3Validator.VerifyStructure(zone).Catalog.Entries.Single(x => x.TypeName == "localize").Body!;
        var after = WaWPs3Validator.VerifyStructure(shorter).Catalog.Entries.Single(x => x.TypeName == "localize").Body!;
        Assert.Equal(before.PoolOffset, after.PoolOffset);
        Assert.Equal(before.StartOffset - 5, after.StartOffset);
        Assert.Equal(zone[before.StartOffset..before.EndOffset], shorter[after.StartOffset..after.EndOffset]);

        File.WriteAllBytes(zonePath, zone);
        var patched = CliRunner.Run("patch", zonePath, "target.gsc", contentPath, "--keep-allocation");
        Assert.Equal(0, patched.ExitCode);
        var target = RawFileScanner.ReadWaWPs3RawFiles(File.ReadAllBytes(zonePath)).Single(file => file.Name == "target.gsc");
        Assert.Equal("new\0\0\0\0\0"u8.ToArray(), target.Data);
    }

    [Fact]
    public void Patch_WaWPs3_RepairsTheOldRawOnlyBlockAllocation()
    {
        byte[] zone = new ZoneBuilder(GameVersion.WaW, "patch_test", "PS3")
            .AddRawFile(new RawFile("plain_name", "original"u8.ToArray()))
            .Build();
        var rawFiles = RawFileScanner.ReadWaWPs3RawFiles(zone);
        Assert.Equal(new[] { "plain_name", "patch_test" }, rawFiles.Select(file => file.Name));
        FastFileConstants.WriteUInt32BigEndian(zone, 0, (uint)(rawFiles[1].DataOffset + 1 - 0x34));
        FastFileConstants.WriteUInt32BigEndian(zone, 0x18, (uint)(rawFiles[1].HeaderOffset - rawFiles[0].HeaderOffset));

        byte[] updated = WaWPs3RawFileEditor.Replace(zone, rawFiles[0].HeaderOffset, "repacked"u8.ToArray());
        var references = WaWStringReferences.Create(updated, false, [], collectAssetRanges: true);
        Assert.Equal(2, references.VerifiedAssetCount);
        Assert.Equal(FastFileConstants.ReadBigEndianInt32(updated, 0x18), references.VerifiedEndBlockOffset);
        Assert.Equal("repacked"u8.ToArray(), RawFileScanner.ReadWaWPs3RawFiles(updated)[0].Data);

        byte[] grown = WaWPs3RawFileEditor.Replace(zone, rawFiles[0].HeaderOffset, "repacked and resized"u8.ToArray());
        var repaired = WaWPs3Validator.VerifyStructure(grown);
        Assert.Equal(2, repaired.VerifiedAssets);
        Assert.Equal((uint)repaired.VerifiedBlock4, repaired.DeclaredBlock4);
        Assert.False(repaired.UsesLegacyAllocation);
    }

    [Fact]
    public void WaWPs3RawFileTransfer_MovesOnlyPaddingWithoutRelocatingLaterAssets()
    {
        byte[] zone = new ZoneBuilder(GameVersion.WaW, "patch_test", "PS3")
            .AddRawFile(new RawFile("first.gsc", "first\0\0"u8.ToArray()))
            .AddRawFile(new RawFile("second.gsc", "second"u8.ToArray()))
            .AddLocalizedEntry(new LocalizedEntry("KEY_TEST", "text"))
            .Build();
        var raw = RawFileScanner.ReadWaWPs3RawFiles(zone);
        Assert.Throws<InvalidDataException>(() => WaWPs3RawFileEditor.Transfer(zone, raw[0].HeaderOffset, raw[1].HeaderOffset, 3));

        byte[] updated = WaWPs3RawFileEditor.Transfer(zone, raw[0].HeaderOffset, raw[1].HeaderOffset, 2);
        var result = RawFileScanner.ReadWaWPs3RawFiles(updated);
        Assert.Equal("first"u8.ToArray(), result[0].Data);
        Assert.Equal("second\0\0"u8.ToArray(), result[1].Data);
        Assert.Equal(zone.Length, updated.Length);
        var references = WaWStringReferences.Create(updated, false, [], collectAssetRanges: true);
        Assert.Equal("KEY_TEST", references.AssetRanges[2].Name);
        Assert.Equal(FastFileConstants.ReadBigEndianInt32(updated, 0x18), references.VerifiedEndBlockOffset);
    }

    [Fact]
    public void Patch_WaWPc_WritesSizeFieldLittleEndian()
    {
        // Regression for the bug that motivated this rewrite: the legacy patch
        // command read/wrote BE, corrupting WaW PC zones whose size fields are LE.
        using var dir = new TempDir();
        var zonePath = WriteZone(dir, GameVersion.WaW, "PC", ("target.gsc", "PCPCPC"));
        var contentPath = dir.Write("new.txt", Encoding.ASCII.GetBytes("LE!"));

        var r = CliRunner.Run("patch", zonePath, "target.gsc", contentPath);

        Assert.Equal(0, r.ExitCode);
        var found = RawFileScanner.FindRawFiles(File.ReadAllBytes(zonePath), GameVersion.WaW, isPC: true);
        Assert.Equal("LE!", Encoding.ASCII.GetString(found.Single().Data));
    }

    [Fact]
    public void Patch_Mw2Ps3_ReCompressesZlibPayload()
    {
        // MW2 stores rawfile payloads zlib-compressed. Patching must compress the new
        // content and update BOTH compressedLen and uncompressedLen at the right offsets.
        using var dir = new TempDir();
        var zonePath = WriteZone(dir, GameVersion.MW2, "PS3",
            ("first.gsc", new string('A', 500)),
            ("target.gsc", "original payload"));

        string newText = string.Concat(Enumerable.Repeat("repeated text - compresses well\n", 50));
        var contentPath = dir.Write("new.txt", Encoding.ASCII.GetBytes(newText));

        var r = CliRunner.Run("patch", zonePath, "target.gsc", contentPath);

        Assert.Equal(0, r.ExitCode);
        var found = RawFileScanner.FindRawFiles(File.ReadAllBytes(zonePath), GameVersion.MW2, isPC: false);

        var target = found.Single(f => f.Name == "target.gsc");
        Assert.True(target.WasCompressed);
        Assert.Equal(newText, Encoding.ASCII.GetString(target.Data));
        Assert.Equal(newText.Length, target.DataSize);
        Assert.True(target.CompressedSize > 0 && target.CompressedSize < newText.Length,
            $"expected compressed size < uncompressed ({target.CompressedSize} vs {newText.Length})");
    }

    [Fact]
    public void Patch_MissingTarget_PrintsErrorAndExitsNonzero()
    {
        using var dir = new TempDir();
        var zonePath = WriteZone(dir, GameVersion.WaW, "PS3", ("real.gsc", "x"));
        var contentPath = dir.Write("new.txt", Encoding.ASCII.GetBytes("ignored"));

        var r = CliRunner.Run("patch", zonePath, "nonexistent.gsc", contentPath);

        Assert.Equal(1, r.ExitCode);
        Assert.Contains("not found", r.Stderr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("real.gsc", r.Stderr);  // suggested available files
    }

    /// <summary>
    /// Builds a synthetic zone via <see cref="ZoneBuilder"/> and writes it to a temp
    /// file, returning the path. Each entry is given its own ASCII payload so the
    /// tests can identify them after re-scanning.
    /// </summary>
    private static string WriteZone(TempDir dir, GameVersion gv, string platform, params (string name, string payload)[] entries)
    {
        var builder = new ZoneBuilder(gv, "patch_test", platform);
        foreach (var (name, payload) in entries)
            builder.AddRawFile(new RawFile(name, Encoding.ASCII.GetBytes(payload)));
        return dir.Write("test.zone", builder.Build());
    }
}
