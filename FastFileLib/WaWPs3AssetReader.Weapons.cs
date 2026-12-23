using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool Weapon()
    {
        if (!Take(0x9AC, out int header) || !XString(Word(header)) ||
            !MenuText(Word(header + 4), out var displayName) || !XString(Word(header + 8)))
            return false;

        // Gun models, the hand model, then animation and mode names. The
        // script-string handle arrays are already in the fixed header.
        (uint Pointer, WaWModel? Model)[]? view = _models == null ? null : new (uint, WaWModel?)[17];
        (uint Pointer, WaWModel? Model)[]? world = _models == null ? null : new (uint, WaWModel?)[16];
        (uint Pointer, string? Name)[]? animations = _models == null ? null : new (uint, string?)[36];
        if (!WeaponModels(header + 12, 17, view) || !WeaponStrings(header + 80, 36, animations) ||
            !WeaponEffects(header, [380, 384]) || !WeaponSounds(header + 388, 59) ||
            !WeaponSoundArray(Word(header + 624)) || !Strings(header, [628, 632, 636]) ||
            !WeaponEffects(header, [652, 656, 660, 664]) ||
            !WeaponMaterials(header, [668, 672]) || !WeaponModels(header + 900, 21, world) ||
            !WeaponMaterials(header, [984, 992]) || !Strings(header, [1008, 1016, 1040]) ||
            !WeaponMaterials(header, [1308, 1312, 1552, 1564]) || !XString(Word(header + 1592)) ||
            !ModelPointer(Word(header + 1664)) || !WeaponEffects(header, [1672, 1680]) ||
            !WeaponSounds(header + 1684, 4) || !WeaponEffects(header, [1980, 2008]) ||
            !SoundAliasPointer(Word(header + 2012)))
            return false;

        if (_models != null)
            _models.WeaponPreview = new WaWWeaponPreviewReferences(displayName, animations!, view!, world!);

        // Each of the two accuracy graphs has a name and up to two arrays of
        // float pairs. The arrays share a count within each graph.
        return XString(Word(header + 2176)) &&
            PackedOrArray(header + 2184, Word(header + 2200), 8, 4) &&
            PackedOrArray(header + 2192, Word(header + 2200), 8, 4) &&
            XString(Word(header + 2180)) &&
            PackedOrArray(header + 2188, Word(header + 2204), 8, 4) &&
            PackedOrArray(header + 2196, Word(header + 2204), 8, 4) &&
            Strings(header, [2288, 2292, 2312, 2428, 2432, 2452, 2456]) &&
            WeaponConstraint(Word(header + 2460)) && WeaponConstraint(Word(header + 2464)) &&
            WeaponEffects(header, [2468, 2472]);
    }

    private bool WeaponModels(int start, int count, (uint Pointer, WaWModel? Model)[]? references)
    {
        for (int i = 0; i < count; i++)
        {
            uint pointer = Word(start + i * 4);
            if (!ModelPointer(pointer, out var model))
                return false;
            if (references != null && i < references.Length)
                references[i] = (pointer, model);
        }
        return true;
    }

    private bool WeaponStrings(int start, int count, (uint Pointer, string? Name)[]? references)
    {
        for (int i = 0; i < count; i++)
        {
            uint pointer = Word(start + i * 4);
            int index = _strings.Count;
            if (!AssetName(CoD5AssetTypePS3.xanim, pointer, lookup: true))
                return false;
            if (references != null)
                references[i] = (pointer, pointer == Inline ? ReadModelString(index) : null);
        }
        return true;
    }

    private bool WeaponEffects(int header, ReadOnlySpan<int> fields)
    {
        foreach (int field in fields)
        {
            uint pointer = Word(header + field);
            if (pointer >= Insert && (!ReserveAlias(pointer) || !Effect()))
                return false;
        }
        return true;
    }

    private bool WeaponMaterials(int header, ReadOnlySpan<int> fields)
    {
        foreach (int field in fields)
            if (!MaterialPointer(Word(header + field)))
                return false;
        return true;
    }

    private bool WeaponSounds(int start, int count)
    {
        for (int i = 0; i < count; i++)
            if (!SoundAliasPointer(Word(start + i * 4)))
                return false;
        return true;
    }

    private bool SoundAliasPointer(uint pointer)
    {
        // This is a pointer to a name wrapper. The engine finds the sound alias
        // by that name without reading a nested sound-list asset here.
        return pointer == Inline
            ? Align(4) && TakeBlock(4, out int wrapper) && AssetName(CoD5AssetTypePS3.sound, Word(wrapper), lookup: true)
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
