using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.ZoneParsers;
using FastFileLib;
using FastFileLib.GameDefinitions;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWMenuDependencies(string activePath, byte[] activeZone) : IDisposable
{
    internal sealed class Source
    {
        public string Path { get; }
        public byte[] Zone { get; }
        public Dictionary<string, MenuDef> Menus { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Text { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, WaWModelMaterial> Materials { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, WaWFont> Fonts { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Source(string path, byte[] zone, IReadOnlyList<LocalizedEntry>? edits = null)
        {
            Path = path;
            Zone = zone;
            var ranges = WaWStringReferences.Create(zone, false, [], collectAssetRanges: true);
            var reader = new Cod5MenuDeserializer(zone, 0, isBigEndian: true);
            var seen = new HashSet<int>();
            foreach (var asset in ranges.AssetRanges)
            {
                if (asset.Name is { Length: > 0 } name)
                {
                    if (asset.TypeId == (uint)CoD5AssetTypePS3.localize && ranges.ReadPs3LocalizedText(asset) is { } text)
                        Text.TryAdd(name, text);
                    if (asset.Material is { } material && Image(material) != null)
                        Materials.TryAdd(name.TrimStart(','), material);
                    if (name[0] != ',' && asset.Font is { Glyphs.Count: > 0 } font && Image(font.Material) != null)
                        Fonts.TryAdd(name, font);
                }
                if (asset.MenuList is not { } menuList)
                    continue;
                foreach (var slot in menuList.Slots)
                {
                    if (slot.Menu is not { } record || !seen.Add(record.StartOffset) ||
                        ranges.ReadMenuText(record.Name) is not { Length: > 0 } menuName || menuName[0] == ',')
                        continue;
                    Menus.TryAdd(menuName, reader.ReadVerifiedMenu(record, ranges));
                    AddMaterial(record.Background);
                    foreach (var item in record.Items)
                        AddMaterial(item.Background);
                }
            }
            if (edits != null)
                foreach (var entry in edits.Where(entry => !entry.HasUnresolvedText && entry.Key.Length != 0))
                    Text[entry.Key] = entry.LocalizedText;

            void AddMaterial(WaWModelMaterial material)
            {
                if (Image(material) != null && material.Name is { Length: > 0 } name)
                    Materials.TryAdd(name.TrimStart(','), material);
            }
        }
    }

    private readonly List<Source> sources = [];
    private readonly Dictionary<(Source, WaWModelImage), Bitmap?> textures = [];
    private readonly Dictionary<(Source, WaWFont), WaWFontAtlas?> fontAtlases = [];
    private bool disposed;
    public byte[] ActiveZone { get; } = activeZone;
    public HashSet<string> CheckedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Add(Source source)
    {
        if (!disposed && (source.Menus.Count != 0 || source.Text.Count != 0 || source.Materials.Count != 0 || source.Fonts.Count != 0))
            sources.Add(source);
    }

    public IEnumerable<string> FontNames => sources.SelectMany(source => source.Fonts.Keys)
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase);

    public WaWFontAtlas? FindFont(string name)
    {
        foreach (var source in OrderedSources())
        {
            if (!source.Fonts.TryGetValue(name, out var font))
                continue;
            var key = (source, font);
            if (!fontAtlases.TryGetValue(key, out var atlas))
                fontAtlases[key] = atlas = WaWFontAtlas.Load(font, font.Material, source.Zone);
            if (atlas != null)
                return atlas;
        }
        return null;
    }

    public (MenuDef Menu, Source Source)? FindMenu(string name)
    {
        foreach (Source source in OrderedSources())
            if (source.Menus.TryGetValue(name, out var menu))
                return (menu, source);
        return null;
    }

    public string? FindText(string key)
    {
        foreach (Source source in OrderedSources())
            if (source.Text.TryGetValue(key, out string? value))
                return value;
        return null;
    }

    public Bitmap? FindTexture(WaWModelMaterial background, Source? owner)
    {
        if (disposed || background.Pointer == 0)
            return null;
        if (background.Name is { Length: > 0 } name && FindNamedTexture(name.TrimStart(',')) is { } bitmap)
            return bitmap;
        return owner != null && Image(background) is { } inline ? GetBitmap(owner, inline) : null;
    }

    public Bitmap? FindButtonGlyph(char code) => code switch
    {
        '\x01' => FindNamedTexture("ui_button_ps3_x_32x32"),
        '\x02' => FindNamedTexture("ui_button_ps3_o_32x32"),
        _ => null
    };

    internal Bitmap? FindNamedTexture(string name)
    {
        foreach (Source source in OrderedSources())
            if (source.Materials.TryGetValue(name, out var material) &&
                Image(material) is { } image && GetBitmap(source, image) is { } bitmap)
                return bitmap;
        return null;
    }

    public Source? ActiveSource => sources.FirstOrDefault(source => ReferenceEquals(source.Zone, ActiveZone));

    public void Dispose()
    {
        disposed = true;
        foreach (var bitmap in textures.Values)
            bitmap?.Dispose();
        foreach (var atlas in fontAtlases.Values)
            atlas?.Dispose();
        textures.Clear();
        fontAtlases.Clear();
        sources.Clear();
    }

    private IEnumerable<Source> OrderedSources() =>
        sources.OrderByDescending(source => WaWDependencyFiles.IsPatch(source.Path))
            .ThenByDescending(source => string.Equals(source.Path, activePath, StringComparison.OrdinalIgnoreCase));

    private static WaWModelImage? Image(WaWModelMaterial material) => material.ColorImage ?? material.PreviewImage;

    private Bitmap? GetBitmap(Source source, WaWModelImage image)
    {
        if (textures.TryGetValue((source, image), out var bitmap))
            return bitmap;
        if (image.DecodeBaseMip(source.Zone) is { } texture)
        {
            bitmap = new Bitmap(texture.Width, texture.Height, PixelFormat.Format32bppArgb);
            var data = bitmap.LockBits(new Rectangle(0, 0, texture.Width, texture.Height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int[] pixels = texture.Pixels.ToArray();
                for (int row = 0; row < texture.Height; row++)
                    Marshal.Copy(pixels, row * texture.Width, data.Scan0 + row * data.Stride, texture.Width);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }
        textures[(source, image)] = bitmap;
        return bitmap;
    }
}
