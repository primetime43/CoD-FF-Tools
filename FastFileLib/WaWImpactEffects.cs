namespace FastFileLib;

/// <summary>A PS3 impact table's verified pointer rows, in serialized order.</summary>
public sealed record WaWImpactEffects(IReadOnlyList<WaWImpactEffectRow> Rows)
{
    public uint NamePointer { get; init; }
    public string NameStorage => NamePointer switch
    {
        0 => "null",
        uint.MaxValue => "inline",
        _ => "shared"
    };

    public const int RowCount = 16;
    public const int SurfaceCount = 31;
    public const int FleshSlotCount = 4;
    public const int SlotsPerRow = SurfaceCount + FleshSlotCount;

    private static readonly string[] SurfaceNames =
    [
        "Default", "Bark", "Brick", "Carpet", "Cloth", "Concrete", "Dirt", "Flesh", "Foliage", "Glass",
        "Grass", "Gravel", "Ice", "Metal", "Mud", "Paper", "Plaster", "Rock", "Sand", "Snow", "Water",
        "Wood", "Asphalt", "Ceramic", "Plastic", "Rubber", "Cushion", "Fruit", "Painted metal", "Player", "Tall grass"
    ];

    public static string SlotLabel(int slot) => slot < SurfaceCount ? SurfaceNames[slot] : $"Flesh variant {slot - SurfaceCount}";
}

public sealed record WaWImpactEffectRow(int Index, IReadOnlyList<WaWImpactEffectSlot> Slots);

public readonly record struct WaWImpactEffectSlot(int Offset, uint Pointer, string? EffectName, int? EffectOffset)
{
    internal WaWEffectIdentity? Target { get; init; }
}

internal readonly record struct WaWEffectIdentity(int Offset, WaWMenuText Name);
