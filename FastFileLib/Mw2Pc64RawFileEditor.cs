using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace FastFileLib;

/// <summary>Replace verified inline text in a Steam IW4 zone. All offsets refer to the input snapshot.</summary>
public static class Mw2Pc64RawFileEditor
{
    internal sealed class Trace
    {
        internal HashSet<int> Pointers { get; } = [];
        internal Dictionary<int, int> Buffers { get; } = [];
    }

    public static Encoding TextEncoding(byte[] bytes) => System.Text.Unicode.Utf8.IsValid(bytes)
        ? new UTF8Encoding(false, true)
        : CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback) ?? throw new InvalidOperationException("Windows-1252 is unavailable.");

    internal static bool IsText(byte[] bytes)
    {
        foreach (byte b in bytes)
            if (b < 32 && b is not (9 or 10 or 13)) return false;
        return true;
    }

    private const int VirtualSize = 0x14;
    private const int VirtualBase = 0x30000000;

    internal static ZoneAssetCatalog Catalog(byte[] zone, int table, int count, Trace? trace = null)
    {
        var bodies = Mw2Pc64AssetReader.Read(zone, table, count, trace).ToArray();
        if (bodies.Length == count)
        {
            bool movable = true;
            for (int i = bodies.Length - 1; i >= 0; i--)
            {
                var body = bodies[i];
                // Passes and world/model allocations can require other alignment rules.
                movable &= body.TypeId switch
                {
                    27 or 11 => body.Full,
                    36 => body.Full || body.HasSharedFooterName,
                    9 => zone.AsSpan(body.StartOffset + 24, 384).IndexOfAnyExcept((byte)0) < 0,
                    5 => BinaryPrimitives.ReadUInt64LittleEndian(zone.AsSpan(body.StartOffset + 88)) < ulong.MaxValue - 1,
                    _ => false
                };
                if (body.TypeId == 36 && body.CanResizeRawFile)
                    bodies[i] = body with { CanResizeRawFile = movable };
            }
        }
        else
        {
            for (int i = 0; i < bodies.Length; i++)
                if (bodies[i].Editable) bodies[i] = bodies[i] with { Editable = false, CanResizeRawFile = false };
        }
        return ZoneAssetCatalog.Read(zone, table, count, GameVersion.MW2, isPC: true, bodies: bodies);
    }

    private static ZoneAssetCatalog Inspect(byte[] zone, Trace? trace = null)
    {
        if (!Mw2Pc64ZoneLayout.MatchesHeader(zone) ||
            !ZoneAssetPool.TryLocate(zone, GameVersion.MW2, false, true, false, out _, out int table))
            throw new InvalidDataException("Expected a 64-bit MW2 PC zone.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(zone.AsSpan(Mw2Pc64ZoneLayout.Layout.AssetCountOffset));
        var catalog = Catalog(zone, table, count, trace);
        if (catalog.Total.Verified != count)
            throw new InvalidDataException("Raw file editing requires a complete 64-bit asset walk.");
        return catalog;
    }

    private sealed record Edit(RawFileLocation File, byte[] Data, byte[] Stored, int Delta, int Address);

    public static byte[] Replace(byte[] zone, IReadOnlyDictionary<int, byte[]> replacements)
    {
        var trace = new Trace();
        var catalog = Inspect(zone, trace);
        var edits = new List<Edit>();
        var targets = catalog.Entries.Where(e => e.Editable && !e.IsZoneFooter).ToDictionary(e => e.Body!.StartOffset);
        foreach (var (offset, data) in replacements.OrderBy(p => p.Key))
        {
            if (!targets.TryGetValue(offset, out var entry) ||
                RawFileScanner.ReadBody(zone, entry.Body!, GameVersion.MW2, true) is not { } file)
                throw new InvalidDataException($"No editable 64-bit text raw file at 0x{offset:X}.");
            if (data.Length > RawFileScanner.MaxRawFileSize || !IsText(data))
                throw new InvalidDataException($"{file.Name} requires text without binary control characters within the raw file size limit.");
            if (file.Data.AsSpan().SequenceEqual(data)) continue;
            byte[] stored = file.WasCompressed
                ? CompressionHelper.CompressMw2RawFile(data, CompressionLevel.SmallestSize) : data;
            int delta = stored.Length - (file.WasCompressed ? file.CompressedSize : file.DataSize);
            // Preserve the residue of every subsequent 4- and 8-byte allocation.
            // The zlib stream may finish before the end of the reserved buffer.
            if (file.WasCompressed) delta = (Math.Max(delta, 0) + 7) & ~7;
            bool known = trace.Buffers.TryGetValue(offset, out int address);
            if (delta != 0 && (!entry.Body!.CanResizeRawFile || !known ||
                (delta % 8 != 0 && entry.Index != catalog.Entries.Count - 1)))
                throw new InvalidDataException($"{file.Name} cannot safely move the following allocations. Keep the original stored size.");
            edits.Add(new(file, data, stored, delta, known ? address : -1));
        }

        int growth = edits.Sum(e => e.Delta);
        byte[] source = (byte[])zone.Clone();
        int blockSize = BinaryPrimitives.ReadInt32LittleEndian(zone.AsSpan(VirtualSize));
        if (edits.Any(e => e.Delta != 0))
        {
            if (blockSize + (long)growth is < 0 or >= 0x10000000)
                throw new InvalidDataException("The resized virtual block exceeds the packed address space.");
            BinaryPrimitives.WriteInt32LittleEndian(source, checked(BinaryPrimitives.ReadInt32LittleEndian(zone) + growth));
            BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(VirtualSize), checked(blockSize + growth));
        }
        // Only fields encountered by the typed reader can be relocated. Never scan a payload.
        foreach (int field in trace.Pointers)
        {
            int pointer = BinaryPrimitives.ReadInt32LittleEndian(zone.AsSpan(field));
            int target = pointer - VirtualBase - 1, shift = 0;
            foreach (var edit in edits)
            {
                if (edit.Address < 0) continue;
                int end = edit.Address + (edit.File.EndOffset - edit.File.DataOffset);
                if (target >= edit.Address && target < end)
                    throw new InvalidDataException($"A shared pointer targets the buffer of {edit.File.Name}.");
                if (target < end || edit.Delta == 0) continue;
                if (target >= blockSize || field < edit.File.EndOffset || end > blockSize)
                    throw new InvalidDataException($"Cannot relocate the virtual pointer at 0x{field:X}.");
                shift += edit.Delta;
            }
            if (shift != 0) BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(field), checked(pointer + shift));
        }
        byte[] output = new byte[checked(zone.Length + growth)];
        int cursor = 0, moved = 0;
        foreach (var edit in edits)
        {
            var file = edit.File;
            BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(file.SizeOffset), edit.Data.Length);
            if (file.WasCompressed)
                BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(file.HeaderOffset + 8), file.CompressedSize + edit.Delta);
            source.AsSpan(cursor, file.DataOffset - cursor).CopyTo(output.AsSpan(cursor + moved));
            edit.Stored.CopyTo(output, file.DataOffset + moved);
            cursor = file.EndOffset;
            moved += edit.Delta;
        }
        source.AsSpan(cursor).CopyTo(output.AsSpan(cursor + moved));

        var reopened = Inspect(output);
        moved = 0;
        int next = 0;
        foreach (var entry in catalog.Entries)
        {
            var before = entry.Body!;
            var after = reopened.Entries[entry.Index].Body!;
            if (after.StartOffset != before.StartOffset + moved || after.TypeId != before.TypeId ||
                after.Name != before.Name || after.Full != before.Full)
                throw new InvalidDataException($"Reopening changed asset #{entry.Index + 1}.");
            if (before.LocalizedText is { } text && (after.LocalizedText is not { } resolved ||
                !zone.AsSpan(text.TextOffset, text.TextLength).SequenceEqual(output.AsSpan(resolved.TextOffset, resolved.TextLength))))
                throw new InvalidDataException($"Relocation changed the text of {entry.DisplayName}.");
            if (before.Iw4Preview?.Sound is { } sound)
                VerifySoundLinks(sound, after.Iw4Preview?.Sound, moved);
            if (next < edits.Count && edits[next].File.HeaderOffset == before.StartOffset)
            {
                var edit = edits[next++];
                if (RawFileScanner.ReadBody(output, after, GameVersion.MW2, true) is not { } saved ||
                    !saved.Data.AsSpan().SequenceEqual(edit.Data))
                    throw new InvalidDataException($"Reopening did not reproduce {before.Name}.");
                moved += edit.Delta;
            }
            if (after.EndOffset != before.EndOffset + moved)
                throw new InvalidDataException($"Unexpected end of asset #{entry.Index + 1}.");
        }
        return output;
    }

    private static void VerifySoundLinks(WaWSoundAliasList original, WaWSoundAliasList? saved, int shift)
    {
        if (saved == null || original.Aliases.Count != saved.Aliases.Count)
            throw new InvalidDataException("Relocation changed the sound alias count.");
        for (int i = 0; i < original.Aliases.Count; i++)
        {
            var a = original.Aliases[i];
            var b = saved.Aliases[i];
            if (a.Name != b.Name || a.Subtitle != b.Subtitle || a.SecondaryAlias != b.SecondaryAlias ||
                a.ChainAlias != b.ChainAlias || a.File?.Name != b.File?.Name || a.File?.Directory != b.File?.Directory ||
                a.File?.EmbeddedBytes != b.File?.EmbeddedBytes || a.File?.EmbeddedOffset + shift != b.File?.EmbeddedOffset ||
                a.Iw4Details?.Curve.Result?.GetDisplayName != b.Iw4Details?.Curve.Result?.GetDisplayName ||
                a.Iw4Details?.Speakers.Result?.Name.Result != b.Iw4Details?.Speakers.Result?.Name.Result)
                throw new InvalidDataException($"Relocation changed a sound reference in {a.Name}.");
        }
    }

    public static void Save(byte[] zone, IReadOnlyDictionary<int, byte[]> replacements, string zonePath,
        string? fastFilePath, string? originalFastFilePath = null)
    {
        byte[] prepared = Replace(zone, replacements);
        VerifiedZoneSave.Save(GameVersion.MW2, prepared, zonePath, fastFilePath, Platform.PC, false,
            originalFastFilePath, reopened => Inspect(reopened).Total.Verified);
    }
}
