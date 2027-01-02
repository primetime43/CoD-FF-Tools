using FastFileLib.GameDefinitions;
using System.Text;

namespace FastFileLib;

public enum AssetParseLevel { Unsupported, Partial, Full }

/// <summary>Evidence from a parser for one specific pool slot. EndOffset is exclusive.</summary>
public sealed record ZoneAssetBody(int PoolOffset, uint TypeId, int StartOffset, int EndOffset, string? Name,
    bool Verified = false, bool Full = false, bool Editable = false, string? Detail = null)
{
    public IReadOnlyList<Iw4.UnresolvedField> MissingFields { get; internal init; } = [];
    public bool CanResizeRawFile { get; internal init; }
    internal bool HasSharedFooterName { get; init; }
    public bool HasPlayerClips { get; internal init; }
    internal bool HasPackedTextures { get; init; }
    internal bool HasLocalSamplers { get; init; }
    internal bool HasLocalSettings { get; init; }
    internal bool HasPackedConstants { get; init; }
    public WaWAssetRange? Iw4Preview { get; internal init; }
    public WaWLocalizedText? LocalizedText { get; internal init; }
    public WaWMapEntities? InlineEntities { get; internal init; }
}

public sealed record ZoneAssetEntry(int Index, int PoolOffset, uint? TypeId, string TypeName,
    AssetRecordOrder? Order, ZoneAssetBody? Body, string Detail)
{
    public AssetParseLevel Level => Body == null ? AssetParseLevel.Unsupported :
        !IsReference && Body is { Verified: true, Full: true } ? AssetParseLevel.Full : AssetParseLevel.Partial;
    public int RecordSize { get; init; } = ZoneAssetPool.RecordSize;
    public bool IsZoneFooter { get; init; }
    public bool Editable => Verified && !IsReference && Body?.Editable == true;
    public bool Verified => Body?.Verified == true;
    public bool IsReference => TypeName != "localize" && Body?.Name is { Length: > 1 } name && name[0] == ',';
    public string DisplayName
    {
        get
        {
            if (Body == null) return "Pool record only";
            if (TypeName == "impactfx" && Body.Name == "") return "Unnamed impact table";
            if (Body.HasSharedFooterName) return "Empty final raw file (shared name unresolved)";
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
    private readonly HashSet<int> _resizableRawFiles;
    public bool CanResizeRawFile(int header) => _resizableRawFiles.Contains(header);
    public bool HasResizableRawFiles => _resizableRawFiles.Count != 0;

    public IReadOnlyDictionary<int, WaWStringTable> ResolvedTables { get; }
    /// <summary>Load-ordered material slots from a complete native Xbox 360, PC or Wii walk.</summary>
    public IReadOnlyList<WaWMaterialLink> MaterialLinks { get; private set; } = [];
    public WaWAssetDependencies? Dependencies { get; private set; }
    public WaWStringReferences? MenuReferences { get; private set; }
    private sealed record LayoutCheck(WeakReference<byte[]> Source, Platform Platform, byte[] Header, string? Issue);
    private LayoutCheck? _layout;
    internal sealed record Iw4Coverage(int EndOffset, int StoppedAtIndex, Iw4.XAssetType? StoppedAtType, string? Error,
        int? PoolBlockOffset, int ResolvedAliases, int PhysicalBytes, int? ReplayedLargeBytes, int LargeDirect, int? LargePrefixEnd);
    private Iw4Coverage? _iw4;
    internal Iw4Coverage? GetIw4Coverage(byte[] zone) =>
        MatchesNativeHeader(zone, Platform.PS3) ? _iw4 : null;
    /// <summary>A complete WaW Xbox 360, PC or Wii allocation walk. Individual assets can still be read-only.</summary>
    public bool HasNativeLayout => _iw4 == null && _layout is { Issue: null };
    internal string? NativeLayoutIssue => _layout?.Issue;

    // The editor already walked this buffer on load. Never transfer that result
    // to another document or retain a large zone solely for a header report.
    internal bool MatchesNativeHeader(byte[] zone, Platform platform) =>
        _layout is { } check && check.Platform == platform &&
        check.Source.TryGetTarget(out var source) && ReferenceEquals(source, zone) &&
        zone.AsSpan(0, check.Header.Length).SequenceEqual(check.Header);

    private void RecordLayout(byte[] zone, Platform platform, string? issue)
    {
        int size = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, platform == Platform.Xbox360,
            platform == Platform.PC, platform == Platform.Wii);
        _layout = new(new(zone), platform, zone[..size], issue);
    }

    private ZoneAssetCatalog(ZoneAssetEntry[] entries, Dictionary<int, WaWStringTable>? nativeTables = null)
    {
        ResolvedTables = (nativeTables ?? []).AsReadOnly();
        Entries = Array.AsReadOnly(entries);
        Total = AssetCoverage.Count("All assets", entries);
        _resizableRawFiles = entries.Where(e => e.Editable && e.Body!.CanResizeRawFile)
            .Select(e => e.Body!.StartOffset).ToHashSet();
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
        bool isXbox360 = false, bool isPC = false, bool isWii = false, IEnumerable<ZoneAssetBody>? bodies = null) =>
        Read(zone, start, count, game, isXbox360, isPC, isWii, bodies, null);

    private static ZoneAssetCatalog Read(byte[] zone, int start, int count, GameVersion game,
        bool isXbox360, bool isPC, bool isWii, IEnumerable<ZoneAssetBody>? bodies, List<WaWAssetRange>? previews, bool collectDependencies = false,
        InlineAssetReader? previewReader = null, WaWNativeBlock? previewTrace = null)
    {
        var format = ZoneAssetLayout.Detect(zone, game, isXbox360, isPC, isWii);
        if (start < 0 || count <= 0 || start > zone.Length || count > (zone.Length - start) / format.RecordSize)
            return Empty;

        int end = start + count * format.RecordSize;
        var evidence = (bodies ?? []).ToLookup(b => b.PoolOffset);
        bool stopped = false;
        var entries = new ZoneAssetEntry[count];
        var names = new Dictionary<uint, string>();
        for (int i = 0; i < count; i++)
        {
            int offset = start + i * format.RecordSize;
            if (!ZoneAssetPool.TryReadSlot(zone, offset, game, isXbox360, isPC, out uint type, out var order))
            {
                entries[i] = new(i, offset, null, "Invalid record", null, null, "Unrecognized pool record") { RecordSize = format.RecordSize };
                continue;
            }
            if (!names.TryGetValue(type, out string? label))
                names[type] = label = TypeName(type, game, isXbox360, isPC, isWii);
            var matches = evidence[offset];
            var body = matches.FirstOrDefault();
            bool storedPointer = (game == GameVersion.MW3 || label == "snddriverglobals" && game == GameVersion.MW2) &&
                FastFileConstants.ReadUInt32(zone, offset + format.PointerSize, isPC) != uint.MaxValue;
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
            entries[i] = new(i, offset, type, label, order, body, detail) { RecordSize = format.RecordSize };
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
        // ZoneBuilder supplies this final metadata record on rebuild.
        var last = entries[^1];
        if (last is { TypeName: "rawfile", IsReference: false, Body: { Full: true, Name: { Length: > 0 } name } footer } &&
            Path.GetExtension(name).Length == 0 && RawFileScanner.ReadBody(zone, footer, game, isPC) is { DataSize: 0 })
        {
            const string detail = "Zone footer (empty raw file)";
            entries[^1] = last with { IsZoneFooter = true, Detail = detail, Body = footer with { Editable = false, CanResizeRawFile = false, Detail = detail } };
        }
        else if (last.Body is { HasSharedFooterName: true })
        {
            entries[^1] = last with { IsZoneFooter = true };
        }
        if (game == GameVersion.CoD4 && !isXbox360 && !isPC && !isWii)
            CoD4Ps3RawFileEditor.MarkResizable(zone, entries);
        Dictionary<int, WaWStringTable>? nativeTables = null;
        WaWNativeBlock? trace = null;
        if (game == GameVersion.WaW && (isPC || isWii || isXbox360))
        {
            if (!isXbox360 && entries.All(e => e.Verified && WaWNativeBlock.Supported(e.TypeName, isPC)))
            {
                trace = previewTrace ?? new WaWNativeBlock(zone, isPC, null) { CollectNames = collectDependencies };
                nativeTables = trace.ResolveCatalog(entries, previews);
                if (nativeTables != null && trace.SharedArrays != null)
                {
                    previewReader?.ResolveMeshArrays(trace.SharedArrays);
                    if (previews != null) previewReader?.ResolveWeapons(previews, trace);
                }
            }
            ApplyFixedLayoutPermissions(entries, zone, isPC, isXbox360, nativeTables);
        }
        var catalog = new ZoneAssetCatalog(entries, nativeTables) { MenuReferences = trace?.MenuReferences, Dependencies = trace?.Dependencies };
        if (nativeTables != null && trace != null && previews != null)
            catalog.MaterialLinks = trace.MaterialLinks;
        if (nativeTables != null || trace?.Failure != null)
            catalog.RecordLayout(zone, isPC ? Platform.PC : Platform.Wii, trace?.Failure);
        return catalog;
    }

    private static void ApplyFixedLayoutPermissions(ZoneAssetEntry[] entries, byte[] zone, bool pc, bool xbox,
        Dictionary<int, WaWStringTable>? nativeTables)
    {
        bool complete = entries.All(e => e.Verified);
        // An unresolved alias can target an earlier inline value across different asset types.
        bool unknownAliases = !xbox && nativeTables == null && entries.Any(e =>
            e.TypeName is "stringtable" or "localize" && e.Level != AssetParseLevel.Full);
        var platform = pc ? Platform.PC : xbox ? Platform.Xbox360 : Platform.Wii;
        // A packed list may point at another list's alias array. Shared audio descriptors
        // are safe because a mix edit touches only the owning array, never the audio.
        bool sharedSoundArray = entries.Any(e => e.TypeName == "sound" && e.Body is { } sound &&
            sound.EndOffset - sound.StartOffset >= 12 &&
            FastFileConstants.ReadUInt32(zone, sound.StartOffset + 4, pc) is not (0 or uint.MaxValue));
        bool sharedTextures = entries.Any(e => e.Body?.HasPackedTextures == true);
        bool sharedConstants = entries.Any(e => e.Body?.HasPackedConstants == true);
        int rawTail = complete && !xbox && nativeTables == null ? WaWRawFileResize.FirstInlineTail(entries, zone, pc) : entries.Length;
        var writableTables = xbox ? null : nativeTables ?? WaWFixedLayoutSave.InlineTables(entries, zone, pc);
        foreach (var entry in entries)
        {
            if (entry.Body is not { } body) continue;
            bool editable = complete && entry.TypeName switch
            {
                "menufile" => body.Editable && (xbox || nativeTables != null),
                "stringtable" => xbox ? body.Editable && body.Full : writableTables!.ContainsKey(entry.PoolOffset),
                "xanim" => (!xbox || FastFileConstants.ReadUInt32(zone, FastFileConstants.BlockSizeLargeOffset, pc) != 0) &&
                    WaWFixedAnimationEdit.TryRead(zone, body, platform, out _),
                "material" => body.HasLocalSettings || !sharedTextures && body.HasLocalSamplers || !sharedConstants && body.Editable,
                "sound" => !sharedSoundArray && WaWFixedSoundEdit.TryLocate(zone, body, platform, 0, out _),
                "weapon" => WaWWeaponDefinition.IsLocal(body.Name) &&
                    body.EndOffset - body.StartOffset >= (xbox || pc ? WaWWeaponDefinition.HeaderSize : WaWWeaponDefinition.WiiHeaderSize),
                "localize" => body.Editable && !unknownAliases && body.LocalizedText?.IsShared != true,
                _ => body.Editable
            };
            bool resize = editable && entry.TypeName == "rawfile" && (xbox ? body.CanResizeRawFile :
                entry.Index >= rawTail || nativeTables != null && !body.Name!.EndsWith(".bik", StringComparison.OrdinalIgnoreCase));
            if (editable != body.Editable || resize != body.CanResizeRawFile)
                entries[entry.Index] = entry with { Body = body with { Editable = editable, CanResizeRawFile = resize } };
        }
    }

    public static ZoneAssetCatalog FromZone(byte[] zone, FastFileInfo info) =>
        FromZone(zone, info.GameVersion, info.Platform == "Xbox 360", info.IsPC, info.IsWii);

    public static ZoneAssetCatalog FromZone(byte[] zone, GameVersion game, bool xbox, bool pc, bool wii)
    {
        if (game == GameVersion.Ghosts)
            return FromTable(zone, GhostsZoneLayout.LocatePool(zone), (int)GhostsZoneLayout.ReadHeaderCounts(zone).assetCount,
                game, xbox, pc, wii);
        if (!ZoneAssetPool.TryLocate(zone, game, xbox, pc, wii, out _, out int table))
            return Empty;
        int offset = ZoneAssetLayout.Detect(zone, game, xbox, pc, wii).AssetCountOffset;
        int count = (int)FastFileConstants.ReadUInt32(zone, offset, pc);
        return FromTable(zone, table, count, game, xbox, pc, wii);
    }

    // ZoneBuilder's first console rawfile has an additional word before the IW4 header.
    // Only select this layout at the start of the declared body stream.
    public static bool HasExtendedMw2Header(byte[] zone, int start, int count, bool xbox) =>
        count > 0 && ZoneAssetPool.TryReadRecord(zone, start, false, out uint type, out _) &&
        type == FastFileConstants.GetRawFileAssetType(GameVersion.MW2, xbox, false) &&
        ZoneAssetPool.IsEndMarker(zone, start + count * ZoneAssetPool.RecordSize);

    public static IReadOnlyList<WaWAssetRange> ReadWaWInlinePreviews(byte[] zone, Platform platform) =>
        ReadWaWInlinePreviews(zone, platform, out _);

    public static IReadOnlyList<WaWAssetRange> ReadWaWInlinePreviews(byte[] zone, Platform platform, out ZoneAssetCatalog catalog,
        bool collectDependencies = false)
    {
        if (platform is not (Platform.PC or Platform.Wii))
            throw new ArgumentOutOfRangeException(nameof(platform));
        bool pc = platform == Platform.PC;
        if (!ZoneAssetPool.TryLocate(zone, GameVersion.WaW, false, pc, !pc, out _, out int pool))
            throw new InvalidDataException("Invalid asset table.");
        int header = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, pc, !pc);
        int count = (int)FastFileConstants.ReadUInt32(zone, header - 8, pc);
        var previews = new List<WaWAssetRange>();
        catalog = FromTable(zone, pool, count, GameVersion.WaW, false, pc, !pc, inlineModels: previews,
            collectDependencies: collectDependencies);
        return previews;
    }

    /// <summary>Build a catalog for a located table, reusing the editor's IW4 walk if available.</summary>
    public static ZoneAssetCatalog FromTable(byte[] zone, int start, int count, GameVersion game,
        bool xbox, bool pc, bool wii, Iw4.Iw4ZoneReadResult? iw4 = null, ICollection<WaWAssetRange>? inlineModels = null,
        bool collectDependencies = false)
    {
        if (start < 0 || count <= 0 || start > zone.Length || count > (zone.Length - start) / ZoneAssetPool.RecordSize)
            return Empty;
        if (ZoneAssetLayout.Detect(zone, game, xbox, pc, wii).IsMw2Pc64)
            return Mw2Pc64RawFileEditor.Catalog(zone, start, count);
        if (game == GameVersion.WaW && !xbox && !pc && !wii)
            return WaWPs3Validator.VerifyStructure(zone, out _).Catalog;
        if (game == GameVersion.WaW && xbox)
            return ReadWaWXbox360(zone, start, count, out _, collectDependencies);
        if (game == GameVersion.MW3)
            return Read(zone, start, count, game);
        if (game == GameVersion.Ghosts)
            return Read(zone, start, count, game, bodies: GhostsZoneLayout.ReadBodies(zone, start, count));
        if (game == GameVersion.MW2 && !xbox && !pc && !HasExtendedMw2Header(zone, start, count, xbox))
        {
            iw4 ??= new Iw4.Iw4ZoneReader(zone).Read();
            if (iw4.AssetList.Assets is [var first, ..] && first.PoolOffset == start)
            {
                var result = Read(zone, start, count, game, bodies: Iw4Bodies(zone, iw4));
                result._layout = new(new(zone), Platform.PS3, zone[..0x34], null);
                result._iw4 = new(iw4.EndOffset, iw4.StoppedAtIndex, iw4.StoppedAtType, iw4.Error,
                    iw4.Allocations.PoolBlockOffset, iw4.Allocations.ResolvedAliases + iw4.Allocations.ResolvedLargeAliases,
                    iw4.Allocations.PhysicalBytes, iw4.Allocations.ReplayedLargeBytes, iw4.Allocations.ResolvedLargeDirect,
                    iw4.Allocations.LargePrefixEnd);
                return result;
            }
            return Read(zone, start, count, game);
        }
        if (game == GameVersion.WaW && (wii || pc && (inlineModels != null || collectDependencies)))
        {
            // Wii light definitions precede the graphics record that supplies the name address.
            List<WaWAssetRange>? previews = inlineModels == null ? null : [];
            var reader = new InlineAssetReader(zone, game, pc, wii, previews != null);
            WaWNativeBlock? trace = null;
            if (previews != null)
            {
                trace = new WaWNativeBlock(zone, pc, null) { CollectNames = collectDependencies };
                trace.PreparePreviews(reader, start, count);
            }
            var bodies = ReadInlinePrefix(zone, start, count, game, xbox, pc, wii, previews, reader).ToList();
            if (wii) reader.ResolveLightNames(bodies, previews);
            var catalog = Read(zone, start, count, game, xbox, pc, wii, bodies, previews, collectDependencies,
                previews != null ? reader : null, trace);
            if (previews != null)
            {
                if (wii) reader.ResolveFontMaterials(previews);
                foreach (var range in previews) inlineModels!.Add(range);
            }
            return catalog;
        }
        return Read(zone, start, count, game, xbox, pc, wii, ReadInlinePrefix(zone, start, count, game, xbox, pc, wii, inlineModels));
    }

    private static IEnumerable<ZoneAssetBody> Iw4Bodies(byte[] zone, Iw4.Iw4ZoneReadResult walk)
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
                Iw4.RawFile raw => raw.BufferPtr is { Kind: Iw4.PointerKind.Inline, IsResolved: true } &&
                    RawFileScanner.TryParseAt(zone, pointer.SourceOffset, GameVersion.MW2, false) is { } file &&
                    file.EndOffset == end && file.Name == name && file.DataOffset == raw.DataOffset,
                _ => asset.MissingFields.Count == 0 && walk.ReachedPayloadEnd &&
                    Iw4.Iw4AssetContent.Complete(value, walk, zone)
            };
            bool editable = !string.IsNullOrEmpty(name) && !name.StartsWith(',') && value switch
            {
                Iw4.LocalizeEntry entry => full && entry.ValuePtr is { Kind: Iw4.PointerKind.Inline, IsResolved: true } &&
                    entry.NamePtr is { Kind: Iw4.PointerKind.Inline, IsResolved: true },
                Iw4.RawFile => full,
                _ => asset.Type == Iw4.XAssetType.Weapon
            };
            // Retail maps can end in a 16-byte RawFile and one inline NUL.
            // The name is a LARGE address, not an inline string or a file offset.
            bool sharedFooter = i == assets.Length - 1 && walk.ReachedPayloadEnd &&
                end - pointer.SourceOffset == 17 && value is Iw4.RawFile
                {
                    Len: 0, CompressedLen: 0,
                    BufferPtr: { Raw: -1, IsResolved: true, Result.Length: 0 },
                    NamePtr: { Kind: Iw4.PointerKind.Offset, StreamBlockIndex: 4, Offset: >= 0 and var offset }
                } && offset < walk.Header.BlockSize[4];
            yield return new ZoneAssetBody(asset.PoolOffset, (uint)asset.Type, pointer.SourceOffset,
                end, name, true, full, editable, sharedFooter ? "Inferred zone footer (shared name unresolved)" :
                    Iw4.Iw4AssetContent.Detail(value, asset, full))
                { HasSharedFooterName = sharedFooter, MissingFields = asset.MissingFields };
        }
    }

    /// <summary>Read a complete Xbox 360 source for companion assets or export. Reject partial and legacy walks.</summary>
    public static ZoneAssetCatalog ReadVerifiedWaWXbox360(byte[] zone, out WaWStringReferences references,
        bool collectDependencies = false)
    {
        int header = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, true, false);
        if (zone.Length < header || !ZoneAssetPool.TryLocate(zone, GameVersion.WaW, true, false, false, out _, out int pool))
            throw new InvalidDataException("Invalid Xbox 360 asset table.");
        int count = (int)FastFileConstants.ReadUInt32BigEndian(zone, header - 8);
        var catalog = ReadWaWXbox360(zone, pool, count, out var walk, collectDependencies);
        if (!catalog.HasNativeLayout || walk == null)
            throw new InvalidDataException(catalog.NativeLayoutIssue ?? "Incomplete Xbox 360 asset walk.");
        references = walk;
        return catalog;
    }

    public static ZoneAssetCatalog ReadWaWXbox360(byte[] zone, int start, int count, out WaWStringReferences? references,
        bool collectDependencies = false)
    {
        references = null;
        if (zone.Length < FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, true, false) ||
            start < 0 || count <= 0 || start > zone.Length || count > (zone.Length - start) / ZoneAssetPool.RecordSize)
            return Empty;
        var walk = WaWStringReferences.ReadXbox(zone, null, out string? failure, collectDependencies);
        var ranges = walk.AssetRanges;
        if (ranges.Count > 0 && ranges.Count <= count && ranges[0].PoolOffset == start &&
            ranges[0].StartOffset == start + count * ZoneAssetPool.RecordSize &&
            ranges[^1].PoolOffset == start + (ranges.Count - 1) * ZoneAssetPool.RecordSize)
        {
            references = walk;
            var catalog = Read(zone, start, count, GameVersion.WaW, true, bodies: walk.DescribeBodies(true, failure));
            catalog.RecordLayout(zone, Platform.Xbox360, failure);
            if (failure == null) catalog.MaterialLinks = walk.XboxMaterialLinks;
            if (collectDependencies && failure == null) catalog.Dependencies = WaWAssetDependencies.Read(walk);
            if (walk.AssetRanges.Any(a => a.MenuList != null)) catalog.MenuReferences = walk;
            return catalog;
        }
        // A failed body or allocation check is final. Only legacy zones with no
        // block allocation can use the inline-only reader.
        return Read(zone, start, count, GameVersion.WaW, true,
            bodies: zone.Length >= FastFileConstants.BlockSizeLargeOffset + 4 &&
                FastFileConstants.ReadUInt32BigEndian(zone, FastFileConstants.BlockSizeLargeOffset) == 0
                ? ReadInlinePrefix(zone, start, count, GameVersion.WaW, true, false, false) : null);
    }

    // Legacy readers can establish the next offset only while the inline sequence is intact.
    // Never advance past an unknown body or assign scanner hits by their order within a type.
    internal static IEnumerable<ZoneAssetBody> ReadInlinePrefix(byte[] zone, int start, int count, GameVersion game,
        bool xbox, bool pc, bool wii, ICollection<WaWAssetRange>? inlineModels = null, InlineAssetReader? reader = null)
    {
        reader ??= new InlineAssetReader(zone, game, pc, wii, inlineModels != null);
        int header = FastFileConstants.GetZoneHeaderSize(game, xbox, pc, wii);
        WaWModelReadContext? consolePreviews = wii && inlineModels != null ? new() : null;
        WaWScriptString[]? slots = null;
        int tableBlockOffset = (start - header + 3) & ~3;
        int cursor = start + count * ZoneAssetPool.RecordSize;
        for (int i = 0; i < count; i++)
        {
            int pool = start + i * ZoneAssetPool.RecordSize;
            if (!ZoneAssetPool.TryReadRecord(zone, pool, pc, out uint type, out var order))
            {
                // MW2 can store snddriverglobals as a non-inline slot with no serialized body.
                if (game == GameVersion.MW2 && ZoneAssetPool.TryReadSlot(zone, pool, game, xbox, pc, out _, out _))
                    continue;
                yield break;
            }
            int body = cursor;
            string name;
            string label = TypeName(type, game, xbox, pc, wii);
            bool packedConstants = false, packedTextures = false, hasClips = false;
            WaWMapEntities? entities = null;
            switch (label)
            {
                case "rawfile" when reader.TryReadSharedRawFile(body, out cursor):
                    yield return new(pool, type, body, cursor, "", true, Detail: "Range verified (shared name)");
                    continue;
                case "rawfile":
                    var raw = RawFileScanner.TryParseAt(zone, cursor, game, pc, includeData: false);
                    if (raw == null || raw.HeaderOffset != cursor || (raw.HeaderSize == 20 && i != 0)) yield break;
                    name = raw.Name;
                    cursor = raw.EndOffset;
                    break;
                case "stringtable" when game == GameVersion.MW2 && !xbox && !pc && !wii:
                    if (Mw2Ps3DataEditor.InlineTable(zone, body, out cursor) is not { } mw2Table) yield break;
                    yield return new(pool, type, body, cursor, mw2Table.Name, true, true, Detail: "Inline IW4 string table");
                    continue;
                case "stringtable" when game == GameVersion.WaW || game == GameVersion.CoD4 && !xbox && !pc && !wii:
                    if (!WaWStringTableReader.TryRead(zone, body, pc, out var table)) yield break;
                    cursor = table.EndOffset;
                    bool resolved = !table.Cells.Any(cell => cell.IsUnresolved);
                    yield return new(pool, type, body, cursor, table.Name, true, resolved,
                        Detail: resolved ? "String table decoded" : "Range verified (shared cells)");
                    continue;
                case "xanim" when game == GameVersion.WaW && wii:
                case "xanim" or "fx" when game == GameVersion.WaW && xbox:
                    if (!WaWPs3AssetReader.TryReadConsoleBody(zone, body, xbox, label == "fx", out name, out cursor, consolePreviews, reader.Block)) yield break;
                    break;
                case "material" when game == GameVersion.WaW && xbox:
                    if (!TryReadNamedReference(zone, body, 0x60, out name, out cursor)) yield break;
                    yield return new(pool, type, body, cursor, name, true, Detail: "Named material reference");
                    continue;
                case "techset" when game == GameVersion.WaW && xbox:
                    if (!TryReadNamedReference(zone, body, 0xD8, out name, out cursor)) yield break;
                    break;
                case "techset" when game == GameVersion.MW2 && xbox:
                    if (!TryReadNamedReference(zone, body, 0x90, out name, out cursor)) yield break;
                    break;
                case "localize":
                    if (!reader.TryReadLocalize(body, out name, out cursor)) yield break;
                    break;
                default:
                    if (!(game == GameVersion.MW2 && pc || game == GameVersion.WaW ||
                        game == GameVersion.CoD4 && xbox) || !reader.TryRead(label, body, out name, out cursor))
                        yield break;
                    packedConstants = reader.HasPackedConstants;
                    packedTextures = reader.HasPackedTextures;
                    entities = reader.PreviewEntities;
                    hasClips = reader.PreviewCollision is { } map && WaWPlayerClip.HasClips(zone, map);
                    break;
            }
            if (inlineModels != null)
            {
                var range = new WaWAssetRange(pool, type, body, cursor) { Name = name };
                if (label == "xanim" && (consolePreviews?.Animation ?? reader.PreviewAnimation) is { } clip)
                {
                    if (slots == null)
                        ZoneAssetPool.TryReadScriptStrings(zone, game, xbox, pc, wii, out _, out _, out slots);
                    string? Resolve(ushort id) => id < slots.Length && slots[id] is { Offset: int offset } text
                        ? Encoding.Latin1.GetString(zone, offset, text.Length) : null;
                    inlineModels.Add(range with { Animation = clip.ResolveNames(Resolve) });
                }
                else if (label is not ("rawfile" or "localize" or "xanim") && reader.HasPreview)
                {
                    var preview = reader.WithPreview(range, label);
                    inlineModels.Add(preview);
                    // A packed alias can address a preceding pool pointer word in block 4.
                    int slot = tableBlockOffset + (pool - start) + (order == AssetRecordOrder.TypeFirst ? 4 : 0);
                    if (start >= header && (uint)slot < 0x20000000)
                        reader.RememberSlot(WaWModelReadContext.Block4Pointer(slot), preview);
                }
            }
            bool decoded = label == "rawfile" || label == "localize" && ZoneAssetPool.IsEndMarker(zone, body);
            string detail = label == "localize" && !decoded ? "Range verified (shared string)" :
                name.Length == 0 ? "Range verified (shared name)" : "Inline body read";
            bool editable = decoded || hasClips || label == "com_map" && reader.HasPrimaryLights ||
                label is ("game_map_sp" or "game_map_mp") && reader.HasNavigationLinks ||
                (pc || wii) && name.Length > 0 && name[0] != ',' &&
                    (label == "physpreset" || wii && label == "destructibledef" &&
                        FastFileConstants.ReadUInt32BigEndian(zone, body + 8) > 0 ||
                     wii && label == "physconstraints" &&
                        FastFileConstants.ReadUInt32BigEndian(zone, body + 4) > 0) ||
                label == "fx" && !xbox && reader.HasLocalEmitters ||
                label == "image" && reader.HasLocalImage ||
                label == "gfx_map" && reader.HasPlacements ||
                label == "material" && reader.HasLocalConstants ||
                entities is { } textBody && WaWFixedEntityEdit.CanEdit(zone, textBody);
            yield return new(pool, type, body, cursor, name, true, decoded, editable, detail)
            {
                HasPackedConstants = packedConstants, HasPackedTextures = packedTextures,
                HasLocalSamplers = label == "material" && reader.HasLocalSamplers,
                HasLocalSettings = label == "material" && reader.HasLocalSettings,
                InlineEntities = entities, HasPlayerClips = hasClips
            };
        }
    }

    // Empty technique/material records have only an inline name and no child pointers.
    internal static bool TryReadNamedReference(byte[] zone, int offset, int headerSize, out string name, out int end)
    {
        name = string.Empty;
        end = offset;
        if (offset < 0 || offset >= zone.Length - headerSize ||
            FastFileConstants.ReadUInt32BigEndian(zone, offset) != uint.MaxValue ||
            zone.AsSpan(offset + 4, headerSize - 4).ContainsAnyExcept((byte)0))
            return false;
        int start = offset + headerSize;
        int nul = Array.IndexOf(zone, (byte)0, start);
        if (zone[start] != ',' || nul <= start + 1) return false;
        name = Encoding.Latin1.GetString(zone, start, nul - start);
        end = nul + 1;
        return true;
    }

    public static string TypeName(uint type, GameVersion game, bool xbox, bool pc, bool wii)
    {
        Type? enumeration = game switch
        {
            GameVersion.WaW => pc || wii ? typeof(CoD5AssetTypePC) : xbox ? typeof(CoD5AssetTypeXbox360) : typeof(CoD5AssetTypePS3),
            GameVersion.CoD4 => pc ? typeof(CoD4AssetTypePC) : xbox || wii ? typeof(CoD4AssetTypeXbox360) : typeof(CoD4AssetTypePS3),
            GameVersion.MW2 => pc ? typeof(MW2AssetTypePC) : xbox ? typeof(MW2AssetTypeXbox360) : typeof(MW2AssetTypePS3),
            GameVersion.MW3 => typeof(Mw3AssetTypePS3),
            GameVersion.Ghosts => typeof(GhostsAssetTypePS3),
            _ => null
        };
        return (enumeration == null ? null : Enum.GetName(enumeration, (int)type)) ?? $"Unknown 0x{type:X2}";
    }
}
