using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWXAnimModelSource
{
    internal sealed record Model(string Name, WaWModel Asset, WaWModelBone[] Bones);

    public string Path { get; }
    public byte[] Zone { get; }
    public Model[] Models { get; }
    public IReadOnlyList<WaWAssetRange> Ranges { get; }
    public (string Name, WaWWeaponPreview Definition)[] Weapons { get; }

    public WaWXAnimModelSource(string path, byte[] zone, IReadOnlyList<WaWAssetRange> ranges)
    {
        Path = path;
        Zone = zone;
        Ranges = ranges.Where(a => a.Animation != null || a.Sound != null || a.Effect != null ||
            a.Material != null || a.WeaponPreview != null).ToArray();
        Weapons = ranges.Where(asset => asset.WeaponPreview != null)
            .Select(asset => (asset.Name?.TrimStart(',') ?? $"{path} @ 0x{asset.StartOffset:X}", asset.WeaponPreview!)).ToArray();
        Models = WaWZoneAssetList.TryReadScriptStrings(zone, false, out _, out _, out var strings)
            ? ranges.Where(asset => asset.Model != null)
                .Select(asset => (Name: asset.Name ?? $"XModel at 0x{asset.StartOffset:X}", Model: asset.Model!))
                .Concat(Weapons.SelectMany(weapon => weapon.Definition.EmbeddedModels))
                .DistinctBy(binding => binding.Model)
                .Select(binding => new Model(binding.Name, binding.Model, binding.Model.ReadBones(zone, strings))).ToArray()
            : [];
    }

    public static (WaWXAnimModelSource? Source, string? Error) TryRead(string path)
    {
        try
        {
            var (zone, error) = WaWDependencyFiles.TryReadPs3Zone(path);
            if (zone == null)
                return (null, error);
            var ranges = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges;
            return (new WaWXAnimModelSource(path, zone, ranges), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            return (null, ex.Message);
        }
    }
}
