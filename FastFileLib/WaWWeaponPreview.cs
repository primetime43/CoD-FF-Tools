using FastFileLib.GameDefinitions;

namespace FastFileLib;

public sealed record WaWWeaponLink(CoD5AssetTypePS3 Type, string Slot, string Name, int? HeaderOffset,
    WaWMaterialDetails? Material = null);

/// <summary>Weapon definition names used to assemble animation previews.</summary>
public sealed record WaWWeaponPreview(IReadOnlyList<string> Animations, string? Hands,
    IReadOnlyList<string> ViewModels, IReadOnlyList<string> WorldModels)
{
    public IReadOnlyList<(string Name, WaWModel Model)> EmbeddedModels { get; init; } = [];
    /// <summary>Names by header-relative byte offset, preserving sparse slots and repeated bindings.</summary>
    public IReadOnlyDictionary<int, string> FieldNames { get; init; } = new Dictionary<int, string>();
    /// <summary>Non-null string slots that resolve to the empty string, including shared strings.</summary>
    public IReadOnlySet<int> EmptyStringOffsets { get; init; } = new HashSet<int>();
    internal IReadOnlyDictionary<int, WaWWeaponAddress> Addresses { get; init; } = new Dictionary<int, WaWWeaponAddress>();
    public int? InlineTextOffset(int field) =>
        Addresses.TryGetValue(field, out var address) && address.InlineText >= 0 ? address.InlineText : null;
    public IReadOnlyList<WaWWeaponAccuracyCurve> Accuracy { get; init; } = [];
    public IReadOnlyList<WaWFlameTable> FlameTables { get; init; } = [];
    public IReadOnlyDictionary<int, string> BounceSounds { get; init; } = new Dictionary<int, string>();
    public int BounceOffset { get; init; } = -1;
    internal IReadOnlyDictionary<int, WaWWeaponAddress> TableSounds { get; init; } = new Dictionary<int, WaWWeaponAddress>();
    public IReadOnlyDictionary<int, WaWModelMaterial> Materials { get; init; } = new Dictionary<int, WaWModelMaterial>();

    // Preserve the slot even when several fields refer to the same asset.
    public IEnumerable<WaWWeaponLink> Links()
    {
        foreach (var (offset, value) in FieldNames.OrderBy(pair => pair.Key))
        {
            CoD5AssetTypePS3? kind = offset switch
            {
                >= 0xC and <= 0x4C or >= 0x384 and <= 0x3D4 or 0x680 => CoD5AssetTypePS3.xmodel,
                >= 0x50 and < 0xDC => CoD5AssetTypePS3.xanim,
                0x274 or 0x278 or 0x27C or 0x638 => CoD5AssetTypePS3.weapon,
                >= 0x184 and < 0x270 or >= 0x694 and <= 0x6A0 or 0x7DC => CoD5AssetTypePS3.sound,
                0x17C or 0x180 or >= 0x28C and <= 0x298 or 0x688 or 0x690 or 0x7BC or 0x7D8
                    or 0x9A4 or 0x9A8 => CoD5AssetTypePS3.fx,
                _ when Materials.ContainsKey(offset) => CoD5AssetTypePS3.material,
                _ => null
            };
            if (kind.HasValue && value.TrimStart(',') is { Length: > 0 } name)
                yield return new(kind.Value, WaWWeaponDefinition.Field(offset).Name, name, offset,
                    Materials.GetValueOrDefault(offset).Details);
        }
        foreach (var (slot, sound) in BounceSounds)
            yield return new(CoD5AssetTypePS3.sound, $"Bounce [{slot}]", sound.TrimStart(','), null);
        foreach (var flame in FlameTables)
        {
            string prefix = flame.FirstPerson ? "First person" : "Third person";
            foreach (var (slot, material) in flame.Materials)
                if (material.Name is { Length: > 0 } name)
                    yield return new(CoD5AssetTypePS3.material, $"{prefix} · {WaWFlameTable.MaterialSlots[slot]}",
                        name.TrimStart(','), null, material.Details);
            foreach (var (slot, sound) in flame.Sounds)
                yield return new(CoD5AssetTypePS3.sound, $"{prefix} · {WaWFlameTable.SoundSlots[slot]}",
                    sound.TrimStart(','), null);
        }
    }
}

// Pointer is the address another slot can reuse. Only private XStrings can be rewritten in place.
internal readonly record struct WaWWeaponAddress(uint Pointer, int InlineText = -1, uint NestedName = 0);

internal sealed class WaWWeaponPreviewReferences(int header)
{
    public int Header { get; } = header;
    public Dictionary<int, WaWWeaponAddress> Addresses { get; } = [];
    public Dictionary<int, WaWMenuText> Strings { get; } = [];
    public Dictionary<int, (uint Pointer, WaWModel? Model)> Models { get; } = [];
    public Dictionary<int, WaWModelMaterial> Materials { get; } = [];
    public Dictionary<int, WaWEffectIdentity?> Effects { get; } = [];
    public Dictionary<int, WaWWeaponPreviewReferences> Tables { get; } = [];
    public Dictionary<int, int> KnotOffsets { get; } = [];
}
