namespace FastFileLib;

/// <summary>Weapon definition names used to assemble animation previews.</summary>
public sealed record WaWWeaponPreview(IReadOnlyList<string> Animations, string? Hands,
    IReadOnlyList<string> ViewModels, IReadOnlyList<string> WorldModels)
{
    public IReadOnlyList<(string Name, WaWModel Model)> EmbeddedModels { get; init; } = [];
}

internal sealed record WaWWeaponPreviewReferences(WaWMenuText DisplayName, (uint Pointer, string? Name)[] Animations,
    (uint Pointer, WaWModel? Model)[] ViewAndHandModels, (uint Pointer, WaWModel? Model)[] WorldModels);
