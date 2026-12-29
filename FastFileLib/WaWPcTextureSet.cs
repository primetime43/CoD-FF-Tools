using System.Buffers.Binary;
using System.IO.Compression;

namespace FastFileLib;

/// <summary>Read-only PC texture providers for a single open WaW document.</summary>
public sealed class WaWPcTextureSet
{
    private const int HeaderSize = 28;
    private const int MaxImageBytes = 90 * 1024 * 1024;
    private const int MaxSetBytes = 256 * 1024 * 1024;
    internal sealed record Texture(string Source, int Width, int Height, int Format, byte[] Bytes,
        IReadOnlyList<WaWImageMip> Levels)
    {
        public bool Matches(WaWModelImage image) => image.CanLoadExternal &&
            Width == image.Width && Height == image.Height && Format == image.Format;
    }

    private readonly Dictionary<string, Texture> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _issues = [];
    public int Count => _images.Count;
    public IReadOnlyList<string> Issues => _issues;

    private WaWPcTextureSet() { }

    public static WaWPcTextureSet Load(IEnumerable<string> paths, IEnumerable<WaWModelImage> images)
    {
        var requested = images.Where(i => i.CanLoadExternal)
            .ToLookup(i => i.Name!, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new WaWPcTextureSet();
        int remaining = MaxSetBytes;
        foreach (string path in paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string file = Path.GetFileName(path);
            if (path.EndsWith(".iwi", StringComparison.OrdinalIgnoreCase))
                Read(Path.GetFileNameWithoutExtension(path), file, new FileInfo(path).Length, () => File.OpenRead(path));
            else if (path.EndsWith(".iwd", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = ZipFile.OpenRead(path);
                foreach (var entry in archive.Entries)
                {
                    // Compare complete logical paths. Never extract entries or construct a disk path from a game name.
                    string key = entry.FullName.Replace('\\', '/');
                    if (!key.StartsWith("images/", StringComparison.OrdinalIgnoreCase) ||
                        !key.EndsWith(".iwi", StringComparison.OrdinalIgnoreCase) || key.Length <= 11) continue;
                    Read(key[7..^4], $"{file} / {key}", entry.Length, entry.Open);
                }
            }
            else throw new InvalidDataException($"Select a WaW PC .iwd archive or .iwi image. Unsupported file {file}.");
        }
        return result;

        void Read(string name, string source, long length, Func<Stream> open)
        {
            if (!requested.Contains(name)) return;
            if (!seen.Add(name))
            {
                if (result._images.Remove(name, out var previous)) remaining += previous.Bytes.Length;
                result._issues.Add($"{name} appears more than once. Select only one provider for this image.");
                return;
            }
            if (length is < HeaderSize or > MaxImageBytes || length > remaining)
            {
                result._issues.Add($"{source} has an invalid size or exceeds the 256 MiB preview budget.");
                return;
            }
            try
            {
                using var input = open();
                var bytes = new byte[(int)length];
                input.ReadExactly(bytes);
                if (input.ReadByte() != -1) throw new InvalidDataException("Unexpected data after the declared size.");
                var texture = Parse(source, bytes);
                if (!requested[name].Any(texture.Matches))
                    throw new InvalidDataException("Dimensions or pixel format differ from the FastFile.");
                result._images.Add(name, texture);
                remaining -= bytes.Length;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                result._issues.Add($"{source} — {ex.Message}");
            }
        }
    }

    /// <summary>Replace preview bindings only. The FastFile's offsets and payloads remain unchanged.</summary>
    public int Apply(IEnumerable<WaWModelImage> images)
    {
        int bound = 0;
        foreach (var image in images.Where(i => i.CanLoadExternal))
        {
            image.External = _images.TryGetValue(image.Name!, out var texture) && texture.Matches(image) ? texture : null;
            if (image.External != null) bound++;
        }
        return bound;
    }

    public static void Clear(IEnumerable<WaWModelImage> images)
    {
        foreach (var image in images) image.External = null;
    }

    private static Texture Parse(string source, byte[] data)
    {
        int Half(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
        int Size(int level) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12 + 4 * level));
        if (!data.AsSpan(0, 4).SequenceEqual("IWi\x06"u8))
            throw new InvalidDataException("Expected an IWi version 6 header.");
        int width = Half(6), height = Half(8);
        if (width is < 1 or > 4096 || height is < 1 or > 4096 || Half(10) != 1 || (data[5] & 0x0C) != 0)
            throw new InvalidDataException("Only 2D images up to 4096 × 4096 are supported.");
        int format = data[4] switch
        {
            1 => 21, 3 => 51, 4 => 50, 11 => 0x31545844, 12 => 0x33545844, 13 => 0x35545844,
            _ => throw new InvalidDataException($"Unsupported IWI format 0x{data[4]:X2}.")
        };
        var levels = new List<WaWImageMip>();
        // IWI stores the full-size level last. Each picmip size includes the header.
        int end = data.Length;
        for (int w = width, h = height; ; w = Math.Max(1, w / 2), h = Math.Max(1, h / 2))
        {
            if (levels.Count < 4 && Size(levels.Count) != end)
                throw new InvalidDataException($"Incorrect picmip size for level {levels.Count}.");
            int length = WaWModelImage.PcLevelSize(format, w, h);
            end -= length;
            if (end < HeaderSize) throw new InvalidDataException("Truncated pixel data.");
            levels.Add(new(w, h, 1, end, length));
            if ((data[5] & 2) != 0 || (w == 1 && h == 1)) break;
        }
        if (end != HeaderSize) throw new InvalidDataException("The mip chain does not match the payload length.");
        return new(source, width, height, format, data, levels.AsReadOnly());
    }
}
