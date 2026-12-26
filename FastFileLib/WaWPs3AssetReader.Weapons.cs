using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool Weapon()
    {
        if (!Take(WaWWeaponDefinition.HeaderSize, out int header))
            return false;

        var refs = _models == null ? null : new WaWWeaponPreviewReferences(header);
        // The mode name immediately after the 35 XAnim slots is an ordinary XString.
        if (!WeaponText(header, [0, 4, 8], refs) ||
            !WeaponModels(header, 12, 17, refs) || !WeaponAnimations(header, refs) ||
            !WeaponText(header, [220], refs) ||
            !WeaponEffects(header, [380, 384], refs) || !WeaponSounds(header + 388, 59, refs) ||
            !WeaponTable(header, 624, refs) || !WeaponText(header, [628, 632, 636], refs) ||
            !WeaponEffects(header, [652, 656, 660, 664], refs) ||
            !WeaponMaterials(header, [668, 672], refs) || !WeaponModels(header, 900, 21, refs) ||
            !WeaponMaterials(header, [984, 992], refs) || !WeaponText(header, [1008, 1016, 1040], refs) ||
            !WeaponMaterials(header, [1308, 1312, 1552, 1564], refs) || !WeaponText(header, [1592], refs) ||
            !WeaponModels(header, 1664, 1, refs) || !WeaponEffects(header, [1672, 1680], refs) ||
            !WeaponSounds(header + 1684, 4, refs) || !WeaponEffects(header, [1980, 2008], refs) ||
            !WeaponSounds(header + 2012, 1, refs))
            return false;

        if (_models != null)
            _models.WeaponPreview = refs;

        // Each accuracy graph has a name and two equally sized arrays of float pairs.
        return WeaponText(header, [2176], refs) &&
            WeaponKnots(header, 2184, Word(header + 2200), refs) &&
            WeaponKnots(header, 2192, Word(header + 2200), refs) &&
            WeaponText(header, [2180], refs) &&
            WeaponKnots(header, 2188, Word(header + 2204), refs) &&
            WeaponKnots(header, 2196, Word(header + 2204), refs) &&
            WeaponText(header, [2288, 2292, 2312, 2428, 2432, 2452, 2456], refs) &&
            WeaponTable(header, 2460, refs) && WeaponTable(header, 2464, refs) &&
            WeaponEffects(header, [2468, 2472], refs);
    }

    private bool WeaponKnots(int header, int field, uint count, WaWWeaponPreviewReferences? refs)
    {
        int file = _file;
        int block = (_block + 3) & ~3;
        uint pointer = Word(header + field);
        if (!PackedOrArray(header + field, count, 8, 4))
            return false;
        if (refs == null || _models == null || pointer == 0 || count > int.MaxValue)
            return true;
        if (pointer == Inline)
            _models.Register(WaWModelBufferKind.WeaponKnots, block, file, (int)count);
        else
            file = _models.Resolve(WaWModelBufferKind.WeaponKnots, pointer, (int)count);
        if (file >= 0)
            refs.KnotOffsets[field] = file;
        return true;
    }

    private bool WeaponModels(int header, int start, int count, WaWWeaponPreviewReferences? refs)
    {
        for (int i = 0; i < count; i++)
        {
            int offset = start + i * 4;
            uint pointer = Word(header + offset);
            int startFile = _file, block = _block;
            if (!ModelPointer(header + offset, out var model))
                return false;
            RecordWeaponAlias(refs, offset, pointer, startFile, block, 0xD4);
            if (refs != null && pointer != 0)
                refs.Models[offset] = (pointer, model);
        }
        return true;
    }

    private void RecordWeaponAlias(WaWWeaponPreviewReferences? refs, int offset, uint pointer,
        int file, int block, int headerSize)
    {
        if (refs == null || pointer == 0) return;
        uint address = pointer switch
        {
            Insert => WaWModelReadContext.Block4Pointer((block + 3) & ~3),
            Inline => 0, // No insertion slot for another field to reuse.
            _ => pointer
        };
        refs.Addresses[offset] = new(address);
        // Only a named reference with no serialized children owns a replaceable name.
        if (pointer < Insert || Word(file) != Inline) return;
        var name = _strings[^1];
        if (name.FileOffset == file + headerSize && name.FileOffset + name.Length + 1 == _file &&
            name.Length > 1 && _zone[name.FileOffset] == ',' && _zone[name.FileOffset + 1] != ',')
            refs.Addresses[offset] = new(address, name.FileOffset + 1, WaWModelReadContext.Block4Pointer(name.BlockOffset));
    }

    private void RecordWeaponString(WaWWeaponPreviewReferences? refs, int offset, uint pointer)
    {
        if (refs == null || pointer == 0) return;
        refs.Addresses[offset] = pointer == Inline
            ? new(WaWModelReadContext.Block4Pointer(_block), _file) : new(pointer);
    }

    private bool WeaponText(int header, ReadOnlySpan<int> offsets, WaWWeaponPreviewReferences? refs)
    {
        foreach (int offset in offsets)
        {
            if (offset is 0 or 0x274 or 0x278 or 0x27C or 0x638)
                RecordWeaponString(refs, offset, Word(header + offset));
            if (!MenuText(ReferenceWord(header + offset), out var text))
                return false;
            if (refs != null && text.Pointer != 0)
                refs.Strings[offset] = text;
        }
        return true;
    }

    private bool WeaponAnimations(int header, WaWWeaponPreviewReferences? refs)
    {
        for (int i = 0; i < WaWWeaponDefinition.AnimationCount; i++)
        {
            int offset = 80 + i * 4;
            if (!WeaponLookup(CoD5AssetTypePS3.xanim, ReferenceWord(header + offset), offset, refs))
                return false;
        }
        return true;
    }

    private bool WeaponLookup(CoD5AssetTypePS3 type, uint pointer, int offset, WaWWeaponPreviewReferences? refs)
    {
        RecordWeaponString(refs, offset, pointer);
        if (!AssetName(type, pointer, out var text, lookup: true))
            return false;
        if (refs != null && pointer != 0)
            refs.Strings[offset] = text;
        return true;
    }

    private bool WeaponEffects(int header, ReadOnlySpan<int> fields, WaWWeaponPreviewReferences? refs)
    {
        foreach (int field in fields)
        {
            int startFile = _file, block = _block;
            if (!EffectPointer(header + field, out var effect))
                return false;
            RecordWeaponAlias(refs, field, Word(header + field), startFile, block, 0x24);
            if (refs != null && Word(header + field) != 0)
                refs.Effects[field] = effect;
        }
        return true;
    }

    private bool WeaponMaterials(int header, ReadOnlySpan<int> fields, WaWWeaponPreviewReferences? refs = null)
    {
        foreach (int field in fields)
        {
            if (!MaterialPointer(header + field, out var binding))
                return false;
            if (refs != null && binding.Pointer != 0)
                refs.Materials[field] = binding;
        }
        return true;
    }

    private bool WeaponSounds(int start, int count, WaWWeaponPreviewReferences? refs = null)
    {
        for (int i = 0; i < count; i++)
        {
            int field = start + i * 4;
            uint pointer = ReferenceWord(field);
            if (refs != null && pointer != 0)
                refs.Addresses[field - refs.Header] = new(pointer == Inline
                    ? WaWModelReadContext.Block4Pointer((_block + 3) & ~3) : pointer);
            if (!SoundAliasPointer(pointer, field, refs))
                return false;
        }
        return true;
    }

    private bool SoundAliasPointer(uint pointer, int field = 0, WaWWeaponPreviewReferences? refs = null)
        => SoundAliasPointer(pointer, out _, field, refs);

    private bool SoundAliasPointer(uint pointer, out WaWMenuText text, int field = 0, WaWWeaponPreviewReferences? refs = null)
    {
        // A packed wrapper points to a previously allocated pointer slot, not to its string.
        Streams?.RecordReference(pointer);
        text = new WaWMenuText(0, -1, 0);
        if (pointer == Inline)
        {
            if (!Align(4)) return false;
            uint address = WaWModelReadContext.Block4Pointer(_block);
            if (!TakeBlock(4, out int wrapper) ||
                !AssetName(CoD5AssetTypePS3.sound, ReferenceWord(wrapper), out text, lookup: true))
                return false;
            if (_models != null) _models.SoundWrappers[address] = text;
            if (refs != null && Word(wrapper) == Inline)
                refs.Addresses[field - refs.Header] = new(address, wrapper + 4, address + 4);
        }
        else if (_models == null || !_models.SoundWrappers.TryGetValue(pointer, out text))
        {
            text = new WaWMenuText(0, -1, 0);
            return pointer != Insert;
        }

        if (refs != null && text.Pointer != 0)
            refs.Strings[field - refs.Header] = text;
        return true;
    }

    private bool WeaponTable(int header, int offset, WaWWeaponPreviewReferences? refs)
    {
        bool flame = offset != 0x270;
        uint pointer = ReferenceWord(header + offset);
        if (pointer != Inline)
        {
            if (refs != null && _models!.WeaponTables.TryGetValue((pointer, flame), out var shared))
                refs.Tables[offset] = shared;
            return pointer != Insert;
        }

        if (!Align(4)) return false;
        uint address = WaWModelReadContext.Block4Pointer(_block);
        if (!TakeBlock(flame ? WaWFlameTable.Size : 31 * 4, out int start))
            return false;
        var table = refs == null ? null : new WaWWeaponPreviewReferences(start);
        if (table != null)
        {
            refs!.Tables[offset] = table;
            _models!.WeaponTables[(address, flame)] = table;
        }
        return flame
            ? WeaponText(start, [424], table) &&
              WeaponMaterials(start, [428, 432, 436, 440, 444, 448, 452, 456], table) &&
              WeaponSounds(start + 460, 4, table)
            : WeaponSounds(start, 31, table);
    }
}
