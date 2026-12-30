using System.Buffers.Binary;

namespace FastFileLib.Iw4;

/// <summary>Inferred external storage. StoredEnd is exclusive. AddedBytes excludes lower levels.</summary>
public sealed record ImageStreamRange(uint ArchiveId, uint StoredStart, uint StoredEnd,
    uint BlockSkip, uint LogicalStart, int AddedBytes);

public static class Iw4ImageStreams
{
    // The table has no image names. Only associate slots when the entire walk and table agree.
    public static string? AttachFile(Iw4ZoneReadResult walk, string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            return Attach(walk, file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    public static string? Attach(Iw4ZoneReadResult walk, Stream file)
    {
        if (!walk.ReachedPayloadEnd) return "Incomplete zone walk.";
        var header = Mw2ConsoleHeader.Read(file);
        if (header == null) return "Invalid MW2 console header.";
        var images = walk.Images.Where(i => i.StorageFlag is 1 or 2).ToArray();
        if (header.EntryCount != images.Length * 4L)
            return $"Found {header.EntryCount} stream entries for {images.Length} images.";

        file.Position = Mw2ConsoleHeader.EntriesStart;
        Span<byte> entry = stackalloc byte[Mw2ConsoleHeader.EntrySize];
        var pending = new List<(ImageStreamLevel Level, ImageStreamRange Range)>();
        var boundaries = new Dictionary<(uint Archive, long Logical), uint>();
        foreach (var image in images)
        {
            int previous = 0;
            for (int slot = 0; slot < 4; slot++)
            {
                file.ReadExactly(entry);
                if (slot >= image.StreamLevels.Count)
                {
                    if (slot == 0 || entry.ContainsAnyExcept((byte)0))
                        return $"Stream slot mismatch at image 0x{image.Offset:X}, slot {slot}.";
                    continue;
                }
                var level = image.StreamLevels[slot];
                uint id = BinaryPrimitives.ReadUInt32BigEndian(entry);
                uint start = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
                uint end = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
                uint skip = BinaryPrimitives.ReadUInt32BigEndian(entry[12..]);
                uint logical = BinaryPrimitives.ReadUInt32BigEndian(entry[16..]);
                int added = level.ByteCount - previous;
                // Multiple levels can share a stored block. The two coordinate systems must
                // agree at every repeated 64 KiB boundary, including the rounded-up end.
                long limit = (logical + (long)added + 65535) & ~65535L;
                if (id == 0 || start >= end || skip != (logical & 0xFFFF) || added <= 0 ||
                    !Matches(id, logical - skip, start) || !Matches(id, limit, end))
                    return $"Invalid stream range at image 0x{image.Offset:X}, slot {slot}.";
                pending.Add((level, new(id, start, end, skip, logical, added)));
                previous = level.ByteCount;
            }
        }
        foreach (var archive in pending.GroupBy(p => p.Range.ArchiveId))
        {
            long previousEnd = 0;
            foreach (var (_, range) in archive.OrderBy(p => p.Range.LogicalStart))
            {
                if (range.LogicalStart < previousEnd)
                    return $"Overlapping logical image data in archive {archive.Key}.";
                previousEnd = (long)range.LogicalStart + range.AddedBytes;
            }
        }
        foreach (var (level, range) in pending) level.Range = range;
        return null;

        bool Matches(uint id, long logical, uint stored) =>
            boundaries.TryAdd((id, logical), stored) || boundaries[(id, logical)] == stored;
    }
}
