using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.ZoneParsers;
using FastFileLib;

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
        public Dictionary<string, FastFileLib.Iw4.Iw4SurfaceMaterial> Iw4Materials { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, WaWFont> Fonts { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Source(string path, byte[] zone, IReadOnlyList<LocalizedEntry>? edits = null,
            Platform target = Platform.PS3, AssetRecordCollection? loaded = null, bool iw4 = false)
        {
            Path = path;
            Zone = zone;
            if (iw4)
            {
                var walk = loaded == null ? new FastFileLib.Iw4.Iw4ZoneReader(zone).Read() : null;
                if (walk != null)
                {
                    foreach (var slot in walk.AssetList.Assets)
                        if (slot.XAssetPtr?.Result is FastFileLib.Iw4.LocalizeEntry entry &&
                            entry.Name.Length > 0 && entry.ValuePtr?.Result is { } value)
                            Text.TryAdd(entry.Name, value);
                }
                foreach (var material in loaded?.Iw4MenuMaterials ?? walk!.Materials)
                {
                    if (material.GetDisplayName is not { Length: > 0 } name || name.StartsWith(',')) continue;
                    var surface = FastFileLib.Iw4.Iw4SurfaceMaterial.FromMenuBackground(-1, material);
                    if (surface.ColorImage != null || surface.StreamTexture != null || surface.ColorName != null)
                        Iw4Materials.TryAdd(name, surface);
                }
                AddEditedText();
                return;
            }
            WaWStringReferences? ranges;
            IReadOnlyList<WaWAssetRange> assets;
            bool pc = target == Platform.PC;
            if (target is Platform.PC or Platform.Wii)
            {
                ZoneAssetCatalog catalog;
                if (loaded != null)
                {
                    catalog = loaded.Catalog;
                    assets = loaded.WaWAssetRanges;
                }
                else
                    assets = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, target, out catalog);
                ranges = catalog.MenuReferences;
                foreach (var entry in catalog.Entries)
                    if (entry.Body is { LocalizedText: { } value, Name: { Length: > 0 } key })
                        Text.TryAdd(key, System.Text.Encoding.Latin1.GetString(zone, value.TextOffset, value.TextLength));
            }
            else
            {
                if (target == Platform.Xbox360 && loaded == null)
                    ZoneAssetCatalog.ReadVerifiedWaWXbox360(zone, out ranges);
                else
                    ranges = loaded?.Catalog.MenuReferences ??
                        WaWStringReferences.Create(zone, target == Platform.Xbox360, [], collectAssetRanges: true);
                assets = ranges.AssetRanges;
            }
            var reader = new Cod5MenuDeserializer(zone, 0, !pc, pc, target == Platform.Wii);
            var seen = new HashSet<int>();
            foreach (var asset in assets)
            {
                if (asset.Name is { Length: > 0 } name)
                {
                    if (target is Platform.PS3 or Platform.Xbox360 && ranges?.ReadPs3LocalizedText(asset) is { } text)
                        Text.TryAdd(name, text);
                    if (asset.Material is { } material && Image(material) != null)
                        Materials.TryAdd(name.TrimStart(','), material);
                    if (name[0] != ',' && asset.Font is { Glyphs.Count: > 0 } font && Image(font.Material) != null)
                        Fonts.TryAdd(name, font);
                }
                if (ranges == null || asset.MenuList is not { } menuList)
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
            AddEditedText();

            void AddEditedText()
            {
                if (edits == null) return;
                foreach (var entry in edits.Where(entry => !entry.HasUnresolvedText && entry.Key.Length != 0))
                    Text[entry.Key] = entry.LocalizedText;
            }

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
    private readonly Dictionary<string, Bitmap?> namedTextures = new(StringComparer.OrdinalIgnoreCase);
    private Iw4ColorMaps? iw4Maps;
    private bool disposed;

    public void LoadIw4Folder(string folder)
    {
        var maps = new Iw4ColorMaps(activeZone);
        maps.LoadFolder(folder);
        iw4Maps = maps;
        ClearTextures();
    }
    public byte[] ActiveZone { get; } = activeZone;
    public HashSet<string> LoadedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Add(Source source)
    {
        LoadedPaths.Add(source.Path);
        if (!disposed && (ReferenceEquals(source.Zone, ActiveZone) || source.Iw4Materials.Count != 0 || source.Menus.Count != 0 || source.Text.Count != 0 || source.Materials.Count != 0 || source.Fonts.Count != 0))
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

    internal Bitmap FindPs3Button(char symbol)
    {
        string key = $"button:{symbol}";
        if (namedTextures.TryGetValue(key, out var cached) && cached != null)
            return cached;

        var bitmap = new Bitmap(40, 40);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.FillEllipse(Brushes.Black, 1, 1, 38, 38);
        graphics.DrawEllipse(Pens.Gray, 1, 1, 38, 38);
        using var pen = new Pen(symbol switch
        {
            '□' => Color.HotPink,
            '△' => Color.MediumSpringGreen,
            '○' => Color.Salmon,
            _ => Color.DeepSkyBlue
        }, 3);
        switch (symbol)
        {
            case '□': graphics.DrawRectangle(pen, 10, 10, 20, 20); break;
            case '△': graphics.DrawPolygon(pen, new Point[] { new(20, 8), new(32, 29), new(8, 29) }); break;
            case '○': graphics.DrawEllipse(pen, 9, 9, 22, 22); break;
            case '×':
                graphics.DrawLine(pen, 10, 10, 30, 30);
                graphics.DrawLine(pen, 10, 30, 30, 10);
                break;
        }
        namedTextures[key] = bitmap;
        return bitmap;
    }

    internal Bitmap? FindNamedTexture(string name)
    {
        foreach (Source source in OrderedSources())
        {
            if (source.Materials.TryGetValue(name, out var material) &&
                Image(material) is { } image && GetBitmap(source, image) is { } bitmap)
                return bitmap;
            if (!source.Iw4Materials.TryGetValue(name, out var surface)) continue;
            if (surface.ColorImage is { } color && GetBitmap(source, color) is { } embedded) return embedded;
            if (ResolveExternal(surface with { ColorImage = null }) is { } resolved) return resolved;
        }
        return iw4Maps == null ? null : ResolveExternal(new FastFileLib.Iw4.Iw4SurfaceMaterial(0, name, name, null, null));

        Bitmap? ResolveExternal(FastFileLib.Iw4.Iw4SurfaceMaterial surface)
        {
            if (iw4Maps == null || surface.ColorName is not { Length: > 0 } key) return null;
            if (!namedTextures.TryGetValue(key, out var result))
                namedTextures[key] = result = iw4Maps.Resolve(surface) is { } texture ? WaWTextureBitmap.Create(texture) : null;
            return result;
        }
    }

    public Source? ActiveSource => sources.FirstOrDefault(source => ReferenceEquals(source.Zone, ActiveZone));

    public void Dispose()
    {
        disposed = true;
        ClearTextures();
        sources.Clear();
    }

    public void ClearTextures()
    {
        foreach (var bitmap in textures.Values)
            bitmap?.Dispose();
        foreach (var atlas in fontAtlases.Values)
            atlas?.Dispose();
        foreach (var bitmap in namedTextures.Values) bitmap?.Dispose();
        namedTextures.Clear();
        textures.Clear();
        fontAtlases.Clear();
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
            bitmap = WaWTextureBitmap.Create(texture);
        textures[(source, image)] = bitmap;
        return bitmap;
    }
}
