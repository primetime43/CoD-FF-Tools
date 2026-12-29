namespace FastFileLib;

/// <summary>Preview-only replacements for named FX material references. Image offsets belong to the donor zone.</summary>
public sealed class WaWEffectMaterials
{
    private readonly Dictionary<string, WaWModelMaterial> _bindings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<WaWModelImage, WaWModelTexture> _textures = [];

    public static bool NeedsImage(WaWEffectReference reference) =>
        reference.Kind == WaWEffectReferenceKind.Material && reference.Name is { Length: > 0 } &&
        (reference.Material?.ColorImage ?? reference.Material?.PreviewImage)?.HasPixels != true;

    public int Add(WaWEffect effect, byte[] zone, WaWStringReferences source) => Add(effect, zone, source.AssetRanges);

    public int Add(WaWEffect effect, byte[] zone, IReadOnlyList<WaWAssetRange> ranges)
    {
        var requested = effect.Elements.SelectMany(e => e.References).Where(NeedsImage)
            .Select(r => r.Name!.TrimStart(',')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int matches = 0;
        foreach (var asset in ranges)
        {
            if (requested.Count == 0) break;
            Include(asset.Material);
            if (asset.Effect != null)
                foreach (var element in asset.Effect.Elements)
                    foreach (var reference in element.References)
                        Include(reference.Material);
            if (asset.Model != null)
                foreach (var material in asset.Model.Materials) Include(material);
        }
        return matches;

        void Include(WaWModelMaterial? material)
        {
            if (material is not { Name: { } name } binding || !requested.Contains(name) ||
                (binding.ColorImage ?? binding.PreviewImage) is not { } image) return;
            if (!_textures.ContainsKey(image))
            {
                if (image.DecodeBaseMip(zone) is not { } texture) return;
                _textures.Add(image, texture);
            }
            _bindings[name] = binding;
            requested.Remove(name);
            matches++;
        }
    }

    public WaWModelTexture? Texture(WaWModelImage image) => _textures.GetValueOrDefault(image);

    public WaWEffectElement Resolve(WaWEffectElement element) => _bindings.Count == 0 ? element : element with
    {
        References = element.References.Select(r =>
            NeedsImage(r) && _bindings.TryGetValue(r.Name!.TrimStart(','), out var material)
                ? r with { Material = material } : r).ToArray()
    };
}
