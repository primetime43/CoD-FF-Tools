using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using FastFileLib.Iw4;
using Xunit;

namespace FastFileCLI.Tests;

/// <summary>
/// Tests the IW4 (MW2 PS3) zone reader (<see cref="Iw4ZoneReader"/>), the faithful port of
/// Jacob Schroeder's read pipeline + deferred-resolution engine
/// (https://github.com/jacob-schroeder/FastFile).
///
/// Uses a hand-built synthetic zone (no copyrighted FF): a 52-byte big-endian header, one
/// script string, then a 2-asset pool (RawFile, Localize) with their inline bodies. This
/// exercises ParseHeader, script-string resolution, the asset-pool walk, the body readers,
/// and the deferred-resolution ordering end to end.
/// </summary>
public class Iw4ZoneReaderTests
{
    [Fact]
    public void ReadsHeader_ScriptStrings_Pool_AndFlatBodies()
    {
        var zone = BuildSyntheticZone();

        var r = new Iw4ZoneReader(zone).Read();

        // script strings
        Assert.Equal(new string?[] { "hi" }, r.AssetList.ScriptStrings);

        // asset pool (always complete)
        var assets = r.AssetList.Assets;
        Assert.Equal(2, assets.Length);
        Assert.Equal(XAssetType.RawFile, assets[0].Type);
        Assert.Equal(XAssetType.Localize, assets[1].Type);

        // both bodies are flat types with readers, so the walk completes
        Assert.Null(r.StoppedAtType);
        Assert.Null(r.Error);

        var raw = Assert.IsType<RawFile>(assets[0].XAssetPtr!.Result);
        Assert.Equal("raw", raw.Name);
        Assert.Equal(5, raw.Len);
        // offsets the editor's save path relies on: header struct at 0x4B, body at 0x5F
        Assert.Equal(0x4B, raw.Offset);
        Assert.Equal(0x5F, raw.DataOffset);
        Assert.Equal(5, raw.OnDiskSize);

        var loc = Assert.IsType<LocalizeEntry>(assets[1].XAssetPtr!.Result);
        Assert.Equal("VAL", loc.Value);
        Assert.Equal("KEY", loc.Name); // localize "name" is the reference key
    }

    [Fact]
    public void BodyWalk_StopsAtFirstTypeWithoutReader()
    {
        // UiMap has no ported body reader, so a UiMap at asset #0 halts the walk cleanly.
        var zone = BuildSyntheticZone(firstAssetType: (int)XAssetType.UiMap);

        var r = new Iw4ZoneReader(zone).Read();

        Assert.Equal(XAssetType.UiMap, r.AssetList.Assets[0].Type);
        Assert.Equal(XAssetType.UiMap, r.StoppedAtType);
        Assert.Equal(0, r.StoppedAtIndex);
        Assert.Null(r.Error);
        // the unread asset never got a resolved body
        Assert.False(r.AssetList.Assets[0].XAssetPtr!.IsResolved);
    }

    [Fact]
    public void UnknownZone_RequiresExplicitLayout()
    {
        using var dir = new TempDir();
        var path = dir.Write("unknown.zone", BuildSyntheticZone());
        Assert.Contains("detected Unknown", CliRunner.Run("assets", path).Stdout);
        var result = CliRunner.Run("assets", path, "--mw2-ps3");
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Bodies walked: 2 / 2", result.Stdout);
        Assert.Contains("Walk reached the declared end", CliRunner.Run("zoneheader", path, "--mw2-ps3").Stdout);
    }

    [Fact]
    public void Iw4PoseReadsBigEndianKeysResolvesNamesAndRejectsInvalidFrameOrder()
    {
        var root = new byte[0x58];
        root[5] = 3; // translation track index followed by two key frames
        root[7] = 1;
        root[9] = root[11] = 6;
        root[15] = 2;
        root[16] = root[17] = root[24] = root[28] = 1;
        BinaryPrimitives.WriteSingleBigEndian(root.AsSpan(40), 30);
        BinaryPrimitives.WriteSingleBigEndian(root.AsSpan(44), 15);
        foreach (int field in new[] { 48, 52, 56, 60, 68 }) root.AsSpan(field, 4).Fill(255);
        var vectors = new byte[24];
        BinaryPrimitives.WriteSingleBigEndian(vectors, 10);
        BinaryPrimitives.WriteSingleBigEndian(vectors.AsSpan(12), 2);
        byte[] body = [.. root, 0, 1, 0, 0, 2, 0, 1, .. vectors, 0, 0, 0, 4, 0, 0];
        var walk = ReadFirstBody(XAssetType.XAnim, body);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var parts = Assert.IsType<XAnimParts>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        var clip = parts.Preview([null, "root"]);
        Assert.Equal("root", Assert.Single(clip.Bones).Name);
        Assert.True(clip.Loops);
        byte[] zone = [.. new byte[parts.Offset], .. body];
        var pose = clip.DecodePose(zone, out var error);
        Assert.Null(error);
        Assert.NotNull(pose);
        Assert.Equal(14f, pose.SampleBone(0, 1).Translation!.Value.X);
        zone[parts.TrackDataOffset + 2] = 0;
        Assert.Null(clip.DecodePose(zone, out error));
        Assert.Contains("Invalid frame", error);
        Assert.Null(clip.DecodePose(zone[..^1], out _));
    }

    [Fact]
    public void SoundAliasesKeepSeekOffsetsSeparateFromArchiveOffsets()
    {
        var root = new byte[12];
        root.AsSpan(0, 8).Fill(255);
        root[11] = 2;
        var rows = new byte[200];
        rows.AsSpan(20, 4).Fill(255);
        rows.AsSpan(120, 4).Fill(255);
        BinaryPrimitives.WriteSingleBigEndian(rows.AsSpan(28), 0.75f);
        var file = new byte[16];
        file[0] = file[1] = 1;
        file.AsSpan(4, 4).Fill(255);
        file[7] = 254;
        var sound = new byte[28];
        sound.AsSpan(0, 4).Fill(255);
        sound[7] = 4;
        sound[19] = 1;
        sound.AsSpan(20, 8).Fill(255);
        var stream = new byte[16];
        stream[0] = 2;
        stream[1] = stream[7] = 1;
        stream[11] = 8;
        stream[15] = 4;
        byte[] body = [.. root, .. "effect\0"u8, .. rows, .. file, .. sound, .. "click\0"u8,
            0, 0, 0, 0, 255, 251, 176, 68, .. stream];
        var result = ReadFirstBody(XAssetType.Sound, body);
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var list = Assert.IsType<SoundList>(result.AssetList.Assets[0].XAssetPtr!.Result);
        var aliases = list.Aliases.Aliases;
        Assert.Equal(0.75f, aliases[0].VolumeMin);
        var loaded = aliases[0].File!.Loaded!;
        Assert.Equal("click", loaded.Name);
        Assert.Equal(0u, Assert.Single(loaded.Table));
        Assert.Equal(loaded.TableOffset + 4, loaded.EmbeddedOffset);
        Assert.Equal(255, body[loaded.EmbeddedOffset!.Value - list.Offset]);
        var range = aliases[1].File!.Iw4Stream!.Value;
        Assert.Equal(new AudioStreamRange(1, 8, 4), range);
        using var archive = new System.IO.MemoryStream([.. new byte[8], 1, 2, 3, 4]);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, range.Read(archive));
        Assert.Throws<System.IO.InvalidDataException>(() => (range with { Offset = uint.MaxValue }).Read(archive));
        Assert.Contains("seek table", ReadFirstBody(XAssetType.LoadedSound,
            [.. sound[..16], 255, 255, 255, 255, .. sound[20..], 0]).Error);
    }

    [Fact]
    public void Iw4RigidSkinValidatesBoneOffsets()
    {
        var model = ModelBody(0x15, -1);
        int surface = 0x120 + 36;
        model[surface + 51] = 1;
        model.AsSpan(surface + 52, 4).Fill(255);
        byte[] body = [.. model[..^6], 0, 64, 0, 3, .. new byte[8], .. model[^6..]];
        var zone = ModelZone(body);
        var result = new Iw4ZoneReader(zone).Read();
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var part = Assert.Single(Assert.Single(Assert.Single(result.Models).Lods).Surfaces);
        Assert.True(part.TryReadSkin(zone, 2, out var weights));
        Assert.Equal(3, weights.Length);
        Assert.All(weights, w => Assert.Equal(1, w.Bone0));
        Assert.False(part.TryReadSkin(zone, 1, out _));
        zone[part.IndexOffset - 11] = 65;
        Assert.False(part.TryReadSkin(zone, 2, out _));
    }

    [Theory]
    [InlineData(XAssetType.VertexShader, 12)]
    [InlineData(XAssetType.PixelShader, 24)]
    public void StandaloneShadersReadNameAndProgramBeforeNextSlot(XAssetType type, int size)
    {
        var root = new byte[size];
        root.AsSpan(0, 8).Fill(255);
        root[11] = 4;
        var read = ReadFirstBody(type, [.. root, .. "shader\0"u8, 1, 2, 3, 4]);
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var shader = read.AssetList.Assets[0].XAssetPtr!.Result;
        Assert.Equal("shader", shader!.GetDisplayName);
        var program = shader is MaterialVertexShader vs ? vs.ProgramData : ((MaterialPixelShader)shader).ProgramData;
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, program!.Result);
        root[8] = 0x7F;
        Assert.Contains("Shader program data size", ReadFirstBody(type, root).Error);
    }

    [Fact]
    public void StandalonePhysicsAndSurfacesShareNestedReaders()
    {
        var physics = new byte[72 + 68];
        physics[7] = 1;
        physics.AsSpan(8, 4).Fill(255);
        var read = ReadFirstBody(XAssetType.PhysCollmap, physics);
        Assert.True(read.ReachedPayloadEnd, read.Error);
        Assert.Equal(1, Assert.IsType<PhysCollmap>(read.AssetList.Assets[0].XAssetPtr!.Result).GeometryCount);
        physics[75] = 2;
        Assert.Contains("brush pointer", ReadFirstBody(XAssetType.PhysCollmap, physics).Error);

        var surfaces = ModelBody(0x15, -1)[0x120..];
        read = ReadFirstBody(XAssetType.XModelSurfs, surfaces);
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var group = Assert.IsType<XModelSurfs>(read.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.True(Assert.Single(group.Surfaces!.Result!).HasGeometry);
        surfaces[^1] = 3;
        Assert.Contains("Invalid XSurface index", ReadFirstBody(XAssetType.XModelSurfs, surfaces).Error);
    }

    [Theory]
    [InlineData(0x40000109, true)]
    [InlineData(0x40000105, false)]
    [InlineData(0x30000109, false)]
    [InlineData(0x40010109, false)]
    public void HudPreviewRequiresConsistentLargeSlotsAndPreservesPointers(int last, bool match)
    {
        static byte[] Menu(string name)
        {
            var root = new byte[752];
            root.AsSpan(0, 4).Fill(255);
            byte[] label = [.. System.Text.Encoding.ASCII.GetBytes(name), 0];
            if (!name.StartsWith("score_", StringComparison.Ordinal))
                return [.. root, .. label];

            root[187] = 1;
            root.AsSpan(296, 4).Fill(255);
            var item = new byte[460];
            bool sd = name == "score_sd";
            BinaryPrimitives.WriteInt32BigEndian(item.AsSpan(300), sd ? -1 : 0x40000201);
            byte[] text = sd ? "@TEST_PROMPT\0"u8.ToArray() : [];
            return [.. root, .. label, 255, 255, 255, 255, .. item, .. text];
        }

        byte[] header = [255,255,255,255, 0,0,0,3, 255,255,255,255];
        byte[] sd = [.. header, .. "other/source.menu\0"u8, .. Enumerable.Repeat((byte)255, 12),
            .. Menu("fullscreen"), .. Menu("score_sd"), .. Menu("minimap")];
        var slots = new byte[12];
        BinaryPrimitives.WriteInt32BigEndian(slots, 0x40000101);
        BinaryPrimitives.WriteInt32BigEndian(slots.AsSpan(4), -1);
        BinaryPrimitives.WriteInt32BigEndian(slots.AsSpan(8), last);
        byte[] hd = [.. header, .. "other/alternate.menu\0"u8, .. slots, .. Menu("score_hd")];
        var read = new Iw4ZoneReader(PairZone(XAssetType.MenuFile, sd, XAssetType.MenuFile, hd, 4096)).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var list = Assert.IsType<MenuList>(read.AssetList.Assets[1].XAssetPtr!.Result);
        if (match)
            Assert.Same(read.AssetList.Assets[0].XAssetPtr!.Result, list.InferredHudSource);
        else
            Assert.Null(list.InferredHudSource);
        Assert.Null(list.Menus!.Result![2].Result);
        Assert.Equal(last, list.Menus.Result[2].Raw);
        var item = list.Menus.Result[1].Result!.Items!.Result![0].Result!;
        Assert.Equal(match ? "@TEST_PROMPT" : null, item.InferredText);
        Assert.Null(item.Text!.Result);
        Assert.Equal(0x40000201, item.Text.Raw);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedMenuLabelsRequireConsistentControlOrder(bool reversed)
    {
        static byte[] ListBody(bool shared, bool reversed)
        {
            var root = new byte[752];
            root[187] = 4;
            root.AsSpan(296, 4).Fill(255);
            var data = new List<byte>
            {
                255,255,255,255, 0,0,0,1, 255,255,255,255,
                (byte)(shared ? 'b' : 'a'), 0, 255,255,255,255,
            };
            data.AddRange(root);
            data.AddRange(Enumerable.Repeat((byte)255, 16));
            for (int i = 0; i < 4; i++)
            {
                var item = new byte[460];
                BinaryPrimitives.WriteSingleBigEndian(item.AsSpan(28), i * 20);
                int address = 0x40001001 + (reversed ? 3 - i : i) * 512;
                BinaryPrimitives.WriteInt32BigEndian(item.AsSpan(300), shared ? address : -1);
                data.AddRange(item);
                if (!shared) data.AddRange(new byte[] { (byte)'@', (byte)('A' + i), 0 });
            }
            return data.ToArray();
        }

        var zone = PairZone(XAssetType.MenuFile, ListBody(false, false),
            XAssetType.MenuFile, ListBody(true, reversed), 8192);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var list = Assert.IsType<MenuList>(walk.AssetList.Assets[1].XAssetPtr!.Result);
        var items = list.Menus!.Result![0].Result!.Items!.Result!;
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(reversed ? null : $"@{(char)('A' + i)}", items[i].Result!.InferredText);
            Assert.Null(items[i].Result!.Text!.Result);
        }
    }

    [Theory]
    [InlineData(36, 0, true)]
    [InlineData(40, 0, false)]
    [InlineData(36, 4, false)]
    public void LayerHintsRequireStatementAndMaterialAgreement(int stride, int shift, bool match)
    {
        static void Put(byte[] buffer, int field, int value) =>
            BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(field), value);
        byte[] root = new byte[752];
        Put(root, 184, 5);
        Put(root, 296, -1);
        byte[] list = [255,255,255,255, 0,0,0,1, 255,255,255,255, .. "layers\0"u8,
            255,255,255,255, .. root, .. Enumerable.Repeat((byte)255, 20)];
        var body = new List<byte>(list);
        const int anchor = 0x40001001;
        const int handle = anchor + 72 + 172;
        const int next = handle + 460 + 4 + 32;
        for (int i = 0; i < 5; i++)
        {
            var item = new byte[460];
            Put(item, 172, i switch { 0 => 0, 1 or 2 => -1, 3 => handle, _ => next + shift });
            if (i < 3)
            {
                Put(item, 396, 4);
                Put(item, 400, -1);
            }
            body.AddRange(item);
            if (i >= 3) continue;
            if (i != 0)
            {
                var material = new byte[168];
                Put(material, 0, -1);
                body.AddRange(material);
                body.AddRange(new byte[] { (byte)',', (byte)('a' + i), 0 });
            }
            byte[] expressions = new byte[32];
            for (int j = 0; j < 4; j++)
            {
                Put(expressions, j * 8, j);
                Put(expressions, j * 8 + 4, i == 0 && j % 2 == 0 ? -1 : anchor + (j / 2) * stride);
            }
            body.AddRange(expressions);
            if (i != 0) continue;
            var statement = new byte[36];
            Put(statement, 0, 1);
            Put(statement, 4, -1);
            body.AddRange(statement);
            body.AddRange(statement);
        }
        var zone = PairZone(XAssetType.MenuFile, body.ToArray(), XAssetType.Localize, new byte[8], 8192);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var menus = Assert.IsType<MenuList>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        var items = menus.Menus!.Result![0].Result!.Items!.Result!;
        Assert.Equal(match ? ",b" : null, items[3].Result!.InferredBackground?.GetDisplayName);
        Assert.Equal(match ? ",c" : null, items[4].Result!.InferredBackground?.GetDisplayName);
        Assert.Null(items[3].Result!.Window!.Background!.Result);
        Assert.Equal(handle, items[3].Result!.Window!.Background!.Raw);
    }

    [Fact]
    public void StandaloneMenuAndMapEntityTextRespectNextSlot()
    {
        var menu = new byte[752];
        menu.AsSpan(0, 4).Fill(255);
        var read = ReadFirstBody(XAssetType.Menu, [.. menu, .. "settings\0"u8]);
        Assert.True(read.ReachedPayloadEnd, read.Error);
        Assert.Equal("settings", Assert.IsType<MenuDef>(read.AssetList.Assets[0].XAssetPtr!.Result).GetDisplayName);
        menu[187] = 1;
        Assert.Contains("Invalid PS3 item array", ReadFirstBody(XAssetType.Menu, menu).Error);
        var root = new byte[44];
        root.AsSpan(0, 8).Fill(255);
        root[11] = 3;
        read = ReadFirstBody(XAssetType.MapEnts, [.. root, .. "map\0{}\0"u8]);
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var map = Assert.IsType<MapEntities>(read.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal("map", map.GetDisplayName);
        Assert.Equal(2, map.EntityTextLength);
        Assert.Contains("Unterminated", ReadFirstBody(XAssetType.MapEnts, [.. root, .. "map\0{}!"u8]).Error);
    }

    [Theory]
    [InlineData(-1, 24 + 0x1EC)] // pointer cell inside the definition
    [InlineData(-2, 24 + 0x684)] // reserved insert cell
    public void LargeWeaponAliasUsesChildOrderWithoutGrantingSharedEdits(int marker, int address)
    {
        const int definition = 24;
        int capacity = definition + 0x684 + (marker == -2 ? 4 : 0);
        var variant = new byte[0x74];
        var def = new byte[0x684];
        var shared = new byte[0x74];
        BinaryPrimitives.WriteInt32BigEndian(variant.AsSpan(4), -1);
        BinaryPrimitives.WriteInt32BigEndian(def.AsSpan(0x1EC), marker);
        BinaryPrimitives.WriteInt32BigEndian(variant.AsSpan(0x48), 0x40000001 + address);
        BinaryPrimitives.WriteInt32BigEndian(shared.AsSpan(4), 0x40000001 + definition);
        // A material alias must not dereference the direct definition address.
        BinaryPrimitives.WriteInt32BigEndian(shared.AsSpan(0x48), 0x40000001 + definition);
        byte[] zone = PairZone(XAssetType.Weapon, [.. variant, .. def, .. new byte[168]],
            XAssetType.Weapon, shared, capacity);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Equal(capacity, walk.Allocations.ReplayedLargeBytes);
        var first = Assert.IsType<WeaponVariantDef>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        var second = Assert.IsType<WeaponVariantDef>(walk.AssetList.Assets[1].XAssetPtr!.Result);
        var original = Assert.IsType<WeaponDef>(first.WeaponDefPtr!.Result);
        Assert.Same(original, second.WeaponDefPtr!.Result);
        Assert.Same(Assert.IsType<Material>(original.AmmoCounterIcon!.Result), first.killIcon!.Result);
        Assert.Null(second.killIcon!.Result);
        Assert.False(Iw4WeaponEdit.Open(zone, second.Offset).HasDefinition);
    }

    private static byte[] WeaponZone(bool definition = true)
    {
        var template = BuildSyntheticZone((int)XAssetType.Weapon);
        var variant = new byte[0x74];
        var def = new byte[0x684];
        BinaryPrimitives.WriteInt32BigEndian(variant.AsSpan(4), definition ? -1 : 0x40000001);
        BinaryPrimitives.WriteInt32BigEndian(variant.AsSpan(0x14), 0x7FC00001); // Preserve unknown float bits.
        BinaryPrimitives.WriteInt32BigEndian(def.AsSpan(0x5B4), -1);
        def[0x682] = 0xA5;
        def[0x683] = 0x5A;
        byte[] children = definition ? [.. def, .. new byte[80]] : [];
        byte[] zone = [.. template[..0x4B], .. variant, .. children, .. template[^16..]];
        BinaryPrimitives.WriteInt32BigEndian(zone, zone.Length - 0x24);
        return zone;
    }

    [Fact]
    public void WeaponEditChangesOnlySelectedBytesAndReopensTypedValues()
    {
        byte[] zone = WeaponZone();
        byte[] expected = zone.ToArray();
        const int start = 0x4B, def = start + 0x74;
        var editor = Iw4WeaponEdit.Open(zone, start);
        Assert.Equal(32 + 405 + 48 + 20, editor.Fields.Count);
        Assert.Equal(WeaponValueType.Raw, editor.Fields.Single(f => f.Address == def + 0x420).Type);
        var result = editor.Apply(zone, new Dictionary<int, string>
        {
            [start + 0x20] = "12", [start + 0x70] = "True",
            [def + 0x26C] = "850", [def + 0x488] = "-4.125",
            [def + 0x65E] = "True", [def + 0x3C] = "burst3", [def + 0x44] = "prone",
            [def + 0x684 + 76] = "1.75"
        });
        BinaryPrimitives.WriteInt32BigEndian(expected.AsSpan(start + 0x20), 12);
        expected[start + 0x70] = expected[def + 0x65E] = 1;
        BinaryPrimitives.WriteInt32BigEndian(expected.AsSpan(def + 0x26C), 850);
        BinaryPrimitives.WriteSingleBigEndian(expected.AsSpan(def + 0x488), -4.125f);
        BinaryPrimitives.WriteInt32BigEndian(expected.AsSpan(def + 0x3C), 3);
        BinaryPrimitives.WriteInt32BigEndian(expected.AsSpan(def + 0x44), 2);
        BinaryPrimitives.WriteSingleBigEndian(expected.AsSpan(def + 0x684 + 76), 1.75f);
        Assert.Equal(expected, zone);
        Assert.True(result.Variant.motionTracker);
        var parsed = result.Variant.WeaponDefPtr!.Result!;
        Assert.True(parsed.BooleanFlags.BoltAction);
        Assert.Equal(850, parsed.WeaponTimingFields[11]);
        Assert.Equal(1.75f, parsed.LocationDamageMultipliers!.Result![19]);
    }

    [Fact]
    public void WeaponEditRejectsPointersNonfiniteValuesAndStaleChangesAtomically()
    {
        var zone = WeaponZone();
        const int start = 0x4B, def = start + 0x74;
        var editor = Iw4WeaponEdit.Open(zone, start);
        var original = zone.ToArray();
        foreach (var (offset, text) in new[] { (start + 4, "0"), (def + 0x682, "True"),
            (def + 0x480, "-1"), (def + 0x484, "NaN"), (def + 0x3C, "999"), (def + 0x654, "2") })
        {
            Assert.Throws<System.IO.InvalidDataException>(() => editor.Apply(zone,
                new Dictionary<int, string> { [start + 0x20] = "42", [offset] = text }));
            Assert.Equal(original, zone);
        }
        zone[start + 0x23] = 7;
        Assert.Throws<System.IO.InvalidDataException>(() => editor.Apply(zone,
            new Dictionary<int, string> { [start + 0x20] = "4" }));
        Assert.Throws<System.IO.InvalidDataException>(() => Iw4WeaponEdit.Open(zone[..^1], start));
    }

    [Fact]
    public void WeaponSaveRejectsAnIncompleteWalkWithoutReplacingTheWorkingZone()
    {
        using var dir = new TempDir();
        var original = WeaponZone();
        var path = dir.Write("weapon.zone", original);
        Assert.Throws<System.IO.InvalidDataException>(() => Iw4VerifiedSave.Save(original[..^1], path, null));
        Assert.Equal(original, System.IO.File.ReadAllBytes(path));
        var edited = original.ToArray();
        Iw4WeaponEdit.Open(edited, 0x4B).Apply(edited, new Dictionary<int, string> { [0x4B + 0x20] = "6" });
        Assert.Equal(2, Iw4VerifiedSave.Save(edited, path, null));
        Assert.Equal(6, Iw4WeaponEdit.Open(System.IO.File.ReadAllBytes(path), 0x4B).Variant.iClipSize);
    }

    [Fact]
    public void WeaponWithSharedDefinitionCanOnlyEditItsOwnVariant()
    {
        var zone = WeaponZone(false);
        var editor = Iw4WeaponEdit.Open(zone, 0x4B);
        Assert.False(editor.HasDefinition);
        Assert.Throws<System.IO.InvalidDataException>(() => editor.Apply(zone,
            new Dictionary<int, string> { [0x4B + 0x74] = "10" }));
        var result = editor.Apply(zone, new Dictionary<int, string> { [0x4B + 0x28] = "200" });
        Assert.Equal(200, result.Variant.iFireTime);
    }

    [Fact]
    public void WeaponGameplayMatchesBigEndianDefinitionFields()
    {
        var variant = new byte[0x74];
        variant.AsSpan(4, 4).Fill(255);
        var def = new byte[0x684];
        BinaryPrimitives.WriteInt32BigEndian(def.AsSpan(0x26C), 850);
        BinaryPrimitives.WriteSingleBigEndian(def.AsSpan(0x488), -30);
        BinaryPrimitives.WriteInt32BigEndian(def.AsSpan(0x404), 2500);
        var walk = ReadFirstBody(XAssetType.Weapon, [.. variant, .. def]);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var weapon = Assert.IsType<WeaponVariantDef>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        var fields = WeaponGameplay.Read(weapon.WeaponDefPtr!.Result!).ToDictionary(f => f.Offset);
        Assert.Equal(148, fields.Count);
        Assert.Equal("reload", fields[0x26C].Name);
        Assert.Equal(850, fields[0x26C].Raw);
        Assert.Equal("-30", fields[0x488].DisplayValue);
        Assert.Equal(2500, fields[0x404].Raw);
        foreach (var field in fields.Values)
            Assert.Equal(BinaryPrimitives.ReadInt32BigEndian(def.AsSpan(field.Offset)), field.Raw);
    }

    [Fact]
    public void NotifyOnlyAnimation_LeavesFollowingBodyAligned()
    {
        var root = new byte[0x58];
        System.Array.Fill(root, (byte)255, 0, 4);
        root[15] = 1;
        root[16] = 1;
        root[0x1D] = 1;
        root[0x28] = 0x3F;
        root[0x29] = 0x80;
        System.Array.Fill(root, (byte)255, 0x50, 4);
        byte[] body = [.. root, .. "loop\0"u8, 0, 2, 0, 0, 0x3F, 0, 0, 0];
        var result = ReadFirstBody(XAssetType.XAnim, body);
        Assert.Null(result.Error);
        var anim = Assert.IsType<XAnimParts>(result.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal("loop", anim.GetDisplayName);
        Assert.Equal(1, anim.FrameCount);
        Assert.Equal(1, anim.Flags);
        Assert.Equal(1f, anim.FrameRate);
        Assert.Equal(new XAnimNotify(2, 0.5f), Assert.Single(anim.Notifications));
        Assert.Equal("KEY", result.AssetList.Assets[1].XAssetPtr!.Result!.GetDisplayName);

        root[0x50] = 0;
        Assert.Contains("notify pointer", ReadFirstBody(XAssetType.XAnim, root).Error);
        root[0x54] = 0xFF;
        Assert.Equal(XAssetType.XAnim, ReadFirstBody(XAssetType.XAnim, root).StoppedAtType);
    }

    [Fact]
    public void StandaloneModel_StopsAfterSkeletonWithoutResolvingBody()
    {
        var root = new byte[0x120];
        System.Array.Fill(root, (byte)255, 0, 4);
        root[4] = root[5] = 1;
        System.Array.Fill(root, (byte)255, 0x24, 4);
        byte[] body = [.. root, .. "model\0"u8, 0, 7, 0xAB];
        var result = ReadFirstBody(XAssetType.XModel, body);
        Assert.Null(result.Error);
        Assert.Equal(XAssetType.XModel, result.StoppedAtType);
        var asset = result.AssetList.Assets[0];
        Assert.False(asset.XAssetPtr!.IsResolved);
        var model = Assert.IsType<XModel>(asset.PartialModel);
        Assert.Equal("model", model.Name);
        Assert.Equal(7, Assert.Single(model.BoneNames!.Result!));
        Assert.Equal(model.Offset + body.Length - 1, result.EndOffset);
        root[5] = 2;
        Assert.Contains("Invalid XModel counts", ReadFirstBody(XAssetType.XModel, root).Error);
    }

    [Fact]
    public void AnimationTrackArrays_IncludeBoneIdsAndWideIndices()
    {
        var root = new byte[0x58];
        root[5] = 1;
        root[7] = 1;
        root[9] = 1;
        root[14] = 1; // 256 frames
        root[0x1C] = 1;
        root[0x27] = 2;
        root.AsSpan(0x30, 16).Fill(255);
        root.AsSpan(0x4C, 4).Fill(255);
        var result = ReadFirstBody(XAssetType.XAnim, [.. root, 0, 9, .. new byte[11]]);
        var animation = Assert.IsType<XAnimParts>(result.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal(9, Assert.Single(animation.BoneNameIds));
        Assert.Equal(11, animation.TrackDataLength);
        Assert.True(result.ReachedPayloadEnd);
        root[0x20] = 255;
        Assert.Contains("Invalid XAnim array", ReadFirstBody(XAssetType.XAnim, root).Error);
    }

    [Fact]
    public void ModelWalksInlineLodBuffersAndChecksTriangleIndices()
    {
        byte[] body = [.. ModelBody(0x15, -1), 0, 17];
        body.AsSpan(0x110, 4).Fill(255);
        var result = ReadFirstBody(XAssetType.XModel, body);
        Assert.Null(result.Error);
        Assert.True(result.ReachedPayloadEnd);
        var parsed = Assert.IsType<XModel>(result.AssetList.Assets[0].XAssetPtr!.Result);
        var mesh = Assert.Single(parsed.LodInfo[0].ModelSurfs!.Result!.Surfaces!.Result!);
        Assert.Equal(96, mesh.IndexOffset - mesh.VertexOffset);
        Assert.Equal(17, Assert.Single(parsed.SurfaceValues!.Result!));
        body[^3] = 3;
        Assert.Contains("Invalid XSurface index", ReadFirstBody(XAssetType.XModel, body).Error);
    }

    [Theory]
    [InlineData(0x15, 48)]
    [InlineData(0x10, 102)]
    public void PhysicalWalkSeparatesModelMemoryFromSerializedBytes(byte flags, int expected)
    {
        var body = ModelBody(flags, -1);
        var zone = PairZone(XAssetType.XModel, body, XAssetType.Localize, new byte[8], 100);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(12), expected);
        var read = new Iw4ZoneReader(zone).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        Assert.Equal(expected, read.Allocations.PhysicalBytes);
        var lod = Assert.Single(Assert.Single(read.Models).Lods);
        var mesh = lod.ReadMesh(zone);
        Assert.Equal(1, mesh.DecodedSurfaces);
        Assert.Equal(new System.Numerics.Vector3(1, -2, 3), mesh.Positions[0]);
        Assert.Equal(new[] { 0, 1, 2 }, mesh.Indices);
        var surface = Assert.Single(lod.Surfaces);
        Assert.Throws<InvalidDataException>(() => lod.ReadMesh(zone[..surface.IndexOffset]));
        BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(surface.VertexOffset), float.NaN);
        Assert.Throws<InvalidDataException>(() => lod.ReadMesh(zone));
    }

    [Theory]
    [InlineData(48, 0x10000001, true)]
    [InlineData(47, 0x10000001, false)]
    [InlineData(48, 0x10000002, false)]
    [InlineData(48, 0x40000001, false)]
    public void SharedAttributesRequireExactBufferAndBlockSize(int declared, int address, bool bound)
    {
        var zone = PairZone(XAssetType.XModel, ModelBody(0x15, -1),
            XAssetType.XModel, ModelBody(0x15, address), 100);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(12), declared);
        var read = new Iw4ZoneReader(zone).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var first = read.Models[0].Lods[0].Surfaces[0];
        var second = read.Models[1].Lods[0].Surfaces[0];
        Assert.Equal(-1, second.AttributeOffset);
        Assert.Equal(bound ? first.AttributeOffset : -1, second.AttributeDataOffset);
        Assert.Equal(bound ? 1 : 0, read.Allocations.ResolvedAttributes);
        var report = FastFileLib.ZoneHeaderInspector.Build(zone, FastFileLib.GameVersion.MW2,
            false, false, false, false, zone.Length);
        Assert.Equal(declared == 48 ? FastFileLib.ZoneFieldSeverity.Good : FastFileLib.ZoneFieldSeverity.Warning,
            report.Fields.Single(f => f.ByteOffset == 12).Severity);
    }

    [Fact]
    public void PhysicalWalkAlignsSoundAndImageWithoutAdvancingTheFileCursor()
    {
        var sound = new byte[28 + 65];
        sound[7] = 65;
        sound.AsSpan(24, 4).Fill(255);
        var image = new byte[80 + 3];
        image[31] = 3;
        image.AsSpan(40, 4).Fill(255);
        var result = ReadPair(XAssetType.LoadedSound, sound, XAssetType.Image, image, 100);
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var asset = Assert.IsType<GfxImage>(result.AssetList.Assets[1].XAssetPtr!.Result);
        Assert.Equal(75 + sound.Length, asset.Offset);
        Assert.Equal(128, asset.LoadDef!.Result!.PhysicalOffset);
        Assert.Equal(0, asset.LoadDef.Result.PackedImageOffset);
        Assert.Equal(131, result.Allocations.PhysicalBytes);
    }

    [Fact]
    public void PreviewRebasesLocalIndicesAndSkipsMissingPositions()
    {
        var zone = PairZone(XAssetType.XModel, ModelBody(0x15, -1), XAssetType.Localize, new byte[8], 100);
        var surface = new Iw4ZoneReader(zone).Read().Models[0].Lods[0].Surfaces[0];
        var lod = new Iw4ModelLod("test", 3, [surface, new XSurface { VertexOffset = -1 }, surface]);
        var mesh = lod.ReadMesh(zone);
        Assert.Equal(2, mesh.DecodedSurfaces);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, mesh.Indices);
        Assert.Empty(lod.ReadMesh(zone, 1).Indices);
        Assert.Throws<ArgumentOutOfRangeException>(() => lod.ReadMesh(zone, 3));
    }

    [Theory]
    [InlineData(0x40000201, 0x40000231, true)]  // exact 48-byte position stream
    [InlineData(0x40000201, 0x40000221, false)] // overlaps positions
    [InlineData(0x40000231, 0x40000201, false)] // reversed order
    [InlineData(0x40000202, 0x40000241, false)] // unaligned
    [InlineData(0x40000201, 0x40001001, false)] // outside LARGE
    public void SharedModelGeometryRequiresConsistentLargeAddresses(int positions, int indices, bool match)
    {
        var zone = ModelZone(ModelBody(0x15, -1), SharedMesh(positions, indices));
        var result = new Iw4ZoneReader(zone).Read();
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var lod = result.Models[1].Lods[0];
        var surface = Assert.Single(lod.Surfaces);
        Assert.Equal(-1, surface.VertexOffset);
        Assert.Equal(-1, surface.IndexOffset);
        Assert.Equal(match ? 2 : 0, result.Allocations.InferredLargeBuffers);
        Assert.Equal(match, surface.HasGeometry);
        var mesh = lod.ReadMesh(zone);
        Assert.Equal(match ? 1 : 0, mesh.InferredSurfaces);
        if (match)
        {
            Assert.Equal(new System.Numerics.Vector3(1, -2, 3), mesh.Positions[0]);
            Assert.Equal(new[] { 0, 1, 2 }, mesh.Indices);
        }
    }

    [Theory]
    [InlineData(0x40000231, 0)] // Position bytes alone fit, but the rigid list would overlap.
    [InlineData(0x40000241, 2)]
    public void SharedBufferSpacingIncludesInlineRigidLists(int indices, int expected)
    {
        var model = ModelBody(0x15, -1);
        const int surface = 0x120 + 36;
        model[surface + 51] = 1;
        model.AsSpan(surface + 52, 4).Fill(255);
        byte[] provider = [.. model[..^6], .. new byte[12], .. model[^6..]];
        var walk = new Iw4ZoneReader(ModelZone(provider, SharedMesh(0x40000201, indices))).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Equal(expected, walk.Allocations.InferredLargeBuffers);
    }

    [Fact]
    public void SharedMeshStaysMissingWhenTwoEarlierProvidersFit()
    {
        var body = ModelBody(0x15, -1);
        var zone = ModelZone(body, body, SharedMesh(0x40000201, 0x40000231));
        var result = new Iw4ZoneReader(zone).Read();
        Assert.True(result.ReachedPayloadEnd, result.Error);
        Assert.Equal(0, result.Allocations.InferredLargeBuffers);
        Assert.Empty(result.Models[2].Lods[0].ReadMesh(zone).Indices);
    }

    [Fact]
    public void OrderedSharedMeshesNarrowBothDirections()
    {
        var body = ModelBody(0x15, -1);
        var zone = ModelZone(body, body, SharedMesh(0x40000201, 0x40000231), SharedMesh(0x40000301, 0x40000331));
        var result = new Iw4ZoneReader(zone).Read();
        Assert.True(result.ReachedPayloadEnd, result.Error);
        Assert.Equal(4, result.Allocations.InferredLargeBuffers);
        for (int i = 0; i < 2; i++)
        {
            var source = result.Models[i].Lods[0].Surfaces[0];
            var target = result.Models[i + 2].Lods[0].Surfaces[0];
            Assert.Equal(source.VertexOffset, target.InferredVertexOffset);
            Assert.Equal(source.IndexOffset, target.InferredIndexOffset);
        }
    }

    [Theory]
    [InlineData(-2, 48, true)]
    [InlineData(-1, 48, false)]
    [InlineData(-2, 47, false)]
    public void SharedLodNeedsAnInsertCellAndMatchingPhysicalWalk(int marker, int physical, bool match)
    {
        var source = ModelBody(0x15, -1);
        BinaryPrimitives.WriteInt32BigEndian(source.AsSpan(0x48), marker);
        var target = source[..0x120];
        BinaryPrimitives.WriteInt32BigEndian(target.AsSpan(0x48), 0x40000105);
        var zone = ModelZone(source, target);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(12), physical);
        var result = new Iw4ZoneReader(zone).Read();
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var lod = result.Models[1].Lods[0];
        Assert.Empty(lod.Surfaces);
        Assert.Equal(0x40000105, lod.RawPointer);
        Assert.Equal(match ? 1 : 0, lod.ReadMesh(zone).InferredSurfaces);
        if (match) Assert.Same(result.Models[0].Lods[0], lod.InferredProvider);
    }

    [Theory]
    [InlineData(0x40000201, true)]
    [InlineData(0x40000202, false)]
    public void SharedLodCanBeNarrowedOnlyByAConsistentMaterialChain(int handle, bool consistent)
    {
        var first = ModelBody(0x15, -1);
        var second = WithHandles(-1);
        var target = WithHandles(handle)[..0x124];
        BinaryPrimitives.WriteInt32BigEndian(first.AsSpan(0x48), -2);
        BinaryPrimitives.WriteInt32BigEndian(second.AsSpan(0x48), -2);
        BinaryPrimitives.WriteInt32BigEndian(target.AsSpan(0x48), 0x40000205);
        var result = new Iw4ZoneReader(ModelZone(first, second, target)).Read();
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var lod = result.Models[2].Lods[0];
        Assert.Equal(0x40000205, lod.RawPointer);
        Assert.Same(consistent ? result.Models[1].Lods[0] : null, lod.InferredProvider);
        Assert.Equal(consistent ? 1 : 0, result.Allocations.InferredLodGroups);
    }

    [Fact]
    public void RepeatedMaterialAliasesKeepTheirRawPointersAndShareOnePreviewProvider()
    {
        const int pointer = 0x40000101;
        var zone = ModelZone(WithHandles(-1, pointer), WithHandles(pointer));
        var result = new Iw4ZoneReader(zone).Read();
        Assert.True(result.ReachedPayloadEnd, result.Error);
        Assert.Equal(2, result.Allocations.InferredMaterialHandles);
        var first = result.Models[0].Lods[0].Materials[0];
        var second = result.Models[1].Lods[0].Materials[0];
        Assert.Equal(pointer, second.Pointer);
        Assert.Null(second.DefinitionOffset);
        Assert.Same(first.InferredProvider, second.InferredProvider);
        Assert.NotNull(second.GetPreviewMaterial().DefinitionOffset);
        var model = Assert.IsType<XModel>(result.AssetList.Assets[1].XAssetPtr!.Result);
        Assert.Null(model.MaterialHandles!.Result![0].Result);
        Assert.Equal(0, result.Allocations.ResolvedAliases);
    }

    [Theory]
    [InlineData(0x40000105, 2)]
    [InlineData(0x40000109, 0)]
    [InlineData(0x40000106, 0)]
    [InlineData(0x10000105, 0)]
    [InlineData(0x40001001, 0)]
    public void MaterialAliasesRequireExactInlineSlotSpacingAndValidBlock(int second, int count)
    {
        var zone = ModelZone(WithHandles(-1, -1, 0x40000101, second));
        var result = new Iw4ZoneReader(zone).Read();
        Assert.True(result.ReachedPayloadEnd, result.Error);
        Assert.Equal(count, result.Allocations.InferredMaterialHandles);
        Assert.Equal(count != 0, result.Models[0].Lods[0].Materials[0].InferredProvider != null);
    }

    [Fact]
    public void AmbiguousFutureAndUnverifiedMaterialProvidersStayUnresolved()
    {
        var ambiguous = ModelZone(WithHandles(-1, -1, 0x40000101));
        var future = ModelZone(WithHandles(0x40000101), WithHandles(-1));
        var mismatch = ModelZone(WithHandles(-1, 0x40000101));
        BinaryPrimitives.WriteInt32BigEndian(mismatch.AsSpan(12), 47);
        foreach (var zone in new[] { ambiguous, future, mismatch })
        {
            var result = new Iw4ZoneReader(zone).Read();
            Assert.True(result.ReachedPayloadEnd, result.Error);
            Assert.Equal(0, result.Allocations.InferredMaterialHandles);
            Assert.Null(result.Models[0].Lods[0].Materials[0].InferredProvider);
        }
    }

    private static byte[] WithHandles(params int[] pointers)
    {
        var body = ModelBody(0x15, -1);
        body[6] = (byte)pointers.Length;
        body[0x47] = (byte)(pointers.Length - 1);
        body.AsSpan(0x3C, 4).Fill(255);
        var handles = new byte[4 * pointers.Length + 168 * pointers.Count(p => p == -1)];
        for (int i = 0; i < pointers.Length; i++)
            BinaryPrimitives.WriteInt32BigEndian(handles.AsSpan(i * 4), pointers[i]);
        return [.. body[..0x120], .. handles, .. body[0x120..]];
    }

    private static byte[] SharedMesh(int positions, int indices)
    {
        const int root = 0x120 + 36;
        var body = ModelBody(0x15, 0x10000001)[..(root + 84)];
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(root + 24), positions);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(root + 8), indices);
        return body;
    }

    private static byte[] ModelZone(params byte[][] bodies)
    {
        var template = BuildSyntheticZone((int)XAssetType.XModel);
        byte[] zone = [.. template[..59], .. Enumerable.Range(0, bodies.Length).SelectMany(_ => template[59..67]),
            .. bodies.SelectMany(body => body)];
        BinaryPrimitives.WriteInt32BigEndian(zone, zone.Length - 0x24);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(12), bodies.Count(b => b.Length > 0x120 + 36 + 84) * 48);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(0x18), 4096);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(0x2C), bodies.Length);
        return zone;
    }

    [Theory]
    [InlineData(0x4000000D, true)]
    [InlineData(0x40000009, false)]
    [InlineData(0x40000015, false)]
    public void ModelLodBindsOnlyAnEarlierSurfaceGroupHeader(int pointer, bool matches)
    {
        var body = ModelBody(0x15, -1);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(0x48), pointer);
        var zone = PairZone(XAssetType.XModelSurfs, body[0x120..], XAssetType.XModel, body[..0x120], 4096);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(12), 48);
        var result = new Iw4ZoneReader(zone).Read();
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var lod = Assert.Single(Assert.Single(result.Models).Lods);
        Assert.Equal(matches ? 1 : 0, lod.AvailableSurfaces);
        Assert.Equal(matches ? 1 : 0, result.Allocations.ResolvedAliases);
        Assert.Null(lod.InferredProvider);
        if (!matches) return;
        body[6] = body[0x45] = 2;
        var bad = ReadPair(XAssetType.XModelSurfs, body[0x120..], XAssetType.XModel, body[..0x120], 4096);
        Assert.Contains("count mismatch", bad.Error);
    }

    [Fact]
    public void SinglePlayerCollisionKeepsItsPoolType()
    {
        var root = new byte[256];
        root.AsSpan(0, 4).Fill(255);
        var walk = ReadFirstBody(XAssetType.ColMapSp, [.. root, .. "sp_test\0"u8]);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var map = Assert.IsType<CollisionMap>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal(XAssetType.ColMapSp, map.Type);
        Assert.Equal("sp_test", map.GetDisplayName);
        root[0x5B] = 1;
        Assert.NotNull(ReadFirstBody(XAssetType.ColMapSp, root).Error);
    }

    [Fact]
    public void SinglePlayerPathArraysAndTrackChildrenEndBeforeNextBody()
    {
        var root = new byte[56];
        foreach (int field in new[] { 0, 8, 12, 32, 40, 44, 52 }) root.AsSpan(field, 4).Fill(255);
        root[7] = root[31] = root[39] = root[51] = 1;
        var node = new byte[136];
        node[57] = 1;
        node.AsSpan(60, 4).Fill(255);
        var leaf = new byte[16];
        leaf.AsSpan(0, 4).Fill(255);
        leaf[11] = 1;
        leaf.AsSpan(12, 4).Fill(255);
        var segment = new byte[44];
        segment.AsSpan(0, 8).Fill(255);
        segment[11] = 1;
        var sector = new byte[60];
        sector.AsSpan(52, 4).Fill(255);
        sector[59] = 1;
        byte[] body = [.. root, .. "map\0"u8, .. node, .. new byte[12], 1, .. leaf, 0, 0,
            .. segment, .. "track\0"u8, .. sector, .. new byte[12 + 128]];
        var walk = ReadFirstBody(XAssetType.GameMapSp, body);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var world = Assert.IsType<GameWorldSp>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal(1, world.NodeCount);
        Assert.Equal(1, world.SegmentCount);
        body[28] = 127;
        Assert.Contains("SP array", ReadFirstBody(XAssetType.GameMapSp, body).Error);
    }

    [Fact]
    public void VehicleResolvesNamesAndTypedIconsInOrder()
    {
        var root = new byte[0x2D0];
        foreach (int field in new[] { 0, 8, 0xAC, 0xB4, 0x198, 0x1E8, 0x240, 0x2BC })
            root.AsSpan(field, 4).Fill(255);
        root[7] = 5;
        root[15] = 123;
        BinaryPrimitives.WriteInt32BigEndian(root.AsSpan(0x1D8), 0x4000000D);
        byte[] body = [.. root, .. "heli\0fly\0phys\0graph\0turret\0idle\0prefix\0last\0"u8];
        var walk = ReadPair(XAssetType.Material, new byte[168], XAssetType.Vehicle, body, 4096);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var vehicle = Assert.IsType<VehicleDef>(walk.AssetList.Assets[1].XAssetPtr!.Result);
        Assert.Equal("heli", vehicle.GetDisplayName);
        Assert.Equal("fly", vehicle.UseHint.Result);
        Assert.Equal(123, vehicle.Health);
        Assert.Equal("prefix", vehicle.Audio.SurfacePrefix.Result);
        Assert.Equal("last", vehicle.Audio.Surfaces[30].Result);
        Assert.Equal("turret", vehicle.TurretSettings.Name.Result);
        Assert.Same(walk.AssetList.Assets[0].XAssetPtr!.Result, vehicle.FriendlyIcon.Result);
        Assert.True(ReadFirstBody(XAssetType.Vehicle, body).ReachedPayloadEnd);
        body[7] = 7;
        Assert.Contains("vehicle header", ReadFirstBody(XAssetType.Vehicle, body).Error);
    }

    [Fact]
    public void SoundGlobalsRequireAnInlineName()
    {
        var walk = ReadFirstBody(XAssetType.SndDriverGlobals, [255, 255, 255, 255, .. "driver\0"u8]);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Equal("driver", walk.AssetList.Assets[0].XAssetPtr!.Result!.GetDisplayName);
        Assert.NotNull(ReadFirstBody(XAssetType.SndDriverGlobals, new byte[4]).Error);
    }

    private static byte[] ModelBody(byte flags, int attributes)
    {
        var root = new byte[0x120];
        root[6] = root[0xE1] = root[0x45] = 1;
        root.AsSpan(0x48, 4).Fill(255);
        var group = new byte[36];
        group.AsSpan(4, 4).Fill(255);
        group[9] = 1;
        var surface = new byte[84];
        surface[2] = flags;
        surface[5] = 3;
        surface[7] = 1;
        surface.AsSpan(8, 4).Fill(255);
        surface.AsSpan(24, 4).Fill(255);
        BinaryPrimitives.WriteInt32BigEndian(surface.AsSpan(36), attributes);
        var data = new byte[attributes == -1 ? 96 : 48];
        BinaryPrimitives.WriteSingleBigEndian(data, 1);
        BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(4), -2);
        BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(8), 3);
        return [.. root, .. group, .. surface, .. data, 0, 0, 0, 1, 0, 2];
    }

    [Fact]
    public void FxIntervalsIncludeBothEndpointsAndSingleVisualIsDirect()
    {
        var fx = new byte[32];
        fx[23] = 1;
        fx.AsSpan(28, 4).Fill(255);
        var element = new byte[252];
        element[176] = 10; // sound
        element[177] = element[178] = element[179] = 1;
        element.AsSpan(180, 12).Fill(255);
        var result = ReadFirstBody(XAssetType.Fx, [.. fx, .. element, .. new byte[288], .. "sound\0"u8]);
        Assert.Null(result.Error);
        var effect = Assert.IsType<FxEffectDef>(result.AssetList.Assets[0].XAssetPtr!.Result);
        var def = Assert.Single(effect.ElemDefs!.Result!);
        Assert.Equal("sound", Assert.Single(def.Visuals!.Result!).SoundName!.Result);
        Assert.True(result.ReachedPayloadEnd);
        fx[20] = 0x7F;
        Assert.Contains("Invalid FX element counts", ReadFirstBody(XAssetType.Fx, fx).Error);
    }

    [Fact]
    public void ZoneInspectorChecksDeclaredEndAndSeparatesPadding()
    {
        byte[] original = BuildSyntheticZone();
        var data = new byte[65536];
        original.CopyTo(data, 0);
        FastFileLib.ZoneHeaderReport Inspect() => FastFileLib.ZoneHeaderInspector.Build(data,
            FastFileLib.GameVersion.MW2, false, false, false, false, data.Length);
        var report = Inspect();
        Assert.Equal(FastFileLib.ZoneFieldSeverity.Good, report.OverallSeverity);
        Assert.Equal(new FastFileLib.ZoneByteSection("Zero padding", original.Length, data.Length), report.Sections[^1]);
        data[^1] = 1;
        Assert.Equal(FastFileLib.ZoneFieldSeverity.Warning, Inspect().OverallSeverity);
        data[^1] = 0;
        BinaryPrimitives.WriteInt32BigEndian(data, original.Length - 0x24 - 1);
        Assert.NotNull(new Iw4ZoneReader(data).Read().Error);
        Assert.Equal(FastFileLib.ZoneFieldSeverity.Critical, Inspect().OverallSeverity);
        BinaryPrimitives.WriteInt32BigEndian(data, data.Length);
        Assert.Equal(FastFileLib.ZoneFieldSeverity.Critical, Inspect().OverallSeverity);
    }

    [Fact]
    public void VariableHeaderHandlesLargeTableAndNullScriptList()
    {
        using var dir = new TempDir();
        var zone = FfBuilder.BuildMinimalMW2Zone();
        zone.AsSpan(0x30, 4).Fill(255);
        var source = FfBuilder.BuildMW2Ps3(zone);
        const int count = 10000;
        byte[] file = [.. source[..29], .. new byte[count * Mw2ConsoleHeader.EntrySize], .. source[29..]];
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(25), count);
        int end = 37 + count * Mw2ConsoleHeader.EntrySize;
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(end - 8), file.Length);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(end - 4), file.Length + 100);
        var path = dir.Write("large.ff", file);
        var info = FastFileLib.FastFileInfo.FromFile(path);
        Assert.Equal("PS3", info.Platform);
        Assert.Equal(end, info.HeaderSize);
        var compact = FastFileLib.FastFileProcessor.ReadMW2ExtendedHeader(path)!;
        Assert.Equal(25, compact.Length);
        Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(compact.AsSpan(13)));
        Assert.Equal(file.Length, BinaryPrimitives.ReadInt32BigEndian(compact.AsSpan(17)));
        var report = CliRunner.Run("report", path);
        Assert.Contains($"Stream start:  0x{end:X}", report.Stdout);
        Assert.Contains("Decompressed:", report.Stdout);
        Assert.DoesNotContain("FAILED", report.Stdout);
        using var stream = new System.IO.MemoryStream(file);
        var header = Mw2ConsoleHeader.Read(stream)!;
        Assert.Equal(header.FileSize + 100, header.MaxFileSize);
        Assert.Equal(end, stream.Position);
        file.AsSpan(25, 4).Fill(255);
        Assert.Null(Mw2ConsoleHeader.Read(stream));
    }

    [Theory]
    [InlineData(28, 0, true, 0)]
    [InlineData(40, 0, true, 0)]
    [InlineData(28, 31, true, -1)]
    [InlineData(28, 1, true, -1)]
    [InlineData(28, 0, false, 0)]
    public void WorldLayersUseLightmapPairsAndKeepInvalidLightingOffGeometry(int stride, int slot,
        bool secondaryPresent, int expected)
    {
        var root = new byte[0x288];
        root[0x13] = root[0x1DB] = root[0x63] = 1;
        root[0x7B] = root[0x9B] = 3;
        root[0x8B] = (byte)(stride * 3);
        foreach (int field in new[] { 0x64, 0x7C, 0x8C, 0x9C, 0x21C, 0x224, 0x228 })
            root.AsSpan(field, 4).Fill(255);
        var pointers = new byte[8];
        pointers.AsSpan(0, secondaryPresent ? 8 : 4).Fill(255);
        var primary = ImageRoot(0x81, 0x01A9FF, 8, 1, 128);
        var secondary = ImageRoot(0x85, 0x01AAE4, 8, 1, 128);
        secondary[9] = 4;
        var layers = new byte[stride * 3];
        BinaryPrimitives.WriteSingleBigEndian(layers.AsSpan(stride + 4), -2);
        BinaryPrimitives.WriteSingleBigEndian(layers.AsSpan(stride + 12), 0.25f);
        BinaryPrimitives.WriteSingleBigEndian(layers.AsSpan(stride + 16), 0.75f);
        var surface = new byte[28];
        surface[13] = 3;
        surface[15] = 1;
        surface[24] = (byte)slot;
        surface[25] = 2;
        byte[] body = [.. root, .. pointers, .. primary, .. (secondaryPresent ? secondary : Array.Empty<byte>()),
            .. new byte[48], .. layers, 0, 0, 0, 1, 0, 2, 0, 0, .. surface, .. new byte[32]];
        var zone = PairZone(XAssetType.GfxMap, body, XAssetType.Localize, new byte[8], 8192);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var world = Assert.IsType<GfxWorld>(walk.AssetList.Assets[0].XAssetPtr!.Result).Header;
        Assert.Equal(2, Assert.Single(world.Surfaces).ReflectionProbeIndex);
        var preview = new Iw4WorldGeometry(world);
        var atlas = Assert.Single(preview.Atlases);
        Assert.Equal(secondaryPresent, atlas.DecodePreview(zone) != null);
        var mesh = preview.ReadMesh(zone);
        Assert.Equal(-2f, mesh.TextureCoordinates[1].X);
        Assert.Equal(new System.Numerics.Vector2(0.25f, 0.75f), mesh.LightmapCoordinates[1]);
        Assert.Equal(expected, Assert.Single(mesh.LayerRanges).LightmapIndex);

        BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(world.LayerOffset + 12), float.NaN);
        Assert.Equal(-1, Assert.Single(preview.ReadMesh(zone).LayerRanges).LightmapIndex);
        BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(world.LayerOffset + 4), float.PositiveInfinity);
        var invalid = preview.ReadMesh(zone);
        Assert.Empty(invalid.LayerRanges);
        Assert.Empty(invalid.ColorRanges);
        Assert.Equal(3, invalid.Indices.Length);
    }

    [Fact]
    public void WorldPreviewRebasesGroupedIndicesAndMapsSkyThroughSurfaceOrder()
    {
        var root = new byte[0x288];
        root[0x13] = root[0x1DB] = 2;
        root[0x17] = 1;
        root[0x7B] = 7;
        root[0x9B] = 6;
        foreach (int field in new[] { 0x18, 0x7C, 0x9C, 0x21C, 0x224, 0x228 })
            root.AsSpan(field, 4).Fill(255);
        var sky = new byte[20]; // Sky entry zero is the second surface in draw order.
        sky[3] = 1;
        sky.AsSpan(4, 4).Fill(255);
        var surfaces = new byte[56];
        surfaces[7] = 2;
        surfaces[11] = 1;
        surfaces[13] = surfaces[41] = 3;
        surfaces[15] = surfaces[43] = 1;
        surfaces[47] = 3;
        byte[] Body() => [.. root, .. sky, .. new byte[7 * 16],
            0, 1, 0, 2, 0, 3, 0, 0, 0, 1, 0, 2, 0, 1, 0, 0, .. surfaces, .. new byte[64]];
        var zone = PairZone(XAssetType.GfxMap, Body(), XAssetType.Localize, new byte[8], 8192);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var world = Assert.IsType<GfxWorld>(walk.AssetList.Assets[0].XAssetPtr!.Result).Header;
        var preview = new Iw4WorldGeometry(world);
        Assert.Equal(new[] { 3, 4, 5 }, preview.ReadMesh(zone).Indices);
        Assert.Equal(2, preview.ReadMesh(zone, Assert.Single(preview.Materials)).Surfaces);
        zone[world.IndexOffset + 1] = 0;
        Assert.Throws<InvalidDataException>(() => preview.ReadMesh(zone));
        zone[world.SurfaceOffset - 3] = 2;
        Assert.Contains("surface order", new Iw4ZoneReader(zone).Read().Error);
        surfaces[7] = 4;
        Assert.Contains("Invalid GfxWorld surface", ReadFirstBody(XAssetType.GfxMap, Body()).Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorldPropsApplyPackedRotationScaleAndTranslationOnlyForValidBases(bool valid)
    {
        var root = new byte[0x288];
        root[0x1D7] = 1;
        root.AsSpan(0x220, 4).Fill(255);
        root.AsSpan(0x22C, 4).Fill(255);
        var instance = new byte[36];
        BinaryPrimitives.WriteSingleBigEndian(instance.AsSpan(12), 42);
        var placement = new byte[44];
        BinaryPrimitives.WriteSingleBigEndian(placement, 10);
        BinaryPrimitives.WriteInt32BigEndian(placement.AsSpan(12), 1023 << 11);
        BinaryPrimitives.WriteInt32BigEndian(placement.AsSpan(16), valid ? 1025 : 0);
        BinaryPrimitives.WriteInt32BigEndian(placement.AsSpan(20), 511 << 22);
        BinaryPrimitives.WriteSingleBigEndian(placement.AsSpan(24), 2);
        placement.AsSpan(28, 4).Fill(255);
        byte[] body = [.. root, .. instance, .. placement, .. ModelBody(0x15, -1)];
        var zone = PairZone(XAssetType.GfxMap, body, XAssetType.Localize, new byte[8], 8192);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(12), 48);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var world = Assert.IsType<GfxWorld>(walk.AssetList.Assets[0].XAssetPtr!.Result).Header;
        var prop = Assert.Single(world.Placements);
        Assert.Equal(42f, prop.Instance!.Value.HalfSize.X);
        Assert.Equal(valid, prop.Transform.HasValue);
        var mesh = new Iw4WorldGeometry(world).ReadMesh(zone,
            models: walk.Models.ToDictionary(m => m.Offset), propsOnly: true);
        Assert.Equal(valid ? 1 : 0, mesh.Props);
        Assert.Equal(mesh.Positions.Length, mesh.TextureCoordinates.Length);
        if (valid)
            Assert.Equal(0, Assert.Single(mesh.ColorRanges).FirstTriangle);
        else
            Assert.Empty(mesh.ColorRanges);
        if (valid)
            Assert.Equal(new System.Numerics.Vector3(14, 2, 6), mesh.Positions[0]);
        else
            Assert.Empty(mesh.Indices);
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(0, 1, 0)] // Palette index outside the single stored color.
    [InlineData(0xFFFF, 0, 0)] // Missing grid row.
    [InlineData(6, 0, 0)] // Run header beyond the row data.
    public void WorldProbeFilterKeepsPropLightingAligned(int row, int palette, int lit)
    {
        var root = new byte[0x288];
        root[0x53] = 2;
        root[0x13] = root[0x1DB] = root[0x1D7] = 1;
        root[0x7B] = root[0x9B] = 3;
        root[0xAC] = root[0xB2] = 0x10;
        root[0xBF] = root[0xCF] = root[0xD7] = 1;
        root[0xC7] = 16;
        foreach (int field in new[] { 0x54, 0x58, 0x7C, 0x9C, 0xC0, 0xC8, 0xD0, 0xD8,
            0x21C, 0x220, 0x224, 0x228, 0x22C })
            root.AsSpan(field, 4).Fill(255);

        var cube = ImageRoot(0x85, 0x01AAE4, 1, 1, 6 * 128);
        cube[3] = 1;
        var origins = new byte[24];
        BinaryPrimitives.WriteSingleBigEndian(origins.AsSpan(12), -64);
        byte[] grid = [(byte)(row >> 8), (byte)row,
            16, 0, 0, 1, 8, 0, 0, 1, 0, 0, 0, 0, 1, 1, 0, 0,
            0, (byte)palette, 0, 0, .. Enumerable.Repeat((byte)72, 168)];
        var surface = new byte[28];
        surface[13] = 3;
        surface[15] = 1;
        var placement = new byte[44];
        BinaryPrimitives.WriteInt32BigEndian(placement.AsSpan(12), 1023);
        BinaryPrimitives.WriteInt32BigEndian(placement.AsSpan(16), 1023 << 11);
        BinaryPrimitives.WriteInt32BigEndian(placement.AsSpan(20), 511 << 22);
        BinaryPrimitives.WriteSingleBigEndian(placement.AsSpan(24), 1);
        placement.AsSpan(28, 4).Fill(255);
        placement[36] = 1;
        var model = ModelBody(0x15, -1);
        BinaryPrimitives.WriteSingleBigEndian(model.AsSpan(0x120 + 36 + 84 + 16), 1);
        byte[] body = [.. root, 0, 0, 0, 0, 255, 255, 255, 255, .. cube, .. origins,
            .. new byte[48], 0, 0, 0, 1, 0, 2, .. grid, .. new byte[2 + 36],
            .. surface, .. new byte[32], .. placement, .. model];
        var zone = PairZone(XAssetType.GfxMap, body, XAssetType.Localize, new byte[8], 8192);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var world = Assert.IsType<GfxWorld>(walk.AssetList.Assets[0].XAssetPtr!.Result).Header;
        var preview = new Iw4WorldGeometry(world);
        Assert.Null(preview.ReflectionProbes[0].Image);
        Assert.True(preview.ReflectionProbes[1].Image!.IsCubemap);
        Assert.Equal(-64, preview.ReflectionProbes[1].Origin.X);
        var models = walk.Models.ToDictionary(m => m.Offset);
        var all = preview.ReadMesh(zone, models: models);
        Assert.Equal(1, all.FirstPropTriangle);
        Assert.Equal(lit, all.GridLitProps);
        Assert.Equal(lit, all.PropLighting.Length);
        if (lit == 1) Assert.Equal(0xFF484848u, (uint)all.PropLighting[0]);
        var filtered = preview.ReadMesh(zone, models: models, probe: 1);
        Assert.Equal(0, filtered.FirstPropTriangle);
        Assert.Equal(1, filtered.Props);
        Assert.Equal(all.PropLighting, filtered.PropLighting);
        Assert.Equal(0, preview.ReadMesh(zone, models: models, probe: 0).Props);
        Assert.Throws<ArgumentOutOfRangeException>(() => preview.ReadMesh(zone, probe: 2));
    }

    [Fact]
    public void WorldWalkChecksSurfaceRangesBeforeContinuing()
    {
        var root = new byte[0x288];
        foreach (int field in new[] { 4, 0x7C, 0x9C, 0x21C, 0x224, 0x228 })
            root.AsSpan(field, 4).Fill(255);
        root[0x13] = root[0x1DB] = 1;
        root[0x7B] = root[0x9B] = 3;
        var surface = new byte[28];
        surface[13] = 3;
        surface[15] = 1;
        byte[] Body() => [.. root, .. "map\0"u8, .. new byte[48 + 6 + 2], .. surface, .. new byte[32]];
        var result = ReadFirstBody(XAssetType.GfxMap, Body());
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var world = Assert.IsType<GfxWorld>(result.AssetList.Assets[0].XAssetPtr!.Result).Header;
        Assert.Equal("map", world.BaseName.Result);
        Assert.Equal(world.VertexOffset + 48, world.IndexOffset);
        Assert.Equal(world.IndexOffset + 8, world.SurfaceOffset);
        surface[15] = 2;
        var bad = ReadFirstBody(XAssetType.GfxMap, Body());
        Assert.Contains("Invalid GfxWorld surface", bad.Error);
        Assert.False(bad.AssetList.Assets[1].XAssetPtr!.IsResolved);
        root[0x7F] = 0xFD;
        Assert.Contains("Inconsistent GfxWorld array", ReadFirstBody(XAssetType.GfxMap, Body()).Error);
        root[0x13] = 4;
        Assert.Contains("surface counts", ReadFirstBody(XAssetType.GfxMap, root).Error);
    }

    [Theory]
    [InlineData(0.5f, 1, 0x4000000D, 0, 1, 1)]
    [InlineData(0.5f, 1, 0x4000000D, 255, 1, 0)] // No collision LOD. Never fall back to the display mesh.
    [InlineData(0.5f, 2, 0x4000000D, 0, 0, 0)] // Ambiguous collider.
    [InlineData(0.5f, 1, 0x40000015, 0, 0, 0)] // Different model pointer.
    [InlineData(0.4f, 1, 0x4000000D, 0, 0, 0)] // Different scale.
    [InlineData(0f, 1, 0x4000000D, 0, 0, 0)] // Singular inverse.
    public void StaticCollisionRequiresUniqueMatchingPoseAndCollisionLod(float inverseScale, int copies,
        int pointer, byte lod, int pairs, int drawn)
    {
        var model = ModelBody(0x15, -1);
        model[0xE2] = lod;
        model.AsSpan(0xE4, 4).Fill(255);
        model[0xEB] = 1;
        var world = new byte[0x288];
        var root = new byte[256];
        BinaryPrimitives.WriteInt32BigEndian(world, 0x40000041);
        BinaryPrimitives.WriteInt32BigEndian(root, 0x40000041);
        world[0x1D7] = 1;
        world.AsSpan(0x220, 4).Fill(255);
        world.AsSpan(0x22C, 4).Fill(255);
        var draw = new byte[44];
        BinaryPrimitives.WriteSingleBigEndian(draw, 10);
        BinaryPrimitives.WriteInt32BigEndian(draw.AsSpan(12), 1023 << 11);
        BinaryPrimitives.WriteInt32BigEndian(draw.AsSpan(16), 1025);
        BinaryPrimitives.WriteInt32BigEndian(draw.AsSpan(20), 511 << 22);
        BinaryPrimitives.WriteSingleBigEndian(draw.AsSpan(24), 2);
        BinaryPrimitives.WriteInt32BigEndian(draw.AsSpan(28), 0x4000000D);
        root[0x13] = (byte)copies;
        root.AsSpan(0x14, 4).Fill(255);
        var record = new byte[76];
        BinaryPrimitives.WriteInt32BigEndian(record, pointer);
        BinaryPrimitives.WriteSingleBigEndian(record.AsSpan(4), 10);
        BinaryPrimitives.WriteSingleBigEndian(record.AsSpan(20), -inverseScale);
        BinaryPrimitives.WriteSingleBigEndian(record.AsSpan(28), inverseScale);
        BinaryPrimitives.WriteSingleBigEndian(record.AsSpan(48), inverseScale);
        var zone = ModelZone([.. model, .. new byte[36]], [.. world, .. new byte[36], .. draw],
            [.. root, .. Enumerable.Repeat(record, copies).SelectMany(r => r)]);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(67), (int)XAssetType.GfxMap);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(75), (int)XAssetType.ColMapMp);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(12), 48);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var header = Assert.IsType<GfxWorld>(walk.AssetList.Assets[1].XAssetPtr!.Result).Header;
        var map = Assert.IsType<CollisionMap>(walk.AssetList.Assets[2].XAssetPtr!.Result);
        Assert.Equal(pairs, map.MatchedStaticCount);
        var preview = new Iw4WorldGeometry(header);
        Assert.Equal(pairs, preview.CollisionCount);
        var display = preview.ReadMesh(zone, models: walk.Models.ToDictionary(m => m.Offset), propsOnly: true);
        Assert.Equal(pairs, display.RefinedTransforms);
        var mesh = preview.ReadMesh(zone, models: walk.Models.ToDictionary(m => m.Offset),
            propsOnly: true, collisionLod: true);
        Assert.Equal(drawn, mesh.Props);
        if (drawn > 0) Assert.Equal(new System.Numerics.Vector3(14, 2, 6), mesh.Positions[0]);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void DynamicPreviewRequiresMatchingWorldAndValidQuaternion(bool sameWorld, bool validRotation)
    {
        var world = new byte[0x288];
        var root = new byte[256];
        BinaryPrimitives.WriteInt32BigEndian(world, 0x40000021);
        BinaryPrimitives.WriteInt32BigEndian(root, sameWorld ? 0x40000021 : 0x40000025);
        root[0x13] = 1;
        root.AsSpan(0x14, 4).Fill(255);
        var instance = new byte[76];
        BinaryPrimitives.WriteSingleBigEndian(instance.AsSpan(52), 20);
        BinaryPrimitives.WriteSingleBigEndian(instance.AsSpan(64), 3);
        root[0xAB] = 1; // Second dynamic entity group.
        root.AsSpan(0xB0, 4).Fill(255);
        var entity = new byte[92];
        entity[3] = 2;
        BinaryPrimitives.WriteSingleBigEndian(entity.AsSpan(16), validRotation ? 1 : 0);
        BinaryPrimitives.WriteSingleBigEndian(entity.AsSpan(20), 10);
        entity.AsSpan(32, 4).Fill(255);
        entity[51] = 80;
        entity[91] = 1;
        byte[] body = [.. root, .. instance, .. entity, .. ModelBody(0x15, -1)];
        var zone = PairZone(XAssetType.GfxMap, world, XAssetType.ColMapMp, body, 8192);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(12), 48);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var header = Assert.IsType<GfxWorld>(walk.AssetList.Assets[0].XAssetPtr!.Result).Header;
        var map = Assert.IsType<CollisionMap>(walk.AssetList.Assets[1].XAssetPtr!.Result);
        var box = Assert.Single(map.StaticInstances);
        Assert.True(box.HasBounds);
        Assert.Equal(20f, box.Center.X);
        Assert.Equal(3f, box.HalfSize.X);
        Assert.False((box with { HalfSize = new(-1, 0, 0) }).HasBounds);
        var row = Assert.Single(map.DynamicEntities);
        Assert.Equal((1, 2, 80, 1), (row.Group, row.Type, row.Health, row.Contents));
        Assert.Equal(Assert.Single(walk.Models).Offset, row.ModelOffset);
        Assert.Null(row.InferredModelOffset);
        Assert.Equal(validRotation, row.Transform.HasValue);
        Assert.Equal(sameWorld ? 1 : 0, header.DynamicEntities.Count);
        var mesh = new Iw4WorldGeometry(header).ReadMesh(zone, models: walk.Models.ToDictionary(m => m.Offset),
            propsOnly: true, dynamicEntities: true);
        if (sameWorld && validRotation)
            Assert.Equal(new System.Numerics.Vector3(11, -2, 3), mesh.Positions[0]);
        else
            Assert.Empty(mesh.Indices);
    }

    [Theory]
    [InlineData("sample", true)]
    [InlineData("other", false)]
    public void CommonWorldSunRequiresMatchingMapAndValidDirection(string map, bool match)
    {
        var common = new byte[16];
        common.AsSpan(0, 4).Fill(255);
        common[11] = 1;
        common.AsSpan(12, 4).Fill(255);
        var light = new byte[68];
        light[0] = 1;
        BinaryPrimitives.WriteSingleBigEndian(light.AsSpan(4), 1.25f);
        BinaryPrimitives.WriteSingleBigEndian(light.AsSpan(24), 1);
        var root = new byte[0x288];
        root.AsSpan(4, 4).Fill(255);
        root[0x23] = 1;
        root.AsSpan(0x1CC, 8).Fill(255);
        var walk = ReadPair(XAssetType.ComMap, [.. common, .. "maps/mp/sample.d3dbsp\0"u8, .. light],
            XAssetType.GfxMap, [.. root, .. System.Text.Encoding.ASCII.GetBytes(map), 0, .. new byte[20]], 8192);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var world = Assert.IsType<GfxWorld>(walk.AssetList.Assets[1].XAssetPtr!.Result).Header;
        var sun = new Iw4WorldGeometry(world).Sun;
        Assert.Equal(match, sun.HasValue);
        if (match)
        {
            Assert.Equal(1.25f, sun!.Value.Color.X);
            Assert.Equal(System.Numerics.Vector3.UnitZ, sun.Value.Direction);
        }
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(4, 0)]
    public void WorldVisibilityRetainsPortalTreeAndOnlyCompleteBspBranches(byte back, int nodes)
    {
        var root = new byte[0x288];
        root[11] = root[0x37] = root[0x23] = 1;
        root[15] = 4;
        foreach (int field in new[] { 0x38, 0x3C, 0x44, 0x48, 0x4C, 0x1CC, 0x1D0 })
            root.AsSpan(field, 4).Fill(255);
        var plane = new byte[20];
        BinaryPrimitives.WriteSingleBigEndian(plane.AsSpan(8), 1);
        var tree = new byte[40];
        tree[31] = 1;
        tree.AsSpan(32, 4).Fill(255);
        var cell = new byte[40];
        cell[27] = 1;
        cell.AsSpan(28, 4).Fill(255);
        var portal = new byte[60];
        portal.AsSpan(28, 4).Fill(255);
        portal[34] = 3;
        var polygon = new byte[36];
        BinaryPrimitives.WriteSingleBigEndian(polygon.AsSpan(12), 7);
        var shadow = new byte[12];
        shadow[3] = 1;
        shadow.AsSpan(8, 4).Fill(255);
        var walk = ReadFirstBody(XAssetType.GfxMap, [.. root, .. plane, 0, 2, 0, back, 0, 1, 0, 0,
            0, 0, 0, 1, 255, 255, 255, 255, .. tree, 0, 9, .. cell, .. portal, .. polygon, .. shadow, 0, 5, .. new byte[8]]);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var w = Assert.IsType<GfxWorld>(walk.AssetList.Assets[0].XAssetPtr!.Result).Header;
        Assert.Equal(nodes, w.Bsp.Length);
        Assert.Equal(4, w.BspWords.Length);
        Assert.Equal(1, Assert.Single(w.Planes).Normal.Z);
        var decoded = Assert.Single(w.Cells);
        Assert.Equal(9, Assert.Single(Assert.Single(decoded.Tree).Models));
        Assert.Equal(7, Assert.Single(decoded.Portals).Vertices[1].X);
        Assert.Equal(5, Assert.Single(Assert.Single(w.Shadows).Models));
    }

    [Fact]
    public void WorldMaterialsKeepOverlayCoordinatesChannelsAndRejectInvalidLayerUvs()
    {
        var root = new byte[0x288];
        root[0x13] = root[0x1DB] = 1;
        root[0x7B] = root[0x9B] = 3;
        root[0x8B] = 108;
        foreach (int field in new[] { 0x7C, 0x8C, 0x9C, 0x21C, 0x224, 0x228 })
            root.AsSpan(field, 4).Fill(255);
        var layers = new byte[108];
        layers[37] = 123;
        BinaryPrimitives.WriteSingleBigEndian(layers.AsSpan(36 + 28), 0.75f);
        var surface = new byte[28];
        surface[13] = 3;
        surface[15] = 1;
        surface[25] = 2;
        surface.AsSpan(20, 4).Fill(255);
        var material = TextureMaterial(-1, -1, -1, -1);
        uint[] hashes = [0xA0AB1041, 0xB60D1850, 0x59D30D0F, 0x34ECCCB3];
        for (int i = 0; i < hashes.Length; i++)
            BinaryPrimitives.WriteUInt32BigEndian(material.AsSpan(168 + 12 * i), hashes[i]);
        material[175 + 24] = (byte)MaterialTextureSemantic.TS_NORMAL_MAP;
        material[175 + 36] = (byte)MaterialTextureSemantic.TS_SPECULAR_MAP;
        var zone = PairZone(XAssetType.GfxMap, [.. root, .. new byte[48], .. layers, 0, 0, 0, 1, 0, 2, 0, 0,
            .. surface, .. material, .. new byte[32]], XAssetType.Localize, new byte[8], 8192);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var world = Assert.IsType<GfxWorld>(walk.AssetList.Assets[0].XAssetPtr!.Result).Header;
        var preview = new Iw4WorldGeometry(world);
        var mesh = preview.ReadMesh(zone);
        var range = Assert.Single(mesh.ColorRanges);
        Assert.Equal(2, range.Probe);
        Assert.Equal(1, range.ExtraLayers);
        Assert.NotNull(range.Material!.Normal);
        Assert.NotNull(range.Material.Specular);
        Assert.NotNull(range.Material.Layers[0]);
        var overlay = Assert.Single(mesh.Overlays);
        Assert.Equal(123, overlay.Alpha[1]);
        Assert.Equal(0.75f, overlay.Coordinates[1].X);
        BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(world.LayerOffset + 28), float.NaN);
        var invalid = preview.ReadMesh(zone);
        Assert.Equal(0, Assert.Single(invalid.ColorRanges).ExtraLayers);
        Assert.Equal(mesh.Indices, invalid.Indices);
    }

    [Fact]
    public void FullSceneAppendsStaticThenDynamicModelsAndRebasesTextureRanges()
    {
        var world = new byte[0x288];
        var collision = new byte[256];
        foreach (var header in new[] { world, collision })
            BinaryPrimitives.WriteInt32BigEndian(header, 0x40000021);
        world[0x13] = world[0x1DB] = world[0x1D7] = 1;
        world[0x7B] = world[0x9B] = 3;
        foreach (int field in new[] { 0x7C, 0x9C, 0x21C, 0x220, 0x224, 0x228, 0x22C })
            world.AsSpan(field, 4).Fill(255);
        var surface = new byte[28];
        surface[13] = 3;
        surface[15] = 1;
        var placement = new byte[44];
        BinaryPrimitives.WriteInt32BigEndian(placement.AsSpan(12), 1023 << 11);
        BinaryPrimitives.WriteInt32BigEndian(placement.AsSpan(16), 1025);
        BinaryPrimitives.WriteInt32BigEndian(placement.AsSpan(20), 511 << 22);
        BinaryPrimitives.WriteSingleBigEndian(placement.AsSpan(24), 1);
        placement.AsSpan(28, 4).Fill(255);
        collision[0xAB] = 1;
        collision.AsSpan(0xB0, 4).Fill(255);
        var entity = new byte[92];
        BinaryPrimitives.WriteSingleBigEndian(entity.AsSpan(16), 1);
        entity.AsSpan(32, 4).Fill(255);
        var model = ModelBody(0x15, -1);
        byte[] body = [.. world, .. new byte[48], 0, 0, 0, 1, 0, 2, 0, 0, .. new byte[36],
            .. surface, .. new byte[32], .. placement, .. model];
        var zone = PairZone(XAssetType.GfxMap, body, XAssetType.ColMapMp, [.. collision, .. entity, .. model], 8192);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(12), 96);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var headerWorld = Assert.IsType<GfxWorld>(walk.AssetList.Assets[0].XAssetPtr!.Result).Header;
        var renderer = new Iw4WorldGeometry(headerWorld);
        var models = walk.Models.ToDictionary(m => m.Offset);
        var mesh = renderer.ReadMesh(zone, models: models, completeScene: true, highDetail: true);
        Assert.Equal(1, mesh.FirstPropTriangle);
        Assert.Equal(2, mesh.Props);
        Assert.Equal(1, mesh.DynamicProps);
        Assert.Equal(Enumerable.Range(0, 9), mesh.Indices);
        Assert.Equal(mesh.Positions.Length, mesh.TextureCoordinates.Length);
        Assert.Equal(new[] { 1, 2 }, mesh.ColorRanges.Where(r => r.FirstTriangle > 0).Select(r => r.FirstTriangle));
        Assert.Equal(1, renderer.ReadMesh(zone, models: models).Props);
        Assert.Throws<ArgumentException>(() => renderer.ReadMesh(zone, models: models, completeScene: true, collisionLod: true));

        // The finest level fits on a small map. Both static and dynamic placements count toward the budget.
        foreach (var (offset, geometry) in models.ToArray())
        {
            var coarse = Assert.Single(geometry.Lods);
            var part = Assert.Single(coarse.Surfaces);
            var fine = new Iw4ModelLod("fine", 2, [part, part]);
            models[offset] = geometry with { Lods = [fine, coarse] };
        }
        Assert.Equal(5, renderer.ReadMesh(zone, models: models, completeScene: true).Indices.Length / 3);
        foreach (var geometry in models.Values)
        {
            var large = new XSurface { VertexCount = 3, TriangleCount = 50_001 };
            geometry.Lods[0] = new Iw4ModelLod("dense", 3, [large, large, large]);
        }
        var automatic = renderer.ReadMesh(zone, models: models, completeScene: true);
        Assert.Equal(mesh.Indices, automatic.Indices);
        Assert.Equal(2, automatic.Props);
    }

    [Fact]
    public void PlayerClipsUseSeparateBigEndianContentsAndBoundsAndCannotWriteWaWRecords()
    {
        var root = new byte[256];
        root[0x8D] = 3;
        root.AsSpan(0x90, 12).Fill(255);
        var body = new byte[3 * (36 + 24 + 4)];
        BinaryPrimitives.WriteSingleBigEndian(body.AsSpan(108 + 24), 50);
        BinaryPrimitives.WriteSingleBigEndian(body.AsSpan(108 + 24 + 12), 12);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(^12), 1);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(^8), 0x08010000);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(^4), 0x08031640);
        var result = ReadFirstBody(XAssetType.ColMapMp, [.. root, .. body]);
        var map = Assert.IsType<CollisionMap>(result.AssetList.Assets[0].XAssetPtr!.Result);
        byte[] zone = [.. new byte[map.Offset], .. root, .. body];
        var clips = map.ReadPlayerClips(zone);
        Assert.Equal(2, clips.Count);
        Assert.Equal(1, clips[0].Index);
        Assert.Equal(map.BoundsOffset - 72, clips[0].Offset);
        Assert.Equal(38, clips[0].Original.Minimum.X);
        Assert.Equal(62, clips[0].Original.Maximum.X);
        Assert.True(clips[0].PlayerOnly);
        Assert.False(clips[1].PlayerOnly);
        Assert.All(clips, clip => Assert.True(clip.IsReadOnly && !clip.CanResize));
        Assert.Throws<System.IO.InvalidDataException>(() =>
            clips[0].Patches(zone, clips[0].Original with { BlocksPlayers = false }).ToArray());
        Assert.Throws<System.IO.InvalidDataException>(() => map.ReadPlayerClips(zone[..^1]));
    }

    [Theory]
    [InlineData(0x08010000, 0, true, true)]
    [InlineData(0x08000000, 0, false, true)]
    [InlineData(0x08010000, 3, true, false)]
    [InlineData(0x08031640, 0, true, false)]
    public void Iw4ClipEditsRequireMatchingAxialMaterials(int contents, byte sides, bool blocking, bool resize)
    {
        var root = new byte[256];
        root[0x1B] = 1;
        root.AsSpan(0x1C, 4).Fill(255);
        root[0x8D] = 1;
        root.AsSpan(0x90, 12).Fill(255);
        var body = new byte[12 + 36 + 24 + 4];
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(8), contents | 0x10000);
        body[13] = sides;
        foreach (int offset in new[] { 60, 64, 68 })
            BinaryPrimitives.WriteSingleBigEndian(body.AsSpan(offset), 20);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(^4), contents);
        var result = ReadFirstBody(XAssetType.ColMapMp, [.. root, .. body]);
        var map = Assert.IsType<CollisionMap>(result.AssetList.Assets[0].XAssetPtr!.Result);
        byte[] zone = [.. new byte[map.Offset], .. root, .. body];
        var brush = Assert.Single(map.ReadPlayerClips(zone));
        Assert.Equal(blocking, brush.Original.BlocksPlayers);
        Assert.False(brush.IsReadOnly);
        Assert.Equal(resize, brush.CanResize);
        var smaller = brush.Original with { Minimum = new(-10, -10, -10) };
        if (resize) brush.Validate(smaller);
        else Assert.Throws<System.IO.InvalidDataException>(() => brush.Validate(smaller));
        Assert.Throws<System.IO.InvalidDataException>(() =>
            brush.Validate(brush.Original with { Maximum = new(21, 20, 20) }));
        Assert.Throws<System.IO.InvalidDataException>(() => brush.Patches(zone, brush.Original).ToArray());
        zone[map.BoundsOffset - 13] = 1; // Last axial face references a nonexistent material.
        if (blocking) Assert.True(Assert.Single(map.ReadPlayerClips(zone)).IsReadOnly);
        else Assert.Empty(map.ReadPlayerClips(zone));
        Assert.Throws<System.IO.InvalidDataException>(() => Iw4MapEditor.Prepare(zone,
            new Dictionary<int, string>(), new Dictionary<int, FastFileLib.WaWClipState>(),
            new Dictionary<int, FastFileLib.WaWPropPose>()));
    }

    [Fact]
    public void PreviewMipBudgetPreservesAlphaAndRejectsEmptyBudgets()
    {
        var image = FastFileLib.WaWModelTexture.FromArgb(2, 2, [0, 0, -1, -1]);
        Assert.Same(image, image.LimitPixels(4));
        var reduced = image.LimitPixels(1);
        Assert.Equal(1, reduced.Width);
        Assert.Equal(127u, (uint)reduced.Sample(default) >> 24);
        Assert.Throws<ArgumentOutOfRangeException>(() => image.LimitPixels(0));
    }

    [Fact]
    public void WalkCameraSkipsUnresolvedBrushSides()
    {
        var root = new byte[256];
        root[0x8D] = 1;
        root.AsSpan(0x90, 12).Fill(255);
        var body = new byte[36 + 24 + 4];
        foreach (int offset in new[] { 48, 52, 56 })
            BinaryPrimitives.WriteSingleBigEndian(body.AsSpan(offset), 100);
        body[^1] = 1;
        var result = ReadFirstBody(XAssetType.ColMapMp, [.. root, .. body]);
        var map = Assert.IsType<CollisionMap>(result.AssetList.Assets[0].XAssetPtr!.Result);
        byte[] zone = [.. new byte[map.Offset], .. root, .. body];
        var eye = new System.Numerics.Vector3(0, 0, 170);
        Assert.True(map.ReadWalkWorld(zone).TryLand(eye, out var landed));
        Assert.Equal(160f, landed.Z);
        zone[^1] = 0;
        Assert.False(map.ReadWalkWorld(zone).TryLand(eye, out _));
        zone[^1] = 1;
        zone[map.BoundsOffset - 35] = 1;
        Assert.False(map.ReadWalkWorld(zone).TryLand(eye, out _));
    }

    [Fact]
    public void CollisionPreviewUsesCompactPartitionsAndCenterHalfSizeBounds()
    {
        var root = new byte[256];
        foreach (int field in new[] { 0x18, 0x58, 0x60, 0x74, 0x7C })
        {
            root[field + 3] = 1;
            root.AsSpan(field + 4, 4).Fill(255);
        }
        root[0x5B] = 3;
        root[0x77] = 2;
        root[0x8D] = 1;
        root.AsSpan(0x90, 12).Fill(255);
        var material = new byte[12];
        material.AsSpan(0, 4).Fill(255);
        material[11] = 32;
        var partitions = new byte[24];
        partitions[12] = 1;
        var leaf = new byte[32];
        leaf[31] = 1;
        var bounds = new byte[24];
        BinaryPrimitives.WriteSingleBigEndian(bounds, 10);
        BinaryPrimitives.WriteSingleBigEndian(bounds.AsSpan(12), 2);
        byte[] body = [.. root, .. material, .. "lake\0"u8, .. new byte[36], 0, 0, 0, 1, 0, 2,
            .. partitions, .. leaf, .. new byte[36], .. bounds, .. new byte[4]];
        var result = ReadFirstBody(XAssetType.ColMapMp, body);
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var map = Assert.IsType<CollisionMap>(result.AssetList.Assets[0].XAssetPtr!.Result);
        byte[] zone = [.. new byte[map.Offset], .. body];
        var lake = Assert.Single(map.ReadMaterials(zone));
        Assert.Equal("lake", lake.Name);
        Assert.True(lake.IsWater);
        Assert.Equal(0, Assert.Single(map.ReadTriangleMaterialIndices(zone)));
        Assert.True(map.TryReadGeometry(zone, out var points, out var indices, out var boxes));
        Assert.Equal(3, points.Length);
        Assert.Equal(new ushort[] { 0, 1, 2 }, indices);
        Assert.Equal(8f, Assert.Single(boxes).Minimum.X);
        Assert.Equal(12f, boxes[0].Maximum.X);

        zone[map.IndexOffset + 6 + 24 + 31] = 2;
        Assert.Equal(-1, Assert.Single(map.ReadTriangleMaterialIndices(zone)));
        Assert.False(map.TryReadGeometry(zone.AsSpan(0, map.BoundsOffset + 23), out _, out _, out _));
        BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(map.BoundsOffset + 12), -1);
        Assert.False(map.TryReadGeometry(zone, out _, out _, out var invalid));
        Assert.Empty(invalid);
    }

    [Fact]
    public void MapEntitiesResolveTriggerHullsSlabsAndStageNamesInOrder()
    {
        var root = new byte[256];
        root.AsSpan(0x9C, 4).Fill(255);
        var header = new byte[44];
        foreach (int offset in new[] { 4, 16, 24, 32, 36 }) header.AsSpan(offset, 4).Fill(255);
        header[11] = 3;
        header[15] = header[31] = 1;
        header[23] = header[40] = 2;
        var trigger = new byte[8];
        trigger[0] = 0x28;
        trigger[5] = 2;
        var hulls = new byte[64];
        BinaryPrimitives.WriteSingleBigEndian(hulls.AsSpan(32), -50);
        BinaryPrimitives.WriteSingleBigEndian(hulls.AsSpan(44), 24);
        hulls[61] = 1;
        var slab = new byte[20];
        BinaryPrimitives.WriteSingleBigEndian(slab, 1);
        BinaryPrimitives.WriteSingleBigEndian(slab.AsSpan(12), -2);
        BinaryPrimitives.WriteSingleBigEndian(slab.AsSpan(16), 4);
        var stages = new byte[40];
        stages.AsSpan(0, 4).Fill(255);
        stages.AsSpan(20, 4).Fill(255);
        stages[38] = 2;
        byte[] Body() => [.. root, .. header, .. "{}\0"u8, .. trigger, .. hulls, .. slab,
            .. stages, .. "stage 0\0stage 1\0"u8];
        var walk = ReadFirstBody(XAssetType.ColMapMp, Body());
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var map = Assert.IsType<CollisionMap>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal(map.Offset + 256, map.EntityHeaderOffset);
        Assert.Equal(new TriggerModel(0x28000000, 0, 2), map.FindTrigger("?0"));
        foreach (string key in new[] { "*0", "?1", "?-1", "? 0", "?", "?9999999999999" })
            Assert.Null(map.FindTrigger(key));
        Assert.Equal(-50f, map.Hulls[1].Center.X);
        Assert.Equal(24f, map.Hulls[1].HalfSize.X);
        Assert.Equal(new TriggerSlab(System.Numerics.Vector3.UnitX, -2, 4), Assert.Single(map.Slabs));
        Assert.Equal("stage 1", map.Stages[1].Name);
        Assert.Equal(2, map.Stages[1].SunIndex);
        trigger[7] = 1;
        Assert.Contains("Invalid trigger hull range", ReadFirstBody(XAssetType.ColMapMp, Body()).Error);
        trigger[7] = 0;
        hulls[63] = 1;
        Assert.Contains("Invalid trigger slab range", ReadFirstBody(XAssetType.ColMapMp, Body()).Error);
    }

    [Fact]
    public void CollisionWalkChecksTriangleIndicesAndStagedEntityText()
    {
        var root = new byte[256];
        root[0x5B] = 3;
        root[0x63] = 1;
        foreach (int field in new[] { 0x5C, 0x64, 0x9C }) root.AsSpan(field, 4).Fill(255);
        var entities = new byte[44];
        entities.AsSpan(4, 4).Fill(255);
        entities[11] = 3;
        entities.AsSpan(36, 4).Fill(255);
        entities[40] = 1;
        var stage = new byte[20];
        stage.AsSpan(0, 4).Fill(255);
        byte[] body = [.. root, .. new byte[36], 0, 0, 0, 1, 0, 2, .. entities, .. "{}\0"u8, .. stage, .. "stage\0"u8];
        var result = ReadFirstBody(XAssetType.ColMapMp, body);
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var map = Assert.IsType<CollisionMap>(result.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal(2, map.EntityTextLength);
        Assert.Equal(map.IndexOffset + 6 + 44, map.EntityTextOffset);
        body[map.EntityTextOffset - map.Offset + 2] = 1;
        Assert.Contains("Unterminated entity", ReadFirstBody(XAssetType.ColMapMp, body).Error);
        body[map.IndexOffset - map.Offset + 5] = 3;
        Assert.Contains("Invalid collision vertex", ReadFirstBody(XAssetType.ColMapMp, body).Error);
    }

    [Fact]
    public void GameMapWalkConsumesGlassPieces()
    {
        var body = new byte[8 + 128 + 12];
        body.AsSpan(4, 8).Fill(255);
        body[15] = 1;
        Assert.True(ReadFirstBody(XAssetType.GameMapMp, body).ReachedPayloadEnd);
        body[15] = 0;
        Assert.Contains("Unsupported glass data", ReadFirstBody(XAssetType.GameMapMp, body).Error);
    }

    [Fact]
    public void AddonEntitiesUseShortHeaderAndValidateTriggerRanges()
    {
        var header = new byte[36];
        header.AsSpan(0, 8).Fill(255);
        header[11] = 3;
        header[15] = 1;
        header.AsSpan(16, 4).Fill(255);
        byte[] body = [.. header, .. "a\0{}\0"u8, 0, 0, 0, 9, 0, 0, 0, 0];
        var walk = ReadFirstBody(XAssetType.AddonMapEnts, body);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var map = Assert.IsType<MapEntities>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal(XAssetType.AddonMapEnts, map.Type);
        Assert.Equal(2, map.EntityTextLength);
        Assert.Equal(9u, Assert.Single(map.Triggers).Contents);
        body[^3] = 1;
        Assert.Contains("Invalid trigger hull range", ReadFirstBody(XAssetType.AddonMapEnts, body).Error);
    }

    [Fact]
    public void PhysicsBrushRetainsSidePlaneAndAdjacency()
    {
        const int brush = 72 + 68, side = brush + 68;
        var body = new byte[side + 8 + 20 + 1];
        body[7] = 1;
        body.AsSpan(8, 4).Fill(255);
        body.AsSpan(72, 4).Fill(255);
        body[brush + 25] = 1;
        body.AsSpan(brush + 28, 8).Fill(255);
        body[brush + 63] = 1;
        body.AsSpan(side, 4).Fill(255);
        body[side + 5] = 11;
        body[side + 7] = 1;
        BinaryPrimitives.WriteSingleBigEndian(body.AsSpan(side + 20), 17);
        body[^1] = 3;
        var walk = ReadFirstBody(XAssetType.PhysCollmap, body);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var map = Assert.IsType<PhysCollmap>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        var parsed = Assert.Single(map.Geometry).Brush.Result!;
        Assert.Equal(3, Assert.Single(parsed.AdjacentSides.Result!));
        var face = Assert.Single(parsed.Sides.Result!);
        Assert.Equal(11, face.Material);
        Assert.Equal(17f, face.Plane.Result!.Distance);
        body[brush + 63] = 0;
        Assert.Contains("Invalid brush counts", ReadFirstBody(XAssetType.PhysCollmap, body).Error);
    }

    [Fact]
    public void GlassGroupsValidatePieceIndices()
    {
        var body = new byte[162];
        body.AsSpan(4, 8).Fill(255);
        body[15] = body[23] = 1;
        body.AsSpan(24, 4).Fill(255);
        body[137] = 8;
        body[155] = 1;
        body.AsSpan(156, 4).Fill(255);
        var walk = ReadFirstBody(XAssetType.GameMapMp, body);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var glass = Assert.IsType<GameWorldMp>(walk.AssetList.Assets[0].XAssetPtr!.Result).Glass!;
        Assert.Equal(8, Assert.Single(glass.Pieces).DamageTaken);
        Assert.Equal(0, Assert.Single(Assert.Single(glass.Groups).PieceIndices));
        body[161] = 1;
        Assert.Contains("Invalid glass piece", ReadFirstBody(XAssetType.GameMapMp, body).Error);
    }

    [Fact]
    public void LeaderboardResolvesStringsAfterAllColumns()
    {
        var root = new byte[24 + 64];
        root[11] = 2;
        root.AsSpan(20, 8).Fill(255);
        root.AsSpan(72, 4).Fill(255);
        root[87] = 7;
        var walk = ReadFirstBody(XAssetType.LeaderboardDef, [.. root, .. "label\0stat\0"u8]);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var board = Assert.IsType<Leaderboard>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal("label", board.Columns[0].Name.Result);
        Assert.Equal("stat", board.Columns[1].StatName.Result);
        Assert.Equal(7, board.Columns[1].Aggregation);
        root[8] = 1;
        Assert.Contains("Truncated leaderboard", ReadFirstBody(XAssetType.LeaderboardDef, root).Error);
    }

    [Fact]
    public void AliasPreservesBoundedCurveAndSpeakerLevels()
    {
        const int curve = 112, map = curve + 136;
        var body = new byte[map + 408];
        body.AsSpan(4, 4).Fill(255);
        body[11] = 1;
        body.AsSpan(12 + 80, 4).Fill(255);
        body.AsSpan(12 + 96, 4).Fill(255);
        body[curve + 5] = 1;
        BinaryPrimitives.WriteSingleBigEndian(body.AsSpan(curve + 12), 0.75f);
        body[map + 11] = 1;
        body[map + 19] = 2;
        BinaryPrimitives.WriteSingleBigEndian(body.AsSpan(map + 24), 0.5f);
        var walk = ReadFirstBody(XAssetType.Sound, body);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var list = Assert.IsType<SoundList>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        var details = Assert.Single(list.Aliases.Aliases).Iw4Details!;
        Assert.Equal(0.75f, Assert.Single(details.Curve.Result!.Knots).Y);
        Assert.Equal(0.5f, Assert.Single(details.Speakers.Result!.Channels[0]).Second);
        body[map + 19] = 3;
        Assert.Contains("speaker levels", ReadFirstBody(XAssetType.Sound, body).Error);
        body[curve + 5] = 17;
        Assert.Contains("sound curve count", ReadFirstBody(XAssetType.Sound, body).Error);
    }

    [Fact]
    public void DeltaTranslationAndFullQuaternionUseSeparateStreams()
    {
        var root = new byte[0x58 + 12 + 32];
        root[15] = 1;
        root[16] = 2;
        BinaryPrimitives.WriteSingleBigEndian(root.AsSpan(0x28), 30);
        BinaryPrimitives.WriteSingleBigEndian(root.AsSpan(0x2C), 1);
        root.AsSpan(0x54, 8).Fill(255);
        root.AsSpan(0x60, 4).Fill(255);
        root[0x65] = root[0x66] = 1;
        BinaryPrimitives.WriteSingleBigEndian(root.AsSpan(0x74), 1);
        root.AsSpan(0x80, 4).Fill(255);
        byte[] body = [.. root, 0, 1, 2, 0, 0, 5, 0, 0, 0, 0, 0, 0, 127, 255, 0, 0, 0, 0, 0, 0];
        var walk = ReadFirstBody(XAssetType.XAnim, body);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var parts = Assert.IsType<XAnimParts>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        byte[] zone = [.. new byte[parts.Offset], .. body];
        var pose = parts.Preview([]).DecodePose(zone, out var error);
        Assert.Null(error);
        Assert.Equal(5f, pose!.SampleRoot(1).Translation!.Value.X);
        Assert.Equal(1f, pose.SampleRoot(1).Rotation!.Value.X);
        body[0x85] = 0;
        Assert.Contains("Invalid XAnim delta frame", ReadFirstBody(XAssetType.XAnim, body).Error);
    }

    [Fact]
    public void XAnimRejectsInvalidDeltaMarkers()
    {
        var body = new byte[0x58 + 12];
        body.AsSpan(0x54, 4).Fill(255);
        Assert.True(ReadFirstBody(XAssetType.XAnim, body).ReachedPayloadEnd);
        body[0x58] = 255;
        Assert.Contains("Unsupported XAnim delta", ReadFirstBody(XAssetType.XAnim, body).Error);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(4, false)]
    public void SharedLightNameNeedsMatchingLargeAddressAndLightDefinition(int shift, bool match)
    {
        var common = new byte[16];
        common.AsSpan(0, 4).Fill(255);
        common[7] = 1;
        common[11] = 2;
        common.AsSpan(12, 4).Fill(255);
        var lights = new byte[136];
        lights[0] = lights[68] = 2;
        lights[1] = lights[2] = 1;
        BinaryPrimitives.WriteSingleBigEndian(lights.AsSpan(40), 300);
        BinaryPrimitives.WriteSingleBigEndian(lights.AsSpan(52), 0.5f);
        lights.AsSpan(64, 4).Fill(255);
        const int map = 0x40000101;
        const int definition = map + 12 + 136; // "map.d3dbsp" and terminator, aligned to four
        BinaryPrimitives.WriteInt32BigEndian(lights.AsSpan(132), definition + shift);
        var light = new byte[16];
        BinaryPrimitives.WriteInt32BigEndian(light, definition + shift);
        BinaryPrimitives.WriteInt32BigEndian(light.AsSpan(4), -2);
        light[8] = 0x62;
        light[15] = 1;
        var world = new byte[0x288];
        BinaryPrimitives.WriteInt32BigEndian(world, map);
        world.AsSpan(4, 4).Fill(255);
        world[0x23] = 2;
        world.AsSpan(0x1CC, 8).Fill(255);
        var pair = PairZone(XAssetType.ComMap, [.. common, .. "map.d3dbsp\0"u8, .. lights, .. "spot\0"u8],
            XAssetType.LightDef, [.. light, .. ImageRoot(0x8B, 0x01AAAB, 1, 1, 128)], 4096);
        byte[] zone = [.. pair[..75], .. pair[67..75], .. pair[75..], .. world, .. "map\0"u8, .. new byte[40]];
        BinaryPrimitives.WriteInt32BigEndian(zone, zone.Length - 0x24);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(0x2C), 3);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(75), (int)XAssetType.GfxMap);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var parsed = Assert.IsType<CommonWorld>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        var def = Assert.IsType<LightDefinition>(walk.AssetList.Assets[1].XAssetPtr!.Result);
        Assert.Equal(1, parsed.InUse);
        Assert.Equal(68, parsed.Lights[1].RecordOffset - parsed.Lights[0].RecordOffset);
        Assert.True(parsed.Lights[0].CanUseShadowMap);
        Assert.Equal(300, parsed.Lights[0].Radius);
        Assert.Equal(0.5f, parsed.Lights[0].ExpandedCosine);
        Assert.Equal(match, parsed.Lights[1].InferredDefinitionName);
        Assert.Equal(match ? "spot" : null, parsed.Lights[1].DefinitionName);
        Assert.Equal(parsed.Lights[1].DefinitionName, def.InferredName);
        Assert.Null(def.NamePtr.Result);
        Assert.Equal(definition + shift, def.NamePtr.Raw);
        Assert.Equal(0x62, def.Preview.SamplerState);
        Assert.Equal(1, def.Preview.LightmapLookupStart);
        Assert.True(def.Preview.AttenuationImage!.HasPixels);
    }

    [Theory]
    [InlineData(8, 4, 1)]
    [InlineData(7, 4, 0)]
    [InlineData(8, 3, 0)]
    public void GlassPreviewRequiresMatchingPolygonAndArea(int area, byte corners, int expected)
    {
        var root = new byte[0x74];
        BinaryPrimitives.WriteInt32BigEndian(root, 0x40000101);
        root[15] = root[19] = root[27] = 1;
        root[43] = root[51] = 4;
        root.AsSpan(0x34, 0x34).Fill(255);
        var piece = new byte[52];
        BinaryPrimitives.WriteSingleBigEndian(piece.AsSpan(12), 1);
        BinaryPrimitives.WriteSingleBigEndian(piece.AsSpan(16), 10);
        BinaryPrimitives.WriteSingleBigEndian(piece.AsSpan(28), 1.5f);
        BinaryPrimitives.WriteSingleBigEndian(piece.AsSpan(44), area);
        piece[49] = corners;
        short[] coords = [-32, -32, -32, 32, 32, 32, 32, -32];
        var geometry = new byte[16];
        for (int i = 0; i < coords.Length; i++)
            BinaryPrimitives.WriteInt16BigEndian(geometry.AsSpan(2 * i), coords[i]);
        var draw = new byte[0x288];
        BinaryPrimitives.WriteInt32BigEndian(draw, 0x40000101);
        draw[0x7B] = draw[0x9B] = 3;
        draw.AsSpan(0x7C, 4).Fill(255);
        draw.AsSpan(0x9C, 4).Fill(255);
        var zone = PairZone(XAssetType.FxMap, [.. root, .. new byte[46], .. piece, .. geometry],
            XAssetType.GfxMap, [.. draw, .. new byte[54]], 4096);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var fx = Assert.IsType<FxWorld>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal(expected, fx.Pieces.Length);
        var scene = new Iw4WorldGeometry(Assert.IsType<GfxWorld>(walk.AssetList.Assets[1].XAssetPtr!.Result).Header);
        var mesh = scene.ReadMesh(zone, models: new Dictionary<int, Iw4ModelGeometry>(), completeScene: true);
        Assert.Equal(expected, mesh.GlassPanes);
        Assert.Equal(6 * expected, mesh.Indices.Length);
        Assert.Equal(mesh.Positions.Length, mesh.TextureCoordinates.Length);
        if (expected == 1)
        {
            Assert.Equal(new System.Numerics.Vector3(9, -1, 0), mesh.Positions[3]);
            Assert.True(Assert.Single(mesh.ColorRanges).GlassPane);
        }
    }

    [Fact]
    public void GlassAllocationsDoNotConsumeFileBytes()
    {
        var root = new byte[0x74];
        foreach (int offset in new[] { 0x0C, 0x10, 0x18, 0x28, 0x30 })
            root[offset + 3] = 1;
        root.AsSpan(0x34, 0x34).Fill(255);
        byte[] body = [.. root, .. new byte[44 + 2 + 52 + 4]];
        var result = ReadFirstBody(XAssetType.FxMap, body);
        Assert.True(result.ReachedPayloadEnd);
        var glass = Assert.IsType<FxWorld>(result.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Single(glass.Definitions);
        Assert.Equal(52, glass.GeometryOffset - glass.PieceOffset);
        body[^8] = 1;
        Assert.Contains("glass definition", ReadFirstBody(XAssetType.FxMap, body).Error);
    }

    [Fact]
    public void ImpactTableHasFifteenRowsBeforeNextAsset()
    {
        var body = new byte[8 + 15 * 35 * 4];
        body.AsSpan(4, 4).Fill(255);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(body.Length - 4), 0x40002221);
        var walk = ReadFirstBody(XAssetType.ImpactFx, body);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var table = Assert.IsType<ImpactTable>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal(525, table.Slots.Count);
        Assert.Equal(0x40002221, table.Slots[^1].Raw);
        Assert.Null(table.Slots[^1].Result);
        Assert.Equal(15, table.Preview().Rows.Count);
        body[4] = 0;
        Assert.Contains("impact table", ReadFirstBody(XAssetType.ImpactFx, body).Error);
    }

    [Fact]
    public void PresetAndPrimaryLightNamesAreConsumedInOrder()
    {
        var preset = new byte[44];
        preset.AsSpan(0, 4).Fill(255);
        preset.AsSpan(28, 4).Fill(255);
        BinaryPrimitives.WriteSingleBigEndian(preset.AsSpan(8), 2.5f);
        var result = ReadFirstBody(XAssetType.PhysPreset, [.. preset, .. "metal\0snd\0"u8]);
        Assert.True(result.ReachedPayloadEnd);
        var physics = Assert.IsType<PhysPreset>(result.AssetList.Assets[0].XAssetPtr!.Result);
        Assert.Equal("metal", physics.GetDisplayName);
        Assert.Equal(2.5f, physics.Mass);
        Assert.Equal("snd", physics.SoundAliasPrefix!.Result);
        var world = new byte[16 + 68];
        world[11] = 1;
        world.AsSpan(12, 4).Fill(255);
        world.AsSpan(80, 4).Fill(255);
        Assert.True(ReadFirstBody(XAssetType.ComMap, [.. world, .. "light\0"u8]).ReachedPayloadEnd);
    }

    [Theory]
    [InlineData(",metal", 1)]
    [InlineData("metal", 0)]
    [InlineData("metal_alt", 1)]
    public void TechSetSearchRejectsReferencesEmptySlotsAndDifferentNames(string name, int slots)
    {
        var search = new Iw4TechSetSearch(["metal"]);
        search.Add("other.ff", TechSetZone(name, slots));
        Assert.Empty(search.Matches);
    }

    [Fact]
    public void Ps3ShaderFieldsUseSharedRoutesAndBigEndianRows()
    {
        var declaration = new MaterialVertexDeclaration { Raw = [2, 1, 0, 0, 2, 8] };
        var layout = Assert.IsType<FastFileLib.WaWVertexDeclaration>(declaration.Layout);
        Assert.True(layout.HasOptionalSource);
        Assert.Equal(new FastFileLib.WaWVertexRoute(2, 8), layout.Routes[1]);
        declaration.Raw[0] = 3;
        Assert.Null(declaration.Layout);
        var argument = new MaterialShaderArgument
        {
            Type = MaterialShaderArgumentType.MTL_ARG_CODE_PIXEL_CONST, Raw = 0x01230204
        };
        Assert.Equal(new FastFileLib.WaWCodeConstant(0x123, 2, 4), argument.Decoded.CodeConstant);
        Assert.Null(argument.Decoded.MaterialHash);
    }

    [Theory]
    [InlineData(0x4000001D, true)]
    [InlineData(0x4000001E, false)]
    public void TechniqueSlotReusesOnlyAnEarlierTechniqueStart(int address, bool resolved)
    {
        var root = new byte[156];
        root.AsSpan(0, 4).Fill(255);
        root.AsSpan(8, 4).Fill(255);
        BinaryPrimitives.WriteInt32BigEndian(root.AsSpan(12), address);
        var technique = new byte[8];
        technique.AsSpan(0, 4).Fill(255);
        var read = ReadPair(XAssetType.Techset, [.. root, .. "set\0"u8, .. technique, .. "lit\0"u8],
            XAssetType.Localize, new byte[8], 40);
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var slots = Assert.IsType<MaterialTechniqueSet>(read.AssetList.Assets[0].XAssetPtr!.Result).Techniques;
        Assert.NotNull(slots[0].Result);
        Assert.Equal(resolved, ReferenceEquals(slots[0].Result, slots[1].Result));
    }

    [Theory]
    [InlineData(0x40000019, 1, true)]
    [InlineData(0x40000019, 2, false)]
    [InlineData(0x4000001A, 1, false)]
    [InlineData(0x40000025, 1, false)]
    public void SharedMaterialTablesRequireExactTypeAddressAndCount(int address, byte count, bool resolved)
    {
        var first = new byte[168];
        first[61] = first[63] = 1;
        first.AsSpan(152, 4).Fill(255);
        first.AsSpan(160, 4).Fill(255);
        var second = (byte[])first.Clone();
        second[61] = count;
        BinaryPrimitives.WriteInt32BigEndian(second.AsSpan(152), address);
        BinaryPrimitives.WriteInt32BigEndian(second.AsSpan(160), 0x40000025);
        var read = ReadPair(XAssetType.Material, [.. first, .. new byte[20]], XAssetType.Material, second, 44);
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var materials = read.AssetList.Assets.Select(a => Assert.IsType<Material>(a.XAssetPtr!.Result)).ToArray();
        Assert.Single(materials[0].TextureTable!.Result!);
        Assert.Equal(resolved, ReferenceEquals(materials[0].TextureTable!.Result, materials[1].TextureTable!.Result));
        Assert.Single(materials[0].StateBitTable!.Result!);
        Assert.Same(materials[0].StateBitTable!.Result, materials[1].StateBitTable!.Result);
    }

    [Fact]
    public void TechSetSearchPrefersMoreDecodedSlotsAndIgnoresIncompleteFiles()
    {
        var search = new Iw4TechSetSearch(["metal"]);
        search.Add("partial.ff", TechSetZone("metal", 3, truncate: true));
        Assert.Equal(1, search.Skipped);
        search.Add("first.ff", TechSetZone("Metal", 1));
        search.Add("second.ff", TechSetZone("metal", 2));
        search.Add("third.ff", TechSetZone("metal", 2));
        var match = search.Matches["METAL"];
        Assert.Equal("second.ff", match.Path);
        Assert.Equal(2, match.DecodedSlots);
        Assert.Equal(37, match.Definition.Techniques.Length);
        Assert.Equal(1, match.Definition.Techniques[1].Result!.PassCount);
        Assert.Equal(3, search.FilesRead);
    }

    private static Iw4ZoneReadResult TechSetZone(string name, int slots, bool truncate = false)
    {
        var root = new byte[156];
        root.AsSpan(0, 4).Fill(255);
        root.AsSpan(8, slots * 4).Fill(255);
        var techniques = new byte[slots * 32];
        for (int i = 0; i < slots; i++) techniques[32 * i + 7] = 1;
        var zone = PairZone(XAssetType.Techset, [.. root, .. Encoding.ASCII.GetBytes(name), 0, .. techniques],
            XAssetType.Localize, new byte[8], 4096);
        var read = new Iw4ZoneReader(truncate ? zone[..^1] : zone).Read();
        if (!truncate) Assert.True(read.ReachedPayloadEnd, read.Error);
        return read;
    }

    [Theory]
    [InlineData(0x4000000D, 24, true)] // 4 pointer bytes + "hi\0" aligned to 8, then the header cell at +4
    [InlineData(0x4000000D, 23, false)] // pool exceeds LARGE
    [InlineData(0x40000009, 24, false)] // type word
    [InlineData(0x4000000E, 24, false)] // unaligned
    [InlineData(0x3000000D, 24, false)] // wrong block
    [InlineData(0x40000015, 24, false)] // current material slot
    public void TechniqueAliasRequiresLoadedMatchingPoolCell(int encoded, int capacity, bool found)
    {
        var techset = new byte[156];
        techset.AsSpan(0, 4).Fill(255);
        var material = new byte[168];
        BinaryPrimitives.WriteInt32BigEndian(material.AsSpan(148), encoded);
        var result = ReadPair(XAssetType.Techset, [.. techset, .. "example\0"u8], XAssetType.Material, material, capacity);
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var slots = result.AssetList.Assets;
        var pointer = Assert.IsType<Material>(slots[1].XAssetPtr!.Result).TechniqueSet!;
        Assert.Equal(encoded, pointer.Raw);
        Assert.Equal(found ? 1 : 0, result.Allocations.ResolvedAliases);
        Assert.Equal(found ? 0 : (int?)null, pointer.PoolIndex);
        Assert.Equal(found ? "example" : null, pointer.Result?.Name);
        if (found) Assert.Same(slots[0].XAssetPtr!.Result, pointer.Result);
        Assert.Equal(59, slots[0].PoolOffset);
    }

    [Fact]
    public void MaterialCannotUseAnImageCellAsATechniqueSet()
    {
        var material = new byte[168];
        BinaryPrimitives.WriteInt32BigEndian(material.AsSpan(148), 0x4000000D);
        var result = ReadPair(XAssetType.Image, new byte[80], XAssetType.Material, material, 24);
        Assert.True(result.ReachedPayloadEnd, result.Error);
        Assert.Null(Assert.IsType<Material>(result.AssetList.Assets[1].XAssetPtr!.Result).TechniqueSet!.Result);
        Assert.Equal(0, result.Allocations.ResolvedAliases);
    }

    [Fact]
    public void InlineCubemapUsesSeparateAlignedFacesAndPackedMips()
    {
        var image = ImageRoot(0x85, 0x01AAE4, 2, 2, 768);
        image[3] = 1;
        image[80 + 5 * 128 + 16] = 255;
        image[80 + 5 * 128 + 17] = 123;
        var zone = PairZone(XAssetType.Image, image, XAssetType.Localize, new byte[8], 100);
        var read = new Iw4ZoneReader(zone).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var preview = Assert.Single(read.Images).Preview!;
        Assert.Equal(6, preview.FaceCount);
        Assert.Equal(2, preview.Mips.Count);
        Assert.Equal(128, preview.FaceStride);
        Assert.Equal(75 + 80 + 5 * 128 + 16, preview.GetMipOffset(1, 5));
        Assert.Equal(unchecked((int)0xFF7B0000), preview.DecodeMip(zone, 1, 5)!.Pixels.Span[0]);
        Assert.False(preview.CanReplace(zone));
        Assert.Null(preview.DecodeMip(zone, 0, 6));
    }

    [Theory]
    [InlineData(0x01AAE4, 0xFFFF0000u)]
    [InlineData(0x01AA56, 0x00FFFFFFu)]
    [InlineData(0x0156AA, 0x00FFFFFFu)]
    [InlineData(0x01A9AA, 0xFF000000u)]
    public void Dxt1ImageRespectsThePs3ChannelRemap(int remap, uint expected)
    {
        var image = ImageRoot(0xA6, remap, 4, 1, 128);
        image[81] = 0xF8;
        var zone = PairZone(XAssetType.Image, image, XAssetType.Localize, new byte[8], 100);
        var preview = Assert.Single(new Iw4ZoneReader(zone).Read().Images).Preview!;
        Assert.Equal("DXT1", preview.FormatName);
        Assert.Equal(expected, (uint)preview.DecodeMip(zone, 0)!.Pixels.Span[0]);
    }

    [Fact]
    public void StreamedImageValidatesPackedMipCountsAndCompleteChainSizes()
    {
        var image = ImageRoot(0x86, 0x01AAE4, 1, 1, 0);
        image[0x27] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(44), 0x00400040);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(48), 0x1C000B00);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(52), 0x00800080);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(56), 0x20002B00);
        var loaded = Assert.Single(ReadFirstBody(XAssetType.Image, image).Images);
        Assert.Null(loaded.Preview);
        Assert.Equal(new ImageStreamLevel(64, 64, 7, 2816), loaded.StreamLevels[0]);
        Assert.Equal(new ImageStreamLevel(128, 128, 8, 11008), loaded.StreamLevels[1]);
        image[59]++;
        Assert.Empty(Assert.Single(ReadFirstBody(XAssetType.Image, image).Images).StreamLevels);
    }

    [Fact]
    public void AnUnsupportedImageLayoutCannotBorrowPixelsFromTheNextAsset()
    {
        var image = ImageRoot(0x85, 0x01AAE4, 8, 1, 128);
        var read = ReadFirstBody(XAssetType.Image, image);
        Assert.True(read.ReachedPayloadEnd, read.Error);
        Assert.Null(Assert.Single(read.Images).Preview);
        image[9] = image[11] = 4;
        image[7] = 0;
        Assert.Null(Assert.Single(ReadFirstBody(XAssetType.Image, image).Images).Preview);
    }

    [Fact]
    public void SkyCubeRequiresCompleteExpandedFacesAndMatchingArchive()
    {
        var image = ImageRoot(0x86, 0x01AAE4, 1, 1, 0);
        image[3] = image[0x27] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(44), 0x00040004);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(48), 0x04000300);
        var walk = ReadFirstBody(XAssetType.Image, image);
        var header = new byte[37 + 4 * Mw2ConsoleHeader.EntrySize];
        header[28] = 4;
        int[] record = [1, 20, 900, 32, 32];
        for (int i = 0; i < record.Length; i++)
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(29 + i * 4), record[i]);
        Assert.Null(Iw4ImageStreams.Attach(walk, new MemoryStream(header)));
        var source = Assert.Single(walk.Images).StreamTexture!;
        Assert.True(source.IsCube);
        var bytes = new byte[32 + 6 * 128];
        bytes[672] = bytes[673] = 255;
        using var archive = new MemoryStream(bytes);
        Assert.Null(source.DecodeExpanded(archive, 1, source.Levels[0]));
        Assert.Null(source.DecodeExpandedCube(archive, 2));
        var sky = source.DecodeExpandedCube(archive, 1);
        Assert.NotNull(sky);
        Assert.Equal(6, sky.Faces.Length);
        Assert.Equal(-1, sky.Faces[5].Pixels.Span[0]);
        Assert.NotEqual(-1, sky.Faces[0].Pixels.Span[0]);
        archive.SetLength(bytes.Length - 1);
        Assert.Null(source.DecodeExpandedCube(archive, 1));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(25)] // wrong count
    [InlineData(29 + 20 + 8)] // conflicting end for the same logical block
    [InlineData(29 + 20 + 12)] // inconsistent skip
    [InlineData(29 + 40)] // unused slot
    [InlineData(0)] // overlapping logical data within a shared block
    public void StreamTableRequiresAllSlotsToAgree(int corrupt)
    {
        var image = ImageRoot(0x86, 0x01AAE4, 1, 1, 0);
        image[0x27] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(44), 0x00400040);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(48), 0x1C000B00);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(52), 0x00800080);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(56), 0x20002B00);
        var walk = ReadFirstBody(XAssetType.Image, image);
        var levels = Assert.Single(walk.Images).StreamLevels;
        var header = new byte[37 + 4 * Mw2ConsoleHeader.EntrySize];
        header[28] = 4;
        int[] fields = [3, 100, 500, 0, 65536, 3, 100, 500, 2816, 65536 + 2816];
        for (int i = 0; i < fields.Length; i++)
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(29 + i * 4), fields[i]);
        if (corrupt == 0) header[29 + 20 + 14] = header[29 + 20 + 18] = 1;
        else if (corrupt > 0) header[corrupt + 3]++;
        var error = Iw4ImageStreams.Attach(walk, new MemoryStream(header));
        if (corrupt >= 0)
        {
            Assert.NotNull(error);
            Assert.All(levels, l => Assert.Null(l.Range));
            return;
        }
        Assert.Null(error);
        Assert.Equal(new ImageStreamRange(3, 100, 500, 0, 65536, 2816), levels[0].Range);
        Assert.Equal(new ImageStreamRange(3, 100, 500, 2816, 68352, 8192), levels[1].Range);

        var source = Assert.Single(walk.Images).StreamTexture!;
        var bytes = new byte[68352 + 8192];
        bytes[68352] = bytes[68353] = 255; // white BC1 endpoint at the second logical start
        using var archive = new MemoryStream(bytes);
        Assert.Null(source.DecodeExpanded(archive, 2, levels[1]));
        var texture = source.DecodeExpanded(archive, 3, levels[1]);
        Assert.NotNull(texture);
        Assert.Equal(128, texture.Width);
        Assert.Equal(-1, texture.Pixels.Span[0]);
        Assert.Equal(64, source.DecodeExpanded(archive, 3, levels[0])!.Width);
        archive.SetLength(bytes.Length - 1);
        Assert.Null(source.DecodeExpanded(archive, 3, levels[1]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ModelMapsLodMaterialSlotAndRejectsNonfiniteUvsWithoutLosingGeometry(bool layered)
    {
        var model = ModelBody(0x15, -1);
        model[6] = 2;
        model[0x47] = 1;
        model.AsSpan(0x3C, 4).Fill(255);
        var material = new byte[168 + (layered ? 24 : 12)];
        material[61] = (byte)(layered ? 2 : 1);
        if (layered)
        {
            BinaryPrimitives.WriteUInt32BigEndian(material.AsSpan(168), 0xA0AB1041);
            BinaryPrimitives.WriteUInt32BigEndian(material.AsSpan(180), 0xB60D1850);
            material[186] = (byte)'1';
            material[187] = (byte)MaterialTextureSemantic.TS_COLOR_MAP;
        }
        material.AsSpan(152, 4).Fill(255);
        material[175] = (byte)MaterialTextureSemantic.TS_COLOR_MAP;
        material.AsSpan(176, 4).Fill(255);
        var image = ImageRoot(0x8B, 0x01AAAB, 1, 1, 128);
        byte[] body = [.. model[..0x120], 0, 0, 0, 0, 255, 255, 255, 255,
            .. material, .. image, .. model[0x120..]];
        var zone = PairZone(XAssetType.XModel, body, XAssetType.Localize, new byte[8], 100);
        var read = new Iw4ZoneReader(zone).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var lod = Assert.Single(Assert.Single(read.Models).Lods);
        int offset = lod.Surfaces[0].AttributeDataOffset + 4;
        BinaryPrimitives.WriteHalfBigEndian(zone.AsSpan(offset), (Half)0.25);
        BinaryPrimitives.WriteHalfBigEndian(zone.AsSpan(offset + 2), (Half)(-2));
        var mesh = lod.ReadMesh(zone, 0);
        Assert.Equal(new System.Numerics.Vector2(0.25f, -2), mesh.TextureCoordinates[0]);
        var range = Assert.Single(mesh.UvRanges);
        Assert.NotNull(range.Material!.ColorImage!.DecodeBaseMip(zone));
        Assert.False(range.Inferred);
        BinaryPrimitives.WriteHalfBigEndian(zone.AsSpan(offset), Half.NaN);
        mesh = lod.ReadMesh(zone);
        Assert.Empty(mesh.UvRanges);
        Assert.Equal(3, mesh.Positions.Length);
    }

    [Theory]
    [InlineData(0x4000010D, 2)] // +12 between image fields
    [InlineData(0x40000109, 0)]
    [InlineData(0x40000111, 0)]
    [InlineData(0x4000010E, 0)]
    [InlineData(0x1000010D, 0)]
    [InlineData(0x40001001, 0)]
    public void SharedImageCellsRequireConsistentTextureTableSpacing(int second, int expected)
    {
        var zone = PairZone(XAssetType.Material, TextureMaterial(-1, -1),
            XAssetType.Material, TextureMaterial(0x40000101, second), 4096);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Equal(expected, walk.Allocations.InferredImageLinks);
        Assert.Equal(0, walk.Allocations.ResolvedAliases);
        var target = Assert.IsType<Material>(walk.AssetList.Assets[1].XAssetPtr!.Result);
        var textures = target.TextureTable!.Result!;
        for (int i = 0; i < 2; i++)
        {
            Assert.Null(textures[i].Info!.Image!.Result);
            Assert.Equal(i == 0 ? 0x40000101 : second, textures[i].Info!.Image!.Raw);
            Assert.Single(walk.Images[i].MaterialUses, u => !u.Inferred);
            if (expected == 0)
            {
                Assert.Null(textures[i].InferredImage);
                Assert.Single(walk.Images[i].MaterialUses);
            }
            else
            {
                Assert.Same(walk.Images[i], textures[i].InferredImage);
                Assert.Equal(target.Offset, Assert.Single(walk.Images[i].MaterialUses, u => u.Inferred).Offset);
            }
        }
    }

    [Fact]
    public void SharedImageWithTwoPossibleProvidersOrAnIncompleteWalkStaysUnknown()
    {
        var zone = PairZone(XAssetType.Material, TextureMaterial(-1, -1),
            XAssetType.Material, TextureMaterial(0x40000101), 4096);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Equal(0, walk.Allocations.InferredImageLinks);
        var incomplete = PairZone(XAssetType.Material, TextureMaterial(-1),
            XAssetType.Material, TextureMaterial(0x40000101), 4096);
        BinaryPrimitives.WriteInt32BigEndian(incomplete, incomplete.Length - 0x24 + 1);
        walk = new Iw4ZoneReader(incomplete).Read();
        Assert.False(walk.ReachedPayloadEnd);
        Assert.Equal(0, walk.Allocations.InferredImageLinks);
    }

    [Theory]
    [InlineData(0x40000101, true)]
    [InlineData(0x40000102, false)]
    public void ModelColorPreviewKeepsSharedHandleWhenImageChainFails(int imagePointer, bool linked)
    {
        var model = ModelBody(0x15, -1);
        model[6] = 2;
        model[0x47] = 1;
        model.AsSpan(0x3C, 4).Fill(255);
        byte[] body = [.. model[..0x120], 255, 255, 255, 255, 0x40, 0, 2, 1,
            .. TextureMaterial(imagePointer), .. model[0x120..]];
        var zone = PairZone(XAssetType.Material, TextureMaterial(-1), XAssetType.XModel, body, 4096);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(12), 48);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Equal(1, walk.Allocations.InferredMaterialHandles);
        var handle = Assert.Single(walk.Models[0].Lods[0].Materials);
        Assert.NotNull(handle.InferredProvider);
        var preview = handle.GetPreviewMaterial();
        Assert.Equal(linked, preview.InferredColorMap);
        Assert.Equal(linked ? walk.Images[0].DisplayName : null, preview.ColorName);
    }

    [Theory]
    [InlineData(5, 2, 2, true)] // Only the second image can supply a color map.
    [InlineData(0, 2, 2, false)] // Zero does not exclude a default image.
    [InlineData(5, 2, 5, false)] // Mixed uses of one address.
    [InlineData(2, 2, 2, false)] // Both providers fit.
    public void Ps3ImageRoleCanExcludeIncompatibleProviders(int firstRole, int secondRole, int lastUse, bool match)
    {
        var source = TextureMaterial(-1, -1);
        const int image = 168 + 2 * 12;
        source[image + 0x18] = 3;
        source[image + 0x19] = (byte)firstRole;
        source[image + 0x1A] = 1;
        source[image + 80 + 0x19] = (byte)secondRole;
        var target = TextureMaterial(0x40000101, 0x40000101);
        target[175 + 12] = (byte)lastUse;
        var walk = ReadPair(XAssetType.Material, source, XAssetType.Material, target, 4096);
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Equal(3, walk.Images[0].MapType);
        Assert.Equal(firstRole, walk.Images[0].Semantic);
        Assert.Equal(1, walk.Images[0].Category);
        Assert.Equal(match ? 2 : 0, walk.Allocations.InferredImageLinks);
        var material = Assert.IsType<Material>(walk.AssetList.Assets[1].XAssetPtr!.Result);
        foreach (var texture in material.TextureTable!.Result!)
        {
            Assert.Null(texture.Info!.Image!.Result);
            Assert.Same(match ? walk.Images[1] : null, texture.InferredImage);
        }
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    public void DistinctImageAliasesCannotReuseOneUntrackedLightImage(int aliases, int expected)
    {
        byte[] light = [0, 0, 0, 0, 255, 255, 255, 255, .. ImageRoot(0x8B, 0x01AAAB, 1, 1, 0), .. new byte[8]];
        var targets = TextureMaterial(Enumerable.Range(0, aliases).Select(i => 0x40000101 + 12 * i).ToArray());
        var template = PairZone(XAssetType.LightDef, light, XAssetType.Material, TextureMaterial(-1), 4096);
        byte[] zone = [.. template[..75], .. template[67..75], .. template[75..], .. targets];
        BinaryPrimitives.WriteInt32BigEndian(zone, zone.Length - 0x24);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(0x2C), 3);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Equal(expected, walk.Allocations.InferredImageLinks);
        var material = Assert.IsType<Material>(walk.AssetList.Assets[2].XAssetPtr!.Result);
        var textures = material.TextureTable!.Result!;
        Assert.Null(textures[0].InferredImage);
        Assert.All(textures, t => Assert.Null(t.Info!.Image!.Result));
        if (expected == 1) Assert.Same(walk.Images[1], textures[1].InferredImage);
    }

    private static byte[] TextureMaterial(params int[] pointers)
    {
        var body = new byte[168 + 12 * pointers.Length];
        body[61] = (byte)pointers.Length;
        body.AsSpan(152, 4).Fill(255);
        for (int i = 0; i < pointers.Length; i++)
        {
            body[175 + 12 * i] = (byte)MaterialTextureSemantic.TS_COLOR_MAP;
            BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(176 + 12 * i), pointers[i]);
        }
        return [.. body, .. pointers.Where(p => p == -1).SelectMany(_ => ImageRoot(0x8B, 0x01AAAB, 1, 1, 0))];
    }

    [Theory]
    [InlineData(MaterialTextureSemantic.TS_2D, true)]
    [InlineData(MaterialTextureSemantic.TS_COLOR_MAP, true)]
    [InlineData(MaterialTextureSemantic.TS_NORMAL_MAP, false)]
    public void MenuBackgroundResolvesOnlyColorTextures(MaterialTextureSemantic semantic, bool visible)
    {
        var image = ImageRoot(0x8B, 0x01AAAB, 1, 1, 128);
        image[80] = 23;
        image[81] = 200;
        var material = TextureMaterial(0x4000000D);
        material[175] = (byte)semantic;
        var zone = PairZone(XAssetType.Image, image, XAssetType.Material, material, 100);
        var read = new Iw4ZoneReader(zone).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var preview = Iw4SurfaceMaterial.FromMenuBackground(-1, Assert.Single(read.Materials));
        Assert.Equal(visible, preview.ColorImage != null);
        if (visible)
            Assert.Equal(0xC8171717u, (uint)preview.ColorImage!.DecodeMip(zone, 0)!.Pixels.Span[0]);
    }

    [Fact]
    public void MaterialAliasReusesTheImageAndRecordsItsSemantic()
    {
        var image = ImageRoot(0x8B, 0x01AAAB, 1, 1, 128);
        image[80] = 23;
        image[81] = 200;
        var material = new byte[168 + 12];
        material[61] = 1;
        material.AsSpan(152, 4).Fill(255);
        material[175] = (byte)MaterialTextureSemantic.TS_COLOR_MAP;
        BinaryPrimitives.WriteInt32BigEndian(material.AsSpan(176), 0x4000000D);
        var zone = PairZone(XAssetType.Image, image, XAssetType.Material, material, 100);
        var read = new Iw4ZoneReader(zone).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var parsed = Assert.Single(read.Images);
        var use = Assert.Single(parsed.MaterialUses);
        Assert.Equal(MaterialTextureSemantic.TS_COLOR_MAP, use.Semantic);
        Assert.Equal(75 + image.Length, use.Offset);
        Assert.Equal(0xC8171717u, (uint)parsed.Preview!.DecodeMip(zone, 0)!.Pixels.Span[0]);
    }

    private static byte[] ImageRoot(byte format, int remap, byte side, byte mipCount, int size)
    {
        var image = new byte[80 + size];
        image[0] = format;
        image[1] = mipCount;
        image[2] = 2;
        BinaryPrimitives.WriteInt32BigEndian(image.AsSpan(4), remap);
        image[9] = image[11] = side;
        image[13] = 1;
        BinaryPrimitives.WriteInt32BigEndian(image.AsSpan(28), size);
        if (size > 0) image.AsSpan(40, 4).Fill(255);
        return image;
    }

    [Fact]
    public void ImagePackingAlignsOnlyTheBlockAndRejectsNegativeLengths()
    {
        byte[] image = new byte[83];
        image[31] = 3;
        image.AsSpan(40, 4).Fill(255);
        var result = ReadPair(XAssetType.Image, image, XAssetType.Image, image, 100);
        Assert.True(result.ReachedPayloadEnd, result.Error);
        var second = Assert.IsType<GfxImage>(result.AssetList.Assets[1].XAssetPtr!.Result);
        Assert.Equal(75 + image.Length, second.Offset);
        Assert.Equal(128, second.LoadDef!.Result!.PackedImageOffset);
        Assert.Equal(131, result.Allocations.PackedImageBytes);
        image[28] = 255;
        Assert.Contains("Negative image resource", ReadFirstBody(XAssetType.Image, image).Error);
    }

    private static (byte[] Root, byte[] Table, byte[] Surfaces, byte[] Placements) WorldWithSharedCells()
    {
        var root = new byte[0x288];
        root[0x13] = root[0x1DB] = root[0x103] = 2;
        root[0x1D7] = 4;
        foreach (int field in new[] { 0x104, 0x21C, 0x220, 0x224, 0x228, 0x22C })
            root.AsSpan(field, 4).Fill(255);
        var table = new byte[16];
        table.AsSpan(0, 4).Fill(255);
        table.AsSpan(8, 4).Fill(255);
        var surfaces = new byte[56];
        BinaryPrimitives.WriteInt32BigEndian(surfaces.AsSpan(20), 0x40000101);
        BinaryPrimitives.WriteInt32BigEndian(surfaces.AsSpan(48), 0x40000109);
        var placements = new byte[4 * 44];
        placements.AsSpan(28, 4).Fill(255);
        placements.AsSpan(116, 4).Fill(255);
        BinaryPrimitives.WriteInt32BigEndian(placements.AsSpan(72), 0x4000101D);
        BinaryPrimitives.WriteInt32BigEndian(placements.AsSpan(160), 0x40001075);
        return (root, table, surfaces, placements);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlacementTableSeparatesModelHandleFromEarlierWorldMaterials(bool valid)
    {
        var (root, table, surfaces, placements) = WorldWithSharedCells();
        if (!valid) placements[163]++;
        byte[] body = [.. root, .. table, .. new byte[336 + 4 + 144], .. surfaces, .. new byte[64],
            .. placements, .. WithHandles(-1, 0x40001201), .. new byte[288]];
        var zone = PairZone(XAssetType.GfxMap, body, XAssetType.Localize, new byte[8], 8192);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(12), 48);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var handle = Assert.Single(walk.Models[0].Lods[0].Materials);
        Assert.Equal(0x40001201, handle.Pointer);
        Assert.Equal(valid, handle.InferredProvider != null);
        Assert.Equal(0, walk.Allocations.ResolvedAliases);
    }

    [Fact]
    public void WorldLinksStayInferredAndRequireConsistentCellStrides()
    {
        var (root, table, surfaces, placements) = WorldWithSharedCells();
        GfxWorldHeader Walk()
        {
            byte[] body = [.. root, .. table, .. new byte[336 + 4 + 144], .. surfaces, .. new byte[64],
                .. placements, .. new byte[2 * 288]];
            var read = ReadPair(XAssetType.GfxMap, body, XAssetType.Localize, new byte[8], 8192);
            Assert.True(read.ReachedPayloadEnd, read.Error);
            return Assert.IsType<GfxWorld>(read.AssetList.Assets[0].XAssetPtr!.Result).Header;
        }

        var world = Walk();
        Assert.Equal(1, world.Surfaces[1].InferredMaterialIndex);
        Assert.Equal(2, world.Placements[3].InferredModelIndex);
        Assert.Null(world.Placements[3].Model.Result);
        placements[163]++;
        Assert.Null(Walk().InferredPlacementBlockOffset);
        surfaces[51]++;
        Assert.Null(Walk().InferredMaterialBlockOffset);
    }

    private static Iw4ZoneReadResult ReadPair(XAssetType first, byte[] body, XAssetType second, byte[] next, int capacity) =>
        new Iw4ZoneReader(PairZone(first, body, second, next, capacity)).Read();

    [Theory]
    [InlineData(40, 0x4000001D, true)]  // exact menu cell at LARGE +28
    [InlineData(40, 0x40000019, false)] // direct string, not an alias cell
    [InlineData(40, 0x4000001E, false)] // inside the pointer
    [InlineData(40, 0x3000001D, false)] // wrong block
    [InlineData(39, 0x4000001D, false)]
    [InlineData(41, 0x4000001D, false)]
    public void LargeReplaySeparatesDirectStringsFromMenuCells(int capacity, int raw, bool found)
    {
        // One script slot and "hi" put the two-slot pool at +8. TEMP roots do
        // not advance LARGE. "m" consumes two bytes, then align the slot to +28.
        byte[] first = [255,255,255,255, 0,0,0,1, 255,255,255,255, .. "m\0"u8,
            255,255,255,255, 255,255,255,255, .. new byte[748], .. "a\0"u8];
        byte[] second = [0x40,0,0,25, 0,0,0,1, 255,255,255,255, 0,0,0,0];
        BinaryPrimitives.WriteInt32BigEndian(second.AsSpan(12), raw);
        byte[] zone = PairZone(XAssetType.MenuFile, first, XAssetType.MenuFile, second, capacity);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var source = Assert.IsType<MenuList>(walk.AssetList.Assets[0].XAssetPtr!.Result);
        var list = Assert.IsType<MenuList>(walk.AssetList.Assets[1].XAssetPtr!.Result);
        var slot = Assert.Single(list.Menus!.Result!);
        Assert.Equal(found ? 1 : 0, walk.Allocations.ResolvedLargeAliases);
        Assert.Equal(raw, slot.Raw);
        Assert.False(slot.HasSourceSpan);
        Assert.Null(slot.PoolIndex);
        Assert.Equal(capacity == 40 ? "m" : null, list.NamePtr!.Result);
        if (found)
            Assert.Same(Assert.IsType<MenuDef>(source.Menus!.Result![0].Result), slot.Result);
        else
            Assert.Null(slot.Result);
    }

    private static FastFileLib.ZoneAssetCatalog PairCatalog(byte[] zone) =>
        FastFileLib.ZoneAssetCatalog.FromTable(zone, 59, 2, FastFileLib.GameVersion.MW2, false, false, false);

    [Theory]
    [InlineData(65, true)]
    [InlineData(66, false)]
    public void TableCellsRequireExactMenuExpressionStringTargets(int address, bool resolved)
    {
        var menu = new byte[752];
        menu.AsSpan(0, 4).Fill(255);
        menu.AsSpan(248, 4).Fill(255); // visible expression
        var statement = new byte[24];
        statement[3] = 1;
        statement.AsSpan(4, 4).Fill(255);
        byte[] entry = [0,0,0,1, 0,0,0,2, 255,255,255,255];
        var table = new byte[16];
        table.AsSpan(0, 4).Fill(255);
        table[7] = table[11] = 1;
        table.AsSpan(12, 4).Fill(255);
        var cell = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(cell, 0x40000000 + address);
        var zone = PairZone(XAssetType.Menu, [.. menu, .. "abc\0"u8, .. statement, .. entry, .. "key\0"u8],
            XAssetType.StringTable, [.. table, .. "csv\0"u8, .. cell], 80);
        var read = new Iw4ZoneReader(zone).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        Assert.Equal(80, read.Allocations.ReplayedLargeBytes);
        var parsed = Assert.IsType<StringTable>(read.AssetList.Assets[1].XAssetPtr!.Result);
        Assert.Equal(resolved ? "key" : null, Assert.Single(parsed.Strings).StringPtr!.Result);
        var catalog = PairCatalog(zone);
        Assert.Equal(FastFileLib.AssetParseLevel.Full, catalog.Entries[0].Level);
        Assert.Equal(resolved, catalog.Entries[1].Level == FastFileLib.AssetParseLevel.Full);
    }

    [Theory]
    [InlineData(77, true)]
    [InlineData(78, false)]
    public void ExpressionOperandCanUseAnEarlierQueuedStringOnlyAtItsStart(int address, bool valid)
    {
        var menu = new byte[752];
        menu.AsSpan(0, 4).Fill(255);
        menu.AsSpan(248, 4).Fill(255);
        var statement = new byte[24];
        statement[3] = 2;
        statement.AsSpan(4, 4).Fill(255);
        byte[] entry = [0,0,0,1, 0,0,0,2, 255,255,255,255];
        var second = entry.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(second.AsSpan(8), 0x40000000 + address);
        var zone = PairZone(XAssetType.Menu,
            [.. menu, .. "abc\0"u8, .. statement, .. entry, .. second, .. "key\0"u8],
            XAssetType.Localize, new byte[8], 80);
        var read = new Iw4ZoneReader(zone).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var parsed = Assert.IsType<MenuDef>(read.AssetList.Assets[0].XAssetPtr!.Result);
        var operands = parsed.VisibleExp!.Result!.Entries!.Result!;
        var target = operands[1].Data!.Operand!.Internals!.StringVal!.Result;
        Assert.Equal(valid ? "key" : null, target?.StringPtr?.Result);
        Assert.Equal(valid, PairCatalog(zone).Entries[0].Level == FastFileLib.AssetParseLevel.Full);
    }

    [Fact]
    public void TableAndSchemaRejectOversizedArraysBeforeAllocation()
    {
        var table = new byte[16];
        BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(4), int.MaxValue);
        table[11] = 2;
        table.AsSpan(12, 4).Fill(255);
        Assert.Contains("dimensions", ReadFirstBody(XAssetType.StringTable, table).Error);
        table[11] = 1;
        Assert.Contains("Truncated string table", ReadFirstBody(XAssetType.StringTable, table).Error);
        var schema = new byte[12];
        BinaryPrimitives.WriteInt32BigEndian(schema.AsSpan(4), int.MaxValue);
        schema.AsSpan(8, 4).Fill(255);
        Assert.Contains("StructuredDataDef count", ReadFirstBody(XAssetType.StructuredDataDef, schema).Error);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void SchemaRequiresValidRootIndexAndExternalTechsetsStayPartial(int index, bool valid)
    {
        var root = new byte[12];
        root.AsSpan(0, 4).Fill(255);
        root[7] = 1;
        root.AsSpan(8, 4).Fill(255);
        var def = new byte[52];
        def[19] = 1;
        def.AsSpan(20, 4).Fill(255);
        def[43] = (byte)StructuredDataTypeCategory.DataStruct;
        def[47] = (byte)index;
        var tech = new byte[156];
        tech.AsSpan(0, 4).Fill(255);
        var zone = PairZone(XAssetType.StructuredDataDef, [.. root, .. "def\0"u8, .. def, .. new byte[16]],
            XAssetType.Techset, [.. tech, .. ",2d\0"u8], 100);
        var catalog = PairCatalog(zone);
        Assert.Equal(valid, catalog.Entries[0].Level == FastFileLib.AssetParseLevel.Full);
        Assert.True(catalog.Entries[1].IsReference);
        Assert.Equal(FastFileLib.AssetParseLevel.Partial, catalog.Entries[1].Level);
        Assert.Contains("External techset", catalog.Entries[1].Detail);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void ModelArrayCanOnlyReuseExactlyZeroedTagStorage(int firstTag, bool valid)
    {
        var variant = new byte[0x74];
        variant.AsSpan(0, 8).Fill(255);
        variant.AsSpan(12, 4).Fill(255);
        var tags = new byte[64];
        tags[1] = (byte)firstTag;
        var shared = new byte[0x74];
        shared.AsSpan(0, 8).Fill(255);
        var def = new byte[0x684];
        const int tagStart = 24 + 4 + 0x684;
        BinaryPrimitives.WriteInt32BigEndian(def.AsSpan(0x1D8), 0x40000001 + tagStart);
        var zone = PairZone(XAssetType.Weapon, [.. variant, .. "one\0"u8, .. new byte[0x684], .. tags],
            XAssetType.Weapon, [.. shared, .. "two\0"u8, .. def], tagStart + 64 + 4 + 0x684);
        var read = new Iw4ZoneReader(zone).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var weapon = Assert.IsType<WeaponVariantDef>(read.AssetList.Assets[1].XAssetPtr!.Result);
        var models = weapon.WeaponDefPtr!.Result!.WorldGunXModel!;
        Assert.Equal(valid ? 16 : 0, models.Result?.Length ?? 0);
        Assert.Equal(valid, PairCatalog(zone).Entries[1].Level == FastFileLib.AssetParseLevel.Full);
    }

    [Fact]
    public void LargeReplayAllowsEarlierStringCellsOnlyAndRequiresCompleteWalk()
    {
        byte[] table = [0,0,0,0, 0,0,0,3, 0,0,0,1, 255,255,255,255,
            0x40,0,0,49, 0,0,0,0, 255,255,255,255, 0,0,0,0,
            0x40,0,0,49, 0,0,0,0, .. "key\0"u8];
        byte[] zone = PairZone(XAssetType.StringTable, table, XAssetType.Localize,
            [0x40,0,0,50, 0x40,0,0,49], 52);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        var cells = Assert.IsType<StringTable>(walk.AssetList.Assets[0].XAssetPtr!.Result).Strings;
        Assert.Null(cells[0].StringPtr!.Result);
        Assert.Equal("key", cells[2].String);
        var entry = Assert.IsType<LocalizeEntry>(walk.AssetList.Assets[1].XAssetPtr!.Result);
        Assert.Null(entry.ValuePtr!.Result);
        Assert.Equal("key", entry.Name);
        Assert.Equal(2, walk.Allocations.ResolvedLargeDirect);

        var partial = new Iw4ZoneReader(zone[..^1]).Read();
        Assert.False(partial.ReachedPayloadEnd);
        Assert.Null(partial.Allocations.ReplayedLargeBytes);
        Assert.Null(Assert.IsType<StringTable>(partial.AssetList.Assets[0].XAssetPtr!.Result).Strings[2].StringPtr!.Result);
    }

    [Theory]
    [InlineData(96, 100, true)]
    [InlineData(97, 100, false)]
    [InlineData(96, 99, false)]
    public void ShaderLiteralAlignmentIsBlockOnlyAndRequiresCapacity(int target, int capacity, bool resolved)
    {
        var set = new byte[156];
        set.AsSpan(0, 4).Fill(255);
        set.AsSpan(8, 4).Fill(255);
        var technique = new byte[32];
        technique.AsSpan(0, 4).Fill(255);
        technique[7] = 1;
        technique[20] = 1;
        technique.AsSpan(28, 4).Fill(255);
        byte[] literal = [0,1,0,0, 255,255,255,255, .. new byte[16]];
        // Pool ends at 24. Name + technique + argument end at 68.
        // The 16-byte literal starts at 80 in LARGE and consumes no file padding.
        var zone = PairZone(XAssetType.Techset, [.. set, .. "set\0"u8, .. technique, .. literal, .. "lit\0"u8],
            XAssetType.Localize, [0x40,0,0,(byte)(target + 1), 0,0,0,0], capacity);
        var read = new Iw4ZoneReader(zone).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        var localized = Assert.IsType<LocalizeEntry>(read.AssetList.Assets[1].XAssetPtr!.Result);
        Assert.Equal(resolved ? "lit" : null, localized.ValuePtr!.Result);
        Assert.Equal(resolved ? 0 : 1, read.AssetList.Assets[1].MissingFields.Count);
    }

    [Theory]
    [InlineData(32, true)]
    [InlineData(33, false)]
    public void MixedPrefixResolvesLocalizedValuesWithoutGrantingEdits(int target, bool resolved)
    {
        byte[] header = BuildSyntheticZone((int)XAssetType.Localize)[..75];
        header[47] = 3;
        byte[] zone = [.. header, 0,0,0,(byte)XAssetType.LightDef, 255,255,255,255,
            255,255,255,255, 255,255,255,255, .. "val\0key\0"u8,
            0x40,0,0,(byte)(target + 1), 255,255,255,255, .. "two\0"u8, .. new byte[16]];
        BinaryPrimitives.WriteInt32BigEndian(zone, zone.Length - 0x24);
        var read = new Iw4ZoneReader(zone).Read();
        Assert.True(read.ReachedPayloadEnd, read.Error);
        Assert.Null(read.Allocations.ReplayedLargeBytes);
        Assert.Equal(resolved ? 44 : (int?)null, read.Allocations.LargeTablePrefixEnd);
        var catalog = FastFileLib.ZoneAssetCatalog.FromTable(zone, 59, 3, FastFileLib.GameVersion.MW2,
            false, false, false, read);
        var entry = catalog.Entries[1];
        Assert.False(entry.Editable);
        Assert.Equal(resolved, entry.Level == FastFileLib.AssetParseLevel.Full);
        if (!resolved)
        {
            var field = Assert.Single(entry.Body!.MissingFields);
            Assert.Equal(99, field.Offset);
            Assert.Equal(0x40000022, field.Raw);
            Assert.Contains("unresolved", entry.Detail);
        }
        var truncated = new Iw4ZoneReader(zone[..^1]).Read();
        Assert.False(truncated.ReachedPayloadEnd);
        Assert.Null(Assert.IsType<LocalizeEntry>(truncated.AssetList.Assets[1].XAssetPtr!.Result).ValuePtr!.Result);
    }

    [Theory]
    [InlineData(24, true)]
    [InlineData(25, false)]
    [InlineData(32, false)]
    public void MaterialStateBitsResolveOnlyFromEarlierTypedCells(int address, bool valid)
    {
        byte[] Root()
        {
            var root = new byte[168];
            root[63] = 1;
            root.AsSpan(160, 4).Fill(255);
            return root;
        }
        var bits = new byte[16];
        bits.AsSpan(0, 4).Fill(255);
        bits[11] = 7;
        var shared = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(shared, 0x40000001 + address);
        // Two eight-byte LARGE tables. The two state words live in TEMP.
        var read = ReadPair(XAssetType.Material, [.. Root(), .. bits], XAssetType.Material, [.. Root(), .. shared], 40);
        Assert.True(read.ReachedPayloadEnd, read.Error);
        Assert.Equal(40, read.Allocations.ReplayedLargeBytes);
        var second = Assert.IsType<Material>(read.AssetList.Assets[1].XAssetPtr!.Result);
        var target = Assert.Single(second.StateBitTable!.Result!).LoadBits!;
        Assert.Equal(valid ? 7 : (int?)null, target.Result?[0]);
        Assert.False(target.HasSourceSpan);
        Assert.Equal(valid ? 0 : 1, read.AssetList.Assets[1].MissingFields.Count);
    }

    [Fact]
    public void FontRejectsImpossibleGlyphCountBeforeAllocation()
    {
        var font = new byte[24];
        BinaryPrimitives.WriteInt32BigEndian(font.AsSpan(8), int.MaxValue);
        font.AsSpan(20, 4).Fill(255);
        Assert.Contains("font glyph count", ReadFirstBody(XAssetType.Font, font).Error);
    }

    [Theory]
    [InlineData(53, 60, true)]
    [InlineData(54, 60, false)]
    [InlineData(53, 55, false)]
    public void LeadingTableRequiresEveryStringStartAndFitsBeforeOtherAssets(int target, int capacity, bool match)
    {
        // Pool ends at 24, then a two-byte name, two bytes of memory-only
        // alignment, three eight-byte cells and one four-byte string.
        byte[] table = [255,255,255,255, 0,0,0,3, 0,0,0,1, 255,255,255,255, .. "t\0"u8,
            255,255,255,255, 0,0,0,0, 0x40,0,0,53, 0,0,0,0,
            0x40,0,0,(byte)target, 0,0,0,0, .. "key\0"u8];
        var zone = PairZone(XAssetType.StringTable, table, XAssetType.LightDef, new byte[16], capacity);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Null(walk.Allocations.ReplayedLargeBytes);
        Assert.Equal(match ? 56 : (int?)null, walk.Allocations.LargeTablePrefixEnd);
        var cells = Assert.IsType<StringTable>(walk.AssetList.Assets[0].XAssetPtr!.Result).Strings;
        Assert.Equal(match ? "key" : null, cells[1].StringPtr!.Result);
        Assert.Equal(match ? "key" : null, cells[2].StringPtr!.Result);
        Assert.False(cells[1].StringPtr!.HasSourceSpan);
    }

    [Theory]
    [InlineData(640, 48, 744, true, true)]
    [InlineData(641, 48, 748, false, false)]
    [InlineData(640, 49, 744, true, false)]
    [InlineData(640, 48, 743, false, false)]
    public void SoundRunsRequireMatchingNamesAndTypedEarlierCells(int second, int file, int capacity,
        bool valid, bool bound)
    {
        static void Address(byte[] data, int field, int address) =>
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(field), 0x40000001 + address);

        byte[] rows = new byte[200];
        Address(rows, 0, 24);
        Address(rows, 100, 24);
        foreach (int field in new[] { 8, 20, 80, 96 }) rows.AsSpan(field, 4).Fill(255);
        Address(rows, 108, 228);
        Address(rows, 120, file);
        Address(rows, 180, 108);
        Address(rows, 196, 232);
        byte[] header = [255,255,255,255, 255,255,255,255, 0,0,0,2];
        byte[] first = [.. header, .. "a\0"u8, .. rows, .. "key\0"u8, 2, .. new byte[15 + 136 + 408]];
        header[11] = 1;
        byte[] next = [.. header, .. "b\0"u8, .. new byte[100]];
        Address(next, 14, second);
        var zone = PairZone(XAssetType.Sound, first, XAssetType.Sound, next, capacity);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Equal(valid ? 2 : 0, walk.Allocations.CheckedSoundLists);
        var aliases = Assert.IsType<SoundList>(walk.AssetList.Assets[0].XAssetPtr!.Result).Aliases.Aliases;
        Assert.Equal(valid ? "key" : null, aliases[1].SecondaryAlias);
        Assert.Equal(bound, aliases[1].File != null);
        Assert.Equal(valid, aliases[1].Iw4Details!.Curve.Result != null);
        Assert.Equal(valid, aliases[1].Iw4Details!.Speakers.Result != null);
        Assert.Equal((uint)(0x40000001 + file), aliases[1].FilePointer);
        Assert.Null(walk.Allocations.ReplayedLargeBytes);
    }

    [Theory]
    [InlineData(136, 135, 98, true)]
    [InlineData(137, 135, 98, false)]
    [InlineData(136, 134, 98, false)]
    [InlineData(136, 135, 97, false)]
    public void TableSuffixRequiresAlignedEndExactStartsAndMatchingHashes(int size, byte address, byte hash, bool valid)
    {
        byte[] table = [255,255,255,255, 0,0,0,1, 0,0,0,4, 255,255,255,255, .. "t\0"u8,
            255,255,255,255, 0,0,0,97, 255,255,255,255, 0,0,0,98,
            0x40,0,0,133, 0,0,0,97, 0x40,0,0,address, 0,0,0,hash, .. "a\0b\0"u8];
        var zone = PairZone(XAssetType.LightDef, new byte[16], XAssetType.StringTable, table, size);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Null(walk.Allocations.ReplayedLargeBytes);
        Assert.Equal(valid ? 2 : 0, walk.Allocations.CheckedTableCells);
        var cells = Assert.IsType<StringTable>(walk.AssetList.Assets[1].XAssetPtr!.Result).Strings;
        Assert.Equal(valid ? "a" : null, cells[2].StringPtr!.Result);
        Assert.Equal(valid ? "b" : null, cells[3].StringPtr!.Result);
        Assert.False(cells[3].StringPtr!.HasSourceSpan);
    }

    [Theory]
    [InlineData(274, true)]
    [InlineData(273, false)]
    public void MixedReplayRequiresBothEndsIncludingAnimationAlignment(int capacity, bool complete)
    {
        byte[] table = [255,255,255,255, 0,0,0,1, 0,0,0,2, 255,255,255,255, .. "t\0"u8,
            255,255,255,255, 0,0,0,107, 0x40,0,0,61, 0,0,0,107, .. "k\0"u8];
        static byte[] Sound(byte name, byte address) =>
            [255,255,255,255, 255,255,255,255, 0,0,0,1, name,0, 0x40,0,0,address, .. new byte[96]];
        var anim = new byte[88];
        anim.AsSpan(0, 4).Fill(255);
        anim[5] = anim[7] = 1;
        anim.AsSpan(52, 8).Fill(255);
        byte[] zone = [.. BuildSyntheticZone((int)XAssetType.StringTable)[..67],
            0,0,0,(byte)XAssetType.Sound, 255,255,255,255,
            0,0,0,(byte)XAssetType.Sound, 255,255,255,255,
            0,0,0,(byte)XAssetType.XAnim, 255,255,255,255,
            .. table, .. Sound(97, 63), .. Sound(98, 165), .. anim, .. "y\0"u8, 1,2,3];
        BinaryPrimitives.WriteInt32BigEndian(zone, zone.Length - 0x24);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(0x18), capacity);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(0x2C), 4);
        var result = new Iw4ZoneReader(zone).Read();
        Assert.True(result.ReachedPayloadEnd, result.Error);
        Assert.Equal(2, result.Allocations.CheckedSoundLists);
        Assert.Equal(complete ? capacity : (int?)null, result.Allocations.ReplayedLargeBytes);
        Assert.Equal(complete ? null : (int?)268, result.Allocations.LargePrefixEnd);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(4, 0, false)]
    [InlineData(0, 4, false)]
    public void WorldNamesRequireBothStoredAddressesAndAnExactPrefix(int pathShift, int lightShift, bool match)
    {
        // Six pool rows end at 56. The table array starts at 60, the key
        // occupies 76..78, then the inline FX name occupies 78..80.
        const int map = 0x40000051;
        const int definition = map + 12 + 136;
        byte[] table = [255,255,255,255, 0,0,0,1, 0,0,0,2, 255,255,255,255, .. "t\0"u8,
            255,255,255,255, 0,0,0,107, 0x40,0,0,77, 0,0,0,107, .. "k\0"u8];
        var effect = new byte[32];
        effect.AsSpan(0, 4).Fill(255);
        var common = new byte[16];
        common.AsSpan(0, 4).Fill(255);
        common[11] = 2;
        common.AsSpan(12, 4).Fill(255);
        var lights = new byte[136];
        lights.AsSpan(64, 4).Fill(255);
        BinaryPrimitives.WriteInt32BigEndian(lights.AsSpan(132), definition + lightShift);
        var glass = new byte[0x74];
        BinaryPrimitives.WriteInt32BigEndian(glass, map + pathShift);
        var light = new byte[16];
        BinaryPrimitives.WriteInt32BigEndian(light, definition + lightShift);
        var world = new byte[0x288];
        BinaryPrimitives.WriteInt32BigEndian(world, map);
        world.AsSpan(4, 4).Fill(255);
        world[0x23] = 2;
        world.AsSpan(0x1CC, 8).Fill(255);
        byte[] zone = [.. BuildSyntheticZone((int)XAssetType.StringTable)[..67],
            0,0,0,(byte)XAssetType.Fx, 255,255,255,255,
            0,0,0,(byte)XAssetType.ComMap, 255,255,255,255,
            0,0,0,(byte)XAssetType.FxMap, 255,255,255,255,
            0,0,0,(byte)XAssetType.LightDef, 255,255,255,255,
            0,0,0,(byte)XAssetType.GfxMap, 255,255,255,255,
            .. table, .. effect, .. "x\0"u8, .. common, .. "map.d3dbsp\0"u8, .. lights, .. "spot\0"u8,
            .. glass, .. light, .. world, .. "map\0"u8, .. new byte[40]];
        BinaryPrimitives.WriteInt32BigEndian(zone, zone.Length - 0x24);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(0x18), 4096);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(0x2C), 6);
        var walk = new Iw4ZoneReader(zone).Read();
        Assert.True(walk.ReachedPayloadEnd, walk.Error);
        Assert.Null(walk.Allocations.ReplayedLargeBytes);
        var def = Assert.IsType<LightDefinition>(walk.AssetList.Assets[4].XAssetPtr!.Result);
        Assert.Equal(match ? "spot" : null, def.NamePtr.Result);
        Assert.False(def.NamePtr.HasSourceSpan);
        var parsed = Assert.IsType<CommonWorld>(walk.AssetList.Assets[2].XAssetPtr!.Result);
        Assert.Equal(match, !parsed.Lights[1].InferredDefinitionName && parsed.Lights[1].DefinitionName == "spot");
    }

    private static byte[] PairZone(XAssetType first, byte[] body, XAssetType second, byte[] next, int capacity)
    {
        byte[] zone = [.. BuildSyntheticZone((int)first)[..75], .. body, .. next];
        BinaryPrimitives.WriteInt32BigEndian(zone, zone.Length - 0x24);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(0x18), capacity);
        BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(67), (int)second);
        return zone;
    }

    private static Iw4ZoneReadResult ReadFirstBody(XAssetType type, byte[] body)
    {
        var template = BuildSyntheticZone((int)type);
        // Replace the raw file at 0x4B, retaining the final 16-byte localize body.
        byte[] zone = [.. template[..0x4B], .. body, .. template[^16..]];
        BinaryPrimitives.WriteInt32BigEndian(zone, zone.Length - 0x24);
        return new Iw4ZoneReader(zone).Read();
    }
    /// <summary>
    /// Builds: [52-byte BE header][scriptStrings: 1 inline ptr + "hi\0"]
    ///         [pool: firstAssetType(-1), Localize(-1)]
    ///         [rawfile body: namePtr(-1), compLen 0, len 5, bufPtr(-1), "raw\0", 5 bytes + trailing null]
    ///         [localize body: valuePtr(-1), namePtr(-1), "VAL\0", "KEY\0"]
    /// </summary>
    private static byte[] BuildSyntheticZone(int firstAssetType = (int)XAssetType.RawFile)
    {
        var b = new List<byte>();

        void I32(int v)
        {
            b.Add((byte)(v >> 24)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 8)); b.Add((byte)v);
        }
        void Cstr(string s)
        {
            b.AddRange(Encoding.ASCII.GetBytes(s));
            b.Add(0);
        }

        // XFile header (Size patched at the end), ExternalSize, 7 block sizes
        I32(0);          // 0x00 Size (placeholder)
        I32(0);          // 0x04 ExternalSize
        I32(0);          // 0x08 TEMP
        I32(0);          // 0x0C PHYSICAL
        I32(0);          // 0x10 RUNTIME
        I32(0);          // 0x14 VIRTUAL
        I32(100);        // 0x18 LARGE
        I32(0);          // 0x1C CALLBACK
        I32(0);          // 0x20 VERTEX

        // XAssetList header
        I32(1);          // 0x24 scriptStringCount
        I32(-1);         // 0x28 scriptStringsPtr (inline)
        I32(2);          // 0x2C assetCount
        I32(-1);         // 0x30 assetsPtr (inline)

        // inline: script string pointer array (1) + the string
        I32(-1);         // ptr[0] inline
        Cstr("hi");

        // asset pool: [type][ptr] x 2
        I32(firstAssetType); I32(-1);
        I32((int)XAssetType.Localize); I32(-1);

        // rawfile body (only reached when firstAssetType is RawFile)
        I32(-1);         // namePtr inline
        I32(0);          // compressedLen
        I32(5);          // len
        I32(-1);         // bufferPtr inline
        Cstr("raw");     // name
        b.AddRange(new byte[] { 1, 2, 3, 4, 5 }); // 5-byte buffer (content)
        b.Add(0);        // trailing null: uncompressed rawfile buffers are stored Len+1 (EBOOT)

        // localize body
        I32(-1);         // valuePtr inline
        I32(-1);         // namePtr inline
        Cstr("VAL");     // value
        Cstr("KEY");     // reference key

        var arr = b.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(arr, arr.Length - 0x24);
        return arr;
    }
}
