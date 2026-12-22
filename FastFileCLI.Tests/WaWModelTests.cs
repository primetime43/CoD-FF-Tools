using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWModelTests
{
    [Fact]
    public void ReaderUsesVerifiedSurfaceBuffersMaterialSlotsAndBoneParents()
    {
        byte[] prefix = new byte[0x3C];
        Word(prefix, 0x18, 0x400);
        Word(prefix, 0x24, 2);
        Word(prefix, 0x28, uint.MaxValue);
        Word(prefix, 0x2C, 1);
        Word(prefix, 0x30, uint.MaxValue);
        Word(prefix, 0x34, uint.MaxValue);
        Word(prefix, 0x38, uint.MaxValue);
        byte[] asset = new byte[8];
        Word(asset, 0, (uint)CoD5AssetTypePS3.xmodel);
        Word(asset, 4, uint.MaxValue);

        byte[] header = new byte[0xD4];
        foreach (int offset in new[] { 0, 8, 0x0C, 0x1C, 0x20, 0x24 })
            Word(header, offset, uint.MaxValue);
        header[4] = 2;
        header[5] = 1;
        header[6] = 2;
        Float(header, 0x28, 500);
        Word(header, 0x2C, 0x00010000);
        Float(header, 0x40, 1000);
        Word(header, 0x44, 0x00010001);

        byte[] pose = new byte[0x40];
        Float(pose, 0x30, 2);
        Float(pose, 0x38, 5);
        byte[] surface = new byte[0x50];
        Word(surface, 0, 3);
        Word(surface, 4, 0x00010000);
        Word(surface, 8, uint.MaxValue);
        Word(surface, 0x18, uint.MaxValue);
        byte[] shared = (byte[])surface.Clone();
        Word(shared, 8, 0x80000141);
        Word(shared, 0x18, 0x80000111);

        byte[] positions = new byte[0x30];
        Float(positions, 0x10, 1);
        Float(positions, 0x24, 1);
        byte[] materialPointers = new byte[8];
        Word(materialPointers, 0, uint.MaxValue);
        Word(materialPointers, 4, 0x80000149);
        byte[] material = new byte[0xD0];
        Word(material, 0, uint.MaxValue);
        byte[] zone = [.. prefix, .. "root\0child\0"u8, .. asset, .. header, .. "sample_model\0"u8,
            0, 0, 0, 1, 1, .. pose, .. surface, .. shared, .. positions, 0, 0, 0, 1, 0, 2,
            .. materialPointers, .. material, .. "m/sample\0"u8];

        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        Assert.Equal(zone.Length, range.EndOffset);
        var model = Assert.IsType<WaWModel>(range.Model);
        Assert.Equal(new[] { new WaWModelLod(0, 500, 0, 1), new WaWModelLod(1, 1000, 1, 1) }, model.Lods);
        Assert.Equal(model.Surfaces[0], model.Surfaces[1]);
        Assert.True(model.Surfaces[1].TryReadMesh(zone, out var vertices, out var indices));
        Assert.Equal(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, vertices);
        Assert.Equal(new ushort[] { 0, 1, 2 }, indices);
        Assert.All(model.Materials, material => Assert.Equal("m/sample", material.Name));
        Assert.Equal(new WaWModelBone(1, 0, 1, "child", new Vector3(2, 0, 5)), model.ReadBones(zone)[1]);
    }

    private static void Word(byte[] buffer, int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset), value);
    private static void Float(byte[] buffer, int offset, float value) => BinaryPrimitives.WriteSingleBigEndian(buffer.AsSpan(offset), value);
}
