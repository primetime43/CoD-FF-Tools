using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

/// <summary>Stored dimensions and byte range relative to the start of one face.</summary>
public readonly record struct WaWImageMip(int Width, int Height, int Depth, long Offset, long Size);

/// <summary>A WaW image descriptor with platform-specific pixel storage.</summary>
public sealed partial class WaWModelImage
{
    internal WaWModelImage(string? name, uint namePointer, int headerOffset, int endOffset, int format,
        uint pitch, bool cubemap, bool streamed, IReadOnlyList<WaWImageMip> mips, int faceStride)
    {
        Name = name;
        NamePointer = namePointer;
        HeaderOffset = headerOffset;
        EndOffset = endOffset;
        Format = format;
        Pitch = pitch;
        IsCubemap = cubemap;
        IsStreamed = streamed;
        _mips = mips;
        if (mips.Count > 0)
        {
            Width = mips[0].Width;
            Height = mips[0].Height;
            Depth = mips[0].Depth;
        }
        FaceStride = faceStride;
    }

    internal bool PreviewOnly { get; init; }
    internal uint ChannelRemap { get; init; }
    public string? Name { get; internal set; }
    internal uint NamePointer { get; }
    public int HeaderOffset { get; }
    public int EndOffset { get; }
    public int Width { get; private init; }
    public int Height { get; private init; }
    public int Depth { get; private init; }
    public int Format { get; }
    public string FormatName => NativePlatform != Platform.PS3 ? NativeFormatName : Ps3FormatName(Format);

    public static string Ps3FormatName(int format) => format switch
    {
        0x81 => "B8", 0x8B => "G8B8", 0x85 => "A8R8G8B8", 0x9E => "D8R8G8B8",
        0x86 => "DXT1", 0x87 => "DXT3", 0x88 => "DXT5", _ => $"0x{format:X2}"
    };
    private readonly IReadOnlyList<WaWImageMip> _mips;
    public IReadOnlyList<WaWImageMip> Mips => External?.Levels ?? _mips;
    public int BaseMipSize => Mips.Count == 0 ? 0 : (int)Mips[0].Size;
    public int FaceCount => IsCubemap ? 6 : 1;
    public int FaceStride { get; }
    public int PayloadSize => FaceStride * FaceCount + (FileOffset >= 0 ? PaletteBytes : 0);
    public uint Pitch { get; }
    public bool IsCubemap { get; }
    public bool IsStreamed { get; }
    public int FileOffset { get; internal set; } = -1;

    public int GetMipOffset(int level, int face = 0) =>
        FileOffset < 0 || (uint)level >= Mips.Count || (uint)face >= FaceCount
            ? -1 : FileOffset + face * FaceStride + (int)Mips[level].Offset;

    /// <summary>Decode exactly one stored level on one face, both zero-based.</summary>
    public WaWModelTexture? DecodeMip(ReadOnlySpan<byte> zone, int level, int face = 0)
    {
        var source = External;
        if (DecodePixels(zone, level, face, source) is not { } pixels)
            return null;
        var mip = (source?.Levels ?? _mips)[level];
        return new WaWModelTexture([new(mip.Width, mip.Height, pixels)]);
    }

    public WaWModelTexture? DecodeBaseMip(ReadOnlySpan<byte> zone)
    {
        // A map may still be decoding while the UI changes its texture providers.
        var source = External;
        var levels = source?.Levels ?? _mips;
        if (IsCubemap || DecodePixels(zone, 0, 0, source) is not { } pixels)
            return null;
        if (levels.Count == 1)
            return new WaWModelTexture(Width, Height, pixels);

        var chain = new WaWModelTexture.Mip[levels.Count];
        chain[0] = new(Width, Height, pixels);
        for (int i = 1; i < chain.Length; i++)
        {
            if (DecodePixels(zone, i, 0, source) is not { } reduced)
                return null;
            chain[i] = new(levels[i].Width, levels[i].Height, reduced);
        }
        return new WaWModelTexture(chain);
    }

    internal int[]? DecodeBaseMipPixels(ReadOnlySpan<byte> zone) => IsCubemap ? null : DecodePixels(zone, 0, 0, External);

    internal bool CanDecodeAllLevels(ReadOnlySpan<byte> zone)
    {
        if (Mips.Count == 0) return false;
        for (int level = 0; level < Mips.Count; level++)
            for (int face = 0; face < FaceCount; face++)
                if (!CanDecode(zone, level, face)) return false;
        return true;
    }

    private int BytesPerPixel => Format switch { 0x81 => 1, 0x8B => 2, 0x85 or 0x9E => 4, _ => 0 };

    private bool CanDecode(ReadOnlySpan<byte> zone, int level, int face)
    {
        int offset = GetMipOffset(level, face);
        if (offset < 0 || Depth != 1 || !WaWModel.Contains(zone, offset, (int)Mips[level].Size, 1))
            return false;
        var mip = Mips[level];
        int width = mip.Width, height = mip.Height;
        if (width is < 1 or > 4096 || height is < 1 or > 4096)
            return false;

        if (NativePlatform != Platform.PS3)
            return FileOffset <= zone.Length - PayloadSize;
        bool compressed = Format is 0x86 or 0x87 or 0x88;
        return compressed || BytesPerPixel != 0 && (Pitch == 0
            ? BitOperations.IsPow2(width) && BitOperations.IsPow2(height)
            : Pitch == Width * BytesPerPixel);
    }

    private int[]? DecodePixels(ReadOnlySpan<byte> zone, int level, int face, WaWPcTextureSet.Texture? source)
    {
        if (source != null)
        {
            if (face != 0 || (uint)level >= source.Levels.Count) return null;
            var stored = source.Levels[level];
            return DecodePc(source.Bytes.AsSpan((int)stored.Offset, (int)stored.Size), stored.Width, stored.Height, source.Format);
        }
        if (!CanDecode(zone, level, face)) return null;
        int offset = GetMipOffset(level, face);
        var mip = Mips[level];
        if (NativePlatform != Platform.PS3)
            return DecodeNative(zone, offset, mip);
        return DecodeLevel(zone.Slice(offset, (int)mip.Size), mip);
    }

    private int[] DecodeLevel(ReadOnlySpan<byte> source, WaWImageMip mip)
    {
        int width = mip.Width, height = mip.Height;
        var pixels = new int[width * height];
        if (BytesPerPixel == 0)
        {
            DecodeBlocks(source, pixels, width, height, Format);
            if (ChannelRemap is 0x01AA56 or 0x0156AA or 0x01A9AA)
            {
                for (int i = 0; i < pixels.Length; i++)
                {
                    int red = (pixels[i] >> 16) & 255, green = (pixels[i] >> 8) & 255;
                    pixels[i] = ChannelRemap switch
                    {
                        0x01AA56 => Argb(green, red, red, red),
                        0x0156AA => Argb(green, 255, 255, 255),
                        _ => Argb(255, green, green, green)
                    };
                }
            }
        }
        else
            DecodeTexels(source, pixels, width, height, BytesPerPixel);
        return pixels;
    }

    private void DecodeTexels(ReadOnlySpan<byte> source, int[] pixels, int width, int height, int bytesPerPixel)
    {
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                int offset = (Pitch == 0 ? SwizzledIndex(x, y, width, height) : index) * bytesPerPixel;
                pixels[index] = Format switch
                {
                    0x81 => Argb(255, source[offset], source[offset], source[offset]),
                    0x8B when ChannelRemap == 0x01AAAB => Argb(source[offset + 1], source[offset], source[offset], source[offset]),
                    // The supported G8B8 remap (0x01AAFE) routes G to alpha and B to RGB.
                    0x8B => Argb(source[offset], source[offset + 1], source[offset + 1], source[offset + 1]),
                    _ => Argb(Format == 0x85 ? source[offset] : 255, source[offset + 1], source[offset + 2], source[offset + 3])
                };
            }
        }
    }

    private static int SwizzledIndex(int x, int y, int width, int height)
    {
        int index = 0, targetBit = 0;
        for (int bit = 1; bit < width || bit < height; bit <<= 1)
        {
            if (bit < width)
                index |= ((x & bit) != 0 ? 1 : 0) << targetBit++;
            if (bit < height)
                index |= ((y & bit) != 0 ? 1 : 0) << targetBit++;
        }
        return index;
    }

    private static void DecodeBlocks(ReadOnlySpan<byte> source, int[] pixels, int width, int height, int format)
    {
        int blockSize = format == 0x86 ? 8 : 16;
        int offset = 0;
        Span<int> colors = stackalloc int[4];
        Span<int> alphas = stackalloc int[8];
        for (int y = 0; y < height; y += 4)
        {
            for (int x = 0; x < width; x += 4, offset += blockSize)
            {
                var block = source.Slice(offset, blockSize);
                var rgb = block[^8..];
                ushort first = BinaryPrimitives.ReadUInt16LittleEndian(rgb);
                ushort second = BinaryPrimitives.ReadUInt16LittleEndian(rgb[2..]);
                ColorPalette(first, second, colors, format);
                uint selectors = BinaryPrimitives.ReadUInt32LittleEndian(rgb[4..]);
                ulong alphaBits = format == 0x86 ? 0 : BinaryPrimitives.ReadUInt64LittleEndian(block);
                if (format == 0x88)
                {
                    AlphaPalette(block[0], block[1], alphas);
                    alphaBits >>= 16;
                }

                for (int py = 0; py < Math.Min(4, height - y); py++)
                {
                    for (int px = 0; px < Math.Min(4, width - x); px++)
                    {
                        int texel = 4 * py + px;
                        int color = colors[(int)(selectors >> (2 * texel) & 3)];
                        if (format == 0x87)
                            color = (color & 0xFFFFFF) | ((int)(alphaBits >> (4 * texel) & 15) * 17 << 24);
                        else if (format == 0x88)
                            color = (color & 0xFFFFFF) | (alphas[(int)(alphaBits >> (3 * texel) & 7)] << 24);
                        pixels[(y + py) * width + x + px] = color;
                    }
                }
            }
        }
    }

    private static void ColorPalette(ushort first, ushort second, Span<int> colors, int format)
    {
        colors[0] = From565(first);
        colors[1] = From565(second);
        bool cutout = format == 0x86 && first <= second;
        colors[2] = Mix(colors[0], colors[1], cutout ? 1 : 2, 1);
        colors[3] = cutout ? 0 : Mix(colors[0], colors[1], 1, 2);
    }

    private static void AlphaPalette(int first, int second, Span<int> alphas)
    {
        alphas[0] = first;
        alphas[1] = second;
        int steps = first > second ? 7 : 5;
        for (int i = 1; i < steps; i++)
            alphas[i + 1] = ((steps - i) * first + i * second) / steps;
        if (steps == 5)
        {
            alphas[6] = 0;
            alphas[7] = 255;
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
    public ReadOnlySpan<Mip> MipLevels => _mips;

    public static WaWModelTexture FromArgb(int width, int height, ReadOnlySpan<int> pixels)
    {
        if (width <= 0 || height <= 0 || (long)width * height != pixels.Length)
            throw new ArgumentException("Texture dimensions do not match the pixel count.");
        return new(width, height, pixels.ToArray());
    }

    public static WaWModelTexture CreateUvChecker()
    {
        var pixels = new int[128 * 128];
        for (int i = 0; i < pixels.Length; i++)
        {
            int x = i % 128, y = i / 128;
            pixels[i] = x < 2 ? unchecked((int)0xFFEA8050) : y < 2 ? unchecked((int)0xFF60BF90) :
                ((x / 16 + y / 16) & 1) == 0 ? unchecked((int)0xFFE5E8EC) : unchecked((int)0xFF526783);
        }
        return new(128, 128, pixels);
    }

    internal WaWModelTexture(Mip[] mips)
    {
        _mips = mips;
        _size = new Vector2(Width, Height);
    }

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

    public WaWModelTexture LimitPixels(int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        int first = 0;
        while ((long)_mips[first].Width * _mips[first].Height > maximum) first++;
        return first == 0 ? this : new(_mips[first..]);
    }

    public int Sample(Vector2 uv) => _mips[0].Sample(uv);
    public int SampleClamped(Vector2 uv) => _mips[0].SampleClamped(uv);

    public Mip ForFootprint(Vector2 dx, Vector2 dy)
    {
        float footprintSquared = MathF.Max((dx * _size).LengthSquared(), (dy * _size).LengthSquared());
        int level = footprintSquared > 1 && float.IsFinite(footprintSquared)
            ? Math.Min(_mips.Length - 1, (int)(MathF.Log2(footprintSquared) / 2)) : 0;
        return _mips[level];
    }

    public readonly struct Mip(int width, int height, int[] pixels)
    {
        public int Width => width;
        public int Height => height;
        public ReadOnlyMemory<int> Pixels => pixels;

        public int Sample(Vector2 uv)
        {
            int x = Math.Min(width - 1, (int)((uv.X - MathF.Floor(uv.X)) * width));
            int y = Math.Min(height - 1, (int)((uv.Y - MathF.Floor(uv.Y)) * height));
            return pixels[y * width + x];
        }

        // Diffuse textures tile across UV seams. Lightmaps stop at the outer texel.
        public int SampleBilinear(Vector2 uv, bool clamp = false)
        {
            static uint Axis(float value, int length, bool clamp, out int first, out int second)
            {
                if (!float.IsFinite(value)) value = 0;
                float position = (clamp ? Math.Clamp(value, 0, 1) : value - MathF.Floor(value)) * length - 0.5f;
                int floor = (int)MathF.Floor(position);
                first = floor < 0 ? (clamp ? 0 : length - 1) : floor;
                second = floor + 1 >= length ? (clamp ? length - 1 : 0) : floor + 1;
                return (uint)((position - floor) * 256 + 0.5f);
            }

            // Interpolate two 8-bit channels at once with room for the weighted sum.
            static uint Blend(uint a, uint b, uint f)
            {
                const uint mask = 0x00FF00FF;
                uint rb = (a & mask) * (256 - f) + (b & mask) * f + 0x00800080;
                uint ag = ((a >> 8) & mask) * (256 - f) + ((b >> 8) & mask) * f + 0x00800080;
                return ((rb >> 8) & mask) | (ag & ~mask);
            }

            uint fx = Axis(uv.X, width, clamp, out int left, out int right);
            uint fy = Axis(uv.Y, height, clamp, out int top, out int bottom);
            top *= width;
            bottom *= width;
            uint a = Blend((uint)pixels[top + left], (uint)pixels[top + right], fx);
            uint b = Blend((uint)pixels[bottom + left], (uint)pixels[bottom + right], fx);
            return (int)Blend(a, b, fy);
        }

        public int SampleClamped(Vector2 uv)
        {
            int x = Math.Clamp((int)(uv.X * width), 0, width - 1);
            int y = Math.Clamp((int)(uv.Y * height), 0, height - 1);
            return pixels[y * width + x];
        }
    }
}
