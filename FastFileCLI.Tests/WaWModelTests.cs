using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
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

    private static byte[] TexturedModelZone(bool grayscaleWithAlpha)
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
        return zone;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReaderUsesVerifiedSurfaceBuffersMaterialSlotsAndBoneParents(bool grayscaleWithAlpha)
    {
        var zone = TexturedModelZone(grayscaleWithAlpha);
        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        Assert.Equal(zone.Length - BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(0x14)), range.EndOffset);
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

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 1)]
    public void ModelGlb_ExportsSelectedSurfacesWithSharedTextureAndNoInventedRig(int first, int count)
    {
        byte[] zone = TexturedModelZone(false);
        var model = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges).Model!;
        var mesh = new WaWModelMesh(model, zone, first, count);
        Assert.True(mesh.CanExport);
        Assert.Equal(count, mesh.TexturedSurfaces);
        int encodes = 0;
        using var output = new MemoryStream();
        Assert.Equal(0, mesh.WriteGlb(output, "sample_model", texture =>
        {
            encodes++;
            Assert.Equal(4, texture.Width);
            return [137, 80, 78, 71];
        }));
        Assert.Equal(1, encodes);
        var root = ReadGlb(output);
        Assert.False(root.TryGetProperty("animations", out _));
        Assert.False(root.TryGetProperty("skins", out _));
        Assert.Equal(1, root.GetProperty("images").GetArrayLength());
        var primitives = root.GetProperty("meshes")[0].GetProperty("primitives");
        Assert.Equal(count, primitives.GetArrayLength());
        var attributes = primitives[0].GetProperty("attributes");
        Assert.False(attributes.TryGetProperty("JOINTS_0", out _));
        Assert.True(attributes.TryGetProperty("TEXCOORD_0", out _));
        Assert.Equal(count * 3, root.GetProperty("accessors")[attributes.GetProperty("POSITION").GetInt32()].GetProperty("count").GetInt32());
        foreach (var material in root.GetProperty("materials").EnumerateArray())
        {
            Assert.Equal("m/sample", material.GetProperty("name").GetString());
            Assert.Equal(0, material.GetProperty("pbrMetallicRoughness").GetProperty("baseColorTexture").GetProperty("index").GetInt32());
        }
    }

    [Fact]
    public void ModelGlb_WritesBindPoseAndWeightsWithoutAnAnimationAndRejectsMissingGeometry()
    {
        byte[] header = new byte[0xD4];
        header[4] = header[5] = header[6] = 1;
        Word(header, 0x1C, uint.MaxValue);
        Word(header, 0x20, uint.MaxValue);
        byte[] pose = new byte[0x20];
        Float(pose, 12, 1);
        byte[] surface = new byte[0x50];
        Word(surface, 0, 3);
        Word(surface, 4, 0x10000);
        Word(surface, 8, uint.MaxValue);
        Word(surface, 0x18, uint.MaxValue);
        byte[] positions = new byte[0x30];
        Float(positions, 16, 1);
        Float(positions, 36, 1);
        byte[] zone = ModelZone(header, [.. pose, .. surface, .. positions, 0, 0, 0, 1, 0, 2]);
        var model = ReadModel(zone);
        var mesh = new WaWModelMesh(model, zone, 0, 1);
        using var output = new MemoryStream();
        Assert.Equal(1, mesh.WriteGlb(output, "m", _ => throw new InvalidOperationException()));
        var root = ReadGlb(output);
        Assert.False(root.TryGetProperty("animations", out _));
        Assert.False(root.TryGetProperty("images", out _));
        Assert.Equal(1, root.GetProperty("skins")[0].GetProperty("joints").GetArrayLength());
        var attributes = root.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
        Assert.True(attributes.TryGetProperty("JOINTS_0", out _));
        Assert.True(attributes.TryGetProperty("WEIGHTS_0", out _));

        var incomplete = new WaWModelMesh(model, zone[..^1], 0, 1);
        Assert.False(incomplete.CanExport);
        Assert.Throws<InvalidDataException>(() => incomplete.WriteGlb(output, "m", _ => []));
    }

    internal static JsonElement ReadGlb(MemoryStream output)
    {
        var data = output.ToArray();
        Assert.Equal("glTF"u8.ToArray(), data[..4]);
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)));
        Assert.Equal(data.Length, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8)));
        int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12));
        Assert.Equal(0, size % 4);
        Assert.Equal(data.Length - size - 28, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(20 + size)));
        using var json = JsonDocument.Parse(data.AsMemory(20, size));
        return json.RootElement.Clone();
    }

    [Fact]
    public void ChildTranslationsArePackedInsideTheLargerAllocation()
    {
        var header = new byte[0xD4];
        header[4] = 3;
        header[5] = 1;
        foreach (int field in new[] { 0x0C, 0x10, 0x14, 0x18, 0x88, 0x94 })
            Word(header, field, uint.MaxValue);
        Word(header, 0x8C, 1);
        Word(header, 0x90, 0x10);
        Float(header, 0x98, 9);
        Word(header, 0xB4, 0x0001FFFF);
        var rotations = new byte[16];
        Word(rotations, 4, 0x7FFF);
        Word(rotations, 8, 0x80010000);
        var translations = new byte[32];
        Float(translations, 0, 1);
        Float(translations, 12, 2);
        Float(translations, 20, 3);
        Float(translations, 24, 42);
        var collision = new byte[0x24];
        Float(collision, 12, 8);
        Word(collision, 24, 2);
        Word(collision, 32, 0x8000);
        var info = new byte[3 * 0x28];
        Float(info, 2 * 0x28 + 24, 6);
        Float(info, 2 * 0x28 + 36, 81);
        byte[] zone = ModelZone(header, [1, 1, .. rotations, .. translations, 4, 5, 6, .. collision, .. info]);
        var model = ReadModel(zone);
        var bones = model.ReadBones(zone);
        Assert.Null(bones[0].LocalTranslation);
        Assert.Equal(Quaternion.Identity, bones[1].LocalRotation);
        Assert.Equal(new Quaternion(-1, 0, 0, 0), bones[2].LocalRotation);
        Assert.Equal(new Vector3(2, 0, 3), bones[2].LocalTranslation);
        Assert.Equal((byte)6, bones[2].Classification);
        Assert.Equal(6f, bones[2].Info?.Offset.X);
        Assert.Equal(81f, bones[2].Info?.RadiusSquared);
        Assert.Equal(-1, model.CollisionLod);
        Assert.Equal(9f, model.Radius);
        Assert.Equal(0x10u, model.Contents);
        var surface = Assert.Single(model.CollisionSurfaces);
        Assert.Equal(2, surface.Bone);
        Assert.Equal(8f, surface.Bounds.Max.X);
        Assert.Equal(0x8000u, surface.SurfaceFlags);
    }

    [Fact]
    public void RigidGroupsShareTreeDataWithoutConsumingAnotherBody()
    {
        var header = new byte[0xD4];
        header[6] = 1;
        Word(header, 0x20, uint.MaxValue);
        var surface = new byte[0x50];
        Word(surface, 4, 2u << 16);
        Word(surface, 0x30, 2);
        Word(surface, 0x34, uint.MaxValue);
        var groups = new byte[24];
        Word(groups, 0, 64u << 16);
        Word(groups, 4, 2);
        Word(groups, 8, uint.MaxValue);
        // 8 pool + 2 name aligned to 12 + 80 surface + 24 groups.
        Word(groups, 20, 0x80000075);
        var tree = new byte[0x28];
        Float(tree, 0, 1);
        Float(tree, 12, 2);
        Word(tree, 24, 1);
        Word(tree, 28, uint.MaxValue);
        Word(tree, 32, 1);
        Word(tree, 36, uint.MaxValue);
        var node = new byte[16];
        Word(node, 8, 0xFFFF0001);
        Word(node, 12, 0x8001);
        byte[] zone = ModelZone(header, [.. surface, .. groups, .. tree, .. node, 0x80, 0]);
        var rigid = Assert.Single(ReadModel(zone).Surfaces).RigidGroups;
        Assert.Equal(1, rigid[0].Bone);
        var data = Assert.IsType<WaWSurfaceTree>(rigid[0].Tree);
        Assert.Same(data, rigid[1].Tree);
        Assert.Equal(2f, data.Scale.X);
        var root = data.ReadNode(zone, 0);
        Assert.True(root.PointsToLeaves);
        Assert.Equal(1, root.ChildCount);
        Assert.Equal(65535f, root.QuantizedMax.Y);
        Assert.Equal(2, data.ReadLeaf(zone, 0).TriangleCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => data.ReadLeaf(zone, 1));
        Assert.Empty(WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true).AssetRanges);
    }

    [Fact]
    public void BrushReusesTheContiguousInlineSidePlanes()
    {
        var header = new byte[0xD4];
        Word(header, 0xCC, uint.MaxValue);
        var list = new byte[0x14];
        Word(list, 0, 1);
        Word(list, 4, uint.MaxValue);
        var entry = new byte[0x44];
        Word(entry, 0, uint.MaxValue);
        Float(entry, 44, 7);
        var brush = new byte[0x60];
        Word(brush, 0x1C, 2);
        Word(brush, 0x20, uint.MaxValue);
        Word(brush, 0x24, 0x000C0000);
        Word(brush, 0x30, uint.MaxValue);
        brush[0x40] = 2;
        Word(brush, 0x48, 1);
        Word(brush, 0x4C, uint.MaxValue);
        Word(brush, 0x50, 2);
        // Block 4 start of the two planes after the pool, name, list, entry, brush and sides.
        Word(brush, 0x54, 0x800000DD);
        var sides = new byte[24];
        Word(sides, 0, uint.MaxValue);
        Word(sides, 12, uint.MaxValue);
        var planes = new byte[40];
        Float(planes, 0, 1);
        Float(planes, 32, 3);
        var point = new byte[12];
        Float(point, 4, -2);
        byte[] zone = ModelZone(header, [.. list, .. entry, .. brush, .. sides, .. planes, 1, 3, .. point]);
        var geometry = Assert.Single(ReadModel(zone).CollisionGeometry!.Entries);
        Assert.Equal(7f, geometry.Origin.X);
        var body = Assert.IsType<WaWModelBrush>(geometry.Brush);
        Assert.Equal(new WaWAxialBrushSide(12, 0, 2), body.AxialSides[0]);
        Assert.Equal(new byte[] { 1, 3 }, body.ReadEdges(zone).ToArray());
        Assert.Equal(2, body.Planes.Count);
        Assert.Equal(3f, body.Planes[1].Distance);
        Assert.Equal(body.Planes[1], body.Sides[1].Plane);
        Assert.Equal(-2f, Assert.Single(body.Vertices).Y);
        Word(zone, body.Offset + 0x48, uint.MaxValue);
        Assert.Empty(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
    }

    [Fact]
    public void VertexDecodesSignedDirectionsAndPreservesUnknownWords()
    {
        var bytes = new byte[32];
        Word(bytes, 12, 0xBF807B50);
        Word(bytes, 16, 0x12345678);
        Word(bytes, 20, 0x38003C00);
        Word(bytes, 24, 0x7FC00000);
        Word(bytes, 28, 0x401);
        var surface = new WaWModelSurface(1, 0, 0, -1, 16);
        Assert.True(surface.TryReadVertex(bytes, 0, out var vertex));
        Assert.Equal(Vector3.UnitZ, vertex.Normal);
        Assert.Equal(-Vector3.UnitX, vertex.Tangent);
        Assert.Equal(new Vector2(.5f, 1), vertex.UV);
        Assert.Equal(0x12345678u, vertex.Color);
        Assert.Equal(0xBF807B50u, vertex.PositionWord0C);
        Assert.False(surface.TryReadVertex(bytes, 1, out _));
        Assert.False(surface.TryReadVertex(bytes[..^1], 0, out _));
    }

    private static byte[] ModelZone(byte[] header, byte[] children)
    {
        Word(header, 0, uint.MaxValue);
        byte[] zone = [.. new byte[0x3C], .. header, .. "m\0"u8, .. children];
        Word(zone, 0, (uint)zone.Length - 0x24);
        Word(zone, 0x18, 0x400);
        Word(zone, 0x2C, 1);
        Word(zone, 0x30, uint.MaxValue);
        Word(zone, 0x34, (uint)CoD5AssetTypePS3.xmodel);
        Word(zone, 0x38, uint.MaxValue);
        return zone;
    }

    private static WaWModel ReadModel(byte[] zone)
    {
        var refs = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
        var range = Assert.Single(refs.AssetRanges);
        Assert.Equal(zone.Length, range.EndOffset);
        return Assert.IsType<WaWModel>(range.Model);
    }

    private static void Word(byte[] buffer, int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset), value);
    private static void Float(byte[] buffer, int offset, float value) => BinaryPrimitives.WriteSingleBigEndian(buffer.AsSpan(offset), value);
}
