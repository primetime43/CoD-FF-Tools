using TypeId = FastFileLib.GameDefinitions.CoD5AssetTypePS3;

namespace FastFileLib;

/// <summary>Verified companion definitions indexed by weapon role and serialized name width.</summary>
public sealed class WaWWeaponProvider
{
    private readonly Dictionary<(TypeId Type, int Role, int Length), SortedSet<string>> _names = [];
    public string SourcePath { get; }

    public static WaWWeaponProvider Load(string path)
    {
        path = Path.GetFullPath(path);
        var (zone, references) = WaWPs3Validator.ReadProvider(path);
        return new(path, zone, references);
    }

    private WaWWeaponProvider(string path, byte[] zone, WaWStringReferences references)
    {
        SourcePath = path;
        var definitions = WaWAssetDependencies.Read(references, collectReferences: false);
        foreach (var key in definitions.Definitions)
            if (key.Type is TypeId.sound or TypeId.fx)
                Add(key.Type, 0, key.Name);

        foreach (var range in references.AssetRanges)
        {
            if (!WaWWeaponDefinition.CanEdit(range)) continue;
            if (WaWWeaponDefinition.Field(0x154).ReadBits(WaWWeaponDefinition.Header(zone, range)) == 3)
                Add(TypeId.weapon, 0x638, range.Name!);
            foreach (var link in range.WeaponPreview!.Links())
                if (link.Type is TypeId.xmodel or TypeId.xanim or TypeId.weapon && link.HeaderOffset is int field &&
                    definitions.Defines(new(link.Type, link.Name)))
                    Add(link.Type, WaWWeaponLinkEditor.Role(link.Type, field), link.Name);
        }

        void Add(TypeId type, int role, string name)
        {
            if (name.Length == 0 || name.StartsWith(',') || name.Any(c => char.IsControl(c) || c > 255)) return;
            var key = (type, role, name.Length);
            if (!_names.TryGetValue(key, out var names))
                _names[key] = names = new(StringComparer.OrdinalIgnoreCase);
            names.Add(name);
        }
    }

    public IReadOnlyDictionary<int, string[]> Choices(byte[] zone, WaWAssetRange weapon)
    {
        var references = WaWWeaponLinkEditor.ReadVerified(zone);
        var current = references.AssetRanges.FirstOrDefault(r => r.PoolOffset == weapon.PoolOffset);
        if (!WaWWeaponDefinition.CanEdit(current) || current.Name != weapon.Name)
            throw new InvalidDataException("Select a local PS3 weapon definition.");
        var local = WaWAssetDependencies.Read(references, collectReferences: false);
        var result = new Dictionary<int, string[]>();
        foreach (var link in current.WeaponPreview!.Links())
            if (link.HeaderOffset is int offset && Candidates(current, link, local).ToArray() is { Length: > 0 } names)
                result[offset] = names;
        return result;
    }

    internal IEnumerable<string> Candidates(WaWAssetRange weapon, WaWWeaponLink link, WaWAssetDependencies local)
    {
        if (link.HeaderOffset is not int field ||
            !weapon.WeaponPreview!.Addresses.TryGetValue(field, out var address) || address.InlineText < 0 ||
            link.Type is not (TypeId.fx or TypeId.xmodel) && weapon.WeaponPreview.FieldNames[field] != link.Name ||
            !_names.TryGetValue((link.Type, WaWWeaponLinkEditor.Role(link.Type, field), link.Name.Length), out var names))
            yield break;

        foreach (string name in names)
            if (!name.Equals(link.Name, StringComparison.OrdinalIgnoreCase) &&
                !(link.Type == TypeId.weapon && name.Equals(weapon.Name, StringComparison.OrdinalIgnoreCase)) &&
                !local.Defines(new(link.Type, name)))
                yield return name;
    }

    internal bool Supplies(WaWWeaponLink link) =>
        link.HeaderOffset is int field &&
        _names.TryGetValue((link.Type, WaWWeaponLinkEditor.Role(link.Type, field), link.Name.Length), out var names) &&
        names.Contains(link.Name);
}
