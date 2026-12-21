using System.Buffers.Binary;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWStringTableTests
{
    [Fact]
    public void Reader_KeepsNullAndSharedCellsInPlace()
    {
        byte[] body = BuildBody();

        Assert.True(WaWStringTableReader.TryRead(body, 0, out var table));
        Assert.Equal("mp/example.csv", table.Name);
        Assert.Equal(2, table.RowCount);
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(0x1F, table.CellArrayOffset);
        Assert.Equal(0x37, table.StringDataOffset);
        Assert.Equal(body.Length, table.EndOffset);
        Assert.Collection(table.Cells,
            cell => Assert.Equal("left,\"side\"", cell.Value),
            cell => Assert.Equal(new WaWStringTableCell(0, null, null), cell),
            cell => Assert.Equal("right", cell.Value),
            cell => Assert.Equal("[unresolved 0x80012346]", cell.DisplayText),
            cell => Assert.Equal("", cell.Value),
            cell => Assert.Equal("last\nline", cell.Value));
        Assert.NotNull(table.Cells[4].StringOffset);
    }

    [Fact]
    public void Csv_WritesOnlyTableRowsAndEscapesFields()
    {
        Assert.True(WaWStringTableReader.TryRead(BuildBody(), 0, out var table));
        using var writer = new StringWriter { NewLine = "\r\n" };

        table.WriteCsv(writer);

        Assert.Equal("\"left,\"\"side\"\"\",,right\r\n[unresolved 0x80012346],,\"last\nline\"\r\n", writer.ToString());
    }

    [Fact]
    public void Reader_RejectsTruncationAndExternalArrays()
    {
        byte[] body = BuildBody();
        Assert.False(WaWStringTableReader.TryRead(body.AsSpan(0, 0x36), 0, out _));
        Assert.False(WaWStringTableReader.TryRead(body.AsSpan(0, body.Length - 1), 0, out _));

        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(0x0C), 0x80012346);
        Assert.False(WaWStringTableReader.TryRead(body, 0, out _));
    }

    [Fact]
    public void Finder_SkipsBadDimensionsAndFindsAnUnalignedTable()
    {
        byte[] valid = BuildBody();
        byte[] invalid = BuildBody();
        BinaryPrimitives.WriteUInt32BigEndian(invalid.AsSpan(0x08), uint.MaxValue);
        byte[] zone = [.. invalid, 0xAB, 0xCD, .. valid];

        var table = WaWStringTableReader.FindNext(zone, 0);

        Assert.NotNull(table);
        Assert.Equal(invalid.Length + 2, table.HeaderOffset);
        Assert.Equal(zone.Length, table.EndOffset);
        Assert.Null(WaWStringTableReader.FindNext(zone, table.EndOffset));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedReferences_UseAlignedBlockOffsetsAcrossAssetTypes(bool isXbox360)
    {
        byte[] prefix = new byte[0x64];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x24, 1);
        WriteWord(prefix, 0x28, uint.MaxValue);
        WriteWord(prefix, 0x2C, 5);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, uint.MaxValue);
        "tag\0"u8.CopyTo(prefix.AsSpan(0x38));
        uint stringTableId = isXbox360 ? 0x22u : 0x23u;
        uint[] types = [isXbox360 ? 0x18u : 0x19u, isXbox360 ? 0x21u : 0x22u, stringTableId, 2, stringTableId];
        for (int i = 0; i < types.Length; i++)
        {
            WriteWord(prefix, 0x3C + i * 8, types[i]);
            WriteWord(prefix, 0x40 + i * 8, uint.MaxValue);
        }

        byte[] localize = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. "value\0key\0"u8];
        byte[] rawfile = [0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 2, 0xFF, 0xFF, 0xFF, 0xFF, .. "test.cfg\0xx\0"u8];
        byte[] firstBody = BuildAliasTable([uint.MaxValue, 0x80000005, 0x80000031, 0x80000037, 0x8000003B,
            0x80000089, 0x8000008A, 0x60000031], "inline\0"u8);
        byte[] secondBody = BuildAliasTable([0x80000031, 0x800000A1], []);
        byte[] zone = [.. prefix, .. localize, .. rawfile, .. firstBody, 0xAB, .. secondBody];
        int tableStart = prefix.Length + localize.Length + rawfile.Length;
        Assert.True(WaWStringTableReader.TryRead(zone, tableStart, out var first));
        Assert.True(WaWStringTableReader.TryRead(zone, first.EndOffset + 1, out var second));

        var resolved = WaWStringReferences.Resolve(zone, isXbox360, [first, second]);

        Assert.Equal(new string?[] { "inline", "tag", "value", "key", "test.cfg", "inline", null, null },
            resolved[0].Cells.Select(cell => cell.Value));
        Assert.Equal(first.Cells[0].StringOffset, resolved[0].Cells[5].StringOffset);
        Assert.True(resolved[0].Cells[6].IsUnresolved); // The reference points one byte into a known string.
        Assert.True(resolved[0].Cells[7].IsUnresolved); // The same offset in a different block.
        Assert.Equal("value", resolved[1].Cells[0].Value);
        Assert.True(resolved[1].Cells[1].IsUnresolved); // No inferred cursor after an unhandled asset.

        using var csv = new StringWriter { NewLine = "\n" };
        resolved[0].WriteCsv(csv);
        Assert.Equal("inline,tag,value,key,test.cfg,inline,[unresolved 0x8000008A],[unresolved 0x60000031]\n", csv.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedReferences_ResolveLocalizeValuesWithoutStringTables(bool isXbox360)
    {
        var prefix = new byte[0x44];
        WriteWord(prefix, 0x18, 0x100);
        WriteWord(prefix, 0x2C, 2);
        WriteWord(prefix, 0x30, uint.MaxValue);
        uint localizeId = isXbox360 ? 0x18u : 0x19u;
        WriteWord(prefix, 0x34, localizeId);
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, localizeId);
        WriteWord(prefix, 0x40, uint.MaxValue);
        byte[] owner = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. "shared text\0FIRST_KEY\0"u8];
        byte[] reference = [0x80, 0, 0, 0x11, 0xFF, 0xFF, 0xFF, 0xFF, .. "SECOND_KEY\0"u8];
        byte[] zone = [.. prefix, .. owner, .. reference];

        var map = WaWStringReferences.Create(zone, isXbox360, [], prefix.Length + owner.Length);

        Assert.True(map.TryResolve(0x80000011, out int offset, out var bytes));
        Assert.Equal(0x4C, offset);
        Assert.True(bytes.Span.SequenceEqual("shared text"u8));
        Assert.False(map.TryResolve(0x80000012, out _, out _));
        Assert.False(map.TryResolve(0, out _, out _));
        Assert.False(map.TryResolve(uint.MaxValue, out _, out _));
    }

    private static byte[] BuildAliasTable(uint[] pointers, ReadOnlySpan<byte> text)
    {
        var body = new byte[0x1F + pointers.Length * 4 + text.Length];
        WriteWord(body, 0, uint.MaxValue);
        WriteWord(body, 4, (uint)pointers.Length);
        WriteWord(body, 8, 1);
        WriteWord(body, 12, uint.MaxValue);
        "mp/example.csv\0"u8.CopyTo(body.AsSpan(0x10));
        for (int i = 0; i < pointers.Length; i++)
            WriteWord(body, 0x1F + i * 4, pointers[i]);
        text.CopyTo(body.AsSpan(0x1F + pointers.Length * 4));
        return body;
    }

    private static void WriteWord(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);

    private static byte[] BuildBody()
    {
        return [
            0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 3, 0, 0, 0, 2, 0xFF, 0xFF, 0xFF, 0xFF,
            .. "mp/example.csv\0"u8,
            0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF,
            0x80, 0x01, 0x23, 0x46, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
            .. "left,\"side\"\0right\0\0last\nline\0"u8];
    }
}
