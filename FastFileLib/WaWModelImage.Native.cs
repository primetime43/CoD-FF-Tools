using System.Buffers.Binary;

namespace FastFileLib;

public sealed partial class WaWModelImage
{
    public Platform NativePlatform { get; private init; } = Platform.PS3;
    private int PaletteBytes => NativePlatform == Platform.Wii && Format == 9 ? 512 : 0;
    internal WaWPcTextureSet.Texture? External { get; set; }
    public string? ExternalSource => External?.Source;
    public bool HasPixels => FileOffset >= 0 || External != null;
    private string? MissingPixels { get; init; }
    public string? UnavailableReason => External == null ? MissingPixels : null;
    public bool CanLoadExternal { get; private init; }

    // The PC load definition follows the name. Wii stores its GX descriptor in the root.
    internal static WaWModelImage ReadNative(byte[] zone, int h, int payload, int end, string name, bool pc)
    {
        uint Word(int p) => FastFileConstants.ReadUInt32(zone, p, pc);
        ushort Half(int p) => pc ? BinaryPrimitives.ReadUInt16LittleEndian(zone.AsSpan(p))
            : BinaryPrimitives.ReadUInt16BigEndian(zone.AsSpan(p));
        int dimensions = h + (pc ? 0x18 : 0x3C);
        int width = Half(dimensions), height = Half(dimensions + 2), depth = Half(dimensions + 4);
        bool cube = Word(h) == 5;
        bool load = pc && end - payload >= 16;
        int format = pc ? load ? (int)Word(payload + 8) : -1 : zone[h + 8];
        int start = pc ? payload + 16 : payload;
        int size = pc ? load ? end - start : 0 : (int)Word(h + 0x38);
        int palette = !pc && format == 9 ? 512 : 0;
        bool external = false;
        string? unavailable = null;
        var levels = new List<WaWImageMip>();
        int stride = 0;
        if (name.StartsWith(','))
            unavailable = "External reference. Open a FastFile containing the image definition.";
        else if (size == 0 || !pc && Word(h + 0x44) != uint.MaxValue)
        {
            external = load && Word(h) == 3 && width is > 0 and <= 4096 && height is > 0 and <= 4096 &&
                depth == 1 && Half(payload + 2) == width && Half(payload + 4) == height &&
                Half(payload + 6) == depth && name.Length > 0 && PcLevelSize(format, width, height) > 0;
            unavailable = external ? "Load the matching .iwd or .iwi file from Images to preview this texture."
                : "No supported pixel data in this FastFile.";
        }
        else if (Word(h) is not (3 or 5) || width is < 1 or > 4096 || height is < 1 or > 4096 || depth != 1 ||
            Half(pc ? payload + 2 : h + 4) != width || Half(pc ? payload + 4 : h + 6) != height ||
            pc && (Half(payload + 6) != depth || zone[payload] > 1) || size < 0 || size > end - start)
            unavailable = "Unsupported or inconsistent image dimensions or level count.";
        else
        {
            bool mipmapped = pc ? zone[payload] == 0 : zone[h + 9] != 0;
            int w = width, t = height;
            while (true)
            {
                int length = pc ? PcLevelSize(format, w, t)
                    : GxLevelSize(format, w, t);
                if (length == 0 || length > size - stride) break;
                levels.Add(new(w, t, 1, stride, length));
                stride += length;
                if (!mipmapped || w == 1 && t == 1) break;
                w = Math.Max(1, w / 2);
                t = Math.Max(1, t / 2);
            }
            if (levels.Count == 0 || stride * (cube ? 6 : 1) + palette != size ||
                mipmapped && (levels[^1].Width != 1 || levels[^1].Height != 1) ||
                palette > 0 && (cube || Word(h + 0x10) != uint.MaxValue || end - start != size + 28 ||
                    Word(end - 12) != stride))
                unavailable = "Unsupported texture format or incomplete mip chain.";
        }

        if (unavailable != null)
        {
            levels.Clear();
            stride = 0;
        }
        return new(name, Word(h + (pc ? 0x20 : 0x50)), h, end, format, 0, cube, false, levels.AsReadOnly(), stride)
        {
            NativePlatform = pc ? Platform.PC : Platform.Wii, FileOffset = unavailable == null ? start : -1,
            Width = width, Height = height, Depth = depth, CanLoadExternal = external, MissingPixels = unavailable
        };
    }

    private static int GxLevelSize(int format, int width, int height)
    {
        int x = (width + 7) / 8, y = (height + 7) / 8;
        int u = (width + 3) / 4, v = (height + 3) / 4;
        return format switch
        {
            0 or 14 => x * y * 32,
            1 or 9 => x * v * 32,
            3 or 5 => u * v * 32,
            6 => u * v * 64,
            _ => 0
        };
    }

    private string NativeFormatName => Name?.StartsWith(',') == true ? "—" : NativePlatform == Platform.Wii ? Format switch
    {
        0 => "I4", 1 => "I8", 3 => "IA8", 5 => "RGB5A3", 6 => "RGBA8", 9 => "C8", 14 => "CMPR",
        _ => $"GX 0x{Format:X2}"
    } : Format switch
    {
        21 => "A8R8G8B8", 22 => "X8R8G8B8", 50 => "L8", 51 => "A8L8",
        0x31545844 => "DXT1", 0x33545844 => "DXT3", 0x35545844 => "DXT5", -1 => "—",
        _ => $"0x{Format:X}"
    };

    internal static int PcLevelSize(int format, int width, int height) => format switch
    {
        21 or 22 => width * height * 4,
        50 => width * height,
        51 => width * height * 2,
        0x31545844 => ((width + 3) / 4) * ((height + 3) / 4) * 8,
        0x33545844 or 0x35545844 => ((width + 3) / 4) * ((height + 3) / 4) * 16,
        _ => 0
    };

    private static int PcDxt(int format) => format switch
    {
        0x31545844 => 0x86, 0x33545844 => 0x87, 0x35545844 => 0x88, _ => 0
    };

    private static int[] DecodePc(ReadOnlySpan<byte> bytes, int width, int height, int format)
    {
        var output = new int[width * height];
        int dxt = PcDxt(format);
        if (dxt != 0)
        {
            DecodeBlocks(bytes, output, width, height, dxt);
            return output;
        }
        for (int i = 0; i < output.Length; i++)
            output[i] = format switch
            {
                21 => BinaryPrimitives.ReadInt32LittleEndian(bytes[(i * 4)..]),
                22 => BinaryPrimitives.ReadInt32LittleEndian(bytes[(i * 4)..]) | unchecked((int)0xFF000000),
                50 => Argb(255, bytes[i], bytes[i], bytes[i]),
                51 => Argb(bytes[i * 2 + 1], bytes[i * 2], bytes[i * 2], bytes[i * 2]),
                _ => throw new InvalidDataException("Unknown PC texture format.")
            };
        return output;
    }

    private int[] DecodeNative(ReadOnlySpan<byte> zone, int offset, WaWImageMip mip)
    {
        int w = mip.Width, h = mip.Height;
        var bytes = zone.Slice(offset, (int)mip.Size);
        if (NativePlatform == Platform.PC) return DecodePc(bytes, w, h, Format);
        var palette = PaletteBytes == 0 ? default : zone.Slice(FileOffset + FaceStride, PaletteBytes);
        return DecodeGx(bytes, w, h, palette);
    }

    private (int Width, int Height, int Bytes) GxTile =>
        (Format is 0 or 1 or 9 or 14 ? 8 : 4, Format is 0 or 14 ? 8 : 4, Format == 6 ? 64 : 32);

    private int[] DecodeGx(ReadOnlySpan<byte> bytes, int w, int h, ReadOnlySpan<byte> palette)
    {
        var output = new int[w * h];
        var (tileWidth, tileHeight, tileSize) = GxTile;
        int cursor = 0;
        for (int y = 0; y < h; y += tileHeight)
        for (int x = 0; x < w; x += tileWidth, cursor += tileSize)
        {
            var tile = bytes.Slice(cursor, tileSize);
            if (Format == 14)
            {
                DecodeCmpr(tile, output, x, y, w, h);
                continue;
            }
            for (int j = 0; j < Math.Min(tileHeight, h - y); j++)
            for (int i = 0; i < Math.Min(tileWidth, w - x); i++)
            {
                int p = j * tileWidth + i;
                output[(y + j) * w + x + i] = Format switch
                {
                    0 => Intensity(((tile[p / 2] >> ((1 - p % 2) * 4)) & 15) * 17),
                    1 => Intensity(tile[p]),
                    3 => Intensity(tile[p * 2 + 1], tile[p * 2]),
                    5 => Rgb5A3(tile[(2 * p)..]),
                    6 => Argb(tile[p * 2], tile[p * 2 + 1], tile[32 + p * 2], tile[33 + p * 2]),
                    9 => Rgb5A3(palette[(tile[p] * 2)..]),
                    _ => throw new InvalidDataException("Unknown GX texture format.")
                };
            }
        }
        return output;

        static int Intensity(int value, int alpha = 255) => Argb(alpha, value, value, value);
        static int Rgb5A3(ReadOnlySpan<byte> data) => UnpackRgb5A3(BinaryPrimitives.ReadUInt16BigEndian(data));
    }

    private static int UnpackRgb5A3(int word) => (word & 0x8000) != 0
        ? Argb(255, (word >> 10 & 31) * 255 / 31, (word >> 5 & 31) * 255 / 31, (word & 31) * 255 / 31)
        : Argb((word >> 12) * 255 / 7, (word >> 8 & 15) * 17, (word >> 4 & 15) * 17, (word & 15) * 17);

    private static void CmprPalette(ushort a, ushort b, Span<int> colors)
    {
        colors[0] = From565(a);
        colors[1] = From565(b);
        colors[2] = a > b ? Mix(colors[0], colors[1], 5, 3) : Mix(colors[0], colors[1], 1, 1);
        colors[3] = a > b ? Mix(colors[0], colors[1], 3, 5) : colors[2] & 0xFFFFFF;
    }

    private static void DecodeCmpr(ReadOnlySpan<byte> tile, int[] pixels, int x, int y, int w, int h)
    {
        Span<int> colors = stackalloc int[4];
        for (int block = 0; block < 4; block++)
        {
            int left = x + block % 2 * 4, top = y + block / 2 * 4;
            var data = tile[(block * 8)..];
            ushort a = BinaryPrimitives.ReadUInt16BigEndian(data), b = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
            CmprPalette(a, b, colors);
            for (int j = 0; j < Math.Min(4, h - top); j++)
            for (int i = 0; i < Math.Min(4, w - left); i++)
                pixels[(top + j) * w + left + i] = colors[data[4 + j] >> (6 - 2 * i) & 3];
        }
    }
}
