using System.Buffers.Binary;

namespace FastFileLib;

public sealed partial class WaWModelImage
{
    private static byte Luminance(int c) =>
        (byte)((77 * (c >> 16 & 255) + 150 * (c >> 8 & 255) + 29 * (c & 255) + 128) >> 8);

    private void EncodePc(ReadOnlySpan<int> pixels, Span<byte> output)
    {
        for (int i = 0; i < pixels.Length; i++)
        {
            int c = pixels[i];
            switch (Format)
            {
                case 21:
                    BinaryPrimitives.WriteInt32LittleEndian(output[(4 * i)..], c);
                    break;
                case 22:
                    // The X byte is unused. Keep the original value.
                    output[4 * i] = (byte)c;
                    output[4 * i + 1] = (byte)(c >> 8);
                    output[4 * i + 2] = (byte)(c >> 16);
                    break;
                case 50:
                    output[i] = Luminance(c);
                    break;
                case 51:
                    output[2 * i] = Luminance(c);
                    output[2 * i + 1] = (byte)(c >>> 24);
                    break;
                default:
                    throw new InvalidDataException("Unsupported PC texel format.");
            }
        }
    }

    private void EncodeGx(ReadOnlySpan<int> pixels, Span<byte> output, int width, int height, byte[]? indices)
    {
        var (tileWidth, tileHeight, bytes) = GxTile;
        Span<int> block = stackalloc int[16];
        for (int y = 0; y < height; y += tileHeight)
        for (int x = 0; x < width; x += tileWidth)
        {
            var tile = output[..bytes];
            output = output[bytes..];
            if (Format == 14)
            {
                // Four 4x4 blocks in each 8x8 CMPR tile. Leave wholly unused blocks intact.
                for (int b = 0; b < 4; b++)
                {
                    int left = x + b % 2 * 4, top = y + b / 2 * 4;
                    if (left >= width || top >= height) continue;
                    for (int i = 0; i < 16; i++)
                        block[i] = pixels[Math.Min(top + i / 4, height - 1) * width + Math.Min(left + i % 4, width - 1)];
                    EncodeColors(block, tile.Slice(b * 8, 8), 14);
                }
                continue;
            }
            for (int j = 0; j < Math.Min(tileHeight, height - y); j++)
            for (int i = 0; i < Math.Min(tileWidth, width - x); i++)
            {
                int p = j * tileWidth + i, c = pixels[(y + j) * width + x + i];
                switch (Format)
                {
                    case 0:
                        int shift = (1 - p % 2) * 4;
                        tile[p / 2] = (byte)((tile[p / 2] & ~(15 << shift)) | ((Luminance(c) + 8) / 17 << shift));
                        break;
                    case 1:
                        tile[p] = Luminance(c);
                        break;
                    case 3:
                        tile[p * 2] = (byte)(c >>> 24);
                        tile[p * 2 + 1] = Luminance(c);
                        break;
                    case 5:
                        BinaryPrimitives.WriteUInt16BigEndian(tile[(p * 2)..], PackRgb5A3(c));
                        break;
                    case 6:
                        tile[p * 2] = (byte)(c >>> 24);
                        tile[p * 2 + 1] = (byte)(c >> 16);
                        tile[32 + p * 2] = (byte)(c >> 8);
                        tile[33 + p * 2] = (byte)c;
                        break;
                    case 9:
                        tile[p] = indices![PackRgb5A3(c)];
                        break;
                    default:
                        throw new InvalidDataException("Unsupported GX texel format.");
                }
            }
        }
    }

    private static ushort PackRgb5A3(int color)
    {
        int a = color >>> 24, r = color >> 16 & 255, g = color >> 8 & 255, b = color & 255;
        return (ushort)((a * 7 + 127) / 255 == 7
            ? 0x8000 | ((r * 31 + 127) / 255 << 10) | ((g * 31 + 127) / 255 << 5) | (b * 31 + 127) / 255
            : ((a * 7 + 127) / 255 << 12) | ((r + 8) / 17 << 8) | ((g + 8) / 17 << 4) | (b + 8) / 17);
    }

    // GX C8 shares one 256-entry RGB5A3 palette across the full mip chain.
    // Weighted median cuts keep frequently used colors when the input exceeds 256 entries.
    private byte[] EncodeGxPalette(ReadOnlySpan<int> pixels, Span<byte> palette)
    {
        var frequencies = new Dictionary<ushort, int>();
        for (int level = 0; level < Mips.Count; level++)
        {
            if (level > 0) pixels = Reduce(pixels, Mips[level - 1], Mips[level]);
            foreach (int pixel in pixels)
            {
                ushort key = PackRgb5A3(pixel);
                frequencies[key] = frequencies.GetValueOrDefault(key) + 1;
            }
        }
        var indices = new byte[65536];
        var colors = frequencies.Keys.ToArray();
        var boxes = new List<(int First, int End, int Shift, long Score)>();
        void AddBox(int first, int end)
        {
            int shift = 0, range = 0, mass = 0;
            for (int channel = 0; channel < 32; channel += 8)
            {
                int min = 255, max = 0;
                for (int i = first; i < end; i++)
                {
                    int value = UnpackRgb5A3(colors[i]) >> channel & 255;
                    min = Math.Min(min, value);
                    max = Math.Max(max, value);
                    if (channel == 0) mass += frequencies[colors[i]];
                }
                if (max - min > range) (shift, range) = (channel, max - min);
            }
            boxes.Add((first, end, shift, (long)range * range * mass));
        }
        AddBox(0, colors.Length);
        while (boxes.Count < Math.Min(colors.Length, 256))
        {
            var box = boxes.MaxBy(b => b.Score);
            if (box.Score == 0) break;
            boxes.Remove(box);
            int Channel(ushort c) => UnpackRgb5A3(c) >> box.Shift & 255;
            Array.Sort(colors, box.First, box.End - box.First, Comparer<ushort>.Create((a, b) => Channel(a).CompareTo(Channel(b))));
            int total = 0;
            for (int i = box.First; i < box.End; i++) total += frequencies[colors[i]];
            int split = box.First, sum = 0;
            do { sum += frequencies[colors[split++]]; } while (split < box.End - 1 && sum * 2 < total);
            AddBox(box.First, split);
            AddBox(split, box.End);
        }
        for (int index = 0; index < boxes.Count; index++)
        {
            var box = boxes[index];
            long a = 0, r = 0, g = 0, b = 0, weight = 0;
            for (int i = box.First; i < box.End; i++)
            {
                ushort key = colors[i];
                indices[key] = (byte)index;
                int c = UnpackRgb5A3(key);
                long n = frequencies[key];
                weight += n;
                a += (c >>> 24) * n;
                r += (c >> 16 & 255) * n;
                g += (c >> 8 & 255) * n;
                b += (c & 255) * n;
            }
            int Average(long value) => (int)((value + weight / 2) / weight);
            var packed = PackRgb5A3(Argb(Average(a), Average(r), Average(g), Average(b)));
            BinaryPrimitives.WriteUInt16BigEndian(palette[(index * 2)..], packed);
        }
        return indices;
    }
}
