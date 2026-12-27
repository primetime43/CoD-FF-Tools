using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWAssetEditingTests
{
    [Fact]
    public void FrameRateUpdatesFrequencyAndPreservesEventPosition()
    {
        var header = new byte[0x5C];
        Word(header, 0, uint.MaxValue);
        header[0x0F] = 20;
        header[0x1E] = 1;
        Word(header, 0x2C, BitConverter.SingleToUInt32Bits(30));
        Word(header, 0x30, BitConverter.SingleToUInt32Bits(1.5f));
        Word(header, 0x54, uint.MaxValue);
        byte[] zone = SingleAsset(CoD5AssetTypePS3.xanim, [.. header, .. "ani\0"u8, 0, 0, 0, 0, 0x3F, 0, 0, 0], 20);
        var asset = Assert.Single(Read(zone).AssetRanges);
        Assert.False(WaWValueEditor.CanEditTiming(asset with { Animation = asset.Animation! with { FrameCount = 0 } }));
        Assert.False(WaWValueEditor.CanEditTiming(asset with { Animation = asset.Animation! with { Frequency = 1 } }));
        Assert.Throws<InvalidDataException>(() => WaWValueEditor.SetFrameRate(zone, asset, 0));
        Assert.Throws<InvalidDataException>(() => WaWValueEditor.SetFrameRate(zone, asset, float.PositiveInfinity));
        var edit = WaWValueEditor.SetFrameRate(zone, asset, 25);
        var clip = Assert.Single(edit.References.AssetRanges).Animation!;
        Assert.Equal(25, clip.FrameRate);
        Assert.Equal(1.25f, clip.Frequency);
        Assert.Equal(0.8, clip.Duration);
        Assert.Equal(0.5f, Assert.Single(clip.Notifies).NormalizedTime);
        Assert.Throws<InvalidDataException>(() => WaWValueEditor.SetFrameRate(zone, asset, 24));
        Assert.Equal(25, Read(zone).AssetRanges[0].Animation!.FrameRate);
    }

    [Fact]
    public void ConstraintChangesOnlyActiveSlotAndPreservesScale()
    {
        var header = new byte[0x988];
        Word(header, 0, uint.MaxValue);
        Word(header, 4, 1);
        Word(header, 8 + 0x74, BitConverter.SingleToUInt32Bits(3));
        byte[] zone = SingleAsset(CoD5AssetTypePS3.physconstraints, [.. header, .. "hinges\0"u8], 15);
        byte[] original = zone.ToArray();
        var definition = Assert.IsType<WaWPhysicsConstraints>(Assert.Single(Read(zone).AssetRanges).TopLevelPhysics);
        WaWValueEdit Change(int index, float distance, float maxAngle) =>
            WaWValueEditor.SetConstraint(zone, definition, index, distance, 0.5f, 2, 1, -5, maxAngle);
        Assert.Throws<InvalidDataException>(() => Change(1, 1, 5));
        Assert.Throws<InvalidDataException>(() => Change(0, 1, -6));
        Assert.Throws<InvalidDataException>(() => Change(0, float.NaN, 5));
        Assert.Throws<InvalidDataException>(() => Change(0, -1, 5));
        Assert.Equal(original, zone);
        Word(zone, definition.Slots[0].Offset + 0x0C, 2); // Endpoint changed while the dialog was open.
        Assert.Throws<InvalidDataException>(() => Change(0, 1, 5));
        Word(zone, definition.Slots[0].Offset + 0x0C, 0);
        var edit = Change(0, 1, 5);
        var slot = Assert.IsType<WaWPhysicsConstraints>(edit.References.AssetRanges[0].TopLevelPhysics).Slots[0];
        Assert.Equal((1f, 0.5f, 2f, 1f, -5f, 5f),
            (slot.Distance, slot.Damping, slot.Power, slot.SpinScale, slot.MinimumAngle, slot.MaximumAngle));
        Assert.Equal(new Vector3(3, 0, 0), slot.Scale);
        Assert.Equal(original[(slot.Offset + 0x8C)..], zone[(slot.Offset + 0x8C)..]);
        Assert.Throws<InvalidDataException>(() => Change(0, 2, 5));
    }

    [Fact]
    public void SharedShaderLiteralRoundTripsThroughBothBindings()
    {
        var set = new byte[0xD4];
        Word(set, 0, uint.MaxValue);
        Word(set, 8, uint.MaxValue);
        var technique = new byte[8 + 0x18];
        technique[7] = 1;
        technique[8 + 0x0E] = 2;
        Word(technique, 8 + 0x14, uint.MaxValue);
        var args = new byte[32];
        Word(args, 0, 0x00070009);
        Word(args, 4, uint.MaxValue);
        Word(args, 8, 0x0001000A);
        Word(args, 12, 0x8000003D); // Block 4 offset 60, immediately after the two bindings.
        Word(args, 16, BitConverter.SingleToUInt32Bits(1.5f));
        byte[] zone = SingleAsset(CoD5AssetTypePS3.techset, [.. set, .. "set\0"u8, .. technique, .. args], 76);
        using var dir = new TempDir();
        var plan = new WaWPs3SavePlan(dir.Write("original.zone", zone), WaWPs3Validator.VerifyStructure(zone).Catalog,
            new Dictionary<int, byte[]>());
        var bindings = Read(zone).TechSets[0].Techniques[0].Passes[0].Arguments;
        var value = new Vector4(2, -1, 3, 0.5f);
        Assert.Throws<InvalidDataException>(() => WaWValueEditor.SetShaderLiteral(zone, bindings[1] with { LiteralOffset = 0 }, value));
        Assert.Throws<InvalidDataException>(() => WaWValueEditor.SetShaderLiteral(zone, bindings[1], new Vector4(float.NaN)));
        var edit = WaWValueEditor.SetShaderLiteral(zone, bindings[1], value);
        Assert.Equal((zone.Length - 16, 16), (edit.Offset, edit.Size));
        Assert.Throws<InvalidDataException>(() => WaWValueEditor.SetShaderLiteral(zone, bindings[0], Vector4.Zero));
        plan.ExpectBytes(edit.Offset, zone.AsSpan(edit.Offset, edit.Size));
        string output = Path.Combine(dir.Path, "result.ff");
        WaWPs3VerifiedSave.Save(zone, Path.Combine(dir.Path, "result.zone"), output, plan);
        string reopened = Path.Combine(dir.Path, "reopened.zone");
        FastFileProcessor.Decompress(output, reopened);
        var saved = Read(File.ReadAllBytes(reopened)).TechSets[0].Techniques[0].Passes[0].Arguments;
        Assert.Equal(2, saved.Count);
        Assert.All(saved, binding => Assert.Equal(value, binding.Literal));
    }

    private static WaWStringReferences Read(byte[] zone)
    {
        var result = WaWPs3Validator.VerifyStructure(zone, out var refs);
        Assert.DoesNotContain(result.Issues, issue => issue.Severity != WaWValidationSeverity.Warning);
        return refs!;
    }

    private static byte[] SingleAsset(CoD5AssetTypePS3 type, byte[] body, uint blockSize)
    {
        byte[] zone = [.. new byte[0x3C], .. body];
        Word(zone, 0, (uint)zone.Length - 36);
        Word(zone, 8, 0x10B0);
        Word(zone, 0x18, blockSize);
        Word(zone, 0x2C, 1);
        Word(zone, 0x30, uint.MaxValue);
        Word(zone, 0x34, (uint)type);
        Word(zone, 0x38, uint.MaxValue);
        return zone;
    }

    private static void Word(byte[] bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
}
