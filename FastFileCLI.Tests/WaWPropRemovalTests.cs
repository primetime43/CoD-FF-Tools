using FastFileLib;
using FastFileLib.GameDefinitions;
using System.Numerics;
using Xunit;
using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileCLI.Tests;

public class WaWPropRemovalTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void IdenticalStackedCopiesAreEditableIndividually(int selected)
    {
        using var dir = new TempDir();
        var zone = Map("copies");
        var check = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var world = refs!.AssetRanges.Single(r => r.GraphicsWorld != null);
        var pairs = new WaWPropCollision(zone, refs.AssetRanges, world.GraphicsWorld!);
        Assert.Equal(new[] { 0, 1 }, pairs.Copies(selected));
        Assert.Equal(1, pairs.Find(0));
        Assert.Equal(2, pairs.Find(1));
        var untouched = 1 - selected;
        var draw = world.GraphicsWorld!.Models[untouched];
        var other = refs.AssetRanges.Single(r => r.CollisionMap.HasValue).CollisionMap!.Value.StaticModels[untouched + 1];
        var before = zone.ToArray();
        var plan = new WaWPs3SavePlan(dir.Write("source.zone", zone), check.Catalog, new Dictionary<int, byte[]>());
        var pose = new WaWPropPose(new(21, 8, 2), new(0, 60, 0), 1);
        Assert.True(plan.ApplyPlacement(zone, world, selected, pose, refs.AssetRanges));
        var path = Path.Combine(dir.Path, "result.zone");
        Assert.Equal(3, WaWPs3VerifiedSave.Save(zone, path, Path.Combine(dir.Path, "result.ff"), plan));
        var saved = File.ReadAllBytes(path);
        WaWPs3Validator.VerifyStructure(saved, out var next);
        var reopened = next!.AssetRanges.Single(r => r.GraphicsWorld != null).GraphicsWorld!;
        var links = new WaWPropCollision(saved, next.AssetRanges, reopened);
        Assert.Empty(links.Copies(selected));
        Assert.Equal(1, links.Find(0));
        Assert.Equal(2, links.Find(1));
        Assert.True(reopened.Models[selected].TryReadTransform(saved, out var transform));
        Assert.Equal(pose.Position, transform.Translation);
        Assert.True(before.AsSpan(other.Offset, 0x50).SequenceEqual(saved.AsSpan(other.Offset, 0x50)));
        Assert.True(before.AsSpan(draw.InstanceOffset, 0x3C).SequenceEqual(saved.AsSpan(draw.InstanceOffset, 0x3C)));
        Assert.True(before.AsSpan(draw.BoundsOffset, 0x1C).SequenceEqual(saved.AsSpan(draw.BoundsOffset, 0x1C)));
    }

    [Fact]
    public void RemovingOneStackedCopyLeavesOneMatchingCollider()
    {
        using var dir = new TempDir();
        var zone = Map("copies");
        var check = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var world = refs!.AssetRanges.Single(r => r.GraphicsWorld != null);
        var plan = new WaWPs3SavePlan(dir.Write("source.zone", zone), check.Catalog, new Dictionary<int, byte[]>());
        var output = plan.RemovePlacements(zone, world.PoolOffset, [0]);
        Assert.Equal(3, WaWPs3VerifiedSave.Save(output, Path.Combine(dir.Path, "out.zone"), null, plan));
        WaWPs3Validator.VerifyStructure(output, out var next);
        var reopened = next!.AssetRanges.Single(r => r.GraphicsWorld != null).GraphicsWorld!;
        var pairs = new WaWPropCollision(output, next.AssetRanges, reopened);
        Assert.Empty(pairs.Copies(0));
        Assert.Equal(1, pairs.Find(0));
        Assert.Equal(0, pairs.Find(1));
    }

    [Fact]
    public void SavingCannotCreateANewStackEvenIfTheRecordsBecomeIdentical()
    {
        using var dir = new TempDir();
        var zone = Map("stack target");
        var check = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var world = refs!.AssetRanges.Single(r => r.GraphicsWorld != null);
        var plan = new WaWPs3SavePlan(dir.Write("source.zone", zone), check.Catalog, new Dictionary<int, byte[]>());
        plan.ApplyPlacement(zone, world, 1, new(new(2, 0, 0), Vector3.Zero, 1));
        var path = Path.Combine(dir.Path, "out.zone");
        var error = Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(zone, path, null, plan));
        Assert.Contains("new stack", error.Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void TwoPlacementsCanSwapButCannotEndWithAmbiguousCollision()
    {
        using var dir = new TempDir();
        var zone = Map();
        var check = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var world = refs!.AssetRanges.Single(r => r.GraphicsWorld != null);
        var plan = new WaWPs3SavePlan(dir.Write("source.zone", zone), check.Catalog, new Dictionary<int, byte[]>());
        var output = Path.Combine(dir.Path, "result.zone");
        plan.ApplyPlacement(zone, world, 0, new(new(2, 0, 0), Vector3.Zero, 1));
        Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(zone, output, null, plan));
        Assert.False(File.Exists(output));
        plan.ApplyPlacement(zone, world, 1, new(new(1, 0, 0), Vector3.Zero, 1));
        Assert.Equal(3, WaWPs3VerifiedSave.Save(zone, output, null, plan));
    }

    [Fact]
    public void UnmatchedPlacementLeavesAllStaticRecordsAlone()
    {
        using var dir = new TempDir();
        var zone = Map("missing");
        var check = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var world = refs!.AssetRanges.Single(r => r.GraphicsWorld != null);
        var plan = new WaWPs3SavePlan(dir.Write("source.zone", zone), check.Catalog, new Dictionary<int, byte[]>());
        var before = zone[..world.StartOffset];
        Assert.False(plan.ApplyPlacement(zone, world, 1, new(new(7, 0, 0), Vector3.Zero, 1), refs.AssetRanges));
        Assert.Equal(before, zone[..world.StartOffset]);
        Assert.Equal(3, WaWPs3VerifiedSave.Save(zone, Path.Combine(dir.Path, "out.zone"), null, plan));
    }

    [Fact]
    public void RotationAndScaleUpdateInverseAndCollisionSurfaceBoundsInReversedArray()
    {
        using var dir = new TempDir();
        var zone = Map("surfaces");
        var check = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var world = refs!.AssetRanges.Single(r => r.GraphicsWorld != null);
        var records = refs.AssetRanges.Single(r => r.CollisionMap.HasValue).CollisionMap!.Value.StaticModels;
        var plan = new WaWPs3SavePlan(dir.Write("source.zone", zone), check.Catalog, new Dictionary<int, byte[]>());
        var pose = new WaWPropPose(new(30, 40, 50), new(0, 90, 0), 2);
        var before = zone.ToArray();
        plan.ApplyPlacement(zone, world, 0, pose);
        int offset = records[2].Offset;
        Assert.Equal(before[..(offset + 8)], zone[..(offset + 8)]);
        string output = Path.Combine(dir.Path, "after.zone");
        string ff = Path.Combine(dir.Path, "after.ff");
        Assert.Equal(3, WaWPs3VerifiedSave.Save(zone, output, ff, plan));
        var saved = File.ReadAllBytes(output);
        WaWPs3Validator.VerifyStructure(saved, out var next);
        var collider = next!.AssetRanges.Single(r => r.CollisionMap.HasValue).CollisionMap!.Value.StaticModels[2];
        Assert.Equal(pose.Position, collider.Origin);
        Assert.True(Vector3.Distance(new(0, -0.5f, 0), collider.InverseAxisX) < 1e-5f);
        Assert.True(Vector3.Distance(new(0.5f, 0, 0), collider.InverseAxisY) < 1e-5f);
        Assert.Equal(new Vector3(0, 0, 0.5f), collider.InverseAxisZ);
        Assert.True(Vector3.Distance(new(26, 40, 50), collider.Minimum) < 1e-5f);
        Assert.True(Vector3.Distance(new(30, 42, 56), collider.Maximum) < 1e-5f);
        var reopened = next.AssetRanges.Single(r => r.GraphicsWorld != null).GraphicsWorld!;
        Assert.Equal(2, new WaWPropCollision(saved, next.AssetRanges, reopened).Find(0));
        foreach (int field in new[] { 8, 20, 56, 68 })
        {
            var corrupt = saved.ToArray();
            corrupt[offset + field] ^= 1;
            Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(corrupt, output, ff, plan));
            Assert.Equal(saved, File.ReadAllBytes(output));
        }
    }

    [Fact]
    public void MovingAndRemovingDifferentInstancesPreservesPreciseInverseAndRemapsBoth()
    {
        using var dir = new TempDir();
        var zone = Map();
        var check = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var world = refs!.AssetRanges.Single(r => r.GraphicsWorld != null);
        var collider = refs.AssetRanges.Single(r => r.CollisionMap.HasValue).CollisionMap!.Value.StaticModels[0];
        var plan = new WaWPs3SavePlan(dir.Write("source.zone", zone), check.Catalog, new Dictionary<int, byte[]>());
        var pose = new WaWPropPose(new(30, 40, 50), Vector3.Zero, 1);
        var stale = zone.ToArray();
        stale[collider.Offset + 24] ^= 1;
        var snapshot = stale.ToArray();
        Assert.Throws<InvalidDataException>(() => plan.ApplyPlacement(stale, world, 2, pose, refs.AssetRanges));
        Assert.Equal(snapshot, stale);
        Assert.True(plan.ApplyPlacement(zone, world, 2, pose, refs.AssetRanges));
        var saved = plan.RemovePlacements(zone, world.PoolOffset, [0]);
        Assert.Equal(3, WaWPs3VerifiedSave.Save(saved, Path.Combine(dir.Path, "out.zone"), null, plan));
        WaWPs3Validator.VerifyStructure(saved, out var next);
        var moved = next!.AssetRanges.Single(r => r.CollisionMap.HasValue).CollisionMap!.Value.StaticModels[0];
        Assert.Equal(pose.Position, moved.Origin);
        Assert.Equal(collider.InverseAxisX, moved.InverseAxisX);
        Assert.Equal(collider.Minimum + pose.Position - collider.Origin, moved.Minimum);
        Assert.Equal(0, new WaWPropCollision(saved, next.AssetRanges,
            next.AssetRanges.Single(r => r.GraphicsWorld != null).GraphicsWorld!).Find(1));
    }

    [Theory]
    [InlineData("ambiguous")]
    [InlineData("shared")]
    [InlineData("rotation")]
    [InlineData("sector")]
    [InlineData("different draw")]
    [InlineData("different bounds")]
    [InlineData("different collider")]
    public void UnsafeCollisionLinksBlockPoseEditsWithoutWriting(string problem)
    {
        using var dir = new TempDir();
        var zone = Map(problem);
        var check = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var world = refs!.AssetRanges.Single(r => r.GraphicsWorld != null);
        var plan = new WaWPs3SavePlan(dir.Write("source.zone", zone), check.Catalog, new Dictionary<int, byte[]>());
        var snapshot = zone.ToArray();
        Assert.Throws<InvalidDataException>(() => plan.ApplyPlacement(zone, world, 1, new(new(5), Vector3.Zero, 1)));
        Assert.Equal(snapshot, zone);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovesOnlySelectedPairsAndRemapsSharedTreeAndShadowIndices(bool multiple)
    {
        using var dir = new TempDir();
        var zone = Map();
        var snapshot = zone.ToArray();
        var check = WaWPs3Validator.VerifyStructure(zone, out var refs);
        Assert.Empty(check.Issues);
        var world = refs!.AssetRanges.Single(r => r.GraphicsWorld != null);
        var plan = new WaWPs3SavePlan(dir.Write("source.zone", zone), check.Catalog, new Dictionary<int, byte[]>());
        var result = plan.RemovePlacements(zone, world.PoolOffset, multiple ? [2, 1] : [1]);
        Assert.Equal(snapshot, zone);
        string path = Path.Combine(dir.Path, "saved.zone");
        string ff = Path.Combine(dir.Path, "saved.ff");
        Assert.Equal(3, WaWPs3VerifiedSave.Save(result, path, ff, plan));
        var saved = File.ReadAllBytes(path);
        WaWPs3Validator.VerifyStructure(saved, out var after);
        var map = after!.AssetRanges.Single(r => r.GraphicsWorld != null).GraphicsWorld!;
        var collision = after.AssetRanges.Single(r => r.CollisionMap.HasValue).CollisionMap!.Value.StaticModels;
        float[] expected = multiple ? [1] : [1, 3];
        Assert.Equal(expected, map.Models.Select(m => ReadSingleBigEndian(saved.AsSpan(m.InstanceOffset + 4))));
        Assert.Equal(expected.Reverse(), collision.Select(c => c.Origin.X));
        var trees = Assert.Single(map.Data!.Cells).Trees;
        Assert.Equal(expected.Length, trees.Read(saved, 0).ModelCount);
        var slice = trees.Read(saved, 1);
        Assert.Equal(expected.Length - 1, slice.ModelCount);
        // One earlier collider disappeared and the compacted slice starts at the second ushort.
        Assert.Equal(multiple ? 0u : ListAddress - 80 + 2, slice.ModelIndices);
        var shadows = Assert.Single(map.Data.Shadows).Models;
        Assert.Equal(expected.Length, shadows.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(i, ReadUInt16BigEndian(saved.AsSpan(trees.Offset + 80 + i * 2)));
            Assert.Equal(expected.Length - 1 - i, shadows.Read(saved, i));
        }
        result[map.Models[0].BoundsOffset] ^= 1;
        Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(result, path, ff, plan));
        Assert.Equal(saved, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("ambiguous")]
    [InlineData("shared")]
    [InlineData("rotation")]
    [InlineData("sector")]
    [InlineData("index")]
    [InlineData("missing")]
    [InlineData("alias")]
    public void RefusesUnsafeRemovalWithoutChangingSource(string problem)
    {
        using var dir = new TempDir();
        byte[] zone = Map(problem);
        var check = WaWPs3Validator.VerifyStructure(zone, out var refs);
        var world = refs!.AssetRanges.Single(r => r.GraphicsWorld != null);
        var plan = new WaWPs3SavePlan(dir.Write("source.zone", zone), check.Catalog, new Dictionary<int, byte[]>());
        var snapshot = zone.ToArray();
        var error = Assert.Throws<InvalidDataException>(() => plan.RemovePlacements(zone, world.PoolOffset, [1]));
        if (problem == "alias") Assert.Contains("would lose its target", error.Message);
        Assert.Equal(snapshot, zone);
    }

    // Three pool slots, aligned clip name, three collision records, aligned world name,
    // one cell and two trees. The second tree views the last two indices of the first.
    private const uint ListAddress = 0x80000001 + 24 + 16 + 240 + 4 + 56 + 80;

    private static byte[] Map(string? problem = null)
    {
        const uint inline = uint.MaxValue;
        const uint model = 0x80000005;
        static void Word(byte[] bytes, int field, uint value) => WriteUInt32BigEndian(bytes.AsSpan(field), value);
        byte[] header = new byte[0x4C];
        Word(header, 8, 0x10B0);
        Word(header, 0x18, 0x1000);
        Word(header, 0x2C, 3);
        Word(header, 0x30, inline);
        Word(header, 0x34, (uint)CoD5AssetTypePS3.xmodel);
        Word(header, 0x38, inline);
        Word(header, 0x3C, (uint)CoD5AssetTypePS3.col_map_mp);
        Word(header, 0x40, inline);
        Word(header, 0x44, (uint)CoD5AssetTypePS3.gfx_map);
        Word(header, 0x48, inline);
        byte[] clip = new byte[0x14C];
        Word(clip, 0, inline);
        Word(clip, 16, 3);
        Word(clip, 20, inline);
        byte[] collision = new byte[240], draw = new byte[180];
        for (int i = 0; i < 3; i++)
        {
            int c = i * 80, d = i * 60;
            Word(collision, c + 4, model);
            WriteSingleBigEndian(collision.AsSpan(c + 8), problem == "ambiguous" && i == 0 ? 2 : 3 - i);
            foreach (int axis in new[] { 20, 36, 52 }) WriteSingleBigEndian(collision.AsSpan(c + axis), 1);
            WriteSingleBigEndian(draw.AsSpan(d + 4), problem == "shared" && i == 0 ? 2 : i + 1);
            Word(draw, d + 16, 1023);
            Word(draw, d + 20, 1023 << 11);
            Word(draw, d + 24, 511 << 22);
            WriteSingleBigEndian(draw.AsSpan(d + 28), 1);
            Word(draw, d + 32, model);
        }
        var bounds = new byte[84];
        if (problem == "stack target")
        {
            // Draws 0 and 1 already match colliders 1 and 2 in file order.
            for (int i = 0; i < 2; i++)
            {
                WriteSingleBigEndian(draw.AsSpan(i * 60 + 4), 2 - i);
                foreach (int side in new[] { 0, 12 })
                {
                    WriteSingleBigEndian(bounds.AsSpan(i * 28 + side), 2 - i);
                    WriteSingleBigEndian(collision.AsSpan((i + 1) * 80 + 56 + side), 2 - i);
                }
            }
        }
        if (problem is "copies" or "different draw" or "different bounds" or "different collider")
        {
            draw.AsSpan(0, 60).CopyTo(draw.AsSpan(60));
            collision.AsSpan(160, 80).CopyTo(collision.AsSpan(80));
            if (problem == "different draw") draw[0] = 1;
            if (problem == "different bounds") bounds[24] = 1;
            if (problem == "different collider") WriteSingleBigEndian(collision.AsSpan(80 + 68), 1);
        }
        if (problem == "sector") collision[1] = 1;
        if (problem == "rotation") Word(collision, 100, 0);
        if (problem == "missing") Word(collision, 88, 0);
        // A surviving instance uses the XModel slot in the collider being deleted.
        if (problem == "alias") Word(draw, 32, 0x80000001 + 24 + 16 + 80 + 4);
        byte[] world = new byte[0x330], cell = new byte[56], trees = new byte[80], light = new byte[12];
        Word(world, 4, inline);
        Word(world, 0x118, 1);
        Word(world, 0x12C, inline);
        Word(world, 0xFC, 1);
        Word(world, 0x264, inline);
        Word(world, 0x26C, 3);
        Word(world, 0x28C, 4);
        Word(world, 0x2B4, inline);
        Word(world, 0x2C0, inline);
        Word(cell, 24, 2);
        Word(cell, 28, inline);
        trees[31] = 3;
        Word(trees, 32, inline);
        trees[71] = 2;
        Word(trees, 72, ListAddress + 2);
        light[3] = 3;
        Word(light, 8, inline);
        var modelData = new byte[problem == "surfaces" ? 0xD4 + 0x24 : 0xD4];
        if (problem == "surfaces")
        {
            Word(modelData, 0x88, inline);
            Word(modelData, 0x8C, 1);
            for (int i = 0; i < 3; i++)
                WriteSingleBigEndian(modelData.AsSpan(0xD4 + 12 + i * 4), i + 1);
            Word(trees, 72, ListAddress + 0x24 + 2);
        }
        byte[] zone = [.. header, .. modelData, .. clip, .. "maps/a.d3dbsp\0"u8, .. collision,
            .. world, .. "a\0"u8, .. cell, .. trees, 0, 0, 0, 1, 0, (byte)(problem == "index" ? 3 : 2),
            .. light, 0, 2, 0, 1, 0, 0, .. bounds, .. draw];
        WriteInt32BigEndian(zone, zone.Length - 36);
        WriteInt32BigEndian(zone.AsSpan(0x18), WaWPs3Validator.VerifyStructure(zone).VerifiedBlock4);
        return zone;
    }
}
