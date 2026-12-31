namespace FastFileLib.Iw4;

// Replay typed allocations after the pool. Queued readers report serialized spans,
// including some children read synchronously. Memory alignment consumes no file bytes.
// A complete replay must reach both declared ends. For mixed zones a
// prefix also needs agreement from every recorded shared string within it.
internal sealed class LargeAllocationWalk
{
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
    private readonly List<(int Field, Pointer Pointer)> _aliases = [];
    private readonly Dictionary<Pointer, int> _uses = [];
    private readonly Dictionary<Pointer, int> _counts = [];
    private readonly HashSet<Pointer> _sounds = [];

    public void RecordUse(Pointer pointer, int position) => _uses.TryAdd(pointer, position);
    private Pointer? _unsupported;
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
        if (_unsupported != null) return;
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
            _unsupported = pointer;
        _spans.Add(pointer);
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

    public void Finish(XAssetList list, byte[] zone, int end, int capacity, Iw4Allocations stats, bool prefixOnly = false)
    {
        if (list.AssetsPtr is not { HasSourceSpan: true } pool || stats.PoolBlockOffset is not int start)
            return;
        if (!prefixOnly)
        {
            // Stop at the first unmodelled root. Never use a later asset to
            // restart the block cursor or infer the size of a missing record.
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
        if (_unsupported != null && _unsupported.SourceOffset < end) return;
        int file = pool.SourceOffset + pool.SourceLength;
        int addonEnd = 0, textEnd = 0;
        long block = start + stats.PoolBytes;
        var values = new Dictionary<int, Pointer>();
        var cells = new Dictionary<int, Pointer>();
        var siblings = new Dictionary<Pointer, (int First, int Limit)>();
        int aliasIndex = 0;
        foreach (var p in _spans)
        {
            if (file == end) break;
            if (!p.HasSourceSpan || p.SourceOffset != file || p.SourceLength > end - file) return;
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
            int root = _temporary.Contains(p) ? size : p switch
            {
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
                    if (table[i].StringPtr is { Kind: PointerKind.Inline } text)
                        siblings.Add(text, (file + 8 * (i + 1), file + size));
            }
            if (p is ZonePointer<ZonePointer<string>[]> { Result: { } names })
                for (int i = 0; i < names.Length; i++)
                    if (names[i].Kind == PointerKind.Inline)
                        siblings.Add(names[i], (file + 4 * (i + 1), file + size));

            if (_sounds.Contains(p) && (size < 5 ||
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(file)) != -1)) return;
            int alignment = p switch
            {
                // Shader literal float4 arrays start on 16-byte LARGE boundaries.
                ZonePointer<float[]> when _literals.Contains(p) => 16,
                ZonePointer<string> when _sounds.Contains(p) => 4,
                ZonePointer<string> or ZonePointer<ExpressionString> or ZonePointer<byte[]> => 1,
                ZonePointer<ushort[]> => 2,
                _ => 4
            };
            block = (block + alignment - 1) & -alignment;
            if (block + size > capacity) return;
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
        if (file != end || addonEnd != 0) return;
        if (prefixOnly)
        {
            // Require every reference in the run to match a real earlier string start.
            var strings = _direct.Where(r => r.Field < end && r.Pointer is ZonePointer<string>).ToArray();
            if (strings.Length == 0 || _fields.Any(x => x.Field < end && x.Pointer is ZonePointer<string>
                { Kind: PointerKind.Offset } text && text.StreamBlockIndex != (int)ZoneStreamBlock.Large) || strings.Any(r =>
                !values.TryGetValue(r.Pointer.Offset, out var target) || target is not ZonePointer<string> ||
                !Earlier(target, r.Field))) return;
            stats.LargePrefixEnd = (int)block;
        }
        else
        {
            if (block != capacity) return;
            stats.ReplayedLargeBytes = capacity;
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
        foreach (var (field, pointer) in _aliases)
            if (pointer.Kind == PointerKind.Offset && cells.TryGetValue(pointer.Offset, out var source) &&
                source.SourceOffset + source.SourceLength <= _uses.GetValueOrDefault(pointer, field) &&
                BindAlias(pointer, source))
                stats.ResolvedLargeAliases++;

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

    private static bool BindAlias(Pointer pointer, Pointer source) => pointer switch
    {
        ZonePointer<MenuDef> menu => Bind(menu, source),
        ZonePointer<Material> material => Bind(material, source),
        ZonePointer<GfxImage> image => Bind(image, source),
        ZonePointer<int[]> bits when source is ZonePointer<int[]> { Result.Length: 2 } => Bind(bits, source),
        ZonePointer<MaterialVertexShader> vertex => Bind(vertex, source),
        ZonePointer<MaterialPixelShader> pixel => Bind(pixel, source),
        ZonePointer<XModel> model => Bind(model, source),
        ZonePointer<FxEffectDef> effect => Bind(effect, source),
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
