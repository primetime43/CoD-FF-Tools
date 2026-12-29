using System.Buffers.Binary;

namespace FastFileLib;

public sealed record WaWFont(int PixelHeight, uint GlyphCount, WaWModelMaterial Material,
    WaWModelMaterial GlowMaterial, uint GlyphPointer, IReadOnlyList<WaWFontGlyph> Glyphs)
{
    public Platform NativePlatform { get; init; } = Platform.PS3;

    public WaWModelMaterial? FindAtlas(bool glow, IEnumerable<WaWAssetRange> sources)
    {
        string? name = (glow ? GlowMaterial : Material).Name?.TrimStart(',');
        if (string.IsNullOrWhiteSpace(name)) return null;
        var matches = sources.SelectMany(Bindings).Where(m =>
            string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) &&
            (m.ColorImage ?? m.PreviewImage) is { HasPixels: true } image && image.NativePlatform == NativePlatform)
            .DistinctBy(m => (m.ColorImage ?? m.PreviewImage)!.HeaderOffset).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;

        static IEnumerable<WaWModelMaterial> Bindings(WaWAssetRange asset)
        {
            if (asset.Material is { } material) yield return material;
            if (asset.Font is { } font)
            {
                yield return font.Material;
                yield return font.GlowMaterial;
            }
        }
    }
}

public readonly record struct WaWFontGlyph(ushort Code, sbyte XOffset, sbyte YOffset, byte Advance,
    byte Width, byte Height, float S0, float T0, float S1, float T1)
{
    internal static WaWFontGlyph Read(ReadOnlySpan<byte> data)
    {
        static float Number(ReadOnlySpan<byte> field) => BinaryPrimitives.ReadSingleBigEndian(field);
        return new(BinaryPrimitives.ReadUInt16BigEndian(data), (sbyte)data[2], (sbyte)data[3],
            data[4], data[5], data[6], Number(data[8..]), Number(data[12..]), Number(data[16..]), Number(data[20..]));
    }

    public bool HasAtlasBounds => float.IsFinite(S0) && float.IsFinite(T0) && float.IsFinite(S1) && float.IsFinite(T1) &&
        S0 >= 0 && T0 >= 0 && S1 <= 1 && T1 <= 1 && S1 > S0 && T1 > T0;
}
