using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWPrimaryLight(int Index, byte Type, Vector3 Color, Vector3 Direction, Vector3 Origin,
    float Radius, float OuterCosine, float InnerCosine, uint DefinitionNamePointer, string? DefinitionName)
{
    public int RecordOffset { get; init; } = -1;
    public bool HasPosition => Type is 2 or 3 && float.IsFinite(Radius) && Radius > 0 &&
        float.IsFinite(Origin.X) && float.IsFinite(Origin.Y) && float.IsFinite(Origin.Z);
}

public readonly record struct WaWLightDefinition(uint AttenuationPointer, string? AttenuationName, WaWModelImage? AttenuationImage,
    byte SamplerState, int LightmapLookupStart);
