using System.Text;

namespace FastFileLib;

/// <summary>File coordinates of the resolved strings, excluding their NUL terminators.</summary>
public sealed record WaWLocalizedText(int TextOffset, int TextLength, int KeyOffset, uint? TextPointer, bool IsShared);

/// <summary>Tracks PC and Wii block 4 allocations and the separate Wii collision stream.</summary>
internal sealed class WaWNativeBlock(byte[] zone, bool pc, WaWBlock4Relocation? relocation)
{
    internal Dictionary<int, int>? SharedArrays { get; private set; }
    private int _assetIndex;
    private readonly Dictionary<uint, int> _materialOffsets = [];
    private readonly List<WaWMaterialLink> _materialLinks = [];
    internal IReadOnlyList<WaWMaterialLink> MaterialLinks => _materialLinks.AsReadOnly();

    private void RecordMaterial(int field, uint pointer, int header, int slot, int insertion = -1)
    {
        if (SharedArrays == null) return; // Only preview walks publish links.
        uint Address(int offset) => offset < 0 ? 0 : WaWModelReadContext.Block4Pointer(offset);
        int target = pointer >= uint.MaxValue - 1 ? header : _materialOffsets.GetValueOrDefault(pointer, -1);
        if (target < 0) return;
        if (slot >= 0) _materialOffsets[Address(slot)] = target;
        if (insertion >= 0) _materialOffsets[Address(insertion)] = target;
        _materialLinks.Add(new(_assetIndex, field, pointer, target, Address(insertion >= 0 ? insertion : slot)));
    }

    internal bool CollectNames { get; init; }
    internal WaWAssetDependencies? Dependencies { get; private set; }
    private List<WaWNamedAsset>? _names;

    internal void NamedAsset(GameDefinitions.CoD5AssetTypePS3 type, WaWMenuText name, bool lookup = false)
    {
        if (CollectNames && name.Pointer != 0)
            (_names ??= []).Add(new(type, name, lookup));
    }

    private int _cursor;
    internal int Cursor => _cursor;
    internal WaWBlock4Relocation? Relocation => relocation;
    private readonly Dictionary<int, (int Offset, int Length)> _strings = [];
    private readonly HashSet<int> _external = [];
    private readonly HashSet<int> _cellTargets = [];
    private readonly Dictionary<int, WaWLocalizedText> _localized = [];
    private readonly Dictionary<int, string> _targets = [];
    private readonly Dictionary<string, List<(int Start, int Length, int Stride, int File)>> _arrays = [];
    private readonly List<(int File, int End, int Block)> _segments = [];
    internal string? Failure { get; private set; }

    internal void Allocate(int file, int length, int alignment = 4, string? kind = null, int stride = 1)
    {
        relocation?.Align(_cursor, alignment);
        _cursor = checked((_cursor + alignment - 1) & -alignment);
        Record(file, _cursor, length, kind, stride);
        _cursor = checked(_cursor + length);
    }

    // Packed Wii addresses select block 7 for collision arrays. Keep the selector
    // when comparing targets, but never relocate these allocations with block 4.
    private const int CollisionBase = (7 - 4) << 29;
    private int _collision;

    internal void AllocateCollision(int file, int length, int alignment, string? kind, int stride)
    {
        _collision = checked((_collision + alignment - 1) & -alignment);
        if (length > 0x20000000 - _collision)
        {
            Failure ??= "Collision stream exceeds the Wii block address space.";
            return;
        }
        Record(file, CollisionBase + _collision, length, kind, stride);
        _collision += length;
    }

    private void Record(int file, int address, int length, string? kind, int stride)
    {
        if (kind != null)
        {
            _targets[address] = kind;
            if (!_arrays.TryGetValue(kind, out var arrays)) _arrays[kind] = arrays = [];
            arrays.Add((address, length, stride, file));
        }
        if (length > 0 && file >= 0) _segments.Add((file, file + length, address));
    }

    internal void String(int file, int length)
    {
        _strings[_cursor] = (file, length - 1);
        _cursor = checked(_cursor + length);
    }

    // A nested asset can be shared through its pointer slot inside a persistent
    // array. Temporary headers occupy file bytes but supply no such slot.
    private int RememberSlot(int field, string kind)
    {
        for (int i = _segments.Count - 1; i >= 0; i--)
        {
            var segment = _segments[i];
            if (field < segment.File) continue;
            if (field > segment.End - 4) break;
            int slot = segment.Block + field - segment.File;
            _targets[slot] = kind;
            return slot;
        }
        return -1;
    }

    internal bool IsArrayStart(int field, string kind)
    {
        uint pointer = FastFileConstants.ReadUInt32(zone, field, pc);
        return _targets.GetValueOrDefault(unchecked((int)(pointer - 0x80000001))) == kind;
    }

    // Collision and model children can point into the middle of a known array.
    // A reference must start on an element and fit wholly inside that allocation.
    internal int ArrayPointer(int field, string kind, long count, int stride)
    {
        uint pointer = FastFileConstants.ReadUInt32(zone, field, pc);
        if (pointer is 0 or uint.MaxValue) return -1;
        long address = (long)pointer - 0x80000001;
        if (_arrays.TryGetValue(kind, out var arrays))
        {
            foreach (var array in arrays)
            {
                long offset = address - array.Start;
                if (stride != array.Stride || offset < 0 || offset % stride != 0 ||
                    count * stride > array.Length - offset) continue;
                relocation?.Reference(field, pointer);
                int file = array.File + (int)offset;
                SharedArrays?.TryAdd(field, file);
                return file;
            }
        }
        Failure ??= $"Unverified {kind} array pointer 0x{pointer:X8} at 0x{field:X}.";
        return -1;
    }

    internal uint Pointer(int field, string kind, bool asset = false, int child = -1)
    {
        uint pointer = FastFileConstants.ReadUInt32(zone, field, pc);
        if (pointer == 0) return 0;
        if (pointer == uint.MaxValue - 1 && asset)
            Allocate(-1, 4, kind: kind);
        else if (pointer != uint.MaxValue)
        {
            int address = unchecked((int)(pointer - 0x80000001));
            if (kind == "alias" && SharedArrays != null) _sharedAliases.Add(pointer);
            bool text = kind is "string" or "cell";
            if (text && _strings.TryGetValue(address, out var value))
            {
                if (kind == "cell") _cellTargets.Add(value.Offset);
                else _external.Add(value.Offset);
            }
            else if (text || _targets.GetValueOrDefault(address) != kind)
                Failure ??= $"Unverified {kind} pointer 0x{pointer:X8} at 0x{field:X}.";
            relocation?.Reference(field, pointer);
        }
        if (asset)
        {
            int slot = RememberSlot(field, kind);
            if (kind == "material")
                RecordMaterial(field, pointer, child, slot, pointer == uint.MaxValue - 1 ? _cursor - 4 : -1);
        }
        return pointer;
    }

    internal void InlineOnly(int field)
    {
        if (FastFileConstants.ReadUInt32(zone, field, pc) is not (0 or uint.MaxValue))
            Failure ??= $"Unsupported shared data at 0x{field:X}.";
    }

    internal static bool Supported(string type, bool pc) => type is
        "rawfile" or "localize" or "stringtable" or "techset" or "material" or "menufile" or "image" or
        "sound" or "fx" or "xmodel" or "xanim" or "weapon" or "physpreset" ||
        type is "com_map" or "gfx_map" or "game_map_sp" or "col_map_sp" ||
        !pc && type is ("game_map_mp" or "col_map_mp" or "destructibledef" or
            "physconstraints" or "font" or "impactfx" or "lightdef" or "packindex" or "snddriverglobals");

    // Only promote entries after the complete native walk agrees with the file catalog.
    private readonly Dictionary<int, (int First, bool Editable)> _menuBlocks = [];
    internal WaWStringReferences? MenuReferences { get; private set; }

    internal bool IsLocalMenuName(WaWMenuText name)
    {
        if (name.Pointer == uint.MaxValue)
            return name.InlineLength > 0 && zone[name.InlineOffset] != ',';
        // Sharing a name does not make the enclosing definition external.
        int address = unchecked((int)(name.Pointer - 0x80000001));
        return _strings.TryGetValue(address, out var shared) && shared.Length > 0 && zone[shared.Offset] != ',';
    }

    private WaWStringReferences? _previewWalk;

    // Field addresses in a WeaponDef or a child table. A sound points to an
    // alias wrapper, whereas a direct animation or weapon link points to text.
    private readonly HashSet<uint> _sharedAliases = [];
    private readonly Dictionary<int, (uint Address, WaWMenuText Text)> _weaponText = [];

    internal void RememberWeaponText(int field, uint address, WaWMenuText text)
    {
        if (SharedArrays != null && address != 0) _weaponText[field] = (address, text);
    }

    private WaWScriptString[] _scripts = [];

    internal string? WeaponScript(int id) =>
        id > 0 && id < _scripts.Length && _scripts[id] is { Offset: int start, Length: > 0 } slot
            ? System.Text.Encoding.Latin1.GetString(zone, start, slot.Length) : null;

    internal WaWWeaponAddress WeaponSound(int field)
    {
        var (address, text) = _weaponText[field];
        // An inline alias has two independently referenceable allocations.
        int offset = text.InlineOffset;
        if (_sharedAliases.Contains(address) || _external.Contains(offset) || _cellTargets.Contains(offset))
            offset = -1;
        return new(address, offset);
    }

    internal string? WeaponText(int field, out uint address)
    {
        if (_weaponText.TryGetValue(field, out var link))
        {
            address = link.Address;
            return _previewWalk?.ReadMenuText(link.Text);
        }
        address = 0;
        return null;
    }

    // Run the same allocation pass before constructing previews. A packed reference
    // can name an earlier embedded material through an insertion or array slot.
    internal void PreparePreviews(InlineAssetReader reader, int pool, int count)
    {
        SharedArrays = [];
        _previewWalk = Read();
        if (_previewWalk?.AssetRanges.Count == count && _previewWalk.AssetRanges[0].PoolOffset == pool)
            reader.MaterialAliases = _materialOffsets.ToLookup(kv => kv.Value, kv => kv.Key);
    }

    internal Dictionary<int, WaWStringTable>? ResolveCatalog(ZoneAssetEntry[] entries, List<WaWAssetRange>? previews)
    {
        var walk = SharedArrays != null ? _previewWalk : Read();
        if (walk == null || walk.AssetRanges.Count != entries.Length) return null;
        foreach (var entry in entries)
        {
            var range = walk.AssetRanges[entry.Index];
            if (range.PoolOffset != entry.PoolOffset || range.TypeId != entry.TypeId ||
                range.StartOffset != entry.Body!.StartOffset || range.EndOffset != entry.Body.EndOffset)
                return null;
        }
        foreach (var entry in entries)
        {
            var body = entry.Body!;
            if (_menuBlocks.TryGetValue(entry.PoolOffset, out var menus))
            {
                entries[entry.Index] = entry with { Body = body with { Editable = menus.Editable } };
                continue;
            }
            if (entry.TypeName == "weapon" && string.IsNullOrEmpty(body.Name) &&
                walk.AssetRanges[entry.Index].Name is { Length: > 0 } weaponName)
            {
                entries[entry.Index] = entry with { Body = body with { Name = weaponName } };
                continue;
            }
            if (entry.TypeName == "rawfile" && !body.Full)
            {
                // The name belongs to a previous allocation. The payload is inline and
                // independently editable once both walks agree on its bounds and name.
                string? name = walk.AssetRanges[entry.Index].Name;
                if (name == null || !RawFileScanner.IsSerializedName(name) ||
                    !RawFileScanner.TryReadWaWRawFile(zone, body.StartOffset, out _, out int data, out int length, out _, pc) ||
                    data != body.StartOffset + 12 || data + length + 1 != body.EndOffset) continue;
                bool footer = entry.Index == entries.Length - 1 && !name.StartsWith(',') &&
                    !Path.HasExtension(name) && length == 0;
                string description = footer ? "Zone footer (shared name)" : "Inline payload with resolved shared name";
                entries[entry.Index] = entry with
                {
                    IsZoneFooter = footer, Detail = description,
                    Body = body with { Name = name, Full = true, Editable = !footer && !name.StartsWith(','), Detail = description }
                };
                continue;
            }
            string detail;
            if (_localized.TryGetValue(body.StartOffset, out var value))
            {
                if (_external.Contains(value.TextOffset) || _cellTargets.Contains(value.TextOffset))
                    value = value with { IsShared = true };
                detail = value.IsShared ? "Shared localized text (read-only)" : "Localized text decoded";
                body = body with { Name = walk.AssetRanges[entry.Index].Name, LocalizedText = value };
            }
            else if (entry.TypeName == "stringtable")
                detail = "String table decoded";
            else continue;
            entries[entry.Index] = entry with { Body = body with { Full = true, Detail = detail }, Detail = detail };
        }
        if (previews != null && _menuBlocks.Count > 0)
        {
            // The preview pass owns the item data. Only a complete allocation walk
            // can supply addresses for shared menus and strings.
            for (int i = 0; i < previews.Count; i++)
            {
                var asset = previews[i];
                if (asset.MenuList is not { } list) continue;
                int first = _menuBlocks[asset.PoolOffset].First;
                var slots = list.Slots.Select((s, index) => s with { BlockOffset = first + index * 4 }).ToArray();
                previews[i] = asset with { MenuList = list with { Slots = Array.AsReadOnly(slots) } };
            }
            WaWStringReferences.ResolveMenuSlots(previews);
            MenuReferences = walk;
        }
        if (CollectNames) Dependencies = WaWAssetDependencies.Read(walk);
        return WaWStringTableEditor.Tables(walk);
    }

    private (int Offset, int Length) ReadString(int field, ref int file, int end)
    {
        uint pointer = Pointer(field, "string");
        if (pointer != uint.MaxValue)
            return _strings.GetValueOrDefault(unchecked((int)(pointer - 0x80000001)));
        int start = file;
        int length = Array.IndexOf(zone, (byte)0, start, end - start) - start;
        if (length < 0)
        {
            Failure = $"Unterminated string at 0x{start:X}.";
            return default;
        }
        String(start, length + 1);
        file += length + 1;
        return (start, length);
    }

    internal WaWStringReferences? Read(bool collectMenus = false)
    {
        if (!ZoneAssetPool.TryReadScriptStrings(zone, GameVersion.WaW, false, pc, !pc, out _, out int pool, out var scripts))
            return null;
        int header = FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, pc, !pc);
        int count = (int)FastFileConstants.ReadUInt32(zone, header - 8, pc);
        if (count == 0) return null;
        int blockSize = (int)FastFileConstants.ReadUInt32(zone, FastFileConstants.BlockSizeLargeOffset, pc);
        if (blockSize is <= 0 or > 0x20000000) return null;
        if (SharedArrays != null) _scripts = scripts;
        _cursor = scripts.Length * 4;
        foreach (var script in scripts)
            if (script.Offset is int file) String(file, script.Length + 1);
        // The script table is fixed. Only replay alignment inside asset bodies during relocation.
        _cursor = checked((_cursor + 3) & ~3);
        Allocate(pool, count * ZoneAssetPool.RecordSize, 1);
        int poolBlock = _cursor - count * ZoneAssetPool.RecordSize;
        var reader = new InlineAssetReader(zone, GameVersion.WaW, pc, !pc) { Block = this, CollectMenus = collectMenus };
        using var bodies = ZoneAssetCatalog.ReadInlinePrefix(zone, pool, count, GameVersion.WaW, false, pc, !pc,
            reader: reader).GetEnumerator();
        var ranges = new List<WaWAssetRange>();
        for (int i = 0; i < count; i++)
        {
            int slot = pool + i * ZoneAssetPool.RecordSize;
            if (!ZoneAssetPool.TryReadRecord(zone, slot, pc, out uint id, out var order)) return null;
            string type = ZoneAssetCatalog.TypeName(id, GameVersion.WaW, false, pc, !pc);
            if (!Supported(type, pc))
            {
                Failure = $"Block 4 allocation is unknown for {type} at pool index {i}.";
                return null;
            }
            _assetIndex = i;
            relocation?.BeginAsset(i);
            int begin = _cursor;
            if (!bodies.MoveNext())
            {
                Failure ??= $"Cannot trace {type} at pool index {i}.";
                return null;
            }
            var body = bodies.Current;
            int start = body.StartOffset, end = body.EndOffset;
            string? name = body.Name;
            int? inlineName = null;
            WaWStringTable? table = null;
            if ((CollectNames || type == "weapon") && string.IsNullOrEmpty(name) && type is "xmodel" or "weapon" or "sound" or "material"
                or "techset" or "fx" or "lightdef" or "physpreset" or "physconstraints" or "impactfx"
                or "game_map_sp" or "game_map_mp" or "col_map_sp" or "col_map_mp" or "map_ents")
            {
                int address = unchecked((int)(FastFileConstants.ReadUInt32(zone, start, pc) - 0x80000001));
                if (_strings.TryGetValue(address, out var shared))
                    name = Encoding.Latin1.GetString(zone, shared.Offset, shared.Length);
            }
            if (type == "menufile") _menuBlocks[slot] = (reader.MenuArrayBlock, reader.HasLocalMenu);
            if (type == "rawfile")
            {
                int size = (int)FastFileConstants.ReadUInt32(zone, start + 4, pc);
                if (body.Full)
                {
                    inlineName = start + 12;
                    String(start + 12, end - start - size - 13);
                }
                else
                {
                    int file = start + 12;
                    var shared = ReadString(start, ref file, end);
                    if (shared.Length == 0 || file != end - size - 1) return null;
                    name = Encoding.Latin1.GetString(zone, shared.Offset, shared.Length);
                }
                Allocate(end - size - 1, size + 1, 1);
                relocation?.RawFile(start, _cursor, size);
            }
            else if (type == "localize")
            {
                int file = start + 8;
                var value = ReadString(start, ref file, end);
                var key = ReadString(start + 4, ref file, end);
                if (Failure != null || file != end || key.Length == 0) return null;
                name = Encoding.Latin1.GetString(zone, key.Offset, key.Length);
                if (FastFileConstants.ReadUInt32(zone, start + 4, pc) == uint.MaxValue) inlineName = key.Offset;
                uint pointer = FastFileConstants.ReadUInt32(zone, start, pc);
                _localized[start] = new(value.Offset, value.Length, key.Offset,
                    pointer == uint.MaxValue ? null : pointer, !body.Full);
            }
            else if (type == "stringtable")
            {
                if (!WaWStringTableReader.TryRead(zone, start, pc, out table)) return null;
                inlineName = start + 16;
                Allocate(start, 16);
                String(start + 16, table.CellArrayOffset - start - 16);
                Allocate(table.CellArrayOffset, table.Cells.Count * 4);
                for (int j = 0; j < table.Cells.Count; j++)
                    if (Pointer(table.CellArrayOffset + j * 4, "cell") == uint.MaxValue)
                        String(table.Cells[j].StringOffset!.Value, table.Cells[j].Value!.Length + 1);
            }
            if (Failure != null || _cursor > blockSize)
            {
                Failure ??= $"Block 4 requires 0x{_cursor:X} bytes, exceeding the declared 0x{blockSize:X}.";
                Failure = $"Asset {i} ({type}) at 0x{start:X}. {Failure}";
                return null;
            }
            int addressOfSlot = poolBlock + slot - pool + (order == AssetRecordOrder.TypeFirst ? 4 : 0);
            _targets[addressOfSlot] = type;
            if (type == "material") RecordMaterial(-1, uint.MaxValue, start, addressOfSlot);
            ranges.Add(new(slot, id, start, end)
            {
                Name = name, InlineNameOffset = inlineName, BlockStartOffset = begin, BlockEndOffset = _cursor, StringTable = table,
                NamedAssets = _names, MenuList = type == "menufile" ? reader.PreviewMenuList : null
            });
            _names = null;
        }
        if (!pc && _collision != FastFileConstants.ReadUInt32(zone, FastFileConstants.WaWWiiCollisionBlockOffset, false))
        {
            Failure = $"Block 7 collision allocations end at 0x{_collision:X}, inconsistent with the Wii zone header.";
            return null;
        }
        int last = ranges[^1].EndOffset;
        if (_cursor != blockSize)
        {
            Failure = $"Block 4 allocations end at 0x{_cursor:X}, inconsistent with the declared 0x{blockSize:X}.";
            return null;
        }
        if (!WaWZoneAssetList.MatchesPayload(zone, header, last, pc))
        {
            Failure = $"Asset data ends at 0x{last:X}. The payload size or trailing padding does not match.";
            return null;
        }
        return new(zone, _strings, new Dictionary<int, WaWTechSet>(), ranges, count, last, _cursor, _external) { UsesPcAssetIds = true };
    }
}
