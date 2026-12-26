using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWRenderTests
{
    [Fact]
    public void SharedStatesFollowPreviouslyLoadedTableSlotsIncludingAliases()
    {
        // 24 bytes of pool records, then each material allocates a name and one pointer in block 4.
        var header = new byte[0x4C];
        Word(header, 0x18, 48);
        Word(header, 0x2C, 3);
        Word(header, 0x30, uint.MaxValue);
        for (int i = 0; i < 3; i++)
        {
            Word(header, 0x34 + 8 * i, (uint)CoD5AssetTypePS3.material);
            Word(header, 0x38 + 8 * i, uint.MaxValue);
        }
        var material = new byte[0xD0];
        Word(material, 0, uint.MaxValue);
        Word(material, 4, 0x502B0204);
        material.AsSpan(0x18, 51).Fill(0xFF);
        material[0x18 + 8] = 0;
        material[0x4D] = 1;
        material[0x4E] = 0x59;
        material[0x4F] = 2;
        Word(material, 0xC8, uint.MaxValue);
        byte[] zone = [.. header, .. material, .. "one\0"u8, 255, 255, 255, 255,
            0x18, 0x12, 0x88, 0x12, 0, 0, 0, 0x0D,
            .. material, .. "two\0"u8, 0x80, 0, 0, 0x1D,
            .. material, .. "tri\0"u8, 0x80, 0, 0, 0x25];
        Word(zone, 0, (uint)zone.Length - 0x24);
        var ranges = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges;
        Assert.Equal(3, ranges.Count);
        foreach (var range in ranges)
        {
            var details = Assert.Single(range.MaterialDetails!);
            Assert.Equal(2, details.Settings.AtlasRows);
            Assert.Equal(4, details.Settings.AtlasColumns);
            Assert.Equal(WaWCameraRegion.Emissive, details.Settings.CameraRegion);
            Assert.True(details.Settings.StateFlags.HasFlag(WaWMaterialFlags.WritesDepth));
            Assert.Null(details.Settings.StateIndex(0));
            Assert.Null(details.Settings.StateIndex(51));
            Assert.Equal(0, details.Settings.StateIndex(8));
            var state = Assert.Single(details.States.Entries);
            Assert.Equal(new WaWMaterialStateWords(0x18128812, 13), state.Words);
            var bits = Assert.IsType<WaWMaterialStateWords>(state.Words);
            Assert.Equal(WaWCullMode.Back, bits.Cull);
            Assert.True(bits.WriteColor && bits.WriteAlpha && bits.WriteDepth);
            Assert.Equal(WaWDepthTest.LessOrEqual, bits.DepthTest);
            Assert.Equal(WaWAlphaTest.Disabled, bits.AlphaTest);
        }
        // A later slot is not available at the time of the second read.
        Word(zone, ranges[1].EndOffset - 4, 0x8000002D);
        Word(zone, ranges[2].EndOffset - 4, 0x8000001D);
        var invalid = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges;
        Assert.Null(invalid[1].Material!.Value.Details!.States.Entries[0].Words);
    }

    [Fact]
    public void BlendStencilAndSamplerFieldsDoNotOverlap()
    {
        var words = new WaWMaterialStateWords(0x19285165, 0xE00E0002);
        Assert.Equal(new WaWBlend(WaWBlendFactor.SourceAlpha, WaWBlendFactor.InverseSourceAlpha,
            WaWBlendOperation.Add), words.ColorBlend);
        Assert.Equal(new WaWBlend(WaWBlendFactor.InverseDestinationAlpha, WaWBlendFactor.One,
            WaWBlendOperation.Add), words.AlphaBlend);
        Assert.Equal(WaWAlphaTest.GreaterThanZero, words.AlphaTest);
        Assert.Equal(WaWDepthTest.Disabled, words.DepthTest);
        Assert.False(words.FrontStencil.Enabled);
        Assert.False(words.BackStencil.Enabled);
        var stencil = new WaWMaterialStateWords(0, 0xE00E00C0 | (1u << 8) | (2u << 23) | (5u << 26));
        Assert.Equal(WaWStencilOperation.Zero, stencil.FrontStencil.Pass);
        Assert.Equal(WaWStencilOperation.Replace, stencil.BackStencil.Fail);
        Assert.Equal(WaWStencilOperation.Invert, stencil.BackStencil.DepthFail);
        Assert.Equal(WaWStencilTest.Always, stencil.FrontStencil.Test);
        Assert.True(stencil.BackStencil.Enabled);
        var sampler = new WaWSamplerState(0x53);
        Assert.Equal(WaWTextureFilter.Anisotropic2x, sampler.Filter);
        Assert.Equal(WaWMipFilter.Linear, sampler.MipFilter);
        Assert.True(sampler.ClampV);
        Assert.False(sampler.ClampU || sampler.ClampW);
    }

    [Fact]
    public void TwoPassTechniqueResolvesTypedDeclarationAndLiteralAddresses()
    {
        var header = new byte[0xD4];
        Word(header, 8, uint.MaxValue);
        var body = new byte[8 + 2 * 0x18];
        body[7] = 2;
        for (int pass = 8; pass < body.Length; pass += 0x18)
        {
            Word(body, pass, pass == 8 ? uint.MaxValue : 0x80000039);
            body[pass + 0x0E] = 1;
            body[pass + 0x0F] = 7;
            Word(body, pass + 0x10, 0x01000000);
            Word(body, pass + 0x14, uint.MaxValue);
        }
        var layout = new byte[34];
        layout[0] = 2;
        layout[1] = 1;
        layout[4] = 2;
        layout[5] = 8;
        var payload = new byte[32];
        Word(payload, 0, 0x00070009);
        Word(payload, 4, uint.MaxValue);
        Word(payload, 8, BitConverter.SingleToUInt32Bits(1.5f));
        Word(payload, 24, 0x0001000A);
        // 56 bytes of technique and passes, 34 bytes of declaration, 2 alignment bytes, 8 argument bytes.
        Word(payload, 28, 0x80000065);
        byte[] zone = [.. header, .. body, .. layout, .. payload];
        Assert.True(WaWTechSetReader.TryReadPs3(zone, 0, 0, out var set));
        Assert.Equal(zone.Length, set.EndOffset);
        var passes = set.Techniques[0].Passes;
        Assert.Same(passes[0].Declaration, passes[1].Declaration);
        Assert.True(passes[1].Declaration!.HasOptionalSource);
        Assert.Equal(new WaWVertexRoute(2, 8), passes[1].Declaration!.Routes[1]);
        Assert.Equal(7, passes[1].CustomSamplerFlags);
        Assert.Equal(0x01000000u, passes[1].PassWord10);
        var argument = Assert.Single(passes[1].Arguments);
        Assert.Equal(WaWShaderArgumentType.LiteralVertexConstant, argument.Kind);
        Assert.Equal(10, argument.Destination);
        Assert.Equal(new Vector4(1.5f, 0, 0, 0), argument.Literal);
        Assert.Equal(zone.Length - 24, argument.LiteralOffset);
        Word(zone, zone.Length - 4, 0x80000039); // Layout address cannot supply a literal.
        Assert.True(WaWTechSetReader.TryReadPs3(zone, 0, 0, out var mixed));
        Assert.Null(mixed.Techniques[0].Passes[1].Arguments[0].Literal);
        zone[header.Length + body.Length] = 17;
        Assert.False(WaWTechSetReader.TryReadPs3(zone, 0, 0, out _));
    }

    [Fact]
    public void ShaderValuesDependOnArgumentType()
    {
        var arg = new WaWShaderArgument(0, 3, 0, 0x006C0204, null, null);
        Assert.Equal(new WaWCodeConstant(108, 2, 4), arg.CodeConstant);
        Assert.Null(arg.MaterialHash);
        Assert.Equal(arg.Value, (arg with { Type = 2 }).MaterialHash);
        Assert.Equal(arg.Value, (arg with { Type = 4 }).CodeSampler);
        Assert.Null((arg with { Type = 9 }).CodeConstant);
    }

    [Theory]
    [InlineData(WaWShaderStage.Vertex)]
    [InlineData(WaWShaderStage.Pixel)]
    public void CgBindingsUseTheStageSpecificDestination(WaWShaderStage stage)
    {
        var (zone, shader) = CgFixture(stage);
        var program = Assert.IsType<WaWCgProgram>(WaWCgProgram.Read(zone, shader, stage));
        Assert.Equal(0xD4, program.MicrocodeOffset);
        Assert.Equal(16, program.MicrocodeSize);
        Assert.Equal(2, program.Parameters.Count);
        var parameter = program.Parameters[1];
        Assert.Equal("tint", parameter.Name);
        Assert.Equal("C4", parameter.Semantic);
        Assert.Equal(new Vector4(1, 0, 0, 0), parameter.DefaultValue);
        Assert.Equal(0u, Assert.Single(parameter.EmbeddedOffsets));
        var sampler = new WaWShaderArgument(0, 2, 3, 0, null, null);
        var vertex = new WaWShaderArgument(0, 3, 4, 0, null, null);
        var pixel = new WaWShaderArgument(0, 5, 1, 0, null, null);
        if (stage == WaWShaderStage.Vertex)
        {
            Assert.Equal(2u, program.RegisterCount);
            Assert.Equal(0x22u, program.Vertex!.OutputMask);
            Assert.Equal("tint", program.ParameterName(vertex));
            Assert.Null(program.ParameterName(pixel));
        }
        else
        {
            Assert.Equal(3u, program.RegisterCount);
            Assert.True(program.Pixel!.PixelKill);
            Assert.Equal("color", program.ParameterName(sampler));
            Assert.Equal("tint", program.ParameterName(pixel));
            Assert.Null(program.ParameterName(pixel with { Destination = 4 }));
            Assert.Null(program.ParameterName(vertex));
        }
    }

    [Theory]
    [InlineData(0)]    // Profile
    [InlineData(4)]    // Revision
    [InlineData(8)]    // Total size
    [InlineData(12)]   // Parameter count
    [InlineData(16)]   // Parameter table
    [InlineData(20)]   // Stage settings
    [InlineData(24)]   // Code size
    [InlineData(28)]   // Code offset
    [InlineData(0x60)] // Name
    [InlineData(0x64)] // Default vector
    [InlineData(0x68)] // Embedded constants
    [InlineData(0x6C)] // Semantic
    [InlineData(0xC0)] // Patch count
    [InlineData(0xC4)] // Patch offset
    public void CgRejectsInvalidHeadersAndNestedOffsets(int field)
    {
        var (zone, shader) = CgFixture(WaWShaderStage.Vertex);
        Word(zone, 4 + field, uint.MaxValue);
        Assert.Null(WaWCgProgram.Read(zone, shader, WaWShaderStage.Vertex));
    }

    private static (byte[], WaWShaderProgram) CgFixture(WaWShaderStage stage)
    {
        var cg = new byte[0xE0];
        bool vertex = stage == WaWShaderStage.Vertex;
        Word(cg, 0, vertex ? 0x1B5Bu : 0x1B5Cu);
        Word(cg, 4, 6);
        Word(cg, 8, (uint)cg.Length);
        Word(cg, 12, 2);
        Word(cg, 16, 0x20);
        Word(cg, 20, 0x80);
        Word(cg, 24, 16);
        Word(cg, 28, 0xD0);
        Word(cg, 0x24, 0x803);
        Word(cg, 0x30, 0x98);
        Word(cg, 0x48, 1);
        Word(cg, 0x54, 0x882);
        Word(cg, 0x5C, 4);
        Word(cg, 0x60, 0xA0);
        Word(cg, 0x64, 0xB0);
        Word(cg, 0x68, 0xC0);
        Word(cg, 0x6C, 0xA8);
        Word(cg, 0x78, 1);
        Word(cg, 0x80, 1);
        if (vertex)
        {
            Word(cg, 0x88, 2);
            Word(cg, 0x90, 0x22);
        }
        else
        {
            cg[0x92] = 3;
            cg[0x95] = 1;
        }
        "color"u8.CopyTo(cg.AsSpan(0x98));
        "tint"u8.CopyTo(cg.AsSpan(0xA0));
        "C4"u8.CopyTo(cg.AsSpan(0xA8));
        Word(cg, 0xB0, 0x3F800000);
        Word(cg, 0xC0, 1);
        byte[] zone = [0, 0, 0, 0, .. cg, 0, 0];
        return (zone, new WaWShaderProgram(0, 0, null, uint.MaxValue, (uint)cg.Length, 4, null, null, null, null));
    }

    private static void Word(byte[] data, int start, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(start), value);
}
