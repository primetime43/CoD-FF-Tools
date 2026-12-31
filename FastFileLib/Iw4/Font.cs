// =============================================================================
// IW4 (MW2 PS3) zone reader — ported from Jacob Schroeder's FastFile
//   https://github.com/jacob-schroeder/FastFile
// Ports: FastFile.Logic/Assets/Readers/FontReader.cs and
//        FastFile.Models/Assets/Fonts/FontAsset.cs (FontAsset + FontGlyph).
//
// Font_s is a 24-byte root (name + pixelHeight + glyphCount + material + glowMaterial +
// glyphs pointers). Glyph rows occupy 24 bytes in LARGE. Materials may be
// inline, inserted or shared through an earlier typed cell.
// =============================================================================

namespace FastFileLib.Iw4;

public sealed class FontAsset : BaseAsset
{
    public const int RootSize = 0x18;  // 24
    public const int GlyphSize = 0x18; // 24

    public FontAsset() : base(XAssetType.Font) { }

    public ZonePointer<string>? NamePtr { get; set; }
    public string Name => NamePtr is { IsResolved: true } ? NamePtr.Result ?? string.Empty : string.Empty;
    public int PixelHeight { get; set; }
    public int GlyphCount { get; set; }
    public ZonePointer<Material>? Material { get; set; }
    public ZonePointer<Material>? GlowMaterial { get; set; }
    public ZonePointer<FontGlyph[]>? Glyphs { get; set; }

    public override string? GetDisplayName => string.IsNullOrWhiteSpace(Name) ? Type.ToString() : Name;
}

public sealed class FontGlyph
{
    public ushort Letter;
    public byte X0, Y0, Dx, PixelWidth, PixelHeight, Padding;
    public float S0, T0, S1, T1;
}

internal static class FontReader
{
    public static FontAsset Read(ref ZoneReadContext context)
    {
        var asset = new FontAsset
        {
            Offset = context.Position,
            NamePtr = GenericReader.ReadStringPointer(ref context),
            PixelHeight = context.ReadInt32(),
            GlyphCount = context.ReadInt32(),
            Material = MaterialReader.ReadMaterialPointer(ref context),
            GlowMaterial = MaterialReader.ReadMaterialPointer(ref context),
        };

        asset.Glyphs = context.ReadPointer<FontGlyph[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<FontGlyph[]> pointer) =>
            {
                if (asset.GlyphCount < 0 || asset.GlyphCount > (pointerContext.Span.Length - pointerContext.Position) / 24)
                    throw new InvalidDataException($"Invalid font glyph count at 0x{asset.Offset:X}.");
                var glyphs = new FontGlyph[asset.GlyphCount];
                for (var i = 0; i < glyphs.Length; i++)
                    glyphs[i] = ReadGlyph(ref pointerContext);
                pointer.SetResult(glyphs);
            });

        return asset;
    }

    private static FontGlyph ReadGlyph(ref ZoneReadContext context) => new()
    {
        Letter = context.ReadUInt16(),
        X0 = context.ReadByte(),
        Y0 = context.ReadByte(),
        Dx = context.ReadByte(),
        PixelWidth = context.ReadByte(),
        PixelHeight = context.ReadByte(),
        Padding = context.ReadByte(),
        S0 = context.ReadFloat(),
        T0 = context.ReadFloat(),
        S1 = context.ReadFloat(),
        T1 = context.ReadFloat(),
    };
}
