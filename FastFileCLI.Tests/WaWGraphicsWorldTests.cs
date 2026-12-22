using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWGraphicsWorldTests
{
    [Fact]
    public void DrawSurfacesUseBatchRelativeIndicesAndTheBatchLayerStrideForBothUvSets()
    {
        byte[] prefix = new byte[0x3C];
        Word(prefix, 0x18, 0x1000);
        Word(prefix, 0x2C, 1);
        Word(prefix, 0x30, uint.MaxValue);
        Word(prefix, 0x34, (uint)CoD5AssetTypePS3.gfx_map);
        Word(prefix, 0x38, uint.MaxValue);

        byte[] world = new byte[0x330];
        foreach (int offset in new[] { 4, 0x14, 0x40, 0x50, 0x134, 0x2B8 })
            Word(world, offset, uint.MaxValue);
        Word(world, 0x10, 6);
        Word(world, 0x20, 2);
        Word(world, 0x3C, 6);
        Word(world, 0x4C, 3 * (28 + 36));
        Word(world, 0x130, 1);

        byte[] imagePointers = new byte[8];
        Word(imagePointers, 0, uint.MaxValue);
        Word(imagePointers, 4, uint.MaxValue);
        byte[] primary = ImageHeader(0x81, 0x01A9FF, 4, 4);
        byte[] secondary = ImageHeader(0x85, 0x01AAE4, 2, 8);
        byte[] lighting = new byte[128];
        Word(lighting, 4, 0x11142028);
        Word(lighting, 20, 0x221A30F0);

        byte[] positions = new byte[6 * 16];
        Float(positions, 4 * 16, 4);
        byte[] layers = new byte[3 * (28 + 36)];
        Float(layers, 28 + 4, 0.25f);
        Float(layers, 28 + 8, 0.5f);
        Float(layers, 28 + 0x0C, 0.75f);
        Float(layers, 28 + 0x10, 0.25f);
        Float(layers, 3 * 28 + 36 + 4, 2.5f);
        Float(layers, 3 * 28 + 36 + 8, 1.5f);
        Float(layers, 3 * 28 + 36 + 0x0C, 0.125f);
        Float(layers, 3 * 28 + 36 + 0x10, 0.875f);
        byte[] surfaces = new byte[2 * 0x38];
        Word(surfaces, 0x0C, 0x00030001);
        Word(surfaces, 0x38, 3 * 28);
        Word(surfaces, 0x38 + 4, 3);
        Word(surfaces, 0x38 + 0x0C, 0x00030001);
        Word(surfaces, 0x38 + 0x10, 3);
        surfaces[0x38 + 0x1C] = 0x1F;
        byte[] zone = [.. prefix, .. world, .. "sample_world\0"u8,
            0, 0, 0, 1, 0, 2, 0, 0, 0, 1, 0, 2, .. imagePointers,
            .. primary, .. "*lightmap0_primary\0"u8, .. new byte[128],
            .. secondary, .. "*lightmap0_secondary\0"u8, .. lighting, .. positions, .. layers, .. surfaces];

        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        Assert.Equal(zone.Length, range.EndOffset);
        var mesh = Assert.IsType<WaWWorldMesh>(range.GraphicsWorld!.ReadMesh(zone));
        Assert.Equal(2, mesh.SurfaceCount);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, mesh.Indices);
        Assert.Equal(new Vector3(4, 0, 0), mesh.Positions[4]);
        Assert.Equal(new Vector2(0.25f, 0.5f), mesh.Coordinates[1]);
        Assert.Equal(new Vector2(2.5f, 1.5f), mesh.Coordinates[4]);
        Assert.Equal(new Vector2(0.75f, 0.25f), mesh.LightmapCoordinates[1]);
        Assert.Equal(new Vector2(0.125f, 0.875f), mesh.LightmapCoordinates[4]);
        Assert.Equal(new[] { 0, -1 }, mesh.LightmapIndices);
        var atlas = Assert.Single(range.GraphicsWorld.Lightmaps);
        Assert.Equal("*lightmap0_primary", atlas.Primary?.Name);
        Assert.Equal("*lightmap0_secondary", atlas.Secondary?.Name);
        var preview = Assert.IsType<WaWModelTexture>(atlas.DecodePreview(zone));
        Assert.Equal(unchecked((int)0xFF2E50FF), preview.Sample(mesh.LightmapCoordinates[1]));
    }

    [Fact]
    public void PlacedModelUsesSignedPackedAxesAndUniformScale()
    {
        byte[] instance = new byte[0x3C];
        Float(instance, 4, 10);
        Float(instance, 8, 20);
        Float(instance, 0x0C, 30);
        Word(instance, 0x10, 1023 << 11);
        Word(instance, 0x14, 0x401);
        Word(instance, 0x18, 511 << 22);
        Float(instance, 0x1C, 2);

        var model = new WaWWorldModel(0, null);
        Assert.True(model.TryReadTransform(instance, out var transform));
        Assert.Equal(new Vector3(6, 22, 36), Vector3.Transform(new Vector3(1, 2, 3), transform));
        Assert.False(model.TryReadTransform(instance.AsSpan(0, 0x20), out _));
    }

    private static void Word(byte[] buffer, int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset), value);
    private static void Float(byte[] buffer, int offset, float value) => BinaryPrimitives.WriteSingleBigEndian(buffer.AsSpan(offset), value);

    private static byte[] ImageHeader(byte format, uint remap, byte width, uint pitch)
    {
        byte[] image = new byte[0x34];
        image[4] = format;
        image[5] = 1;
        image[0x0D] = width;
        image[0x0F] = 4;
        image[0x11] = 1;
        Word(image, 8, remap);
        Word(image, 0x14, pitch);
        Word(image, 0x2C, uint.MaxValue);
        Word(image, 0x30, uint.MaxValue);
        return image;
    }
}
