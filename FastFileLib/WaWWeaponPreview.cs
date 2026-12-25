namespace FastFileLib;

/// <summary>Weapon definition names used to assemble animation previews.</summary>
public sealed record WaWWeaponPreview(IReadOnlyList<string> Animations, string? Hands,
    IReadOnlyList<string> ViewModels, IReadOnlyList<string> WorldModels)
{
    public IReadOnlyList<(string Name, WaWModel Model)> EmbeddedModels { get; init; } = [];
    /// <summary>Names by header-relative byte offset, preserving sparse slots and repeated bindings.</summary>
    public IReadOnlyDictionary<int, string> FieldNames { get; init; } = new Dictionary<int, string>();
}

internal sealed class WaWWeaponPreviewReferences(int header)
{
    public int Header { get; } = header;
    public Dictionary<int, WaWMenuText> Strings { get; } = [];
    public Dictionary<int, (uint Pointer, WaWModel? Model)> Models { get; } = [];
    public Dictionary<int, WaWModelMaterial> Materials { get; } = [];
    public Dictionary<int, WaWEffectIdentity?> Effects { get; } = [];
}
