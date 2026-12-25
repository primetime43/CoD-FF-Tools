using FastFileLib.GameDefinitions;

namespace FastFileLib;

public readonly record struct WaWAssetKey(CoD5AssetTypePS3 Type, string Name);

public readonly record struct WaWAssetDependency(WaWAssetKey Target, int SourceAssetIndex, int SourceOffset,
    string SourceName);

internal readonly record struct WaWNamedAsset(CoD5AssetTypePS3 Type, WaWMenuText Name, bool Lookup);

/// <summary>Named dependencies and definitions found in verified PS3 asset ranges.</summary>
public sealed class WaWAssetDependencies
{
    private static readonly IEqualityComparer<WaWAssetKey> KeyComparer =
        EqualityComparer<WaWAssetKey>.Create(
            (left, right) => left.Type == right.Type && StringComparer.OrdinalIgnoreCase.Equals(left.Name, right.Name),
            key => HashCode.Combine(key.Type, StringComparer.OrdinalIgnoreCase.GetHashCode(key.Name)));

    private readonly HashSet<WaWAssetKey> _definitions = new(KeyComparer);
    public IReadOnlyList<WaWAssetDependency> ExternalReferences { get; private set; } = [];

    public bool Defines(WaWAssetKey key) => _definitions.Contains(key);
    internal IEnumerable<WaWAssetKey> Definitions => _definitions;
    internal bool ReferencesExternal(int sourceOffset, WaWAssetKey key) =>
        ExternalReferences.Any(d => d.SourceOffset == sourceOffset && KeyComparer.Equals(d.Target, key));

    public static WaWAssetDependencies Read(WaWStringReferences zone, bool collectReferences = true)
    {
        var result = new WaWAssetDependencies();
        var references = new List<WaWAssetDependency>();

        for (int index = 0; index < zone.AssetRanges.Count; index++)
        {
            var asset = zone.AssetRanges[index];
            var type = (CoD5AssetTypePS3)asset.TypeId;
            string source = asset.Name?.TrimStart(',') is { Length: > 0 } ownerName ? ownerName : type.ToString();
            var targets = new HashSet<WaWAssetKey>(KeyComparer);
            if (type != CoD5AssetTypePS3.menu || asset.MenuList == null)
                ReadNamedAsset(type, asset.Name);

            if (asset.MenuList is { } list)
            {
                foreach (var slot in list.Slots)
                {
                    if (slot.Menu is not { } menu || menu.StartOffset < asset.StartOffset || menu.StartOffset >= asset.EndOffset)
                        continue;

                    ReadNamedAsset(CoD5AssetTypePS3.menu, zone.ReadMenuText(menu.Name));
                }
            }
            if (asset.NamedAssets is { } names)
            {
                foreach (var name in names)
                {
                    string? value = zone.ReadMenuText(name.Name);
                    if (name.Lookup)
                        Reference(name.Type, value);
                    else
                        ReadNamedAsset(name.Type, value);
                }
            }
            // Packed weapon slots can reuse a name or wrapper loaded by a different asset.
            // Keep the actual consumer in the graph when a link is reassigned.
            if (collectReferences && asset.WeaponPreview is { } weapon)
                foreach (var link in weapon.Links())
                    Reference(link.Type, link.Name);
            if (asset.PrimaryLights is { } lights)
                foreach (var light in lights)
                    Reference(CoD5AssetTypePS3.lightdef, light.DefinitionName);
            if (collectReferences && asset.ImpactEffects is { } impactEffects)
                foreach (var slot in impactEffects.Rows.SelectMany(row => row.Slots))
                    if (slot.EffectName?.StartsWith(',') == true)
                        Reference(CoD5AssetTypePS3.fx, slot.EffectName);
            if (collectReferences && asset.MaterialDetails is { } materials)
                foreach (var material in materials)
                {
                    if (material.TechniqueSetName?.StartsWith(',') == true)
                        Reference(CoD5AssetTypePS3.techset, material.TechniqueSetName);
                    foreach (var texture in material.Textures.Entries)
                        if (texture.ImageName?.StartsWith(',') == true)
                            Reference(CoD5AssetTypePS3.image, texture.ImageName);
                }

            foreach (var target in targets)
                references.Add(new WaWAssetDependency(target, index, asset.StartOffset, source));

            void ReadNamedAsset(CoD5AssetTypePS3 namedType, string? name)
            {
                if (string.IsNullOrEmpty(name))
                    return;
                if (name[0] == ',' && namedType is not (CoD5AssetTypePS3.localize or CoD5AssetTypePS3.rawfile))
                    Reference(namedType, name);
                else
                    result._definitions.Add(new WaWAssetKey(namedType, name));
            }

            void Reference(CoD5AssetTypePS3 targetType, string? name)
            {
                if (collectReferences && name?.TrimStart(',') is { Length: > 0 } target)
                    targets.Add(new WaWAssetKey(targetType, target));
            }
        }

        result.ExternalReferences = references.Where(reference => !result.Defines(reference.Target)).ToArray();
        return result;
    }
}
