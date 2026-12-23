using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWXAnimTests
{
    [Fact]
    public void Reader_UsesTotalBoneByteAndResolvesNotetrackNamesAndTimes()
    {
        var prefix = new byte[0x34 + 3 * 4];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x24, 3);
        WriteWord(prefix, 0x28, uint.MaxValue);
        WriteWord(prefix, 0x2C, 1);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, uint.MaxValue);
        var pool = new byte[8];
        WriteWord(pool, 0, 4);
        WriteWord(pool, 4, uint.MaxValue);
        var animation = new byte[0x5C];
        WriteWord(animation, 0, uint.MaxValue);
        animation[0x0F] = 60;
        animation[0x10] = 1;
        animation[0x12] = 1;
        animation[0x1C] = 1;
        animation[0x1D] = 1;
        animation[0x1E] = 2;
        WriteWord(animation, 0x2C, BitConverter.SingleToUInt32Bits(30));
        WriteWord(animation, 0x34, uint.MaxValue);
        WriteWord(animation, 0x54, uint.MaxValue);
        var notifies = new byte[16];
        notifies[1] = 2;
        WriteWord(notifies, 4, BitConverter.SingleToUInt32Bits(0.25f));
        notifies[9] = 10; // Out-of-range script-string slot.
        WriteWord(notifies, 12, BitConverter.SingleToUInt32Bits(1f));
        byte[] zone = [.. prefix, .. "j_root\0fire\0"u8, .. pool, .. animation, .. "test_anim\0"u8, 0, 1, .. notifies];

        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        Assert.Equal(zone.Length, range.EndOffset);
        Assert.Equal("test_anim", range.Name);
        var clip = Assert.IsType<WaWXAnim>(range.Animation);
        Assert.Equal(1, clip.BoneCount);
        Assert.Equal("j_root", Assert.Single(clip.Bones).Name);
        Assert.Equal(2, clip.Duration);
        Assert.True(clip.Loops);
        Assert.Equal("fire", clip.Notifies[0].Name);
        Assert.Equal(15, clip.Notifies[0].Frame(clip.FrameCount));
        Assert.Null(clip.Notifies[1].Name);
        Assert.Empty(WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true).AssetRanges);
    }

    [Fact]
    public void Decoder_SamplesPs3PackedRotationRatiosAndBoneTranslations()
    {
        var zonePrefix = new byte[0x3C];
        WriteWord(zonePrefix, 0x18, 0x1000);
        WriteWord(zonePrefix, 0x2C, 1);
        WriteWord(zonePrefix, 0x30, uint.MaxValue);
        WriteWord(zonePrefix, 0x34, 4);
        WriteWord(zonePrefix, 0x38, uint.MaxValue);
        var header = new byte[0x5C];
        WriteWord(header, 0, uint.MaxValue);
        header[5] = 7;
        header[7] = 3;
        header[9] = 3;
        header[13] = 2;
        header[15] = 2;
        header[0x14] = 1;
        header[0x15] = 1;
        header[0x16] = 1;
        header[0x1B] = 1;
        header[0x1C] = 2;
        header[0x1D] = 3;
        header[0x1F] = 2;
        WriteWord(header, 0x24, 6);
        WriteWord(header, 0x2C, BitConverter.SingleToUInt32Bits(30));
        foreach (int field in new[] { 0x34, 0x38, 0x3C, 0x40, 0x44, 0x4C })
            WriteWord(header, field, uint.MaxValue);
        byte[] translations = new byte[12];
        for (int i = 0; i < 3; i++)
            WriteWord(translations, i * 4, BitConverter.SingleToUInt32Bits(i + 1));
        byte[] zone = [.. zonePrefix, .. header, .. "sample\0"u8, 0, 0, 0, 0, 0, 0,
            0, 2, 0, 2, 0, 1, 2, 0, 1, 0, 1, 0xE0, 0, .. translations,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x20, 0,
            0, 0, 0, 0, 0x20, 0, 0, 0];
        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        var pose = Assert.IsType<WaWXAnimPose>(range.Animation!.DecodePose(zone, out string? error));
        Assert.Null(error);
        Assert.Equal(Quaternion.Identity, pose.SampleBone(0, 0).Rotation);
        Assert.Equal(new Vector3(1, 2, 3), pose.SampleBone(0, 2).Translation);
        Assert.Equal(MathF.Sqrt(.5f), pose.SampleBone(0, 1).Rotation!.Value.Z, 5);
        Assert.Equal(Quaternion.Identity, pose.SampleBone(1, 0).Rotation);
        Assert.InRange(pose.SampleBone(1, 2).Rotation!.Value.X, 0.44723f, 0.44724f);
        Assert.Null(pose.SampleBone(1, 2).Translation);
        Assert.InRange(pose.SampleBone(2, 0).Rotation!.Value.Z, -0.70707f, -0.70706f);
        Assert.InRange(pose.SampleBone(2, 2).Rotation!.Value.W, 0.70714f, 0.70716f);

        var clip = range.Animation with { Bones = [new(0, "child"), new(0, "root"), new(0, "unused")] };
        var rig = Assert.IsType<WaWXAnimRig>(WaWXAnimRig.Match(clip,
        [
            new(0, null, 0, "root", Vector3.Zero) { BindRotation = Quaternion.Identity },
            new(1, 0, 0, "child", new Vector3(0, 0, 4)) { BindRotation = Quaternion.Identity }
        ]));
        Assert.Equal(new Vector3(1, 2, 7), rig.Sample(pose, 0, false)[1]);

        var attached = rig.Attach(clip,
        [
            new(0, null, 0, "root", new Vector3(0, 0, -2)) { BindRotation = Quaternion.Identity },
            new(1, 0, 0, "child", new Vector3(0, 0, 2)) { BindRotation = Quaternion.Identity },
            new(2, 1, 0, "detail", new Vector3(0, 1, 2)) { BindRotation = Quaternion.Identity }
        ], "root", mergeSharedBones: true);
        Assert.NotNull(attached);
        var (assembly, bind) = attached.Value;
        Assert.Equal(new Vector3(0, 0, 2), bind.Translation);
        Assert.Equal(2, assembly.MatchedTrackCount);
        var assembledPose = assembly.Sample(pose, 0, false);
        Assert.Equal(assembledPose[1], assembledPose[3]);
        Assert.Equal(new Vector3(1, 3, 7), assembledPose[4]);
    }

    [Fact]
    public void Rig_AcceptsAWeaponPartWithItsOwnTracks()
    {
        var clip = new WaWXAnim(20, 30, false, false, 3, 0,
            [new(1, "j_gun"), new(2, "j_pin"), new(3, "tag_weapon")], []);
        WaWModelBone[] weapon =
        [
            new(0, null, 10, "J_GUN", Vector3.Zero) { BindRotation = Quaternion.Identity },
            new(1, 0, 11, "j_pin", Vector3.UnitZ) { BindRotation = Quaternion.Identity }
        ];
        var rig = Assert.IsType<WaWXAnimRig>(WaWXAnimRig.Match(clip, weapon));
        Assert.Equal(2, rig.MatchedTrackCount);
        Assert.Null(WaWXAnimRig.Match(clip, [weapon[0]]));
    }

    private static void WriteWord(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
