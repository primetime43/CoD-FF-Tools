namespace FastFileLib;

internal static class Ps3TextureLayout
{
    internal static int BytesPerUnit(int format, uint remap) => (format, remap) switch
    {
        (0x81, 0x01A9FF) => 1,
        (0x8B, 0x01AAFE) => 2,
        (0x85 or 0x9E, 0x01AAE4) => 4,
        (0x86, 0x01AAE4) => 8,
        (0x87 or 0x88, 0x01AAE4) => 16,
        _ => 0
    };

    // PS3 packs the mip levels together, then aligns each complete face to 128 bytes.
    public static long FaceStride(int format, int bytesPerUnit, int width, int height, int depth,
        int mipCount, WaWImageMip[]? levels)
    {
        bool compressed = format is >= 0x86 and <= 0x88;
        long size = 0;
        for (int i = 0; i < mipCount; i++)
        {
            int columns = compressed ? (width + 3) / 4 : width;
            int rows = compressed ? (height + 3) / 4 : height;
            long bytes = (long)columns * rows * depth * bytesPerUnit;
            if (levels != null) levels[i] = new(width, height, depth, size, bytes);
            size += bytes;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            depth = Math.Max(1, depth / 2);
        }
        return (size + 127) & ~127L;
    }
}
