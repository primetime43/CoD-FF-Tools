using FastFileLib.GameDefinitions;
using System.Text;

namespace FastFileLib;

public enum AssetParseLevel { Unsupported, Partial, Full }

/// <summary>Evidence from a parser for one specific pool slot. EndOffset is exclusive.</summary>
public sealed record ZoneAssetBody(int PoolOffset, uint TypeId, int StartOffset, int EndOffset, string? Name,
    bool Verified = false, bool Full = false, bool Editable = false, string? Detail = null);

public sealed record ZoneAssetEntry(int Index, int PoolOffset, uint? TypeId, string TypeName,
    AssetRecordOrder? Order, ZoneAssetBody? Body, string Detail)
{
    public AssetParseLevel Level => Body == null ? AssetParseLevel.Unsupported :
        !IsReference && Body is { Verified: true, Full: true } ? AssetParseLevel.Full : AssetParseLevel.Partial;
    public bool Editable => Verified && !IsReference && Body?.Editable == true;
    public bool Verified => Body?.Verified == true;
    public bool IsReference => TypeName != "localize" && Body?.Name is { Length: > 1 } name && name[0] == ',';
    public string DisplayName
    {
        get
        {
            if (Body == null) return "Pool record only";
            if (string.IsNullOrEmpty(Body.Name)) return "Unnamed asset";
            string name = IsReference ? Body.Name[1..] : Body.Name;
            if (TypeName == "fx")
            {
                int slash = name.LastIndexOfAny(['/', '\\']);
                if (slash >= 0 && slash < name.Length - 1) return name[(slash + 1)..];
            }
            return name;
        }
    }
}

public sealed record AssetCoverage(string TypeName, int Total, int Verified, int Full, int Partial, int Unsupported, int Editable)
{
    internal static AssetCoverage Count(string name, IEnumerable<ZoneAssetEntry> entries)
    {
        int total = 0, verified = 0, full = 0, partial = 0, editable = 0;
        foreach (var entry in entries)
        {
            total++;
            if (entry.Verified) verified++;
            if (entry.Level == AssetParseLevel.Full) full++;
            if (entry.Level == AssetParseLevel.Partial) partial++;
            if (entry.Editable) editable++;
        }
        return new(name, total, verified, full, partial, total - full - partial, editable);
    }
}

/// <summary>One immutable row per serialized pool slot. Never pairs bodies by name or position in a type list.</summary>
public sealed class ZoneAssetCatalog
{
    public static ZoneAssetCatalog Empty { get; } = new([]);
    public IReadOnlyList<ZoneAssetEntry> Entries { get; }
    public IReadOnlyList<AssetCoverage> ByType { get; }
    public AssetCoverage Total { get; }

    private ZoneAssetCatalog(ZoneAssetEntry[] entries)
    {
        Entries = Array.AsReadOnly(entries);
        Total = AssetCoverage.Count("All assets", entries);
        ByType = Array.AsReadOnly(entries.GroupBy(e => e.TypeName).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => AssetCoverage.Count(g.Key, g)).ToArray());
    }

    public string FormatCoverage()
    {
        var text = new StringBuilder("Asset coverage").AppendLine();
        text.AppendLine($"{"Type",-24} {"Total",7} {"Verified",9} {"Full",7} {"Partial",8} {"Unsupported",12} {"Editable",9}");
        foreach (var c in ByType.Append(Total))
            text.AppendLine($"{c.TypeName,-24} {c.Total,7} {c.Verified,9} {c.Full,7} {c.Partial,8} {c.Unsupported,12} {c.Editable,9}");
        text.AppendLine("Verified counts complete byte ranges. Full counts decoded contents. Partial includes references.");
        text.Append("Unsupported means pool record only. Editable counts assets with at least one supported edit.");
        return text.ToString();
    }

    public static ZoneAssetCatalog Read(byte[] zone, int start, int count, GameVersion game,
        bool isXbox360 = false, bool isPC = false, bool isWii = false, IEnumerable<ZoneAssetBody>? bodies = null)
    {
        if (start < 0 || count <= 0 || start > zone.Length || count > (zone.Length - start) / ZoneAssetPool.RecordSize)
            return Empty;

        int end = start + count * ZoneAssetPool.RecordSize;
        var evidence = (bodies ?? []).ToLookup(b => b.PoolOffset);
        bool stopped = false;
        var entries = new ZoneAssetEntry[count];
        var names = new Dictionary<uint, string>();
        for (int i = 0; i < count; i++)
        {
            int offset = start + i * ZoneAssetPool.RecordSize;
            if (!ZoneAssetPool.TryReadSlot(zone, offset, game, isXbox360, isPC, out uint type, out var order))
            {
                entries[i] = new(i, offset, null, "Invalid record", null, null, "Unrecognized pool record");
                continue;
            }
            if (!names.TryGetValue(type, out string? label))
                names[type] = label = TypeName(type, game, isXbox360, isPC, isWii);
            var matches = evidence[offset];
            var body = matches.FirstOrDefault();
            bool storedPointer = label == "snddriverglobals" && game == GameVersion.MW2 &&
                FastFileConstants.ReadUInt32(zone, offset + 4, isPC) != uint.MaxValue;
            string detail = storedPointer ? "Stored pointer (pool record only)" : "Pool record only";
            if (body != null)
            {
                if (matches.Skip(1).Any() || body.TypeId != type || body.StartOffset < end ||
                    body.EndOffset <= body.StartOffset || body.EndOffset > zone.Length)
                {
                    detail = "Conflicting or invalid body information";
                    body = null;
                }
                else detail = body.Detail ?? (body.Verified ? "Range verified" : "Unverified range");
            }
            else if (!stopped && bodies != null && !storedPointer)
            {
                stopped = true;
                detail = "First unverified body (pool record only)";
            }
            entries[i] = new(i, offset, type, label, order, body, detail);
        }

        // Suppress both sides of every overlap, including ranges contained in a larger one.
        ZoneAssetEntry? furthest = null;
        foreach (var row in entries.Where(e => e.Body != null).OrderBy(e => e.Body!.StartOffset))
        {
            if (furthest != null && row.Body!.StartOffset < furthest.Body!.EndOffset)
            {
                entries[row.Index] = row with { Body = null, Detail = "Overlapping asset ranges" };
                entries[furthest.Index] = furthest with { Body = null, Detail = "Overlapping asset ranges" };
            }
            if (furthest == null || row.Body!.EndOffset > furthest.Body!.EndOffset)
                furthest = row;
        }
        return new(entries);
    }

    /// <summary>Build a catalog for a located table, reusing the editor's IW4 walk if available.</summary>
    public static ZoneAssetCatalog FromTable(byte[] zone, int start, int count, GameVersion game,
        bool xbox, bool pc, bool wii, Iw4.Iw4ZoneReadResult? iw4 = null)
    {
        if (game == GameVersion.WaW && !xbox && !pc && !wii)
            return WaWPs3Validator.VerifyStructure(zone, out _).Catalog;
        if (game == GameVersion.WaW && xbox)
        {
            var references = WaWStringReferences.Create(zone, true, [], collectAssetRanges: true);
            if (references.VerifiedAssetCount > 0)
                return Read(zone, start, count, game, xbox, bodies: references.DescribeBodies(xbox));
        }
        if (game == GameVersion.Ghosts)
            return Read(zone, start, count, game);
        if (game == GameVersion.MW2 && !xbox && !pc)
        {
            iw4 ??= new Iw4.Iw4ZoneReader(zone).Read();
            if (iw4.AssetList.Assets is [var first, ..] && first.PoolOffset == start)
                return Read(zone, start, count, game, bodies: Iw4Bodies(iw4));
        }
        return Read(zone, start, count, game, xbox, pc, wii, ReadInlinePrefix(zone, start, count, game, xbox, pc, wii));
    }

    private static IEnumerable<ZoneAssetBody> Iw4Bodies(Iw4.Iw4ZoneReadResult walk)
    {
        // SourceLength covers just the root struct. Queued strings and children finish
        // immediately before the next top-level inline pointer. A failing last body has no end.
        int next = walk.Error == null && walk.StoppedAtType == null ? walk.EndOffset : -1;
        var assets = walk.AssetList.Assets;
        for (int i = assets.Length - 1; i >= 0; i--)
        {
            var asset = assets[i];
            if (asset.XAssetPtr is not { Kind: Iw4.PointerKind.Inline, SourceOffset: >= 0 } pointer)
                continue;
            int end = next;
            next = pointer.SourceOffset;
            if (pointer is not { IsResolved: true, Result: { } value } || pointer.SourceLength <= 0 ||
                end - pointer.SourceOffset < pointer.SourceLength)
                continue;

            string? name = value.GetDisplayName;
            bool full = !string.IsNullOrEmpty(name) && value switch
            {
                Iw4.LocalizeEntry entry => entry.ValuePtr?.Result != null,
                Iw4.RawFile raw => raw.BufferPtr?.Result?.Length == raw.OnDiskSize && raw.CompressedLen == 0,
                _ => false
            };
            bool editable = !string.IsNullOrEmpty(name) && !name.StartsWith(',') && value switch
            {
                Iw4.LocalizeEntry entry => entry.ValuePtr is { Kind: Iw4.PointerKind.Inline, IsResolved: true },
                Iw4.RawFile raw => raw.BufferPtr is { Kind: Iw4.PointerKind.Inline, IsResolved: true },
                _ => asset.Type == Iw4.XAssetType.Weapon
            };
            yield return new(asset.PoolOffset, (uint)asset.Type, pointer.SourceOffset,
                end, name, true, full, editable, "IW4 pointer walk");
        }
    }

    // Legacy readers can establish the next offset only while the inline sequence is intact.
    // Never advance past an unknown body or assign scanner hits by their order within a type.
    private static IEnumerable<ZoneAssetBody> ReadInlinePrefix(byte[] zone, int start, int count, GameVersion game,
        bool xbox, bool pc, bool wii)
    {
        int cursor = start + count * ZoneAssetPool.RecordSize;
        for (int i = 0; i < count; i++)
        {
            int pool = start + i * ZoneAssetPool.RecordSize;
            if (!ZoneAssetPool.TryReadRecord(zone, pool, pc, out uint type, out _)) yield break;
            int body = cursor;
            string name;
            switch (TypeName(type, game, xbox, pc, wii))
            {
                case "rawfile":
                    var raw = RawFileScanner.TryParseAt(zone, cursor, game, pc);
                    if (raw == null || raw.HeaderOffset != cursor) yield break;
                    name = raw.Name;
                    cursor = raw.DataOffset + (raw.WasCompressed ? raw.CompressedSize : raw.DataSize + 1);
                    if (cursor > zone.Length || (!raw.WasCompressed && zone[cursor - 1] != 0)) yield break;
                    break;
                case "localize":
                    if (!ZoneAssetPool.IsEndMarker(zone, cursor)) yield break;
                    int textEnd = Array.IndexOf(zone, (byte)0, cursor + 8);
                    if (textEnd < 0) yield break;
                    int keyEnd = Array.IndexOf(zone, (byte)0, textEnd + 1);
                    if (keyEnd <= textEnd + 1) yield break;
                    name = Encoding.Latin1.GetString(zone, textEnd + 1, keyEnd - textEnd - 1);
                    cursor = keyEnd + 1;
                    break;
                default:
                    yield break;
            }
            yield return new(pool, type, body, cursor, name, true, true, true, "Inline body read");
        }
    }

    public static string TypeName(uint type, GameVersion game, bool xbox, bool pc, bool wii)
    {
        Type? enumeration = game switch
        {
            GameVersion.WaW => pc || wii ? typeof(CoD5AssetTypePC) : xbox ? typeof(CoD5AssetTypeXbox360) : typeof(CoD5AssetTypePS3),
            GameVersion.CoD4 => pc ? typeof(CoD4AssetTypePC) : xbox || wii ? typeof(CoD4AssetTypeXbox360) : typeof(CoD4AssetTypePS3),
            GameVersion.MW2 => pc ? typeof(MW2AssetTypePC) : xbox ? typeof(MW2AssetTypeXbox360) : typeof(MW2AssetTypePS3),
            GameVersion.Ghosts => typeof(GhostsAssetTypePS3),
            _ => null
        };
        return (enumeration == null ? null : Enum.GetName(enumeration, (int)type)) ?? $"Unknown 0x{type:X2}";
    }
}
