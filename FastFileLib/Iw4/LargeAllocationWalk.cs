namespace FastFileLib.Iw4;

// Replay typed allocations after the pool. Queued readers report serialized spans,
// including some children read synchronously. Memory alignment consumes no file bytes.
// Full replay requires both declared ends. A leading string-table run can
// independently prove each address up to the next recorded asset boundary.
internal sealed class LargeAllocationWalk
{
    private readonly List<Pointer> _spans = [];
    private readonly List<(int Field, Pointer Pointer)> _fields = [];
    private readonly List<(int Field, Pointer Pointer)> _direct = [];
    private readonly List<(int Field, Pointer Pointer)> _aliases = [];
    private readonly Dictionary<Pointer, int> _uses = [];
    private readonly Dictionary<Pointer, int> _counts = [];
    private readonly HashSet<Pointer> _sounds = [];

    public void RecordUse(Pointer pointer, int position) => _uses.TryAdd(pointer, position);
    private bool _unsupported;

    public void Begin<T>(ZonePointer<T> pointer)
    {
        // Reject unmodelled child streams, even if the final size happens to match.
        if (pointer is not (ZonePointer<BaseAsset> or ZonePointer<MenuDef> or ZonePointer<Material>
            or ZonePointer<TracerDef> or ZonePointer<XModel> or ZonePointer<FxEffectDef>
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
            _unsupported = true;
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

    public void Direct(int field, Pointer pointer)
    {
        if (pointer.Kind != PointerKind.Null) _fields.Add((field, pointer));
        if (pointer is { Kind: PointerKind.Offset, StreamBlockIndex: (int)ZoneStreamBlock.Large } &&
            pointer is ZonePointer<string> or ZonePointer<WeaponDef> or ZonePointer<Statement> or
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
        if (_unsupported || list.AssetsPtr is not { HasSourceSpan: true } pool || stats.PoolBlockOffset is not int start)
            return;
        int file = pool.SourceOffset + pool.SourceLength;
        long block = start + stats.PoolBytes;
        var values = new Dictionary<int, Pointer>();
        var cells = new Dictionary<int, Pointer>();
        var siblings = new Dictionary<Pointer, (int First, int Limit)>();
        int aliasIndex = 0;
        foreach (var p in _spans)
        {
            if (!p.HasSourceSpan || p.SourceOffset != file || p.SourceLength > end - file) return;
            int size = p.SourceLength;
            // Asset roots use TEMP. Child allocations resume in LARGE. The
            // external XModel and FX readers include the name in the root span.
            int root = p switch
            {
                ZonePointer<BaseAsset> or ZonePointer<MenuDef> or ZonePointer<Material> or
                    ZonePointer<TracerDef> => size,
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
        }
        if (file != end) return;
        if (prefixOnly)
        {
            // Require every reference in the run to match a real earlier string start.
            if (_direct.Count == 0 || _direct.Any(r =>
                !values.TryGetValue(r.Pointer.Offset, out var target) || target is not ZonePointer<string> ||
                !Earlier(target, r.Field))) return;
            stats.LargeTablePrefixEnd = (int)block;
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
                _sounds.Contains(pointer) == _sounds.Contains(source) && BindDirect(pointer, source, zone))
                stats.ResolvedLargeDirect++;
        foreach (var (field, pointer) in _aliases)
            if (pointer.Kind == PointerKind.Offset && cells.TryGetValue(pointer.Offset, out var source) &&
                source.SourceOffset + source.SourceLength <= _uses.GetValueOrDefault(pointer, field) &&
                BindAlias(pointer, source))
                stats.ResolvedLargeAliases++;

        if (!prefixOnly) RecordMissingFields(list, end);
    }

    private void RecordMissingFields(XAssetList list, int end)
    {
        // Fields are read in file order. Associate each with its enclosing top-level
        // record only after the replay has proved both ends and bound the aliases.
        int next = _fields.Count;
        for (int i = list.Assets.Length - 1; i >= 0; i--)
        {
            var asset = list.Assets[i];
            if (asset.XAssetPtr is not { SourceOffset: >= 0 } body) continue;
            int count = 0;
            while (next > 0 && _fields[next - 1].Field >= body.SourceOffset)
            {
                var (field, pointer) = _fields[--next];
                if (field >= end || pointer.HasTarget) continue;
                asset.FirstMissingField = field;
                count++;
            }
            asset.UnresolvedFields = count;
            end = body.SourceOffset;
        }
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
