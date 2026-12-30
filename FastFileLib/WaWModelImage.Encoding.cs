using System.Buffers.Binary;

namespace FastFileLib;

public sealed partial class WaWModelImage
{
    internal int ChainSize => Mips.Count == 0 ? 0 : checked((int)(Mips[^1].Offset + Mips[^1].Size));

    internal int ReplacementSize => ChainSize + PaletteBytes;

    public bool CanReplace(ReadOnlySpan<byte> zone) =>
        !PreviewOnly && NativePlatform is Platform.PS3 or Platform.Wii or Platform.PC && External == null &&
        Name?.StartsWith(',') != true && CanDecodeAllLevels(zone) && ChainSize <= FaceStride &&
        FileOffset <= zone.Length - PayloadSize;

    internal WaWModelTexture EncodeFace(ReadOnlySpan<int> pixels, Span<byte> chain)
    {
        int dxt = NativePlatform == Platform.PC ? PcDxt(Format) : Format;
        var indices = PaletteBytes > 0 ? EncodeGxPalette(pixels, chain[ChainSize..]) : null;
        for (int level = 0; level < Mips.Count; level++)
        {
            var mip = Mips[level];
            if (level != 0)
                pixels = Reduce(pixels, Mips[level - 1], mip);
            var destination = chain.Slice((int)mip.Offset, (int)mip.Size);
            if (NativePlatform == Platform.Wii)
                EncodeGx(pixels, destination, mip.Width, mip.Height, indices);
            else if (dxt is 0x86 or 0x87 or 0x88)
                EncodeBlocks(pixels, destination, mip.Width, mip.Height, dxt);
            else if (NativePlatform == Platform.PC)
                EncodePc(pixels, destination);
            else
                EncodeTexels(pixels, destination, mip.Width, mip.Height);
        }
        // Preview the actual quantized bytes the game will receive.
        var encoded = chain[..BaseMipSize];
        var preview = NativePlatform switch
        {
            Platform.PC => DecodePc(encoded, Width, Height, Format),
            Platform.Wii => DecodeGx(encoded, Width, Height, chain[ChainSize..]),
            _ => DecodeLevel(encoded, Mips[0])
        };
        return new WaWModelTexture([new(Width, Height, preview)]);
    }

    // Area weights include the last row and column for odd dimensions. Treat channels
    // independently because alpha can hold data such as a mask or a normal component.
    private static int[] Reduce(ReadOnlySpan<int> source, WaWImageMip from, WaWImageMip to)
    {
        int w = to.Width, h = to.Height;
        long area = from.Width * from.Height;
        var result = new int[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int left = x * from.Width, right = left + from.Width;
            int top = y * from.Height, bottom = top + from.Height;
            long a = 0, r = 0, g = 0, b = 0;
            for (int sy = top / h; sy * h < bottom; sy++)
            for (int sx = left / w; sx * w < right; sx++)
            {
                int dx = Math.Min(right, (sx + 1) * w) - Math.Max(left, sx * w);
                int dy = Math.Min(bottom, (sy + 1) * h) - Math.Max(top, sy * h);
                long weight = dx * dy;
                int c = source[sy * from.Width + sx];
                a += (c >>> 24) * weight;
                r += (c >> 16 & 255) * weight;
                g += (c >> 8 & 255) * weight;
                b += (c & 255) * weight;
            }
            int Average(long value) => (int)((value + area / 2) / area);
            result[y * w + x] = Argb(Average(a), Average(r), Average(g), Average(b));
        }
        return result;
    }

    private void EncodeTexels(ReadOnlySpan<int> pixels, Span<byte> destination, int width, int height)
    {
        int stride = destination.Length / pixels.Length;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int index = y * width + x, color = pixels[index];
            int offset = (Pitch == 0 ? SwizzledIndex(x, y, width, height) : index) * stride;
            if (Format is 0x81 or 0x8B)
            {
                if (Format == 0x8B) destination[offset++] = (byte)(color >>> 24);
                destination[offset] = Luminance(color);
            }
            else
            {
                // Preserve the unused D byte in D8R8G8B8.
                if (Format == 0x85) destination[offset] = (byte)(color >>> 24);
                destination[offset + 1] = (byte)(color >> 16);
                destination[offset + 2] = (byte)(color >> 8);
                destination[offset + 3] = (byte)color;
            }
        }
    }

    private static void EncodeBlocks(ReadOnlySpan<int> pixels, Span<byte> destination, int width, int height, int format)
    {
        Span<int> block = stackalloc int[16];
        int size = format == 0x86 ? 8 : 16;
        for (int y = 0; y < height; y += 4)
        for (int x = 0; x < width; x += 4)
        {
            for (int i = 0; i < 16; i++)
                block[i] = pixels[Math.Min(y + i / 4, height - 1) * width + Math.Min(x + i % 4, width - 1)];
            if (format == 0x87)
            {
                ulong bits = 0;
                for (int i = 0; i < 16; i++)
                    bits |= (ulong)(((block[i] >>> 24) + 8) / 17) << (4 * i);
                BinaryPrimitives.WriteUInt64LittleEndian(destination, bits);
            }
            else if (format == 0x88)
                EncodeAlpha(block, destination);
            EncodeColors(block, destination.Slice(size - 8, 8), format);
            destination = destination[size..];
        }
    }

    private static void EncodeAlpha(ReadOnlySpan<int> block, Span<byte> destination)
    {
        int min = 255, max = 0;
        foreach (int c in block)
        {
            min = Math.Min(min, c >>> 24);
            max = Math.Max(max, c >>> 24);
        }
        Span<int> palette = stackalloc int[8];
        AlphaPalette(max, min, palette);
        ulong bits = (uint)(max | min << 8);
        for (int i = 0; i < 16; i++)
        {
            int alpha = block[i] >>> 24, best = 0;
            for (int j = 1; j < 8; j++)
                if (Math.Abs(alpha - palette[j]) < Math.Abs(alpha - palette[best])) best = j;
            bits |= (ulong)best << (16 + 3 * i);
        }
        BinaryPrimitives.WriteUInt64LittleEndian(destination, bits);
    }

    private static void EncodeColors(ReadOnlySpan<int> block, Span<byte> destination, int format)
    {
        // Fit a color line between two distant texels. DXT1's transparent
        // selector is reserved only in blocks containing cutout pixels.
        bool cutout = false;
        int start = 0;
        foreach (int c in block)
            if (format is 0x86 or 14 && (c >>> 24) < 128) cutout = true;
            else start = c;
        int end = Farthest(block, start, cutout);
        start = Farthest(block, end, cutout);
        ushort first = To565(start), second = To565(end);
        if (cutout ? first > second : first < second) (first, second) = (second, first);
        if (!cutout && first == second)
        {
            if (first < ushort.MaxValue) first++;
            else second--;
        }
        Span<int> palette = stackalloc int[4];
        if (format == 14) CmprPalette(first, second, palette);
        else ColorPalette(first, second, palette, format);
        uint selectors = 0;
        for (int i = 0; i < 16; i++)
        {
            int c = block[i], best = 3;
            if (!cutout || (c >>> 24) >= 128)
            {
                int error = int.MaxValue;
                for (int j = 0; j < (cutout ? 3 : 4); j++)
                {
                    int distance = Distance(c, palette[j]);
                    if (distance < error) (best, error) = (j, distance);
                }
            }
            selectors |= (uint)best << (format == 14 ? 30 - 2 * i : 2 * i);
        }
        if (format == 14)
        {
            BinaryPrimitives.WriteUInt16BigEndian(destination, first);
            BinaryPrimitives.WriteUInt16BigEndian(destination[2..], second);
            BinaryPrimitives.WriteUInt32BigEndian(destination[4..], selectors);
            return;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(destination, first);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[2..], second);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], selectors);
    }

    private static int Farthest(ReadOnlySpan<int> block, int color, bool cutout)
    {
        int best = color, max = 0;
        foreach (int c in block)
        {
            if (cutout && (c >>> 24) < 128) continue;
            int distance = Distance(c, color);
            if (distance > max) (best, max) = (c, distance);
        }
        return best;
    }

    private static int Distance(int a, int b)
    {
        int r = (a >> 16 & 255) - (b >> 16 & 255);
        int g = (a >> 8 & 255) - (b >> 8 & 255);
        int blue = (a & 255) - (b & 255);
        return r * r + g * g + blue * blue;
    }

    private static ushort To565(int c) => (ushort)((((c >> 16 & 255) * 31 + 127) / 255 << 11) |
        (((c >> 8 & 255) * 63 + 127) / 255 << 5) | ((c & 255) * 31 + 127) / 255);
}
