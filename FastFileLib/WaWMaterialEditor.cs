using System.Buffers.Binary;
using System.Numerics;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

public sealed record WaWMaterialEdit(WaWZoneValidation Structure, WaWStringReferences References, int Offset, int Size)
{
    public byte[] OriginalBytes { get; init; } = [];
    public string? MaterialName { get; init; }
    public string? ConstantName { get; init; }
    public string? OriginalTarget { get; init; }
    public string? NewTarget { get; init; }
}

/// <summary>Fixed-size changes to verified PS3 material settings, links, samplers and constants.</summary>
public sealed class WaWMaterialEditor
{
    private readonly IReadOnlyList<WaWMaterialLink> _links;
    private readonly Dictionary<int, WaWMaterialDetails> _materials;
    private readonly HashSet<uint> _referenced;
    private readonly HashSet<int> _sharedValues;
    public IReadOnlyList<WaWAssetRange> Assets { get; }

    public WaWMaterialEditor(WaWZoneValidation structure, IReadOnlyList<WaWAssetRange> assets)
    {
        Assets = assets;
        _links = structure.MaterialLinks;
        _materials = assets.SelectMany(a => a.MaterialDetails ?? []).ToDictionary(m => m.Offset);
        _referenced = _links.Where(l => l.IsPacked).Select(l => l.Pointer).ToHashSet();
        _sharedValues = SharedValues(_materials.Values);
    }

    internal static HashSet<int> SharedValues(IEnumerable<WaWMaterialDetails> materials) =>
        materials.SelectMany(m => m.Constants.Entries.Select(c => c.ValueOffset)
            .Concat(m.Textures.Entries.Select(t => t.SamplerOffset))).GroupBy(offset => offset)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();

    public bool CanEditSampler(WaWMaterialDetails material, WaWMaterialTexture texture) =>
        CanEditSampler(material, texture, _sharedValues);

    internal static bool CanEditSampler(WaWMaterialDetails material, WaWMaterialTexture texture, HashSet<int> shared) =>
        material.Name is { Length: > 0 } name && name[0] != ',' && material.Textures.Pointer == uint.MaxValue &&
        !texture.IsWater && texture.SamplerOffset >= material.Offset && texture.SamplerOffset < material.EndOffset &&
        !shared.Contains(texture.SamplerOffset) && Enum.IsDefined(texture.Sampling.Filter) &&
        Enum.IsDefined(texture.Sampling.MipFilter) && material.Textures.Entries.Contains(texture);

    public static WaWMaterialEdit SetSampler(byte[] zone, WaWMaterialDetails material,
        WaWMaterialTexture texture, WaWSamplerState sampler)
    {
        if (!Enum.IsDefined(sampler.Filter) || !Enum.IsDefined(sampler.MipFilter))
            throw new InvalidDataException("Select a supported texture and mip filter.");
        var before = Verify(zone);
        var editor = new WaWMaterialEditor(before.Structure, before.References.AssetRanges);
        if (!editor._materials.TryGetValue(material.Offset, out var current) || current.Name != material.Name ||
            !current.Textures.Entries.Any(t => Matches(t, texture.Sampler) && editor.CanEditSampler(current, t)))
            throw new InvalidDataException("This sampler is shared, unsupported or has changed. Reopen the material.");
        byte[] staged = (byte[])zone.Clone();
        staged[texture.SamplerOffset] = sampler.Value;
        var after = Verify(staged);
        if (!after.References.AssetRanges.SelectMany(a => a.MaterialDetails ?? [])
            .Any(m => m.Offset == material.Offset && m.Textures.Entries.Any(t => Matches(t, sampler.Value))))
            throw new InvalidDataException("The staged sampler could not be verified.");
        return Commit(zone, staged, after, texture.SamplerOffset, 1) with { MaterialName = material.Name };

        bool Matches(WaWMaterialTexture t, byte value) => t.SamplerOffset == texture.SamplerOffset &&
            t.NameHash == texture.NameHash && t.ResourcePointer == texture.ResourcePointer &&
            t.Semantic == texture.Semantic && t.Sampler == value;
    }

    public IEnumerable<WaWMaterialLink> Assignments(int materialOffset) =>
        _links.Where(l => l.MaterialOffset == materialOffset && l.FieldOffset >= 0);

    public string? ReadOnlyReason(WaWMaterialLink link)
    {
        if (!link.IsPacked) return "Inline definition";
        if (_referenced.Contains(link.Address)) return "Shared pointer slot";
        if ((CoD5AssetTypePS3)Assets[link.AssetIndex].TypeId == CoD5AssetTypePS3.font)
            return "Font atlas";
        if (!_materials.TryGetValue(link.MaterialOffset, out var material) || !Local(material))
            return "Missing local material or TechSet";
        return null;
    }

    private static bool Local(WaWMaterialDetails material) =>
        !string.IsNullOrEmpty(material.Name) && material.Name[0] != ',' &&
        !string.IsNullOrEmpty(material.TechniqueSetName) &&
        material.Textures.DeclaredCount == material.Textures.Entries.Count;

    public IEnumerable<WaWMaterialDetails> Replacements(WaWMaterialLink selected) =>
        Targets(selected).Select(t => t.Material);

    internal IEnumerable<(WaWMaterialDetails Material, uint Pointer)> Targets(WaWMaterialLink selected)
    {
        if (ReadOnlyReason(selected) != null) yield break;
        var current = _materials[selected.MaterialOffset];
        // Only point directly at previously loaded definitions. A chain through another
        // editable field would make subsequent changes to that field affect this one.
        foreach (var link in _links)
        {
            if (link == selected) yield break;
            if (link.IsPacked || link.Address == 0 || link.MaterialOffset == selected.MaterialOffset ||
                !_materials.TryGetValue(link.MaterialOffset, out var target) || !Local(target))
                continue;
            if (string.Equals(current.TechniqueSetName!.TrimStart(','), target.TechniqueSetName!.TrimStart(','),
                    StringComparison.OrdinalIgnoreCase) &&
                current.Textures.Entries.Select(t => (t.NameHash, t.Semantic))
                    .SequenceEqual(target.Textures.Entries.Select(t => (t.NameHash, t.Semantic))))
                yield return (target, link.Address);
        }
    }

    public bool CanEdit(WaWMaterialDetails material, WaWMaterialConstant constant) =>
        material.Name is { Length: > 0 } name && name[0] != ',' && constant.ValueOffset >= 0 &&
        !_sharedValues.Contains(constant.ValueOffset) && material.Constants.Entries.Contains(constant);

    public static WaWMaterialEdit Reassign(byte[] zone, WaWMaterialLink selected, WaWMaterialDetails target)
    {
        var before = Verify(zone);
        var editor = new WaWMaterialEditor(before.Structure, before.References.AssetRanges);
        var expected = before.Structure.MaterialLinks.ToArray();
        int index = Array.IndexOf(expected, selected);
        if (index < 0)
            throw new InvalidDataException("The selected assignment changed. Reopen the material.");
        var replacement = editor.Targets(selected).FirstOrDefault(t =>
            t.Material.Offset == target.Offset && t.Material.Name == target.Name);
        if (replacement.Pointer == 0)
            throw new InvalidDataException("Select a compatible material loaded earlier in this zone.");

        byte[] staged = (byte[])zone.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(staged.AsSpan(selected.FieldOffset), replacement.Pointer);
        var after = Verify(staged);
        expected[index] = selected with { MaterialOffset = target.Offset, Pointer = replacement.Pointer };
        if (!after.Structure.MaterialLinks.SequenceEqual(expected))
            throw new InvalidDataException("The replacement did not resolve independently of other material links.");
        return Commit(zone, staged, after, selected.FieldOffset, sizeof(uint)) with
        {
            OriginalTarget = editor._materials[selected.MaterialOffset].Name, NewTarget = target.Name
        };
    }

    public static bool CanEditSettings(WaWMaterialDetails material) =>
        material.Name is { Length: > 0 } name && name[0] != ',';

    public static WaWMaterialEdit SetSettings(byte[] zone, WaWMaterialDetails material,
        int sortKey, int rows, int columns)
    {
        if (!CanEditSettings(material) || sortKey is < 0 or > 255 ||
            rows is < 0 or > 255 || columns is < 0 or > 255 || (rows == 0) != (columns == 0))
            throw new InvalidDataException("Use a local material, a sort key from 0 to 255 and atlas dimensions from 1 to 255 or both zero.");
        static (int, int, int) Values(WaWMaterialSettings s) => (s.SortKey, s.AtlasRows, s.AtlasColumns);
        (int, int, int) Read(WaWStringReferences refs)
        {
            var current = refs.AssetRanges.SelectMany(a => a.MaterialDetails ?? [])
                .FirstOrDefault(m => m.Offset == material.Offset && m.Name == material.Name && m.EndOffset == material.EndOffset);
            if (current == null) throw new InvalidDataException("Reopen the material before editing its settings.");
            return Values(current.Settings);
        }
        var requested = (sortKey, rows, columns);
        if (Values(material.Settings) == requested)
            throw new InvalidDataException("Change a setting before applying.");
        if (Read(Verify(zone).References) != Values(material.Settings))
            throw new InvalidDataException("The material settings have changed. Reopen the material.");
        var staged = (byte[])zone.Clone();
        int offset = material.Offset + 5;
        staged[offset] = (byte)sortKey;
        staged[offset + 1] = (byte)rows;
        staged[offset + 2] = (byte)columns;
        var after = Verify(staged);
        if (Read(after.References) != requested)
            throw new InvalidDataException("Could not verify the updated material settings.");
        return Commit(zone, staged, after, offset, 3) with { MaterialName = material.Name };
    }

    public static WaWMaterialEdit SetConstant(byte[] zone, WaWMaterialDetails material,
        WaWMaterialConstant constant, Vector4 value)
    {
        for (int i = 0; i < 4; i++)
            if (!float.IsFinite(value[i])) throw new InvalidDataException("Enter four finite numbers.");
        var before = Verify(zone);
        var editor = new WaWMaterialEditor(before.Structure, before.References.AssetRanges);
        if (!editor._materials.TryGetValue(material.Offset, out var current) || current.Name != material.Name ||
            !editor.CanEdit(current, constant))
            throw new InvalidDataException("This shader constant is shared or has changed. Reopen the material.");

        byte[] staged = (byte[])zone.Clone();
        for (int i = 0; i < 4; i++)
            BinaryPrimitives.WriteSingleBigEndian(staged.AsSpan(constant.ValueOffset + i * 4), value[i]);
        var after = Verify(staged);
        if (!after.References.AssetRanges.SelectMany(a => a.MaterialDetails ?? [])
            .Any(m => m.Offset == material.Offset && m.Constants.Entries.Contains(constant with { Value = value })))
            throw new InvalidDataException("The staged shader constant could not be verified.");
        return Commit(zone, staged, after, constant.ValueOffset, 16) with { MaterialName = material.Name, ConstantName = constant.Name };
    }

    private static (WaWZoneValidation Structure, WaWStringReferences References) Verify(byte[] zone)
    {
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        if (structure.Issues.FirstOrDefault(i => i.Severity != WaWValidationSeverity.Warning) is { } issue)
            throw new InvalidDataException(issue.Message);
        return (structure, references ?? throw new InvalidDataException("A verified WaW PS3 zone is required."));
    }

    private static WaWMaterialEdit Commit(byte[] zone, byte[] staged,
        (WaWZoneValidation Structure, WaWStringReferences References) verified, int offset, int size)
    {
        var result = new WaWMaterialEdit(verified.Structure, verified.References, offset, size)
            { OriginalBytes = zone.AsSpan(offset, size).ToArray() };
        staged.AsSpan(offset, size).CopyTo(zone.AsSpan(offset));
        return result;
    }
}
