namespace FastFileLib;

public sealed record WaWFont(int PixelHeight, uint GlyphCount, WaWModelMaterial Material,
    WaWModelMaterial GlowMaterial, uint GlyphPointer, IReadOnlyList<WaWFontGlyph> Glyphs);

public readonly record struct WaWFontGlyph(ushort Code, sbyte XOffset, sbyte YOffset, byte Advance,
    byte Width, byte Height, float S0, float T0, float S1, float T1)
{
    public bool HasAtlasBounds => float.IsFinite(S0) && float.IsFinite(T0) && float.IsFinite(S1) && float.IsFinite(T1) &&
        S0 >= 0 && T0 >= 0 && S1 <= 1 && T1 <= 1 && S1 > S0 && T1 > T0;
}
