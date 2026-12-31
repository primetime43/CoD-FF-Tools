using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace FastFileLib;

/// <summary>Edits verified PS3 IW4 records using offsets from a single source snapshot.</summary>
public static class Mw2Ps3RawFileEditor
{
    public static void Save(byte[] data, string zonePath, string? fastFilePath) =>
        VerifiedZoneSave.Save(GameVersion.MW2, data, zonePath, fastFilePath, Platform.PS3, false, null,
            reopened => Inspect(reopened, out _, out _).Entries.Count);

    public static byte[] Replace(byte[] zone, IReadOnlyDictionary<int, byte[]> replacements,
        bool keepAllocation = false) => Rewrite(zone, replacements, keepAllocation, null, null);

    public static byte[] Add(byte[] zone, string path, byte[] content)
    {
        if (!RawFileScanner.IsSerializedName(path) || path.StartsWith(',') ||
            path.Split('/', '\\').Any(part => part is "" or "." or "..") || path.Contains(':'))
            throw new InvalidDataException("Enter a relative ASCII game path of at most 256 characters.");
        return Rewrite(zone, new Dictionary<int, byte[]>(), false, path, content);
    }

    private static int Read(byte[] data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset));
    private static void Write(byte[] data, int offset, int value) =>
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), value);

    private static ZoneAssetCatalog Inspect(byte[] zone, out int end, out bool extended)
    {
        var catalog = ZoneAssetCatalog.FromZone(zone, GameVersion.MW2, false, false, false);
        var rows = catalog.Entries;
        if (rows.Count == 0 || rows[^1].Body == null || rows.Count != Read(zone, 0x2C) || rows.Any(r => !r.Verified &&
            !(r.TypeName == "snddriverglobals" && Read(zone, r.PoolOffset + 4) != -1)))
            throw new InvalidDataException("MW2 PS3 editing requires a complete asset walk.");
        var walk = catalog.GetIw4Coverage(zone);
        extended = ZoneAssetCatalog.HasExtendedMw2Header(zone, rows[0].PoolOffset, rows.Count, false);
        end = rows[^1].Body!.EndOffset;
        // ZoneBuilder counts from the end of XAssetList. Retail XFile counts from its start.
        if (end != (long)Read(zone, 0) + (extended ? 0x34 : 0x24) ||
            (!extended && (walk == null || walk.Error != null || walk.StoppedAtType != null || walk.EndOffset != end)))
            throw new InvalidDataException("The asset walk did not reach the declared MW2 payload end.");
        return catalog;
    }

    private static byte[] Compress(byte[] content)
    {
        if (content.Length > RawFileScanner.MaxRawFileSize)
            throw new InvalidDataException("Raw file exceeds the supported size.");
        return CompressionHelper.CompressMw2RawFile(content, CompressionLevel.SmallestSize);
    }

    private static byte[] Rewrite(byte[] zone, IReadOnlyDictionary<int, byte[]> replacements,
        bool keepAllocation, string? path, byte[]? addition)
    {
        var rows = Inspect(zone, out int end, out bool extended).Entries;
        var edits = new List<(int Start, int End, byte[] Bytes)>();
        var expected = new Dictionary<int, (string Name, byte[] Data)>();
        int largeDelta = 0;
        // Only inline raw records can move without relocating packed addresses.
        int suffix = rows.Count;
        while (suffix > 0 && rows[suffix - 1] is { TypeName: "rawfile", Level: AssetParseLevel.Full } row &&
               Read(zone, row.PoolOffset + 4) == -1 && !row.IsReference)
            suffix--;

        foreach (var entry in rows)
        {
            if (entry.Body == null) continue; // Stored snddriverglobals has no serialized body.
            int start = entry.Body.StartOffset;
            if (!replacements.TryGetValue(start, out var data)) continue;
            if (entry.TypeName != "rawfile" || entry.IsReference || entry.IsZoneFooter ||
                Read(zone, entry.PoolOffset + 4) != -1 ||
                RawFileScanner.ReadBody(zone, entry.Body, GameVersion.MW2, false) is not { } file)
                throw new InvalidDataException($"No editable inline raw file at 0x{start:X}.");
            expected.Add(entry.Index, (file.Name, data));
            if (file.Data.AsSpan().SequenceEqual(data)) continue;
            if (data.Length > RawFileScanner.MaxRawFileSize)
                throw new InvalidDataException($"Raw file '{file.Name}' exceeds the supported size.");
            bool fixedSize = keepAllocation || entry.Index < suffix;
            byte[] stored = file.WasCompressed ? Compress(data) : data;
            int capacity = file.WasCompressed ? file.CompressedSize : file.DataSize;
            if (fixedSize && (stored.Length > capacity || (!file.WasCompressed && stored.Length != capacity)))
                throw new InvalidDataException($"'{file.Name}' needs {stored.Length} stored bytes. Its allocation is {capacity} bytes. " +
                    "Resizing requires an inline raw-file tail. Plain files in fixed slots must match exactly.");
            int size = fixedSize ? capacity : stored.Length;
            int header = file.DataOffset - start;
            var record = new byte[checked(header + size + (file.WasCompressed ? 0 : 1))];
            zone.AsSpan(start, header).CopyTo(record);
            Write(record, file.SizeOffset - start - 4, file.WasCompressed ? size : 0);
            Write(record, file.SizeOffset - start, data.Length);
            stored.CopyTo(record, header);
            edits.Add((start, file.EndOffset, record));
            largeDelta = checked(largeDelta + size - capacity);
        }
        if (expected.Count != replacements.Count)
            throw new InvalidDataException("A raw file offset is stale or missing.");

        if (path != null)
        {
            var footer = rows[^1];
            if (suffix != 0 || !footer.IsZoneFooter)
                throw new InvalidDataException("Adding a pool slot requires an inline raw-only zone with a verified footer.");
            if (rows.Any(r => string.Equals(r.Body!.Name, path, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Raw file '{path}' already exists.");
            byte[] payload = Compress(addition!);
            var record = new byte[checked(17 + path.Length + payload.Length)];
            Write(record, 0, -1);
            Write(record, 4, payload.Length);
            Write(record, 8, addition!.Length);
            Write(record, 12, -1);
            Encoding.ASCII.GetBytes(path, record.AsSpan(16));
            payload.CopyTo(record, 17 + path.Length);
            edits.Add((footer.PoolOffset, footer.PoolOffset, zone.AsSpan(footer.PoolOffset, 8).ToArray()));
            edits.Add((footer.Body!.StartOffset, footer.Body.StartOffset, record));
            // Retail stores the pool and children in LARGE, the root in TEMP.
            largeDelta = extended ? record.Length : 8 + record.Length - 16;
            expected.Add(footer.Index, (path, addition));
        }

        int delta = edits.Sum(e => e.Bytes.Length - (e.End - e.Start));
        int length = checked(zone.Length + delta);
        if (delta != 0 && zone.Length > end && zone.Length % FastFileConstants.BlockSize == 0 &&
            zone.AsSpan(end).IndexOfAnyExcept((byte)0) < 0)
            length = checked(((end + delta) / FastFileConstants.BlockSize + 1) * FastFileConstants.BlockSize);
        var result = new byte[length];
        int source = 0, dest = 0;
        foreach (var edit in edits.OrderBy(e => e.Start))
        {
            zone.AsSpan(source, edit.Start - source).CopyTo(result.AsSpan(dest));
            dest += edit.Start - source;
            edit.Bytes.CopyTo(result, dest);
            dest += edit.Bytes.Length;
            source = edit.End;
        }
        zone.AsSpan(source, Math.Min(zone.Length - source, length - dest)).CopyTo(result.AsSpan(dest));
        Write(result, 0, checked(Read(zone, 0) + delta));
        int large = checked(Read(zone, FastFileConstants.BlockSizeLargeOffset) + largeDelta);
        if (large < 0) throw new InvalidDataException("Invalid MW2 LARGE allocation.");
        Write(result, FastFileConstants.BlockSizeLargeOffset, large);
        if (path != null) Write(result, 0x2C, rows.Count + 1);

        var reopened = Inspect(result, out int newEnd, out bool newExtended).Entries;
        if (newEnd != end + delta || newExtended != extended || reopened.Count != rows.Count + (path == null ? 0 : 1))
            throw new InvalidDataException("MW2 asset layout changed unexpectedly.");
        foreach (var entry in reopened)
        {
            if (entry.Body == null)
            {
                if (rows[entry.Index].Body != null) throw new InvalidDataException("An asset body disappeared.");
                continue;
            }
            var body = entry.Body;
            if (expected.TryGetValue(entry.Index, out var change))
            {
                if (entry.IsZoneFooter || RawFileScanner.ReadBody(result, body, GameVersion.MW2, false) is not { } file ||
                    file.Name != change.Name || !file.Data.AsSpan().SequenceEqual(change.Data))
                    throw new InvalidDataException($"Could not verify '{change.Name}' after editing.");
                continue;
            }
            var original = rows[Math.Min(entry.Index, rows.Count - 1)];
            var prior = original.Body!;
            if (entry.TypeId != original.TypeId || !zone.AsSpan(prior.StartOffset, prior.EndOffset - prior.StartOffset)
                .SequenceEqual(result.AsSpan(body.StartOffset, body.EndOffset - body.StartOffset)))
                throw new InvalidDataException($"Unexpected change to asset #{entry.Index + 1}.");
        }
        return result;
    }
}
