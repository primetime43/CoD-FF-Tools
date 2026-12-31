using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal static class WaWTextureBitmap
{
    public static int[] ReadPng(string path, int width, int height) =>
        ReadPng(path, ref width, ref height, int.MaxValue);

    public static WaWModelTexture LoadPreview(string path, int maxPixels)
    {
        int width = 0, height = 0;
        var pixels = ReadPng(path, ref width, ref height, maxPixels);
        return WaWModelTexture.FromArgb(width, height, pixels);
    }

    private static int[] ReadPng(string path, ref int width, ref int height, int maxPixels)
    {
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[24];
        file.ReadExactly(header);
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
        if (!header.StartsWith(signature))
            throw new InvalidDataException("Select a valid PNG image.");
        uint w = BinaryPrimitives.ReadUInt32BigEndian(header[16..]);
        uint h = BinaryPrimitives.ReadUInt32BigEndian(header[20..]);
        if (width == 0 && height == 0)
        {
            if (w is 0 or > 8192 || h is 0 or > 8192 || (long)w * h > maxPixels)
                throw new InvalidDataException("PNG dimensions exceed the preview limit.");
            width = (int)w;
            height = (int)h;
        }
        if (w != width || h != height)
            throw new InvalidDataException($"The PNG is {w} × {h}. This texture requires {width} × {height} pixels.");
        file.Position = 0;
        using var bitmap = new Bitmap(file);
        if (bitmap.Width != width || bitmap.Height != height)
            throw new InvalidDataException("The PNG dimensions do not match its header.");
        var pixels = new int[checked(width * height)];
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width, width);
        }
        finally { bitmap.UnlockBits(data); }
        return pixels;
    }

    public static byte[] EncodePng(WaWModelTexture texture)
    {
        using var bitmap = Create(texture);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    public static Bitmap Create(WaWModelTexture texture, bool additive = false, bool ignoreAlpha = false)
    {
        var bitmap = new Bitmap(texture.Width, texture.Height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, texture.Width, texture.Height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try
        {
            int[] pixels = texture.Pixels.ToArray();
            if (ignoreAlpha)
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] |= unchecked((int)0xFF000000);
            // Approximate additive FX on the dark preview background by moving intensity into alpha.
            if (additive)
            {
                for (int i = 0; i < pixels.Length; i++)
                {
                    int pixel = pixels[i], r = pixel >> 16 & 255, g = pixel >> 8 & 255, b = pixel & 255;
                    int peak = Math.Max(r, Math.Max(g, b));
                    pixels[i] = peak == 0 ? 0 : ((pixel >>> 24) * peak / 255 << 24) |
                        (r * 255 / peak << 16) | (g * 255 / peak << 8) | b * 255 / peak;
                }
            }
            for (int row = 0; row < texture.Height; row++)
                Marshal.Copy(pixels, row * texture.Width, data.Scan0 + row * data.Stride, texture.Width);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return bitmap;
    }
}
