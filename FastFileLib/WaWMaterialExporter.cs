using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>Exports selected WaW material records and locally decodable base mips from one zone.</summary>
public static class WaWMaterialExporter
{
    public sealed record Result(int Materials, int Pngs, int UnresolvedReferences, int UnavailableTextureSlots);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    // A fixed, offset-based prefix also keeps duplicate names and Windows device names safe.
    public static string FileStem(string? name, int offset)
    {
        string leaf = name == null ? "" : name[(name.LastIndexOfAny(['/', '\\']) + 1)..].Trim(',', ' ', '.');
        string label = new(leaf.Take(80).Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return label.Length == 0 ? $"{offset:X8}" : $"{offset:X8}_{label}";
    }

    public static string TextureFileName(WaWMaterialDetails material, WaWMaterialTexture texture)
    {
        var image = texture.Image ?? throw new InvalidDataException("This texture has no local image.");
        string name = image.Name ?? texture.ImageName ?? $"{material.Name}_{texture.Role}";
        return FileStem(name, image.External == null ? image.FileOffset : image.HeaderOffset) + ".png";
    }

    public static Result Write(Stream output, byte[] zone, IEnumerable<int> materialOffsets,
        Func<WaWModelTexture, byte[]> encodePng, Platform platform = Platform.PS3, WaWPcTextureSet? external = null)
    {
        var selected = materialOffsets.Distinct().ToArray();
        if (selected.Length == 0) throw new InvalidDataException("Select at least one material.");

        // Re-read the snapshot to include pending edits, even if a viewer still holds an older record.
        IReadOnlyList<WaWAssetRange> ranges;
        IReadOnlyList<WaWMaterialLink> links;
        ZoneAssetCatalog? native = null;
        if (platform == Platform.PS3)
        {
            var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
            if (references == null) throw new InvalidDataException("Cannot locate the WaW PS3 asset list.");
            ranges = references.AssetRanges;
            links = structure.MaterialLinks;
        }
        else if (platform == Platform.Xbox360)
        {
            native = ZoneAssetCatalog.ReadVerifiedWaWXbox360(zone, out var walk);
            ranges = walk.AssetRanges;
            links = native.MaterialLinks;
        }
        else
        {
            if (platform is not (Platform.PC or Platform.Wii))
                throw new NotSupportedException($"Material export is unavailable for {platform}.");
            ranges = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, platform, out native);
            links = native.MaterialLinks;
            if (platform == Platform.PC) external?.Apply(ranges.SelectMany(r => r.Images ?? []));
        }
        var all = ranges.SelectMany(r => r.MaterialDetails ?? []).ToDictionary(m => m.Offset);
        foreach (int offset in selected)
            if (!all.ContainsKey(offset))
                throw new InvalidDataException($"No verified material record at zone offset 0x{offset:X}.");

        var byName = all.Values.Where(m => m.Name is { Length: > 0 } name && name[0] != ',')
            .ToLookup(m => m.Name!, StringComparer.OrdinalIgnoreCase);
        var uses = links.Where(l => l.FieldOffset >= 0).ToLookup(l => l.MaterialOffset);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var packed = new HashSet<int>();
        var images = new Dictionary<int, string?>();
        int unresolved = 0, unavailable = 0;
        var materials = selected.Select(offset =>
        {
            var record = all[offset];
            bool isReference = record.Name?.StartsWith(',') == true;
            var source = record;
            if (isReference)
            {
                var matches = byName[record.Name![1..]].Take(2).ToArray();
                source = matches.Length == 1 ? matches[0] : null;
                if (source == null) unresolved++;
            }
            if (source != null)
                unavailable += source.Textures.DeclaredCount - source.Textures.Entries.Count;
            return new
            {
                record.Name, isReference, record.Offset, record.EndOffset,
                packedFile = PackedFile(record),
                assignments = uses[offset].Select(link => new
                {
                    asset = native == null ? ranges[link.AssetIndex].Name : native.Entries[link.AssetIndex].Body?.Name,
                    type = native?.Entries[link.AssetIndex].TypeName ?? ((CoD5AssetTypePS3)ranges[link.AssetIndex].TypeId).ToString(),
                    link.FieldOffset, link.Pointer
                }),
                definition = source == null ? null : new
                {
                    source.Name, source.Offset, packedFile = PackedFile(source),
                    source.TechniqueSetName, source.TechniqueSetPointer, settings = source.Settings,
                    textureCount = source.Textures.DeclaredCount,
                    textures = source.Textures.Entries.Select((t, i) => Texture(source, t, i)).ToArray(),
                    constantCount = source.Constants.DeclaredCount,
                    constants = source.Constants.Entries.Select(c => new
                    {
                        c.Name, c.NameHash, c.ValueOffset, value = new[] { c.Value.X, c.Value.Y, c.Value.Z, c.Value.W }
                    }),
                    stateCount = source.States.DeclaredCount, renderStates = platform == Platform.PS3 ? (object)source.States.Entries :
                        source.States.Entries.Select(state => new { state.Words?.Word0, state.Words?.Word1, decoded = state.Words })
                }
            };
        }).ToArray();

        var result = new Result(materials.Length, images.Values.Count(path => path != null), unresolved, unavailable);
        using var manifest = archive.CreateEntry("materials.json").Open();
        JsonSerializer.Serialize(manifest, new { platform, summary = result, materials }, JsonOptions);
        return result;

        string PackedFile(WaWMaterialDetails m)
        {
            string path = $"materials/{FileStem(m.Name, m.Offset)}.bin";
            if (packed.Add(m.Offset))
            {
                using var entry = archive.CreateEntry(path).Open();
                entry.Write(zone.AsSpan(m.Offset, m.EndOffset - m.Offset));
            }
            return path;
        }

        object Texture(WaWMaterialDetails material, WaWMaterialTexture texture, int slot)
        {
            var image = texture.Image;
            string? png = null;
            int key = image?.External == null ? image?.FileOffset ?? -1 : ~image.HeaderOffset;
            if (image is { HasPixels: true } && !images.TryGetValue(key, out png))
            {
                if (image.DecodeBaseMip(zone) is { } decoded)
                {
                    png = $"textures/{TextureFileName(material, texture)}";
                    using var entry = archive.CreateEntry(png, CompressionLevel.NoCompression).Open();
                    entry.Write(encodePng(decoded));
                }
                images.Add(key, png);
            }
            if (png == null) unavailable++;
            return new
            {
                slot, texture.Role, texture.Semantic, texture.NameHash, texture.NameStart, texture.NameEnd,
                texture.Sampler, sampling = texture.Sampling, texture.MatureContent, texture.ResourcePointer,
                imageName = texture.ImageName ?? image?.Name, width = image?.Width, height = image?.Height,
                format = image?.Format, externalSource = image?.ExternalSource,
                png, reason = png != null ? null : texture.IsWater ? "Water data" :
                    image?.UnavailableReason ?? (image == null || image.FileOffset < 0 ? "No local image data" : "Unsupported image layout")
            };
        }
    }
}
