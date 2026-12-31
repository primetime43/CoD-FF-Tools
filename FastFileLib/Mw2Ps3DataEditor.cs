using System.Buffers.Binary;
using System.Text;
using FastFileLib.Iw4;

namespace FastFileLib;

/// <summary>Portable data only. Never copy a packed address from another zone.</summary>
public sealed record Mw2DataAsset(string Name, string? Value = null, string[][]? Rows = null);

public static class Mw2Ps3DataEditor
{
    public static void Save(byte[] source, byte[] result, string zonePath, string? fastFilePath)
    {
        if (!File.ReadAllBytes(zonePath).AsSpan().SequenceEqual(source))
            throw new InvalidDataException("The zone changed on disk. Reopen it before editing the asset pool.");
        if (fastFilePath != null)
        {
            using (var stream = File.OpenRead(fastFilePath))
            {
                if (Mw2ConsoleHeader.Read(stream) is not { EntryCount: 0 })
                    throw new InvalidDataException("This rebuild cannot preserve a missing or streamed MW2 header.");
            }
            using var expected = new MemoryStream(source, writable: false);
            FastFileSaveService.Verify(fastFilePath, expected);
        }
        VerifiedZoneSave.Save(GameVersion.MW2, result, zonePath, fastFilePath, Platform.PS3, false, fastFilePath,
            reopened => Mw2Ps3RawFileEditor.Inspect(reopened, out _, out _).Entries.Count);
    }

    private static int Word(byte[] data, int at) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at));

    public static StringTable? InlineTable(byte[] data, int start, out int end)
    {
        end = start;
        if (start < 0 || start > data.Length - 16) return null;
        try
        {
            var context = new ZoneReadContext(data, start);
            var table = (StringTable)StringTableReader.Read(ref context);
            context.ResolveQueued();
            if (!table.IsComplete || table.NamePtr?.Raw != -1 || table.StringsPtr?.Raw != -1 ||
                table.Strings.Any(c => c.StringPtr?.Raw != -1)) return null;
            end = context.Position;
            return table;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException or EndOfStreamException)
        {
            return null;
        }
    }

    public static Mw2DataAsset Export(byte[] zone, int offset)
    {
        var rows = Mw2Ps3RawFileEditor.Inspect(zone, out _, out bool extended).Entries;
        var row = Find(rows, offset);
        BaseAsset? asset;
        if (!extended)
            asset = new Iw4ZoneReader(zone).Read().AssetList.Assets[row.Index].XAssetPtr?.Result;
        else if (row.TypeName == "stringtable")
            asset = InlineTable(zone, offset, out _);
        else
        {
            var context = new ZoneReadContext(zone, offset);
            asset = LocalizeReader.Read(ref context);
            context.ResolveQueued();
        }
        return asset switch
        {
            LocalizeEntry { ValuePtr.Result: { } value, NamePtr.Result: { } key } => new(key, value),
            StringTable { IsComplete: true, ColumnCount: > 0, RowCount: > 0 } table =>
                new(table.Name, Rows: table.Strings.Select(c => c.String).Chunk(table.ColumnCount).ToArray()),
            _ => throw new InvalidDataException("The asset has unresolved text or an empty table.")
        };
    }

    private static ZoneAssetEntry Find(IReadOnlyList<ZoneAssetEntry> rows, int offset) =>
        rows.FirstOrDefault(r => r.Body?.StartOffset == offset && !r.IsReference &&
            r.TypeName is "localize" or "stringtable" && r.Level == AssetParseLevel.Full)
        ?? throw new InvalidDataException("Select a fully decoded localized string or string table.");

    public static byte[] Add(byte[] zone, Mw2DataAsset asset) => Rewrite(zone, null, asset);
    public static byte[] Replace(byte[] zone, int offset, Mw2DataAsset asset) => Rewrite(zone, offset, asset);
    public static byte[] Remove(byte[] zone, int offset) => Rewrite(zone, offset, null);

    private static byte[] Rewrite(byte[] zone, int? offset, Mw2DataAsset? asset)
    {
        var catalog = Mw2Ps3RawFileEditor.Inspect(zone, out int end, out bool extended);
        var rows = catalog.Entries;
        var footer = rows[^1];
        if (!footer.IsZoneFooter || footer.Body is not { Full: true } || Word(zone, footer.PoolOffset + 4) != -1)
            throw new InvalidDataException("An inline, verified zone footer is required.");
        var target = offset.HasValue ? Find(rows, offset.Value) : footer;
        var body = target.Body!;
        int change = offset == null ? 1 : asset == null ? -1 : 0;
        var type = asset?.Rows == null ? XAssetType.Localize : XAssetType.StringTable;
        byte[] bytes = asset == null ? [] : Encode(asset);
        if (change == 0 && ((uint)type != target.TypeId || body.Name != asset!.Name))
            throw new InvalidDataException("The replacement must keep the selected type and name.");
        if (change == 1 && rows.Any(r => r.TypeId == (uint)type &&
            string.Equals(r.Body?.Name?.Replace('\\', '/'), asset!.Name.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"An asset named '{asset!.Name}' already exists.");
        if (change == -1 && rows.Count <= 2) throw new InvalidDataException("Keep at least one asset before the footer.");

        bool Inline(ZoneAssetEntry r)
        {
            if (r.Level != AssetParseLevel.Full || r.Body == null || Word(zone, r.PoolOffset + 4) != -1) return false;
            int start = r.Body.StartOffset;
            return r.TypeName switch
            {
                "rawfile" => Word(zone, start) == -1 && Word(zone, start + (extended && r.Index == 0 ? 16 : 12)) == -1,
                "localize" => Word(zone, start) == -1 && Word(zone, start + 4) == -1,
                "stringtable" => InlineTable(zone, start, out int next) != null && next == r.Body.EndOffset,
                _ => false
            };
        }

        int removed = change == 1 ? 0 : body.EndOffset - body.StartOffset;
        int difference = bytes.Length - removed;
        int largeDelta;
        var edits = new List<(int Start, int End, byte[] Bytes)>();
        var tables = new Iw4TableSuffix();
        if (!extended && catalog.GetIw4Coverage(zone)?.ReplayedLargeBytes == null)
            throw new InvalidDataException("A complete LARGE replay is required.");
        if (rows.All(Inline))
        {
            // In retail zones only the pool and children use LARGE. Align the cell
            // arrays in memory, never the serialized stream. Legacy builder sizes
            // instead count the serialized pre-footer bodies including root structs.
            if (extended) largeDelta = difference;
            else
            {
                int pool = catalog.GetIw4Coverage(zone)?.PoolBlockOffset ??
                    throw new InvalidDataException("Unknown LARGE pool address.");
                int Measure(bool edited)
                {
                    int cursor = checked(pool + 8 * (rows.Count + (edited ? change : 0)));
                    void Include(XAssetType kind, string name, int length)
                    {
                        if (kind == XAssetType.StringTable)
                        {
                            int nameBytes = name.Length + 1;
                            cursor = checked(cursor + nameBytes + 3) & ~3;
                            length -= nameBytes;
                        }
                        cursor = checked(cursor + length - (kind == XAssetType.Localize ? 8 : 16));
                    }
                    foreach (var row in rows)
                    {
                        if (edited && row.Index == target.Index)
                        {
                            if (asset != null) Include(type, asset.Name, bytes.Length);
                            if (change != 1) continue;
                        }
                        Include((XAssetType)row.TypeId!.Value, row.Body!.Name!, row.Body.EndOffset - row.Body.StartOffset);
                    }
                    return cursor;
                }
                if (Measure(false) != Word(zone, 24))
                    throw new InvalidDataException("The original LARGE allocation does not match the inline records.");
                largeDelta = Measure(true) - Word(zone, 24);
            }
        }
        else
        {
            var after = rows.Skip(target.Index + 1);
            if (type == XAssetType.StringTable) after = after.SkipWhile(r => r.TypeName == "stringtable");
            if (change != 0 || extended || !after.All(r => r.TypeName is "rawfile" or "localize" && Inline(r)) ||
                type == XAssetType.Localize && !Inline(target))
                throw new InvalidDataException("Pool changes require self-contained raw files, localized strings and tables. " +
                    "Mixed zones only allow replacements in a verified trailing data section.");
            largeDelta = type == XAssetType.StringTable
                ? tables.Replace(zone, rows, target.Index, asset!, ref bytes, edits)
                : difference;
        }

        edits.Add((body.StartOffset, body.StartOffset + removed, bytes));
        if (change == 1)
        {
            byte[] slot = new byte[8];
            BinaryPrimitives.WriteInt32BigEndian(slot, (int)type);
            BinaryPrimitives.WriteInt32BigEndian(slot.AsSpan(4), -1);
            edits.Add((footer.PoolOffset, footer.PoolOffset, slot));
        }
        if (change == -1) edits.Add((target.PoolOffset, target.PoolOffset + 8, []));
        int count = rows.Count + change;
        var result = Mw2Ps3RawFileEditor.Splice(zone, end, edits, largeDelta, count, out int delta);
        var check = Mw2Ps3RawFileEditor.Inspect(result, out int nextEnd, out bool legacy);
        if (nextEnd != end + delta || extended != legacy || check.Entries.Count != count ||
            !legacy && check.GetIw4Coverage(result)?.ReplayedLargeBytes == null)
            throw new InvalidDataException("Rebuilt zone failed allocation verification.");
        tables.Verify(result);
        foreach (var row in check.Entries)
        {
            if (row.Index == target.Index && asset != null)
            {
                if (row.TypeId != (uint)type || row.Body is not { Full: true } added || added.Name != asset.Name ||
                    !result.AsSpan(added.StartOffset, added.EndOffset - added.StartOffset).SequenceEqual(bytes))
                    throw new InvalidDataException("The new asset did not decode exactly.");
                continue;
            }
            var old = rows[row.Index >= target.Index ? row.Index - change : row.Index];
            if (row.IsZoneFooter != old.IsZoneFooter ||
                !result.AsSpan(row.PoolOffset, 8).SequenceEqual(zone.AsSpan(old.PoolOffset, 8)) ||
                (row.Body == null) != (old.Body == null) ||
                !tables.Contains(row.Index) && row.Body is { } after && !result.AsSpan(after.StartOffset, after.EndOffset - after.StartOffset)
                    .SequenceEqual(zone.AsSpan(old.Body!.StartOffset, old.Body.EndOffset - old.Body.StartOffset)))
                throw new InvalidDataException($"Unexpected change at slot {row.Index + 1}.");
        }
        return result;
    }

    private static byte[] Encode(Mw2DataAsset asset)
    {
        if (string.IsNullOrWhiteSpace(asset.Name) || asset.Name.StartsWith(',') ||
            asset.Name.Any(c => c is < ' ' or > '~') || (asset.Rows == null) == (asset.Value == null))
            throw new InvalidDataException("Supply an ASCII name and either Value or rectangular Rows.");
        using var output = new MemoryStream();
        void Write(int word)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, word);
            output.Write(bytes);
        }
        void Text(string value)
        {
            if (value == null || value.Any(c => c == 0 || c > 255))
                throw new InvalidDataException("Text must be Latin-1 without embedded NULs.");
            output.Write(Encoding.Latin1.GetBytes(value));
            output.WriteByte(0);
        }
        Write(-1);
        if (asset.Rows is { } rows)
        {
            if (rows.Length == 0 || rows[0] is not { Length: > 0 } first ||
                rows.Any(r => r == null || r.Length != first.Length) || (long)first.Length * rows.Length > 999_990)
                throw new InvalidDataException("Provide a nonempty rectangular table within the reader's cell limit.");
            Write(first.Length);
            Write(rows.Length);
            Write(-1);
            Text(asset.Name);
            foreach (var row in rows)
            foreach (var cell in row)
            {
                if (cell == null || cell.Any(c => c > 127))
                    throw new InvalidDataException("Only ASCII table cells have a verified hash.");
                int hash = 0;
                foreach (char c in cell) hash = unchecked(hash * 31 + char.ToLowerInvariant(c));
                Write(-1);
                Write(hash);
            }
            foreach (var row in rows)
            foreach (var cell in row) Text(cell);
        }
        else
        {
            Write(-1);
            Text(asset.Value!);
            Text(asset.Name);
        }
        return output.ToArray();
    }
}
