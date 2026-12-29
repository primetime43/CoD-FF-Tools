using System.Numerics;
using System.Text;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool MaterialPointer(int field) => MaterialPointer(field, out _);

    private bool MaterialPointer(int field, out WaWModelMaterial binding)
    {
        using var fixup = AssetPointer(field, CoD5AssetTypePS3.material, out uint pointer);
        binding = new WaWModelMaterial(pointer, null);
        if (pointer >= Insert)
        {
            int aliasOffset = (_block + 3) & ~3;
            if (!ReserveAlias(pointer) || !Material(out binding))
                return false;
            if (pointer == Insert && _models != null)
                _models.Materials[WaWModelReadContext.Block4Pointer(aliasOffset)] = binding;
        }
        else if (_models != null && _models.Materials.TryGetValue(pointer, out var existing))
            binding = existing;

        binding = binding with { Pointer = pointer };
        // A persistent field (including an FX visual) can supply material links in other asset types.
        if (_models != null && binding.Details != null && fixup is { Slot: >= 0 } loaded)
            _models.Materials[WaWModelReadContext.Block4Pointer(loaded.Slot)] = binding;
        return true;
    }

    private bool Material()
    {
        if (!Material(out var binding))
            return false;
        if (_models != null)
            _models.Material = binding;
        return true;
    }

    private bool Material(out WaWModelMaterial binding)
    {
        using var frame = Streams?.PushTemporary();
        binding = default;
        int nameIndex = _strings.Count;
        if (_xbox)
        {
            // Xbox reference materials have a 96-byte header. A definition
            // with technique or texture data needs its own native reader.
            if (!Take(0x60, out int reference) || Word(reference) != Inline ||
                _zone.Slice(reference + 4, 0x5C).ContainsAnyExcept((byte)0) ||
                !AssetName(CoD5AssetTypePS3.material, Inline) || _strings[nameIndex].Length < 2 ||
                _zone[_strings[nameIndex].FileOffset] != (byte)',')
                return false;
            string target = ReadModelString(nameIndex);
            binding = new WaWModelMaterial(Inline, target) { NamePointer = Inline };
            if (_models != null)
            {
                var details = new WaWMaterialDetails(reference, _file, Inline, target, 0, null,
                    new(0, 0, []), new(0, 0, []), new(0, 0, []), new(0, 0, 0, 0, 0, 0, 0, 0, 0, []))
                    { NativePlatform = Platform.Xbox360 };
                (_materialDetails ??= []).Add(details);
                binding = binding with { Details = details };
            }
            return true;
        }
        if (!Take(0xD0, out int header))
            return false;

        uint namePointer = ReferenceWord(header);
        Runtime(header + 0xB8, 1, 0x66, 2);
        if (!AssetName(CoD5AssetTypePS3.material, namePointer) ||
            !MaterialTechSet(header + 0xBC, out uint techniqueSetPointer, out var techniqueSet) ||
            !MaterialTextures(header, out var textures, out var colorImage, out var previewImage) ||
            !MaterialConstants(header, out var constants) ||
            !MaterialStates(header, out var states))
            return false;

        if (_models != null)
        {
            string? name = namePointer == Inline ? ReadModelString(nameIndex) : null;
            var settings = new WaWMaterialSettings(_zone[header + 4], _zone[header + 5], _zone[header + 6],
                _zone[header + 7], ((ulong)Word(header + 8) << 32) | Word(header + 0x0C),
                Word(header + 0x10), Word(header + 0x14), (WaWMaterialFlags)_zone[header + 0x4E],
                (WaWCameraRegion)_zone[header + 0x4F],
                System.Array.AsReadOnly(_zone.Slice(header + 0x18, WaWTechSetReader.TechniqueCount).ToArray()));
            var details = new WaWMaterialDetails(header, _file, namePointer, name, techniqueSetPointer, techniqueSet,
                textures, constants, states, settings);
            (_materialDetails ??= []).Add(details);
            binding = new WaWModelMaterial(namePointer, name, colorImage)
                { NamePointer = namePointer, PreviewImage = previewImage, Details = details };
        }
        return true;
    }

    private bool SharedMaterialTable<T>(int field, int count, int stride, int alignment, string kind,
        IReadOnlyDictionary<uint, IReadOnlyList<T>>? tables)
    {
        uint pointer = Word(field);
        if (pointer is > 0 and < Insert)
            Streams?.CheckData(pointer, field, _block, kind, count * stride, alignment,
                tables != null && tables.TryGetValue(pointer, out var entries) && count <= entries.Count);
        return pointer != Insert;
    }

    private bool MaterialTextures(int header, out WaWMaterialTable<WaWMaterialTexture> table,
        out WaWModelImage? colorImage, out WaWModelImage? previewImage)
    {
        colorImage = previewImage = null;
        uint pointer = Word(header + 0xC0);
        int count = _zone[header + 0x4B];
        table = new(pointer, count, []);
        const int size = 0x10;
        if (pointer != Inline)
            return SharedMaterialTable(header + 0xC0, count, size, 4, "material textures", _models?.MaterialTextures);

        int blockStart = (_block + 3) & ~3;
        if (!Array((uint)count, size, out int start, out int end))
            return false;
        var entries = _models == null ? null : new WaWMaterialTexture[count];
        for (int offset = start; offset < end; offset += size)
        {
            byte semantic = _zone[offset + 7];
            uint resource = Word(offset + 0x0C);
            WaWModelImage? image = null;
            (uint Pointer, string? Text) name = default;
            if (semantic == 11)
            {
                if (resource >= Insert)
                    return false;
            }
            else
            {
                if (!ImagePointer(offset + 0x0C, out image, out name))
                    return false;
                uint slot = WaWModelReadContext.Block4Pointer(blockStart + offset - start + 0x0C);
                if (_models != null && name.Pointer != 0)
                    _models.ImageNames[slot] = name;
                if (image != null && _models != null)
                {
                    _models.Images[slot] = image;
                    if (semantic == 2)
                        colorImage ??= image;
                    if (count == 1)
                        previewImage = image;
                }
            }
            if (entries != null)
                entries[(offset - start) / size] = new WaWMaterialTexture(Word(offset), _zone[offset + 4],
                    _zone[offset + 5], _zone[offset + 6], semantic, _zone[offset + 8], resource,
                    image?.Name ?? name.Text, image) { ImageNamePointer = name.Pointer, SamplerOffset = offset + 6 };
        }
        if (entries != null)
        {
            table = table with { Entries = System.Array.AsReadOnly(entries) };
            _models!.MaterialTextures[WaWModelReadContext.Block4Pointer(blockStart)] = table.Entries;
        }
        return true;
    }

    private bool MaterialConstants(int header, out WaWMaterialTable<WaWMaterialConstant> table)
    {
        uint pointer = Word(header + 0xC4);
        int count = _zone[header + 0x4C];
        table = new(pointer, count, []);
        const int size = 0x20;
        if (pointer != Inline)
            return SharedMaterialTable(header + 0xC4, count, size, 16, "material constants", _models?.MaterialConstants);

        int blockStart = (_block + 15) & ~15;
        if (!Array((uint)count, size, out int start, out int end, 16))
            return false;
        if (_models == null)
            return true;

        var entries = new WaWMaterialConstant[count];
        for (int offset = start; offset < end; offset += size)
        {
            string name = Encoding.Latin1.GetString(_zone.Slice(offset + 4, 12)).Split('\0', 2)[0];
            entries[(offset - start) / size] = new WaWMaterialConstant(Word(offset), name,
                new Vector4(Single(offset + 0x10), Single(offset + 0x14), Single(offset + 0x18), Single(offset + 0x1C)))
                { ValueOffset = offset + 0x10 };
        }
        table = table with { Entries = System.Array.AsReadOnly(entries) };
        _models.MaterialConstants[WaWModelReadContext.Block4Pointer(blockStart)] = table.Entries;
        return true;
    }

    private bool MaterialStates(int header, out WaWMaterialTable<WaWMaterialState> table)
    {
        uint pointer = Word(header + 0xC8);
        int count = _zone[header + 0x4D];
        table = new(pointer, count, []);
        if (pointer != Inline)
            return SharedMaterialTable(header + 0xC8, count, sizeof(uint), 4, "material states", _models?.MaterialStates);

        int blockStart = (_block + 3) & ~3;
        if (!Array((uint)count, sizeof(uint), out int start, out int end))
            return false;
        var entries = _models == null ? null : new WaWMaterialState[count];
        for (int field = start; field < end; field += sizeof(uint))
        {
            uint state = Word(field);
            using var fixup = Streams?.BeginAlias(state, field, _block, _file, "material state");
            WaWMaterialStateWords? words = null;
            if (state >= Insert)
            {
                using var frame = Streams?.PushTemporary();
                int aliasOffset = (_block + 3) & ~3;
                if (!ReserveAlias(state) || !Take(8, out int offset))
                    return false;
                words = new WaWMaterialStateWords(Word(offset), Word(offset + 4));
                if (state == Insert && _models != null)
                    _models.MaterialStateAliases[WaWModelReadContext.Block4Pointer(aliasOffset)] = words.Value;
            }
            if (entries != null)
            {
                // The pointer field itself is persistent. Later materials can reference
                // it even when the first state used -1 and had no separate insertion slot.
                if (words == null && _models!.MaterialStateAliases.TryGetValue(state, out var shared))
                    words = shared;
                if (words.HasValue)
                    _models!.MaterialStateAliases[WaWModelReadContext.Block4Pointer(blockStart + field - start)] = words.Value;
                entries[(field - start) / sizeof(uint)] = new WaWMaterialState(state, words);
            }
        }
        if (entries != null)
        {
            table = table with { Entries = System.Array.AsReadOnly(entries) };
            _models!.MaterialStates[WaWModelReadContext.Block4Pointer(blockStart)] = table.Entries;
        }
        return true;
    }

    private bool MaterialTechSet(int field, out uint pointer, out WaWTechSet? set)
    {
        using var fixup = AssetPointer(field, CoD5AssetTypePS3.techset, out pointer);
        set = null;
        if (pointer < Insert)
            return true;
        int aliasOffset = (_block + 3) & ~3;
        if (!ReserveAlias(pointer) ||
            !WaWTechSetReader.TryReadPs3(_zone, _file, _block, out set, Streams, _models?.PassData) ||
            !Allocate(set.EndBlockOffset - _block))
            return false;
        _file = set.EndOffset;
        if (set.Name is { } name)
            _strings.Add(name);
        if (pointer == Insert && _models != null)
            _models.MaterialTechSets[WaWModelReadContext.Block4Pointer(aliasOffset)] = set;
        if (_namedAssets != null)
        {
            var text = new WaWMenuText(Word(set.StartOffset), set.Name?.FileOffset ?? -1, set.Name?.Length ?? 0);
            _namedAssets.Add(new WaWNamedAsset(CoD5AssetTypePS3.techset, text, Lookup: false));
        }
        foreach (var technique in set.Techniques)
            if (technique.Name is { } techniqueName)
                _strings.Add(techniqueName);
        _strings.AddRange(set.ShaderNames);
        return true;
    }
}
