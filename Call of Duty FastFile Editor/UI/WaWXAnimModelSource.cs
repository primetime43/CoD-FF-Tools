using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWXAnimModelSource
{
    internal sealed record Model(string Name, WaWModel Asset, WaWModelBone[] Bones);

    public IReadOnlyDictionary<int, FastFileLib.Iw4.Iw4ModelGeometry>? Iw4Models { get; }
    public string Path { get; }
    public Platform Target { get; }
    public string Filter => Target switch
    {
        Platform.PS3 => "WaW PS3 FastFiles and zones|*.ff;*.zone",
        Platform.Xbox360 => "WaW Xbox 360 FastFiles|*.ff",
        _ => $"WaW {Target} FastFiles|*.ff"
    };
    public byte[] Zone { get; }
    public Model[] Models { get; }
    public WaWMaterialEditor? MaterialAssignments { get; private init; }
    private readonly Dictionary<string, WaWMaterialDetails> _materials = new(StringComparer.OrdinalIgnoreCase);
    public WaWMaterialDetails? FindMaterial(string name) => _materials.GetValueOrDefault(name);
    public IReadOnlyList<WaWAssetRange> Ranges { get; }
    public (string Name, WaWWeaponPreview Definition)[] Weapons { get; }

    public WaWXAnimModelSource(string path, byte[] zone, IReadOnlyList<WaWAssetRange> ranges, Platform target = Platform.PS3,
        IReadOnlyDictionary<int, FastFileLib.Iw4.Iw4ModelGeometry>? iw4Models = null)
    {
        Path = path;
        Target = target;
        Zone = zone;
        Ranges = ranges.Where(a => a.Animation != null || a.Sound != null || a.Effect != null ||
            a.Material != null || a.WeaponPreview != null).ToArray();
        // Keep embedded materials available without retaining all their map owners.
        if (target is Platform.PC or Platform.Wii)
            foreach (var material in ranges.SelectMany(a => a.MaterialDetails ?? []))
                if (material.Name is { Length: > 0 } name && name[0] != ',')
                    _materials.TryAdd(name, material);
        Weapons = ranges.Where(asset => asset.WeaponPreview != null)
            .Select(asset => (asset.Name?.TrimStart(',') ?? $"{path} @ 0x{asset.StartOffset:X}", asset.WeaponPreview!)).ToArray();
        Iw4Models = iw4Models;
        Models = iw4Models == null && ZoneAssetPool.TryReadScriptStrings(zone, GameVersion.WaW, Target == Platform.Xbox360,
            Target == Platform.PC, Target == Platform.Wii, out _, out _, out var strings)
            ? ranges.Where(asset => asset.Model != null)
                .Select(asset => (Name: asset.Name ?? $"XModel at 0x{asset.StartOffset:X}", Model: asset.Model!))
                .Concat(Weapons.SelectMany(weapon => weapon.Definition.EmbeddedModels))
                .DistinctBy(binding => binding.Model)
                .Select(binding => new Model(binding.Name, binding.Model, binding.Model.ReadBones(zone, strings))).ToArray()
            : [];
    }

    public static (WaWXAnimModelSource? Source, string? Error) TryRead(string path, Platform target) =>
        ReadSource(path, target, null);

    internal static (WaWXAnimModelSource? Source, string? Error) ReadSource(string path, Platform target, string? reference)
    {
        try
        {
            var (zone, error) = WaWDependencyFiles.TryReadZone(path, target);
            if (zone == null)
                return (null, error);
            IReadOnlyList<WaWAssetRange> ranges;
            WaWMaterialEditor? assignments = null;
            if (target is Platform.PC or Platform.Wii)
                ranges = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, target);
            else if (target == Platform.Xbox360)
            {
                var catalog = ZoneAssetCatalog.ReadVerifiedWaWXbox360(zone, out var walk);
                ranges = walk.AssetRanges;
                if (catalog.MaterialLinks.Count > 0)
                    assignments = new WaWMaterialEditor(catalog, ranges);
            }
            else
                ranges = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges;
            if (ranges.Count == 0) return (null, "No verified asset ranges in this file.");
            // Skip skeleton and material indexing when this file cannot supply the requested clip.
            if (reference != null && WaWXAnim.FindDefinition(reference, ranges) == null)
                return (null, $"No unique local definition for {reference[1..]} in {System.IO.Path.GetFileName(path)}.");
            return (new WaWXAnimModelSource(path, zone, ranges, target) { MaterialAssignments = assignments }, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            return (null, ex.Message);
        }
    }
}
