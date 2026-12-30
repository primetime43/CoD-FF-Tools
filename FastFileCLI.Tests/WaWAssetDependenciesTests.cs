using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWAssetDependenciesTests
{
    [Fact]
    public void ConversionIdentifiesAReferencedEffectLeftOutOfAPortablePatch()
    {
        using var dir = new TempDir();
        var script = "main() { level.spark = loadfx(\"fx/spark\"); }"u8.ToArray();
        byte[] raw = Named(12, "maps/demo.gsc");
        Write(raw, 4, (uint)script.Length);
        Write(raw, 8, uint.MaxValue);
        var zone = Build((CoD5AssetTypePS3.rawfile, [.. raw, .. script, 0]),
            (CoD5AssetTypePS3.fx, Named(0x24, "fx/spark")));
        string input = Path.Combine(dir.Path, "mod.ff");
        FastFileSaveService.Save(dir.Write("patch_mp.zone", zone), input, GameVersion.WaW, "PS3");
        var result = FastFileConverter.ConvertPatch(input, Path.Combine(dir.Path, "out.ff"), Platform.Xbox360,
            confirmOmissions: _ => false);
        Assert.True(result.Cancelled, result.Message);
        Assert.Contains(result.Compatibility, f => f.Category == "Asset" && f.Detail.Contains("fx/spark") &&
            f.File == "maps/demo.gsc" && f.Line == 1);
        foreach (string name in new[] { ",fx/spark", "fx/spark" })
        {
            var companion = Path.Combine(dir.Path, "companion.ff");
            var provider = Build((CoD5AssetTypePS3.fx, Named(0x24, name)));
            FastFileSaveService.Save(dir.Write("companion.zone", provider), companion, GameVersion.WaW, "PS3");
            var review = FastFileConverter.ConvertPatch(input, Path.Combine(dir.Path, "out.ff"), Platform.PS3,
                confirmOmissions: _ => false, referenceFiles: [companion]);
            Assert.True(review.Cancelled, review.Message);
            Assert.Equal(name.StartsWith(','), review.Compatibility.Any(f => f.Category == "Asset"));
        }
    }

    [Fact]
    public void MatchesNamesByAssetTypeAndReadsNestedTechSets()
    {
        var active = Read(
            (CoD5AssetTypePS3.techset, Named(0xD4, ",shared")),
            (CoD5AssetTypePS3.techset, Named(0xD4, ",local")),
            (CoD5AssetTypePS3.techset, Named(0xD4, "LOCAL")),
            (CoD5AssetTypePS3.fx, Named(0x24, "shared")));
        var reference = Assert.Single(active.ExternalReferences);
        Assert.Equal(new WaWAssetKey(CoD5AssetTypePS3.techset, "shared"), reference.Target);
        Assert.Equal(0, reference.SourceAssetIndex);

        byte[] material = Named(0xD0, "provider");
        Write(material, 0xBC, uint.MaxValue);
        var provider = Read((CoD5AssetTypePS3.material, [.. material, .. Named(0xD4, "SHARED")]));
        Assert.True(provider.Defines(reference.Target));
        Assert.Empty(provider.ExternalReferences);

        var aliasOnly = Read((CoD5AssetTypePS3.techset, Named(0xD4, ",shared")));
        Assert.False(aliasOnly.Defines(reference.Target));
    }

    [Fact]
    public void Validator_DistinguishesMissingProvidersAndComparesExpectedZoneBytes()
    {
        using var dir = new TempDir();
        byte[] input = Build((CoD5AssetTypePS3.techset, Named(0xD4, ",shared")));
        byte[] definition = Build((CoD5AssetTypePS3.techset, Named(0xD4, "shared")));
        string asset = dir.Write("input.zone", input);
        string provider = dir.Write("provider.zone", definition);
        string corrupt = dir.Write("truncated.zone", []);

        var partial = WaWPs3Validator.Validate(asset);
        Assert.Equal(WaWValidationStatus.Incomplete, partial.Status);
        Assert.Equal(WaWDependencyStatus.Unverified, Assert.Single(partial.Dependencies).Status);

        var missing = WaWPs3Validator.Validate(asset, completeLoadSet: true);
        Assert.Equal(WaWValidationStatus.Failed, missing.Status);
        Assert.Equal(WaWDependencyStatus.Missing, Assert.Single(missing.Dependencies).Status);

        var unreadable = WaWPs3Validator.Validate(asset, [corrupt], completeLoadSet: true);
        Assert.Equal(WaWDependencyStatus.Unverified, Assert.Single(unreadable.Dependencies).Status);
        Assert.False(Assert.Single(unreadable.Providers).StructureVerified);

        var resolved = WaWPs3Validator.Validate(asset, [provider], asset, completeLoadSet: true);
        Assert.Equal(WaWValidationStatus.Passed, resolved.Status);
        Assert.True(resolved.MatchesExpectedZone);
        Assert.Equal(WaWDependencyStatus.Resolved, Assert.Single(resolved.Dependencies).Status);

        var mismatch = WaWPs3Validator.Validate(asset, [provider], provider);
        Assert.Equal(WaWValidationStatus.Failed, mismatch.Status);
        Assert.False(mismatch.MatchesExpectedZone);
        Assert.Contains(mismatch.Issues, issue => issue.Code == "zone-mismatch");
    }

    [Fact]
    public void GameFolder_ResolvesOnlyCompatibleMultiplayerCompanionsAndExcludesCopiesOfTheInput()
    {
        using var dir = new TempDir();
        string input = dir.Write("patch_mp (1).zone", Build((CoD5AssetTypePS3.techset, Named(0xD4, ",shared"))));
        string definition = dir.Write("definition.zone", Build((CoD5AssetTypePS3.techset, Named(0xD4, "shared"))));
        string content = Directory.CreateDirectory(Path.Combine(dir.Path, "USRDIR", "english")).FullName;
        string provider = Path.Combine(content, "common_mp.ff");
        FastFileSaveService.Save(definition, provider, GameVersion.WaW, "PS3");
        foreach (string other in new[] { "common.ff", "mp_other.ff", "patch_mp.ff", "patch_mp (2).ff", "custom_patch_mp.ff" })
            File.Copy(provider, Path.Combine(dir.Path, other));
        string wrongGame = dir.Write("ui_mp.ff", []);
        FastFileSaveService.Save(definition, wrongGame, GameVersion.CoD4, "PS3");

        var result = WaWPs3Validator.Validate(input, gameFolder: dir.Path);
        Assert.Equal(WaWValidationStatus.Passed, result.Status);
        Assert.Equal("Multiplayer", result.CompanionSearch!.Profile);
        Assert.Equal(provider, Assert.Single(result.CompanionSearch.Selected));
        Assert.Equal(wrongGame, Assert.Single(result.CompanionSearch.Incompatible));
        Assert.Equal(provider, Assert.Single(Assert.Single(result.Dependencies).Providers));
        Assert.Equal(WaWDependencyStatus.Resolved, result.Dependencies[0].Status);
        Assert.Contains("ui_mp.ff", result.CompanionSearch.NotFound);
        Assert.Contains("companionSearch", result.ToJson());
    }

    [Fact]
    public void GameFolder_RequiresManualChoiceWhenThereAreCompetingCopies()
    {
        using var dir = new TempDir();
        string input = dir.Write("patch.zone", Build((CoD5AssetTypePS3.techset, Named(0xD4, ",shared"))));
        string zone = dir.Write("a.zone", Build((CoD5AssetTypePS3.techset, Named(0xD4, "shared"))));
        string good = dir.Write("common.ff", []);
        FastFileSaveService.Save(zone, good, GameVersion.WaW, "PS3");
        FastFileSaveService.Save(input, dir.Write("common (2).ff", []), GameVersion.WaW, "PS3");

        var ambiguous = WaWPs3Validator.Validate(input, completeLoadSet: true, gameFolder: dir.Path);
        Assert.Empty(ambiguous.Providers);
        Assert.Equal("companion-ambiguous", Assert.Single(ambiguous.Issues).Code);
        Assert.Equal(WaWDependencyStatus.Unverified, Assert.Single(ambiguous.Dependencies).Status);

        var manual = WaWPs3Validator.Validate(input, [good, good], gameFolder: dir.Path);
        Assert.Equal(WaWValidationStatus.Passed, manual.Status);
        Assert.Empty(manual.CompanionSearch!.Selected);
        Assert.Equal(good, Assert.Single(manual.Providers).Path);
    }

    [Theory]
    [InlineData("mp_island", "common_mp", "common")]
    [InlineData("nazi_zombie_island", "common", "common_mp")]
    public void GameFolder_RestrictsMapCompanionsToTheCurrentLevelAndMode(string level, string shared, string other)
    {
        using var dir = new TempDir();
        string input = dir.Write(level + "_patch.zone", Build((CoD5AssetTypePS3.techset, Named(0xD4, ",shared"))));
        foreach (string name in new[] { shared, other, level, level + "_load", level + "_patch", "mp_elsewhere", "ui_mp", "ui" })
            FastFileSaveService.Save(input, dir.Write(name + ".ff", []), GameVersion.WaW, "PS3");
        var result = WaWPs3Validator.Validate(input, gameFolder: dir.Path);
        Assert.Equal(new[] { shared, level + "_load", level },
            result.Providers.Select(p => Path.GetFileNameWithoutExtension(p.Path)));
        Assert.Equal(WaWDependencyStatus.Unverified, Assert.Single(result.Dependencies).Status);
    }

    [Fact]
    public void GameFolder_ReportsUnavailableDirectoriesUnknownProfilesAndTruncatedFiles()
    {
        using var dir = new TempDir();
        byte[] data = Build((CoD5AssetTypePS3.techset, Named(0xD4, ",shared")));
        string input = dir.Write("ui.zone", data);
        dir.Write("common.ff", [1, 2, 3]);
        var unreadable = WaWPs3Validator.Validate(input, gameFolder: dir.Path);
        Assert.Equal("companion-read", Assert.Single(unreadable.Issues).Code);
        var absent = WaWPs3Validator.Validate(input, gameFolder: Path.Combine(dir.Path, "absent"));
        Assert.Equal("game-folder", Assert.Single(absent.Issues).Code);
        var unknown = WaWPs3Validator.Validate(dir.Write("unknown.zone", data), gameFolder: dir.Path);
        Assert.Equal("game-profile", Assert.Single(unknown.Issues).Code);
        Assert.Empty(unknown.Providers);
    }

    [Fact]
    public void Validator_DoesNotDeclareAnAssetMissingWhenTheInputWalkStoppedEarly()
    {
        using var dir = new TempDir();
        byte[] data = Build((CoD5AssetTypePS3.techset, Named(0xD4, ",shared")),
            (CoD5AssetTypePS3.techset, Named(0xD4, "shared")));
        Write(data, 0x3C, (uint)CoD5AssetTypePS3.ui_map);
        var report = WaWPs3Validator.Validate(dir.Write("partial.zone", data), completeLoadSet: true);
        Assert.Equal(WaWValidationStatus.Incomplete, report.Status);
        Assert.Equal(1, report.Structure!.VerifiedAssets);
        Assert.All(report.Structure.Blocks, block => Assert.False(block.Complete));
        Assert.Equal(WaWDependencyStatus.Unverified, Assert.Single(report.Dependencies).Status);
    }

    [Fact]
    public void BootReportIdentifiesBrokenPointerAndRequiresCompleteSetForMissingAssets()
    {
        using var dir = new TempDir();
        string input = dir.Write("patch_mp.zone", Build((CoD5AssetTypePS3.techset, Named(0xD4, ",shared"))));
        var unverified = WaWBootDiagnostics.Validate(input);
        Assert.Contains(unverified.Boot!.Findings, f => f.Code == "asset-provider" &&
            f.Evidence == WaWBootEvidence.Unverified);
        var missing = WaWBootDiagnostics.Validate(input, completeLoadSet: true);
        Assert.Contains(missing.Boot!.Findings, f => f.Code == "missing-asset" &&
            f.Evidence == WaWBootEvidence.Error && f.Detail.Contains("shared"));

        byte[] definition = Named(0xD4, "shared");
        var original = dir.Write("base.zone", Build((CoD5AssetTypePS3.techset, definition)));
        Write(definition, 8, 0xE0000001);
        var broken = dir.Write("broken.zone", Build((CoD5AssetTypePS3.techset, definition)));
        var check = WaWBootDiagnostics.Validate(broken, original: original);
        Assert.Equal(WaWValidationStatus.Failed, check.Status);
        Assert.Contains(check.Boot!.Findings, f => f.Code.StartsWith("pointer-") &&
            f.Detail.Contains("0x44") && f.Action.Contains("relocated"));
        Assert.Contains(check.Boot.Comparison!.Changes, c => c.Contains("Error absent from original"));
    }

    [Fact]
    public void Validator_ExcludesProvidersWithInvalidPackedPointers()
    {
        using var dir = new TempDir();
        string input = dir.Write("input.zone", Build((CoD5AssetTypePS3.techset, Named(0xD4, ",shared"))));
        byte[] definition = Named(0xD4, "shared");
        Write(definition, 8, 0xE0000001);
        string provider = dir.Write("broken.zone", Build((CoD5AssetTypePS3.techset, definition)));
        var report = WaWPs3Validator.Validate(input, [provider], completeLoadSet: true);
        Assert.Equal(WaWValidationStatus.Incomplete, report.Status);
        Assert.False(Assert.Single(report.Providers).StructureVerified);
        Assert.Equal(WaWDependencyStatus.Unverified, Assert.Single(report.Dependencies).Status);
        Assert.Contains(report.Issues, i => i.SourceFile == provider && i.ZoneOffset == 0x44);
    }

    [Fact]
    public void Validator_RestoresTemporaryHeadersAndCountsNestedAssetsAtTheirPeak()
    {
        byte[] material = Named(0xD0, "material");
        Write(material, 0xBC, uint.MaxValue);
        byte[] data = Build((CoD5AssetTypePS3.material, [.. material, .. Named(0xD4, "tech")]),
            (CoD5AssetTypePS3.techset, Named(0xD4, "next")));
        const uint peak = 0x10 + 0xD0 + 0xD4;
        Write(data, 8, peak);
        var result = WaWPs3Validator.VerifyStructure(data);
        Assert.Empty(result.Issues);
        Assert.Equal(7, result.Blocks.Count);
        Assert.Equal((long)peak, result.Blocks[0].RequiredBytes);
        Assert.All(result.Blocks, block => Assert.True(block.Complete));

        Write(data, 8, peak - 1);
        var issue = Assert.Single(WaWPs3Validator.VerifyStructure(data).Issues);
        Assert.Equal("block-overflow", issue.Code);
        Assert.Contains("Record 1 (material)", issue.Message);
        Assert.Equal(0x44 + material.Length, issue.ZoneOffset);
    }

    [Fact]
    public void Validator_RuntimeArraysAlignWithoutConsumingFileBytes()
    {
        byte[] material = Named(0xD0, "material");
        Write(material, 0xB8, uint.MaxValue);
        byte[] world = Named(0x2C, "world");
        Write(world, 4, 2);
        Write(world, 0x0C, uint.MaxValue);
        byte[] data = Build((CoD5AssetTypePS3.material, material), (CoD5AssetTypePS3.game_map_mp, world));
        const int required = 0x70 + 2 * 16; // 0x66 runtime bytes, aligned to 16 for nodes.
        Write(data, 0x0C, required);
        var result = WaWPs3Validator.VerifyStructure(data);
        Assert.Empty(result.Issues);
        Assert.Equal(required, result.Blocks[1].RequiredBytes);
        Assert.Equal(data.Length, result.AssetDataEnd);

        Write(data, 0x0C, required - 1);
        var issue = Assert.Single(WaWPs3Validator.VerifyStructure(data).Issues);
        Assert.Contains("block 1", issue.Message);
        Assert.Equal(0x44 + material.Length + 0x0C, issue.ZoneOffset);
    }

    [Fact]
    public void Validator_RejectsRuntimeSizesThatOverflowBeforeAllocation()
    {
        byte[] world = Named(0x2C, "world");
        Write(world, 4, uint.MaxValue);
        Write(world, 0x0C, uint.MaxValue);
        var result = WaWPs3Validator.VerifyStructure(Build((CoD5AssetTypePS3.game_map_mp, world)));
        var issue = Assert.Single(result.Issues);
        Assert.Equal("runtime-size", issue.Code);
        Assert.Equal(0x3C + 0x0C, issue.ZoneOffset);
        Assert.False(result.Blocks[1].Complete);
    }

    [Fact]
    public void Validator_RejectsStringsThatLoadInALaterAsset()
    {
        using var dir = new TempDir();
        byte[] first = new byte[8];
        Write(first, 0, 0x80000011); // First byte after the two asset slots.
        byte[] data = Build((CoD5AssetTypePS3.localize, first), (CoD5AssetTypePS3.localize, Named(8, "value")));
        var report = WaWPs3Validator.Validate(dir.Write("forward.zone", data));
        Assert.Contains(report.Issues, i => i.Code == "pointer-before-allocation" && i.ZoneOffset == 0x44);
    }

    [Theory]
    [InlineData(0x0C)]
    [InlineData(0xD4 + 5 + 8)]
    [InlineData(0xD4 + 5 + 8 + 4)]
    [InlineData(0xD4 + 5 + 8 + 8)]
    public void Validator_ChecksTechniqueAndPassPointersAtLoadTime(int field)
    {
        byte[] set = Named(0xD4, "tech");
        Write(set, 8, uint.MaxValue);
        byte[] technique = new byte[8 + 0x18];
        technique[7] = 1; // One pass.
        byte[] zone = Build((CoD5AssetTypePS3.techset, [.. set, .. technique]),
            (CoD5AssetTypePS3.localize, Named(8, new string('s', 64))));
        Assert.Empty(WaWPs3Validator.VerifyStructure(zone).Issues);
        // The later string occupies these bytes, so the pointer fits the final allocation.
        Write(zone, 0x44 + field, 0x80000041);
        var issue = Assert.Single(WaWPs3Validator.VerifyStructure(zone).Issues);
        Assert.Equal("pointer-before-allocation", issue.Code);
        Assert.Equal(0x44 + field, issue.ZoneOffset);
    }

    [Fact]
    public void Validator_ReportsTechSetBlockOverflowAsAReadError()
    {
        byte[] zone = Build((CoD5AssetTypePS3.techset, Named(0xD4, "tech")));
        Write(zone, 0x18, 12); // Asset table and four bytes of the five-byte name.
        var issue = Assert.Single(WaWPs3Validator.VerifyStructure(zone).Issues);
        Assert.Equal("asset-read", issue.Code);
        Assert.Equal(WaWValidationSeverity.Error, issue.Severity);
        Assert.Contains("block 4", issue.Message);
    }

    [Theory]
    [InlineData(0x4B, 0xC0)]
    [InlineData(0x4C, 0xC4)]
    [InlineData(0x4D, 0xC8)]
    public void Validator_RequiresMaterialTablesToFitAtTheTimeOfTheRead(int count, int field)
    {
        byte[] material = Named(0xD0, "material");
        material[count] = 2;
        Write(material, field, 0x80000011);
        byte[] data = Build((CoD5AssetTypePS3.material, material));
        var issue = Assert.Single(WaWPs3Validator.VerifyStructure(data).Issues);
        Assert.Equal("pointer-before-allocation", issue.Code);
        Assert.Equal(0x3C + field, issue.ZoneOffset);
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(0, 6)]
    public void Validator_ImmediateImageMustFitTheSelectedBlock(byte location, int block)
    {
        byte[] image = new byte[0x34];
        image[4] = 0x85;
        image[5] = image[0x0D] = image[0x0F] = image[0x11] = 1;
        image[0x12] = location;
        Write(image, 8, 0x1AAE4);
        Write(image, 0x2C, uint.MaxValue);
        Write(image, 0x30, uint.MaxValue);
        byte[] data = Build((CoD5AssetTypePS3.image, [.. image, .. "test"u8, 0, .. new byte[128]]));
        Write(data, 8 + block * 4, 128);
        var result = WaWPs3Validator.VerifyStructure(data);
        Assert.Empty(result.Issues);
        Assert.Equal(128, result.Blocks[block].RequiredBytes);
        Write(data, 8 + block * 4, 0);
        Write(data, 8 + (11 - block) * 4, 128);
        var issue = Assert.Single(WaWPs3Validator.VerifyStructure(data).Issues);
        Assert.Equal("block-overflow", issue.Code);
        Assert.Contains($"block {block}", issue.Message);
        Assert.Equal(data.Length - 128, issue.ZoneOffset);
    }

    [Theory]
    [InlineData(0x80000001u, "asset-alias")]
    [InlineData(0x8000000Du, "asset-alias")]
    [InlineData(0x80000006u, "pointer-layout")]
    [InlineData(0x80000021u, "pointer-before-allocation")]
    public void Validator_RequiresEarlierAssetSlotsWithMatchingType(uint invalid, string diagnostic)
    {
        byte[] material = Named(0xD0, "material");
        Write(material, 0xBC, 0x80000005);
        byte[] data = Build((CoD5AssetTypePS3.techset, Named(0xD4, "tech")), (CoD5AssetTypePS3.material, material));
        var result = WaWPs3Validator.VerifyStructure(data);
        Assert.Empty(result.Issues);
        Assert.Equal(1, result.VerifiedAssetAliases);
        int field = data.Length - material.Length + 0xBC;
        Write(data, field, invalid);
        var issue = Assert.Single(WaWPs3Validator.VerifyStructure(data).Issues);
        Assert.Equal(diagnostic, issue.Code);
        Assert.Equal(field, issue.ZoneOffset);
        Assert.Equal(invalid, issue.Pointer);
    }

    [Theory]
    [InlineData(0x80000011u, "asset-alias")] // In the first material's name
    [InlineData(0x80000019u, "asset-alias")] // In the inline TechSet's name
    [InlineData(0x80000016u, "pointer-layout")]
    [InlineData(0x80000041u, "pointer-before-allocation")]
    [InlineData(0x80000005u, "asset-alias")] // Earlier material, wrong type
    [InlineData(0x8000000Du, "asset-alias")] // Current record
    public void Validator_CatchesCorruptionInsideRecompressedFastFile(uint badPointer, string diagnostic)
    {
        using var dir = new TempDir();
        byte[] first = Named(0xD0, "a");
        Write(first, 0xBC, 0xFFFFFFFE);
        byte[] second = Named(0xD0, "b");
        // Block 4 starts with two records, "a" and padding, then the insertion slot.
        Write(second, 0xBC, 0x80000015);
        byte[] original = Build((CoD5AssetTypePS3.material, [.. first, .. Named(0xD4, "shared")]),
            (CoD5AssetTypePS3.material, second));
        int field = original.Length - second.Length + 0xBC;
        var valid = CompressAndCheck("valid", original);
        Assert.Equal(WaWValidationStatus.Passed, valid.Status);
        Assert.Equal(1, valid.Structure!.VerifiedNestedAliases);
        Assert.Equal(1, valid.VerifiedPackedPointers);

        byte[] damaged = [.. original];
        Write(damaged, field, badPointer);
        var result = CompressAndCheck("damaged", damaged);
        Assert.Equal(WaWValidationStatus.Failed, result.Status);
        Assert.Equal(0, result.VerifiedPackedPointers);
        var issue = Assert.Single(result.Issues);
        Assert.Equal(diagnostic, issue.Code);
        Assert.Equal(field, issue.ZoneOffset);
        Assert.Equal(badPointer, issue.Pointer);
        Assert.Equal(issue, Assert.Single(WaWPs3Validator.VerifyStructure(damaged).Issues));

        WaWPs3ValidationReport CompressAndCheck(string name, byte[] zone)
        {
            string source = dir.Write(name + ".zone", zone);
            string output = Path.Combine(dir.Path, name + ".ff");
            FastFileSaveService.Save(source, output, GameVersion.WaW, "PS3");
            var report = WaWPs3Validator.Validate(output);
            Assert.True(report.VerifiedFastFileBlocks > 0);
            return report;
        }
    }

    [Fact]
    public void Validator_DistinguishesMaterialStateSlotsFromTechSetInsertions()
    {
        byte[] material = Named(0xD0, "mat");
        Write(material, 0xBC, 0xFFFFFFFE);
        material[0x4D] = 3;
        Write(material, 0xC8, uint.MaxValue);
        // Table at 0, name at 8, TechSet slot at 12, TechSet name at 16, states at 20.
        byte[] states = new byte[12 + 8];
        Write(states, 0, 0xFFFFFFFE);
        Write(states, 4, 0x80000021); // Inserted state at 32
        Write(states, 8, 0x80000019); // Previous state field at 24
        byte[] zone = Build((CoD5AssetTypePS3.material, [.. material, .. Named(0xD4, "set"), .. states]));
        var valid = WaWPs3Validator.VerifyStructure(zone);
        Assert.Empty(valid.Issues);
        Assert.Equal(2, valid.VerifiedNestedAliases);

        int field = zone.Length - states.Length + 8;
        Write(zone, field, 0x8000000D);
        var issue = Assert.Single(WaWPs3Validator.VerifyStructure(zone).Issues);
        Assert.Contains("expects material state", issue.Message);
        Assert.Contains("type techset", issue.Message);
        Assert.Equal(field, issue.ZoneOffset);
    }

    [Theory]
    [InlineData(0x8000000Du)] // Direct technique address
    [InlineData(0x8000001Du)] // Pixel shader
    [InlineData(0x80000031u)] // Self
    [InlineData(0x80000049u)] // Later pass in the same allocated array
    [InlineData(0x80000061u)] // Shader microcode
    public void Validator_ResolvesPassChainsOnlyThroughPreviouslyLoadedShaderSlots(uint invalid)
    {
        byte[] set = Named(0xD4, "set");
        Write(set, 8, uint.MaxValue);
        Write(set, 12, 0x8000000D); // Direct reference to the first technique
        byte[] technique = new byte[8 + 3 * 0x18];
        technique[7] = 3;
        // Passes start at block offsets 20, 44 and 68. Insertions follow at 92 and 96.
        Write(technique, 8 + 4, 0xFFFFFFFE);
        Write(technique, 8 + 8, uint.MaxValue);
        Write(technique, 8 + 0x18 + 4, 0x8000005D);
        Write(technique, 8 + 0x18 + 8, 0x8000001D);
        Write(technique, 8 + 0x30 + 4, 0x80000031);
        byte[] shaders = new byte[0x0C + 4 + 0x14];
        Write(shaders, 4, 0xFFFFFFFE);
        Write(shaders, 8, 4);
        byte[] zone = Build((CoD5AssetTypePS3.techset, [.. set, .. technique, .. shaders]));
        var valid = WaWPs3Validator.VerifyStructure(zone);
        Assert.Empty(valid.Issues);
        Assert.Equal(1, valid.VerifiedDirectPointers);
        Assert.Equal(3, valid.VerifiedNestedAliases);

        int field = 0x3C + set.Length + 8 + 0x18 + 4;
        Write(zone, field, invalid);
        var result = WaWPs3Validator.VerifyStructure(zone);
        Assert.Equal(1, result.VerifiedNestedAliases);
        Assert.Contains(result.Issues, i => i.ZoneOffset == field && i.Code == "asset-alias");
        Assert.Contains(result.Issues, i => i.ZoneOffset == field + 0x18 && i.Code == "asset-alias");
    }

    [Fact]
    public void Validator_RejectsWrongMicrocodeSizeAndDirectPointersIntoSlots()
    {
        byte[] set = Named(0xD4, "set");
        Write(set, 8, uint.MaxValue);
        Write(set, 12, 0x8000000D);
        byte[] technique = new byte[8 + 2 * 0x18];
        technique[7] = 2;
        Write(technique, 8 + 4, uint.MaxValue);
        Write(technique, 8 + 0x18 + 4, uint.MaxValue);
        byte[] shaders = new byte[0x0C + 4 + 0x0C];
        Write(shaders, 4, 0xFFFFFFFE);
        Write(shaders, 8, 4);
        Write(shaders, 16 + 4, 0x80000045); // Insertion after pass array at 68
        Write(shaders, 16 + 8, 4);
        byte[] zone = Build((CoD5AssetTypePS3.techset, [.. set, .. technique, .. shaders]));
        var valid = WaWPs3Validator.VerifyStructure(zone);
        Assert.Empty(valid.Issues);
        Assert.Equal(1, valid.VerifiedNestedAliases);
        Write(zone, zone.Length - 4, 8);
        var wrongSize = Assert.Single(WaWPs3Validator.VerifyStructure(zone).Issues);
        Assert.Equal(zone.Length - 8, wrongSize.ZoneOffset);
        Assert.Contains("requests 8 bytes", wrongSize.Message);
        Write(zone, zone.Length - 4, 4);
        Write(zone, 0x3C + 12, 0x80000019);
        Assert.Equal("pointer-target", Assert.Single(WaWPs3Validator.VerifyStructure(zone).Issues).Code);
    }

    [Fact]
    public void SharedBlockSixUvsUseTheEarlierModelsBufferInBothReaderModes()
    {
        byte[] Body(string name, uint pointer)
        {
            byte[] model = Named(0xD4, name);
            model[6] = 1;
            Write(model, 0x20, uint.MaxValue);
            byte[] surface = new byte[0x50];
            surface[3] = 1;
            Write(surface, 0x24, pointer);
            Write(surface, 0x30, 1);
            return [.. model, .. surface];
        }

        byte[] vertices = new byte[16];
        Write(vertices, 4, 0x34003800); // Big-endian half floats 0.25, 0.5
        byte[] zone = Build(
            (CoD5AssetTypePS3.xmodel, [.. Body("first", uint.MaxValue), .. new byte[16]]),
            (CoD5AssetTypePS3.xmodel, [.. Body("second", uint.MaxValue), .. vertices]),
            (CoD5AssetTypePS3.xmodel, Body("shared", 0xC0000011)));
        Write(zone, 0x20, 32);

        var check = WaWPs3Validator.VerifyStructure(zone, out var validated);
        Assert.Empty(check.Issues);
        var preview = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
        foreach (var reader in new[] { validated!, preview })
        {
            var source = Assert.Single(reader.AssetRanges[1].Model!.Surfaces);
            var shared = Assert.Single(reader.AssetRanges[2].Model!.Surfaces);
            Assert.Equal(source.SecondaryVertexOffset, shared.SecondaryVertexOffset);
            Assert.True(shared.TryReadTextureCoordinates(zone, out var uv));
            Assert.Equal(new System.Numerics.Vector2(0.25f, 0.5f), Assert.Single(uv));
            Assert.Equal(zone.Length, reader.VerifiedEndOffset);
        }
    }

    [Fact]
    public void Validator_ChecksStreamedModelVerticesAgainstTheirOwnBlockSixBuffer()
    {
        byte[] model = Named(0xD4, "model");
        model[6] = 3;
        Write(model, 0x20, uint.MaxValue);
        byte[] surfaces = new byte[3 * 0x50];
        for (int i = 0; i < surfaces.Length; i += 0x50)
        {
            surfaces[i + 3] = 1;
            Write(surfaces, i + 0x24, i == 0xA0 ? 0xC0000001 : uint.MaxValue);
            Write(surfaces, i + 0x30, 1);
        }
        byte[] zone = Build((CoD5AssetTypePS3.xmodel, [.. model, .. surfaces, .. new byte[32]]));
        Write(zone, 0x20, 32);
        var valid = WaWPs3Validator.VerifyStructure(zone);
        Assert.Empty(valid.Issues);
        Assert.Equal(1, valid.VerifiedDirectPointers);
        // The enlarged read fits block 6, but would spill into the next buffer.
        int third = 0x3C + model.Length + 0xA0;
        zone[third + 3] = 2;
        var issue = Assert.Single(WaWPs3Validator.VerifyStructure(zone, out var invalid).Issues);
        Assert.Equal("pointer-target", issue.Code);
        Assert.Equal(third + 0x24, issue.ZoneOffset);
        Assert.Contains("block 6", issue.Message);
        Assert.False(invalid!.AssetRanges[0].Model!.Surfaces[2].TryReadTextureCoordinates(zone, out _));
    }

    [Fact]
    public void Validator_RejectsMaterialTableThatExtendsIntoLaterData()
    {
        byte[] first = Named(0xD0, "mat");
        first[0x4D] = 1;
        Write(first, 0xC8, uint.MaxValue);
        byte[] second = Named(0xD0, "next");
        second[0x4D] = 1;
        Write(second, 0xC8, 0x80000015);
        byte[] zone = Build((CoD5AssetTypePS3.material, [.. first, 0, 0, 0, 0]),
            (CoD5AssetTypePS3.material, second));
        var valid = WaWPs3Validator.VerifyStructure(zone);
        Assert.Empty(valid.Issues);
        Assert.Equal(1, valid.VerifiedDirectPointers);
        zone[zone.Length - second.Length + 0x4D] = 2;
        var issue = Assert.Single(WaWPs3Validator.VerifyStructure(zone).Issues);
        Assert.Equal("pointer-target", issue.Code);
        Assert.Equal(zone.Length - second.Length + 0xC8, issue.ZoneOffset);
    }

    [Fact]
    public void Validator_RejectsWrongTypeEvenWhenAliasIsInAnEarlierSlot()
    {
        byte[] material = Named(0xD0, "material");
        Write(material, 0xBC, 0x80000005);
        byte[] data = Build((CoD5AssetTypePS3.fx, Named(0x24, "effect")), (CoD5AssetTypePS3.material, material));
        var issue = Assert.Single(WaWPs3Validator.VerifyStructure(data).Issues);
        Assert.Equal("asset-alias", issue.Code);
        Assert.Contains("expects techset", issue.Message);
        Assert.Contains("type fx", issue.Message);
    }

    [Fact]
    public void Validator_SizesDelayedImageReadsPerBlockEvenWhenTheTotalMatches()
    {
        byte[] image = new byte[0x34];
        image[4] = 0x85;
        image[5] = image[0x0D] = image[0x0F] = image[0x11] = image[0x12] = image[0x2B] = 1;
        Write(image, 8, 0x1AAE4);
        Write(image, 0x2C, uint.MaxValue);
        Write(image, 0x30, uint.MaxValue);
        byte[] data = Build((CoD5AssetTypePS3.image, [.. image, .. "test"u8, 0, .. new byte[128]]));
        Write(data, 0x10, 128);
        Assert.Empty(WaWPs3Validator.VerifyStructure(data).Issues);

        Write(data, 0x10, 0);
        Write(data, 0x14, 128);
        var broken = WaWPs3Validator.VerifyStructure(data);
        Assert.Equal(128, broken.StreamedImages!.Block2);
        Assert.All(broken.Issues, i => Assert.Equal("stream-block-allocation", i.Code));
        Assert.Contains(broken.Issues, i => i.Severity == WaWValidationSeverity.Error && i.ZoneOffset == 0x10);
    }

    [Theory]
    [InlineData(0xE0000001u)]
    [InlineData(0x20000001u)]
    [InlineData(0x800000FFu)]
    public void Validator_RejectsOutOfBoundsBlockPointers(uint pointer)
    {
        using var dir = new TempDir();
        byte[] entry = new byte[8];
        Write(entry, 0, pointer);
        Write(entry, 4, uint.MaxValue);
        byte[] zone = Build((CoD5AssetTypePS3.localize, [.. entry, .. "key"u8, 0]));
        var report = WaWPs3Validator.Validate(dir.Write("broken.zone", zone));
        Assert.Equal(WaWValidationStatus.Failed, report.Status);
        Assert.Contains(report.Issues, issue => issue.Code == "pointer-outside-block" && issue.Pointer == pointer);
    }

    [Fact]
    public void Validator_ReportsReadCursorOnTruncatedAsset()
    {
        var zone = Build((CoD5AssetTypePS3.fx, Named(0x24, "effect")));
        Array.Resize(ref zone, 0x3C + 3);
        Write(zone, 0, (uint)zone.Length - 0x24);
        var result = WaWPs3Validator.VerifyStructure(zone);
        Assert.Contains(result.Issues, i => i.Code == "asset-read" && i.ZoneOffset == 0x3C &&
            i.Severity == WaWValidationSeverity.Error && i.Message.Contains("0x3 remaining"));
    }

    private static WaWAssetDependencies Read(params (CoD5AssetTypePS3 Type, byte[] Body)[] assets)
    {
        byte[] payload = Build(assets);
        var zone = WaWStringReferences.Create(payload, false, [], collectAssetRanges: true, collectNamedAssets: true);
        return WaWAssetDependencies.Read(zone);
    }

    private static byte[] Build(params (CoD5AssetTypePS3 Type, byte[] Body)[] assets)
    {
        var header = new byte[0x34 + assets.Length * 8];
        Write(header, 0x08, 0x10000); // XAssetList and temporary asset headers
        Write(header, 0x18, 0x10000);
        Write(header, 0x2C, (uint)assets.Length);
        Write(header, 0x30, uint.MaxValue);
        for (int i = 0; i < assets.Length; i++)
        {
            Write(header, 0x34 + i * 8, (uint)assets[i].Type);
            Write(header, 0x38 + i * 8, uint.MaxValue);
        }
        byte[] payload = [.. header, .. assets.SelectMany(asset => asset.Body)];
        var zone = WaWStringReferences.Create(payload, false, [], collectAssetRanges: true);
        Assert.Equal(assets.Length, zone.VerifiedAssetCount);
        Write(payload, 0, (uint)(payload.Length - 0x24));
        Write(payload, 0x18, (uint)zone.VerifiedEndBlockOffset);
        return payload;
    }

    private static byte[] Named(int size, string name)
    {
        var header = new byte[size];
        Write(header, 0, uint.MaxValue);
        return [.. header, .. System.Text.Encoding.Latin1.GetBytes(name), 0];
    }

    private static void Write(byte[] buffer, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset), value);
}
