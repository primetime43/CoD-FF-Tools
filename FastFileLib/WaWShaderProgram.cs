using System.Numerics;

namespace FastFileLib;

public enum WaWShaderStage { Vertex, Pixel }

public sealed record WaWStandaloneShader(WaWShaderStage Stage, uint PoolPointer, WaWShaderProgram Program);

public enum WaWShaderArgumentType : ushort
{
    MaterialVertexConstant, LiteralVertexConstant, MaterialPixelSampler, CodeVertexConstant,
    CodePixelSampler, CodePixelConstant, MaterialPixelConstant, LiteralPixelConstant
}

public readonly record struct WaWCodeConstant(ushort Index, byte FirstRow, byte RowCount);

public readonly record struct WaWVertexRoute(byte Source, byte Destination)
{
    public string SourceName => Source switch
    {
        0 => "Position", 1 => "Color", 2 => "Texture coordinate 0", 3 => "Normal", 4 => "Tangent",
        5 => "Texture coordinate 1", 6 => "Texture coordinate 2", 7 => "Normal transform 0",
        8 => "Normal transform 1", _ => $"Source {Source}"
    };
}

public sealed record WaWVertexDeclaration(int FileOffset, bool HasOptionalSource, IReadOnlyList<WaWVertexRoute> Routes)
{
    internal static WaWVertexDeclaration? Decode(int offset, ReadOnlySpan<byte> row)
    {
        if (row.Length < 2 || row[0] > (row.Length - 2) / 2) return null;
        var routes = new WaWVertexRoute[row[0]];
        for (int i = 0; i < routes.Length; i++)
            routes[i] = new(row[2 + 2 * i], row[3 + 2 * i]);
        return new(offset, row[1] != 0, Array.AsReadOnly(routes));
    }
}

internal sealed class WaWPassData
{
    public Dictionary<uint, WaWVertexDeclaration> Declarations { get; } = [];
    public Dictionary<uint, (int Offset, Vector4 Value)> Literals { get; } = [];
}

public readonly record struct WaWShaderProgram(int HeaderOffset, uint NamePointer, WaWTechSetString? Name,
    uint ProgramPointer, uint ProgramSize, int? ProgramOffset, uint? ShaderAlias, uint? ProgramAlias,
    uint? PixelWord0C, uint? PixelWord10);

public readonly record struct WaWShaderArgument(int Offset, ushort Type, ushort Destination, uint Value,
    int? LiteralOffset, Vector4? Literal)
{
    public WaWShaderArgumentType Kind => (WaWShaderArgumentType)Type;
    public WaWShaderStage? Stage => Type switch
    {
        0 or 1 or 3 => WaWShaderStage.Vertex,
        2 or 4 or 5 or 6 or 7 => WaWShaderStage.Pixel,
        _ => null
    };
    public WaWCodeConstant? CodeConstant => Type is 3 or 5
        ? new((ushort)(Value >> 16), (byte)(Value >> 8), (byte)Value) : null;
    public uint? CodeSampler => Type == 4 ? Value : null;
    public uint? MaterialHash => Type is 0 or 2 or 6 ? Value : null;
}
