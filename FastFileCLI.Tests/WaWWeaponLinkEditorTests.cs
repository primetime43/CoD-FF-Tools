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
