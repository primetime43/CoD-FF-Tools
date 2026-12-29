using System.Numerics;

namespace FastFileLib;

public sealed record WaWMaterialTable<T>(uint Pointer, int DeclaredCount, IReadOnlyList<T> Entries);

public readonly record struct WaWMaterialTexture(uint NameHash, byte NameStart, byte NameEnd, byte Sampler,
    byte Semantic, byte MatureContent, uint ResourcePointer, string? ImageName, WaWModelImage? Image)
{
    public Platform NativePlatform { get; init; } = Platform.PS3;
    public bool IsWater => Semantic == 11;
    public int SamplerOffset { get; init; } = -1;
    internal uint ImageNamePointer { get; init; }
    public WaWSamplerState Sampling => new(Sampler);

    public string Role => NativePlatform == Platform.Wii ? Semantic switch
    {
        0 => "2D", 3 when NameHash == 0xA0AB1041 => "Color map", _ => $"Semantic {Semantic}"
    } : Semantic switch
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

/// <summary>FieldOffset is -1 for an asset pool definition. Address is the loaded block 4 slot, if persistent.</summary>
public readonly record struct WaWMaterialLink(int AssetIndex, int FieldOffset, uint Pointer, int MaterialOffset, uint Address)
{
    public bool IsPacked => Pointer is > 0 and < uint.MaxValue - 1;
}

public readonly record struct WaWMaterialConstant(uint NameHash, string Name, Vector4 Value)
{
    public int ValueOffset { get; init; } = -1;

    internal static Vector4 ReadValue(byte[] zone, int offset, bool pc)
    {
        float Component(int i) => BitConverter.UInt32BitsToSingle(FastFileConstants.ReadUInt32(zone, offset + i, pc));
        return new(Component(0), Component(4), Component(8), Component(12));
    }

    public static bool IsFinite(Vector4 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W);
}
public readonly record struct WaWMaterialState(uint Pointer, WaWMaterialStateWords? Words);

/// <summary>Verified WaW material tables from a standalone or embedded material body.</summary>
public sealed class WaWMaterialDetails
{
    internal WaWMaterialDetails(int offset, int endOffset, uint namePointer, string? name, uint techniqueSetPointer, WaWTechSet? techniqueSet,
        WaWMaterialTable<WaWMaterialTexture> textures, WaWMaterialTable<WaWMaterialConstant> constants,
        WaWMaterialTable<WaWMaterialState> states, WaWMaterialSettings settings)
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
        Settings = settings;
    }

    public Platform NativePlatform { get; internal init; } = Platform.PS3;
    public int Offset { get; }
    public WaWMaterialSettings Settings { get; internal set; }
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
