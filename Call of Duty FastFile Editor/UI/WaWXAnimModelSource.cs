using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWXAnimModelSource
{
    internal sealed record Model(string Name, WaWModel Asset, WaWModelBone[] Bones);

    public string Path { get; }
    public byte[] Zone { get; }
    public Model[] Models { get; }
    public WaWWeaponPreview[] Weapons { get; }

    public WaWXAnimModelSource(string path, byte[] zone, IReadOnlyList<WaWAssetRange> ranges)
    {
        Path = path;
        Zone = zone;
        Weapons = ranges.Select(asset => asset.WeaponPreview).OfType<WaWWeaponPreview>().ToArray();
        Models = WaWZoneAssetList.TryReadScriptStrings(zone, false, out _, out _, out var strings)
            ? ranges.Where(asset => asset.Model != null)
                .Select(asset => (Name: asset.Name ?? $"XModel at 0x{asset.StartOffset:X}", Model: asset.Model!))
                .Concat(Weapons.SelectMany(weapon => weapon.EmbeddedModels))
                .DistinctBy(binding => binding.Model)
                .Select(binding => new Model(binding.Name, binding.Model, binding.Model.ReadBones(zone, strings))).ToArray()
            : [];
    }

    public static WaWXAnimModelSource Read(string path)
    {
        byte[] zone;
        if (System.IO.Path.GetExtension(path).Equals(".zone", StringComparison.OrdinalIgnoreCase))
        {
            zone = File.ReadAllBytes(path);
        }
        else
        {
            var file = new FastFile(path);
            if (!file.IsCod5File || file.Platform != "PS3")
                throw new InvalidDataException("Choose a World at War PS3 FastFile.");
            string temporary = System.IO.Path.GetTempFileName();
            try
            {
                if (!FastFileProcessor.TryDecompress(path, temporary, out _, out string? error))
                    throw new InvalidDataException(error ?? "Could not decompress the FastFile.");
                zone = File.ReadAllBytes(temporary);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        var ranges = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges;
        return new WaWXAnimModelSource(path, zone, ranges);
    }
}
