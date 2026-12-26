using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWPhysicsTests
{
    [Fact]
    public void ReadsPhysicsSettingsAndResolvesSharedTextForTopLevelAndInlineAssets()
    {
        var prefix = new byte[0x4C];
        Word(prefix, 0x18, 0x4000);
        Word(prefix, 0x2C, 3);
        Word(prefix, 0x30, uint.MaxValue);
        PoolEntry(prefix, 0x34, CoD5AssetTypePS3.physpreset);
        PoolEntry(prefix, 0x3C, CoD5AssetTypePS3.physconstraints);
        PoolEntry(prefix, 0x44, CoD5AssetTypePS3.xmodel);

        var preset = new byte[0x30];
        Word(preset, 0, uint.MaxValue);
        Word(preset, 8, BitConverter.SingleToUInt32Bits(0.25f));
        Word(preset, 0x1C, uint.MaxValue);
        Word(preset, 0x28, 1);
        Word(preset, 0x2C, BitConverter.SingleToUInt32Bits(1.5f));

        const uint sharedSound = 0x8000001F; // 24 pool bytes, six name bytes, then bias of one.
        const uint unresolvedMaterial = 0x80100001;
        var constraints = new byte[0x988];
        Word(constraints, 0, uint.MaxValue);
        Word(constraints, 4, 1);
        Word(constraints, 8 + 4, 8);
        Word(constraints, 8 + 12, uint.MaxValue);
        Word(constraints, 8 + 0x28, BitConverter.SingleToUInt32Bits(-1.25f));
        Word(constraints, 8 + 0x6C, BitConverter.SingleToUInt32Bits(.5f));
        Word(constraints, 8 + 0x88, BitConverter.SingleToUInt32Bits(35));
        Word(constraints, 8 + 0x94, 8);
        BinaryPrimitives.WriteUInt16BigEndian(constraints.AsSpan(8 + 0x10), 7);
        Word(constraints, 8 + 0x14, uint.MaxValue);
        Word(constraints, 8 + 0x24, sharedSound);
        Word(constraints, 8 + 0x60, unchecked((uint)-15));
        Word(constraints, 8 + 0x64, 150);
        Word(constraints, 8 + 0x8C, unresolvedMaterial);
        Word(constraints, 8 + 15 * 0x98 + 0x24, uint.MaxValue);

        var model = new byte[0xD4];
        Word(model, 0, uint.MaxValue);
        Word(model, 0xC4, uint.MaxValue);
        byte[] topLevelPreset = [.. preset, .. "heavy\0physics_metal\0"u8];
        Word(preset, 0x1C, sharedSound);
        byte[] zone = [.. prefix, .. topLevelPreset, .. constraints, .. "hinges\0chassis\0unused\0"u8,
            .. model, .. "prop\0"u8, .. preset, .. "nested\0"u8];
        var result = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);

        Assert.Equal(3, result.VerifiedAssetCount);
        Assert.Equal(zone.Length, result.VerifiedEndOffset);
        var main = Assert.IsType<WaWPhysicsPreset>(result.AssetRanges[0].TopLevelPhysics);
        Assert.Equal("heavy", main.Name.Value);
        Assert.Equal(0.25f, main.Mass);
        Assert.Equal(1.5f, main.GravityScale);
        Assert.Equal(1u, main.FlagsWord);
        Assert.True(main.CanFloat);
        Assert.Equal("physics_metal", main.SoundAliasPrefix.Value);

        var definition = Assert.IsType<WaWPhysicsConstraints>(result.AssetRanges[1].TopLevelPhysics);
        Assert.Equal(1u, definition.DeclaredCount);
        Assert.Equal(16, definition.Slots.Count);
        Assert.Equal(8, definition.Slots[0].Type);
        Assert.Equal(-1, definition.Slots[0].First.TargetIndex);
        Assert.Equal(-1.25f, definition.Slots[0].AttachmentOffset.X);
        Assert.Equal(.5f, definition.Slots[0].Damping);
        Assert.Equal(35, definition.Slots[0].MaximumAngle);
        Assert.Equal(8, definition.Slots[0].RopeIndex);
        Assert.Equal(7, definition.Slots[0].First.TagId);
        Assert.Equal("chassis", definition.Slots[0].First.Name.Value);
        Assert.Equal("physics_metal", definition.Slots[0].Second.Name.Value);
        Assert.Equal(-15, definition.Slots[0].MinimumHealth);
        Assert.Equal(unresolvedMaterial, definition.Slots[0].Material.Pointer);
        Assert.Equal("unused", definition.Slots[15].Second.Name.Value);

        var owner = result.AssetRanges[2];
        Assert.Null(owner.TopLevelPhysics);
        var nested = Assert.IsType<WaWPhysicsPreset>(Assert.Single(owner.PhysicsAssets!));
        Assert.Equal("nested", nested.Name.Value);
        Assert.Equal("physics_metal", nested.SoundAliasPrefix.Value);
        Assert.InRange(nested.Offset, owner.StartOffset + 1, owner.EndOffset - 1);

        var truncated = WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true);
        Assert.Equal(2, truncated.VerifiedAssetCount);
        Assert.Equal(owner.StartOffset, truncated.VerifiedEndOffset);
    }

    private static void PoolEntry(byte[] data, int offset, CoD5AssetTypePS3 type)
    {
        Word(data, offset, (uint)type);
        Word(data, offset + 4, uint.MaxValue);
    }

    private static void Word(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
