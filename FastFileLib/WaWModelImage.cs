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
        var pixels = DecodeBaseMipPixels(zone);
        return pixels == null ? null : new WaWModelTexture(Width, Height, pixels);
    }

    internal int[]? DecodeBaseMipPixels(ReadOnlySpan<byte> zone)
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
        return pixels;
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
                    // The supported G8B8 remap (0x01AAFE) routes G to alpha and B to RGB.
                    0x8B => Argb(source[offset], source[offset + 1], source[offset + 1], source[offset + 1]),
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

public sealed class WaWModelTexture
{
    private readonly Mip[] _mips;
    private readonly Vector2 _size;
    public int Width => _mips[0].Width;
    public int Height => _mips[0].Height;
    public ReadOnlyMemory<int> Pixels => _mips[0].Pixels;

    internal WaWModelTexture(int width, int height, int[] pixels)
    {
        _size = new Vector2(width, height);
        var levels = new List<Mip> { new(width, height, pixels) };
        while (width > 1 || height > 1)
        {
            int nextWidth = (width + 1) / 2;
            int nextHeight = (height + 1) / 2;
            var reduced = new int[nextWidth * nextHeight];
            for (int y = 0; y < nextHeight; y++)
            {
                int top = (2 * y) * width, bottom = Math.Min(2 * y + 1, height - 1) * width;
                for (int x = 0; x < nextWidth; x++)
                {
                    int left = 2 * x, right = Math.Min(left + 1, width - 1);
                    int a = pixels[top + left], b = pixels[top + right];
                    int c = pixels[bottom + left], d = pixels[bottom + right];
                    int Channel(int shift) => ((a >> shift & 255) + (b >> shift & 255) +
                        (c >> shift & 255) + (d >> shift & 255)) / 4;
                    reduced[y * nextWidth + x] = Channel(24) << 24 | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
                }
            }
            width = nextWidth;
            height = nextHeight;
            pixels = reduced;
            levels.Add(new Mip(width, height, pixels));
        }
        _mips = levels.ToArray();
    }

    public int Sample(Vector2 uv) => _mips[0].Sample(uv);

    public Mip ForFootprint(Vector2 dx, Vector2 dy)
    {
        float footprintSquared = MathF.Max((dx * _size).LengthSquared(), (dy * _size).LengthSquared());
        int level = footprintSquared > 1 && float.IsFinite(footprintSquared)
            ? Math.Min(_mips.Length - 1, (int)(MathF.Log2(footprintSquared) / 2)) : 0;
        return _mips[level];
    }

    public readonly struct Mip(int width, int height, int[] pixels)
    {
        internal int Width => width;
        internal int Height => height;
        internal ReadOnlyMemory<int> Pixels => pixels;

        public int Sample(Vector2 uv)
        {
            int x = Math.Min(width - 1, (int)((uv.X - MathF.Floor(uv.X)) * width));
            int y = Math.Min(height - 1, (int)((uv.Y - MathF.Floor(uv.Y)) * height));
            return pixels[y * width + x];
        }

        public int SampleClamped(Vector2 uv)
        {
            int x = Math.Clamp((int)(uv.X * width), 0, width - 1);
            int y = Math.Clamp((int)(uv.Y * height), 0, height - 1);
            return pixels[y * width + x];
        }
    }
}
