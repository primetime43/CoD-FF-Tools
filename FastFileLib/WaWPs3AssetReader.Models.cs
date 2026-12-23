using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool ModelPointer(uint pointer) => ModelPointer(pointer, out _);

    private bool ModelPointer(uint pointer, out WaWModel? model)
    {
        model = null;
        if (pointer < Insert)
        {
            _models?.ModelAliases.TryGetValue(pointer, out model);
            return true;
        }

        int aliasOffset = (_block + 3) & ~3;
        if (!ReserveAlias(pointer) || !Model(collect: _models != null))
            return false;
        if (_models != null)
        {
            model = _models.Model;
            if (model != null && pointer == Insert)
                _models.ModelAliases[WaWModelReadContext.Block4Pointer(aliasOffset)] = model;
        }
        return true;
    }

    private bool Model(bool collect = false)
    {
        int nameIndex = _strings.Count;
        if (!Take(0xD4, out int model) || !AssetName(CoD5AssetTypePS3.xmodel, Word(model)))
            return false;

        uint bones = _zone[model + 4];
        uint roots = _zone[model + 5];
        uint surfaces = _zone[model + 6];
        if (roots > bones)
            return false;
        uint children = bones - roots;
        if (!ModelArray(model + 0x08, bones, 2, 2, WaWModelBufferKind.BoneNames, out int boneNames) ||
            !ModelArray(model + 0x0C, children, 1, 1, WaWModelBufferKind.Parents, out int parents) ||
            !PackedOrArray(model + 0x10, children, 8, 2) ||
            !PackedOrArray(model + 0x14, children, 16, 4) ||
            !PackedOrArray(model + 0x18, bones, 1, 1) ||
            !ModelArray(model + 0x1C, bones, 0x20, 4, WaWModelBufferKind.BonePose, out int bonePose))
            return false;

        var surfaceData = collect && Word(model + 0x20) != 0 ? new WaWModelSurface[surfaces] : [];
        if (Word(model + 0x20) != 0)
        {
            const int surfaceSize = 0x50;
            if (!Array(surfaces, surfaceSize, out int list, out int end))
                return false;
            for (int surface = list; surface < end; surface += surfaceSize)
            {
                if (!ModelSurface(surface, out var data))
                    return false;
                if (collect)
                    surfaceData[(surface - list) / surfaceSize] = data;
            }
        }

        var materialData = collect && Word(model + 0x24) != 0 ? new WaWModelMaterial[surfaces] : [];
        if (Word(model + 0x24) != 0)
        {
            int materialBlockStart = (_block + 3) & ~3;
            if (!Array(surfaces, 4, out int list, out int end))
                return false;
            for (int material = list; material < end; material += 4)
            {
                uint pointer = Word(material);
                if (!MaterialPointer(pointer, out var binding))
                    return false;
                if (_models != null && (binding.Name != null || binding.ColorImage != null))
                    _models.Materials[WaWModelReadContext.Block4Pointer(materialBlockStart + material - list)] = binding;
                if (collect)
                    materialData[(material - list) / 4] = binding with { Pointer = pointer };
            }
        }

        if (collect)
        {
            var lods = new List<WaWModelLod>();
            for (int i = 0; i < 4; i++)
            {
                int lod = model + 0x28 + i * 0x18;
                int count = HalfWord(lod + 4);
                int first = HalfWord(lod + 6);
                if (count != 0 && first + count <= surfaceData.Length)
                    lods.Add(new WaWModelLod(i, BitConverter.UInt32BitsToSingle(Word(lod)), first, count));
            }
            _models!.Model = new WaWModel((int)bones, (int)roots, boneNames, parents, bonePose, surfaceData, materialData, lods)
            {
                AssetName = Word(model) == Inline ? ReadModelString(nameIndex) : null,
                AssetNamePointer = Word(model)
            };
        }
        return (Word(model + 0x88) == 0 || Array(Word(model + 0x8C), 0x24, out _, out _)) &&
            (Word(model + 0x94) == 0 || Array(bones, 0x28, out _, out _)) &&
            PhysicsPresetPointer(Word(model + 0xC4)) &&
            PackedOrGeometry(model + 0xC8) && PackedOrGeometry(model + 0xCC) &&
            PhysicsConstraintsPointer(Word(model + 0xD0));
    }

    private bool ModelArray(int field, uint count, int stride, int alignment, WaWModelBufferKind kind, out int offset)
    {
        offset = -1;
        uint pointer = Word(field);
        if (pointer != Inline)
        {
            if (_models != null)
                offset = _models.Resolve(kind, pointer, (int)count);
            return pointer != Insert;
        }

        int blockStart = (_block + alignment - 1) & ~(alignment - 1);
        if (!Array(count, stride, out offset, out _, alignment))
            return false;
        _models?.Register(kind, blockStart, offset, (int)count);
        return true;
    }

    private bool ModelSurface(int surface, out WaWModelSurface data)
    {
        data = default;
        ushort one = HalfWord(surface + 0x0C), two = HalfWord(surface + 0x0E);
        ushort three = HalfWord(surface + 0x10), four = HalfWord(surface + 0x12);
        uint blendWords = (uint)(one + 3 * two + 5 * three + 7 * four);
        uint vertices = HalfWord(surface + 2);
        if (!ModelArray(surface + 0x14, blendWords, 2, 2, WaWModelBufferKind.Blend, out int blendOffset) ||
            !ModelArray(surface + 0x18, vertices, 0x10, 16, WaWModelBufferKind.Positions, out int positionOffset))
            return false;

        uint secondaryVertices = Word(surface + 0x24);
        int secondaryOffset = -1;
        if (secondaryVertices == Inline)
        {
            // The streamed vertex buffer consumes file bytes in block 6.
            bool streamed = _zone[surface + 1] == 0 && Word(surface + 0x30) == 1;
            secondaryOffset = _file;
            if (!(streamed ? TakeBytes(vertices * 0x10) : ModelArray(surface + 0x24, vertices, 0x10, 16,
                WaWModelBufferKind.SecondaryVertices, out secondaryOffset)))
                return false;
        }
        else if (secondaryVertices == Insert)
        {
            return false;
        }
        else if (_models != null)
        {
            secondaryOffset = _models.Resolve(WaWModelBufferKind.SecondaryVertices, secondaryVertices, (int)vertices);
        }

        const int rigidListSize = 0x0C;
        uint rigidPointer = Word(surface + 0x34);
        uint rigidCount = Word(surface + 0x30);
        int rigidOffset = -1;
        if (rigidPointer == Inline)
        {
            int blockStart = (_block + 3) & ~3;
            if (!Array(rigidCount, rigidListSize, out rigidOffset, out int end))
                return false;
            _models?.Register(WaWModelBufferKind.Rigid, blockStart, rigidOffset, (int)rigidCount);
            for (int rigid = rigidOffset; rigid < end; rigid += rigidListSize)
            {
                uint tree = Word(rigid + 8);
                if (tree == Insert || tree == Inline && !SurfaceCollisionTree())
                    return false;
            }
        }
        else if (rigidPointer == Insert)
        {
            return false;
        }
        else if (rigidPointer != 0 && rigidCount <= int.MaxValue && _models != null)
        {
            rigidOffset = _models.Resolve(WaWModelBufferKind.Rigid, rigidPointer, (int)rigidCount);
        }

        uint triangles = HalfWord(surface + 4);
        if (!ModelArray(surface + 8, triangles, 6, 16, WaWModelBufferKind.Indices, out int indexOffset))
            return false;
        data = new WaWModelSurface((int)vertices, (int)triangles, positionOffset, indexOffset, secondaryOffset)
        {
            Skin = new WaWModelSkin(blendOffset, one, two, three, four, rigidOffset, rigidPointer == 0 ? 0 : (int)rigidCount)
        };
        return true;
    }

    private bool SurfaceCollisionTree() =>
        Align(4) && TakeBlock(0x28, out int tree) &&
        (Word(tree + 0x1C) == 0 || Array(Word(tree + 0x18), 0x10, out _, out _, 16)) &&
        (Word(tree + 0x24) == 0 || Array(Word(tree + 0x20), 2, out _, out _, 2));

    private bool PhysicsPresetPointer(uint pointer) =>
        pointer < Insert || (ReserveAlias(pointer) && PhysicsPreset());

    private bool PhysicsPreset()
    {
        if (!Take(0x30, out int preset))
            return false;
        uint namePointer = Word(preset);
        int nameIndex = _strings.Count;
        if (!AssetName(CoD5AssetTypePS3.physpreset, namePointer) ||
            !PhysicsText(Word(preset + 0x1C), out var sound))
            return false;

        if (_models != null)
            (_physicsAssets ??= []).Add(new WaWPhysicsPreset(preset, PhysicsText(namePointer, nameIndex),
                unchecked((int)Word(preset + 4)), Single(preset + 8), Single(preset + 0x0C),
                Single(preset + 0x10), Single(preset + 0x14), Single(preset + 0x18),
                sound, Single(preset + 0x20), Single(preset + 0x24),
                Word(preset + 0x28), Single(preset + 0x2C)));
        return true;
    }

    private bool PhysicsConstraintsPointer(uint pointer) =>
        pointer < Insert || (ReserveAlias(pointer) && PhysicsConstraints());

    private bool PhysicsConstraints()
    {
        const int constraintSize = 0x98;
        const int constraintSlots = 16;
        int nameIndex = _strings.Count;
        if (!Take(8 + constraintSize * constraintSlots, out int header) ||
            !AssetName(CoD5AssetTypePS3.physconstraints, Word(header)))
            return false;

        var slots = _models == null ? null : new WaWPhysicsConstraint[constraintSlots];
        int row = header + 8;
        for (int i = 0; i < constraintSlots; i++, row += constraintSize)
        {
            if (!PhysicsConstraintFields(row, out var first, out var second, out var material))
                return false;
            if (slots != null)
                slots[i] = new WaWPhysicsConstraint(row, HalfWord(row), unchecked((int)Word(row + 4)),
                    new WaWPhysicsEndpoint(unchecked((int)Word(row + 8)), HalfWord(row + 0x10), first),
                    new WaWPhysicsEndpoint(unchecked((int)Word(row + 0x18)), HalfWord(row + 0x20), second),
                    unchecked((int)Word(row + 0x60)), unchecked((int)Word(row + 0x64)),
                    material with { Pointer = Word(row + 0x8C) });
        }
        if (slots != null)
            (_physicsAssets ??= []).Add(new WaWPhysicsConstraints(header, PhysicsText(Word(header), nameIndex),
                Word(header + 4), System.Array.AsReadOnly(slots)));
        return true;
    }

    private bool PhysicsConstraintFields(int row) =>
        PhysicsConstraintFields(row, out _, out _, out _);

    private bool PhysicsConstraintFields(int row, out WaWPhysicsText first, out WaWPhysicsText second,
        out WaWModelMaterial material)
    {
        second = default;
        material = default;
        return PhysicsText(Word(row + 0x14), out first) &&
            PhysicsText(Word(row + 0x24), out second) &&
            MaterialPointer(Word(row + 0x8C), out material);
    }

    private bool PhysicsText(uint pointer, out WaWPhysicsText text)
    {
        int index = _strings.Count;
        bool success = XString(pointer);
        text = success && _models != null ? PhysicsText(pointer, index) : new WaWPhysicsText(pointer, null);
        return success;
    }

    private WaWPhysicsText PhysicsText(uint pointer, int index) =>
        new(pointer, pointer == Inline ? ReadModelString(index) : null);

    private float Single(int offset) => BitConverter.UInt32BitsToSingle(Word(offset));

    private bool PackedOrGeometry(int field)
    {
        uint pointer = Word(field);
        if (pointer != Inline)
            return pointer != Insert;
        if (!Align(4) || !TakeBlock(0x14, out int header))
            return false;
        if (Word(header + 4) == 0)
            return true;
        const int geometrySize = 0x44;
        if (!Array(Word(header), geometrySize, out int list, out int end))
            return false;
        for (int entry = list; entry < end; entry += geometrySize)
        {
            uint brush = Word(entry);
            if (brush == Insert || brush == Inline && !PhysicsBrush())
                return false;
        }
        return true;
    }

    private bool PhysicsBrush()
    {
        if (!Align(4) || !TakeBlock(0x60, out int brush))
            return false;
        uint sides = Word(brush + 0x1C);
        if (Word(brush + 0x20) != 0)
        {
            const int sideSize = 0x0C;
            if (!Array(sides, sideSize, out int list, out int end))
                return false;
            for (int side = list; side < end; side += sideSize)
                if (!PackedOrArray(side, 1, 0x14, 4))
                    return false;
        }
        return (Word(brush + 0x30) == 0 || Array(Word(brush + 0x50), 1, out _, out _, 1)) &&
            PackedOrArray(brush + 0x4C, Word(brush + 0x48), 0x0C, 4) &&
            PackedOrArray(brush + 0x54, sides, 0x14, 4);
    }

    private bool PackedOrArray(int pointerField, uint count, int stride, int alignment) =>
        Word(pointerField) switch
        {
            Inline => Array(count, stride, out _, out _, alignment),
            Insert => false,
            _ => true
        };

    private bool MaterialPointer(uint pointer) => MaterialPointer(pointer, out _);

    private bool MaterialPointer(uint pointer, out WaWModelMaterial binding)
    {
        binding = default;
        if (pointer < Insert)
        {
            _models?.Materials.TryGetValue(pointer, out binding);
            return true;
        }

        int aliasOffset = (_block + 3) & ~3;
        int start = _file;
        int firstString = _strings.Count;
        if (!ReserveAlias(pointer) || !Material(out var colorImage, out var previewImage))
            return false;
        if (_models != null)
        {
            string? name = Word(start) == Inline && _strings.Count > firstString ? ReadModelString(firstString) : null;
            binding = new WaWModelMaterial(pointer, name, colorImage) { NamePointer = Word(start), PreviewImage = previewImage };
            if (pointer == Insert)
                _models.Materials[WaWModelReadContext.Block4Pointer(aliasOffset)] = binding;
        }
        return true;
    }

    private bool Material()
    {
        bool read = Material(out var colorImage, out var previewImage);
        if (_models != null)
        {
            _models.MaterialColorImage = colorImage;
            _models.MaterialPreviewImage = previewImage;
        }
        return read;
    }

    private bool Material(out WaWModelImage? colorImage, out WaWModelImage? previewImage)
    {
        colorImage = null;
        previewImage = null;
        if (!Take(0xD0, out int header) || !AssetName(CoD5AssetTypePS3.material, Word(header)) ||
            !MaterialTechSet(Word(header + 0xBC)))
            return false;

        // The state-entry index at +0xB8 allocates in block 1 and has no packed
        // file bytes. The texture, constant, and state-bit tables use block 4.
        if (Word(header + 0xC0) == Inline)
        {
            const int textureSize = 0x10;
            int blockStart = (_block + 3) & ~3;
            if (!Array(_zone[header + 0x4B], textureSize, out int textures, out int end))
                return false;
            for (int texture = textures; texture < end; texture += textureSize)
            {
                uint resource = Word(texture + 0x0C);
                int semantic = _zone[texture + 7];
                if (semantic == 11)
                {
                    if (resource >= Insert)
                        return false;
                    continue;
                }
                if (!ImagePointer(resource, out var image))
                    return false;
                if (image != null && _models != null)
                {
                    _models.Images[WaWModelReadContext.Block4Pointer(blockStart + texture - textures + 0x0C)] = image;
                    if (semantic == 2)
                        colorImage ??= image;
                    if (end - textures == textureSize)
                        previewImage = image;
                }
            }
        }
        else if (Word(header + 0xC0) == Insert)
        {
            return false;
        }
        if (!PackedOrArray(header + 0xC4, _zone[header + 0x4C], 0x20, 16))
            return false;
        uint states = Word(header + 0xC8);
        if (states != Inline)
            return states != Insert;
        if (!Array(_zone[header + 0x4D], 4, out int statePointers, out int stateEnd))
            return false;
        for (int field = statePointers; field < stateEnd; field += 4)
        {
            uint state = Word(field);
            if (state >= Insert && (!ReserveAlias(state) || !Take(8, out _)))
                return false;
        }
        return true;
    }

    private bool MaterialTechSet(uint pointer)
    {
        if (pointer < Insert)
            return true;
        if (!ReserveAlias(pointer) ||
            !WaWTechSetReader.TryReadPs3(_zone, _file, _block, out var set) || set.EndBlockOffset > _blockLimit)
            return false;
        _file = set.EndOffset;
        _block = set.EndBlockOffset;
        if (set.Name is { } name)
            _strings.Add(name);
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

    private bool ImagePointer(uint pointer) => ImagePointer(pointer, out _);

    private bool ImagePointer(uint pointer, out WaWModelImage? image)
    {
        image = null;
        if (pointer < Insert)
        {
            _models?.Images.TryGetValue(pointer, out image);
            return true;
        }

        int aliasOffset = (_block + 3) & ~3;
        if (!ReserveAlias(pointer) || !Image(out image))
            return false;
        if (pointer == Insert && image != null)
            _models!.Images[WaWModelReadContext.Block4Pointer(aliasOffset)] = image;
        return true;
    }

    private bool LightDefinition(bool collect = false)
    {
        if (!Take(0x10, out int header) || !AssetName(CoD5AssetTypePS3.lightdef, Word(header)))
            return false;
        int nameIndex = _strings.Count;
        uint pointer = Word(header + 4);
        if (!ImagePointer(pointer, out var image))
            return false;
        if (collect && _models != null)
        {
            // Reference-only images can have a name without any image payload.
            string? name = image?.Name ?? (_strings.Count > nameIndex ? ReadModelString(nameIndex) : null);
            _models.LightDefinition = new WaWLightDefinition(pointer, name, image,
                _zone[header + 8], (int)Word(header + 0x0C));
        }
        return true;
    }

    private bool Font()
    {
        if (!Take(0x18, out int header) || !AssetName(CoD5AssetTypePS3.font, Word(header)) ||
            !MaterialPointer(Word(header + 0x0C), out var material) ||
            !MaterialPointer(Word(header + 0x10), out var glowMaterial))
            return false;

        const int glyphSize = 0x18;
        uint pointer = Word(header + 0x14);
        uint count = Word(header + 8);
        if (pointer == Insert)
            return false;
        IReadOnlyList<WaWFontGlyph> glyphs = [];
        if (pointer == Inline)
        {
            int blockStart = (_block + 3) & ~3;
            if (!Array(count, glyphSize, out int start, out int end))
                return false;

            if (_models != null)
            {
                var entries = new WaWFontGlyph[(int)count];
                for (int offset = start; offset < end; offset += glyphSize)
                    entries[(offset - start) / glyphSize] = new WaWFontGlyph(HalfWord(offset),
                        unchecked((sbyte)_zone[offset + 2]), unchecked((sbyte)_zone[offset + 3]), _zone[offset + 4],
                        _zone[offset + 5], _zone[offset + 6], Single(offset + 8), Single(offset + 0x0C),
                        Single(offset + 0x10), Single(offset + 0x14));
                glyphs = System.Array.AsReadOnly(entries);
                _models.FontGlyphs[WaWModelReadContext.Block4Pointer(blockStart)] = glyphs;
            }
        }
        if (_models != null)
            _models.Font = new WaWFont(unchecked((int)Word(header + 4)), count,
                material with { Pointer = Word(header + 0x0C) }, glowMaterial with { Pointer = Word(header + 0x10) },
                pointer, glyphs);
        return true;
    }

    private bool Image()
    {
        bool read = Image(out var image);
        if (_models != null)
            _models.Image = image;
        return read;
    }

    private bool Image(out WaWModelImage? image)
    {
        image = null;
        int firstString = _strings.Count;
        if (!Take(0x34, out int header) || !AssetName(CoD5AssetTypePS3.image, Word(header + 0x30)))
            return false;

        bool streamed = _zone[header + 0x2B] != 0;
        if (Word(header + 0x2C) == 0 || (streamed && _models == null))
            return true;

        int mipCount = _zone[header + 5];
        if (mipCount == 0)
            return true;

        int format = _zone[header + 4] & 0x9F; // Strip the linear and unnormalized flags.
        int width = HalfWord(header + 0x0C);
        int height = HalfWord(header + 0x0E);
        int depth = HalfWord(header + 0x10);
        if (width == 0 || height == 0 || depth == 0)
            return streamed;

        // The sizing routine combines the base format with the channel remap.
        uint remap = Word(header + 8) & 0x00FF_FFFF;
        int bytesPerUnit = (format, remap) switch
        {
            (0x81, 0x01A9FF) => 1, // B8
            (0x8B, 0x01AAFE) => 2, // G8B8
            (0x85 or 0x9E, 0x01AAE4) => 4, // A8R8G8B8 and D8R8G8B8
            (0x86, 0x01AAE4) => 8, // DXT1
            (0x87 or 0x88, 0x01AAE4) => 16, // DXT23 and DXT45
            _ => 0
        };
        if (bytesPerUnit == 0)
            return streamed;
        bool compressed = format is >= 0x86 and <= 0x88;

        int baseWidth = width, baseHeight = height, baseDepth = depth;
        bool cubemap = _zone[header + 7] != 0;
        long faceSize = 0;
        long baseMipSize = 0;
        for (int mip = 0; mip < mipCount; mip++)
        {
            int columns = compressed ? (width + 3) / 4 : width;
            int rows = compressed ? (height + 3) / 4 : height;
            faceSize += (long)columns * rows * depth * bytesPerUnit;
            if (mip == 0)
                baseMipSize = faceSize;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            depth = Math.Max(1, depth / 2);
        }

        // Non-streaming blocks 5 and 6 read the packed payload. Alignment
        // applies to the size of a mip chain per face, with no block 4 allocation.
        long size = ((faceSize + 127) & ~127L) * (cubemap ? 6 : 1);
        if (_models != null && baseMipSize <= int.MaxValue)
        {
            string? name = Word(header + 0x30) == Inline && _strings.Count > firstString ? ReadModelString(firstString) : null;
            image = new WaWModelImage(name, baseWidth, baseHeight, baseDepth, format, (int)baseMipSize,
                Word(header + 0x14), cubemap, streamed);
            if (streamed)
                _models.AddStreamedImage(_zone[header + 0x12] == 1 ? 0 : 1, size, image);
            else
                image.FileOffset = _file;
        }
        if (streamed)
            return true;
        return size <= _zone.Length - _file && Take((int)size, out _);
    }

    private string ReadModelString(int index)
    {
        var text = _strings[index];
        return System.Text.Encoding.Latin1.GetString(_zone.Slice(text.FileOffset, text.Length));
    }
}
