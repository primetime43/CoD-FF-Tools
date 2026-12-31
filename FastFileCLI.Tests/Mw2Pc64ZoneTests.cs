using System.Buffers.Binary;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class Mw2Pc64ZoneTests
{
    // Two script slots (null and inline), one three-byte string and two unaligned records.
    private const int Table = 0x48 + 16 + 3;

    private static byte[] CreateMw2Pc64Zone()
    {
        byte[] zone = new byte[Table + 32];
        BinaryPrimitives.WriteInt32LittleEndian(zone, zone.Length - 0x28);
        zone[0x28] = 2;
        zone[0x38] = 2;
        foreach (int offset in new[] { 0x30, 0x40, 0x50, Table + 8, Table + 24 })
            zone.AsSpan(offset, 8).Fill(0xFF);
        "ab"u8.CopyTo(zone.AsSpan(0x58));
        zone[Table] = 0x1B;
        zone[Table + 16] = 0x24;
        return zone;
    }

    private static byte[] WithBodies(uint first, uint second, Action<BinaryWriter> write)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(CreateMw2Pc64Zone());
        write(writer);
        byte[] zone = buffer.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(zone.AsSpan(Table), first);
        BinaryPrimitives.WriteUInt32LittleEndian(zone.AsSpan(Table + 16), second);
        BinaryPrimitives.WriteInt32LittleEndian(zone, zone.Length - 0x28);
        return zone;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadsInlineLocalizationAndRawFileWithoutEnablingEditing(bool compressed)
    {
        byte[] content = "test\0bytes"u8.ToArray();
        using var stream = new MemoryStream();
        using (var encoder = new System.IO.Compression.ZLibStream(stream, System.IO.Compression.CompressionLevel.Optimal, true))
            encoder.Write(content);
        byte[] zone = WithBodies(27, 36, writer =>
        {
            writer.Write(ulong.MaxValue);
            writer.Write(ulong.MaxValue);
            writer.Write("hello\0KEY\0"u8);
            writer.Write(ulong.MaxValue);
            writer.Write(compressed ? (int)stream.Length : 0);
            writer.Write(content.Length);
            writer.Write(ulong.MaxValue);
            writer.Write("scripts/test.gsc\0"u8);
            writer.Write(compressed ? stream.ToArray() : content);
            if (!compressed) writer.Write((byte)0);
        });
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        Assert.Equal(2, catalog.Total.Full);
        Assert.Equal(0, catalog.Total.Editable);
        var loc = catalog.Entries[0].Body!;
        Assert.Equal("KEY", loc.Name);
        Assert.Equal(Table + 32 + 16, loc.LocalizedText!.TextOffset);
        Assert.Equal(5, loc.LocalizedText.TextLength);
        var raw = Assert.Single(RawFileScanner.ReadVerified(zone, catalog, GameVersion.MW2, true));
        Assert.Equal(loc.EndOffset, raw.HeaderOffset);
        Assert.Equal(24, raw.HeaderSize);
        Assert.Equal("scripts/test.gsc", raw.Name);
        Assert.Equal(content, raw.Data);
        Assert.Equal(zone.Length, raw.EndOffset);

        // A byte outside the declared payload cannot complete a body.
        BinaryPrimitives.WriteInt32LittleEndian(zone, zone.Length - 0x28 - 1);
        Assert.Equal(1, ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false).Total.Verified);
    }

    [Fact]
    public void WalksTechniquePassAndPreservesSharedTextAsUnresolved()
    {
        byte[] zone = WithBodies(9, 27, writer =>
        {
            writer.Write(ulong.MaxValue);
            writer.Write(new byte[16]);
            writer.Write(ulong.MaxValue);
            writer.Write(new byte[47 * 8]);
            writer.Write("set\0"u8);
            writer.Write(ulong.MaxValue);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write(0);
            writer.Write(new byte[40]);
            writer.Write("pass\0"u8);
            writer.Write(0x30000011UL);
            writer.Write(ulong.MaxValue);
            writer.Write("KEY\0"u8);
        });
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        Assert.Equal(2, catalog.Total.Verified);
        Assert.Equal(2, catalog.Total.Partial);
        Assert.Equal("set", catalog.Entries[0].DisplayName);
        Assert.Equal("KEY", catalog.Entries[1].DisplayName);
        Assert.Null(catalog.Entries[1].Body!.LocalizedText);
        Assert.Contains("0x30000011", catalog.Entries[1].Detail);

        // Invalid pass count must not trigger a search for the next readable key.
        zone[Table + 32 + 408 + 4 + 11] = 0xFF;
        Assert.Equal(0, ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false).Total.Verified);
    }

    [Fact]
    public void DoesNotVerifyLastBodyWithUnexplainedTrailingData()
    {
        byte[] zone = WithBodies(27, 27, writer =>
        {
            for (int i = 0; i < 2; i++)
            {
                writer.Write(ulong.MaxValue);
                writer.Write(ulong.MaxValue);
                writer.Write("value\0key\0"u8);
            }
            writer.Write((byte)1);
        });
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        Assert.True(catalog.Entries[0].Verified);
        Assert.Null(catalog.Entries[1].Body);
    }

    [Theory]
    [InlineData(0x30000035, true)]
    [InlineData(0x30000036, false)] // interior of a known value
    [InlineData(0x40000035, false)] // same offset in another block
    [InlineData(0x30000070, false)] // outside the declared block
    public void ResolvesOnlyPriorBlockThreeStringStarts(uint pointer, bool resolved)
    {
        byte[] zone = WithBodies(27, 27, writer =>
        {
            writer.Write(ulong.MaxValue);
            writer.Write(ulong.MaxValue);
            writer.Write("shared\0ONE\0"u8);
            writer.Write((ulong)pointer);
            writer.Write(ulong.MaxValue);
            writer.Write("TWO\0"u8);
        });
        // Two script slots + three string bytes round up to 20, then two 16-byte pool slots.
        zone[0x14] = 67;
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        var body = catalog.Entries[1].Body!;
        Assert.Equal(2, catalog.Total.Verified);
        Assert.Equal("TWO", body.Name);
        Assert.Equal(resolved, body.Full);
        Assert.False(body.Editable);
        if (!resolved)
        {
            Assert.Null(body.LocalizedText);
            return;
        }
        Assert.Equal(catalog.Entries[0].Body!.LocalizedText!.TextOffset, body.LocalizedText!.TextOffset);
        Assert.Equal(6, body.LocalizedText.TextLength);
        Assert.Equal(body.StartOffset + 16, body.LocalizedText.KeyOffset);
        Assert.Equal(pointer, body.LocalizedText.TextPointer);
        Assert.True(body.LocalizedText.IsShared);
    }

    [Fact]
    public void ResolvesSecondarySoundNameAfterAnUntrackedAsset()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(CreateMw2Pc64Zone());
        writer.Write(new byte[16]); // third pool slot
        writer.Write(ulong.MaxValue);
        writer.Write(new byte[400]);
        writer.Write(",set\0"u8);
        writer.Write(ulong.MaxValue);
        writer.Write(ulong.MaxValue);
        writer.Write(1L);
        writer.Write("first\0"u8);
        writer.Write(0x30000101UL);
        writer.Write(0UL);
        writer.Write(ulong.MaxValue);
        writer.Write(new byte[112]);
        writer.Write("second\0"u8);
        writer.Write(0x30000191UL); // 0x100 + aligned name (8) + alias (136) + 1
        writer.Write(0UL);
        writer.Write(0UL);
        byte[] zone = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(zone, zone.Length - 0x28);
        BinaryPrimitives.WriteInt32LittleEndian(zone.AsSpan(0x14), 0x197);
        zone[0x38] = 3;
        zone[Table] = 9;
        zone[Table + 16] = zone[Table + 32] = 11;
        zone.AsSpan(Table + 40, 8).Fill(0xFF);
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        Assert.Equal(3, catalog.Total.Verified);
        Assert.Equal("second", catalog.Entries[2].DisplayName);
        Assert.Equal(AssetParseLevel.Partial, catalog.Entries[2].Level);
    }

    [Theory]
    [InlineData(2, 4, true)]
    [InlineData(4, 4, false)]
    [InlineData(2, 3, false)]
    public void ReadsSharedSoundFilesAndExportsOnlyWholePcmFrames(int frameBytes, int length, bool playable)
    {
        byte[] zone = WithBodies(11, 27, writer =>
        {
            writer.Write(ulong.MaxValue);
            writer.Write(ulong.MaxValue);
            writer.Write(2L);
            writer.Write("abc\0"u8);
            foreach (ulong pointer in new[] { ulong.MaxValue, 0x30000215UL })
            {
                writer.Write(0x30000101UL); // name at block offset 0x100
                writer.Write(new byte[32]);
                writer.Write(pointer); // file follows two 136-byte aliases
                writer.Write(7);
                writer.Write(0.25f);
                writer.Write(0.75f);
                writer.Write(new byte[76]);
            }
            writer.Write(0x101UL);
            writer.Write(ulong.MaxValue);
            writer.Write(0UL);
            writer.Write(ulong.MaxValue);
            writer.Write((ushort)1);
            writer.Write((ushort)1);
            writer.Write(22050);
            writer.Write(44100);
            writer.Write((ushort)frameBytes);
            writer.Write((ushort)16);
            writer.Write(0UL);
            writer.Write(length);
            writer.Write(new byte[20]);
            writer.Write(ulong.MaxValue - 1);
            writer.Write("clip.wav\0"u8);
            writer.Write("abcd"u8[..length]);
            writer.Write(ulong.MaxValue);
            writer.Write(ulong.MaxValue);
            writer.Write("tail\0KEY\0"u8);
        });
        BinaryPrimitives.WriteInt32LittleEndian(zone.AsSpan(0x14), 1024);
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        Assert.Equal("KEY", catalog.Entries[1].DisplayName);
        var body = catalog.Entries[0].Body!;
        Assert.Equal(playable, body.Full);
        var rows = body.Iw4Preview!.Value.Sound!.Aliases;
        Assert.Equal(2, rows.Count);
        Assert.Same(rows[0].File, rows[1].File);
        Assert.Equal(0.25f, rows[0].VolumeMin);
        Assert.Equal(0.75f, rows[0].VolumeMax);
        Assert.Equal(7u, rows[0].Sequence);
        var file = rows[1].File!;
        Assert.Equal("clip.wav", file.Name);
        if (!playable)
        {
            Assert.Null(file.EmbeddedOffset);
            Assert.Throws<InvalidDataException>(() => WaWSoundAudio.Export(zone, file, Platform.PC));
            return;
        }
        byte[] wave = WaWSoundAudio.Export(zone, file, Platform.PC);
        Assert.Equal(48, wave.Length);
        Assert.True(wave.AsSpan().StartsWith("RIFF"u8));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)));
        Assert.True(wave.AsSpan(44).SequenceEqual("abcd"u8));
    }

    [Fact]
    public void MapsPcLightsAndNavigationIntoReadOnlyPreviews()
    {
        byte[] zone = WithBodies(16, 17, writer =>
        {
            writer.Write(ulong.MaxValue);
            writer.Write(1);
            writer.Write(1);
            writer.Write(ulong.MaxValue);
            writer.Write("world\0"u8);
            writer.Write(new byte[40]);
            writer.Write(123.5f);
            writer.Write(new byte[20]);
            writer.Write(ulong.MaxValue);
            writer.Write("light\0"u8);
            writer.Write(ulong.MaxValue);
            writer.Write(1L);
            writer.Write(ulong.MaxValue);
            writer.Write(new byte[88]);
            writer.Write("world\0"u8);
            writer.Write(new byte[20]);
            writer.Write(5.5f);
            writer.Write(new byte[32]);
            writer.Write(1L);
            writer.Write(ulong.MaxValue);
            writer.Write(new byte[96]);
            writer.Write(12.5f);
            writer.Write(0UL);
        });
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        var light = Assert.Single(catalog.Entries[0].Body!.Iw4Preview!.Value.PrimaryLights!);
        Assert.Equal("light", light.DefinitionName);
        Assert.Equal(123.5f, light.Radius);
        var graph = catalog.Entries[1].Body!.Iw4Preview!.Value.Navigation!;
        Assert.False(graph.CanEditLinks);
        var node = Assert.Single(graph.Nodes);
        Assert.Equal(5.5f, node.Origin.X);
        Assert.Equal(12.5f, Assert.Single(node.Links).Distance);
    }

    [Fact]
    public void ReadsStandaloneMaterialTablesAndKeepsSharedTechsetReference()
    {
        byte[] zone = WithBodies(9, 5, writer =>
        {
            writer.Write(ulong.MaxValue);
            writer.Write(new byte[400]);
            writer.Write(",test_set\0"u8);
            writer.Write(ulong.MaxValue);
            writer.Write(new byte[72]);
            writer.Write(new byte[] { 1, 1, 1, 0, 0, 0, 0, 0 });
            writer.Write(0x3000001DUL); // first pool entry's asset pointer
            writer.Write(ulong.MaxValue);
            writer.Write(ulong.MaxValue);
            writer.Write(ulong.MaxValue);
            writer.Write("test_material\0"u8);
            writer.Write(0xA0AB1041u);
            writer.Write(new byte[] { 99, 112, 11, 2 });
            writer.Write(0UL);
            writer.Write(123u);
            writer.Write("tint"u8);
            writer.Write(new byte[8]);
            writer.Write(0.5f);
            writer.Write(new byte[12]);
            writer.Write(77u);
            writer.Write(55u);
        });
        zone[0x14] = 128;
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        var material = Assert.Single(catalog.Entries[1].Body!.Iw4Preview!.Value.MaterialDetails!);
        Assert.Equal(",test_set", material.TechniqueSetName);
        Assert.Equal("Color map", Assert.Single(material.Textures.Entries).Role);
        var tint = Assert.Single(material.Constants.Entries);
        Assert.Equal("tint", tint.Name);
        Assert.Equal(0.5f, tint.Value.X);
        Assert.Equal(77u, Assert.Single(material.States.Entries).Words!.Value.Word0);
        Assert.Equal(zone.Length, material.EndOffset);
        Assert.Equal(0, catalog.Total.Editable);
    }

    private static byte[] EditableScriptZone()
    {
        byte[] zone = WithBodies(36, 27, writer =>
        {
            writer.Write(27UL);
            writer.Write(ulong.MaxValue); // third pool slot
            writer.Write(ulong.MaxValue);
            writer.Write(8);
            writer.Write(0);
            writer.Write(ulong.MaxValue);
            writer.Write("a.gsc\0"u8);
            writer.Write(new byte[] { 0x78, 0x9C, 3, 0, 0, 0, 0, 1 });
            writer.Write(ulong.MaxValue);
            writer.Write(ulong.MaxValue);
            writer.Write("value\0ONE\0"u8);
            writer.Write(0x30000053UL); // 20 script bytes + 48 pool bytes + 6 name + 8 compressed + bias
            writer.Write(ulong.MaxValue);
            writer.Write("TWO\0"u8);
        });
        zone[0x38] = 3;
        zone[0x14] = 96;
        return zone;
    }

    [Fact]
    public void GrowingPcScriptRelocatesSharedStringsAndReopensWithTheSameText()
    {
        byte[] zone = EditableScriptZone();
        byte[] original = zone.ToArray();
        int offset = Table + 48;
        var replacement = "main() { println(123); }"u8.ToArray();
        byte[] updated = Mw2Pc64RawFileEditor.Replace(zone, new Dictionary<int, byte[]> { [offset] = replacement });
        Assert.Equal(original, zone);
        int growth = updated.Length - zone.Length;
        Assert.True(growth > 0);
        Assert.Equal(0, growth % 8);
        Assert.Equal(96 + growth, BinaryPrimitives.ReadInt32LittleEndian(updated.AsSpan(0x14)));
        Assert.Equal(updated.Length - 40, BinaryPrimitives.ReadInt32LittleEndian(updated));
        var catalog = ZoneAssetCatalog.FromZone(updated, GameVersion.MW2, false, true, false);
        Assert.Equal(3, catalog.Total.Full);
        Assert.Equal(1, catalog.Total.Editable);
        Assert.True(catalog.Entries[0].Editable);
        Assert.Equal(replacement, Assert.Single(RawFileScanner.ReadVerified(updated, catalog, GameVersion.MW2, true)).Data);
        var text = catalog.Entries[2].Body!.LocalizedText!;
        Assert.Equal((uint)(0x30000053 + growth), text.TextPointer);
        Assert.Equal(catalog.Entries[1].Body!.LocalizedText!.TextOffset, text.TextOffset);
        Assert.True(updated.AsSpan(text.TextOffset, text.TextLength).SequenceEqual("value"u8));
        var cleared = Mw2Pc64RawFileEditor.Replace(updated, new Dictionary<int, byte[]> { [offset] = [] });
        Assert.Equal(updated.Length, cleared.Length);
        var empty = ZoneAssetCatalog.FromZone(cleared, GameVersion.MW2, false, true, false);
        Assert.Empty(Assert.Single(RawFileScanner.ReadVerified(cleared, empty, GameVersion.MW2, true)).Data);
    }

    [Fact]
    public void RejectsIncompleteWalkWrongOffsetsAndPointersIntoEditedData()
    {
        byte[] zone = EditableScriptZone();
        int offset = Table + 48;
        var replacements = new Dictionary<int, byte[]> { [offset] = "test"u8.ToArray() };
        Assert.Throws<InvalidDataException>(() => Mw2Pc64RawFileEditor.Replace(zone,
            new Dictionary<int, byte[]> { [offset + 1] = "test"u8.ToArray() }));
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        int shared = catalog.Entries[2].Body!.StartOffset;
        BinaryPrimitives.WriteUInt64LittleEndian(zone.AsSpan(shared), 0x3000004B);
        Assert.Throws<InvalidDataException>(() => Mw2Pc64RawFileEditor.Replace(zone, replacements));
        zone[Table + 32] = 99;
        Assert.Equal(0, ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false).Total.Editable);
        Assert.Throws<InvalidDataException>(() => Mw2Pc64RawFileEditor.Replace(zone, replacements));
    }

    [Fact]
    public void ResizesLastUncompressedScriptWithoutConsumingZonePadding()
    {
        byte[] original = WithBodies(27, 36, writer =>
        {
            writer.Write(ulong.MaxValue);
            writer.Write(ulong.MaxValue);
            writer.Write("hello\0key\0"u8);
            writer.Write(ulong.MaxValue);
            writer.Write(0);
            writer.Write(3);
            writer.Write(ulong.MaxValue);
            writer.Write("a.cfg\0abc\0"u8);
        });
        original[0x14] = 72;
        byte[] zone = [.. original, 0x42, 0x99];
        int offset = Table + 32 + 16 + 10;
        var updated = Mw2Pc64RawFileEditor.Replace(zone, new Dictionary<int, byte[]> { [offset] = "long string"u8.ToArray() });
        Assert.True(updated.AsSpan()[^3..].SequenceEqual(new byte[] { 0, 0x42, 0x99 }));
        var restored = Mw2Pc64RawFileEditor.Replace(updated, new Dictionary<int, byte[]> { [offset] = "abc"u8.ToArray() });
        Assert.Equal(zone, restored);
    }

    [Fact]
    public void RoundTripsLegacyScriptEncodingAndRejectsUnrepresentableText()
    {
        byte[] bytes = [0x92, 0xA0, 0xA9];
        var encoding = Mw2Pc64RawFileEditor.TextEncoding(bytes);
        Assert.Equal(1252, encoding.CodePage);
        Assert.Equal(bytes, encoding.GetBytes(encoding.GetString(bytes)));
        Assert.Throws<System.Text.EncoderFallbackException>(() => encoding.GetBytes("雪"));
        Assert.Equal(65001, Mw2Pc64RawFileEditor.TextEncoding("雪"u8.ToArray()).CodePage);
    }

    [Fact]
    public void Detects64BitLayoutOnlyForMw2Pc()
    {
        byte[] zone = CreateMw2Pc64Zone();
        Assert.True(ZoneAssetLayout.Detect(zone, GameVersion.MW2, false, true, false).IsMw2Pc64);
        Assert.False(ZoneAssetLayout.Detect(zone, GameVersion.MW2, false, false, false).IsMw2Pc64);
        Assert.False(ZoneAssetLayout.Detect(zone, GameVersion.WaW, false, true, false).IsMw2Pc64);
        Assert.False(ZoneAssetLayout.Detect(zone, GameVersion.CoD4, false, true, false).IsMw2Pc64);
    }

    [Fact]
    public void Reads64BitSlotsAndReportsOnlyVerifiedTableInformation()
    {
        byte[] zone = CreateMw2Pc64Zone();
        Assert.Equal(GameVersion.MW2, FastFileInfo.DetectGameFromZoneData(zone));
        Assert.True(ZoneAssetPool.TryReadScriptStrings(zone, GameVersion.MW2, false, true, false,
            out int strings, out int table, out var slots));
        Assert.Equal(0x58, strings);
        Assert.Equal(Table, table);
        Assert.Equal(2, slots.Length);
        Assert.Equal(new WaWScriptString(strings, 2), slots[1]);

        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false);
        Assert.Equal(2, catalog.Total.Total);
        Assert.Equal(0, catalog.Total.Verified);
        Assert.Equal(0, catalog.Total.Editable);
        Assert.Equal("localize", catalog.Entries[0].TypeName);
        Assert.Equal("rawfile", catalog.Entries[1].TypeName);
        Assert.Equal(Table + 16, catalog.Entries[1].PoolOffset);
        var header = ZoneHeaderInspector.Build(zone, GameVersion.MW2, false, true, false, false, zone.Length);
        Assert.Equal(72, header.HeaderBytes.Length);
        Assert.Equal("0xFFFFFFFFFFFFFFFF", header.Fields.Single(f => f.Name == "AssetsPtr").Hex);
        Assert.Equal(zone.Length, header.Sections.Single(s => s.Name == "Asset table").End);
    }

    [Theory]
    [InlineData(0x34)]
    [InlineData(0x44)]
    [InlineData(0x57)]
    [InlineData(Table + 4)]
    [InlineData(Table + 15)]
    [InlineData(Table + 31)]
    [InlineData(0x5A)]
    [InlineData(0x3B)]
    public void RejectsDamagedCountsPointersAndStrings(int offset)
    {
        var zone = CreateMw2Pc64Zone();
        zone[offset] ^= 0x80;
        Assert.False(ZoneAssetPool.TryLocate(zone, GameVersion.MW2, false, true, false, out _, out _));
        Assert.Empty(ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, true, false).Entries);
    }

    [Fact]
    public void Reads64BitListWithoutScriptsAndKeepsClassic32BitLayoutSeparate()
    {
        byte[] zone64 = CreateMw2Pc64Zone();
        zone64.AsSpan(0x28, 16).Clear();
        zone64.AsSpan(Table, 32).CopyTo(zone64.AsSpan(0x48));
        Assert.True(ZoneAssetPool.TryLocate(zone64, GameVersion.MW2, false, true, false, out _, out int start));
        Assert.Equal(0x48, start);

        byte[] classic = new byte[80];
        classic[0x30] = 3;
        classic.AsSpan(0x34, 4).Fill(0xFF);
        for (int i = 56; i < classic.Length; i += 8)
        {
            classic[i] = 9;
            classic.AsSpan(i + 4, 4).Fill(0xFF);
        }
        Assert.False(ZoneAssetLayout.Detect(classic, GameVersion.MW2, false, true, false).IsMw2Pc64);
        var catalog = ZoneAssetCatalog.FromZone(classic, GameVersion.MW2, false, true, false);
        Assert.Equal(3, catalog.Total.Total);
        Assert.Equal(72, catalog.Entries[2].PoolOffset);
        Assert.Equal(8, catalog.Entries[2].RecordSize);
    }
}
