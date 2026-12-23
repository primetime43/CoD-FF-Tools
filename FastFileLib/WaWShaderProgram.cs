using System.Numerics;

namespace FastFileLib;

public enum WaWShaderStage { Vertex, Pixel }

public readonly record struct WaWShaderProgram(int HeaderOffset, uint NamePointer, WaWTechSetString? Name,
    uint ProgramPointer, uint ProgramSize, int? ProgramOffset, uint? ShaderAlias, uint? ProgramAlias,
    uint? PixelWord0C, uint? PixelWord10);

public readonly record struct WaWShaderArgument(int Offset, ushort Type, ushort Destination, uint Value,
    int? LiteralOffset, Vector4? Literal);
