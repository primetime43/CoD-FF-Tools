namespace FastFileLib.Iw4;

// Replay typed allocations after the pool. Queued readers report serialized spans,
// including some children read synchronously. Memory alignment consumes no file bytes.
// A complete replay must reach both declared ends. For mixed zones a
// prefix also needs agreement from every recorded shared string within it.
internal sealed class LargeAllocationWalk
{
    private readonly LargeSurfaceBuffers.Replay _buffers = new();
    private readonly List<Pointer> _spans = [];
    private readonly List<(int Field, Pointer Pointer, string? Label)> _fields = [];
    public void Track(int field, Pointer pointer, string? label = null)
    {
        if (pointer.Kind != PointerKind.Null) _fields.Add((field, pointer, label));
    }

    public void TrackPacked(int field, uint raw, string label)
    {
        if (raw != 0 && raw < uint.MaxValue - 1) Track(field, new Pointer((int)raw), label);
    }
    private readonly List<(int Field, Pointer Pointer)> _direct = [];
    private bool _aliasesOrdered;
    private readonly List<(int Field, Pointer Pointer)> _aliases = [];
    private readonly Dictionary<Pointer, int> _uses = [];
    private readonly Dictionary<Pointer, int> _counts = [];
    private readonly HashSet<Pointer> _sounds = [];

    public void LodGroup(ZonePointer<XModelSurfs> group, int count)
    {
        if (group.Kind == PointerKind.Offset) _counts[group] = count;
    }

    public void RecordUse(Pointer pointer, int position) => _uses.TryAdd(pointer, position);
    private readonly List<Pointer> _unsupported = [];
    private readonly HashSet<Pointer> _temporary = [];
    private readonly HashSet<Pointer> _literals = [];

    public void ShaderLiteral(int field, ZonePointer<float[]> pointer)
    {
        _literals.Add(pointer);
        Direct(field, pointer);
        ArrayReference(field, pointer, 4);
    }

    public void Begin<T>(ZonePointer<T> pointer, ZoneStreamBlock? block = null)
    {
        if (block == ZoneStreamBlock.Temp) _temporary.Add(pointer);
        // Reject unmodelled child streams, even if the final size happens to match.
        if (pointer is not (ZonePointer<BaseAsset> or ZonePointer<MenuDef> or ZonePointer<Material>
            or ZonePointer<TracerDef> or ZonePointer<XModel> or ZonePointer<FxEffectDef>
            or ZonePointer<MaterialTechnique> or ZonePointer<MaterialTechniqueSet>
            or ZonePointer<MaterialVertexDeclaration> or ZonePointer<MaterialVertexShader> or ZonePointer<MaterialPixelShader>
            or ZonePointer<MaterialShaderArgument[]> or ZonePointer<FontGlyph[]> or ZonePointer<GfxImage>
            or ZonePointer<GfxImageLoadDef> or ZonePointer<MaterialTextureDef[]> or ZonePointer<MaterialConstantDef[]>
            or ZonePointer<GfxStateBits[]> or ZonePointer<int[]>
            or ZonePointer<WeaponDef> or ZonePointer<string> or ZonePointer<byte[]>
            or ZonePointer<ushort[]> or ZonePointer<float[]> or ZonePointer<StringTableCell[]>
            or ZonePointer<StructuredDataDef[]> or ZonePointer<StructuredDataEnum[]>
            or ZonePointer<StructuredDataEnumEntry[]> or ZonePointer<StructuredDataStruct[]>
            or ZonePointer<StructuredDataStructProperty[]> or ZonePointer<StructuredDataIndexedArray[]>
            or ZonePointer<StructuredDataEnumedArray[]> or ZonePointer<ExpressionSupportingData>
            or ZonePointer<Statement> or ZonePointer<ExpressionEntry[]> or ZonePointer<ExpressionString>
            or ZonePointer<StaticDvar> or ZonePointer<MenuEventHandlerSet> or ZonePointer<MenuEventHandler>
            or ZonePointer<SetLocalVarData> or ZonePointer<ItemDef> or ZonePointer<ItemFloatExpression[]>
            or ZonePointer<ConditionalScript> or ZonePointer<EditFieldDef> or ZonePointer<TextScrollDef>
            or ZonePointer<NewsTickerDef> or ZonePointer<ItemKeyHandler> or ZonePointer<ListBoxDef>) &&
            !typeof(Pointer[]).IsAssignableFrom(typeof(T)))
            _unsupported.Add(pointer);
        _spans.Add(pointer);
    }
    // Immediate readers consume these fixed rows before resolving their children.
    public void InlineRows<T>(int offset, int stride, T[] rows)
    {
        if (rows.Length == 0) return;
        var pointer = new ZonePointer<T[]>(-1);
        pointer.SetSourceSpan(offset, checked(stride * rows.Length));
        pointer.SetResult(rows);
        Begin(pointer);
    }

    private sealed class ArraySpan(int alignment) : Pointer(-1)
    {
        internal int Alignment => alignment;
    }

    // Array readers that decode directly from a slice have no resolver
    // pointer. Their serialized span still participates in allocation order.
    internal void ArrayBytes(int offset, int length, int alignment = 4)
    {
        if (length == 0) return;
        var span = new ArraySpan(alignment);
        span.SetSourceSpan(offset, length);
        _spans.Add(span);
    }

    public void Sound(Pointer pointer) => _sounds.Add(pointer);

    public void ArrayReference(int field, Pointer pointer, int count)
    {
        if (pointer is { Kind: PointerKind.Offset, StreamBlockIndex: (int)ZoneStreamBlock.Large })
        {
            _direct.Add((field, pointer));
            _counts.Add(pointer, count);
        }
    }

    public void Direct(int field, Pointer pointer, string? label = null)
    {
        Track(field, pointer, label);
        if (pointer is { Kind: PointerKind.Offset, StreamBlockIndex: (int)ZoneStreamBlock.Large } &&
            pointer is ZonePointer<string> or ZonePointer<MaterialTechnique> or ZonePointer<MaterialVertexDeclaration> or ZonePointer<WeaponDef> or ZonePointer<Statement> or
                ZonePointer<ExpressionString> or ZonePointer<ExpressionSupportingData>)
            _direct.Add((field, pointer));
    }

    public void Alias(int field, Pointer pointer)
    {
        if (pointer.Kind == PointerKind.Inline ||
            pointer is { Kind: PointerKind.Offset, StreamBlockIndex: (int)ZoneStreamBlock.Large })
            _aliases.Add((field, pointer));
    }

    // For mixed zones the first tables are independently replayable from
    // the pool. Never resume after a different asset, or guess its extent.
    internal static void ResolveLeadingTables(XAssetList list, byte[] zone, int capacity, Iw4Allocations stats)
    {
        if (stats.PoolBlockOffset == null || list.Assets is not [{ Type: XAssetType.StringTable }, ..]) return;
        var prefix = new LargeAllocationWalk();
        foreach (var slot in list.Assets)
        {
            if (slot.XAssetPtr is not { Raw: -1, HasSourceSpan: true } body) return;
            if (slot.Type != XAssetType.StringTable)
            {
                prefix.Finish(list, zone, body.SourceOffset, capacity, stats, prefixOnly: true);
                return;
            }
            if (body is not { SourceLength: 16, Result: StringTable table } ||
                table.NamePtr is not { Raw: -1 } name ||
                table.StringsPtr is not { Raw: -1, Result: { } cells } array ||
                array.SourceLength != cells.Length * 8L) return;
            prefix.Begin(body);
            prefix.Begin(name);
            prefix.Begin(array);
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i].StringPtr is not { IsInsert: false } text) return;
                if (text.Kind == PointerKind.Inline) prefix.Begin(text);
                else if (text.Kind == PointerKind.Offset)
                {
                    if (text.StreamBlockIndex != (int)ZoneStreamBlock.Large) return;
                    prefix.Direct(array.SourceOffset + i * 8, text);
                }
            }
        }
    }

    internal void Bridge(XAssetList pool, byte[] zone, Iw4Allocations stats, int previousEnd,
        int floor, int limit, int fileEnd, int blockEnd)
    {
        var assets = pool.Assets;
        if (previousEnd < 0 || limit <= previousEnd || blockEnd < floor ||
            assets[previousEnd].XAssetPtr is not { HasSourceSpan: true } begin) return;
        for (int j = previousEnd; j < limit; j++)
        {
            if (assets[j].XAssetPtr is not { Raw: -1, HasSourceSpan: true }) return;
            if (assets[j].Type is not (XAssetType.Techset or XAssetType.MenuFile or XAssetType.Material
                or XAssetType.RawFile or XAssetType.XModel or XAssetType.Fx or XAssetType.XAnim or XAssetType.Weapon
                or XAssetType.Image or XAssetType.LightDef or XAssetType.Tracer or XAssetType.PhysPreset
                or XAssetType.ImpactFx or XAssetType.LeaderboardDef or XAssetType.StringTable
                or XAssetType.StructuredDataDef or XAssetType.FxMap or XAssetType.GfxMap
                or XAssetType.GameMapMp or XAssetType.ColMapMp)) return;
        }
        int before = stats.CheckedIntermediateBytes;
        Finish(pool, zone, fileEnd, blockEnd, stats, interval: (begin.SourceOffset, floor));
        if (stats.CheckedIntermediateBytes > before && stats.LargePrefixEnd == floor &&
            stats.LargePrefixFileEnd == begin.SourceOffset)
        {
            stats.LargePrefixEnd = blockEnd;
            stats.LargePrefixFileEnd = fileEnd;
        }
    }

    // Both later worlds must reuse the same path. The inline common-world
    // name then supplies an independent end for the preceding allocations.
    internal void ResolveWorldPrefix(XAssetList pool, byte[] zone, int capacity, Iw4Allocations stats)
    {
        if (stats.LargePrefixFileEnd is not int file || stats.LargePrefixEnd is not int floor) return;
        var assets = pool.Assets;
        int first = Array.FindIndex(assets, a => a.XAssetPtr?.SourceOffset == file);
        int common = Array.FindIndex(assets, a => a.Type == XAssetType.ComMap);
        if (first < 0 || common < first || common + 1 >= assets.Length ||
            assets[common].XAssetPtr?.Result is not CommonWorld { GetDisplayName: { Length: > 0 } } world ||
            assets[common + 1].XAssetPtr?.Result is not FxWorld fx ||
            fx.NamePtr is not { StreamBlockIndex: (int)ZoneStreamBlock.Large } path || path.Offset >= capacity ||
            !assets.Skip(common + 2).Any(a => a.XAssetPtr?.Result is GfxWorld map &&
                map.Header.Name.Raw == path.Raw && map.Header.PrimaryLightCount == world.Lights.Length &&
                map.Header.BaseName.Result == Path.GetFileNameWithoutExtension(world.GetDisplayName))) return;
        Bridge(pool, zone, stats, first, floor, common, world.Offset, path.Offset);
    }

    public void Finish(XAssetList list, byte[] zone, int end, int capacity, Iw4Allocations stats, bool prefixOnly = false,
        (int File, int Block)? interval = null)
    {
        if (list.AssetsPtr is not { HasSourceSpan: true } pool || stats.PoolBlockOffset is not int start)
            return;
        if (!prefixOnly && interval == null)
        {
            // Stop at the first unmodelled root. Independently bounded
            // intervals never supply a size for an intervening unknown record.
            foreach (var slot in list.Assets)
            {
                if (slot.XAssetPtr is not { HasSourceSpan: true } body) return;
                if (slot.Type is XAssetType.RawFile or XAssetType.Localize or XAssetType.StringTable
                    or XAssetType.StructuredDataDef or XAssetType.Menu or XAssetType.MenuFile or XAssetType.Weapon
                    or XAssetType.Techset or XAssetType.Font or XAssetType.AddonMapEnts or XAssetType.Material)
                    continue;
                end = body.SourceOffset;
                prefixOnly = true;
                break;
            }
        }
        int file = interval?.File ?? pool.SourceOffset + pool.SourceLength;
        if (_unsupported.Any(p => p.SourceOffset >= file && p.SourceOffset < end &&
            (!interval.HasValue || p is not (ZonePointer<XModelParent[]> or ZonePointer<XModelQuat[]> or
                ZonePointer<Vec3[]> or ZonePointer<XModelPartClassification[]> or ZonePointer<DObjAnimMat[]> or
                ZonePointer<XModelSurfs> or ZonePointer<XSurface[]> or ZonePointer<XBoneInfo[]> or
                ZonePointer<PhysCollmap> or ZonePointer<PhysPreset> or ZonePointer<Vec2[]> or
                ZonePointer<XModelCollSurf[]> or ZonePointer<FxElemDef[]> or
                ZonePointer<FxElemVelStateSample[]> or ZonePointer<FxElemVisStateSample[]> or
                ZonePointer<FxElemVisual[]> or ZonePointer<FxEffectDefRef> or
                ZonePointer<FxElemExtendedDef> { Result.SparkFountainDef: not null } or
                ZonePointer<MapEntities> or ZonePointer<PhysGeometry[]> or ZonePointer<PhysBrush> or ZonePointer<PhysSide[]> or
                ZonePointer<PhysPlane> or ZonePointer<PhysPlane[]> or ZonePointer<LeaderboardColumn[]>)))) return;
        int addonEnd = 0, textEnd = 0;
        long block = interval?.Block ?? start + stats.PoolBytes;
        var values = new Dictionary<int, Pointer>();
        var cells = new Dictionary<int, Pointer>();
        var siblings = new Dictionary<Pointer, (int First, int Limit)>();
        var cellHashes = new Dictionary<Pointer, int>();
        XAnimParts? animation = null;
        _buffers.BeginInterval();
        GfxWorldHeader? world = null;
        int aliasIndex = 0;
        // Nested arrays register fields out of order. Sort once after the file walk.
        if (!_aliasesOrdered)
        {
            _aliases.Sort((a, b) => a.Field.CompareTo(b.Field));
            _aliasesOrdered = true;
        }
        foreach (var p in _spans)
        {
            if (file == end) break;
            if (interval.HasValue && p.SourceOffset < interval.Value.File) continue;
            if (!p.HasSourceSpan || p.SourceOffset != file || p.SourceLength > end - file) return;
            if (p is ZonePointer<FxEffectDefRef> fxName && fxName.Result?.Name is { } name &&
                name.SourceOffset == file && name.SourceLength == p.SourceLength) continue;
            if (p is ZonePointer<BaseAsset> { Result: GfxWorld graphics }) world = graphics.Header;
            int size = p.SourceLength;
            // Asset roots use TEMP. Child allocations resume in LARGE. The
            // external XModel and FX readers include the name in the root span.
            if (p is ZonePointer<BaseAsset> { Result: MapEntities { Type: XAssetType.AddonMapEnts } addon })
            {
                // The immediate reader includes its inline name, entity bytes
                // and 4-aligned trigger tables in the root span.
                addonEnd = file + size;
                textEnd = addon.EntityTextOffset + addon.EntityTextLength + 1;
                if (textEnd > addonEnd) return;
                file += 36;
                continue;
            }
            if (interval.HasValue && p is ZonePointer<BaseAsset> { Result: XAnimParts clip })
            {
                if (clip.TrackDataOffset + clip.TrackDataLength != file + size ||
                    clip.RootTranslation != null || clip.RootRotation2 != null || clip.RootRotation4 != null) return;
                if (clip.NamePtr.Kind != PointerKind.Inline)
                {
                    block = XAnimReader.LargeEnd(clip, block);
                    file += size;
                    continue;
                }
                if (clip.NamePtr.Raw != -1 || clip.NamePtr.SourceOffset != file + 88) return;
                animation = clip;
                file += 88;
                continue;
            }
            if (interval.HasValue && p is ZonePointer<XSurface[]> { Result: { } surfaces })
            {
                block = XSurfaceReader.LargeEnd(zone, surfaces, (block + 3) & ~3L, _buffers);
                if (block > capacity) return;
                file += size;
                continue;
            }
            int root = _temporary.Contains(p) ? size : p switch
            {
                ZonePointer<BaseAsset> { Result: XModel } => 0x120,
                ZonePointer<BaseAsset> { Result: FxEffectDef } => 32,
                ZonePointer<BaseAsset> { Result: FxWorld } => 0x74,
                ZonePointer<BaseAsset> { Result: GfxWorld } => GfxWorldHeader.RootSize,
                ZonePointer<BaseAsset> { Result: GameWorldMp } => 8,
                ZonePointer<BaseAsset> { Result: CollisionMap } => 0x100,
                ZonePointer<MapEntities> => 44,
                ArraySpan { Alignment: 0 } => size,
                ZonePointer<BaseAsset> { Result: LightDefinition } => 16,
                ZonePointer<BaseAsset> { Result: ImpactTable } => 8,
                ZonePointer<BaseAsset> { Result: Leaderboard } => 24,
                ZonePointer<BaseAsset> { Result: PhysPreset } => 44,
                ZonePointer<XModelSurfs> => 36,
                ZonePointer<PhysPreset> => 44,
                ZonePointer<PhysCollmap> => 72,
                ZonePointer<BaseAsset> or ZonePointer<MenuDef> or ZonePointer<Material> or
                    ZonePointer<TracerDef> or ZonePointer<GfxImage> or ZonePointer<GfxImageLoadDef> => size,
                ZonePointer<XModel> => 0x120,
                ZonePointer<FxEffectDef> => 32,
                _ => 0
            };
            if (p.IsInsert)
            {
                if (root == 0 || p is ZonePointer<BaseAsset>) return;
                block = (block + 3) & ~3L;
                if (block + 4 > capacity) return;
                cells.Add((int)block, p);
                block += 4;
            }
            if (root != 0)
            {
                if (root > size) return;
                file += root;
                continue;
            }

            if (p is ZonePointer<PhysBrush>) size = 68;
            if (p is ZonePointer<PhysSide[]> { Result: { } sides }) size = 8 * sides.Length;
            if (p is ZonePointer<FxElemDef[]> { Result: { } elements })
            {
                if (elements.Length > size / FxReader.FxElemDefSize) return;
                size = elements.Length * FxReader.FxElemDefSize;
            }
            // Immediate string-array children have their own spans.
            if (p is ZonePointer<ZonePointer<string>[]> { Result: { } strings })
            {
                if (strings.Length > size / 4) return;
                size = strings.Length * 4;
            }
            // A cell array is read before its children. A later cell can refer to
            // an earlier inline sibling even though the string follows both fields.
            if (p is ZonePointer<StringTableCell[]> { Result: { } table })
            {
                if (table.Length != size / 8) return;
                for (int i = 0; i < table.Length; i++)
                {
                    if (table[i].StringPtr is not { } text) return;
                    if (interval.HasValue) cellHashes.Add(text, table[i].Hash);
                    if (text.Kind == PointerKind.Inline)
                        siblings.Add(text, (file + 8 * (i + 1), file + size));
                }
            }
            if (p is ZonePointer<ZonePointer<string>[]> { Result: { } names })
                for (int i = 0; i < names.Length; i++)
                    if (names[i].Kind == PointerKind.Inline)
                        siblings.Add(names[i], (file + 4 * (i + 1), file + size));

            if (_sounds.Contains(p) && (size < 5 ||
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(file)) != -1)) return;
            int alignment = p switch
            {
                ArraySpan array => array.Alignment,
                // Both shader literals and material constant arrays contain aligned float4 data.
                ZonePointer<float[]> when _literals.Contains(p) => 16,
                ZonePointer<MaterialConstantDef[]> => 16,
                ZonePointer<string> when _sounds.Contains(p) => 4,
                ZonePointer<string> or ZonePointer<ExpressionString> or ZonePointer<byte[]> => 1,
                ZonePointer<ushort[]> or ZonePointer<XModelQuat[]> => 2,
                ZonePointer<XModelParent[]> or ZonePointer<XModelPartClassification[]> => 1,
                _ => 4
            };
            block = (block + alignment - 1) & -alignment;
            if (block + size > capacity) return;
            // The material and placement tables have independent witnesses in
            // the serialized surface/placement fields. Require agreement before
            // publishing any bindings from this interval.
            if (world != null && p is ArraySpan &&
                ((file == world.MaterialOffset && world.InferredMaterialBlockOffset is int materials && block != materials) ||
                 (file == world.StaticModelOffset && world.InferredPlacementBlockOffset is int placements && block != placements)))
                return;
            if (size > 0)
            {
                values.Add((int)block, p);
                // Only recorded asset fields inside this allocation are alias
                // providers. TEMP fields and direct data addresses never qualify.
                while (aliasIndex < _aliases.Count && _aliases[aliasIndex].Field < file + size)
                {
                    var (field, provider) = _aliases[aliasIndex++];
                    if (field < file || provider.Kind != PointerKind.Inline) continue;
                    int address = (int)block + (field - file);
                    if (field > file + size - 4 || address % 4 != 0 || !cells.TryAdd(address, provider)) return;
                }
            }
            file += size;
            block += size;
            if (animation != null)
            {
                if (p != animation.NamePtr) return;
                block = XAnimReader.LargeEnd(animation, block);
                file = animation.TrackDataOffset + animation.TrackDataLength;
                animation = null;
            }
            if (addonEnd != 0)
            {
                if (p is not ZonePointer<string> || file > textEnd) return;
                block += textEnd - file;
                if (addonEnd > textEnd) block = ((block + 3) & ~3L) + addonEnd - textEnd;
                if (block > capacity) return;
                file = addonEnd;
                addonEnd = 0;
            }
        }
        if (file != end || addonEnd != 0 || animation != null) return;
        // A measured interval can contain the same tables as a suffix
        // replay. Preserve the cell-to-cell hash check on this path too.
        foreach (var (text, hash) in cellHashes)
            if (text.StreamBlockIndex == (int)ZoneStreamBlock.Large &&
                values.TryGetValue(text.Offset, out var provider) &&
                cellHashes.TryGetValue(provider, out int sourceHash) && hash != sourceHash) return;

        if (prefixOnly)
        {
            // Require every reference in the run to match a real earlier string start.
            var strings = _direct.Where(r => r.Field < end && r.Pointer is ZonePointer<string>).ToArray();
            if (strings.Length == 0 || _fields.Any(x => x.Field < end && x.Pointer is ZonePointer<string>
                { Kind: PointerKind.Offset } text && text.StreamBlockIndex != (int)ZoneStreamBlock.Large) || strings.Any(r =>
                !values.TryGetValue(r.Pointer.Offset, out var target) || target is not ZonePointer<string> ||
                !Earlier(target, r.Field))) return;
            stats.LargePrefixEnd = (int)block;
            stats.LargePrefixFileEnd = end;
        }
        else
        {
            if (block != capacity) return;
            if (interval == null) stats.ReplayedLargeBytes = capacity;
            else stats.CheckedIntermediateBytes += capacity - interval.Value.Block;
        }

        _buffers.Commit(stats);
        var cellOffsets = values.Where(pair => pair.Value is ZonePointer<StringTableCell[]>)
            .ToDictionary(pair => pair.Value, pair => pair.Key);
        foreach (var asset in list.Assets)
        {
            if (asset.XAssetPtr?.Result is StringTable { StringsPtr: { } cellsPtr } tableAsset &&
                cellOffsets.TryGetValue(cellsPtr, out int addressOfCells))
                tableAsset.CellBlockOffset = addressOfCells;
            if (asset.XAssetPtr?.Result is not CollisionMap map || map.SideCount == 0) continue;
            foreach (var (address, span) in values)
                if (span is ArraySpan && span.SourceOffset == map.SideOffset && span.SourceLength == map.SideCount * 8)
                    map.SideAddress = address;
            var planes = new Pointer(System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(map.Offset + 12)));
            if (planes.Kind == PointerKind.Offset && planes.StreamBlockIndex == (int)ZoneStreamBlock.Large &&
                values.TryGetValue(planes.Offset, out var table) && table is ArraySpan &&
                world != null && table.SourceOffset == world.PlaneOffset &&
                table.SourceLength == map.PlaneCount * 20L && world.Planes.Length == map.PlaneCount)
                map.SharedPlanes = world.Planes;
        }
        bool Earlier(Pointer source, int field) => source.SourceOffset < field ||
            siblings.TryGetValue(source, out var range) && field >= range.First && field < range.Limit;

        foreach (var (field, pointer) in _direct)
            if (values.TryGetValue(pointer.Offset, out var source) &&
                (Earlier(source, field) || _uses.TryGetValue(pointer, out int use) &&
                    source.SourceOffset + source.SourceLength <= use) &&
                _literals.Contains(pointer) == _literals.Contains(source) &&
                _sounds.Contains(pointer) == _sounds.Contains(source) && BindDirect(pointer, source, zone))
                stats.ResolvedLargeDirect++;
        // Brush planes may reuse the contiguous individual side planes.
        // Require the complete ordered sequence from the same brush.
        foreach (var entry in values.Values)
        {
            if (entry is not ZonePointer<PhysBrush> { Result: { Sides.Result: { } sides,
                Planes: { StreamBlockIndex: (int)ZoneStreamBlock.Large, Result: null } planes } } ||
                sides.Length == 0 || planes.Offset > capacity - 20L * sides.Length) continue;
            if (!sides.Select((side, i) => side.Plane.Result != null &&
                values.GetValueOrDefault(planes.Offset + 20 * i) == side.Plane).All(match => match)) continue;
            planes.SetResult(sides.Select(s => s.Plane.Result!).ToArray());
            stats.ResolvedLargeDirect++;
        }
        foreach (var (field, pointer) in _aliases)
            if (pointer.Kind == PointerKind.Offset && cells.TryGetValue(pointer.Offset, out var source) &&
                source.SourceOffset + source.SourceLength <= _uses.GetValueOrDefault(pointer, field) &&
                BindAlias(pointer, source))
                stats.ResolvedLargeAliases++;

        if (world != null)
        {
            foreach (var surface in world.Surfaces)
                if (surface.Material.Result != null) surface.InferredMaterialIndex = null;
            foreach (var row in world.Placements)
                if (row.Model.Result != null) row.InferredModelIndex = null;
        }
    }

    internal void ResolveTextRange(Dictionary<int, ZonePointer<string>> starts, int origin, Iw4Allocations stats)
    {
        foreach (var (field, pointer) in _direct)
            if (pointer is ZonePointer<string> { Result: null } text && !_sounds.Contains(text) &&
                starts.TryGetValue(text.Offset - origin, out var target) && target.Result != null &&
                target.SourceOffset + target.SourceLength <= _uses.GetValueOrDefault(pointer, field))
            {
                text.SetResult(target.Result);
                stats.ResolvedLargeDirect++;
            }
    }

    // Measure from the first aligned array, excluding any padding before it.
    // Only accept a contiguous typed suffix ending exactly at both declared boundaries.
    internal void ResolveTableSuffix(XAssetList list, int end, int capacity, Iw4Allocations stats)
    {
        if (stats.ReplayedLargeBytes != null || stats.PoolBlockOffset is not int pool) return;
        int first = list.Assets.Length;
        while (first > 0 && list.Assets[first - 1].Type is XAssetType.RawFile or
            XAssetType.StringTable or XAssetType.StructuredDataDef) first--;
        var tables = list.Assets.Skip(first).Select(s => s.XAssetPtr?.Result).OfType<StringTable>().ToArray();
        if (first == 0 || tables.Length == 0) return;
        Pointer? initial = list.Assets[first].XAssetPtr?.Result is StructuredDataDefSet set
            ? set.DefsPtr : tables[0].StringsPtr;
        if (initial is not { Raw: -1, HasSourceSpan: true }) return;
        int index = _spans.IndexOf(initial);
        if (index < 0) return;
        long bytes = 0;
        int file = initial.SourceOffset;
        var starts = new Dictionary<int, ZonePointer<string>>();
        for (int i = index; i < _spans.Count; i++)
        {
            var p = _spans[i];
            if (!p.HasSourceSpan || p.SourceOffset != file || p.Raw != -1 || p.SourceLength > end - file) return;
            file += p.SourceLength;
            if (p is ZonePointer<BaseAsset>) continue;
            if (p is not (ZonePointer<string> or ZonePointer<byte[]>)) bytes = (bytes + 3) & ~3L;
            if (p is ZonePointer<string> text && !starts.TryAdd((int)bytes, text)) return;
            bytes += p.SourceLength;
        }
        long origin = capacity - bytes;
        if (file != end || origin < (stats.LargePrefixEnd ?? pool + stats.PoolBytes) || origin % 4 != 0) return;

        var providers = new Dictionary<ZonePointer<string>, int>();
        var pending = new List<(ZonePointer<string> Pointer, string Value)>();
        var matched = new HashSet<int>();
        foreach (var table in tables)
        {
            if (table.StringsPtr is not { Raw: -1, Result: { } cells } array || array.SourceLength != cells.Length * 8L) return;
            foreach (var cell in cells)
            {
                if (cell.StringPtr is not { IsInsert: false } text) return;
                if (text.Raw == -1) providers.Add(text, cell.Hash);
                if (text.Kind != PointerKind.Offset || text.StreamBlockIndex != (int)ZoneStreamBlock.Large ||
                    text.Offset < origin) continue;
                if (!starts.TryGetValue(text.Offset - (int)origin, out var target) || target.Result == null ||
                    !(providers.TryGetValue(target, out int hash) ? cell.Hash == hash : target.SourceOffset < array.SourceOffset))
                    return;
                if (providers.ContainsKey(target)) matched.Add(text.Offset);
                pending.Add((text, target.Result));
            }
        }
        if (matched.Count < 2) return;
        foreach (var (pointer, value) in pending) pointer.SetResult(value);
        ResolveTextRange(starts, (int)origin, stats);
        stats.CheckedTableCells = pending.Count;
        stats.ResolvedLargeDirect += pending.Count;
    }

    internal void RecordMissingFields(XAssetList list, int end)
    {
        // Immediate readers may revisit a field in an earlier array row.
        // Sort only unresolved targets and keep the original encoded address.
        var missing = _fields.Where(x => !x.Pointer.HasTarget).OrderBy(x => x.Field).ToArray();
        int next = missing.Length;
        for (int i = list.Assets.Length - 1; i >= 0; i--)
        {
            var asset = list.Assets[i];
            if (asset.XAssetPtr is not { SourceOffset: >= 0 } body) continue;
            List<UnresolvedField>? fields = null;
            while (next > 0 && missing[next - 1].Field >= body.SourceOffset)
            {
                var (field, pointer, label) = missing[--next];
                if (field >= end) continue;
                label ??= SlotLabel(asset.XAssetPtr.Result, field) ??
                    pointer.GetType().GenericTypeArguments.FirstOrDefault()?.Name ?? "Pointer";
                (fields ??= []).Add(new(field, pointer.Raw, label));
            }
            if (fields != null)
            {
                fields.Reverse();
                asset.MissingFields = fields;
            }
            end = body.SourceOffset;
        }
    }

    private static string? SlotLabel(BaseAsset? asset, int field)
    {
        if (asset is LocalizeEntry localized)
            return field == localized.Offset ? "Localized value" : "Localization key";
        if (asset is StringTable { ColumnCount: > 0, StringsPtr: { HasSourceSpan: true } cells } table &&
            field >= cells.SourceOffset && field < cells.SourceOffset + cells.SourceLength)
        {
            int index = (field - cells.SourceOffset) / 8;
            return $"Cell [{index / table.ColumnCount}, {index % table.ColumnCount}]";
        }
        if (asset is MaterialTechniqueSet set && field >= set.Offset + 8 && field < set.Offset + 156)
            return $"Technique slot {(field - set.Offset - 8) / 4}";
        if (asset is ImpactTable { TableOffset: >= 0 } impacts &&
            field >= impacts.TableOffset && field < impacts.TableOffset + impacts.Slots.Count * 4)
        {
            int index = (field - impacts.TableOffset) / 4;
            return $"Impact [{index / ImpactTable.SlotsPerRow}, {index % ImpactTable.SlotsPerRow}]";
        }
        return null;
    }

    private bool BindDirect(Pointer pointer, Pointer source, byte[] zone)
    {
        switch (pointer)
        {
            // Menu expression strings are direct C strings in LARGE too.
            case ZonePointer<string> text when source is ZonePointer<ExpressionString> { Result.StringPtr.Result: { } literal }:
                text.SetResult(literal);
                return true;
            case ZonePointer<ExpressionString> expression when source is ZonePointer<ExpressionString> { Result.StringPtr.Result: not null } other:
                expression.SetResult(other.Result);
                return true;
            case ZonePointer<string> text when source is ZonePointer<string> { Result: { } value }:
                text.SetResult(value);
                return true;
            case ZonePointer<ExpressionString> operand when source is ZonePointer<string> { Result: not null } str:
                operand.SetResult(new ExpressionString { StringPtr = str });
                return true;
            case ZonePointer<ZonePointer<string>[]> names when source is ZonePointer<ZonePointer<string>[]> { Result: { } n } &&
                n.Length == _counts[pointer]: return Bind(names, source);
            case ZonePointer<ZonePointer<XModel>[]> models when source is ZonePointer<ZonePointer<XModel>[]> { Result: { } m } &&
                m.Length == _counts[pointer]: return Bind(models, source);
            // Some weapon arrays share a zero-filled allocation with hide tags.
            // Reinterpret only an entire, equally sized, all-zero span. No nonzero
            // tag data is ever treated as a model handle.
            case ZonePointer<ZonePointer<XModel>[]> models when source is ZonePointer<ushort[]> { Result: { } tags } &&
                source.SourceLength == 4 * _counts[pointer] && tags.Length == 2 * _counts[pointer] &&
                tags.All(tag => tag == 0):
                var empty = new ZonePointer<XModel>[_counts[pointer]];
                for (int i = 0; i < empty.Length; i++)
                    empty[i] = new(System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(
                        zone.AsSpan(source.SourceOffset + i * 4)));
                models.SetResult(empty);
                return true;
            case ZonePointer<float[]> floats when source is ZonePointer<float[]> { Result: { } f } &&
                f.Length == _counts[pointer]: return Bind(floats, source);
            case ZonePointer<ushort[]> tags when source is ZonePointer<ushort[]> { Result: { } u } &&
                u.Length == _counts[pointer]: return Bind(tags, source);
            case ZonePointer<MaterialTextureDef[]> texturetable when source is ZonePointer<MaterialTextureDef[]> { Result: { } texturetableData } &&
                texturetableData.Length == _counts[pointer]: return Bind(texturetable, source);
            case ZonePointer<MaterialConstantDef[]> constanttable when source is ZonePointer<MaterialConstantDef[]> { Result: { } constanttableData } &&
                constanttableData.Length == _counts[pointer]: return Bind(constanttable, source);
            case ZonePointer<GfxStateBits[]> statebittable when source is ZonePointer<GfxStateBits[]> { Result: { } statebittableData } &&
                statebittableData.Length == _counts[pointer]: return Bind(statebittable, source);
            case ZonePointer<MaterialVertexDeclaration> decl: return Bind(decl, source);
            case ZonePointer<MaterialShaderArgument[]> args when source is ZonePointer<MaterialShaderArgument[]> { Result: { } a } &&
                a.Length == _counts[pointer]: return Bind(args, source);
            case ZonePointer<MaterialTechnique> technique: return Bind(technique, source);
            case ZonePointer<Statement> statement: return Bind(statement, source);
            case ZonePointer<WeaponDef> weapon: return Bind(weapon, source);
            case ZonePointer<ExpressionSupportingData> data: return Bind(data, source);
            default: return false;
        }
    }

    private bool BindAlias(Pointer pointer, Pointer source) => pointer switch
    {
        ZonePointer<MenuDef> menu => Bind(menu, source),
        ZonePointer<Material> material => Bind(material, source),
        ZonePointer<GfxImage> image => Bind(image, source),
        ZonePointer<int[]> bits when source is ZonePointer<int[]> { Result.Length: 2 } => Bind(bits, source),
        ZonePointer<MaterialVertexShader> vertex => Bind(vertex, source),
        ZonePointer<MaterialPixelShader> pixel => Bind(pixel, source),
        ZonePointer<XModel> model => Bind(model, source),
        ZonePointer<XModelSurfs> group when source is ZonePointer<XModelSurfs> { Result: { } data } &&
            _counts.TryGetValue(group, out int expected) &&
            (data.Count == expected || data is { Count: 0, Surfaces.Raw: 0 } && data.Name.StartsWith(',')) =>
            Bind(group, source),
        ZonePointer<FxEffectDef> effect => Bind(effect, source),
        ZonePointer<PhysPreset> preset => Bind(preset, source),
        ZonePointer<PhysCollmap> collmap => Bind(collmap, source),
        ZonePointer<TracerDef> tracer => Bind(tracer, source),
        _ => false
    };

    private static bool Bind<T>(ZonePointer<T> pointer, Pointer source) where T : class
    {
        if (pointer.Result != null || source is not ZonePointer<T> { Result: { } value }) return false;
        pointer.SetResult(value);
        return true;
    }
}
