using FastFileLib;
using FastFileLib.GameDefinitions;
using System.Numerics;
using Xunit;
using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileCLI.Tests;

public class WaWPlayerClipTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void FaceDragClampsInsideLoadedBoxAndPreservesOtherFaces(int axis)
    {
        var brush = Read(Map());
        var start = brush.Original with { BlocksPlayers = false };
        var low = brush.ResizeFace(start, axis, false, 2);
        var inset = brush.ResizeFace(low, axis, true, -3);
        Assert.Equal(2, inset.Minimum[axis]);
        Assert.Equal(7, inset.Maximum[axis]);
        Assert.Equal(low, brush.ResizeFace(inset, axis, true, 100));
        Assert.Equal(start, brush.ResizeFace(low, axis, false, -100));
        foreach (bool maximum in new[] { false, true })
        {
            var thin = brush.ResizeFace(inset, axis, maximum, maximum ? -100 : 100);
            brush.Validate(thin);
            Assert.Equal(0.125f, thin.Maximum[axis] - thin.Minimum[axis]);
            Assert.False(thin.BlocksPlayers);
            Assert.Equal(thin, brush.ResizeFace(thin, axis, maximum, 0));
        }
        Assert.Throws<InvalidDataException>(() => Read(Map(shared: true)).ResizeFace(start, axis, false, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => brush.ResizeFace(start, axis, true, float.NaN));
    }

    [Theory]
    [InlineData(0x08010000u)]
    [InlineData(0x08030200u)]
    public void ToggleRoundTripsOnlyPlayerBitAndPreservesSharedFlags(uint flags)
    {
        using var dir = new TempDir();
        var zone = Map(flags);
        var original = zone.ToArray();
        var brush = Read(zone);
        var check = WaWPs3Validator.VerifyStructure(zone);
        Assert.Empty(check.Issues);
        var plan = new WaWPs3SavePlan(dir.Write("original.zone", zone), check.Catalog, new Dictionary<int, byte[]>());
        var patch = Assert.Single(brush.Patches(zone, brush.Original with { BlocksPlayers = false }));
        Assert.Equal(brush.Offset + 12, patch.Offset);
        plan.ExpectBytes(patch.Offset, patch.Bytes);
        patch.Bytes.CopyTo(zone, patch.Offset);
        Assert.Equal(flags & ~0x10000u, ReadUInt32BigEndian(zone.AsSpan(brush.Offset + 12)));
        Assert.Single(zone.Where((value, index) => original[index] != value));
        string path = Path.Combine(dir.Path, "edited.zone");
        Assert.Equal(1, WaWPs3VerifiedSave.Save(zone, path, Path.Combine(dir.Path, "edited.ff"), plan));
        var reopened = File.ReadAllBytes(path);
        var disabled = Read(reopened);
        Assert.False(disabled.Original.BlocksPlayers);
        var restore = Assert.Single(disabled.Patches(reopened, disabled.Original with { BlocksPlayers = true }));
        restore.Bytes.CopyTo(reopened, restore.Offset);
        Assert.Equal(original, reopened);
    }

    [Fact]
    public void InsetBoxPreservesCornerOrderAndRejectsExpansionOrStaleVertices()
    {
        var zone = Map();
        var brush = Read(zone);
        Assert.True(brush.CanResize);
        var smaller = new WaWClipState(true, new(1, 2, 3), new(8, 9, 10));
        Assert.Throws<InvalidDataException>(() => brush.Validate(smaller with { Maximum = new(12) }));
        Assert.Throws<InvalidDataException>(() => brush.Validate(smaller with { Minimum = new(float.NaN) }));
        Assert.Throws<InvalidDataException>(() => brush.Validate(smaller with { Minimum = smaller.Maximum }));
        var patches = brush.Patches(zone, smaller).ToArray();
        foreach (var (offset, bytes) in patches) bytes.CopyTo(zone, offset);
        var after = Read(zone);
        Assert.True(after.CanResize);
        Assert.Equal(smaller, after.Original);
        var last = patches[^1].Offset;
        Assert.Equal(8, ReadSingleBigEndian(zone.AsSpan(last)));
        Assert.Equal(9, ReadSingleBigEndian(zone.AsSpan(last + 4)));
        Assert.Equal(10, ReadSingleBigEndian(zone.AsSpan(last + 8)));
        zone[last] ^= 1;
        Assert.Throws<InvalidDataException>(() => after.Patches(zone, smaller with { Minimum = new(2, 3, 4) }).ToArray());
    }

    [Fact]
    public void RejectsNonPlayerMasksAndUnsafeGeometry()
    {
        Assert.Empty(Clips(Map(0x08020000)));
        Assert.Empty(Clips(Map(0x08010001)));
        Assert.Empty(Clips(Map(mismatch: true)));
        Assert.Empty(Clips(Map(inline: true)));
        Assert.False(Read(Map(0x08030200)).CanResize);
        Assert.False(Read(Map(shared: true)).CanResize);
        Assert.False(Read(Map(duplicate: true)).CanResize);
    }

    private static WaWPlayerClip Read(byte[] zone) => Assert.Single(Clips(zone));

    private static IReadOnlyList<WaWPlayerClip> Clips(byte[] zone)
    {
        WaWPs3Validator.VerifyStructure(zone, out var refs);
        return WaWPlayerClip.Read(zone, refs!.AssetRanges.Single().CollisionMap!.Value);
    }

    private static byte[] Map(uint flags = 0x08010000, bool mismatch = false, bool shared = false,
        bool duplicate = false, bool inline = false)
    {
        const uint marker = uint.MaxValue;
        static void Word(byte[] data, int offset, uint value) => WriteUInt32BigEndian(data.AsSpan(offset), value);
        byte[] header = new byte[0x3C];
        Word(header, 8, 0x10B0);
        Word(header, 0x18, 4096);
        Word(header, 0x2C, 1);
        Word(header, 0x30, marker);
        Word(header, 0x34, (uint)CoD5AssetTypePS3.col_map_sp);
        Word(header, 0x38, marker);
        byte[] map = new byte[0x14C];
        Word(map, 0x18, 1);
        Word(map, 0x1C, marker);
        Word(map, 0x40, inline ? 2u : 1u);
        Word(map, 0x44, marker);
        Word(map, 0x48, 1);
        Word(map, 0x4C, marker);
        Word(map, 0x60, 8);
        Word(map, 0x64, marker);
        map[0x9D] = shared ? (byte)2 : (byte)1;
        Word(map, 0xA0, marker);
        byte[] material = new byte[72];
        "clip_player"u8.CopyTo(material);
        Word(material, 68, mismatch ? 0u : flags);
        // Block 4 starts with the 8-byte pool, material and 2-byte brush index.
        byte[] node = new byte[20];
        node[3] = 1;
        Word(node, 4, flags);
        Word(node, 8, 0x80000001 + 80);
        byte[] extra = inline ? [.. node, 0, 0] : [];
        if (inline) Word(extra, 8, marker);
        byte[] brush = new byte[80], points = new byte[96];
        Word(brush, 12, flags);
        for (int axis = 0; axis < 3; axis++)
        {
            WriteSingleBigEndian(brush.AsSpan(16 + axis * 4), 10);
            for (int i = 0; i < 8; i++)
                if ((i & (1 << axis)) != 0 && !(duplicate && i == 7))
                    WriteSingleBigEndian(points.AsSpan(i * 12 + axis * 4), 10);
        }
        Word(brush, 72, 8);
        Word(brush, 76, 0x80000001 + (inline ? 128u : 104u));
        byte[] other = shared ? brush : [];
        byte[] zone = [.. header, .. map, .. material, 0, 0, .. node, .. extra, .. points, .. brush, .. other];
        Word(zone, 0, (uint)zone.Length - 36);
        Word(zone, 0x18, (uint)WaWPs3Validator.VerifyStructure(zone).VerifiedBlock4);
        return zone;
    }
}
