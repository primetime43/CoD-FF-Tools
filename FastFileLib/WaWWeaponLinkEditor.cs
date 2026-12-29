using System.Buffers.Binary;
using System.Text;
using TypeId = FastFileLib.GameDefinitions.CoD5AssetTypePS3;

namespace FastFileLib;

/// <summary>Binding choices for populated WeaponDef links and the PS3 link writer.</summary>
public static class WaWWeaponLinkEditor
{
    private readonly record struct Target(string Name, uint Address, int Header, int Offset);

    // Match model roles and mounted stances. Animation, sound and FX slots each have
    // their own representation, even when the names happen to be identical.
    internal static int Role(TypeId type, int offset) => type switch
    {
        TypeId.xmodel when offset < 0x4C => 0xC,
        TypeId.xmodel when offset is >= 0x384 and < 0x3C4 => 0x384,
        TypeId.xmodel or TypeId.weapon => offset,
        _ => 0
    };

    public static IReadOnlyDictionary<int, string[]> Choices(byte[] zone, WaWAssetRange weapon,
        IReadOnlyList<WaWAssetRange> ranges) =>
        Targets(zone, weapon, ranges).ToDictionary(pair => pair.Key,
            pair => pair.Value.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray());

    internal static Dictionary<int, Dictionary<string, uint>> Targets(byte[] zone, WaWAssetRange weapon,
        IReadOnlyList<WaWAssetRange> ranges)
    {
        var result = new Dictionary<int, Dictionary<string, uint>>();
        var platform = weapon.WeaponPlatform;
        bool fixedLayout = platform is Platform.PC or Platform.Wii or Platform.Xbox360;
        if (fixedLayout ? weapon.WeaponPreview == null || !WaWWeaponDefinition.IsLocal(weapon.Name)
            : !WaWWeaponDefinition.CanEdit(weapon)) return result;
        var groups = new Dictionary<(TypeId, int), List<Target>>();
        foreach (var range in ranges)
        {
            if (range.WeaponPlatform != platform || range.WeaponPreview is not { } preview ||
                fixedLayout && range.StartOffset > weapon.StartOffset ||
                fixedLayout && !WaWWeaponDefinition.IsLocal(range.Name)) continue;
            // Only advertise a local definition directly if the game classifies it as an alternate.
            // Other alternate and mounted names come from real bindings in the same role.
            if (WaWWeaponDefinition.CanEdit(range) &&
                WaWWeaponDefinition.Field(0x154).ReadBits(WaWWeaponDefinition.Header(zone, range)) == 3)
                Add(TypeId.weapon, 0x638, 0, range.Name!);
            foreach (var link in preview.Links())
                if (link.HeaderOffset is int offset && link.Type != TypeId.material)
                    Add(link.Type, Role(link.Type, offset), offset, link.Name);

            void Add(TypeId type, int role, int offset, string name)
            {
                if (!preview.Addresses.TryGetValue(offset, out var address) || address.Pointer == 0 ||
                    type == TypeId.weapon && preview.FieldNames.GetValueOrDefault(offset) != name) return;
                if (!groups.TryGetValue((type, role), out var list))
                    groups[(type, role)] = list = [];
                list.Add(new(name, address.Pointer, range.StartOffset, offset));
            }
        }

        var header = WaWWeaponDefinition.Header(zone, weapon);
        foreach (var link in weapon.WeaponPreview!.Links())
        {
            if (link.HeaderOffset is not int offset ||
                !weapon.WeaponPreview.Addresses.TryGetValue(offset, out var storage) ||
                !groups.TryGetValue((link.Type, Role(link.Type, offset)), out var targets)) continue;
            uint word = platform == Platform.PC ? BinaryPrimitives.ReadUInt32LittleEndian(header[offset..])
                : BinaryPrimitives.ReadUInt32BigEndian(header[offset..]);
            if (fixedLayout && word >= uint.MaxValue - 1) continue;
            bool inline = word == uint.MaxValue;
            if (inline && (storage.NestedName != 0 || storage.InlineText < 0 || weapon.WeaponPreview.FieldNames[offset] != link.Name))
                continue;
            if (!inline && (word == 0 || word != storage.Pointer)) continue;

            var options = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var target in targets)
            {
                if (target.Name.Equals(link.Name, StringComparison.OrdinalIgnoreCase) ||
                    link.Type == TypeId.weapon && target.Name.Equals(weapon.Name, StringComparison.OrdinalIgnoreCase))
                    continue;
                // A direct name is copied verbatim. A packed link must already have
                // been loaded at this point in the WeaponDef read order.
                bool loaded = target.Header < weapon.StartOffset ||
                    target.Header == weapon.StartOffset && target.Offset < offset;
                if (inline ? target.Name.Length != link.Name.Length : !loaded) continue;
                options.TryAdd(target.Name, target.Address);
            }
            if (options.Count > 0) result[offset] = options;
        }
        return result;
    }

    /// <summary>Validate a mixed batch against the actual zone before publishing any bytes.</summary>
    public static WaWStringReferences Apply(byte[] zone, WaWAssetRange weapon, IReadOnlyDictionary<int, string> changes,
        IReadOnlyDictionary<int, WaWWeaponProvider>? providers = null)
        => Apply(zone, weapon, changes, providers, null, out _);

    public static WaWStringReferences Apply(byte[] zone, WaWAssetRange weapon, IReadOnlyDictionary<int, string> changes,
        IReadOnlyDictionary<int, WaWWeaponProvider>? providers, WaWWeaponTableEditor? tables, out WaWZoneValidation structure)
    {
        if (!WaWWeaponDefinition.CanEdit(weapon))
            throw new InvalidDataException("Select a local PS3 weapon definition to reassign links.");
        var before = ReadVerified(zone, out var originalStructure);
        var current = before.AssetRanges.FirstOrDefault(r => r.PoolOffset == weapon.PoolOffset);
        if (!WaWWeaponDefinition.CanEdit(current) || current.StartOffset != weapon.StartOffset ||
            current.EndOffset != weapon.EndOffset || current.Name != weapon.Name ||
            weapon.WeaponPreview!.FieldNames.Any(pair =>
                current.WeaponPreview!.FieldNames.GetValueOrDefault(pair.Key) != pair.Value))
            throw new InvalidDataException("The weapon definition has changed. Reopen it before reassigning links.");

        var options = Targets(zone, current, before.AssetRanges);
        var staged = (byte[])zone.Clone();
        var scalars = new Dictionary<int, string>();
        var expected = new Dictionary<int, string>();
        tables?.Stage(staged, current, before.AssetRanges, originalStructure, expected);
        var external = new Dictionary<int, WaWAssetKey>();
        if (providers is { Count: > 0 })
        {
            var local = WaWAssetDependencies.Read(before, collectReferences: false);
            foreach (var (offset, provider) in providers)
            {
                var link = current.WeaponPreview!.Links().FirstOrDefault(l => l.HeaderOffset == offset);
                if (link == null || !changes.TryGetValue(offset, out var name) ||
                    !provider.Candidates(current, link, local).Contains(name, StringComparer.Ordinal))
                    throw new InvalidDataException($"Invalid companion target for weapon field +0x{offset:X}.");
                external.Add(offset, new(link.Type, name));
            }
        }
        foreach (var (offset, name) in changes)
        {
            uint address = 0;
            if (!external.ContainsKey(offset))
            {
                if (!options.TryGetValue(offset, out var choices))
                {
                    scalars.Add(offset, name);
                    continue;
                }
                if (!choices.TryGetValue(name, out address))
                    throw new InvalidDataException($"No compatible target '{name}' for {WaWWeaponDefinition.Field(offset).Name}.");
            }
            var storage = current.WeaponPreview!.Addresses[offset];
            if (storage.InlineText >= 0)
            {
                if (staged.AsSpan(storage.InlineText).IndexOf((byte)0) != name.Length)
                    throw new InvalidDataException($"The replacement must fit the name at +0x{offset:X} exactly.");
                Encoding.Latin1.GetBytes(name, staged.AsSpan(storage.InlineText, name.Length));
            }
            else
                BinaryPrimitives.WriteUInt32BigEndian(staged.AsSpan(current.StartOffset + offset), address);
            expected.Add(offset, name);
        }
        WaWWeaponDefinition.Apply(staged, current, scalars);
        var after = ReadVerified(staged, out structure);
        CheckLinks(after, current.PoolOffset, expected);
        if (external.Count > 0)
        {
            var dependencies = WaWAssetDependencies.Read(after);
            foreach (var key in external.Values)
                if (!dependencies.ReferencesExternal(current.StartOffset, key))
                    throw new InvalidDataException($"The edited weapon did not reference external {key.Type} '{key.Name}'.");
        }
        if (before.AssetRanges.Count != after.AssetRanges.Count)
            throw new InvalidDataException("Reassignment changed the number of assets.");
        for (int i = 0; i < before.AssetRanges.Count; i++)
        {
            var original = before.AssetRanges[i];
            if (original.WeaponPreview is not { } preview) continue;
            var updated = after.AssetRanges[i];
            if (updated.WeaponPreview == null || updated.StartOffset != original.StartOffset ||
                updated.EndOffset != original.EndOffset || updated.Name != original.Name ||
                preview.FieldNames.Any(pair => (original.PoolOffset != current.PoolOffset || !expected.ContainsKey(pair.Key)) &&
                    updated.WeaponPreview.FieldNames.GetValueOrDefault(pair.Key) != pair.Value))
                throw new InvalidDataException($"A shared field in '{original.Name}' would also change.");
            tables?.Verify(original, updated);
        }
        staged.AsSpan(current.StartOffset, current.EndOffset - current.StartOffset).CopyTo(zone.AsSpan(current.StartOffset));
        // Shared child allocations may have been loaded by an earlier weapon.
        if (tables != null)
            foreach (var field in tables.Modified)
                staged.AsSpan(field.WriteOffset, field.Size).CopyTo(zone.AsSpan(field.WriteOffset));
        return after;
    }

    internal static WaWStringReferences ReadVerified(byte[] zone)
        => ReadVerified(zone, out _);

    private static WaWStringReferences ReadVerified(byte[] zone, out WaWZoneValidation structure)
    {
        structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        if (structure.Issues.FirstOrDefault(i => i.Severity != WaWValidationSeverity.Warning) is { } issue)
            throw new InvalidDataException(issue.Message);
        return references ?? throw new InvalidDataException("A fully verified WaW PS3 zone is required.");
    }

    internal static void CheckLinks(WaWStringReferences references, int poolOffset, IReadOnlyDictionary<int, string> expected)
    {
        var weapon = references.AssetRanges.FirstOrDefault(r => r.PoolOffset == poolOffset);
        foreach (var (offset, name) in expected)
            if (weapon.WeaponPreview?.FieldNames.GetValueOrDefault(offset)?.TrimStart(',') != name)
                throw new InvalidDataException($"Weapon at pool 0x{poolOffset:X}, field +0x{offset:X} did not resolve to '{name}'.");
    }
}
