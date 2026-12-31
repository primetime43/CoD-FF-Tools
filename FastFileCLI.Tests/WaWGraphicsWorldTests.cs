using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWGraphicsWorldTests
{
    [Fact]
    public void PropTranslationUsesWorldOrRotatedLocalAxesAndRelativeSnap()
    {
        var pose = new WaWPropPose(new(2, 3, 4), new(0, 90, 0), 2);
        Assert.Equal(new Vector3(-6, 3, 4), pose.Drag(0, false, false, -4, 8).Position);
        Assert.True(Vector3.Distance(new(2, 11, 4), pose.Drag(0, true, false, 9, 8).Position) < 1e-5f);
        Assert.Equal(pose, pose.Drag(2, true, false, 2, 8));
        Assert.Equal(6.2f, pose.Drag(2, false, false, 2.2f, 0).Position.Z);
    }

    [Fact]
    public void PropRotationHonorsAxisOrderAndVerticalPitch()
    {
        var pose = new WaWPropPose(default, new(0, 90, 0), 1);
        var local = pose.Drag(0, true, true, 87, 15);
        var world = pose.Drag(0, false, true, 87, 15);
        Assert.True(Vector3.Distance(Vector3.UnitY, local.Axis(0, true)) < 1e-5f);
        Assert.True(Vector3.Distance(Vector3.UnitZ, local.Axis(1, true)) < 1e-5f);
        Assert.True(Vector3.Distance(Vector3.UnitZ, world.Axis(0, true)) < 1e-5f);
        Assert.True(Vector3.Distance(-Vector3.UnitX, world.Axis(1, true)) < 1e-5f);
        Assert.True(Vector3.Distance(-Vector3.UnitY, world.Axis(2, true)) < 1e-5f);
    }

    [Fact]
    public void PropChangesUseOriginalPivotAndUniformScaleWithoutAccumulatingDrift()
    {
        var original = new WaWPropPose(new(10, 20, 30), new(0, 90, 0), 2);
        var pose = new WaWPropPose(new(1, 2, 3), new(90, 0, 0), 3);
        Vector3[] source = [original.Position, new(10, 22, 30)];
        Vector3[] preview = new Vector3[source.Length];
        for (int i = 0; i < 20; i++) pose.TransformFrom(original, source, preview);
        Assert.Equal(pose.Position, preview[0]);
        Assert.True(Vector3.Distance(new(1, 2, 0), preview[1]) < 1e-5f);
        original.TransformFrom(original, source, preview);
        Assert.Equal(source, preview);
        Assert.Equal(new Vector3(10, 22, 30), source[1]);
    }

    [Fact]
    public void MapFogUsesOnlyLiteralGlobalCallsInMain()
    {
        var fog = WaWMapFog.FromScript("""
            other() { setExpFog(100, 100, 0, 0, 0, 0); }
            main()
            {
                // setVolFog(1, 2, 3, 4, 0, 0, 0, 0);
                setdvar("note", "setExpFog(1, 1, 0, 0, 0, 0)");
                setVolFog(300, 700, 200, -30, 0.5, 0.6, 0.7, 0);
            }
            """);
        Assert.Equal(new WaWMapFog(300, 700, 200, -30, new(0.5f, 0.6f, 0.7f)), fog);
        Assert.Equal(new WaWMapFog(0, 50, 0, 0, Vector3.One),
            WaWMapFog.FromScript("main() { SETEXPFOG(0,50,1,1,1,0); }"));
    }

    [Theory]
    [InlineData("level.player setExpFog(0, 10, 0, 0, 0, 0);")]
    [InlineData("setExpFog(0, 0, 0, 0, 0, 0);")]
    [InlineData("setVolFog(1, 2, 0, 4, 0, 0, 0, 0);")]
    [InlineData("setExpFog(0, 1, 5, 0, 0, 0);")]
    [InlineData("setExpFog(0, 100 * 3, 1, 1, 1, 0);")]
    [InlineData("setExpFog(0, 1, 0, 0, 0, 0); setExpFog(0, 2, 1, 1, 1, 0);")]
    public void InvalidOrAmbiguousMapFogIsSkipped(string body) =>
        Assert.Null(WaWMapFog.FromScript("main() { " + body + " }"));

    [Fact]
    public void InlineBrushesUseEntityTransformsAndMissingPlacementsStayOutOfTheWorld()
    {
        byte[] header = new byte[0x3C];
        Word(header, 0x18, 0x1000);
        Word(header, 0x2C, 1);
        Word(header, 0x30, uint.MaxValue);
        Word(header, 0x34, (uint)CoD5AssetTypePS3.gfx_map);
        Word(header, 0x38, uint.MaxValue);
        byte[] world = new byte[0x330];
        foreach (int offset in new[] { 4, 0x14, 0x40, 0x17C, 0x2B8 })
            Word(world, offset, uint.MaxValue);
        Word(world, 0x10, 6);
        Word(world, 0x20, 2);
        Word(world, 0x3C, 6);
        Word(world, 0x178, 3);
        byte[] brushes = new byte[3 * 56];
        Word(brushes, 48, 1);
        Word(brushes, 56 + 52, uint.MaxValue); // empty collision-only brush
        Word(brushes, 112 + 48, 1);
        Word(brushes, 112 + 52, 1);
        byte[] positions = new byte[6 * 16];
        Float(positions, 0, 25);
        Float(positions, 4 * 16, 2);
        byte[] surfaces = new byte[2 * 0x38];
        Word(surfaces, 0x0C, 0x00030001);
        Word(surfaces, 0x38 + 4, 3);
        Word(surfaces, 0x38 + 0x0C, 0x00030001);
        Word(surfaces, 0x38 + 0x10, 3);
        byte[] zone = [.. header, .. world, .. "brush_world\0"u8,
            0, 0, 0, 1, 0, 2, 0, 0, 0, 1, 0, 2, .. brushes, .. positions, .. surfaces];
        var original = zone.ToArray();
        var map = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges).GraphicsWorld!;
        Assert.Equal(new[] { 0, 1, 2 }, map.ReadMesh(zone)!.Indices);
        var entity = new Dictionary<string, string> { ["model"] = "*2", ["origin"] = "100 -20 30", ["angles"] = "0 90 0" };
        var placements = WaWMapEntities.BrushTransforms([entity]);
        var scene = WaWMapScene.Read(map, zone, brushTransforms: placements)!;
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, scene.AllIndices);
        Assert.Equal(new Vector3(25, 0, 0), scene.Positions[0]);
        Assert.Equal(new Vector3(100, -18, 30), scene.Positions[4]);
        entity["origin"] = "-100 20 40";
        var moved = WaWMapEntities.BrushTransforms([entity]);
        var changed = map.UpdateBrushes(zone, scene, placements, moved);
        Assert.Equal(new Vector3(-100, 22, 40), changed.Positions[4]);
        Assert.Equal(new Vector3(100, -18, 30), scene.Positions[4]);
        Assert.Equal(scene.Positions, map.UpdateBrushes(zone, changed, moved, placements).Positions);
        Assert.Equal(original, zone);
    }

    [Fact]
    public void BrushBindingsRejectInvalidOrAmbiguousPlacements()
    {
        static Dictionary<string, string> Entity(string model, string origin = "0 0 0", string angles = "0 0 0") =>
            new() { ["model"] = model, ["origin"] = origin, ["angles"] = angles };
        Assert.Empty(WaWMapEntities.BrushTransforms([Entity("*0"), Entity("normal_model"), Entity("*-1"),
            Entity("*1"), Entity("*1"), Entity("*2", "NaN 0 0"), Entity("*3", angles: "90 0")]));
    }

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
        surfaces[0x1D] = 3;
        surfaces[0x38 + 0x1D] = 7;
        byte[] zone = [.. prefix, .. world, .. "sample_world\0"u8,
            0, 0, 0, 1, 0, 2, 0, 0, 0, 1, 0, 2, .. imagePointers,
            .. primary, .. "*lightmap0_primary\0"u8, .. new byte[128],
            .. secondary, .. "*lightmap0_secondary\0"u8, .. lighting, .. positions, .. layers, .. surfaces];

        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        Assert.Equal(zone.Length, range.EndOffset);
        var mesh = Assert.IsType<WaWWorldMesh>(range.GraphicsWorld!.ReadMesh(zone));
        Assert.Throws<OperationCanceledException>(() => range.GraphicsWorld.ReadMesh(zone, new CancellationToken(true)));
        Assert.Equal(2, mesh.SurfaceCount);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, mesh.Indices);
        Assert.Equal(new Vector3(4, 0, 0), mesh.Positions[4]);
        Assert.Equal(new Vector2(0.25f, 0.5f), mesh.Coordinates[1]);
        Assert.Equal(new Vector2(2.5f, 1.5f), mesh.Coordinates[4]);
        Assert.Equal(new Vector2(0.75f, 0.25f), mesh.LightmapCoordinates[1]);
        Assert.Equal(new Vector2(0.125f, 0.875f), mesh.LightmapCoordinates[4]);
        Assert.Equal(new[] { 0, -1 }, mesh.LightmapIndices);
        Assert.Equal(new[] { 3, 7 }, range.GraphicsWorld.Surfaces.Select(s => s.ReflectionProbeIndex));
        var atlas = Assert.Single(range.GraphicsWorld.Lightmaps);
        Assert.Equal("*lightmap0_primary", atlas.Primary?.Name);
        Assert.Equal("*lightmap0_secondary", atlas.Secondary?.Name);
        var preview = Assert.IsType<WaWModelTexture>(atlas.DecodePreview(zone));
        Assert.Equal(unchecked((int)0xFF2E50FF), preview.Sample(mesh.LightmapCoordinates[1]));

        var scene = Assert.IsType<WaWMapScene>(WaWMapScene.Read(range.GraphicsWorld, zone));
        Assert.Equal(mesh.Indices, scene.AllIndices);
        Assert.NotNull(scene.Lightmaps[0]);
        Assert.Null(scene.Lightmaps[1]);
        var environment = WaWMapEnvironment.Read(range.GraphicsWorld, scene, zone, [range], [], default);
        Assert.Null(environment.Sky);
        Assert.Null(environment.SkyCube);
        Assert.Null(environment.Sun);
        Assert.Equal(2, environment.Triangles.Length);
        Assert.All(environment.Triangles, Assert.Null);
        Assert.Throws<OperationCanceledException>(() =>
            WaWMapEnvironment.Read(range.GraphicsWorld, scene, zone, [range], [], new CancellationToken(true)));

        // Resolve a named color image using the donor's offsets and leave the original scene intact.
        scene = scene with { MissingTextures = [new("*lightmap0_secondary", 1, 1)] };
        var resolved = scene.WithImages(zone, [range]);
        Assert.Empty(resolved.MissingNames);
        Assert.Null(scene.Textures[1]);
        Assert.NotNull(resolved.Textures[1]);
        Assert.Null(resolved.Textures[0]);
        using var output = new MemoryStream();
        var report = WaWMapGlb.Write(output, "test", resolved, [], _ => [1, 2, 3]);
        Assert.Equal(new WaWMapExportResult(2, 0, 1, 1, 1, 1), report);
        var glb = WaWModelTests.ReadGlb(output);
        var first = glb.GetProperty("meshes")[0].GetProperty("primitives")[0];
        var attributes = first.GetProperty("attributes");
        Assert.True(attributes.TryGetProperty("TEXCOORD_1", out _));
        var color = glb.GetProperty("accessors")[attributes.GetProperty("COLOR_0").GetInt32()];
        Assert.True(color.GetProperty("normalized").GetBoolean());
        var view = glb.GetProperty("bufferViews")[color.GetProperty("bufferView").GetInt32()];
        byte[] bytes = output.ToArray();
        int colorOffset = 28 + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12)) +
            view.GetProperty("byteOffset").GetInt32() + view.GetProperty("byteStride").GetInt32() + color.GetProperty("byteOffset").GetInt32();
        Assert.Equal(new byte[] { 0x2E, 0x50, 0xFF, 255 }, bytes[colorOffset..(colorOffset + 4)]);
        var material = glb.GetProperty("materials")[first.GetProperty("material").GetInt32()];
        Assert.Equal(1, material.GetProperty("extras").GetProperty("lightmapTexCoord").GetInt32());
        Assert.Equal(2, glb.GetProperty("images").GetArrayLength());
        Assert.All(glb.GetProperty("bufferViews").EnumerateArray(), b => Assert.Equal(0, b.GetProperty("byteOffset").GetInt32() % 4));
    }

    [Fact]
    public void MapExportRetainsPropOriginAndFaceLightingAndRejectsIncompletePlacementData()
    {
        Vector3 origin = new(10, 20, 30);
        var scene = new WaWMapScene([Vector3.Zero, Vector3.UnitX, Vector3.UnitZ,
                origin, origin + Vector3.UnitX, origin + Vector3.UnitZ],
            [0, 1, 2], [0, 1, 2, 3, 4, 5, 5, 4, 3], new Vector2[6], new WaWModelTexture?[3], [], [],
            [unchecked((int)0xFF345678), unchecked((int)0xFF987654)],
            [new("crate", origin, 0, 2)], new Dictionary<WaWModelTexture, string>(), 1);
        using var output = new MemoryStream();
        var report = WaWMapGlb.Write(output, "map", scene, [], _ => throw new InvalidOperationException());
        Assert.Equal(new WaWMapExportResult(3, 1, 0, 0, 0, 2), report);
        var root = WaWModelTests.ReadGlb(output);
        var prop = root.GetProperty("nodes")[1];
        Assert.Equal("crate", prop.GetProperty("name").GetString());
        var position = prop.GetProperty("translation");
        Assert.Equal(0.254f, position[0].GetSingle(), 5);
        Assert.Equal(0.762f, position[1].GetSingle(), 5);
        Assert.Equal(-0.508f, position[2].GetSingle(), 5);
        var attr = root.GetProperty("meshes")[1].GetProperty("primitives")[0].GetProperty("attributes");
        Assert.Equal(6, root.GetProperty("accessors")[attr.GetProperty("COLOR_0").GetInt32()].GetProperty("count").GetInt32());
        Assert.Throws<InvalidDataException>(() => WaWMapGlb.Write(output, "bad", scene with { Props = [] }, [], _ => []));
        Assert.Throws<OperationCanceledException>(() => WaWMapGlb.Write(output, "cancel", scene, [], _ => [], new(true)));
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
        Assert.True(model.TryReadPose(instance, out var angles, out float scale));
        Assert.Equal(new Vector3(0, 90, 0), angles);
        Assert.Equal(2, scale);
        Assert.False(model.TryReadPose(instance.AsSpan(0, 0x20), out _, out _));
        Assert.False(model.TryReadTransform(instance.AsSpan(0, 0x20), out _));
    }

    [Fact]
    public void PropPickerUsesNearestVisibleInstanceAndKeepsTheOriginalModelIndex()
    {
        var scene = new WaWMapScene(
            [new(0, 0, 2), new(0, 1, 2), new(1, 0, 2),
             new(0, 0, 4), new(2, 0, 4), new(0, 2, 4),
             new(0, 0, 3), new(0, 2, 3), new(2, 0, 3)],
            [0, 1, 2], [0, 1, 2, 3, 4, 5, 6, 7, 8], new Vector2[9], new WaWModelTexture?[3],
            [], [], [], [new("crate", new(0, 0, 4), 0, 1) { ModelIndex = 5 },
                     new("crate", new(0, 0, 3), 1, 1) { ModelIndex = 11 }], new Dictionary<WaWModelTexture, string>(), 1);
        Assert.Null(scene.PickProp(new(.2f, .2f, 0), Vector3.UnitZ, 1)); // behind the wall
        Assert.Null(scene.PickProp(new(2, 2, 0), Vector3.UnitZ, 1)); // misses both
        Assert.Equal(11, scene.PickProp(new(.8f, .8f, 0), Vector3.UnitZ, 1)?.ModelIndex);
        Assert.Equal(5, scene.PickProp(new(.8f, .8f, 2.5f), Vector3.UnitZ, 1)?.ModelIndex); // clipped near face
        Assert.Equal(5, scene.PickProp(new(.8f, .8f, 0), -Vector3.UnitZ, float.NegativeInfinity)?.ModelIndex);
        Assert.Null(scene.PickProp(Vector3.Zero, Vector3.UnitX, 1)); // parallel
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, true, false)]
    [InlineData(0, false, true)]
    public void PlacedModelLightingUsesBestAvailableDetailAndTriangleDirection(int rowAxis, bool wideRun, bool twoLods)
    {
        byte[] prefix = new byte[0x3C];
        Word(prefix, 0x18, 0x1000);
        Word(prefix, 0x2C, 1);
        Word(prefix, 0x30, uint.MaxValue);
        Word(prefix, 0x34, (uint)CoD5AssetTypePS3.gfx_map);
        Word(prefix, 0x38, uint.MaxValue);
        byte[] world = new byte[0x330];
        const int grid = 0x138;
        foreach (int field in new[] { grid + 0x1C, grid + 0x24, grid + 0x2C, grid + 0x34, 0x2C0 })
            Word(world, field, uint.MaxValue);
        Half(world, grid + 8 + rowAxis * 2, 4095);
        Half(world, grid + 0x0E + rowAxis * 2, 4096);
        Word(world, grid + 0x14, (uint)rowAxis);
        Word(world, grid + 0x18, (uint)(1 - rowAxis));
        Word(world, grid + 0x20, 32);
        Word(world, grid + 0x28, 2);
        Word(world, grid + 0x30, 2);
        Word(world, 0x26C, 2);

        byte[] runs = new byte[32];
        for (int i = 0; i < 2; i++)
        {
            int row = i * 16;
            Half(runs, row, 4096);
            Half(runs, row + 2, 1);
            Half(runs, row + 4, wideRun ? (ushort)1792 : (ushort)2048);
            Half(runs, row + 6, wideRun ? (ushort)257 : (ushort)1);
            Word(runs, row + 8, (uint)i);
            runs[row + 12] = runs[row + 13] = 1;
            runs[row + 15] = wideRun ? (byte)1 : (byte)0;
        }
        byte[] palette = new byte[2 * 0xA8];
        foreach (int sample in new[] { 45, 46, 49, 50 })
        {
            palette[sample * 3] = 20;
            palette[0xA8 + sample * 3] = 100;
        }

        byte[] instance = new byte[0x3C];
        Float(instance, 4 + rowAxis * 4, -16);
        Word(instance, 0x10, 1023);
        Word(instance, 0x14, 1023 << 11);
        Word(instance, 0x18, 511 << 22);
        Float(instance, 0x1C, 1);
        Word(instance, 0x20, uint.MaxValue);
        byte[] outsideGrid = (byte[])instance.Clone();
        instance[0x2A] = 4;
        outsideGrid[0x2A] = 8;
        Float(outsideGrid, 4 + rowAxis * 4, -1024);
        byte[] model = new byte[0xD4];
        model[6] = 1;
        Word(model, 0x20, uint.MaxValue);
        byte[] surface = new byte[0x50];
        Word(surface, 0, 3);
        Half(surface, 4, 2);
        Word(surface, 8, uint.MaxValue);
        Word(surface, 0x18, uint.MaxValue);
        byte[] positions = new byte[0x30];
        Float(positions, 0x10, 1);
        Float(positions, 0x24, 1);
        byte[] mesh = [.. model, .. surface, .. positions, 0, 0, 0, 1, 0, 2, 0, 0, 0, 2, 0, 1];
        if (twoLods)
        {
            // A small scene should use the two-triangle first LOD, leaving the
            // single-triangle distant LOD out of the lighting and placement ranges.
            model[6] = 2;
            Half(model, 0xB4, 2);
            Half(model, 0x2C, 1);
            Half(model, 0x44, 1);
            Half(model, 0x46, 1);
            var distant = (byte[])surface.Clone();
            Half(distant, 4, 1);
            mesh = [.. model, .. surface, .. distant, .. positions, 0, 0, 0, 1, 0, 2, 0, 0, 0, 2, 0, 1,
                .. positions, 0, 0, 0, 1, 0, 2];
        }
        byte[] zone = [.. prefix, .. world, 0, 0, 0, 4, .. runs, 0, 0, 0, 0, 0, 1, 0, 0,
            .. palette, .. instance, .. outsideGrid, .. mesh, .. mesh];

        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        Assert.Equal(zone.Length, range.EndOffset);
        var props = range.GraphicsWorld!.ReadPlacedModels(zone);
        Assert.Equal(new byte[] { 4, 8 }, range.GraphicsWorld.Models.Select(m => m.ReflectionProbeIndex));
        Assert.Throws<OperationCanceledException>(() => range.GraphicsWorld.ReadPlacedModels(zone, new CancellationToken(true)));
        Assert.Equal(2, props.InstanceCount);
        Assert.Equal(new[] { 0, 1 }, props.Placements.Select(prop => prop.ModelIndex));
        Assert.Equal(new[] { 0, 2 }, props.Placements.Select(prop => prop.FirstTriangle));
        Assert.All(props.Placements, prop => Assert.Equal(2, prop.TriangleCount));
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 1, 3, 4, 5, 3, 5, 4 }, props.Indices);
        Assert.Equal(props.Positions.Length, props.Coordinates.Length);
        Assert.Equal(props.Indices.Length / 3, props.Textures.Length);
        Assert.Equal(new[] { unchecked((int)0xFF3C0000), unchecked((int)0xFF000000), 0, 0 }, props.BakedTriangleLighting);

        var low = range.GraphicsWorld.ReadPlacedModels(zone, default, highDetail: false);
        var high = range.GraphicsWorld.ReadPlacedModels(zone, default, highDetail: true);
        Assert.Equal(props.Indices, high.Indices);
        Assert.Equal(props.BakedTriangleLighting, high.BakedTriangleLighting);
        Assert.Equal(high.Placements.Select(p => p.ModelIndex), low.Placements.Select(p => p.ModelIndex));
        Assert.Equal(low.Indices.Length / 3, low.Textures.Length);
        Assert.Equal(low.Textures.Length, low.BakedTriangleLighting.Length);
        if (twoLods)
        {
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, low.Indices);
            Assert.Equal(new[] { 0, 1 }, low.Placements.Select(p => p.FirstTriangle));
            Assert.Equal(new[] { high.BakedTriangleLighting[0], high.BakedTriangleLighting[2] }, low.BakedTriangleLighting);
        }
        else Assert.Equal(high.Indices, low.Indices);
    }

    private static void Half(byte[] buffer, int offset, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset), value);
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
