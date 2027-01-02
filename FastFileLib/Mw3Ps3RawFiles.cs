using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace FastFileLib;

/// <summary>Offline editing of inline, compressed text in IW5 PS3 patch zones.</summary>
public sealed class Mw3Ps3RawFiles
{
    public const string Extension = ".mw3.zone";
    public sealed record Entry(string Name, string Text, int Offset, int Capacity, int SizeOffset);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly byte[] zone;
    public IReadOnlyList<Entry> Files { get; }

    private static int Word(byte[] bytes, int at) => BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(at, 4));

    public static Mw3Ps3RawFiles Open(string path) =>
        new(path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)
            ? File.ReadAllBytes(path) : FastFileProcessor.ReadMw3Ps3Patch(File.ReadAllBytes(path)));

    public IReadOnlyList<RawFileLocation> Locations { get; }
    public ZoneAssetCatalog Catalog { get; }

    public Mw3Ps3RawFiles(byte[] bytes)
    {
        zone = bytes;
        if (bytes.Length < 56 || Word(bytes, 0) < 16 || Word(bytes, 0) > bytes.Length - 40)
            throw new InvalidDataException("Invalid MW3 PS3 zone size.");
        int end = 40 + Word(bytes, 0);
        if (!ZoneAssetPool.TryLocate(bytes, GameVersion.MW3, false, false, false, out _, out int pool))
            throw new InvalidDataException("Invalid MW3 asset list.");
        int assets = Word(bytes, 48);
        if (pool > end || assets > (end - pool) / 8) throw new InvalidDataException("Truncated MW3 asset table.");
        int expected = 0;
        for (int i = 0; i < assets; i++)
        {
            if (Word(bytes, pool + i * 8) != 0x25) continue;
            if (Word(bytes, pool + i * 8 + 4) != -1)
                throw new InvalidDataException("External MW3 raw files are unsupported.");
            expected++;
        }

        // Mixed zones lack a complete IW5 walker. Match the observed name + zlib
        // framing, require both inline fields and reconcile with the whole pool.
        var files = new List<Entry>();
        var locations = new List<RawFileLocation>();
        int start = pool + assets * 8;
        for (int pos = start + 17; expected > 0 && pos < end - 1; pos++)
        {
            if (bytes[pos - 1] != 0 || !FastFileConstants.HasZlibHeader(bytes, pos)) continue;
            int name = pos - 1;
            while (name > start + 16 && bytes[name - 1] is >= 32 and <= 126) name--;
            if (name == pos - 1 || Word(bytes, name - 16) != -1 || Word(bytes, name - 4) != -1) continue;
            // This inline layout matches the 16-byte IW4 console header.
            var raw = RawFileScanner.TryParseAt(bytes, name - 16, GameVersion.MW2, isPC: false);
            if (raw == null || !raw.WasCompressed || raw.DataOffset != pos || raw.CompressedSize > end - pos ||
                raw.Data.Contains((byte)0) || (files.Count > 0 && name - 16 < files[^1].Offset + files[^1].Capacity))
                throw new InvalidDataException($"Invalid MW3 compressed text record at 0x{name - 16:X}.");
            locations.Add(raw);
            files.Add(new(raw.Name, Utf8.GetString(raw.Data), pos, raw.CompressedSize, raw.SizeOffset));
            pos += raw.CompressedSize - 1;
        }
        if (files.Count != expected)
            throw new InvalidDataException($"Found {files.Count} compressed text bodies for {expected} MW3 raw files. Editing disabled.");
        Files = files.AsReadOnly();
        Locations = locations.AsReadOnly();
        var bodies = new List<ZoneAssetBody>();
        CheckLeadingRecords(pool, assets, start, end, bodies);
        Catalog = ZoneAssetCatalog.Read(bytes, pool, assets, GameVersion.MW3, bodies: bodies);
    }

    private void CheckLeadingRecords(int pool, int assets, int cursor, int end, List<ZoneAssetBody> bodies)
    {
        int index = 0;
        for (int i = 0; i < assets; i++)
        {
            int type = Word(zone, pool + i * 8);
            if (type == 0x25)
            {
                var raw = Files[index++];
                if (raw.SizeOffset != cursor + 8)
                    throw new InvalidDataException($"Unexpected MW3 raw file position for {raw.Name}.");
                bodies.Add(new(pool + i * 8, 0x25, cursor, raw.Offset + raw.Capacity, raw.Name,
                    Verified: true, Full: true, Editable: true, Detail: "Fixed compressed allocation"));
                cursor = raw.Offset + raw.Capacity;
                continue;
            }
            if (type != 0x26) return; // No layout for the remaining mixed assets.
            if (end - cursor < 24 || Word(zone, cursor) != -1 || Word(zone, cursor + 16) != -1 ||
                Word(zone, cursor + 20) != -1 || Word(zone, pool + i * 8 + 4) != -1)
                throw new InvalidDataException("Unsupported MW3 compiled script header.");
            int nameEnd = Array.IndexOf(zone, (byte)0, cursor + 24, end - cursor - 24);
            int compressed = Word(zone, cursor + 4), bytecode = Word(zone, cursor + 12);
            if (nameEnd < 0 || compressed < 0 || bytecode < 0 || compressed + (long)bytecode > end - nameEnd - 1)
                throw new InvalidDataException("Invalid MW3 compiled script lengths.");
            int next = nameEnd + 1 + compressed + bytecode;
            bodies.Add(new(pool + i * 8, 0x26, cursor, next,
                Encoding.ASCII.GetString(zone, cursor + 24, nameEnd - cursor - 24),
                Verified: true, Detail: "Compiled script (read only)"));
            cursor = next;
        }
        if (assets > 0 && cursor != end) throw new InvalidDataException("Unexpected data after MW3 script and raw file records.");
    }

    public void Save(string path, IReadOnlyList<string> texts)
    {
        if (!path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Choose a file ending in {Extension}.");
        if (texts.Count != Files.Count) throw new ArgumentException("Raw file count changed.");
        byte[] output = (byte[])zone.Clone();
        for (int i = 0; i < Files.Count; i++)
        {
            var file = Files[i];
            if (texts[i] == file.Text) continue;
            byte[] content = Utf8.GetBytes(texts[i]);
            if (content.Length > RawFileScanner.MaxRawFileSize || content.Contains((byte)0))
                throw new InvalidDataException($"Unsupported text size or embedded null in {file.Name}.");
            byte[] compressed = CompressionHelper.CompressMw2RawFile(content, CompressionLevel.SmallestSize);
            if (compressed.Length > file.Capacity)
                throw new InvalidDataException($"{file.Name} needs {compressed.Length} compressed bytes. Only {file.Capacity} fit.");
            var slot = output.AsSpan(file.Offset, file.Capacity);
            slot.Clear();
            compressed.CopyTo(slot);
            BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(file.SizeOffset), content.Length);
        }

        string staging = path + "." + Guid.NewGuid().ToString("N") + Extension;
        try
        {
            File.WriteAllBytes(staging, output);
            var reopened = Open(staging);
            if (!reopened.zone.AsSpan().SequenceEqual(output) ||
                !reopened.Files.Select(f => f.Text).SequenceEqual(texts) ||
                !reopened.Files.Select(f => f.Name).SequenceEqual(Files.Select(f => f.Name)))
                throw new InvalidDataException("MW3 zone failed reopen verification.");
            File.Move(staging, path, true);
        }
        finally { File.Delete(staging); }
    }
}
