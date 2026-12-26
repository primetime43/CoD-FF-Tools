using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWModelTests
{
    [Fact]
    public void EmptyRootNamePreservesTheSerializedSlotAndDiffersFromAnUnresolvedName()
    {
        byte[] prefix = new byte[0x38];
        Word(prefix, 0x18, 0x400);
        Word(prefix, 0x24, 1);
        Word(prefix, 0x28, uint.MaxValue);
        Word(prefix, 0x2C, 1);
        Word(prefix, 0x30, uint.MaxValue);
        Word(prefix, 0x34, uint.MaxValue);
        byte[] record = new byte[8];
        Word(record, 0, (uint)CoD5AssetTypePS3.xmodel);
        Word(record, 4, uint.MaxValue);
        byte[] header = new byte[0xD4];
        Word(header, 0, uint.MaxValue);
        header[4] = header[5] = 1;
        Word(header, 8, uint.MaxValue);
        byte[] zone = [.. prefix, 0, .. record, .. header, .. "static_model\0"u8, 0, 0];
        Word(zone, 0, (uint)zone.Length - 0x24);
        var refs = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
        var model = Assert.Single(refs.AssetRanges).Model!;
        var bone = Assert.Single(model.ReadBones(zone));
        Assert.Equal((ushort)0, bone.ScriptStringId);
        Assert.Equal("", bone.Name);
        Assert.Equal("Unnamed root", bone.GetDisplayName(model.RootCount));
        var unresolved = Assert.Single(model.ReadBones(zone, []));
        Assert.Null(unresolved.Name);
        Assert.Equal("Unavailable", unresolved.GetDisplayName(model.RootCount));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReaderUsesVerifiedSurfaceBuffersMaterialSlotsAndBoneParents(bool grayscaleWithAlpha)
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
        Word(surface, 0x24, uint.MaxValue);
        byte[] shared = (byte[])surface.Clone();
        Word(shared, 8, 0x80000171);
        Word(shared, 0x18, 0x80000111);
        Word(shared, 0x24, 0x80000141);

        byte[] positions = new byte[0x30];
        Float(positions, 0x10, 1);
        Float(positions, 0x24, 1);
        byte[] vertexData = new byte[0x30];
        Word(vertexData, 4, 0x34003800); // U 0.25, V 0.5
        byte[] materialPointers = new byte[8];
        Word(materialPointers, 0, uint.MaxValue);
        Word(materialPointers, 4, 0x80000179);
        byte[] material = new byte[0xD0];
        Word(material, 0, uint.MaxValue);
        material[0x4B] = 1;
        Word(material, 0xC0, uint.MaxValue);
        byte[] texture = new byte[0x10];
        texture[7] = 2;
        Word(texture, 0x0C, uint.MaxValue);
        byte[] image = new byte[0x34];
        image[4] = grayscaleWithAlpha ? (byte)0x8B : (byte)0x86;
        image[5] = 1;
        image[6] = 2;
        Word(image, 8, grayscaleWithAlpha ? 0x01AAFEu : 0x01AAE4u);
        Word(image, 0x0C, 0x00040004);
        image[0x11] = 1;
        image[0x2B] = 1;
        Word(image, 0x2C, uint.MaxValue);
        Word(image, 0x30, uint.MaxValue);
        byte[] pixels = new byte[128];
        if (grayscaleWithAlpha)
        {
            for (int offset = 0; offset < 32; offset += 2)
            {
                pixels[offset] = 0x80;
                pixels[offset + 1] = 0x40;
            }
        }
        else
            pixels[1] = 0xF8;
        byte[] zone = [.. prefix, .. "root\0child\0"u8, .. asset, .. header, .. "sample_model\0"u8,
            0, 0, 0, 1, 1, .. pose, .. surface, .. shared, .. positions, .. vertexData, 0, 0, 0, 1, 0, 2,
            .. materialPointers, .. material, .. "m/sample\0"u8, .. texture, .. image, .. "sample_c\0"u8, .. pixels];
        Word(zone, 0, (uint)zone.Length - 0x24);
        Word(zone, 0x14, (uint)pixels.Length);
        Word(zone, 0x18, 0x1A5);

        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        Assert.Equal(zone.Length - pixels.Length, range.EndOffset);
        var model = Assert.IsType<WaWModel>(range.Model);
        Assert.Equal(new[] { new WaWModelLod(0, 500, 0, 1), new WaWModelLod(1, 1000, 1, 1) }, model.Lods);
        Assert.Equal(model.Surfaces[0], model.Surfaces[1]);
        Assert.True(model.Surfaces[1].TryReadMesh(zone, out var vertices, out var indices));
        Assert.Equal(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, vertices);
        Assert.Equal(new ushort[] { 0, 1, 2 }, indices);
        Assert.All(model.Materials, material => Assert.Equal("m/sample", material.Name));
        Assert.True(model.Surfaces[1].TryReadTextureCoordinates(zone, out var coordinates));
        Assert.Equal(new Vector2(0.25f, 0.5f), coordinates[0]);
        var colorImage = Assert.IsType<WaWModelImage>(model.Materials[1].ColorImage);
        Assert.Null(range.Image);
        Assert.Same(colorImage, Assert.Single(range.Images!));
        Assert.Same(colorImage, model.Materials[0].ColorImage);
        Assert.Equal("sample_c", colorImage.Name);
        Assert.Equal(range.EndOffset, colorImage.FileOffset);
        var colorMap = Assert.IsType<WaWModelTexture>(colorImage.DecodeBaseMip(zone));
        Assert.Equal(unchecked((int)(grayscaleWithAlpha ? 0x80404040 : 0xFFFF0000)),
            colorMap.Sample(coordinates[0]));
        Assert.Equal(new WaWModelBone(1, 0, 1, "child", new Vector3(2, 0, 5)), model.ReadBones(zone)[1]);

        var incomplete = Assert.Single(WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true).AssetRanges);
        Assert.Equal(-1, incomplete.Model!.Materials[0].ColorImage!.FileOffset);
    }

    private static void Word(byte[] buffer, int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset), value);
    private static void Float(byte[] buffer, int offset, float value) => BinaryPrimitives.WriteSingleBigEndian(buffer.AsSpan(offset), value);
}
