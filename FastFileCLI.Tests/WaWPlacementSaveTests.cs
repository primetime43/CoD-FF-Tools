using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;
using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileCLI.Tests;

public class WaWPlacementSaveTests
{
    [Fact]
    public void SaveReopensPlacementAfterRawResizeAndProtectsOtherBytes()
    {
        using var dir = new TempDir();
        var data = CreateZone();
        var original = WaWPs3Validator.VerifyStructure(data, out var references);
        var world = references!.AssetRanges.Single(a => a.GraphicsWorld != null);
        var raw = new Dictionary<int, byte[]> { [0x44] = "longer"u8.ToArray() };
        var plan = new WaWPs3SavePlan(dir.Write("original.zone", data), original.Catalog, raw);
        var requested = new WaWPropPose(new(12, -7, 4), new(-20, 32, 13), 1.5f);
        plan.ApplyPlacement(data, world, 0, requested);
        var grown = WaWPs3RawFileEditor.Replace(data, raw);
        string zone = Path.Combine(dir.Path, "result.zone");
        string ff = Path.Combine(dir.Path, "result.ff");
        Assert.Equal(2, WaWPs3VerifiedSave.Save(grown, zone, ff, plan));

        var saved = File.ReadAllBytes(zone);
        WaWPs3Validator.VerifyStructure(saved, out var reopened);
        var instance = reopened!.AssetRanges.Single(a => a.GraphicsWorld != null).GraphicsWorld!.Models.Single();
        Assert.True(instance.InstanceOffset > world.GraphicsWorld!.Models[0].InstanceOffset);
        Assert.True(instance.TryReadTransform(saved, out var matrix));
        Assert.Equal(requested.Position, matrix.Translation);
        Assert.True(instance.TryReadPose(saved, out var angles, out float scale));
        Assert.Equal(requested.Scale, scale);
        Assert.True(Vector3.Distance(requested.Angles, angles) < 0.15f);
        Assert.Equal(0x12, saved[instance.BoundsOffset + 24]);
        for (int i = 0; i < 8; i++)
        {
            var corner = Vector3.Transform(new Vector3((i & 1) == 0 ? -1 : 2, (i & 2) == 0 ? -1 : 2, (i & 4) == 0 ? -1 : 2), matrix);
            for (int axis = 0; axis < 3; axis++)
            {
                int offset = instance.BoundsOffset + 4 * axis;
                Assert.InRange(corner[axis], ReadSingleBigEndian(saved.AsSpan(offset)) - 1e-5f,
                    ReadSingleBigEndian(saved.AsSpan(offset + 12)) + 1e-5f);
            }
        }

        var verifiedFile = File.ReadAllBytes(ff);
        foreach (int offset in new[] { instance.InstanceOffset + 4, instance.InstanceOffset + 0x10,
            instance.BoundsOffset, instance.BoundsOffset + 24 })
        {
            var corrupted = grown.ToArray();
            corrupted[offset] ^= 1;
            Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(corrupted, zone, ff, plan));
            Assert.Equal(verifiedFile, File.ReadAllBytes(ff));
            Assert.Equal(saved, File.ReadAllBytes(zone));
        }
    }

    [Fact]
    public void TranslationMovesBoundsAndPreservesAxesAndInvalidRequestsLeaveDataIntact()
    {
        using var dir = new TempDir();
        var data = CreateZone();
        var original = WaWPs3Validator.VerifyStructure(data, out var references);
        var world = references!.AssetRanges.Single(a => a.GraphicsWorld != null);
        var instance = Assert.Single(world.GraphicsWorld!.Models);
        // Slightly off-unit original axis with the same Euler angles. Repacking would change it.
        WriteUInt32BigEndian(data.AsSpan(instance.InstanceOffset + 16), 1022);
        var plan = new WaWPs3SavePlan(dir.Write("original.zone", data), original.Catalog, new Dictionary<int, byte[]>());
        var pose = new WaWPropPose(new(12, -7, 4), Vector3.Zero, 1);
        var before = data.ToArray();
        Assert.Throws<InvalidDataException>(() => plan.ApplyPlacement(data, world, 1, pose));
        Assert.Throws<InvalidDataException>(() => plan.ApplyPlacement(data, world, 0, pose with { Scale = 0 }));
        Assert.Throws<InvalidDataException>(() => plan.ApplyPlacement(data, world, 0, pose with { Angles = new(float.NaN) }));
        var stale = data.ToArray();
        stale[instance.BoundsOffset + 24] ^= 1;
        Assert.Throws<InvalidDataException>(() => plan.ApplyPlacement(stale, world, 0, pose));
        Assert.Equal(before, data);
        plan.ApplyPlacement(data, world, 0, pose);
        int axes = instance.InstanceOffset + 0x10;
        Assert.Equal(before[axes..], data[axes..]);
        Assert.Equal(11, ReadSingleBigEndian(data.AsSpan(instance.BoundsOffset)));
        Assert.Equal(-5, ReadSingleBigEndian(data.AsSpan(instance.BoundsOffset + 16)));
    }

    private static byte[] CreateZone()
    {
        byte[] header = new byte[0x44];
        WriteUInt32BigEndian(header.AsSpan(8), 0x10B0);
        WriteUInt32BigEndian(header.AsSpan(0x18), 0x1000);
        WriteUInt32BigEndian(header.AsSpan(0x2C), 2);
        WriteUInt32BigEndian(header.AsSpan(0x30), uint.MaxValue);
        WriteUInt32BigEndian(header.AsSpan(0x34), (uint)CoD5AssetTypePS3.rawfile);
        WriteUInt32BigEndian(header.AsSpan(0x38), uint.MaxValue);
        WriteUInt32BigEndian(header.AsSpan(0x3C), (uint)CoD5AssetTypePS3.gfx_map);
        WriteUInt32BigEndian(header.AsSpan(0x40), uint.MaxValue);
        byte[] world = new byte[0x330];
        WriteUInt32BigEndian(world.AsSpan(0x26C), 1);
        WriteUInt32BigEndian(world.AsSpan(0x2B4), uint.MaxValue);
        WriteUInt32BigEndian(world.AsSpan(0x2C0), uint.MaxValue);
        byte[] bounds = new byte[0x1C];
        bounds[24] = 0x12;
        byte[] model = new byte[0xD4];
        for (int i = 0; i < 6; i++) WriteSingleBigEndian(bounds.AsSpan(i * 4), i < 3 ? -1 : 2);
        bounds.AsSpan(0, 24).CopyTo(model.AsSpan(0x9C));
        byte[] draw = new byte[0x3C];
        WriteUInt32BigEndian(draw.AsSpan(16), 1023);
        WriteUInt32BigEndian(draw.AsSpan(20), 1023 << 11);
        WriteUInt32BigEndian(draw.AsSpan(24), 511 << 22);
        WriteSingleBigEndian(draw.AsSpan(28), 1);
        WriteUInt32BigEndian(draw.AsSpan(32), uint.MaxValue);
        byte[] inline = [255, 255, 255, 255];
        byte[] zone = [.. header, .. inline, 0, 0, 0, 2, .. inline, .. "a.gsc\0xy\0"u8, .. world, .. bounds, .. draw, .. model];
        WriteInt32BigEndian(zone, zone.Length - 36);
        WriteInt32BigEndian(zone.AsSpan(0x18), WaWPs3Validator.VerifyStructure(zone).VerifiedBlock4);
        return zone;
    }
}
