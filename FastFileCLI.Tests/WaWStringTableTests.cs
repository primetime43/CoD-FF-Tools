using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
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

        var map = WaWStringReferences.Create(zone, isXbox360, [], prefix.Length + owner.Length, collectAssetRanges: true);

        var catalog = ZoneAssetCatalog.FromTable(zone, 0x34, 2, GameVersion.WaW, isXbox360, false, false);
        Assert.Equal(2, catalog.Total.Full);
        Assert.Equal(0, catalog.Total.Editable); // Both the shared pointer and its source are read-only.

        Assert.True(map.TryResolve(0x80000011, out int offset, out var bytes));
        Assert.Equal(0x4C, offset);
        Assert.True(bytes.Span.SequenceEqual("shared text"u8));
        Assert.False(map.TryResolve(0x80000012, out _, out _));
        Assert.False(map.TryResolve(0, out _, out _));
        Assert.False(map.TryResolve(uint.MaxValue, out _, out _));
        if (!isXbox360)
            Assert.All(map.AssetRanges, asset => Assert.Equal("shared text", map.ReadPs3LocalizedText(asset)));
    }

    [Fact]
    public void SharedReferences_FollowPs3TechSetWithInlineTechnique()
    {
        var prefix = new byte[0x4C];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 3);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x09); // TechSet
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, 0x19); // Localize
        WriteWord(prefix, 0x40, uint.MaxValue);
        WriteWord(prefix, 0x44, 0x23); // StringTable
        WriteWord(prefix, 0x48, uint.MaxValue);

        var header = new byte[0xD4];
        WriteWord(header, 0, uint.MaxValue);
        WriteWord(header, 8, 0x80000001); // Packed technique pointer consumes no payload.
        WriteWord(header, 0xD0, uint.MaxValue); // Inline technique in slot 50.
        var technique = new byte[8 + 0x18];
        WriteWord(technique, 0, uint.MaxValue);
        technique[5] = 0x12;
        technique[7] = 1;
        WriteWord(technique, 8, uint.MaxValue); // Inline vertex declaration follows the pass array.

        byte[] body = [.. header, .. ",test\0"u8, .. technique, .. new byte[0x22], .. "draw\0"u8];
        byte[] localize = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. "later\0KEY\0"u8];
        byte[] table = BuildAliasTable([0x80000019, 0x80000063, 0x80000068], []);
        byte[] zone = [.. prefix, .. body, .. localize, .. table];
        int tableStart = prefix.Length + body.Length + localize.Length;
        Assert.True(WaWStringTableReader.TryRead(zone, tableStart, out var original));
        Assert.True(WaWTechSetReader.TryReadPs3(zone, prefix.Length, 0x18, out var parsed));
        Assert.Equal(prefix.Length + body.Length, parsed.EndOffset);
        Assert.Equal((ushort)0x12, parsed.Techniques[50].Flags);
        Assert.Equal((ushort)1, parsed.Techniques[50].PassCount);

        var resolved = WaWStringReferences.Resolve(zone, false, [original]);
        Assert.Equal(new[] { ",test", "draw", "later" }, resolved[0].Cells.Select(cell => cell.Value));
        var collected = WaWStringReferences.Create(zone, false, [], collectTechSets: true);
        Assert.Equal(parsed.EndOffset, Assert.Single(collected.TechSets).Value.EndOffset);

        // A truncated inline shader must not register the TechSet name, which was
        // already read before the shader.
        WriteWord(zone, prefix.Length + header.Length + 6 + 8 + 4, uint.MaxValue);
        byte[] truncated = zone[..(prefix.Length + header.Length + 6 + technique.Length + 0x22 + 5)];
        Assert.False(WaWTechSetReader.TryReadPs3(truncated, prefix.Length, 0x18, out _));
        Assert.All(WaWStringReferences.Resolve(truncated, false, [original])[0].Cells,
            cell => Assert.True(cell.IsUnresolved));
    }

    [Fact]
    public void TechSets_ConsumeShadersAndLiteralArgumentsInNativeOrder()
    {
        var header = new byte[0xD4];
        WriteWord(header, 0, uint.MaxValue);
        WriteWord(header, 8, uint.MaxValue);
        var technique = new byte[8 + 0x18];
        WriteWord(technique, 0, uint.MaxValue);
        technique[7] = 1;
        WriteWord(technique, 8 + 4, uint.MaxValue - 1); // Inserted vertex shader.
        WriteWord(technique, 8 + 8, uint.MaxValue);
        technique[8 + 0x0C] = 1;
        technique[8 + 0x0D] = 1;
        WriteWord(technique, 8 + 0x14, uint.MaxValue);
        var vertex = new byte[0x0C];
        WriteWord(vertex, 0, uint.MaxValue);
        WriteWord(vertex, 4, uint.MaxValue - 1); // Inserted program.
        WriteWord(vertex, 8, 3);
        var pixel = new byte[0x14];
        WriteWord(pixel, 0, uint.MaxValue);
        WriteWord(pixel, 4, uint.MaxValue);
        WriteWord(pixel, 8, 5);
        var arguments = new byte[16];
        arguments[1] = 1;
        WriteWord(arguments, 4, uint.MaxValue);
        arguments[9] = 3;
        byte[] data = [.. header, .. "set\0"u8, .. technique, .. vertex, .. "vs\0"u8, 1, 2, 3,
            .. pixel, .. "pixel\0"u8, 1, 2, 3, 4, 5, .. arguments, .. new byte[16], .. "draw\0"u8];

        Assert.True(WaWTechSetReader.TryReadPs3(data, 0, 1, out var set));
        Assert.Equal(data.Length, set.EndOffset);
        Assert.Equal(new[] { 44, 52 }, set.ShaderNames.Select(name => name.BlockOffset));
        Assert.Equal(0x5C, set.Techniques[0].Name!.Value.BlockOffset);
        Assert.Equal(0x61, set.EndBlockOffset);
        var pass = Assert.Single(set.Techniques[0].Passes);
        var vertexProgram = Assert.IsType<WaWShaderProgram>(pass.VertexProgram);
        var pixelProgram = Assert.IsType<WaWShaderProgram>(pass.PixelProgram);
        int vertexStart = header.Length + "set\0"u8.Length + technique.Length;
        Assert.Equal(vertexStart, vertexProgram.HeaderOffset);
        Assert.Equal(vertexStart + vertex.Length + "vs\0"u8.Length, vertexProgram.ProgramOffset);
        Assert.Equal(3u, vertexProgram.ProgramSize);
        Assert.Equal(5u, pixelProgram.ProgramSize);
        Assert.Equal(2, pass.Arguments.Count);
        Assert.Equal(1, pass.Arguments[0].Type);
        Assert.Equal(System.Numerics.Vector4.Zero, pass.Arguments[0].Literal);
        Assert.Equal(data.Length - "draw\0"u8.Length - 16, pass.Arguments[0].LiteralOffset);
        Assert.False(WaWTechSetReader.TryReadPs3(data.AsSpan(0, data.Length - 1), 0, 1, out _));
    }

    [Fact]
    public void TechSets_ResolveSharedShadersByTypedPassFieldsAndProgramAliases()
    {
        var program = new WaWShaderProgram(0x120, 0, null, uint.MaxValue - 1, 4, 0x12C,
            0x80000011, 0x80000021, null, null);
        var source = new WaWTechSetPass(0x100, 0, uint.MaxValue - 1, null, 0, null, 0)
        {
            BlockOffset = 0x30,
            VertexProgram = program
        };
        var shared = new WaWTechSetPass(0x160, 0, 0x80000035, null, 0, null, 0)
        {
            BlockOffset = 0x48
        };
        var technique = new WaWTechnique(uint.MaxValue, null, 0, [source, shared], 0, 0x180, 0x28);
        var set = new WaWTechSet(null, 0, [technique], [], 0, 0x180, 0x60);
        var references = WaWTechniqueReferences.Create([set]);

        Assert.Equal(program, references.ResolveShader(WaWShaderStage.Vertex, 0x80000011, null));
        Assert.Equal(program, references.ResolveShader(WaWShaderStage.Vertex, 0x80000035, null));
        Assert.Equal(program, references.ResolveShader(WaWShaderStage.Vertex, 0x8000004D, null));
        Assert.Null(references.ResolveShader(WaWShaderStage.Pixel, 0x80000035, null));
        Assert.Null(references.ResolveShader(WaWShaderStage.Vertex, 0x80000036, null));

        var reference = program with { ProgramPointer = 0x80000021, ProgramOffset = null };
        Assert.Equal(0x12C, references.ResolveShader(WaWShaderStage.Vertex, uint.MaxValue, reference)?.ProgramOffset);
        Assert.Null(references.ResolveShader(WaWShaderStage.Vertex, uint.MaxValue,
            reference with { ProgramSize = 5 })?.ProgramOffset);
    }

    [Fact]
    public void TechSets_ResolveOnlyVerifiedBlockAddresses()
    {
        var inline = new WaWTechnique(uint.MaxValue, null, 0, [], 0x80, 0x88, 0x40);
        var set = new WaWTechSet(null, 0, [inline], [], 0, 0x88, 0x48);
        var references = WaWTechniqueReferences.Create([set]);

        Assert.True(references.TryResolve(0x80000041, out var source));
        Assert.Equal(0x80, source.StartOffset);
        Assert.False(references.TryResolve(0x80000042, out _));
        Assert.False(references.TryResolve(0x80000141, out _));
    }

    [Fact]
    public void ReadAssetRanges_StopsAtUnsupportedRecordBeforeValidLookingTechSet()
    {
        var prefix = new byte[0x4C];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 3);
        WriteWord(prefix, 0x30, uint.MaxValue);
        uint[] types = [(uint)CoD5AssetTypePS3.techset, (uint)CoD5AssetTypePS3.ui_map, (uint)CoD5AssetTypePS3.techset];
        for (int i = 0; i < types.Length; i++)
        {
            WriteWord(prefix, 0x34 + i * 8, types[i]);
            WriteWord(prefix, 0x38 + i * 8, uint.MaxValue);
        }

        var header = new byte[0xD4];
        WriteWord(header, 0, uint.MaxValue);
        byte[] zone = [.. prefix, .. header, .. "first\0"u8, 0, .. header, .. "later\0"u8];
        var references = WaWStringReferences.Create(zone, false, [], collectTechSets: true, collectAssetRanges: true);

        var range = Assert.Single(references.AssetRanges);
        Assert.Equal("first", range.Name);
        Assert.Equal(prefix.Length + header.Length + "first\0"u8.Length, references.VerifiedEndOffset);
        Assert.Single(references.TechSets);
    }

    [Theory]
    [InlineData(1u, 0u, WaWMenuVisibility.Hidden)]
    [InlineData(1u, 1u, WaWMenuVisibility.Visible)]
    [InlineData(0u, 1u, WaWMenuVisibility.RuntimeConditional)]
    [InlineData(0u, 0x1Fu, WaWMenuVisibility.RuntimeConditional)]
    public void ReadMenus_ResolvesPackedMenuSlotsAndReadsItemsAtTheirActualOffsets(
        uint tokenType, uint tokenValue, WaWMenuVisibility expectedVisibility)
    {
        var prefix = new byte[0x3C];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 1);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x17);
        WriteWord(prefix, 0x38, uint.MaxValue);
        var menuList = new byte[0x0C];
        WriteWord(menuList, 0, uint.MaxValue);
        WriteWord(menuList, 4, 3);
        WriteWord(menuList, 8, uint.MaxValue);
        var slots = new byte[12];
        WriteWord(slots, 0, uint.MaxValue);
        WriteWord(slots, 4, 0x80000011);
        var menu = new byte[0x138];
        WriteWord(menu, 0, uint.MaxValue);
        WriteWord(menu, 0xB0, 2);
        WriteWord(menu, 0x134, uint.MaxValue);
        var itemPointers = new byte[8];
        WriteWord(itemPointers, 0, uint.MaxValue);
        WriteWord(itemPointers, 4, uint.MaxValue);
        var item = new byte[0x1D8];
        WriteWord(item, 0xA4, uint.MaxValue);
        WriteWord(item, 0x108, 10);
        WriteWord(item, 0x134, uint.MaxValue);
        WriteWord(item, 0x160, uint.MaxValue);
        WriteWord(item, 0x190, uint.MaxValue);
        var sliderData = new byte[32];
        WriteWord(sliderData, 0, BitConverter.SingleToUInt32Bits(0.5f));
        WriteWord(sliderData, 4, BitConverter.SingleToUInt32Bits(1.5f));
        WriteWord(sliderData, 8, BitConverter.SingleToUInt32Bits(1f));
        var material = new byte[0xD0];
        WriteWord(material, 0, uint.MaxValue);
        var secondItem = new byte[0x1D8];
        WriteWord(secondItem, 0xA4, 0x800000D1); // Block 4 item start + background field + packed pointer bias.
        WriteWord(secondItem, 0x50, 4);
        bool comparesDvar = tokenType == 0 && tokenValue == (uint)WaWMenuVariable.DvarString;
        WriteWord(secondItem, 0x198, comparesDvar ? 6u : 1u);
        WriteWord(secondItem, 0x19C, uint.MaxValue);
        WriteWord(secondItem, 0x1A0, 2);
        WriteWord(secondItem, 0x1A4, uint.MaxValue);
        byte[] expression;
        if (comparesDvar)
        {
            var pointers = Enumerable.Repeat((byte)0xFF, 24).ToArray();
            var literal = new byte[12];
            WriteWord(literal, 0, 1);
            WriteWord(literal, 4, 2);
            WriteWord(literal, 8, uint.MaxValue);
            expression = [.. pointers, .. Operator(0x10), .. Operator(tokenValue), .. literal, .. "setting\0"u8,
                .. Operator(1), .. Operator(0x0C), .. literal, .. "default\0"u8];
        }
        else
        {
            expression = new byte[16]; // One token pointer followed by its 12-byte entry.
            WriteWord(expression, 0, uint.MaxValue);
            WriteWord(expression, 4, tokenType);
            WriteWord(expression, tokenType == 1 ? 12 : 8, tokenValue);
        }
        var textExpression = new byte[32];
        WriteWord(textExpression, 0, uint.MaxValue);
        WriteWord(textExpression, 4, uint.MaxValue);
        WriteWord(textExpression, 12, 0x10); // Opening-parenthesis operator.
        WriteWord(textExpression, 20, 1); // Operand.
        WriteWord(textExpression, 24, 2); // String.
        WriteWord(textExpression, 28, uint.MaxValue);
        byte[] zone = [.. prefix, .. menuList, .. "list\0"u8, .. slots, .. menu, .. "menu\0"u8,
            .. itemPointers, .. item, .. material, .. "menu_background\0"u8, .. "Button text\0"u8,
            .. "r_gamma\0"u8, .. sliderData, .. secondItem, .. expression, .. textExpression, .. "@LABEL\0"u8];

        var references = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
        var parsed = Assert.Single(references.AssetRanges).MenuList!;
        Assert.Equal(3, parsed.DeclaredCount);
        var first = Assert.IsType<WaWMenu>(parsed.Slots[0].Menu);
        Assert.Same(first, parsed.Slots[1].Menu);
        Assert.Null(parsed.Slots[2].Menu);
        Assert.Equal("menu", references.ReadMenuText(first.Name));
        Assert.Equal(2, first.Items.Count);
        var parsedItem = first.Items[0];
        Assert.Equal(prefix.Length + menuList.Length + 5 + slots.Length + menu.Length + 5 + itemPointers.Length, parsedItem.Offset);
        Assert.Equal("Button text", references.ReadMenuText(parsedItem.Text));
        Assert.Equal(10u, parsedItem.Type);
        Assert.Equal("r_gamma", references.ReadMenuText(parsedItem.Dvar));
        Assert.Equal(1.5f, parsedItem.EditField?.Maximum);
        Assert.Contains(first.Items[1].Statements, s => s.FieldOffset == first.Items[1].Offset + 0x198 &&
            s.DeclaredCount == s.Tokens.Count);
        var slider = Assert.IsType<WaWMenuSlider>(parsedItem.Slider);
        Assert.Equal("r_gamma", references.ReadMenuText(slider.Dvar));
        Assert.Equal((0.5f, 1.5f, 1f), (slider.Minimum, slider.Maximum, slider.Default));
        Assert.Equal(WaWMenuVisibility.Hidden, parsedItem.Visibility);
        Assert.Equal(expectedVisibility, first.Items[1].Visibility);
        if (comparesDvar)
        {
            var term = Assert.Single(first.Items[1].VisibilityConditions!);
            Assert.Equal(WaWMenuVariable.DvarString, term.Variable);
            Assert.Equal("setting", references.ReadMenuText(term.Name));
            Assert.Equal("default", references.ReadMenuText(term.Text));
            Assert.True(term.Equal);
        }
        else
            Assert.Null(first.Items[1].VisibilityConditions);
        Assert.Equal("@LABEL", references.ReadMenuText(first.Items[1].TextExpression));
        Assert.All(first.Items, item => Assert.Equal("menu_background", item.Background.Name));
        Assert.Equal(zone.Length, first.EndOffset);
        Assert.Empty(WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true).AssetRanges);

        static byte[] Operator(uint opcode)
        {
            var token = new byte[12];
            WriteWord(token, 4, opcode);
            return token;
        }
    }

    [Fact]
    public void SharedReferences_FollowPs3MenuItemsAndEffectElements()
    {
        var prefix = new byte[0x4C];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 3);
        WriteWord(prefix, 0x30, uint.MaxValue);
        uint[] types = [0x17, 0x1C, 0x23]; // Menu list, effect, string table.
        for (int i = 0; i < types.Length; i++)
        {
            WriteWord(prefix, 0x34 + i * 8, types[i]);
            WriteWord(prefix, 0x38 + i * 8, uint.MaxValue);
        }

        byte[] inline = [0xFF, 0xFF, 0xFF, 0xFF];
        var menuList = new byte[0x0C];
        WriteWord(menuList, 0, uint.MaxValue);
        WriteWord(menuList, 4, 1);
        WriteWord(menuList, 8, uint.MaxValue);
        var menu = new byte[0x138];
        WriteWord(menu, 0, uint.MaxValue);
        WriteWord(menu, 0xB0, 1);
        WriteWord(menu, 0x134, uint.MaxValue);
        var item = new byte[0x1D8];
        WriteWord(item, 0, uint.MaxValue);
        WriteWord(item, 0x108, 6); // List-box item.
        WriteWord(item, 0x190, uint.MaxValue);
        WriteWord(item, 0x198, 1);
        WriteWord(item, 0x19C, uint.MaxValue);
        var listBox = new byte[0x180];
        WriteWord(listBox, 0x134, uint.MaxValue);
        var operand = new byte[0x0C];
        WriteWord(operand, 0, 1);
        WriteWord(operand, 4, 2);
        WriteWord(operand, 8, uint.MaxValue);
        byte[] menus = [.. menuList, .. "list\0"u8, .. inline, .. menu, .. "menu\0"u8, .. inline,
            .. item, .. "item\0"u8, .. listBox, .. "activate\0"u8, .. inline, .. operand, .. "condition\0"u8];

        var effect = new byte[0x24];
        WriteWord(effect, 0, uint.MaxValue);
        WriteWord(effect, 0x14, 1);
        WriteWord(effect, 0x20, uint.MaxValue);
        var element = new byte[0x100];
        element[0xB4] = 9; // Sound visual.
        element[0xB5] = 1;
        WriteWord(element, 0xC0, uint.MaxValue);
        WriteWord(element, 0xDC, uint.MaxValue);
        byte[] effects = [.. effect, .. "fx/one\0"u8, .. element, .. "snd\0fx/child\0"u8];
        byte[] tableBody = BuildAliasTable([0x80000209, 0x80000391, 0x800003AD, 0x800003B7, 0x800004C1, 0x800004C5], []);
        byte[] zone = [.. prefix, .. menus, .. effects, .. tableBody];
        int tableStart = prefix.Length + menus.Length + effects.Length;
        Assert.True(WaWStringTableReader.TryRead(zone, tableStart, out var table));

        var refs = WaWStringReferences.Create(zone, false, [table]);
        Assert.Equal(3, refs.VerifiedAssetCount);
        Assert.Equal(zone.Length, refs.VerifiedEndOffset);
        var resolved = Assert.Single(refs.ResolveTables([table]));
        Assert.Equal(new[] { "item", "activate", "condition", "fx/one", "snd", "fx/child" },
            resolved.Cells.Select(cell => cell.Value));

        // A failed effect contributes neither its partial strings nor its cursors.
        var incomplete = WaWStringReferences.Create(zone[..(tableStart - 1)], false, [table]);
        Assert.Equal(1, incomplete.VerifiedAssetCount);
        Assert.Equal(prefix.Length + menus.Length, incomplete.VerifiedEndOffset);
        Assert.Equal(0x3B6, incomplete.VerifiedEndBlockOffset);
        Assert.False(incomplete.TryResolve(0x800003B7, out _, out _));
    }

    [Fact]
    public void SharedReferences_FollowPs3ModelSurfacesAndNestedMaterials()
    {
        var prefix = new byte[0x44];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 2);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 5); // XModel.
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, 0x23); // StringTable.
        WriteWord(prefix, 0x40, uint.MaxValue);

        var model = new byte[0xD4];
        foreach (int pointer in new[] { 0, 8, 0x18, 0x1C, 0x20, 0x24, 0x88, 0x94, 0xC4 })
            WriteWord(model, pointer, uint.MaxValue);
        model[4] = model[5] = model[6] = 1;
        WriteWord(model, 0x8C, 1);
        var surface = new byte[0x50];
        surface[3] = surface[5] = 1;
        foreach (int pointer in new[] { 8, 0x18, 0x24 })
            WriteWord(surface, pointer, uint.MaxValue);
        WriteWord(surface, 0x30, 1); // Secondary vertices stream in block 6.
        var material = new byte[0xD0];
        foreach (int pointer in new[] { 0, 0xB8, 0xC0, 0xC4, 0xC8 })
            WriteWord(material, pointer, uint.MaxValue);
        material[0x4B] = material[0x4C] = material[0x4D] = 1;
        byte[] insert = [0xFF, 0xFF, 0xFF, 0xFE];
        var texture = new byte[0x10];
        WriteWord(texture, 0x0C, uint.MaxValue - 1);
        var image = new byte[0x34];
        WriteWord(image, 0x30, uint.MaxValue);
        var physicsPreset = new byte[0x30];
        WriteWord(physicsPreset, 0, uint.MaxValue);
        WriteWord(physicsPreset, 0x1C, uint.MaxValue);

        byte[] beforeImage = [.. model, .. "model\0"u8, .. new byte[3], .. new byte[0x20],
            .. surface, .. new byte[0x10], .. new byte[0x10], .. new byte[6],
            .. insert, .. material, .. "mat\0"u8, .. texture];
        byte[] modelBody = [.. beforeImage, .. image, .. "tex\0"u8, .. new byte[0x20],
            .. insert, .. new byte[8], .. new byte[0x24], .. new byte[0x28],
            .. physicsPreset, .. "phys\0snd\0"u8];
        byte[] tableBody = BuildAliasTable([0x80000011, 0x800000B1, 0x800000C9, 0x80000145, 0x8000014A], []);
        byte[] zone = [.. prefix, .. modelBody, .. tableBody];
        Assert.True(WaWStringTableReader.TryRead(zone, prefix.Length + modelBody.Length, out var table));
        var refs = WaWStringReferences.Create(zone, false, [table]);
        Assert.Equal(2, refs.VerifiedAssetCount);
        Assert.Equal(zone.Length, refs.VerifiedEndOffset);
        Assert.Equal(new[] { "model", "mat", "tex", "phys", "snd" },
            Assert.Single(refs.ResolveTables([table])).Cells.Select(cell => cell.Value));

        // A model whose image uses an unsupported format cannot
        // publish any partially read names or advance either cursor.
        int imageOffset = prefix.Length + beforeImage.Length;
        zone[imageOffset + 5] = 1;
        WriteWord(zone, imageOffset + 0x0C, 0x00010001);
        zone[imageOffset + 0x11] = 1;
        WriteWord(zone, imageOffset + 0x2C, uint.MaxValue);
        refs = WaWStringReferences.Create(zone, false, [table]);
        Assert.Equal(0, refs.VerifiedAssetCount);
        Assert.Equal(prefix.Length, refs.VerifiedEndOffset);
        Assert.False(refs.TryResolve(0x80000011, out _, out _));
    }

    [Fact]
    public void SharedReferences_FollowPs3ImageMipChainAndEmptyStringTable()
    {
        var prefix = new byte[0x4C];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 3);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x0A); // Image.
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, 0x23); // Empty StringTable.
        WriteWord(prefix, 0x40, uint.MaxValue);
        WriteWord(prefix, 0x44, 0x23); // StringTable referencing earlier names.
        WriteWord(prefix, 0x48, uint.MaxValue);

        var image = new byte[0x34];
        image[4] = 0xA6; // Linear DXT1.
        image[5] = 2;
        image[6] = 2;
        image[7] = 1; // Cube map.
        WriteWord(image, 8, 0x0001AAE4);
        WriteWord(image, 0x0C, 0x00100010); // 16 by 16.
        image[0x11] = 1;
        WriteWord(image, 0x2C, uint.MaxValue);
        WriteWord(image, 0x30, uint.MaxValue);

        // Per face: 128 bytes for mip 0, 32 for mip 1, then round up to 256.
        byte[] imageBody = [.. image, .. "texture\0"u8, .. new byte[6 * 256]];
        byte[] emptyTable = BuildAliasTable([], []);
        WriteWord(emptyTable, 8, 0);
        byte[] finalTable = BuildAliasTable([0x80000019, 0x80000031], []);
        byte[] zone = [.. prefix, .. imageBody, .. emptyTable, .. finalTable];
        int emptyOffset = prefix.Length + imageBody.Length;

        Assert.True(WaWStringTableReader.TryRead(zone, emptyOffset, out var empty));
        Assert.Empty(empty.Cells);
        Assert.Equal(emptyOffset + emptyTable.Length, empty.EndOffset);
        Assert.True(WaWStringTableReader.TryRead(zone, empty.EndOffset, out var table));
        var refs = WaWStringReferences.Create(zone, false, [empty, table]);
        Assert.Equal(3, refs.VerifiedAssetCount);
        Assert.Equal(zone.Length, refs.VerifiedEndOffset);
        Assert.Equal(new[] { "texture", "mp/example.csv" },
            refs.ResolveTables([table])[0].Cells.Select(cell => cell.Value));

        var truncated = WaWStringReferences.Create(zone[..(emptyOffset - 1)], false, [table]);
        Assert.Equal(0, truncated.VerifiedAssetCount);
        Assert.False(truncated.TryResolve(0x80000019, out _, out _));
    }

    [Fact]
    public void SharedReferences_FollowPs3WeaponsInNativeFieldOrder()
    {
        var prefix = new byte[0x44];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 2);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x1A); // Weapon.
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, 0x23); // StringTable.
        WriteWord(prefix, 0x40, uint.MaxValue);
        var weapon = new byte[0x9AC];
        foreach (int field in new[] { 0, 80, 380, 388, 624, 2176, 2184, 2192, 2460 })
            WriteWord(weapon, field, uint.MaxValue);
        WriteWord(weapon, 12, uint.MaxValue - 1);
        WriteWord(weapon, 2200, 1);
        var model = new byte[0xD4];
        WriteWord(model, 0, uint.MaxValue);
        var effect = new byte[0x24];
        WriteWord(effect, 0, uint.MaxValue);
        var soundNames = new byte[31 * 4];
        WriteWord(soundNames, 0, uint.MaxValue);
        byte[] sound = [0xFF, 0xFF, 0xFF, 0xFF];
        var constraint = new byte[0x1DC];
        WriteWord(constraint, 424, uint.MaxValue);

        byte[] weaponBody = [.. weapon, .. "rifle\0"u8, .. model, .. "model\0idle\0"u8, .. effect,
            .. "fx/one\0"u8, .. sound, .. "shot\0"u8, .. soundNames, .. sound, .. "bounce\0graph\0"u8,
            .. new byte[16], .. constraint, .. "joint\0"u8];
        byte[] tableBody = BuildAliasTable([0x80000011, 0x8000001D, 0x80000023, 0x80000028,
            0x80000035, 0x800000BD, 0x800000C4, 0x800002B9], []);
        byte[] zone = [.. prefix, .. weaponBody, .. tableBody];
        int tableStart = prefix.Length + weaponBody.Length;
        Assert.True(WaWStringTableReader.TryRead(zone, tableStart, out var table));
        var refs = WaWStringReferences.Create(zone, false, [table]);
        Assert.Equal(2, refs.VerifiedAssetCount);
        Assert.Equal(zone.Length, refs.VerifiedEndOffset);
        Assert.Equal(new[] { "rifle", "model", "idle", "fx/one", "shot", "bounce", "graph", "joint" },
            Assert.Single(refs.ResolveTables([table])).Cells.Select(cell => cell.Value));

        var truncated = WaWStringReferences.Create(zone[..(tableStart - 1)], false, [table]);
        Assert.Equal(0, truncated.VerifiedAssetCount);
        Assert.Equal(prefix.Length, truncated.VerifiedEndOffset);
        Assert.False(truncated.TryResolve(0x80000011, out _, out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VerifiedRanges_UsePackedRootNamesRatherThanOtherInlineStrings(bool resolveWeaponName)
    {
        var prefix = new byte[0x54];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 4);
        WriteWord(prefix, 0x30, uint.MaxValue);
        uint[] types = [0x19, 0x1A, 0x1C, 0x09]; // Localize, weapon, effect, TechSet.
        for (int i = 0; i < types.Length; i++)
        {
            WriteWord(prefix, 0x34 + i * 8, types[i]);
            WriteWord(prefix, 0x38 + i * 8, uint.MaxValue);
        }

        byte[] localize = [0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, .. "rifle_mp\0"u8];
        var weapon = new byte[0x9AC];
        uint weaponNamePointer = resolveWeaponName ? 0x80000021u : 0x80000022u;
        WriteWord(weapon, 0, weaponNamePointer);
        WriteWord(weapon, 4, uint.MaxValue);
        var effect = new byte[0x24];
        WriteWord(effect, 0, uint.MaxValue);
        var techSet = new byte[0xD4];
        WriteWord(techSet, 0, 0x80000021);
        byte[] zone = [.. prefix, .. localize, .. weapon, .. "Rifle\0"u8, .. effect, .. ",fx/flash\0"u8, .. techSet];

        var references = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
        Assert.Equal(new[] { "rifle_mp", resolveWeaponName ? "rifle_mp" : null, ",fx/flash", "rifle_mp" },
            references.AssetRanges.Select(range => range.Name));
        Assert.Equal(resolveWeaponName ? (uint?)null : weaponNamePointer, references.AssetRanges[1].UnresolvedNamePointer);
        Assert.Equal(zone.Length, references.VerifiedEndOffset);
    }

    [Fact]
    public void ReadCommonWorld_WalksPrimaryLightsAndBothGridArrays()
    {
        var prefix = new byte[0x44];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 2);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x0F); // ComWorld.
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, 0x23); // StringTable.
        WriteWord(prefix, 0x40, uint.MaxValue);

        var world = new byte[0x40];
        WriteWord(world, 0, uint.MaxValue);
        WriteWord(world, 0x08, 2);
        WriteWord(world, 0x0C, uint.MaxValue);
        WriteWord(world, 0x20, 1);
        WriteWord(world, 0x24, uint.MaxValue);
        WriteWord(world, 0x38, 2);
        WriteWord(world, 0x3C, uint.MaxValue);
        var lights = new byte[2 * 0x48];
        WriteWord(lights, 0x44, uint.MaxValue);
        WriteWord(lights, 0x48 + 0x44, 0x800000A9);
        var grid = new byte[2 * 0x0C];
        WriteWord(grid, 0x0C + 8, uint.MaxValue);

        byte[] worldBody = [.. world, .. "world\0"u8, .. lights, .. "light\0"u8, .. new byte[8],
            .. grid, .. new byte[32]];
        byte[] tableBody = BuildAliasTable([0x80000011, 0x800000A9], []);
        byte[] zone = [.. prefix, .. worldBody, .. tableBody];
        int tableOffset = prefix.Length + worldBody.Length;
        Assert.True(WaWStringTableReader.TryRead(zone, tableOffset, out var table));

        var references = WaWStringReferences.Create(zone, false, [table], collectAssetRanges: true);
        Assert.Equal(2, references.VerifiedAssetCount);
        Assert.Equal("world", references.AssetRanges[0].Name);
        Assert.Equal(tableOffset, references.AssetRanges[0].EndOffset);
        Assert.Equal(0xF0, references.AssetRanges[0].BlockEndOffset);
        Assert.Equal(new[] { "world", "light" },
            references.ResolveTables([table])[0].Cells.Select(cell => cell.Value));

        var truncated = WaWStringReferences.Create(zone[..(tableOffset - 1)], false, [], collectAssetRanges: true);
        Assert.Empty(truncated.AssetRanges);
        Assert.False(truncated.TryResolve(0x80000011, out _, out _));
    }

    [Fact]
    public void ReadGraphicsWorld_UsesRowAxisAndKeepsStreamedBytesOutOfBlockFour()
    {
        var prefix = new byte[0x44];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 2);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x13); // GfxWorld.
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, 0x23); // StringTable.
        WriteWord(prefix, 0x40, uint.MaxValue);

        var world = new byte[0x330];
        WriteWord(world, 0, uint.MaxValue);
        WriteWord(world, 4, uint.MaxValue);
        WriteWord(world, 0x3C, 1);
        WriteWord(world, 0x40, uint.MaxValue);
        WriteWord(world, 0x4C, 3);
        WriteWord(world, 0x50, uint.MaxValue);
        WriteWord(world, 0x104, 9);
        WriteWord(world, 0x10C, uint.MaxValue); // Runtime allocation in block 1.
        const int grid = 0x138;
        BinaryPrimitives.WriteUInt16BigEndian(world.AsSpan(grid + 0x0C), 11);
        BinaryPrimitives.WriteUInt16BigEndian(world.AsSpan(grid + 0x12), 13);
        WriteWord(world, grid + 0x14, 2);
        WriteWord(world, grid + 0x1C, uint.MaxValue);

        byte[] worldBody = [.. world, .. "base\0render\0"u8, .. new byte[6], .. new byte[16], 1, 2, 3];
        byte[] zone = [.. prefix, .. worldBody, .. BuildAliasTable([0x80000011, 0x80000016], [])];
        int nextAsset = prefix.Length + worldBody.Length;
        Assert.True(WaWStringTableReader.TryRead(zone, nextAsset, out var table));

        var references = WaWStringReferences.Create(zone, false, [table], collectAssetRanges: true);
        Assert.Equal(2, references.VerifiedAssetCount);
        Assert.Equal("render", references.AssetRanges[0].Name);
        Assert.Equal(nextAsset, references.AssetRanges[0].EndOffset);
        Assert.Equal(0x40, references.AssetRanges[0].BlockEndOffset);
        Assert.Equal(new[] { "base", "render" }, references.ResolveTables([table])[0].Cells.Select(cell => cell.Value));

        var truncated = WaWStringReferences.Create(zone[..(nextAsset - 1)], false, [], collectAssetRanges: true);
        Assert.Empty(truncated.AssetRanges);
    }

    [Theory]
    [InlineData(0x10u)] // GameWorldSp.
    [InlineData(0x11u)] // GameWorldMp.
    public void ReadGameWorld_FollowsInlinePathsAndSkipsPackedChildren(uint type)
    {
        var prefix = new byte[0x44];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 2);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, type);
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, 0x23); // StringTable.
        WriteWord(prefix, 0x40, uint.MaxValue);

        var world = new byte[0x2C];
        WriteWord(world, 0, uint.MaxValue);
        WriteWord(world, 4, 1);
        foreach (int pointer in new[] { 8, 0x0C, 0x14, 0x18, 0x20, 0x28 })
            WriteWord(world, pointer, uint.MaxValue);
        WriteWord(world, 0x1C, 3);
        WriteWord(world, 0x24, 2);
        var node = new byte[0x80];
        BinaryPrimitives.WriteUInt16BigEndian(node.AsSpan(0x3E), 1);
        WriteWord(node, 0x40, uint.MaxValue);

        var branch = new byte[0x10]; // Axis zero is a branch.
        WriteWord(branch, 8, uint.MaxValue);
        WriteWord(branch, 0x0C, uint.MaxValue);
        var packedBranch = new byte[0x10];
        WriteWord(packedBranch, 0, 2);
        WriteWord(packedBranch, 8, 0x800000BD);
        WriteWord(packedBranch, 0x0C, uint.MaxValue);
        var leaf = new byte[0x10];
        WriteWord(leaf, 0, uint.MaxValue);
        WriteWord(leaf, 8, 1);
        WriteWord(leaf, 0x0C, uint.MaxValue);

        byte[] body = [.. world, .. "world\0"u8, .. node, .. new byte[12], .. new byte[7],
            .. branch, .. leaf, .. leaf, 0, 1, .. packedBranch, .. leaf, 0, 2, 0, 3];
        int nextAsset = prefix.Length + body.Length;
        byte[] zone = [.. prefix, .. body, .. BuildAliasTable([0x80000011], [])];
        Assert.True(WaWStringTableReader.TryRead(zone, nextAsset, out var table));

        var references = WaWStringReferences.Create(zone, false, [table], collectAssetRanges: true);
        Assert.Equal(2, references.VerifiedAssetCount);
        Assert.Equal("world", references.AssetRanges[0].Name);
        Assert.Equal(nextAsset, references.AssetRanges[0].EndOffset);
        Assert.Equal(0x104, references.AssetRanges[0].BlockEndOffset);
        Assert.Equal("world", references.ResolveTables([table])[0].Cells[0].Value);

        var truncated = WaWStringReferences.Create(zone[..(nextAsset - 1)], false, [], collectAssetRanges: true);
        Assert.Empty(truncated.AssetRanges);
    }

    [Theory]
    [InlineData(0x0Du)]
    [InlineData(0x0Eu)]
    public void ReadCollisionMap_ExposesMeshBrushBoundsAndMaterialsForBothTypes(uint type)
    {
        var prefix = new byte[0x44];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 2);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, type);
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, 0x23); // StringTable.
        WriteWord(prefix, 0x40, uint.MaxValue);

        var header = new byte[0x14C];
        foreach (int pointer in new[] { 0, 0x1C, 0x5C, 0x74, 0x78, 0x88, 0x90, 0xA0, 0xB8 })
            WriteWord(header, pointer, uint.MaxValue);
        WriteWord(header, 0x18, 2);
        WriteWord(header, 0x58, 3);
        WriteWord(header, 0x70, 1);
        WriteWord(header, 0x84, 1);
        WriteWord(header, 0x8C, 1);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(0x9C), 1);
        var materials = new byte[2 * 0x48];
        "concrete\0"u8.CopyTo(materials);
        "wood\0"u8.CopyTo(materials.AsSpan(0x48));
        WriteWord(materials, 0x48 + 64, 0x1234);
        WriteWord(materials, 0x48 + 68, 1);
        var vertices = new byte[36];
        BinaryPrimitives.WriteSingleBigEndian(vertices.AsSpan(12), 10);
        BinaryPrimitives.WriteSingleBigEndian(vertices.AsSpan(28), 20);
        byte[] triangle = [0, 0, 0, 1, 0, 2];
        var partition = new byte[0x14];
        partition[0] = 1;
        var tree = new byte[0x20];
        BinaryPrimitives.WriteUInt16BigEndian(tree.AsSpan(0x0C), 1);
        var brush = new byte[0x50];
        BinaryPrimitives.WriteSingleBigEndian(brush.AsSpan(0x10), 10);
        BinaryPrimitives.WriteSingleBigEndian(brush.AsSpan(0x14), 20);
        BinaryPrimitives.WriteSingleBigEndian(brush.AsSpan(0x18), 30);

        byte[] body = [.. header, .. "clip\0"u8, .. materials, .. vertices, .. triangle, .. new byte[4],
            .. partition, .. tree, .. brush, .. new byte[0x50]];
        byte[] zone = [.. prefix, .. body, .. BuildAliasTable([0x80000011], [])];
        int nextAsset = prefix.Length + body.Length;
        Assert.True(WaWStringTableReader.TryRead(zone, nextAsset, out var table));

        var references = WaWStringReferences.Create(zone, false, [table], collectAssetRanges: true);
        Assert.Equal(2, references.VerifiedAssetCount);
        WaWAssetRange range = references.AssetRanges[0];
        Assert.Equal("clip", range.Name);
        Assert.Equal(nextAsset, range.EndOffset);
        Assert.Equal(0x1B0, range.BlockEndOffset);
        var map = Assert.IsType<WaWCollisionMap>(range.CollisionMap);
        Assert.True(map.TryReadGeometry(zone, out var points, out var indices, out var brushes));
        Assert.Equal(10f, points[1].X);
        Assert.Equal(20f, points[2].Y);
        Assert.Equal(new ushort[] { 0, 1, 2 }, indices);
        Assert.Equal(30f, Assert.Single(brushes).Maximum.Z);
        Assert.Equal(1, Assert.Single(map.ReadTriangleMaterialIndices(zone)));
        var wood = map.ReadMaterials(zone)[1];
        Assert.Equal("wood", wood.Name);
        Assert.Equal(0x1234U, wood.SurfaceFlags);
        Assert.Equal(1U, wood.ContentFlags);

        Assert.Empty(WaWStringReferences.Create(zone[..(nextAsset - 1)], false, [], collectAssetRanges: true).AssetRanges);
    }

    [Fact]
    public void SharedReferences_WalkAnEmptyWaWRawFileBeforeTheZoneTail()
    {
        var prefix = new byte[0x3C];
        WriteWord(prefix, 0x18, 18);
        WriteWord(prefix, 0x2C, 1);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x22);
        WriteWord(prefix, 0x38, uint.MaxValue);
        byte[] raw = [0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, .. "patch_mp\0\0"u8];
        byte[] zone = [.. prefix, .. raw, 0xA5, 0x5A];

        var refs = WaWStringReferences.Create(zone, false, [], lastLocalizeOffset: prefix.Length);
        Assert.Equal(1, refs.VerifiedAssetCount);
        Assert.Equal(prefix.Length + raw.Length, refs.VerifiedEndOffset);
        Assert.Equal(18, refs.VerifiedEndBlockOffset);

        zone[prefix.Length + raw.Length - 1] = 1;
        refs = WaWStringReferences.Create(zone, false, [], lastLocalizeOffset: prefix.Length);
        Assert.Equal(0, refs.VerifiedAssetCount);
    }

    [Fact]
    public void SharedReferences_ReadAndResizeRawFileWithPackedName()
    {
        var prefix = new byte[0x44];
        WriteWord(prefix, 0x08, 0x10B0);
        WriteWord(prefix, 0x18, 0x1E);
        WriteWord(prefix, 0x2C, 2);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x19); // Localize provides the shared name at block 4 offset 0x10.
        WriteWord(prefix, 0x38, uint.MaxValue);
        WriteWord(prefix, 0x3C, 0x22); // Rawfile.
        WriteWord(prefix, 0x40, uint.MaxValue);
        byte[] localize = [0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, .. "shared.txt\0"u8];
        const uint namePointer = 0x80000011;
        var raw = new byte[15];
        WriteWord(raw, 0, namePointer);
        WriteWord(raw, 4, 2);
        WriteWord(raw, 8, uint.MaxValue);
        raw[12] = (byte)'A';
        int headerOffset = prefix.Length + localize.Length;
        byte[] zone = [.. prefix, .. localize, .. raw];
        WriteWord(zone, 0, (uint)(zone.Length - 36));

        var references = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
        Assert.Equal(2, references.VerifiedAssetCount);
        Assert.Equal(zone.Length, references.VerifiedEndOffset);
        Assert.Equal(0x1E, references.VerifiedEndBlockOffset);
        Assert.Equal("shared.txt", references.AssetRanges[1].Name);
        var entry = Assert.Single(RawFileScanner.ReadWaWPs3RawFiles(zone, references));
        Assert.Equal(-1, entry.NameOffset);
        Assert.Equal(headerOffset + 12, entry.DataOffset);
        Assert.Equal(new byte[] { (byte)'A', 0 }, entry.Data);

        byte[] updated = WaWPs3RawFileEditor.Replace(zone, headerOffset, "abc"u8.ToArray());
        Assert.Equal(namePointer, BinaryPrimitives.ReadUInt32BigEndian(updated.AsSpan(headerOffset)));
        Assert.Equal(0x1FU, BinaryPrimitives.ReadUInt32BigEndian(updated.AsSpan(0x18)));
        var resized = Assert.Single(RawFileScanner.ReadWaWPs3RawFiles(updated));
        Assert.Equal("shared.txt", resized.Name);
        Assert.Equal("abc"u8.ToArray(), resized.Data);

        var truncated = WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true);
        Assert.Single(truncated.AssetRanges);
        Assert.Equal(headerOffset, truncated.VerifiedEndOffset);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(6, 4)]
    [InlineData(1, -4)]
    public void Resize_ShiftsSharedTableCellByAlignedBlockDelta(int length, int blockDelta)
    {
        var header = new byte[0x44];
        WriteWord(header, 8, 0x10B0);
        WriteWord(header, 0x18, 75);
        WriteWord(header, 0x2C, 2);
        WriteWord(header, 0x30, uint.MaxValue);
        WriteWord(header, 0x34, 0x22);
        WriteWord(header, 0x38, uint.MaxValue);
        WriteWord(header, 0x3C, 0x23);
        WriteWord(header, 0x40, uint.MaxValue);
        byte[] raw = [255, 255, 255, 255, 0, 0, 0, 4, 255, 255, 255, 255, .. "a.gsc\0test\0"u8];
        // Pool and raw data end at 27. The table aligns to 28 and the cells to 60.
        byte[] table = BuildAliasTable([uint.MaxValue, 0x80000045], "inline\0"u8);
        byte[] zone = [.. header, .. raw, .. table];
        WriteWord(zone, 0, (uint)zone.Length - 36);

        byte[] changed = WaWPs3RawFileEditor.Replace(zone, header.Length, new byte[length]);
        Assert.Equal(zone.Length + length - 4, changed.Length);
        Assert.Equal(75 + blockDelta, BinaryPrimitives.ReadInt32BigEndian(changed.AsSpan(0x18)));
        Assert.True(WaWStringTableReader.TryRead(changed, changed.Length - table.Length, out var moved));
        Assert.Equal((uint)(0x80000045 + blockDelta), moved.Cells[1].Pointer);
        Assert.Equal(zone, WaWPs3RawFileEditor.Replace(changed, header.Length, "test"u8.ToArray()));
    }

    private static byte[] EditableTables(bool otherAsset = false)
    {
        var header = new byte[0x44];
        WriteWord(header, 8, 0x10B0);
        WriteWord(header, 0x18, otherAsset ? 76u : 118u);
        WriteWord(header, 0x2C, 2);
        WriteWord(header, 0x30, uint.MaxValue);
        WriteWord(header, 0x34, 0x23);
        WriteWord(header, 0x38, uint.MaxValue);
        WriteWord(header, 0x3C, otherAsset ? 0x19u : 0x23u);
        WriteWord(header, 0x40, uint.MaxValue);
        // Block 4 has 16 pool bytes, 32 bytes of aligned header/name, then 20 bytes of slots.
        var first = BuildAliasTable([uint.MaxValue, 0x80000045, 0, uint.MaxValue, 0x80000047], "a\0b\0"u8);
        byte[] next = otherAsset ? [128, 0, 0, 69, 255, 255, 255, 255, .. "key\0"u8] :
            BuildAliasTable([0x80000045, 0x80000047, uint.MaxValue], "c\0"u8);
        byte[] zone = [.. header, .. first, .. next];
        WriteWord(zone, 0, (uint)zone.Length - 36);
        return zone;
    }

    [Fact]
    public void PatchConverter_MaterializesSharedCellsAndLocalizedValuesAcrossByteOrders()
    {
        using var dir = new TempDir();
        string input = dir.Write("source.ff", FfBuilder.BuildWaWPs3(EditableTables(true)));
        foreach (var target in new[] { Platform.PC, Platform.Wii, Platform.Xbox360, Platform.PS3 })
        {
            string output = Path.Combine(dir.Path, $"{target}.ff");
            var result = FastFileConverter.ConvertPatch(input, output, target, "patch_mp");
            Assert.True(result.Success, result.Message);
            Assert.Equal(1, result.StringTableCount);
            Assert.Equal(1, result.LocalizedCount);
            input = output;
        }
        string file = Path.Combine(dir.Path, "ps3.zone");
        FastFileProcessor.Decompress(input, file);
        byte[] bytes = File.ReadAllBytes(file);
        var validation = WaWPs3Validator.VerifyStructure(bytes, out var references);
        Assert.Equal(3, validation.VerifiedAssets);
        var table = references!.AssetRanges.Single(a => a.StringTable != null).StringTable!;
        Assert.Equal(["a", "a", null, "b", "b"], table.Cells.Select(c => c.Value));
        Assert.Contains("a\0key\0", System.Text.Encoding.Latin1.GetString(bytes));
    }

    [Fact]
    public void EditingAnOwnerPreservesSharedCellsAndRelocatesLaterPointers()
    {
        var zone = EditableTables();
        var before = zone.ToArray();
        using var dir = new TempDir();
        var structure = WaWPs3Validator.VerifyStructure(zone);
        Assert.Equal(2, structure.Catalog.Total.Editable);
        var plan = new WaWPs3SavePlan(dir.Write("before.zone", zone), structure.Catalog, new Dictionary<int, byte[]>());
        var updated = plan.EditStringTables(zone, [new(0x34, 0, "a", "Café"), new(0x34, 2, null, "new"),
            new(0x3C, 2, "c", "")]);
        Assert.Equal(before, zone);
        var read = WaWStringReferences.Create(updated, false, [], collectAssetRanges: true);
        var tables = read.ResolveTables(read.AssetRanges.Select(r => r.StringTable!).ToArray());
        Assert.Equal(["Café", "a", "new", "b", "b"], tables[0].Cells.Select(c => c.Value));
        Assert.Equal(["a", "b", ""], tables[1].Cells.Select(c => c.Value));
        Assert.Equal(0x80000050u, tables[1].Cells[1].Pointer);
        Assert.Equal(2, WaWPs3VerifiedSave.Save(updated, Path.Combine(dir.Path, "saved.zone"), Path.Combine(dir.Path, "saved.ff"), plan));
        updated[^2] ^= 1;
        Assert.Throws<InvalidDataException>(() => WaWPs3VerifiedSave.Save(updated, Path.Combine(dir.Path, "bad.zone"), null, plan));
    }

    [Fact]
    public void DetachesAPackedCellWithoutChangingTheSourceOrOtherConsumers()
    {
        var zone = EditableTables();
        var updated = WaWStringTableEditor.Replace(zone, [new(0x34, 1, "a", "independent")]);
        var read = WaWStringReferences.Create(updated, false, [], collectAssetRanges: true);
        var tables = read.ResolveTables(read.AssetRanges.Select(r => r.StringTable!).ToArray());
        Assert.Equal(["a", "independent", null, "b", "b"], tables[0].Cells.Select(c => c.Value));
        Assert.Equal(uint.MaxValue, tables[0].Cells[1].Pointer);
        Assert.Equal("a", tables[1].Cells[0].Value);
        var grown = WaWStringTableEditor.Replace(zone, [new(0x3C, 2, "c", "1234567")]);
        Assert.Equal(zone, WaWStringTableEditor.Replace(grown, [new(0x3C, 2, "1234567", "c")]));
    }

    [Fact]
    public void TableEditsRejectStaleInvalidAndNonTableSharedWrites()
    {
        var zone = EditableTables();
        foreach (var edit in new WaWStringTableEdit[] { new(0x34, 0, "stale", "x"), new(0x34, 0, "a", "a\0b"),
            new(0x34, 0, "a", "漢"), new(0x34, 5, null, "x"), new(0x35, 0, "a", "x"),
            new(0x34, 0, "a", new string('x', 16384)) })
            Assert.Throws<InvalidDataException>(() => WaWStringTableEditor.Replace(zone, [new(0x3C, 2, "c", "first"), edit]));
        Assert.Equal(EditableTables(), zone);
        var shared = EditableTables(true);
        Assert.Equal(2, WaWPs3Validator.VerifyStructure(shared).VerifiedAssets);
        Assert.Throws<InvalidDataException>(() => WaWStringTableEditor.Replace(shared, [new(0x34, 0, "a", "z")]));
        Assert.Equal(EditableTables(true), shared);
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
