namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool ModelPointer(uint pointer) => pointer < Insert || (ReserveAlias(pointer) && Model());

    private bool Model()
    {
        if (!Take(0xD4, out int model) || !XString(Word(model)))
            return false;

        uint bones = _zone[model + 4];
        uint roots = _zone[model + 5];
        uint surfaces = _zone[model + 6];
        if (roots > bones)
            return false;
        uint children = bones - roots;
        if (!PackedOrArray(model + 0x08, bones, 2, 2) ||
            !PackedOrArray(model + 0x0C, children, 1, 1) ||
            !PackedOrArray(model + 0x10, children, 8, 2) ||
            !PackedOrArray(model + 0x14, children, 16, 4) ||
            !PackedOrArray(model + 0x18, bones, 1, 1) ||
            !PackedOrArray(model + 0x1C, bones, 0x20, 4))
            return false;

        if (Word(model + 0x20) != 0)
        {
            const int surfaceSize = 0x50;
            if (!Array(surfaces, surfaceSize, out int list, out int end))
                return false;
            for (int surface = list; surface < end; surface += surfaceSize)
                if (!ModelSurface(surface))
                    return false;
        }

        if (Word(model + 0x24) != 0)
        {
            if (!Array(surfaces, 4, out int list, out int end))
                return false;
            for (int material = list; material < end; material += 4)
                if (!MaterialPointer(Word(material)))
                    return false;
        }

        return (Word(model + 0x88) == 0 || Array(Word(model + 0x8C), 0x24, out _, out _)) &&
            (Word(model + 0x94) == 0 || Array(bones, 0x28, out _, out _)) &&
            PhysicsPresetPointer(Word(model + 0xC4)) &&
            PackedOrGeometry(model + 0xC8) && PackedOrGeometry(model + 0xCC) &&
            PhysicsConstraintsPointer(Word(model + 0xD0));
    }

    private bool ModelSurface(int surface)
    {
        uint blendWords = (uint)(HalfWord(surface + 0x0C) + 3 * HalfWord(surface + 0x0E) +
            5 * HalfWord(surface + 0x10) + 7 * HalfWord(surface + 0x12));
        uint vertices = HalfWord(surface + 2);
        if (!PackedOrArray(surface + 0x14, blendWords, 2, 2) ||
            !PackedOrArray(surface + 0x18, vertices, 0x10, 16))
            return false;

        uint secondaryVertices = Word(surface + 0x24);
        if (secondaryVertices == Inline)
        {
            // The streamed vertex buffer consumes file bytes in block 6.
            bool streamed = _zone[surface + 1] == 0 && Word(surface + 0x30) == 1;
            if (!(streamed ? TakeBytes(vertices * 0x10) : Array(vertices, 0x10, out _, out _, 16)))
                return false;
        }
        else if (secondaryVertices == Insert)
        {
            return false;
        }

        if (Word(surface + 0x34) == Inline)
        {
            const int rigidListSize = 0x0C;
            if (!Array(Word(surface + 0x30), rigidListSize, out int list, out int end))
                return false;
            for (int rigid = list; rigid < end; rigid += rigidListSize)
            {
                uint tree = Word(rigid + 8);
                if (tree == Insert || tree == Inline && !SurfaceCollisionTree())
                    return false;
            }
        }
        else if (Word(surface + 0x34) == Insert)
        {
            return false;
        }

        return PackedOrArray(surface + 8, HalfWord(surface + 4), 6, 16);
    }

    private bool SurfaceCollisionTree() =>
        Align(4) && TakeBlock(0x28, out int tree) &&
        (Word(tree + 0x1C) == 0 || Array(Word(tree + 0x18), 0x10, out _, out _, 16)) &&
        (Word(tree + 0x24) == 0 || Array(Word(tree + 0x20), 2, out _, out _, 2));

    private bool PhysicsPresetPointer(uint pointer) =>
        pointer < Insert || (ReserveAlias(pointer) && PhysicsPreset());

    private bool PhysicsPreset() => Take(0x30, out int preset) && Strings(preset, [0, 0x1C]);

    private bool PhysicsConstraintsPointer(uint pointer) =>
        pointer < Insert || (ReserveAlias(pointer) && PhysicsConstraints());

    private bool PhysicsConstraints()
    {
        const int constraintSize = 0x98;
        const int constraintSlots = 16;
        if (!Take(8 + constraintSize * constraintSlots, out int header) || !XString(Word(header)))
            return false;

        int row = header + 8;
        for (int i = 0; i < constraintSlots; i++, row += constraintSize)
            if (!PhysicsConstraintFields(row))
                return false;
        return true;
    }

    private bool PhysicsConstraintFields(int row) =>
        Strings(row, [0x14, 0x24]) && MaterialPointer(Word(row + 0x8C));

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

    private bool MaterialPointer(uint pointer) => pointer < Insert || (ReserveAlias(pointer) && Material());

    private bool Material()
    {
        if (!Take(0xD0, out int header) || !XString(Word(header)) ||
            !MaterialTechSet(Word(header + 0xBC)))
            return false;

        // The state-entry index at +0xB8 allocates in block 1 and has no packed
        // file bytes. The texture, constant, and state-bit tables use block 4.
        if (Word(header + 0xC0) == Inline)
        {
            const int textureSize = 0x10;
            if (!Array(_zone[header + 0x4B], textureSize, out int textures, out int end))
                return false;
            for (int texture = textures; texture < end; texture += textureSize)
            {
                uint resource = Word(texture + 0x0C);
                if (_zone[texture + 7] == 11 ? resource >= Insert : !ImagePointer(resource))
                    return false;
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
        foreach (var technique in set.Techniques)
            if (technique.Name is { } techniqueName)
                _strings.Add(techniqueName);
        _strings.AddRange(set.ShaderNames);
        return true;
    }

    private bool ImagePointer(uint pointer) => pointer < Insert || (ReserveAlias(pointer) && Image());

    private bool LightDefinition() =>
        Take(0x10, out int header) && XString(Word(header)) && ImagePointer(Word(header + 4));

    private bool Font() =>
        Take(0x18, out int header) && XString(Word(header)) &&
        MaterialPointer(Word(header + 0x0C)) && MaterialPointer(Word(header + 0x10)) &&
        PackedOrArray(header + 0x14, Word(header + 8), 0x18, 4);

    private bool Image()
    {
        if (!Take(0x34, out int header) || !XString(Word(header + 0x30)))
            return false;

        // Streaming blocks 2 and 3 reserve memory without reading packed bytes.
        if (Word(header + 0x2C) == 0 || _zone[header + 0x2B] != 0)
            return true;

        int mipCount = _zone[header + 5];
        if (mipCount == 0)
            return true;

        int format = _zone[header + 4] & 0x9F; // Strip the linear and unnormalized flags.
        int width = HalfWord(header + 0x0C);
        int height = HalfWord(header + 0x0E);
        int depth = HalfWord(header + 0x10);
        if (width == 0 || height == 0 || depth == 0)
            return false;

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
            return false;
        bool compressed = format is >= 0x86 and <= 0x88;

        long faceSize = 0;
        for (int mip = 0; mip < mipCount; mip++)
        {
            int columns = compressed ? (width + 3) / 4 : width;
            int rows = compressed ? (height + 3) / 4 : height;
            faceSize += (long)columns * rows * depth * bytesPerUnit;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            depth = Math.Max(1, depth / 2);
        }

        // Non-streaming blocks 5 and 6 read the packed payload. Alignment
        // applies to the size of a mip chain per face, with no block 4 allocation.
        long size = ((faceSize + 127) & ~127L) * (_zone[header + 7] != 0 ? 6 : 1);
        return size <= _zone.Length - _file && Take((int)size, out _);
    }
}
