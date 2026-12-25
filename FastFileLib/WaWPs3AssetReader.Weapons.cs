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
            !WeaponSoundArray(Word(header + 624)) || !WeaponText(header, [628, 632, 636], refs) ||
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
            PackedOrArray(header + 2184, Word(header + 2200), 8, 4) &&
            PackedOrArray(header + 2192, Word(header + 2200), 8, 4) &&
            WeaponText(header, [2180], refs) &&
            PackedOrArray(header + 2188, Word(header + 2204), 8, 4) &&
            PackedOrArray(header + 2196, Word(header + 2204), 8, 4) &&
            WeaponText(header, [2288, 2292, 2312, 2428, 2432, 2452, 2456], refs) &&
            WeaponConstraint(Word(header + 2460)) && WeaponConstraint(Word(header + 2464)) &&
            WeaponEffects(header, [2468, 2472], refs);
    }

    private bool WeaponModels(int header, int start, int count, WaWWeaponPreviewReferences? refs)
    {
        for (int i = 0; i < count; i++)
        {
            int offset = start + i * 4;
            uint pointer = Word(header + offset);
            if (!ModelPointer(header + offset, out var model))
                return false;
            if (refs != null && pointer != 0)
                refs.Models[offset] = (pointer, model);
        }
        return true;
    }

    private bool WeaponText(int header, ReadOnlySpan<int> offsets, WaWWeaponPreviewReferences? refs)
    {
        foreach (int offset in offsets)
        {
            if (!MenuText(Word(header + offset), out var text))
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
            if (!WeaponLookup(CoD5AssetTypePS3.xanim, Word(header + offset), offset, refs))
                return false;
        }
        return true;
    }

    private bool WeaponLookup(CoD5AssetTypePS3 type, uint pointer, int offset, WaWWeaponPreviewReferences? refs)
    {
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
            if (!EffectPointer(header + field, out var effect))
                return false;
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
            if (!SoundAliasPointer(Word(field), field, refs))
                return false;
        }
        return true;
    }

    private bool SoundAliasPointer(uint pointer, int field = 0, WaWWeaponPreviewReferences? refs = null)
    {
        // Inline aliases wrap a string pointer. Packed wrapper addresses are not XStrings.
        return pointer == Inline
            ? Align(4) && TakeBlock(4, out int wrapper) &&
                WeaponLookup(CoD5AssetTypePS3.sound, Word(wrapper), field - (refs?.Header ?? 0), refs)
            : pointer != Insert;
    }

    private bool WeaponSoundArray(uint pointer)
    {
        if (pointer != Inline)
            return pointer != Insert;
        return Array(31, 4, out int sounds, out _) && WeaponSounds(sounds, 31);
    }

    private bool WeaponConstraint(uint pointer)
    {
        if (pointer != Inline)
            return pointer != Insert;
        return Align(4) && TakeBlock(0x1DC, out int constraint) && XString(Word(constraint + 424)) &&
            WeaponMaterials(constraint, [428, 432, 436, 440, 444, 448, 452, 456]) &&
            WeaponSounds(constraint + 460, 4);
    }
}
