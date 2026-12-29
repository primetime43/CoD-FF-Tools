using FastFileLib.GameDefinitions;

namespace FastFileLib;

public readonly record struct WaWAssetKey(CoD5AssetTypePS3 Type, string Name);

public readonly record struct WaWAssetDependency(WaWAssetKey Target, int SourceAssetIndex, int SourceOffset,
    string SourceName);

internal readonly record struct WaWNamedAsset(CoD5AssetTypePS3 Type, WaWMenuText Name, bool Lookup);

/// <summary>Named dependencies and definitions from verified WaW records. Keys use the PS3 enum as a shared vocabulary.</summary>
public sealed class WaWAssetDependencies
{
    private static readonly IEqualityComparer<WaWAssetKey> KeyComparer =
        EqualityComparer<WaWAssetKey>.Create(
            (left, right) => left.Type == right.Type && StringComparer.OrdinalIgnoreCase.Equals(left.Name, right.Name),
            key => HashCode.Combine(key.Type, StringComparer.OrdinalIgnoreCase.GetHashCode(key.Name)));

    private static readonly Dictionary<uint, CoD5AssetTypePS3> PcTypes = Enum.GetValues<CoD5AssetTypePC>()
        .ToDictionary(t => (uint)t, t => Enum.Parse<CoD5AssetTypePS3>(t.ToString()));

    private readonly HashSet<WaWAssetKey> _definitions = new(KeyComparer);
    public IReadOnlyList<WaWAssetDependency> ExternalReferences { get; private set; } = [];

    public bool Defines(WaWAssetKey key) => _definitions.Contains(key);
    internal IEnumerable<WaWAssetKey> Definitions => _definitions;
    internal bool ReferencesExternal(int sourceOffset, WaWAssetKey key) =>
        ExternalReferences.Any(d => d.SourceOffset == sourceOffset && KeyComparer.Equals(d.Target, key));

    /// <summary>Inspect a decompressed zone whose game and platform were identified by the caller.</summary>
    public static (WaWAssetDependencies Assets, int Verified, uint Declared) ReadZone(byte[] data, Platform platform,
        bool collectReferences = true)
    {
        bool pc = platform == Platform.PC, wii = platform == Platform.Wii, xbox = platform == Platform.Xbox360;
        int header = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, xbox, pc, wii);
        if (data.Length < header) throw new InvalidDataException("Truncated WaW zone header.");
        uint declared = FastFileConstants.ReadUInt32(data, header - 8, pc);
        WaWStringReferences walk;
        if (pc || wii)
        {
            var native = new WaWNativeBlock(data, pc, null) { CollectNames = true };
            walk = native.Read() ?? throw new InvalidDataException(native.Failure ?? "Incomplete native asset walk.");
        }
        else if (xbox)
        {
            walk = WaWStringReferences.ReadXbox(data, null, out string? failure, collectNamedAssets: true);
            if (failure != null) throw new InvalidDataException(failure);
        }
        else if (platform == Platform.PS3)
            walk = WaWStringReferences.Create(data, false, [], collectAssetRanges: true, collectNamedAssets: true);
        else throw new ArgumentOutOfRangeException(nameof(platform));
        if (walk.VerifiedAssetCount == 0 || walk.VerifiedAssetCount > declared)
            throw new InvalidDataException("No verified assets for the dependency graph.");
        return (Read(walk, collectReferences), walk.VerifiedAssetCount, declared);
    }

    public static WaWAssetDependencies Read(WaWStringReferences zone, bool collectReferences = true)
    {
        var result = new WaWAssetDependencies();
        var references = new List<WaWAssetDependency>();

        // A packed slot can refer back to a different asset's inline material name.
        var xboxMaterials = collectReferences && zone.XboxMaterialLinks.Count > 0
            ? zone.XboxMaterialLinks.Where(l => l.IsPacked).ToLookup(l => l.AssetIndex) : null;
        var xboxNames = xboxMaterials == null ? null :
            zone.AssetRanges.SelectMany(a => a.MaterialDetails ?? []).ToDictionary(m => m.Offset, m => m.Name);

        for (int index = 0; index < zone.AssetRanges.Count; index++)
        {
            var asset = zone.AssetRanges[index];
            // Keep native IDs and original pool indices on the ranges. Only keys are normalized.
            var type = zone.UsesPcAssetIds ? PcTypes[asset.TypeId] :
                (CoD5AssetTypePS3)(asset.IsXbox360 ? WaWStringReferences.XboxReaderType(asset.TypeId) : asset.TypeId);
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
                    if (name.Lookup && !collectReferences) continue;
                    string? value = zone.ReadMenuText(name.Name);
                    if (name.Lookup)
                        Reference(name.Type, value);
                    else
                        ReadNamedAsset(name.Type, value);
                }
            }
            if (xboxMaterials != null)
                foreach (var link in xboxMaterials[index])
                    Reference(CoD5AssetTypePS3.material, xboxNames!.GetValueOrDefault(link.MaterialOffset));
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
