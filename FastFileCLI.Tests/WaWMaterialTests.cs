using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWMaterialTests
{
    [Fact]
    public void ExportPreservesPackedRecordsAndSharedTextureBindings()
    {
        byte[] zone = BuildZone(withImage: true);
        byte[] original = zone.ToArray();
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        Assert.DoesNotContain(structure.Issues, issue => issue.Severity != WaWValidationSeverity.Warning);
        var offsets = references!.AssetRanges.Select(a => a.StartOffset).ToArray();
        using var output = new MemoryStream();
        var summary = WaWMaterialExporter.Write(output, zone, [.. offsets, offsets[0]], texture =>
        {
            Assert.Equal(4, texture.Width);
            Assert.Equal(4, texture.Height);
            return [1, 2, 3];
        });
        Assert.Equal(new WaWMaterialExporter.Result(2, 1, 0, 0), summary);
        Assert.Equal(original, zone);
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        var png = Assert.Single(archive.Entries, e => e.FullName.EndsWith(".png"));
        using var json = JsonDocument.Parse(archive.GetEntry("materials.json")!.Open());
        var materials = json.RootElement.GetProperty("materials");
        Assert.Equal(2, materials.GetArrayLength());
        for (int i = 0; i < offsets.Length; i++)
        {
            var def = materials[i].GetProperty("definition");
            Assert.Equal(",testtech", def.GetProperty("techniqueSetName").GetString());
            Assert.Equal(png.FullName, def.GetProperty("textures")[0].GetProperty("png").GetString());
            Assert.Equal(0.5f, def.GetProperty("constants")[0].GetProperty("value")[1].GetSingle());
            Assert.Equal(0x10203040u, def.GetProperty("renderStates")[0].GetProperty("words").GetProperty("word0").GetUInt32());
            Assert.Equal("None", def.GetProperty("renderStates")[0].GetProperty("words").GetProperty("polygonOffset").GetString());
            Assert.Equal(51, def.GetProperty("settings").GetProperty("stateIndices").GetArrayLength());
            Assert.Equal("Disabled", def.GetProperty("textures")[0].GetProperty("sampling").GetProperty("mipFilter").GetString());
            using var packed = archive.GetEntry(materials[i].GetProperty("packedFile").GetString()!)!.Open();
            using var bytes = new MemoryStream();
            packed.CopyTo(bytes);
            Assert.Equal(zone[offsets[i]..references.AssetRanges[i].EndOffset], bytes.ToArray());
        }
    }

    [Fact]
    public void ExportLimitsSelectionAndReportsMissingImageData()
    {
        var zone = BuildZone();
        using var output = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => WaWMaterialExporter.Write(output, zone, [0x44, 0x45], _ => []));
        Assert.Equal(0, output.Length);
        var summary = WaWMaterialExporter.Write(output, zone, [0x44], _ => throw new Exception("No image data"));
        Assert.Equal(new WaWMaterialExporter.Result(1, 0, 0, 1), summary);
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        Assert.Equal(2, archive.Entries.Count);
        using var json = JsonDocument.Parse(archive.GetEntry("materials.json")!.Open());
        var texture = json.RootElement.GetProperty("materials")[0].GetProperty("definition").GetProperty("textures")[0];
        Assert.Equal(",image", texture.GetProperty("imageName").GetString());
        Assert.Equal(JsonValueKind.Null, texture.GetProperty("png").ValueKind);
        Assert.Equal("No local image data", texture.GetProperty("reason").GetString());
    }

    [Fact]
    public void NamedReferenceExportsItsOwnBytesWithoutInventingADefinition()
    {
        var zone = MaterialEffects();
        ",xx\0"u8.CopyTo(zone.AsSpan(0x4C + 0xD0));
        using var output = new MemoryStream();
        var result = WaWMaterialExporter.Write(output, zone, [0x4C], _ => []);
        Assert.Equal(1, result.UnresolvedReferences);
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        using var json = JsonDocument.Parse(archive.GetEntry("materials.json")!.Open());
        var record = json.RootElement.GetProperty("materials")[0];
        Assert.True(record.GetProperty("isReference").GetBoolean());
        Assert.Equal(JsonValueKind.Null, record.GetProperty("definition").ValueKind);
        Assert.Equal(2, record.GetProperty("assignments").GetArrayLength());
        Assert.NotNull(archive.GetEntry(record.GetProperty("packedFile").GetString()!));
        Assert.Equal("0000004C_CON", WaWMaterialExporter.FileStem("../../unsafe\\CON", 0x4C));
    }

    [Fact]
    public void ReadsTexturesConstantsAndRenderStatesAndResolvesSharedTables()
    {
        var bytes = BuildZone();
        var zone = WaWStringReferences.Create(bytes, false, [], collectAssetRanges: true, collectNamedAssets: true);
        Assert.Equal(2, zone.VerifiedAssetCount);
        Assert.Equal(bytes.Length, zone.VerifiedEndOffset);

        var first = Assert.IsType<WaWMaterialDetails>(zone.AssetRanges[0].Material?.Details);
        var second = Assert.IsType<WaWMaterialDetails>(zone.AssetRanges[1].Material?.Details);
        Assert.Equal("first", first.Name);
        Assert.Equal("second", second.Name);
        Assert.Equal(",testtech", first.TechniqueSetName);
        Assert.Same(first.TechniqueSet, second.TechniqueSet);
        Assert.Equal(",testtech", second.TechniqueSetName);
        var texture = Assert.Single(second.Textures.Entries);
        Assert.Equal("Color map", texture.Role);
        Assert.Equal(0x12345678u, texture.NameHash);
        Assert.Equal(",image", texture.ImageName);
        var constant = Assert.Single(second.Constants.Entries);
        Assert.Equal("colorTint", constant.Name);
        Assert.Equal(0.5f, constant.Value.Y);
        var state = Assert.Single(second.States.Entries);
        Assert.Equal(new WaWMaterialStateWords(0x10203040, 0x50607080), state.Words);
        var references = WaWAssetDependencies.Read(zone).ExternalReferences;
        Assert.Equal(4, references.Count);
        Assert.Contains(references, reference => reference.SourceAssetIndex == 1 &&
            reference.Target == new WaWAssetKey(CoD5AssetTypePS3.techset, "testtech"));
        Assert.Contains(references, reference => reference.SourceAssetIndex == 1 &&
            reference.Target == new WaWAssetKey(CoD5AssetTypePS3.image, "image"));
    }

    [Fact]
    public void CannotEditConstantsThroughEitherOwnerOfASharedTable()
    {
        var zone = BuildZone();
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        Assert.DoesNotContain(structure.Issues, i => i.Severity != WaWValidationSeverity.Warning);
        var editor = new WaWMaterialEditor(structure, references!.AssetRanges);
        var original = zone.ToArray();
        Assert.Equal(2, editor.Assets.Count);
        foreach (var asset in editor.Assets)
        {
            var material = asset.Material!.Value.Details!;
            var constant = Assert.Single(material.Constants.Entries);
            Assert.False(editor.CanEdit(material, constant));
            var texture = Assert.Single(material.Textures.Entries);
            Assert.False(editor.CanEditSampler(material, texture));
            Assert.Throws<InvalidDataException>(() => WaWMaterialEditor.SetSampler(zone, material, texture, new(0x22)));
            Assert.Throws<InvalidDataException>(() => WaWMaterialEditor.SetConstant(zone, material, constant, default));
        }
        Assert.Equal(original, zone);
    }

    [Fact]
    public void IncompleteOwnerDoesNotLeaveDanglingMaterialLinks()
    {
        var zone = MaterialEffects();
        Write(zone, zone.Length - 0x100 + 0xC0, uint.MaxValue);
        var structure = WaWPs3Validator.VerifyStructure(zone, out _);
        Assert.Equal(2, structure.VerifiedAssets);
        Assert.Empty(structure.MaterialLinks);
    }

    [Fact]
    public void ChangesOnlyOneMaterialPointerAndPrivateConstantThroughVerifiedSave()
    {
        using var dir = new TempDir();
        byte[] zone = MaterialEffects();
        var original = zone.ToArray();
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        var plan = new WaWPs3SavePlan(dir.Write("original.zone", zone), structure.Catalog, new Dictionary<int, byte[]>());
        var editor = new WaWMaterialEditor(structure, references!.AssetRanges);
        var first = editor.Assets[0].Material!.Value.Details!;
        var constant = Assert.Single(first.Constants.Entries);
        var selected = editor.Assignments(first.Offset).First();
        var target = Assert.Single(editor.Replacements(selected));
        Assert.Equal("two", target.Name);
        var edit = WaWMaterialEditor.Reassign(zone, selected, target);
        plan.ExpectBytes(edit.Offset, zone.AsSpan(edit.Offset, edit.Size));
        Write(original, selected.FieldOffset, 0x8000000D);
        Assert.Equal(original, zone);
        var value = new System.Numerics.Vector4(-2, 0.125f, 0, 1);
        var tint = WaWMaterialEditor.SetConstant(zone, first, constant, value);
        plan.ExpectBytes(tint.Offset, zone.AsSpan(tint.Offset, tint.Size));
        string output = Path.Combine(dir.Path, "result.ff");
        WaWPs3VerifiedSave.Save(zone, Path.Combine(dir.Path, "result.zone"), output, plan);
        var (saved, reopened) = WaWEffectEditor.ReadCompanion(output);
        Assert.Equal(zone, saved);
        var elements = reopened.AssetRanges[2].Effect!.Elements;
        Assert.Equal("two", elements[0].References.Single(r => r.Offset == selected.FieldOffset).Material?.Details?.Name);
        Assert.Equal("one", elements[1].References.Single(r => r.Kind == WaWEffectReferenceKind.Material).Material?.Details?.Name);
        Assert.Equal(value, Assert.Single(reopened.AssetRanges[0].Material!.Value.Details!.Constants.Entries).Value);
        Assert.Throws<InvalidDataException>(() => WaWMaterialEditor.Reassign(zone, selected, target));
        Assert.Throws<InvalidDataException>(() => WaWMaterialEditor.SetConstant(zone, first, constant, default));
        Assert.Equal(saved, zone);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void RejectsSharedAssignmentOrDifferentTechniqueWithoutWriting(bool share, bool different)
    {
        byte[] zone = MaterialEffects(share, different);
        var original = zone.ToArray();
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        Assert.DoesNotContain(structure.Issues, i => i.Severity != WaWValidationSeverity.Warning);
        var editor = new WaWMaterialEditor(structure, references!.AssetRanges);
        var first = editor.Assets[0].Material!.Value.Details!;
        var selected = editor.Assignments(first.Offset).First();
        Assert.Empty(editor.Replacements(selected));
        var target = editor.Assets[1].Material!.Value.Details!;
        Assert.Throws<InvalidDataException>(() => WaWMaterialEditor.Reassign(zone, selected, target));
        Assert.Throws<InvalidDataException>(() => WaWMaterialEditor.SetConstant(zone, first,
            first.Constants.Entries[0], new(float.NaN)));
        Assert.Equal(original, zone);
    }

    private static byte[] MaterialEffects(bool share = false, bool different = false)
    {
        var prefix = new byte[0x4C];
        Write(prefix, 8, 0x10B0);
        Write(prefix, 0x18, 588);
        Write(prefix, 0x2C, 3);
        Write(prefix, 0x30, uint.MaxValue);
        for (int i = 0; i < 3; i++)
        {
            Write(prefix, 0x34 + i * 8, (uint)(i == 2 ? CoD5AssetTypePS3.fx : CoD5AssetTypePS3.material));
            Write(prefix, 0x38 + i * 8, uint.MaxValue);
        }
        var first = new byte[0xD0];
        Write(first, 0, uint.MaxValue);
        Write(first, 0xBC, uint.MaxValue);
        var second = first.ToArray();
        first[0x4C] = 1;
        Write(first, 0xC4, uint.MaxValue);
        var tech = new byte[0xD4];
        Write(tech, 0, uint.MaxValue);
        var fx = new byte[0x228];
        Write(fx, 0, uint.MaxValue);
        Write(fx, 0x14, 2);
        Write(fx, 0x20, uint.MaxValue);
        "fx1\0"u8.CopyTo(fx.AsSpan(0x24));
        fx[0x28 + 0xB5] = fx[0x128 + 0xB5] = 1;
        // Pool byte offset 4 supplies material one. The first visual is at block 4 + 76 + 0xC0.
        Write(fx, 0x28 + 0xC0, 0x80000005);
        Write(fx, 0x128 + 0xC0, share ? 0x8000010Du : 0x80000005u);
        byte[] zone = [.. prefix, .. first, .. "one\0"u8, .. tech, .. ",ts\0"u8, .. new byte[32],
            .. second, .. "two\0"u8, .. tech, .. (different ? ",zz\0"u8 : ",ts\0"u8), .. fx];
        Write(zone, 0, (uint)zone.Length - 0x24);
        return zone;
    }

    [Fact]
    public void DoesNotPublishDetailForAnIncompleteStateTable()
    {
        var bytes = BuildZone();
        int cutoff = bytes.Length - 0xD0 - "second\0"u8.Length - 1;
        var zone = WaWStringReferences.Create(bytes[..cutoff], false, [], collectAssetRanges: true);
        Assert.Empty(zone.AssetRanges);
        Assert.Equal(0x44, zone.VerifiedEndOffset);
    }

    [Fact]
    public void PackedImageBindingRetainsNameWithoutLocalPixels()
    {
        byte[] original = BuildZone();
        int second = original.Length - 0xD0 - "second\0"u8.Length;
        byte[] zone = [.. original, .. new byte[16]];
        Write(zone, 0, (uint)zone.Length - 0x24);
        Write(zone, 0x18, 0x80);
        Write(zone, second + 0xC0, uint.MaxValue);
        Write(zone, zone.Length - 4, 0x80000035); // First texture table at 40, resource field at 52.
        var refs = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
        var texture = Assert.Single(refs.AssetRanges[1].Material!.Value.Details!.Textures.Entries);
        Assert.Equal(",image", texture.ImageName);
        Assert.Null(texture.Image);
    }

    [Fact]
    public void PrivateSamplerChangesExactlyOneByteAndRejectsStaleOrUnknownFilters()
    {
        var zone = BuildZone(shareTextures: false);
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        Assert.DoesNotContain(structure.Issues, i => i.Severity != WaWValidationSeverity.Warning);
        var editor = new WaWMaterialEditor(structure, references!.AssetRanges);
        var material = editor.Assets[0].Material!.Value.Details!;
        var texture = Assert.Single(material.Textures.Entries);
        Assert.True(editor.CanEditSampler(material, texture));
        var expected = zone.ToArray();
        var state = WaWSamplerState.Create(WaWTextureFilter.Linear, WaWMipFilter.Nearest, true, false, true);
        expected[texture.SamplerOffset] = 0xAA;
        Assert.Throws<InvalidDataException>(() => WaWMaterialEditor.SetSampler(zone, material, texture, new(7)));
        var result = WaWMaterialEditor.SetSampler(zone, material, texture, state);
        Assert.Equal((texture.SamplerOffset, 1), (result.Offset, result.Size));
        Assert.Throws<InvalidDataException>(() => WaWMaterialEditor.SetSampler(zone, material, texture, default));
        Assert.Equal(expected, zone);
    }

    [Fact]
    public void MaterialHeaderEditsLeaveSharedTablesUntouched()
    {
        var zone = BuildZone();
        WaWPs3Validator.VerifyStructure(zone, out var refs);
        var material = refs!.AssetRanges[0].Material!.Value.Details!;
        var expected = zone.ToArray();
        Assert.Throws<InvalidDataException>(() => WaWMaterialEditor.SetSettings(zone, material, 256, 2, 1));
        Assert.Throws<InvalidDataException>(() => WaWMaterialEditor.SetSettings(zone, material, 1, 0, 1));
        Assert.Equal(expected, zone);
        var original = zone.ToArray();
        expected[material.Offset + 5] = 12;
        expected[material.Offset + 6] = 4;
        expected[material.Offset + 7] = 8;
        var edit = WaWMaterialEditor.SetSettings(zone, material, 12, 4, 8);
        Assert.Equal((material.Offset + 5, 3), (edit.Offset, edit.Size));
        Assert.Throws<InvalidDataException>(() => WaWMaterialEditor.SetSettings(zone, material, 1, 1, 1));
        Assert.Equal(expected, zone);
        edit.OriginalBytes.CopyTo(zone, edit.Offset);
        Assert.Equal(original, zone);
    }

    private static byte[] BuildZone(bool withImage = false, bool shareTextures = true)
    {
        var prefix = new byte[0x44];
        Write(prefix, 0x18, 0x6F);
        Write(prefix, 0x2C, 2);
        Write(prefix, 0x30, uint.MaxValue);
        for (int offset = 0x34; offset < prefix.Length; offset += 8)
        {
            Write(prefix, offset, (uint)CoD5AssetTypePS3.material);
            Write(prefix, offset + 4, uint.MaxValue);
        }

        var first = new byte[0xD0];
        Write(first, 0, uint.MaxValue);
        first[0x4B] = first[0x4C] = first[0x4D] = 1;
        Write(first, 0xBC, uint.MaxValue - 1);
        Write(first, 0xC0, uint.MaxValue);
        Write(first, 0xC4, uint.MaxValue);
        Write(first, 0xC8, uint.MaxValue);

        var techSet = new byte[0xD4];
        Write(techSet, 0, uint.MaxValue);
        var texture = new byte[0x10];
        Write(texture, 0, 0x12345678);
        texture[7] = 2;
        Write(texture, 0x0C, uint.MaxValue);
        var image = new byte[0x34];
        Write(image, 0x30, uint.MaxValue);
        if (withImage)
        {
            Write(prefix, 0x14, 128);
            Write(image, 4, 0x86010200);
            Write(image, 8, 0x01AAE4);
            Write(image, 0x0C, 0x00040004);
            image[0x11] = image[0x2B] = 1;
            Write(image, 0x2C, uint.MaxValue);
        }
        var constant = new byte[0x20];
        "colorTint"u8.CopyTo(constant.AsSpan(4));
        Write(constant, 0x14, BitConverter.SingleToUInt32Bits(0.5f));
        byte[] state = [0xFF, 0xFF, 0xFF, 0xFE, 0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0x80];

        var second = (byte[])first.Clone();
        // Verified block starts for the TechSet alias (24), texture table (40), constants (64) and states (96).
        Write(second, 0xBC, 0x80000019);
        if (!shareTextures) second[0x4B] = 0;
        Write(second, 0xC0, shareTextures ? 0x80000029u : 0);
        Write(second, 0xC4, 0x80000041);
        Write(second, 0xC8, 0x80000061);
        byte[] zone = [.. prefix, .. first, .. "first\0"u8, .. techSet, .. ",testtech\0"u8, .. texture,
            .. image, .. (withImage ? "shared\0"u8 : ",image\0"u8), .. constant, .. state, .. second, .. "second\0"u8,
            .. new byte[withImage ? 128 : 0]];
        Write(zone, 0, (uint)zone.Length - 0x24);
        Write(zone, 8, 0x10B0);
        return zone;
    }

    private static void Write(byte[] bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
}
