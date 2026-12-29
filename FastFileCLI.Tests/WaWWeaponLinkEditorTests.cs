using System.Buffers.Binary;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWWeaponLinkEditorTests
{
    private const uint Inline = uint.MaxValue, Insert = Inline - 1;
    private static uint Packed(int block) => 0x80000001 + (uint)block;
    private static void Word(byte[] bytes, int offset, uint word) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), word);

    private static byte[] Zone()
    {
        var prefix = new byte[0x44];
        Word(prefix, 8, 0x10B0);
        Word(prefix, 0x18, 88);
        Word(prefix, 0x2C, 2);
        Word(prefix, 0x30, Inline);
        foreach (int pool in new[] { 0x34, 0x3C })
        {
            Word(prefix, pool, 0x1A);
            Word(prefix, pool + 4, Inline);
        }

        var first = new byte[WaWWeaponDefinition.HeaderSize];
        var second = new byte[first.Length];
        foreach (int offset in new[] { 0, 0x54, 0x58, 0x184, 0x188, 0x638 }) Word(first, offset, Inline);
        foreach (int offset in new[] { 0xC, 0x10, 0x17C, 0x180 }) Word(first, offset, Insert);
        Word(second, 0, Inline);
        Word(second, 0xC, Packed(20));
        Word(second, 0x54, Packed(36));
        Word(second, 0x17C, Packed(44));
        Word(second, 0x184, Packed(60));
        Word(second, 0x638, Inline);

        var model = new byte[0xD4];
        var fx = new byte[0x24];
        var sound = new byte[4];
        foreach (var header in new[] { model, fx, sound }) Word(header, 0, Inline);
        // Block 4 starts with the 16-byte pool. Each alias/wrapper and its name use 8 bytes.
        byte[] zone = [.. prefix, .. first, .. "one\0"u8, .. model, .. ",m1\0"u8, .. model, .. ",m2\0"u8,
            .. "aaa\0bbb\0"u8, .. fx, .. ",f1\0"u8, .. fx, .. ",f2\0"u8, .. sound, .. "s01\0"u8,
            .. sound, .. "s02\0alt\0"u8, .. second, .. "two\0aux\0"u8];
        Word(zone, 0, (uint)zone.Length - 0x24);
        return zone;
    }

    private static byte[] Companion()
    {
        var prefix = new byte[0x54];
        Word(prefix, 8, 0x10B0);
        Word(prefix, 0x18, 58);
        Word(prefix, 0x2C, 4);
        Word(prefix, 0x30, Inline);
        uint[] types = [0x1A, 4, 0xB, 0xB];
        for (int i = 0; i < types.Length; i++)
        {
            Word(prefix, 0x34 + 8 * i, types[i]);
            Word(prefix, 0x38 + 8 * i, Inline);
        }
        var weapon = new byte[WaWWeaponDefinition.HeaderSize];
        foreach (int offset in new[] { 0, 0xC, 0x54, 0x17C }) Word(weapon, offset, Inline);
        Word(weapon, 0x154, 3);
        var model = new byte[0xD4];
        var fx = new byte[0x24];
        var animation = new byte[0x5C];
        var sound = new byte[0xC];
        foreach (var header in new[] { model, fx, animation, sound }) Word(header, 0, Inline);
        byte[] zone = [.. prefix, .. weapon, .. "new\0"u8, .. model, .. "m3\0ccc\0"u8, .. fx, .. "f3\0"u8,
            .. animation, .. "ccc\0"u8, .. sound, .. "s03\0"u8, .. sound, .. ",s4\0"u8];
        Word(zone, 0, (uint)zone.Length - 0x24);
        return zone;
    }

    [Fact]
    public void EditingThroughSecondWeaponChangesOnlyEarlierSharedTableBytes()
    {
        var prefix = Zone()[..0x44];
        var first = new byte[WaWWeaponDefinition.HeaderSize];
        var second = new byte[first.Length];
        Word(first, 0, Inline);
        Word(second, 0, Inline);
        Word(first, 0x270, Inline);
        Word(second, 0x270, Packed(20));
        var slots = new byte[31 * 4];
        Word(slots, 0, Inline);
        Word(slots, 4, Inline);
        byte[] zone = [.. prefix, .. first, .. "one\0"u8, .. slots,
            255, 255, 255, 255, .. "hit\0"u8, 255, 255, 255, 255, .. "tap\0"u8,
            .. second, .. "two\0"u8];
        Word(zone, 0, (uint)zone.Length - 0x24);
        Word(zone, 0x18, 164);
        var validation = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var weapons = refs!.AssetRanges;
        var editor = new WaWWeaponTableEditor(zone, weapons[1], weapons, validation);
        var field = editor.Fields[0];
        Assert.Equal(2, field.Uses.Count);
        Assert.True(field.WriteOffset < weapons[1].StartOffset);
        editor.Set(field.Offset, "tap");
        var expected = zone.ToArray();
        "tap"u8.CopyTo(expected.AsSpan(field.WriteOffset));
        WaWWeaponLinkEditor.Apply(zone, weapons[1], new Dictionary<int, string>(), null, editor, out _);
        Assert.Equal(expected, zone);
        Assert.All(Read(zone), weapon => Assert.Equal("tap", weapon.WeaponPreview!.BounceSounds[0]));
    }

    [Fact]
    public void CompanionChangesOnlyPrivateNamesAndSurvivesVerifiedSave()
    {
        using var dir = new TempDir();
        var zone = Zone();
        var original = zone.ToArray();
        var weapon = Read(zone)[0];
        string path = dir.Write("companion.zone", Companion());
        var source = WaWWeaponProvider.Load(path);
        var choices = source.Choices(zone, weapon);
        Assert.Equal(new[] { 0x10, 0x58, 0x180, 0x188, 0x638 }, choices.Keys.Order());
        var edits = choices.ToDictionary(p => p.Key, p => Assert.Single(p.Value));
        Assert.Equal("m3", edits[0x10]);
        Assert.Equal("ccc", edits[0x58]);
        Assert.Equal("f3", edits[0x180]);
        Assert.Equal("s03", edits[0x188]);
        Assert.Equal("new", edits[0x638]);
        var updated = WaWWeaponLinkEditor.Apply(zone, weapon, edits, edits.Keys.ToDictionary(k => k, _ => source));
        var after = updated.AssetRanges[0];
        Assert.Equal(weapon.EndOffset, after.EndOffset);
        Assert.Equal(original[..(weapon.StartOffset + WaWWeaponDefinition.HeaderSize)],
            zone[..(weapon.StartOffset + WaWWeaponDefinition.HeaderSize)]);
        Assert.Equal(original[weapon.EndOffset..], zone[weapon.EndOffset..]);
        Assert.True(zone.AsSpan().IndexOf(",m3\0"u8) >= 0);
        Assert.True(zone.AsSpan().IndexOf(",f3\0"u8) >= 0);
        var plan = new WaWPs3SavePlan(dir.Write("input.zone", original),
            WaWPs3Validator.VerifyStructure(original).Catalog, new Dictionary<int, byte[]>());
        plan.ExpectBytes(after.StartOffset, zone[after.StartOffset..after.EndOffset]);
        plan.ExpectWeaponLinks(after);
        foreach (int field in edits.Keys) plan.ExpectWeaponProvider(after.PoolOffset, field, path);
        string output = Path.Combine(dir.Path, "output.zone");
        string ff = Path.Combine(dir.Path, "output.ff");
        Assert.Equal(2, WaWPs3VerifiedSave.Save(zone, output, ff, plan));
        Assert.Equal(zone, File.ReadAllBytes(output));
        Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(zone, path, null, plan));
        Assert.Equal(Companion(), File.ReadAllBytes(path));
        File.WriteAllBytes(path, original);
        File.WriteAllBytes(ff, [1, 2, 3]);
        Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(zone, output, ff, plan));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(ff));
        File.Delete(path);
        Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(zone, output, ff, plan));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(ff));
    }

    [Theory]
    [InlineData(0x10, 32)]
    [InlineData(0x180, 56)]
    [InlineData(0x188, 72)]
    public void PackedUserOfNestedNameLocksItsOwner(int field, int nameBlock)
    {
        using var dir = new TempDir();
        var provider = WaWWeaponProvider.Load(dir.Write("companion.zone", Companion()));
        var zone = Zone();
        var weapons = Read(zone);
        Assert.Contains(field, provider.Choices(zone, weapons[0]).Keys);
        // Reuse just the name as the second weapon's mode string.
        Word(zone, weapons[1].StartOffset + 0xDC, Packed(nameBlock));
        Assert.DoesNotContain(field, provider.Choices(zone, weapons[0]).Keys);
    }

    [Theory]
    [InlineData(0x54, "ccc")]
    [InlineData(0x184, "s03")]
    [InlineData(0x17C, "f3")]
    [InlineData(0xC, "m3")]
    [InlineData(0x188, "ccc")]
    [InlineData(0x188, "s4")]
    [InlineData(0x58, "longer")]
    public void InvalidCompanionLinkRollsBackScalar(int field, string name)
    {
        using var dir = new TempDir();
        var source = WaWWeaponProvider.Load(dir.Write("companion.zone", Companion()));
        var zone = Zone();
        var original = zone.ToArray();
        Assert.Throws<InvalidDataException>(() => WaWWeaponLinkEditor.Apply(zone, Read(zone)[0],
            new Dictionary<int, string> { [field] = name, [0x420] = "42" },
            new Dictionary<int, WaWWeaponProvider> { [field] = source }));
        Assert.Equal(original, zone);
    }

    private static IReadOnlyList<WaWAssetRange> Read(byte[] zone)
    {
        var result = WaWPs3Validator.VerifyStructure(zone, out var references);
        Assert.Empty(result.Issues);
        return references!.AssetRanges;
    }

    [Fact]
    public void ReassignmentsAndScalarPersistAcrossFastFileSave()
    {
        using var dir = new TempDir();
        var zone = Zone();
        var weapons = Read(zone);
        var first = weapons[0];
        var second = weapons[1];
        var plan = new WaWPs3SavePlan(dir.Write("original.zone", zone),
            WaWPs3Validator.VerifyStructure(zone).Catalog, new Dictionary<int, byte[]>());
        var original = zone[..second.StartOffset];
        var edits = new Dictionary<int, string>
        {
            [0xC] = "m2", [0x54] = "bbb", [0x17C] = "f2", [0x184] = "s02", [0x638] = "alt", [0x420] = "72"
        };
        var references = WaWWeaponLinkEditor.Apply(zone, second, edits);
        var changed = references.AssetRanges[1];
        var dependencies = WaWAssetDependencies.Read(references).ExternalReferences
            .Where(d => d.SourceAssetIndex == 1).Select(d => d.Target.Name).ToArray();
        Assert.Contains("s02", dependencies);
        Assert.DoesNotContain("s01", dependencies);
        Assert.Contains("alt", dependencies);
        Assert.Equal(original, zone[..second.StartOffset]);
        Assert.Equal(first.EndOffset, changed.StartOffset);
        Assert.Equal(second.EndOffset, changed.EndOffset);
        var header = WaWWeaponDefinition.Header(zone, changed);
        Assert.Equal(Packed(28), BinaryPrimitives.ReadUInt32BigEndian(header[0xC..]));
        Assert.Equal(Packed(40), BinaryPrimitives.ReadUInt32BigEndian(header[0x54..]));
        Assert.Equal(Packed(52), BinaryPrimitives.ReadUInt32BigEndian(header[0x17C..]));
        Assert.Equal(Packed(68), BinaryPrimitives.ReadUInt32BigEndian(header[0x184..]));
        Assert.Equal(Inline, BinaryPrimitives.ReadUInt32BigEndian(header[0x638..]));
        plan.ExpectBytes(second.StartOffset, zone[second.StartOffset..]);
        plan.ExpectWeaponLinks(changed);
        string ff = Path.Combine(dir.Path, "copy.ff");
        Assert.Equal(2, WaWPs3VerifiedSave.Save(zone, Path.Combine(dir.Path, "copy.zone"), ff, plan));
        string extracted = Path.Combine(dir.Path, "extracted.zone");
        FastFileProcessor.Decompress(ff, extracted);
        byte[] reopened = File.ReadAllBytes(extracted);
        Assert.Equal(zone, reopened);
        var saved = Read(reopened)[1];
        foreach (var link in saved.WeaponPreview!.Links())
            Assert.Equal(edits[link.HeaderOffset!.Value], link.Name);
        Assert.Equal(72, WaWWeaponDefinition.Field(0x420).ReadBits(WaWWeaponDefinition.Header(reopened, saved)));
    }

    [Fact]
    public void SharedNamesAndEmbeddedBodiesAreLocked()
    {
        var zone = Zone();
        var ranges = Read(zone);
        var options = WaWWeaponLinkEditor.Choices(zone, ranges[0], ranges);
        Assert.DoesNotContain(0x54, options.Keys);
        Assert.Contains("aaa", options[0x58]);
        Assert.DoesNotContain(0xC, options.Keys);
        Assert.DoesNotContain(0x17C, options.Keys);
        Assert.DoesNotContain(0x184, options.Keys);
        Assert.DoesNotContain("two", WaWWeaponLinkEditor.Choices(zone, ranges[1], ranges)[0x638]);
    }

    [Theory]
    [InlineData(0, 0x54, "bbb")]
    [InlineData(0, 0xC, "m2")]
    [InlineData(1, 0x184, "bbb")]
    [InlineData(1, 0x17C, "m1")]
    [InlineData(1, 0x638, "two")]
    [InlineData(1, 0x638, "external")]
    [InlineData(1, 0x58, "aaa")]
    public void InvalidTargetRollsBackEntireBatch(int index, int offset, string name)
    {
        var zone = Zone();
        var original = zone.ToArray();
        var weapon = Read(zone)[index];
        var changes = new Dictionary<int, string> { [0x420] = "42", [offset] = name };
        Assert.Throws<InvalidDataException>(() => WaWWeaponLinkEditor.Apply(zone, weapon, changes));
        Assert.Equal(original, zone);
    }

    [Fact]
    public void StaleSelectionCannotOverwriteAReassignedWeapon()
    {
        var zone = Zone();
        var weapon = Read(zone)[1];
        WaWWeaponLinkEditor.Apply(zone, weapon, new Dictionary<int, string> { [0x638] = "alt" });
        var updated = zone.ToArray();
        Assert.Throws<InvalidDataException>(() =>
            WaWWeaponLinkEditor.Apply(zone, weapon, new Dictionary<int, string> { [0x54] = "bbb" }));
        Assert.Equal(updated, zone);
    }

    [Fact]
    public void ReopenRejectsWrongTargetEvenWhenExpectedBytesMatch()
    {
        using var dir = new TempDir();
        var zone = Zone();
        var original = Read(zone)[1];
        var plan = new WaWPs3SavePlan(dir.Write("input.zone", zone),
            WaWPs3Validator.VerifyStructure(zone).Catalog, new Dictionary<int, byte[]>());
        plan.ExpectWeaponLinks(original);
        Word(zone, original.StartOffset + 0x184, Packed(68));
        plan.ExpectBytes(original.StartOffset, zone[original.StartOffset..]);
        var destination = dir.Write("preserve.zone", [1, 2, 3]);
        var error = Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(zone, destination, null, plan));
        Assert.Contains("s01", error.Message);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(destination));
    }
}
