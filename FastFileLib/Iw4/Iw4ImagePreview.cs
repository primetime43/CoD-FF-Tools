using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib.Iw4;

internal static class Iw4ImagePreview
{
    // Deferred children must finish before linking a material to a texture or locating the pixels.
    internal static void Populate(ZoneReadStreamBlocks blocks, int end)
    {
        foreach (var image in blocks.Images)
        {
            if (image.StorageFlag is 1 or 2 && image.LoadDef?.Kind == PointerKind.Null)
            {
                image.StreamLevels = ReadStreamLevels(image);
                if (image.StreamLevels.Count > 0 && image.EbootRootPrefix[3] == 0 &&
                    (image.EbootRootPrefix[0] & 0x9F) is 0x86 or 0x87 or 0x88)
                    image.StreamTexture = new(image);
            }
            else if (image.StorageFlag == 0)
                image.Preview = Describe(image, end);
        }

        foreach (var material in blocks.Materials)
        {
            if (material.TextureTable?.Result is not { } textures) continue;
            foreach (var texture in textures)
            {
                var image = texture.Semantic == MaterialTextureSemantic.TS_WATER_MAP
                    ? texture.Info?.Water?.Result?.Image?.Result : texture.Info?.Image?.Result;
                image?.MaterialUses.Add(new(material.Offset, material.GetDisplayName ?? string.Empty, texture.Semantic));
            }
        }
    }

    private static int BytesPerUnit(int format, uint remap) => (format, remap) switch
    {
        (0x8B, 0x01AAAB) => 2,
        (0x86, 0x01AA56 or 0x0156AA or 0x01A9AA) => 8,
        _ => Ps3TextureLayout.BytesPerUnit(format, remap)
    };

    // Four eight-byte records at +0x2C. The low 26 bits give the complete payload size
    // at that resolution, not the difference from the preceding level.
    private static IReadOnlyList<ImageStreamLevel> ReadStreamLevels(GfxImage image)
    {
        var root = image.EbootRootPrefix.AsSpan();
        if (root[2] != 2 || root[3] > 1) return [];
        int format = root[0] & 0x9F;
        int bytes = BytesPerUnit(format, BinaryPrimitives.ReadUInt32BigEndian(root[4..]) & 0x00FF_FFFF);
        if (bytes == 0) return [];
        var levels = new List<ImageStreamLevel>(4);
        var suffix = image.EbootRootSuffix.AsSpan();
        for (int offset = 0; offset < suffix.Length; offset += 8)
        {
            var entry = suffix[offset..];
            int width = BinaryPrimitives.ReadUInt16BigEndian(entry);
            int height = BinaryPrimitives.ReadUInt16BigEndian(entry[2..]);
            uint packed = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
            if (width == 0 && height == 0 && packed == 0) continue;
            if (offset != levels.Count * 8) return []; // Header slots must retain their ordinal.
            int count = (int)(packed >> 26);
            int size = (int)(packed & 0x03FF_FFFF);
            if (width == 0 || height == 0 || count == 0 ||
                count > 1 + BitOperations.Log2((uint)Math.Max(width, height)))
                return [];
            long stride = Ps3TextureLayout.FaceStride(format, bytes, width, height, 1, count, null);
            if (size != stride * (root[3] == 1 ? 6 : 1)) return [];
            levels.Add(new(width, height, count, size));
        }
        return levels;
    }

    private static WaWModelImage? Describe(GfxImage image, int end)
    {
        if (image.LoadDef is not { Kind: PointerKind.Inline, Result: { ResourceSize: > 0 } def } pixels ||
            pixels.SourceOffset < 0 || pixels.SourceLength != def.ResourceSize || pixels.SourceOffset > end - def.ResourceSize ||
            image.Width is 0 or > 4096 || image.Height is 0 or > 4096 || image.Depth != 1 ||
            def.LevelCount == 0 || def.LevelCount > 1 + BitOperations.Log2((uint)Math.Max(image.Width, image.Height)))
            return null;

        var root = image.EbootRootPrefix.AsSpan();
        if (root[2] != 2 || root[3] > 1) return null;
        bool cube = root[3] == 1;
        int format = root[0] & 0x9F;
        uint remap = BinaryPrimitives.ReadUInt32BigEndian(root[4..]) & 0x00FF_FFFF;
        int bytes = BytesPerUnit(format, remap);
        if (bytes == 0) return null;
        uint pitch = BinaryPrimitives.ReadUInt32BigEndian(root[16..]);
        if (bytes < 8 && (pitch == 0
            ? !BitOperations.IsPow2(image.Width) || !BitOperations.IsPow2(image.Height)
            : pitch != image.Width * bytes || def.LevelCount != 1))
            return null;
        var levels = new WaWImageMip[def.LevelCount];
        long stride = Ps3TextureLayout.FaceStride(format, bytes, image.Width, image.Height, 1, levels.Length, levels);
        if (stride * (cube ? 6 : 1) != def.ResourceSize) return null;
        return new WaWModelImage(image.DisplayName, (uint)image.NamePtr!.Raw, image.Offset,
            pixels.SourceOffset + def.ResourceSize, format, pitch, cube, false, levels, (int)stride)
        {
            FileOffset = pixels.SourceOffset, ChannelRemap = remap, PreviewOnly = true
        };
    }
}
