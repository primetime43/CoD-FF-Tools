using System.Buffers.Binary;
using System.Text;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>A complete asset body in the packed zone. EndOffset is exclusive.</summary>
public readonly record struct WaWAssetRange(int PoolOffset, uint TypeId, int StartOffset, int EndOffset)
{
    public bool IsXbox360 { get; internal init; }
    public bool MatchesType(CoD5AssetTypePS3 type) =>
        (IsXbox360 ? WaWStringReferences.XboxReaderType(TypeId) : TypeId) == (uint)type;
    internal int? InlineNameOffset { get; init; }
    public WaWCollisionMap? CollisionMap { get; init; }
    public WaWMapEntities? MapEntities { get; init; }
    public WaWModel? Model { get; init; }
    public WaWModelPieces? ModelPieces { get; init; }
    public WaWPackIndex? PackIndex { get; init; }
    public WaWStandaloneShader? Shader { get; init; }
    public WaWLoadedSound? LoadedSound { get; init; }
    public WaWModelMaterial? Material { get; init; }
    public WaWTechSet? TechniqueSet { get; init; }
    public IReadOnlyList<WaWMaterialDetails>? MaterialDetails { get; init; }
    public WaWModelImage? Image { get; init; }
    /// <summary>Image definitions physically stored in this asset, including nested textures.</summary>
    public IReadOnlyList<WaWModelImage>? Images { get; init; }
    public WaWGraphicsWorld? GraphicsWorld { get; init; }
    public WaWNavigationGraph? Navigation { get; init; }
    public IReadOnlyList<WaWPrimaryLight>? PrimaryLights { get; init; }
    public WaWCommonWorld? CommonWorld { get; init; }
    public WaWLightDefinition? LightDefinition { get; init; }
    public WaWDestructibleDefinition? Destructible { get; init; }
    public IReadOnlyList<WaWPhysicsAsset>? PhysicsAssets { get; init; }
    public WaWPhysicsAsset? TopLevelPhysics
    {
        get
        {
            if (PhysicsAssets != null)
                foreach (var asset in PhysicsAssets)
                    if (asset.Offset == StartOffset)
                        return asset;
            return null;
        }
    }
    public WaWEffect? Effect { get; init; }
    public WaWImpactEffects? ImpactEffects { get; init; }
    public WaWFont? Font { get; init; }
    public WaWXAnim? Animation { get; init; }
    public WaWWeaponPreview? WeaponPreview { get; init; }
    internal Platform? InlineWeaponPlatform { get; init; }
    public Platform WeaponPlatform => InlineWeaponPlatform ?? (IsXbox360 ? Platform.Xbox360 : Platform.PS3);
    public string? WeaponDisplayName { get; init; }
    public WaWStringTable? StringTable { get; init; }
    internal WaWWeaponPreviewReferences? WeaponPreviewReferences { get; init; }
    public WaWSoundAliasList? Sound { get; init; }
    public WaWSoundDriverGlobals? SoundDriverGlobals { get; init; }
    public string? Name { get; init; }
    public uint? UnresolvedNamePointer { get; init; }
    public WaWMenuList? MenuList { get; init; }
    internal IReadOnlyList<WaWNamedAsset>? NamedAssets { get; init; }
    public int BlockStartOffset { get; init; }
    public int BlockEndOffset { get; init; }
}

/// <summary>Resolves shared WaW XStrings by tracking block 4 allocations while reading the zone.</summary>
public sealed class WaWStringReferences
{
    private const int StringBlock = 4;
    private const uint BlockOffsetMask = 0x1FFFFFFF;
    private const uint InlinePointer = uint.MaxValue;
    internal const int MaxStringBytes = 16_384;
    private readonly byte[] _zone;
    private readonly HashSet<int> _externalStringOffsets;
    private readonly Dictionary<int, (int Offset, int Length)> _strings;

    internal WaWStringReferences(byte[] zone, Dictionary<int, (int Offset, int Length)> strings,
        IReadOnlyDictionary<int, WaWTechSet> techSets, IReadOnlyList<WaWAssetRange> assetRanges,
        int verifiedAssetCount, int verifiedEndOffset, int verifiedEndBlockOffset, HashSet<int>? external = null)
    {
        _externalStringOffsets = external ?? [];
        _zone = zone;
        _strings = strings;
        TechSets = techSets;
        AssetRanges = assetRanges;
        VerifiedAssetCount = verifiedAssetCount;
        VerifiedEndOffset = verifiedEndOffset;
        VerifiedEndBlockOffset = verifiedEndBlockOffset;
    }

    /// <summary>TechSets read in asset-pool order, keyed by zero-based record index.</summary>
    public IReadOnlyDictionary<int, WaWTechSet> TechSets { get; }
    /// <summary>Verified ranges in asset-pool order, when requested.</summary>
    public IReadOnlyList<WaWAssetRange> AssetRanges { get; }
    internal IReadOnlyList<WaWMaterialLink> XboxMaterialLinks { get; private set; } = [];
    public int VerifiedAssetCount { get; }
    /// <summary>The exclusive end of the verified data in the packed zone.</summary>
    public int VerifiedEndOffset { get; }
    /// <summary>The block 4 allocation cursor at that same point.</summary>
    public int VerifiedEndBlockOffset { get; }
    internal bool UsesPcAssetIds { get; init; }
    internal bool HasLegacyRawAllocation { get; private init; }
    internal bool UsesWholeZoneBlock4 { get; private init; }
    internal WaWStreamedImageSizes? StreamSizes { get; private init; }
    internal WaWReadFailure? ReadFailure { get; private init; }
    internal IEnumerable<int> StringAddresses => _strings.Keys;
    internal (int Address, int Offset, int Length) InlineStringAt(int offset)
    {
        foreach (var (address, value) in _strings)
            if (value.Offset == offset) return (address, offset, value.Length);
        throw new InvalidDataException($"No inline string starts at 0x{offset:X}.");
    }

    public static WaWStringReferences Create(byte[] zone, bool isXbox360, IReadOnlyList<WaWStringTable> tables,
        int lastLocalizeOffset = -1, bool collectTechSets = false, bool collectAssetRanges = false,
        bool collectNamedAssets = false) =>
        CreateCore(zone, isXbox360, tables, lastLocalizeOffset, collectTechSets, collectAssetRanges, collectNamedAssets, null);

    internal static WaWStringReferences ReadForValidation(byte[] zone, bool metadata, WaWZoneStreams streams) =>
        CreateCore(zone, false, [], -1, metadata, true, metadata, streams);

    internal static WaWStringReferences InspectForResize(byte[] zone, Platform platform, WaWBlock4Relocation? trace = null,
        bool collectMenus = false)
    {
        if (platform == Platform.PS3) return WaWPs3Validator.InspectForResize(zone, trace);
        if (platform == Platform.Xbox360) return InspectXboxForResize(zone, trace);
        if (platform is not (Platform.PC or Platform.Wii)) throw new ArgumentOutOfRangeException(nameof(platform));
        var block = new WaWNativeBlock(zone, platform == Platform.PC, trace);
        return block.Read(collectMenus) ?? throw new InvalidDataException(block.Failure ?? $"Incomplete {platform} asset stream or block 4 allocation.");
    }

    internal static WaWStringReferences InspectXboxForResize(byte[] zone, WaWBlock4Relocation? trace = null)
    {
        var walk = ReadXbox(zone, trace, out string? failure);
        if (failure != null) throw new InvalidDataException(failure);
        return walk;
    }

    // Xbox uses the same packed block 4 addressing, with its own pool IDs and
    // resource layouts. A complete file walk alone cannot authorize relocation.
    internal static WaWStringReferences ReadXbox(byte[] zone, WaWBlock4Relocation? trace, out string? failure, bool collectNamedAssets = false)
    {
        var issues = new List<WaWValidationIssue>();
        uint[] sizes = Enumerable.Range(0, 7).Select(i => ReadWord(zone, 8 + i * 4)).ToArray();
        var streams = new WaWZoneStreams(sizes, issues, collectMaterials: trace == null) { Relocation = trace, ExternalStringUses = [] };
        var walk = ReadXboxForValidation(zone, streams, collectNamedAssets, issues);
        failure = issues.FirstOrDefault()?.Message;
        if (walk.VerifiedAssetCount != ReadWord(zone, FastFileConstants.GetAssetCountOffset(GameVersion.WaW, true, false)) ||
            walk.VerifiedEndBlockOffset != sizes[4])
            failure ??= "Incomplete Xbox 360 asset stream or block 4 allocation.";
        int header = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, true, false);
        if (!WaWZoneAssetList.MatchesPayload(zone, header, walk.VerifiedEndOffset, false))
            failure ??= "The Xbox 360 payload length or trailing padding does not match the asset stream.";
        return walk;
    }

    internal static WaWStringReferences ReadXboxForValidation(byte[] zone, WaWZoneStreams streams,
        bool collectNamedAssets, List<WaWValidationIssue> issues)
    {
        var walk = CreateCore(zone, true, [], -1, false, true, collectNamedAssets, streams);
        walk.XboxMaterialLinks = streams.Materials;
        // Table-to-table aliases can be detached by the cell writer. Other
        // asset types must keep the original string at its allocation.
        foreach (var (pointer, cursor) in streams.ExternalStringUses!)
        {
            if (!walk.TryResolve(pointer, out int file, out _) || file >= cursor)
                issues.Add(new("pointer-before-allocation", WaWValidationSeverity.Error,
                    $"Xbox 360 string pointer 0x{pointer:X8} does not reference a loaded string at 0x{cursor:X}.", cursor, pointer));
            else
                walk._externalStringOffsets.Add(file);
        }
        return walk;
    }

    private static WaWStringReferences CreateCore(byte[] zone, bool isXbox360, IReadOnlyList<WaWStringTable> tables,
        int lastLocalizeOffset, bool collectTechSets, bool collectAssetRanges, bool collectNamedAssets, WaWZoneStreams? streams)
    {
        var techSets = new Dictionary<int, WaWTechSet>();
        List<WaWAssetRange>? assetRanges = collectAssetRanges ? [] : null;
        var strings = MapStrings(zone, isXbox360, tables, lastLocalizeOffset, collectTechSets ? techSets : null,
            assetRanges, out int count, out int end, out int endBlock, out var context, collectNamedAssets: collectNamedAssets,
            streams: streams);
        if (!isXbox360 && assetRanges != null && zone.Length >= FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, false) &&
            (count != ReadWord(zone, FastFileConstants.GetAssetCountOffset(GameVersion.WaW, false, false)) ||
                endBlock != ReadWord(zone, FastFileConstants.BlockSizeLargeOffset)) &&
            IsLegacyRawZoneCandidate(zone, out int table, out int assetCount))
        {
            if (count == assetCount && IsWholeZoneRawAllocation(zone, assetRanges, table, end, endBlock))
            {
                return new WaWStringReferences(zone, strings, techSets, assetRanges.AsReadOnly(), count, end, endBlock)
                    { HasLegacyRawAllocation = true, UsesWholeZoneBlock4 = true, StreamSizes = context?.StreamSizes };
            }

            var legacyRanges = new List<WaWAssetRange>();
            var legacyStrings = MapStrings(zone, false, tables, lastLocalizeOffset, null, legacyRanges,
                out int legacyCount, out int legacyEnd, out int legacyBlock, out _, useFullBlockLimit: true);
            if (legacyCount == assetCount &&
                ReadWord(zone, FastFileConstants.BlockSizeLargeOffset) ==
                    legacyRanges[^1].StartOffset - table - assetCount * ZoneAssetPool.RecordSize &&
                ReadWord(zone, 0) == legacyEnd - FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, false))
            {
                // The first walk may stop before reaching a rawfile. Its header is
                // the largest temporary allocation in this rawfile/localize layout.
                streams?.BeginAsset(legacyCount, CoD5AssetTypePS3.rawfile);
                using var frame = streams?.PushTemporary();
                streams?.Allocate(0, 12, 4, legacyRanges[^1].StartOffset);
                return new WaWStringReferences(zone, legacyStrings, techSets, legacyRanges.AsReadOnly(),
                    legacyCount, legacyEnd, legacyBlock) { HasLegacyRawAllocation = true };
            }
        }
        return new WaWStringReferences(zone, strings, techSets,
            assetRanges is null ? [] : assetRanges.AsReadOnly(), count, end, endBlock)
            { StreamSizes = context?.StreamSizes, ReadFailure = context?.ReadFailure };
    }

    // Some raw-only builds include the zone header and every temporary RawFile
    // header in block 4. Require an exact overcount and an inline empty footer.
    private static bool IsWholeZoneRawAllocation(byte[] zone, List<WaWAssetRange> ranges, int table, int end, int endBlock)
    {
        if (end != ReadWord(zone, FastFileConstants.BlockSizeLargeOffset) ||
            end - endBlock != table + ranges.Count * FastFileConstants.RawFileHeaderSize_Standard ||
            ReadWord(zone, 0) != end - 0x24 || ReadWord(zone, 0x10) != 0 || ReadWord(zone, 0x14) != 0)
            return false;

        var footer = ranges[^1];
        return footer.Name is { Length: > 0 } name && name[0] != ',' && !Path.HasExtension(name) &&
            ReadWord(zone, footer.StartOffset + 4) == 0 &&
            ranges.All(a => a.TypeId == (uint)CoD5AssetTypePS3.rawfile && ReadWord(zone, a.StartOffset) == InlinePointer);
    }

    private static bool IsLegacyRawZoneCandidate(byte[] zone, out int table, out int count)
    {
        count = 0;
        if (!WaWZoneAssetList.TryLocate(zone, false, out _, out table) ||
            table != FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, false))
            return false;
        count = (int)ReadWord(zone, FastFileConstants.GetAssetCountOffset(GameVersion.WaW, false, false));
        if (count == 0 || ReadWord(zone, table + (count - 1) * ZoneAssetPool.RecordSize) != (uint)CoD5AssetTypePS3.rawfile)
            return false;
        for (int i = 0; i < count; i++)
            if (ReadWord(zone, table + i * ZoneAssetPool.RecordSize) is not ((uint)CoD5AssetTypePS3.rawfile or (uint)CoD5AssetTypePS3.localize))
                return false;
        return true;
    }

    public bool TryResolve(uint pointer, out int offset, out ReadOnlyMemory<byte> bytes)
    {
        offset = -1;
        bytes = default;
        if (!TryGetStringLocation(_strings, pointer, out var location))
            return false;

        offset = location.Offset;
        bytes = _zone.AsMemory(offset, location.Length);
        return true;
    }

    public string? ReadMenuText(WaWMenuText text)
    {
        if (text.Pointer == InlinePointer && text.InlineOffset >= 0 && text.InlineLength >= 0 &&
            text.InlineOffset <= _zone.Length - text.InlineLength)
            return Encoding.Latin1.GetString(_zone, text.InlineOffset, text.InlineLength);
        return TryResolve(text.Pointer, out _, out var bytes) ? Encoding.Latin1.GetString(bytes.Span) : null;
    }

    // A complete byte range alone says nothing about how much of the body was decoded.
    internal IEnumerable<ZoneAssetBody> DescribeBodies(bool xbox = false, string? relocationFailure = null)
    {
        uint localize = FastFileConstants.GetLocalizeAssetType(GameVersion.WaW, xbox, false);
        uint rawfile = FastFileConstants.GetRawFileAssetType(GameVersion.WaW, xbox, false);
        var sharedText = new HashSet<int>();
        var content = xbox ? null : new WaWAssetContent(_zone, this);
        var sharedValues = WaWMaterialEditor.SharedValues(AssetRanges.SelectMany(r => r.MaterialDetails ?? []));
        foreach (var range in AssetRanges)
        {
            if (range.TypeId == localize &&
                TryResolve(ReadWord(_zone, range.StartOffset), out int text, out _))
                sharedText.Add(text);
            if (range.StringTable is { } table)
                foreach (var cell in table.Cells)
                    if (cell.IsUnresolved && TryResolve(cell.Pointer, out int offset, out _))
                        sharedText.Add(offset);
        }

        for (int index = 0; index < AssetRanges.Count; index++)
        {
            var range = AssetRanges[index];
            bool reference = range.TypeId != localize && range.Name?.StartsWith(',') == true;
            bool full = false;
            bool editable = false;
            string detail = "Range verified";
            if (reference)
                detail = "Range verified (named reference)";
            else if (range.UnresolvedNamePointer is uint pointer)
                detail = $"Range verified (unresolved name 0x{pointer:X8})";
            else if (range.ImpactEffects is { } impact && range.Name == "")
                detail = $"Range verified ({impact.NameStorage} empty name)";
            else if (!string.IsNullOrEmpty(range.Name))
            {
                if (range.TypeId == rawfile)
                    full = editable = RawFileScanner.IsSerializedName(range.Name);
                else if (range.TypeId == localize)
                {
                    uint value = ReadWord(_zone, range.StartOffset);
                    full = value == InlinePointer || TryResolve(value, out _, out _);
                    editable = value == InlinePointer && !sharedText.Contains(range.StartOffset + 8)
                        && !_externalStringOffsets.Contains(range.StartOffset + 8)
                        && ReadWord(_zone, range.StartOffset + 4) == InlinePointer;
                    if (!editable) detail = full ? "Range verified (shared text or key)" : "Range verified (unresolved text)";
                }
                else if (range.StringTable is { } table)
                {
                    full = table.Cells.All(cell => !cell.IsUnresolved || TryResolve(cell.Pointer, out _, out _));
                    editable = relocationFailure == null && full && table.Cells.Count != 0;
                    if (relocationFailure != null) detail = $"Read-only table · {relocationFailure}";
                }
                else if (xbox && range.MenuList is { } list)
                {
                    editable = relocationFailure == null && list.Slots.Any(s => s.Pointer >= uint.MaxValue - 1 &&
                        s.Menu != null && ReadMenuText(s.Menu.Name) is { Length: > 0 } name && !name.StartsWith(','));
                    detail = $"{list.DeclaredCount:N0} menu slots";
                }
                else if (xbox && WaWEffectEditor.CanEdit(range))
                {
                    editable = true;
                    detail = $"{range.Effect!.Elements.Count:N0} local emitters";
                }
                else if (range.SoundDriverGlobals != null)
                {
                    full = true;
                    detail = "Sound driver settings decoded";
                }
                else if (range.ModelPieces is { } pieces)
                    detail = $"{pieces.Pieces.Count:N0} of {pieces.DeclaredCount:N0} model pieces";
                else if (range.PackIndex is { } pack)
                    detail = $"{pack.Entries.Count:N0} of {pack.DeclaredCount:N0} pack entries";
                else if (range.Shader is { } shader)
                    detail = $"{shader.Stage} program • {shader.Program.ProgramSize:N0} bytes";
                else if (range.LoadedSound is { } sound)
                    detail = sound.EmbeddedBytes is uint size ? $"{size:N0} audio bytes" : "No inline audio";
                else if (!xbox)
                    editable = range.Material?.Details?.Constants.Entries.Any(c =>
                            c.ValueOffset >= 0 && !sharedValues.Contains(c.ValueOffset)) == true ||
                        WaWValueEditor.CanEdit(range) || WaWEffectEditor.CanEdit(range) ||
                            WaWValueEditor.CanEditTiming(range) || WaWDestructibleEditor.CanEdit(range) ||
                            range.TopLevelPhysics is WaWPhysicsConstraints constraints && WaWValueEditor.CanEditConstraints(constraints) ||
                            TechSets.TryGetValue(index, out var set) && set.Techniques.Any(t =>
                                t.Passes.Any(p => p.Arguments.Any(a => a.LiteralOffset.HasValue))) ||
                            range.Image?.CanReplace(_zone) == true ||
                            range.TopLevelPhysics is WaWPhysicsPreset preset && WaWValueEditor.CanEdit(preset) ||
                            range.Material?.Details is { } material && WaWMaterialEditor.CanEditSettings(material) ||
                        WaWWeaponDefinition.CanEdit(range) || range.PrimaryLights?.Count > 0 ||
                        range.Navigation?.CanEditLinks == true ||
                        range.MenuList?.Slots.Any(slot => slot.Menu is { Items.Count: > 0 }) == true ||
                        (range.MapEntities ?? range.CollisionMap?.MapEntities) is { TextLength: > 0 } entities &&
                            entities.TextOffset >= range.StartOffset && entities.TextOffset < range.EndOffset;
            }
            if (!full && !reference && range.UnresolvedNamePointer == null &&
                (!string.IsNullOrEmpty(range.Name) || range.ImpactEffects != null && range.Name == "") &&
                content?.Complete(range, index) == true)
            {
                full = true;
                if (detail == "Range verified") detail = "Local content decoded";
            }
            yield return new(range.PoolOffset, range.TypeId, range.StartOffset, range.EndOffset,
                range.Name, true, full, editable, detail)
            {
                CanResizeRawFile = xbox && relocationFailure == null && range.TypeId == rawfile && editable
            };
        }
    }

    public string? ReadPs3LocalizedText(WaWAssetRange asset)
    {
        if (!asset.MatchesType(CoD5AssetTypePS3.localize) || asset.StartOffset < 0 ||
            asset.EndOffset > _zone.Length || asset.EndOffset - asset.StartOffset < 8)
            return null;
        uint pointer = ReadWord(_zone, asset.StartOffset);
        if (pointer != InlinePointer)
            return TryResolve(pointer, out _, out var data) ? Encoding.Latin1.GetString(data.Span) : null;
        int textStart = asset.StartOffset + 8;
        int end = ReadStringEnd(_zone, textStart);
        return end > textStart && end <= asset.EndOffset
            ? Encoding.Latin1.GetString(_zone, textStart, end - textStart - 1) : null;
    }

    public static IReadOnlyList<WaWStringTable> Resolve(byte[] zone, bool isXbox360, IReadOnlyList<WaWStringTable> tables)
    {
        if (!tables.Any(table => table.Cells.Any(cell => cell.IsUnresolved)))
            return tables;

        return Create(zone, isXbox360, tables).ResolveTables(tables);
    }

    public IReadOnlyList<WaWStringTable> ResolveTables(IReadOnlyList<WaWStringTable> tables) =>
        _strings.Count == 0 ? tables : tables.Select(ResolveTable).ToArray();

    private WaWStringTable ResolveTable(WaWStringTable table)
    {
        WaWStringTableCell[]? resolved = null;
        for (int i = 0; i < table.Cells.Count; i++)
        {
            var cell = table.Cells[i];
            if (cell.StringOffset is int owner && cell.Pointer == InlinePointer && _externalStringOffsets.Contains(owner))
            {
                resolved ??= table.Cells.ToArray();
                resolved[i] = cell with { UsedOutsideTables = true };
            }
            if (!cell.IsUnresolved || !TryResolve(cell.Pointer, out int offset, out var bytes))
                continue;

            resolved ??= table.Cells.ToArray();
            resolved[i] = new WaWStringTableCell(cell.Pointer, offset, Encoding.Latin1.GetString(bytes.Span));
        }
        return resolved == null ? table : table with { Cells = resolved };
    }

    // Map only Xbox layouts with an explicit reader. The original pool ID stays on the range.
    internal static uint XboxReaderType(uint id) => (CoD5AssetTypeXbox360)id switch
    {
        CoD5AssetTypeXbox360.localize => (uint)CoD5AssetTypePS3.localize,
        CoD5AssetTypeXbox360.rawfile => (uint)CoD5AssetTypePS3.rawfile,
        CoD5AssetTypeXbox360.stringtable => (uint)CoD5AssetTypePS3.stringtable,
        CoD5AssetTypeXbox360.techset => (uint)CoD5AssetTypePS3.techset,
        CoD5AssetTypeXbox360.menufile => (uint)CoD5AssetTypePS3.menufile,
        CoD5AssetTypeXbox360.xanim => (uint)CoD5AssetTypePS3.xanim,
        CoD5AssetTypeXbox360.xmodel => (uint)CoD5AssetTypePS3.xmodel,
        CoD5AssetTypeXbox360.fx => (uint)CoD5AssetTypePS3.fx,
        CoD5AssetTypeXbox360.weapon => (uint)CoD5AssetTypePS3.weapon,
        CoD5AssetTypeXbox360.sound => (uint)CoD5AssetTypePS3.sound,
        CoD5AssetTypeXbox360.material => (uint)CoD5AssetTypePS3.material,
        _ => uint.MaxValue
    };

    private static Dictionary<int, (int Offset, int Length)> MapStrings(byte[] zone, bool isXbox360,
        IReadOnlyList<WaWStringTable> tables, int lastLocalizeOffset, Dictionary<int, WaWTechSet>? techSets,
        List<WaWAssetRange>? assetRanges, out int verifiedAssetCount, out int verifiedEndOffset, out int verifiedEndBlockOffset,
        out WaWModelReadContext? context, bool useFullBlockLimit = false, bool collectNamedAssets = false,
        WaWZoneStreams? streams = null)
    {
        context = null;
        verifiedAssetCount = verifiedEndOffset = verifiedEndBlockOffset = 0;
        var strings = new Dictionary<int, (int Offset, int Length)>();
        if (!WaWZoneAssetList.TryReadScriptStrings(zone, isXbox360, out _, out int assetTableStart, out var scriptStrings))
            return strings;

        int headerSize = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, isXbox360, isPC: false);
        int countOffset = FastFileConstants.GetAssetCountOffset(GameVersion.WaW, isXbox360, isPC: false);
        int tableSize = (int)ReadWord(zone, countOffset) * ZoneAssetPool.RecordSize;
        uint blockSize = useFullBlockLimit ? BlockOffsetMask + 1 : ReadWord(zone, FastFileConstants.BlockSizeLargeOffset);
        int blockCursor = Align4(assetTableStart - headerSize) + tableSize;
        streams?.SetAssetTable(blockCursor - tableSize, tableSize);
        if (blockCursor > blockSize || blockSize > BlockOffsetMask + 1)
            return strings;

        foreach (var slot in scriptStrings)
        {
            if (slot.Offset is int offset)
                strings.Add(offset - headerSize, (offset, slot.Length));
        }

        int fileCursor = assetTableStart + tableSize;
        verifiedEndOffset = fileCursor;
        verifiedEndBlockOffset = blockCursor;
        int lastAssetOffset = lastLocalizeOffset;
        var tablesByOffset = new Dictionary<int, WaWStringTable>();
        foreach (var table in tables)
        {
            tablesByOffset.TryAdd(table.HeaderOffset, table);
            lastAssetOffset = Math.Max(lastAssetOffset, table.HeaderOffset);
        }
        const uint localizeId = (uint)CoD5AssetTypePS3.localize;
        const uint rawfileId = (uint)CoD5AssetTypePS3.rawfile;
        const uint stringTableId = (uint)CoD5AssetTypePS3.stringtable;
        List<(int Index, uint Pointer)>? packedNames = null;
        var models = context = (assetRanges != null || techSets != null)
            ? new WaWModelReadContext { Streams = streams } : null;

        bool FitsBlock4(int requiredEnd)
        {
            if (requiredEnd >= 0 && requiredEnd <= blockSize)
                return true;
            if (models != null)
                models.ReadFailure = new(fileCursor, $"Asset requires block 4 through 0x{requiredEnd:X} " +
                    $"(exclusive), beyond the declared 0x{blockSize:X} bytes.");
            return false;
        }

        for (int record = assetTableStart;
            record < assetTableStart + tableSize && (techSets != null || assetRanges != null || fileCursor <= lastAssetOffset);
            record += ZoneAssetPool.RecordSize)
        {
            int start = fileCursor;
            if (models != null)
            {
                models.ReadFailure = null;
                models.Effect = null;
                models.ImageRecords.Clear();
                models.Image = null;
            }
            int blockStart = blockCursor;
            uint poolType = ReadWord(zone, record);
            uint type = isXbox360 ? XboxReaderType(poolType) : poolType;
            if (isXbox360 && type == uint.MaxValue) break;
            if (isXbox360 && type != localizeId)
            {
                if (start > zone.Length - 4) break;
                uint name = ReadWord(zone, start);
                if (name != InlinePointer && ((name - 1) >> 29 != 4 || ((name - 1) & BlockOffsetMask) >= blockSize))
                    break;
            }
            streams?.BeginAsset(verifiedAssetCount + 1, (CoD5AssetTypePS3)type);
            using var frame = streams?.PushTemporary();
            uint namePointer = 0;
            string? assetName = null;
            int? inlineNameOffset = null;
            WaWMenuText effectName = default;
            WaWMenuList? menuList = null;
            WaWStringTable? stringTable = null;
            WaWCollisionMap? collisionMap = null;
            WaWMapEntities? mapEntities = null;
            IReadOnlyList<WaWNamedAsset>? namedAssets = null;
            IReadOnlyList<WaWPhysicsAsset>? physicsAssets = null;
            IReadOnlyList<WaWMaterialDetails>? materialDetails = null;
            WaWTechSet? topLevelTechSet = null;
            WaWStandaloneShader? shader = null;
            uint slot = WaWModelReadContext.Block4Pointer(Align4(assetTableStart - headerSize) + record - assetTableStart + 4);
            if (type == localizeId)
            {
                // Localize headers load into temporary block 0. Their inline XStrings use block 4.
                streams?.Allocate(0, 8, 4, start);
                if (fileCursor > zone.Length - 8)
                    break;
                uint text = ReadWord(zone, fileCursor);
                uint key = ReadWord(zone, fileCursor + 4);
                streams?.Relocation?.Reference(start, text);
                streams?.Relocation?.Reference(start + 4, key);
                fileCursor += 8;
                int textStart = fileCursor;
                int keyStart = text == InlinePointer ? ReadStringEnd(zone, textStart) : textStart;
                if (keyStart < 0)
                    break;
                streams?.RecordString(text, textStart);
                streams?.RecordString(key, keyStart);
                int end = key == InlinePointer ? ReadStringEnd(zone, keyStart) : keyStart;
                if (end < 0 || end - textStart > blockSize - blockCursor)
                    break;
                if (text == InlinePointer)
                    strings.Add(blockCursor, (textStart, keyStart - textStart - 1));
                if (key == InlinePointer)
                {
                    strings.Add(blockCursor + keyStart - textStart, (keyStart, end - keyStart - 1));
                    inlineNameOffset = keyStart;
                    if (assetRanges != null)
                        assetName = Encoding.Latin1.GetString(zone, keyStart, end - keyStart - 1);
                }
                else
                {
                    namePointer = key;
                }
                blockCursor += end - textStart;
                fileCursor = end;
            }
            else if (type == rawfileId)
            {
                // The fixed header loads into block 0. Only an inline name and the payload occupy block 4.
                streams?.Allocate(0, 12, 4, start);
                if (!RawFileScanner.TryReadWaWRawFile(zone, start, out namePointer, out int dataOffset, out int length) ||
                    (isXbox360 && namePointer != InlinePointer))
                    break;
                int nameStart = start + 12;
                streams?.RecordReference(namePointer);
                streams?.Relocation?.Reference(start, namePointer);
                int end = dataOffset + length + 1;
                if (end - nameStart > blockSize - blockCursor)
                    break;
                if (namePointer == InlinePointer)
                {
                    strings.Add(blockCursor, (nameStart, dataOffset - nameStart - 1));
                    inlineNameOffset = nameStart;
                    if (assetRanges != null)
                        assetName = Encoding.Latin1.GetString(zone, nameStart, dataOffset - nameStart - 1);
                }
                fileCursor = end;
                blockCursor += end - nameStart;
                streams?.Relocation?.RawFile(start, blockCursor, length);
            }
            else if (type == stringTableId)
            {
                if (!tablesByOffset.TryGetValue(fileCursor, out var table) &&
                    !WaWStringTableReader.TryRead(zone, fileCursor, out table))
                    break;

                int nameBlockOffset = Align4(blockCursor) + 0x10;
                int nameLength = table.CellArrayOffset - table.HeaderOffset - 0x10 - 1;
                streams?.Relocation?.Align(blockCursor, 4);
                streams?.Relocation?.Align(nameBlockOffset + nameLength + 1, 4);
                int stringBlockOffset = Align4(nameBlockOffset + nameLength + 1) + table.Cells.Count * sizeof(uint);
                int endBlockOffset = stringBlockOffset + (table.EndOffset - table.StringDataOffset);
                if (!FitsBlock4(endBlockOffset))
                    break;

                strings.Add(nameBlockOffset, (table.HeaderOffset + 0x10, nameLength));
                assetName = table.Name;
                inlineNameOffset = table.HeaderOffset + 0x10;
                for (int cellIndex = 0; cellIndex < table.Cells.Count; cellIndex++)
                {
                    var cell = table.Cells[cellIndex];
                    // Packed XStrings must already exist when this cell loads.
                    if (isXbox360 && cell.IsUnresolved)
                        streams?.CheckData(cell.Pointer, table.CellArrayOffset + cellIndex * 4, endBlockOffset,
                            "table string", 1, alignment: 1, resolved: TryGetStringLocation(strings, cell.Pointer, out _));
                    streams?.RecordReference(cell.Pointer);
                    streams?.Relocation?.Reference(table.CellArrayOffset + cellIndex * 4, cell.Pointer);
                    if (cell.Pointer == InlinePointer && cell.StringOffset is int offset)
                        strings.Add(stringBlockOffset + offset - table.StringDataOffset, (offset, cell.Value!.Length));
                }
                fileCursor = table.EndOffset;
                blockCursor = endBlockOffset;
                stringTable = table;
            }
            else if (isXbox360 && type == (uint)CoD5AssetTypePS3.techset)
            {
                const int techSetSize = 0xD8;
                if (!ZoneAssetCatalog.TryReadNamedReference(zone, start, techSetSize, out var name, out int end) ||
                    !FitsBlock4(blockCursor + name.Length + 1))
                    break;
                assetName = name;
                inlineNameOffset = start + techSetSize;
                strings.Add(blockCursor, (start + techSetSize, name.Length));
                fileCursor = end;
                blockCursor += name.Length + 1;
            }
            else if (!isXbox360 && type is (uint)CoD5AssetTypePS3.vertexshader or (uint)CoD5AssetTypePS3.pixelshader)
            {
                var stage = type == (uint)CoD5AssetTypePS3.vertexshader ? WaWShaderStage.Vertex : WaWShaderStage.Pixel;
                int end = fileCursor, blockEnd = blockCursor;
                if (!WaWTechSetReader.TryReadShaderBody(zone, stage, InlinePointer, ref end, ref blockEnd, streams, out var program) ||
                    !FitsBlock4(blockEnd))
                    break;
                AddTechSetString(program.Name);
                if (assetRanges != null)
                {
                    shader = new WaWStandaloneShader(stage, slot, program);
                    namePointer = program.NamePointer;
                    inlineNameOffset = program.Name?.FileOffset;
                    if (program.Name is { } name)
                        assetName = Encoding.Latin1.GetString(zone, name.FileOffset, name.Length);
                }
                fileCursor = end;
                blockCursor = blockEnd;
            }
            else if (!isXbox360 && type == (uint)CoD5AssetTypePS3.techset)
            {
                if (!WaWTechSetReader.TryReadPs3(zone, fileCursor, blockCursor, out var techSet, streams, models?.PassData) ||
                    !FitsBlock4(techSet.EndBlockOffset))
                    break;

                AddTechSetString(techSet.Name);
                if (assetRanges != null)
                {
                    inlineNameOffset = techSet.Name?.FileOffset;
                    if (techSet.Name is { } setName)
                        assetName = Encoding.Latin1.GetString(zone, setName.FileOffset, setName.Length);
                    else
                        namePointer = ReadWord(zone, start);
                }
                foreach (var technique in techSet.Techniques)
                    AddTechSetString(technique.Name);
                foreach (var shaderName in techSet.ShaderNames)
                    AddTechSetString(shaderName);
                techSets?.Add((record - assetTableStart) / ZoneAssetPool.RecordSize, techSet);
                topLevelTechSet = techSet;
                fileCursor = techSet.EndOffset;
                blockCursor = techSet.EndBlockOffset;
            }
            else if (WaWPs3AssetReader.TryRead(zone, (CoD5AssetTypePS3)type, isXbox360,
                fileCursor, blockCursor, (int)blockSize, assetRanges != null, collectNamedAssets && assetRanges != null, models,
                out int endFile, out int endBlock, out var inlineNames, out menuList, out collisionMap, out mapEntities,
                out namedAssets, out physicsAssets, out materialDetails))
            {
                foreach (var name in inlineNames)
                    AddTechSetString(name);
                if (assetRanges != null)
                {
                    int nameField = (CoD5AssetTypePS3)type switch
                    {
                        CoD5AssetTypePS3.image => 0x30,
                        CoD5AssetTypePS3.gfx_map => 4,
                        _ => 0
                    };
                    // GfxWorld can serialize an auxiliary string before its name.
                    int nameIndex = type == (uint)CoD5AssetTypePS3.gfx_map &&
                        ReadWord(zone, start) == InlinePointer ? 1 : 0;
                    namePointer = ReadWord(zone, start + nameField);
                    if (namePointer == InlinePointer && inlineNames.Count > nameIndex)
                    {
                        var name = inlineNames[nameIndex];
                        inlineNameOffset = name.FileOffset;
                        assetName = Encoding.Latin1.GetString(zone, name.FileOffset, name.Length);
                        if (type == (uint)CoD5AssetTypePS3.fx)
                            effectName = new WaWMenuText(namePointer, name.FileOffset, name.Length);
                    }
                    else if (type == (uint)CoD5AssetTypePS3.fx)
                        effectName = new WaWMenuText(namePointer, -1, 0);
                }
                fileCursor = endFile;
                blockCursor = endBlock;
            }
            else
            {
                break;
            }
            if (assetRanges != null)
            {
                if (namePointer is not (0 or InlinePointer))
                    (packedNames ??= []).Add((assetRanges.Count, namePointer));
                if (models != null)
                {
                    if (type == (uint)CoD5AssetTypePS3.loaded_sound && models.LoadedSound is { } loaded)
                    {
                        models.LoadedSounds[slot] = loaded;
                    }
                    else if (type == (uint)CoD5AssetTypePS3.material)
                    {
                        string? materialName = assetName;
                        if (materialName == null && TryGetStringLocation(strings, namePointer, out var name))
                            materialName = Encoding.Latin1.GetString(zone, name.Offset, name.Length);
                        models.Materials[slot] = models.Material with { Pointer = slot, Name = materialName };
                    }
                    else if (type == (uint)CoD5AssetTypePS3.image)
                    {
                        models.ImageNames[slot] = (namePointer, assetName);
                        if (models.Image != null)
                            models.Images[slot] = models.Image;
                    }
                    else if (type == (uint)CoD5AssetTypePS3.xmodel && models.Model != null)
                    {
                        models.ModelAliases[slot] = models.Model;
                    }
                    else if (type == (uint)CoD5AssetTypePS3.fx)
                    {
                        models.EffectAliases[slot] = new WaWEffectIdentity(start, effectName);
                    }
                    else if (topLevelTechSet != null)
                    {
                        models.MaterialTechSets[slot] = topLevelTechSet;
                    }
                }
                assetRanges.Add(new WaWAssetRange(record, poolType, start, fileCursor)
                {
                    IsXbox360 = isXbox360, Name = assetName, InlineNameOffset = inlineNameOffset,
                    MenuList = menuList, CollisionMap = collisionMap, MapEntities = mapEntities,
                    StringTable = stringTable,
                    NamedAssets = namedAssets,
                    Model = type == (uint)CoD5AssetTypePS3.xmodel ? models?.Model : null,
                    ModelPieces = type == (uint)CoD5AssetTypePS3.xmodelpieces ? models?.ModelPieces : null,
                    PackIndex = type == (uint)CoD5AssetTypePS3.packindex ? models?.PackIndex : null,
                    Shader = shader,
                    LoadedSound = type == (uint)CoD5AssetTypePS3.loaded_sound ? models?.LoadedSound : null,
                    Image = type == (uint)CoD5AssetTypePS3.image ? models?.Image : null,
                    Images = models?.ImageRecords.Count > 0 ? models.ImageRecords.ToArray() : null,
                    Material = type == (uint)CoD5AssetTypePS3.material && models != null
                        ? models.Material : null,
                    MaterialDetails = materialDetails is { Count: > 0 } ? materialDetails : null,
                    GraphicsWorld = type == (uint)CoD5AssetTypePS3.gfx_map ? models?.GraphicsWorld : null,
                    Navigation = type is (uint)CoD5AssetTypePS3.game_map_sp or (uint)CoD5AssetTypePS3.game_map_mp
                        ? models?.Navigation : null,
                    CommonWorld = type == (uint)CoD5AssetTypePS3.com_map ? models?.CommonWorld : null,
                    PrimaryLights = type == (uint)CoD5AssetTypePS3.com_map && models?.PrimaryLights is { } lights
                        ? Array.AsReadOnly(lights) : null,
                    LightDefinition = type == (uint)CoD5AssetTypePS3.lightdef ? models?.LightDefinition : null,
                    Destructible = type == (uint)CoD5AssetTypePS3.destructibledef ? models?.Destructible : null,
                    PhysicsAssets = physicsAssets is { Count: > 0 } ? physicsAssets : null,
                    Effect = type == (uint)CoD5AssetTypePS3.fx ? models?.Effect : null,
                    ImpactEffects = type == (uint)CoD5AssetTypePS3.impactfx ? models?.ImpactEffects : null,
                    Font = type == (uint)CoD5AssetTypePS3.font ? models?.Font : null,
                    Animation = type == (uint)CoD5AssetTypePS3.xanim ? models?.Animation : null,
                    WeaponPreviewReferences = type == (uint)CoD5AssetTypePS3.weapon ? models?.WeaponPreview : null,
                    Sound = type == (uint)CoD5AssetTypePS3.sound ? models?.Sound : null,
                    SoundDriverGlobals = type == (uint)CoD5AssetTypePS3.snddriverglobals ? models?.SoundDriverGlobals : null,
                    BlockStartOffset = blockStart, BlockEndOffset = blockCursor
                });
            }
            streams?.CompleteAsset(start);
            verifiedAssetCount++;
            verifiedEndOffset = fileCursor;
            verifiedEndBlockOffset = blockCursor;
        }
        if (models != null && verifiedAssetCount * ZoneAssetPool.RecordSize == tableSize && blockCursor == blockSize)
            models.ResolveStreamedImages(fileCursor, ReadWord(zone, 0), ReadWord(zone, 0x10), ReadWord(zone, 0x14), zone.Length);
        if (packedNames != null && assetRanges != null)
        {
            foreach (var (index, pointer) in packedNames)
            {
                var range = assetRanges[index];
                assetRanges[index] = TryGetStringLocation(strings, pointer, out var location)
                    ? range with { Name = Encoding.Latin1.GetString(zone, location.Offset, location.Length) }
                    : range with { UnresolvedNamePointer = pointer };
            }
        }
        if (assetRanges != null)
        {
            if (models != null)
            {
                foreach (var asset in assetRanges)
                {
                    if (asset.Images is { } images)
                        foreach (var image in images)
                            image.Name ??= ReadMappedString(image.NamePointer);
                    if (asset.MaterialDetails is { } materials)
                        foreach (var material in materials)
                            ResolveMaterialDetails(material, models);
                }
                foreach (var model in models.ModelAliases.Values.Distinct())
                {
                    model.AssetName ??= ReadMappedString(model.AssetNamePointer);
                    model.Materials = Array.AsReadOnly(model.Materials.Select(binding => ResolveMaterial(binding, models)).ToArray());
                }
            }
            ResolveCollisionMapEntities(assetRanges);
            for (int i = 0; i < assetRanges.Count; i++)
            {
                var range = assetRanges[i];
                if (range.LoadedSound is { Name: null } loaded && range.Name != null)
                    assetRanges[i] = range with { LoadedSound = loaded with { Name = range.Name } };
                if (range.Material is { } material && models != null)
                {
                    range = range with { Material = ResolveMaterial(material, models) };
                    assetRanges[i] = range;
                }
                if (range.PhysicsAssets is { } physics && models != null)
                {
                    range = range with { PhysicsAssets = Array.AsReadOnly(physics.Select(asset => ResolvePhysics(asset, models)).ToArray()) };
                    assetRanges[i] = range;
                }
                if (range.CollisionMap is { Data: { Constraints.Count: > 0 } data } map && models != null)
                {
                    var resolved = data with { Constraints = ResolveConstraints(data.Constraints, models) };
                    range = range with { CollisionMap = map with { Data = resolved } };
                    assetRanges[i] = range;
                }
                if (range.MenuList is { } menuList && models != null)
                {
                    assetRanges[i] = range with
                    {
                        MenuList = menuList with { Slots = Array.AsReadOnly(menuList.Slots.Select(slot =>
                            slot.Menu is { } menu ? slot with { Menu = ResolveMenuMaterials(menu, models) } : slot).ToArray()) }
                    };
                }
                else if (range.PrimaryLights is { } lights)
                {
                    var resolved = lights.Select(light => light.DefinitionName == null &&
                        TryGetStringLocation(strings, light.DefinitionNamePointer, out var location)
                        ? light with { DefinitionName = Encoding.Latin1.GetString(zone, location.Offset, location.Length) } : light);
                    assetRanges[i] = range with { PrimaryLights = Array.AsReadOnly(resolved.ToArray()) };
                }
                else if (range.LightDefinition is { AttenuationImage: null } definition && models != null &&
                    models.Images.TryGetValue(definition.AttenuationPointer, out var image))
                    assetRanges[i] = range with
                    {
                        LightDefinition = definition with { AttenuationName = definition.AttenuationName ?? image.Name, AttenuationImage = image }
                    };
                else if (range.Effect is { Elements.Count: > 0 } effect && models != null)
                {
                    var elements = effect.Elements.Select(element => element with
                    {
                        References = Array.AsReadOnly(element.References.Select(reference =>
                            ResolveEffectVisual(reference, models)).ToArray())
                    });
                    assetRanges[i] = range with { Effect = effect with { Elements = Array.AsReadOnly(elements.ToArray()) } };
                }
                else if (range.ImpactEffects is { Rows.Count: > 0 } table && models != null)
                {
                    var rows = table.Rows.Select(row => row with
                    {
                        Slots = Array.AsReadOnly(row.Slots.Select(slot => ResolveImpactEffect(slot, models)).ToArray())
                    });
                    assetRanges[i] = range with { ImpactEffects = table with { Rows = Array.AsReadOnly(rows.ToArray()) } };
                }
                else if (range.Font is { } font && models != null)
                {
                    var glyphs = font.Glyphs;
                    if (glyphs.Count == 0 && models.FontGlyphs.TryGetValue(font.GlyphPointer, out var shared) &&
                        font.GlyphCount <= shared.Count)
                        glyphs = Array.AsReadOnly(shared.Take((int)font.GlyphCount).ToArray());
                    assetRanges[i] = range with { Font = font with
                    {
                        Glyphs = glyphs,
                        Material = ResolveMaterial(font.Material, models),
                        GlowMaterial = ResolveMaterial(font.GlowMaterial, models)
                    } };
                }
                else if (range.Sound is { DeclaredCount: > 0 } sound && models != null)
                {
                    var aliases = sound.Aliases;
                    if (aliases.Count == 0 && models.SoundAliasArrays.TryGetValue(sound.AliasArrayPointer, out var shared) &&
                        sound.DeclaredCount <= shared.Count)
                        aliases = shared.Take((int)sound.DeclaredCount).ToArray();
                    assetRanges[i] = range with
                    {
                        Sound = sound with { Aliases = Array.AsReadOnly(aliases.Select(alias => ResolveSoundAlias(alias, models)).ToArray()) }
                    };
                }
                else if (range.WeaponPreviewReferences is { } weapon && models != null)
                {
                    var names = new Dictionary<int, string>();
                    var empty = new HashSet<int>();
                    void Include(int offset, string? name)
                    {
                        if (!string.IsNullOrEmpty(name))
                            names[offset] = name;
                        else if (name == "")
                            empty.Add(offset);
                    }

                    foreach (var (offset, text) in weapon.Strings)
                        Include(offset, ResolveText(text));
                    foreach (var (offset, model) in weapon.Models)
                        Include(offset, ModelName(model, models));
                    var materials = weapon.Materials.ToDictionary(p => p.Key, p => ResolveMaterial(p.Value, models));
                    foreach (var (offset, binding) in materials)
                        Include(offset, binding.Name);
                    foreach (var (offset, weaponEffect) in weapon.Effects)
                    {
                        uint pointer = ReadWord(zone, weapon.Header + offset);
                        if (weaponEffect is { } target || models.EffectAliases.TryGetValue(pointer, out target))
                            Include(offset, ResolveText(target.Name));
                    }
                    for (int offset = 0xE0; offset < 0x140; offset += 2)
                    {
                        ushort id = BinaryPrimitives.ReadUInt16BigEndian(zone.AsSpan(weapon.Header + offset));
                        if (id != 0) Include(offset, ReadScriptString(id));
                    }

                    IReadOnlyList<string> Slots(int start, int count) =>
                        Names(Enumerable.Range(0, count).Select(slot => names.GetValueOrDefault(start + slot * 4)));
                    var flames = new List<WaWFlameTable>();
                    var bounce = new Dictionary<int, string>();
                    var tableSounds = new Dictionary<int, WaWWeaponAddress>();
                    WaWWeaponAddress Protect(WaWWeaponAddress address) =>
                        streams == null || streams.IsShared(address.Pointer) || streams.IsShared(address.NestedName)
                            ? address with { InlineText = -1 } : address;
                    foreach (var (field, child) in weapon.Tables)
                    {
                        foreach (var (offset, address) in child.Addresses)
                            tableSounds[child.Header + offset] = Protect(address);
                        if (field == 0x270)
                        {
                            foreach (var (offset, text) in child.Strings)
                                if (ResolveText(text) is { Length: > 0 } soundName)
                                    bounce[offset / 4] = soundName;
                            continue;
                        }
                        var values = new float[WaWFlameTable.Parameters.Count];
                        for (int j = 0; j < values.Length; j++)
                            values[j] = BinaryPrimitives.ReadSingleBigEndian(zone.AsSpan(child.Header + j * 4));
                        var sounds = new Dictionary<int, string>();
                        foreach (var (offset, text) in child.Strings)
                            if (offset >= 460 && ResolveText(text) is { Length: > 0 } soundName)
                                sounds[(offset - 460) / 4] = soundName;
                        flames.Add(new(field == 0x99C, child.Header,
                            child.Strings.TryGetValue(424, out var flameName) ? ResolveText(flameName) : null,
                            Array.AsReadOnly(values),
                            child.Materials.ToDictionary(p => (p.Key - 428) / 4, p => ResolveMaterial(p.Value, models)), sounds));
                    }
                    assetRanges[i] = range with
                    {
                        WeaponPreviewReferences = null,
                        WeaponDisplayName = names.GetValueOrDefault(4),
                        WeaponPreview = new WaWWeaponPreview(
                            Slots(80, WaWWeaponDefinition.AnimationCount), names.GetValueOrDefault(76),
                            Slots(12, 16), Slots(900, 16))
                        {
                            FieldNames = names,
                            EmptyStringOffsets = empty,
                            // Only a complete stream walk can identify later users of an inline name.
                            Addresses = weapon.Addresses.ToDictionary(p => p.Key, p => Protect(p.Value)),
                            BounceOffset = weapon.Tables.GetValueOrDefault(0x270)?.Header ?? -1,
                            TableSounds = tableSounds,
                            Materials = materials,
                            Accuracy = WaWWeaponAccuracyCurve.Read(zone, weapon, names),
                            FlameTables = flames,
                            BounceSounds = bounce,
                            EmbeddedModels = Array.AsReadOnly(weapon.Models.Values
                                .Select(reference => (Name: ModelName(reference, models), Model: ResolveModel(reference, models)))
                                .Where(binding => binding.Name != null && binding.Model is { Surfaces.Count: > 0 })
                                .Select(binding => (binding.Name!, binding.Model!)).Distinct().ToArray())
                        }
                    };
                }
                else if (range.Animation is { } animation)
                {
                    assetRanges[i] = range with
                    {
                        Animation = animation.ResolveNames(ReadScriptString)
                    };
                }
            }
            ResolveMenuSlots(assetRanges);
        }
        return strings;

        WaWMenu ResolveMenuMaterials(WaWMenu menu, WaWModelReadContext context) => menu with
        {
            Background = ResolveMaterial(menu.Background, context),
            Items = Array.AsReadOnly(menu.Items.Select(item => item with
            {
                Background = ResolveMaterial(item.Background, context),
                ListBox = item.ListBox is { } box ? box with
                {
                    SelectIcon = ResolveMaterial(box.SelectIcon, context),
                    Background = ResolveMaterial(box.Background, context),
                    Highlight = ResolveMaterial(box.Highlight, context)
                } : null
            }).ToArray())
        };

        WaWModelMaterial ResolveMaterial(WaWModelMaterial binding, WaWModelReadContext context)
        {
            if (binding.Pointer == 0 && binding.Details == null)
                return binding;
            var resolved = binding.Details != null ? binding : context.Materials.GetValueOrDefault(binding.Pointer, binding);
            var textures = resolved.Details?.Textures.Entries;
            return resolved with
            {
                Pointer = binding.Pointer,
                Name = resolved.Name ?? resolved.Details?.Name ?? ReadMappedString(resolved.NamePointer),
                ColorImage = resolved.ColorImage ?? textures?.FirstOrDefault(texture => texture.Semantic == 2 && texture.Image != null).Image,
                PreviewImage = resolved.PreviewImage ?? (textures is { Count: 1 } ? textures[0].Image : null)
            };
        }

        void ResolveMaterialDetails(WaWMaterialDetails material, WaWModelReadContext context)
        {
            material.Name ??= ReadMappedString(material.NamePointer);
            material.TechniqueSet ??= context.MaterialTechSets.GetValueOrDefault(material.TechniqueSetPointer);
            if (material.TechniqueSet is { } technique)
                material.TechniqueSetName = technique.Name is { } name
                    ? Encoding.Latin1.GetString(zone, name.FileOffset, name.Length) : ReadMappedString(ReadWord(zone, technique.StartOffset));

            var textures = FindMaterialTable(material.Textures, context.MaterialTextures);
            material.Textures = textures with { Entries = Array.AsReadOnly(textures.Entries.Select(texture =>
            {
                if (texture.IsWater)
                    return texture;
                var image = texture.Image ?? context.Images.GetValueOrDefault(texture.ResourcePointer);
                return texture with { Image = image, ImageName = texture.ImageName ?? image?.Name ??
                    ReadMappedString(texture.ImageNamePointer) };
            }).ToArray()) };
            material.Constants = FindMaterialTable(material.Constants, context.MaterialConstants);
            material.States = FindMaterialTable(material.States, context.MaterialStates);
        }

        static WaWMaterialTable<T> FindMaterialTable<T>(WaWMaterialTable<T> table, Dictionary<uint, IReadOnlyList<T>> tables) =>
            table.Entries.Count == 0 && table.DeclaredCount > 0 &&
            tables.TryGetValue(table.Pointer, out var entries) && entries.Count >= table.DeclaredCount
                ? table with { Entries = entries.Count == table.DeclaredCount ? entries : Array.AsReadOnly(entries.Take(table.DeclaredCount).ToArray()) }
                : table;

        WaWPhysicsAsset ResolvePhysics(WaWPhysicsAsset asset, WaWModelReadContext context) => asset switch
        {
            WaWPhysicsPreset preset => preset with
            {
                Name = ResolvePhysicsText(preset.Name),
                SoundAliasPrefix = ResolvePhysicsText(preset.SoundAliasPrefix)
            },
            WaWPhysicsConstraints constraints => constraints with
            {
                Name = ResolvePhysicsText(constraints.Name),
                Slots = ResolveConstraints(constraints.Slots, context)
            },
            _ => asset
        };

        IReadOnlyList<WaWPhysicsConstraint> ResolveConstraints(IReadOnlyList<WaWPhysicsConstraint> slots,
            WaWModelReadContext context) => Array.AsReadOnly(slots.Select(slot => slot with
            {
                First = slot.First with { Name = ResolvePhysicsText(slot.First.Name) },
                Second = slot.Second with { Name = ResolvePhysicsText(slot.Second.Name) },
                Material = ResolveMaterial(slot.Material, context)
            }).ToArray());

        WaWPhysicsText ResolvePhysicsText(WaWPhysicsText text) => text.Value == null
            ? text with { Value = ReadMappedString(text.Pointer) }
            : text;

        string? ResolveText(WaWMenuText text) => text.InlineOffset >= 0
            ? Encoding.Latin1.GetString(zone, text.InlineOffset, text.InlineLength)
            : ReadMappedString(text.Pointer);

        WaWImpactEffectSlot ResolveImpactEffect(WaWImpactEffectSlot slot, WaWModelReadContext context)
        {
            var target = slot.Target;
            if (target == null && context.EffectAliases.TryGetValue(slot.Pointer, out var alias))
                target = alias;
            if (target is not { } effect)
                return slot;

            return slot with
            {
                Target = null,
                EffectName = ResolveText(effect.Name),
                EffectOffset = effect.Offset
            };
        }

        static IReadOnlyList<string> Names(IEnumerable<string?> values) => Array.AsReadOnly(values.OfType<string>()
            .Select(name => name.TrimStart(',')).Where(name => name.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());

        string? ModelName((uint Pointer, WaWModel? Model) reference, WaWModelReadContext context)
        {
            var model = ResolveModel(reference, context);
            return (model?.AssetName ?? ReadMappedString(model?.AssetNamePointer ?? 0))?.TrimStart(',');
        }

        static WaWModel? ResolveModel((uint Pointer, WaWModel? Model) reference, WaWModelReadContext context) =>
            reference.Model ?? context.ModelAliases.GetValueOrDefault(reference.Pointer);

        string? ReadScriptString(ushort id) => id < scriptStrings.Length &&
            scriptStrings[id] is { Offset: int start } value
                ? Encoding.Latin1.GetString(zone, start, value.Length) : null;

        void AddTechSetString(WaWTechSetString? value)
        {
            if (value is { } text)
                strings.Add(text.BlockOffset, (text.FileOffset, text.Length));
        }

        WaWEffectReference ResolveEffectVisual(WaWEffectReference original, WaWModelReadContext context)
        {
            HashSet<uint>? visited = null;
            var reference = original;
            while (true)
            {
                var material = reference.Material is { } binding ? ResolveMaterial(binding, context) : (WaWModelMaterial?)null;
                string? name = reference.Name ?? reference.Kind switch
                {
                    WaWEffectReferenceKind.Material => material?.Name
                        ?? ReadMappedString(reference.NamePointer),
                    WaWEffectReferenceKind.Model => context.ModelAliases.TryGetValue(reference.Pointer, out var model)
                        ? model.AssetName ?? ReadMappedString(model.AssetNamePointer)
                        : ReadMappedString(reference.NamePointer),
                    _ => ReadMappedString(reference.Pointer)
                };
                if (name != null)
                    return original with
                    {
                        Name = name, Material = material,
                        Model = reference.Kind == WaWEffectReferenceKind.Model
                            ? reference.Model ?? context.ModelAliases.GetValueOrDefault(reference.Pointer) : null
                    };
                if (!context.EffectVisualSlots.TryGetValue(reference.Pointer, out var slot) ||
                    slot.Kind != reference.Kind || !(visited ??= []).Add(reference.Pointer))
                    return original;
                reference = slot;
            }
        }

        WaWSoundAlias ResolveSoundAlias(WaWSoundAlias alias, WaWModelReadContext context)
        {
            var file = alias.File ?? context.SoundFiles.GetValueOrDefault(alias.FilePointer);
            if (file != null)
            {
                var loaded = file.Loaded ?? ResolveLoadedSound(file.LoadedSoundPointer, context);
                var prime = file.Prime ?? context.PrimedSounds.GetValueOrDefault(file.PrimePointer);
                if (prime is { Name: null }) prime = prime with { Name = ReadMappedString(prime.NamePointer) };
                if (loaded is { Name: null }) loaded = loaded with { Name = ReadMappedString(loaded.NamePointer) };
                file = file with
                {
                    Loaded = loaded, Prime = prime,
                    Directory = file.Directory ?? ReadMappedString(file.DirectoryPointer),
                    Name = file.Name ?? ReadMappedString(file.NamePointer) ?? loaded?.Name ?? (file.NamePointer == 0 ? prime?.Name : null),
                    EmbeddedBytes = file.EmbeddedBytes ?? loaded?.EmbeddedBytes ?? (prime?.Offset != null ? prime.Size : null),
                    EmbeddedOffset = file.EmbeddedOffset ?? loaded?.EmbeddedOffset ?? prime?.Offset
                };
            }
            return alias with
            {
                Name = alias.Name ?? ReadMappedString(alias.NamePointer), File = file,
                Subtitle = ResolveText(alias.SubtitleSource), SecondaryAlias = ResolveText(alias.SecondarySource),
                ChainAlias = ResolveText(alias.ChainSource)
            };
        }

        static WaWLoadedSound? ResolveLoadedSound(uint pointer, WaWModelReadContext context)
        {
            HashSet<uint>? visited = null;
            while (pointer != 0)
            {
                if (context.LoadedSounds.TryGetValue(pointer, out var sound))
                    return sound;
                if (!context.LoadedSoundSlots.TryGetValue(pointer, out uint next) || !(visited ??= []).Add(pointer))
                    break;
                pointer = next;
            }
            return null;
        }

        string? ReadMappedString(uint pointer) => TryGetStringLocation(strings, pointer, out var name)
            ? Encoding.Latin1.GetString(zone, name.Offset, name.Length) : null;
    }

    private static void ResolveCollisionMapEntities(List<WaWAssetRange> ranges)
    {
        var aliases = new Dictionary<int, WaWMapEntities>();
        foreach (var range in ranges)
            if (range.CollisionMap?.MapEntities is { AliasBlockOffset: int blockOffset } body)
                aliases.Add(blockOffset, body);

        for (int i = 0; i < ranges.Count; i++)
        {
            var range = ranges[i];
            if (range.CollisionMap is { MapEntities: null, MapEntitiesPointer: uint pointer } map &&
                TryGetBlock4Offset(pointer, out int blockOffset) && aliases.TryGetValue(blockOffset, out var body))
                ranges[i] = range with { CollisionMap = map with { MapEntities = body } };
        }
    }

    internal static void ResolveMenuSlots(List<WaWAssetRange> ranges)
    {
        var slots = new Dictionary<int, WaWMenuSlot>();
        foreach (var range in ranges)
            if (range.MenuList is { } menuList)
                foreach (var slot in menuList.Slots)
                    if (slot.BlockOffset >= 0)
                        slots.Add(slot.BlockOffset, slot);

        var resolved = new Dictionary<int, WaWMenu?>();
        var visited = new List<int>();
        for (int i = 0; i < ranges.Count; i++)
        {
            var range = ranges[i];
            if (range.MenuList is not { } menuList)
                continue;
            WaWMenuSlot[]? updated = null;
            for (int index = 0; index < menuList.Slots.Count; index++)
            {
                var slot = menuList.Slots[index];
                if (slot.Menu != null || slot.Pointer == 0)
                    continue;
                var menu = Resolve(slot);
                if (menu == null)
                    continue;
                updated ??= menuList.Slots.ToArray();
                updated[index] = slot with { Menu = menu };
            }
            if (updated != null)
                ranges[i] = range with { MenuList = menuList with { Slots = Array.AsReadOnly(updated) } };
        }

        WaWMenu? Resolve(WaWMenuSlot slot)
        {
            visited.Clear();
            while (slot.Menu == null)
            {
                if (resolved.TryGetValue(slot.BlockOffset, out var cached))
                {
                    slot = slot with { Menu = cached };
                    break;
                }
                // Cache an empty result before following the next slot to stop cycles.
                resolved.Add(slot.BlockOffset, null);
                visited.Add(slot.BlockOffset);
                if (!TryGetBlock4Offset(slot.Pointer, out int blockOffset) ||
                    !slots.TryGetValue(blockOffset, out var target))
                    break;
                slot = target;
            }
            foreach (int offset in visited)
                resolved[offset] = slot.Menu;
            return slot.Menu;
        }
    }

    private static bool TryGetStringLocation(Dictionary<int, (int Offset, int Length)> strings, uint pointer,
        out (int Offset, int Length) location)
    {
        location = default;
        return TryGetBlock4Offset(pointer, out int blockOffset) && strings.TryGetValue(blockOffset, out location);
    }

    private static bool TryGetBlock4Offset(uint pointer, out int blockOffset)
    {
        uint packed = pointer - 1;
        blockOffset = (int)(packed & BlockOffsetMask);
        return packed >> 29 == StringBlock;
    }

    private static int ReadStringEnd(byte[] zone, int offset)
    {
        int length = zone.AsSpan(offset, Math.Min(MaxStringBytes, zone.Length - offset)).IndexOf((byte)0);
        return length < 0 ? -1 : offset + length + 1;
    }

    private static int Align4(int value) => (value + 3) & ~3;

    private static uint ReadWord(byte[] zone, int offset) => BinaryPrimitives.ReadUInt32BigEndian(zone.AsSpan(offset));
}
