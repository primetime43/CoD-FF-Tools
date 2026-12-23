using System.Numerics;

namespace FastFileLib;

public sealed record WaWMaterialTable<T>(uint Pointer, int DeclaredCount, IReadOnlyList<T> Entries);

public readonly record struct WaWMaterialTexture(uint NameHash, byte NameStart, byte NameEnd, byte Sampler,
    byte Semantic, byte MatureContent, uint ResourcePointer, string? ImageName, WaWModelImage? Image)
{
    public bool IsWater => Semantic == 11;

    public string Role => Semantic switch
    {
        0 => "2D",
        1 => "Function",
        2 => "Color map",
        5 => "Normal map",
        8 => "Specular map",
        11 => "Water",
        _ => $"Semantic {Semantic}"
    };
}

public readonly record struct WaWMaterialConstant(uint NameHash, string Name, Vector4 Value);
public readonly record struct WaWMaterialStateWords(uint Word0, uint Word1);
public readonly record struct WaWMaterialState(uint Pointer, WaWMaterialStateWords? Words);

/// <summary>Verified PS3 material tables from a standalone or embedded material body.</summary>
public sealed class WaWMaterialDetails
{
    internal WaWMaterialDetails(int offset, int endOffset, uint namePointer, string? name, uint techniqueSetPointer, WaWTechSet? techniqueSet,
        WaWMaterialTable<WaWMaterialTexture> textures, WaWMaterialTable<WaWMaterialConstant> constants,
        WaWMaterialTable<WaWMaterialState> states)
    {
        Offset = offset;
        EndOffset = endOffset;
        NamePointer = namePointer;
        Name = name;
        TechniqueSetPointer = techniqueSetPointer;
        TechniqueSet = techniqueSet;
        Textures = textures;
        Constants = constants;
        States = states;
    }

    public int Offset { get; }
    public int EndOffset { get; }
    internal uint NamePointer { get; }
    public string? Name { get; internal set; }
    public uint TechniqueSetPointer { get; }
    public WaWTechSet? TechniqueSet { get; internal set; }
    public string? TechniqueSetName { get; internal set; }
    public WaWMaterialTable<WaWMaterialTexture> Textures { get; internal set; }
    public WaWMaterialTable<WaWMaterialConstant> Constants { get; internal set; }
    public WaWMaterialTable<WaWMaterialState> States { get; internal set; }
}
