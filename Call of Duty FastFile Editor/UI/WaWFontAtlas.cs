using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWFontAtlas : IDisposable
{
    private readonly Dictionary<char, WaWFontGlyph> _glyphs = [];
    private readonly int _pixelHeight;
    public Bitmap Bitmap { get; }

    private WaWFontAtlas(WaWFont font, Bitmap bitmap)
    {
        _pixelHeight = Math.Max(1, font.PixelHeight);
        Bitmap = bitmap;
        foreach (var glyph in font.Glyphs)
            _glyphs.TryAdd((char)glyph.Code, glyph);
    }

    public static WaWFontAtlas? Load(WaWFont font, WaWModelMaterial material, byte[] zone)
    {
        var image = material.ColorImage ?? material.PreviewImage;
        if (image?.DecodeBaseMip(zone) is not { } pixels)
            return null;

        var bitmap = new Bitmap(pixels.Width, pixels.Height, PixelFormat.Format32bppArgb);
        var locked = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try
        {
            int[] colors = pixels.Pixels.ToArray();
            if (image.NativePlatform == Platform.Wii && material.Details?.Textures.Entries
                .FirstOrDefault(t => t.NameHash == 0x0A301628).Image is { } alphaMap &&
                alphaMap.DecodeBaseMip(zone) is { } alpha && alpha.Width == pixels.Width && alpha.Height == pixels.Height)
            {
                // Wii can store glyph coverage in a separate intensity map.
                var coverage = alpha.Pixels.Span;
                for (int i = 0; i < colors.Length; i++)
                    colors[i] = (colors[i] & 0xFFFFFF) | ((coverage[i] & 255) << 24);
            }
            else if (image.Format == 0x81)
            {
                // A single-channel font atlas stores coverage in the decoded luminance byte.
                for (int i = 0; i < colors.Length; i++)
                    colors[i] = (colors[i] & 0xFF) << 24 | 0xFFFFFF;
            }
            for (int y = 0; y < bitmap.Height; y++)
                Marshal.Copy(colors, y * bitmap.Width, locked.Scan0 + y * locked.Stride, bitmap.Width);
        }
        finally
        {
            bitmap.UnlockBits(locked);
        }
        return new WaWFontAtlas(font, bitmap);
    }

    public RectangleF Bounds(WaWFontGlyph glyph) => glyph.HasAtlasBounds
        ? RectangleF.FromLTRB(glyph.S0 * Bitmap.Width, glyph.T0 * Bitmap.Height,
            glyph.S1 * Bitmap.Width, glyph.T1 * Bitmap.Height)
        : RectangleF.Empty;

    public bool Covers(string text) => text.All(code => code is '\r' or '\n' || _glyphs.ContainsKey(code));

    public SizeF Measure(string text, float lineHeight)
    {
        float scale = lineHeight / _pixelHeight;
        float width = 0;
        float line = 0;
        int lines = 1;
        foreach (char code in text)
        {
            if (code == '\n')
            {
                width = Math.Max(width, line);
                line = 0;
                lines++;
            }
            else if (code != '\r' && TryGlyph(code, out var glyph))
            {
                line += glyph.Advance * scale;
            }
        }
        return new SizeF(Math.Max(width, line), lines * lineHeight);
    }

    public void Draw(Graphics graphics, string text, PointF origin, float lineHeight)
    {
        float scale = lineHeight / _pixelHeight;
        float x = origin.X;
        float baseline = origin.Y + lineHeight;
        foreach (char code in text)
        {
            if (code == '\n')
            {
                x = origin.X;
                baseline += lineHeight;
                continue;
            }
            if (code == '\r' || !TryGlyph(code, out var glyph))
                continue;

            var source = Bounds(glyph);
            if (!source.IsEmpty && glyph.Width > 0 && glyph.Height > 0)
                graphics.DrawImage(Bitmap, new RectangleF(x + glyph.XOffset * scale, baseline + glyph.YOffset * scale,
                    glyph.Width * scale, glyph.Height * scale), source, GraphicsUnit.Pixel);
            x += glyph.Advance * scale;
        }
    }

    private bool TryGlyph(char code, out WaWFontGlyph glyph) =>
        _glyphs.TryGetValue(code, out glyph) || _glyphs.TryGetValue('?', out glyph);

    public void Dispose() => Bitmap.Dispose();
}
