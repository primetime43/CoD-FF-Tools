using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWGraphicsWorldTests
{
    [Fact]
    public void DrawSurfacesUseBatchRelativeIndicesAndTheBatchLayerStride()
    {
        byte[] prefix = new byte[0x3C];
        Word(prefix, 0x18, 0x1000);
        Word(prefix, 0x2C, 1);
        Word(prefix, 0x30, uint.MaxValue);
        Word(prefix, 0x34, (uint)CoD5AssetTypePS3.gfx_map);
        Word(prefix, 0x38, uint.MaxValue);

        byte[] world = new byte[0x330];
        foreach (int offset in new[] { 4, 0x14, 0x40, 0x50, 0x2B8 })
            Word(world, offset, uint.MaxValue);
        Word(world, 0x10, 6);
        Word(world, 0x20, 2);
        Word(world, 0x3C, 6);
        Word(world, 0x4C, 3 * (28 + 36));

        byte[] positions = new byte[6 * 16];
        Float(positions, 4 * 16, 4);
        byte[] layers = new byte[3 * (28 + 36)];
        Float(layers, 28 + 4, 0.25f);
        Float(layers, 28 + 8, 0.5f);
        Float(layers, 3 * 28 + 36 + 4, 2.5f);
        Float(layers, 3 * 28 + 36 + 8, 1.5f);
        byte[] surfaces = new byte[2 * 0x38];
        Word(surfaces, 0x0C, 0x00030001);
        Word(surfaces, 0x38, 3 * 28);
        Word(surfaces, 0x38 + 4, 3);
        Word(surfaces, 0x38 + 0x0C, 0x00030001);
        Word(surfaces, 0x38 + 0x10, 3);
        byte[] zone = [.. prefix, .. world, .. "sample_world\0"u8,
            0, 0, 0, 1, 0, 2, 0, 0, 0, 1, 0, 2, .. positions, .. layers, .. surfaces];

        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        Assert.Equal(zone.Length, range.EndOffset);
        var mesh = Assert.IsType<WaWWorldMesh>(range.GraphicsWorld!.ReadMesh(zone));
        Assert.Equal(2, mesh.SurfaceCount);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, mesh.Indices);
        Assert.Equal(new Vector3(4, 0, 0), mesh.Positions[4]);
        Assert.Equal(new Vector2(0.25f, 0.5f), mesh.Coordinates[1]);
        Assert.Equal(new Vector2(2.5f, 1.5f), mesh.Coordinates[4]);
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
}
