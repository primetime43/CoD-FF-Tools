using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

/// <summary>A verified PS3 WaW material image descriptor.</summary>
public sealed class WaWModelImage
{
    internal WaWModelImage(string? name, int width, int height, int depth, int format, int baseMipSize,
        uint pitch, bool cubemap, bool streamed)
    {
        Name = name;
        Width = width;
        Height = height;
        Depth = depth;
        Format = format;
        BaseMipSize = baseMipSize;
        Pitch = pitch;
        IsCubemap = cubemap;
        IsStreamed = streamed;
    }

    public string? Name { get; }
    public int Width { get; }
    public int Height { get; }
    public int Depth { get; }
    public int Format { get; }
    public int BaseMipSize { get; }
    public uint Pitch { get; }
    public bool IsCubemap { get; }
    public bool IsStreamed { get; }
    public int FileOffset { get; internal set; } = -1;

    public WaWModelTexture? DecodeBaseMip(ReadOnlySpan<byte> zone)
    {
        bool compressed = Format is 0x86 or 0x87 or 0x88;
        if (IsCubemap || Depth != 1 || Width <= 0 || Height <= 0 || Width > 4096 || Height > 4096 ||
            BaseMipSize <= 0 || !WaWModel.Contains(zone, FileOffset, BaseMipSize, 1))
            return null;

        int bytesPerPixel = Format switch { 0x81 => 1, 0x8B => 2, 0x85 or 0x9E => 4, _ => 0 };
        if (!compressed && (bytesPerPixel == 0 || (Pitch == 0 &&
            (!BitOperations.IsPow2(Width) || !BitOperations.IsPow2(Height))) || (Pitch != 0 && Pitch != Width * bytesPerPixel)))
            return null;

        var pixels = new int[Width * Height];
        var source = zone.Slice(FileOffset, BaseMipSize);
        if (compressed)
            DecodeBlocks(source, pixels);
        else
            DecodeTexels(source, pixels, bytesPerPixel);
        return new WaWModelTexture(Width, Height, pixels);
    }

    private void DecodeTexels(ReadOnlySpan<byte> source, int[] pixels, int bytesPerPixel)
    {
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                int index = y * Width + x;
                int offset = (Pitch == 0 ? SwizzledIndex(x, y) : index) * bytesPerPixel;
                pixels[index] = Format switch
                {
                    0x81 => Argb(255, source[offset], source[offset], source[offset]),
                    0x8B => Argb(255, 0, source[offset], source[offset + 1]),
                    _ => Argb(Format == 0x85 ? source[offset] : 255, source[offset + 1], source[offset + 2], source[offset + 3])
                };
            }
        }
    }

    private int SwizzledIndex(int x, int y)
    {
        int index = 0, targetBit = 0;
        for (int bit = 1; bit < Width || bit < Height; bit <<= 1)
        {
            if (bit < Width)
                index |= ((x & bit) != 0 ? 1 : 0) << targetBit++;
            if (bit < Height)
                index |= ((y & bit) != 0 ? 1 : 0) << targetBit++;
        }
        return index;
    }

    private void DecodeBlocks(ReadOnlySpan<byte> source, int[] pixels)
    {
        int blockSize = Format == 0x86 ? 8 : 16;
        int offset = 0;
        Span<int> colors = stackalloc int[4];
        Span<int> alphas = stackalloc int[8];
        for (int y = 0; y < Height; y += 4)
        {
            for (int x = 0; x < Width; x += 4, offset += blockSize)
            {
                var block = source.Slice(offset, blockSize);
                var rgb = block[^8..];
                ushort first = BinaryPrimitives.ReadUInt16LittleEndian(rgb);
                ushort second = BinaryPrimitives.ReadUInt16LittleEndian(rgb[2..]);
                colors[0] = From565(first);
                colors[1] = From565(second);
                bool cutout = Format == 0x86 && first <= second;
                colors[2] = Mix(colors[0], colors[1], cutout ? 1 : 2, 1);
                colors[3] = cutout ? 0 : Mix(colors[0], colors[1], 1, 2);
                uint selectors = BinaryPrimitives.ReadUInt32LittleEndian(rgb[4..]);
                ulong alphaBits = Format == 0x86 ? 0 : BinaryPrimitives.ReadUInt64LittleEndian(block);
                if (Format == 0x88)
                {
                    alphas[0] = block[0];
                    alphas[1] = block[1];
                    int steps = alphas[0] > alphas[1] ? 7 : 5;
                    for (int i = 1; i < steps; i++)
                        alphas[i + 1] = ((steps - i) * alphas[0] + i * alphas[1]) / steps;
                    if (steps == 5)
                    {
                        alphas[6] = 0;
                        alphas[7] = 255;
                    }
                    alphaBits >>= 16;
                }

                for (int py = 0; py < Math.Min(4, Height - y); py++)
                {
                    for (int px = 0; px < Math.Min(4, Width - x); px++)
                    {
                        int texel = 4 * py + px;
                        int color = colors[(int)(selectors >> (2 * texel) & 3)];
                        if (Format == 0x87)
                            color = (color & 0xFFFFFF) | ((int)(alphaBits >> (4 * texel) & 15) * 17 << 24);
                        else if (Format == 0x88)
                            color = (color & 0xFFFFFF) | (alphas[(int)(alphaBits >> (3 * texel) & 7)] << 24);
                        pixels[(y + py) * Width + x + px] = color;
                    }
                }
            }
        }
    }

    private static int From565(int value) => Argb(255, (value >> 11) * 255 / 31,
        (value >> 5 & 63) * 255 / 63, (value & 31) * 255 / 31);

    private static int Mix(int first, int second, int a, int b) =>
        Argb(255, BlendChannel(first, second, a, b, 16), BlendChannel(first, second, a, b, 8),
            BlendChannel(first, second, a, b, 0));

    private static int Argb(int alpha, int red, int green, int blue) => alpha << 24 | red << 16 | green << 8 | blue;

    private static int BlendChannel(int first, int second, int a, int b, int shift) =>
        ((first >> shift & 255) * a + (second >> shift & 255) * b) / (a + b);
}

public sealed class WaWModelTexture(int width, int height, int[] pixels)
{
    public int Sample(Vector2 uv)
    {
        int x = Math.Min(width - 1, (int)((uv.X - MathF.Floor(uv.X)) * width));
        int y = Math.Min(height - 1, (int)((uv.Y - MathF.Floor(uv.Y)) * height));
        return pixels[y * width + x];
    }
}
