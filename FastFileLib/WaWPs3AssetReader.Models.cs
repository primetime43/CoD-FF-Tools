using System.Numerics;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool ModelPointer(int field) => ModelPointer(field, out _);

    private bool ModelPointer(int field, out WaWModel? model)
    {
        using var fixup = AssetPointer(field, CoD5AssetTypePS3.xmodel, out uint pointer);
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
        using var frame = Streams?.PushTemporary();
        int nameIndex = _strings.Count;
        if (!Take(0xD4, out int model) || !AssetName(CoD5AssetTypePS3.xmodel, ReferenceWord(model)))
            return false;

        uint bones = _zone[model + 4];
        uint roots = _zone[model + 5];
        uint surfaces = _zone[model + 6];
        if (roots > bones)
            return false;
        uint children = bones - roots;
        if (!ModelArray(model + 0x08, bones, 2, 2, WaWModelBufferKind.BoneNames, out int boneNames) ||
            !ModelArray(model + 0x0C, children, 1, 1, WaWModelBufferKind.Parents, out int parents) ||
            !ModelArray(model + 0x10, children, 8, 2, WaWModelBufferKind.Rotations, out int rotations) ||
            !ModelArray(model + 0x14, children, 16, 4, WaWModelBufferKind.Translations, out int translations) ||
            !ModelArray(model + 0x18, bones, 1, 1, WaWModelBufferKind.Classifications, out int classes) ||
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
        int materialTable = -1;
        if (Word(model + 0x24) != 0)
        {
            int materialBlockStart = (_block + 3) & ~3;
            if (!Array(surfaces, 4, out int list, out int end))
                return false;
            materialTable = list;
            for (int material = list; material < end; material += 4)
            {
                uint pointer = Word(material);
                if (!MaterialPointer(material, out var binding))
                    return false;
                if (_models != null && (binding.Name != null || binding.ColorImage != null))
                    _models.Materials[WaWModelReadContext.Block4Pointer(materialBlockStart + material - list)] = binding;
                if (collect)
                    materialData[(material - list) / 4] = binding with { Pointer = pointer };
            }
        }

        int boneInfo = -1;
        WaWModelCollisionSurface[] collisions = [];
        if (Word(model + 0x88) != 0)
        {
            uint count = Word(model + 0x8C);
            if (!Array(count, 0x24, out int start, out int end))
                return false;
            if (collect)
            {
                collisions = new WaWModelCollisionSurface[count];
                for (int row = start; row < end; row += 0x24)
                    collisions[(row - start) / 0x24] = new(WaWModelBounds.Read(_zone[row..]),
                        (int)Word(row + 24), Word(row + 28), Word(row + 32));
            }
        }
        if (Word(model + 0x94) != 0 && !Array(bones, 0x28, out boneInfo, out _) ||
            !PhysicsPresetPointer(model + 0xC4) ||
            !PackedOrGeometry(model + 0xC8, out var physics) || !PackedOrGeometry(model + 0xCC, out var collision) ||
            !PhysicsConstraintsPointer(model + 0xD0))
            return false;

        if (collect)
        {
            var lods = new List<WaWModelLod>();
            for (int i = 0; i < 4; i++)
            {
                int lod = model + 0x28 + i * 0x18;
                int count = HalfWord(lod + 4);
                int first = HalfWord(lod + 6);
                if (count != 0 && first + count <= surfaceData.Length)
                    lods.Add(new WaWModelLod(i, Single(lod), first, count)
                    {
                        PartBits = (Word(lod + 8), Word(lod + 12), Word(lod + 16), Word(lod + 20))
                    });
            }
            _models!.Model = new WaWModel((int)bones, (int)roots, boneNames, parents, bonePose, surfaceData, materialData, lods)
            {
                AssetName = Word(model) == Inline ? ReadModelString(nameIndex) : null,
                MaterialTableOffset = materialTable,
                LodRampType = _zone[model + 7], DeclaredLods = HalfWord(model + 0xB4),
                DeclaredSurfaces = _zone[model + 6], DeclaredCollisionSurfaces = Word(model + 0x8C),
                MemoryUsage = (int)Word(model + 0xBC), Flags = _zone[model + 0xC0], Bad = _zone[model + 0xC1] != 0,
                PhysicsPresetPointer = Word(model + 0xC4), ConstraintsPointer = Word(model + 0xD0),
                RotationOffset = rotations, TranslationOffset = translations, ClassificationOffset = classes,
                BoneInfoOffset = boneInfo, Contents = Word(model + 0x90), Radius = Single(model + 0x98),
                Bounds = WaWModelBounds.Read(_zone[(model + 0x9C)..]), CollisionLod = (short)HalfWord(model + 0xB6),
                CollisionSurfaces = System.Array.AsReadOnly(collisions), PhysicsGeometry = physics,
                CollisionGeometry = collision,
                AssetNamePointer = Word(model)
            };
        }
        return true;
    }

    private bool ModelArray(int field, uint count, int stride, int alignment, WaWModelBufferKind kind, out int offset)
    {
        offset = -1;
        uint pointer = Word(field);
        if (pointer != 0 && (long)count * stride > int.MaxValue)
            return FailedRead((long)count * stride);
        if (pointer != Inline)
        {
            if (_models != null && pointer is > 0 and < Insert)
            {
                offset = _models.Resolve(kind, pointer, (int)count);
                Streams?.CheckData(pointer, field, _block, kind.ToString(), (long)count * stride, alignment, offset >= 0);
            }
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
        if (_zone[surface + 1] == 0 && Word(surface + 0x30) == 1)
        {
            const WaWModelBufferKind kind = WaWModelBufferKind.SecondaryVertices;
            int bytes = (int)vertices * 0x10;
            if (secondaryVertices == Inline)
            {
                secondaryOffset = _file;
                if (!TakeBuffer(bytes, 16, out long start))
                    return false;
                _models?.Register(kind, start, secondaryOffset, (int)vertices, block: 6);
            }
            else if (secondaryVertices == Insert)
                return false;
            else if (secondaryVertices != 0 && _models != null)
            {
                secondaryOffset = _models.Resolve(kind, secondaryVertices, (int)vertices, block: 6);
                Streams?.CheckData(secondaryVertices, surface + 0x24, _block, "secondary vertices", bytes, 16,
                    resolved: secondaryOffset >= 0, block: 6);
            }
        }
        else if (!ModelArray(surface + 0x24, vertices, 0x10, 16, WaWModelBufferKind.SecondaryVertices, out secondaryOffset))
            return false;

        const int rigidListSize = 0x0C;
        uint rigidPointer = Word(surface + 0x34);
        uint rigidCount = Word(surface + 0x30);
        int rigidOffset = -1;
        IReadOnlyList<WaWRigidGroup> groups = [];
        if (rigidPointer == Inline)
        {
            int blockStart = (_block + 3) & ~3;
            if (!Array(rigidCount, rigidListSize, out rigidOffset, out int end))
                return false;
            _models?.Register(WaWModelBufferKind.Rigid, blockStart, rigidOffset, (int)rigidCount);
            var rows = _models == null ? null : new WaWRigidGroup[rigidCount];
            for (int rigid = rigidOffset; rigid < end; rigid += rigidListSize)
            {
                if (!SurfaceCollisionTree(rigid + 8, out var tree))
                    return false;
                if (rows != null)
                    rows[(rigid - rigidOffset) / rigidListSize] = new(HalfWord(rigid), HalfWord(rigid + 2),
                        HalfWord(rigid + 4), HalfWord(rigid + 6), Word(rigid + 8), tree);
            }
            if (rows is { Length: > 0 })
            {
                groups = System.Array.AsReadOnly(rows);
                _models!.RigidGroups[rigidOffset] = groups;
            }
        }
        else if (rigidPointer == Insert)
        {
            return false;
        }
        else if (rigidPointer != 0 && _models != null)
        {
            if (rigidCount <= int.MaxValue)
                rigidOffset = _models.Resolve(WaWModelBufferKind.Rigid, rigidPointer, (int)rigidCount);
            Streams?.CheckData(rigidPointer, surface + 0x34, _block, "rigid vertices",
                (long)rigidCount * rigidListSize, 4, rigidOffset >= 0);
            if (_models.RigidGroups.TryGetValue(rigidOffset, out var shared))
                groups = shared.Count == rigidCount ? shared : System.Array.AsReadOnly(shared.Take((int)rigidCount).ToArray());
        }

        uint triangles = HalfWord(surface + 4);
        if (!ModelArray(surface + 8, triangles, 6, 16, WaWModelBufferKind.Indices, out int indexOffset))
            return false;
        data = new WaWModelSurface((int)vertices, (int)triangles, positionOffset, indexOffset, secondaryOffset)
        {
            TileMode = _zone[surface], Flags = _zone[surface + 1], Word06 = HalfWord(surface + 6),
            RigidGroups = groups,
            Skin = new WaWModelSkin(blendOffset, one, two, three, four, rigidOffset, rigidPointer == 0 ? 0 : (int)rigidCount)
        };
        return true;
    }

    private bool SurfaceCollisionTree(int field, out WaWSurfaceTree? result)
    {
        result = null;
        if (Word(field) != Inline)
            return SharedModelData(field, 0x28, "collision tree", _models?.SurfaceTrees, out result);
        if (!Array(1, 0x28, out int tree, out _))
            return false;
        uint slot = WaWModelReadContext.Block4Pointer(_block - 0x28);
        uint nodes = Word(tree + 0x18), leaves = Word(tree + 0x20);
        int nodeOffset = -1, leafOffset = -1;
        if (Word(tree + 0x1C) != 0 && !Array(nodes, 16, out nodeOffset, out _, 16) ||
            Word(tree + 0x24) != 0 && !Array(leaves, 2, out leafOffset, out _, 2))
            return false;
        if (_models != null)
        {
            result = new(tree, ModelVector(tree), ModelVector(tree + 12), nodeOffset, nodeOffset < 0 ? 0 : (int)nodes,
                leafOffset, leafOffset < 0 ? 0 : (int)leaves);
            _models.SurfaceTrees[slot] = result;
        }
        return true;
    }

    private Vector3 ModelVector(int offset) => WaWGraphicsWorld.ReadVector(_zone[offset..]);

    private bool SharedModelData<T>(int field, int size, string kind, Dictionary<uint, T>? values, out T? value)
        where T : class
    {
        uint pointer = Word(field);
        value = null;
        if (pointer is 0 or Insert) return pointer == 0;
        values?.TryGetValue(pointer, out value);
        Streams?.CheckData(pointer, field, _block, kind, size, resolved: value != null);
        return true;
    }

    private bool PhysicsPresetPointer(int field)
    {
        using var fixup = AssetPointer(field, CoD5AssetTypePS3.physpreset, out uint pointer);
        return pointer < Insert || ReserveAlias(pointer) && PhysicsPreset();
    }

    private bool PhysicsPreset()
    {
        using var frame = Streams?.PushTemporary();
        if (!Take(0x30, out int preset))
            return false;
        uint namePointer = ReferenceWord(preset);
        int nameIndex = _strings.Count;
        if (!AssetName(CoD5AssetTypePS3.physpreset, namePointer) ||
            !PhysicsText(ReferenceWord(preset + 0x1C), out var sound))
            return false;

        if (_models != null)
            (_physicsAssets ??= []).Add(new WaWPhysicsPreset(preset, PhysicsText(namePointer, nameIndex),
                unchecked((int)Word(preset + 4)), Single(preset + 8), Single(preset + 0x0C),
                Single(preset + 0x10), Single(preset + 0x14), Single(preset + 0x18),
                sound, Single(preset + 0x20), Single(preset + 0x24),
                Word(preset + 0x28), Single(preset + 0x2C)));
        return true;
    }

    private bool PhysicsConstraintsPointer(int field)
    {
        using var fixup = AssetPointer(field, CoD5AssetTypePS3.physconstraints, out uint pointer);
        return pointer < Insert || ReserveAlias(pointer) && PhysicsConstraints();
    }

    private bool PhysicsConstraints()
    {
        using var frame = Streams?.PushTemporary();
        const int constraintSize = 0x98;
        const int constraintSlots = 16;
        int nameIndex = _strings.Count;
        if (!Take(8 + constraintSize * constraintSlots, out int header) ||
            !AssetName(CoD5AssetTypePS3.physconstraints, ReferenceWord(header)))
            return false;

        var slots = _models == null ? null : new WaWPhysicsConstraint[constraintSlots];
        if (!ReadConstraints(header + 8, constraintSlots, slots)) return false;
        if (slots != null)
            (_physicsAssets ??= []).Add(new WaWPhysicsConstraints(header, PhysicsText(Word(header), nameIndex),
                Word(header + 4), System.Array.AsReadOnly(slots)));
        return true;
    }

    private bool ReadConstraints(int row, int count, WaWPhysicsConstraint[]? slots)
    {
        for (int i = 0; i < count; i++, row += 0x98)
        {
            if (!PhysicsConstraintFields(row, out var first, out var second, out var material))
                return false;
            if (slots != null)
                slots[i] = new WaWPhysicsConstraint(row, HalfWord(row), unchecked((int)Word(row + 4)),
                    new WaWPhysicsEndpoint((int)Word(row + 8), HalfWord(row + 0x10), first) { TargetIndex = (int)Word(row + 0x0C) },
                    new WaWPhysicsEndpoint((int)Word(row + 0x18), HalfWord(row + 0x20), second) { TargetIndex = (int)Word(row + 0x1C) },
                    unchecked((int)Word(row + 0x60)), unchecked((int)Word(row + 0x64)),
                    material with { Pointer = Word(row + 0x8C) })
                {
                    AttachmentOffset = ModelVector(row + 0x28), FirstPosition = ModelVector(row + 0x34),
                    SecondPosition = ModelVector(row + 0x40), Direction = ModelVector(row + 0x4C),
                    Flags = Word(row + 0x58), Timeout = (int)Word(row + 0x5C),
                    Distance = Single(row + 0x68), Damping = Single(row + 0x6C), Power = Single(row + 0x70),
                    Scale = ModelVector(row + 0x74), SpinScale = Single(row + 0x80),
                    MinimumAngle = Single(row + 0x84), MaximumAngle = Single(row + 0x88),
                    Handle = (int)Word(row + 0x90), RopeIndex = (int)Word(row + 0x94)
                };
        }
        return true;
    }

    private bool PhysicsConstraintFields(int row, out WaWPhysicsText first, out WaWPhysicsText second,
        out WaWModelMaterial material)
    {
        second = default;
        material = default;
        return PhysicsText(ReferenceWord(row + 0x14), out first) &&
            PhysicsText(ReferenceWord(row + 0x24), out second) &&
            MaterialPointer(row + 0x8C, out material);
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

    private bool PackedOrGeometry(int field, out WaWGeometryList? result)
    {
        result = null;
        if (Word(field) != Inline)
            return SharedModelData(field, 0x14, "physics geometry", _models?.GeometryLists, out result);
        if (!Array(1, 0x14, out int header, out _))
            return false;
        uint slot = WaWModelReadContext.Block4Pointer(_block - 0x14);
        WaWGeometry[] entries = [];
        const int geometrySize = 0x44;
        if (Word(header + 4) != 0)
        {
            uint count = Word(header);
            if (!Array(count, geometrySize, out int list, out int end))
                return false;
            if (_models != null) entries = new WaWGeometry[count];
            for (int entry = list; entry < end; entry += geometrySize)
            {
                if (!PhysicsBrush(entry, out var brush))
                    return false;
                if (_models != null)
                    entries[(entry - list) / geometrySize] = new(Word(entry + 4), ModelVector(entry + 8),
                        ModelVector(entry + 20), ModelVector(entry + 32), ModelVector(entry + 44),
                        ModelVector(entry + 56), Word(entry), brush);
            }
        }
        if (_models != null)
        {
            result = new(header, ModelVector(header + 8), System.Array.AsReadOnly(entries));
            _models.GeometryLists[slot] = result;
        }
        return true;
    }

    private WaWBrushPlane BrushPlane(int offset) =>
        new(ModelVector(offset), Single(offset + 12), _zone[offset + 16], _zone[offset + 17]);

    private bool PhysicsBrush(int field, out WaWModelBrush? result)
    {
        result = null;
        if (Word(field) != Inline)
            return SharedModelData(field, 0x60, "physics brush", _models?.ModelBrushes, out result);
        if (!Array(1, 0x60, out int brush, out _))
            return false;
        uint slot = WaWModelReadContext.Block4Pointer(_block - 0x60);
        uint sides = Word(brush + 0x1C);
        WaWModelBrushSide[] records = [];
        if (Word(brush + 0x20) != 0)
        {
            const int sideSize = 0x0C;
            if (!Array(sides, sideSize, out int list, out int end))
                return false;
            if (_models != null) records = new WaWModelBrushSide[sides];
            // The wrapper can point back to the entire consecutive run of inline side planes.
            int planeStart = _file, planeBlock = _block;
            for (int side = list; side < end; side += sideSize)
            {
                if (!ModelArray(side, 1, 0x14, 4, WaWModelBufferKind.BrushPlanes, out int plane))
                    return false;
                if (_models != null)
                    records[(side - list) / sideSize] = new(Word(side), plane < 0 ? null : BrushPlane(plane),
                        Word(side + 4), (short)HalfWord(side + 8), _zone[side + 10]);
            }
            _models?.Register(WaWModelBufferKind.BrushPlanes, planeBlock, planeStart, (_file - planeStart) / 0x14);
        }
        int edges = -1;
        uint edgeCount = Word(brush + 0x50), vertexCount = Word(brush + 0x48);
        if (Word(brush + 0x30) != 0 && !Array(edgeCount, 1, out edges, out _, 1) ||
            !ModelArray(brush + 0x4C, vertexCount, 12, 4, WaWModelBufferKind.BrushVertices, out int vertices) ||
            !ModelArray(brush + 0x54, sides, 20, 4, WaWModelBufferKind.BrushPlanes, out int planes))
            return false;
        if (_models != null)
        {
            var points = vertices < 0 ? [] : new Vector3[vertexCount];
            for (int i = 0; i < points.Length; i++) points[i] = ModelVector(vertices + 12 * i);
            var equations = planes < 0 ? [] : new WaWBrushPlane[sides];
            for (int i = 0; i < equations.Length; i++) equations[i] = BrushPlane(planes + 20 * i);
            var axial = new WaWAxialBrushSide[6];
            for (int i = 0; i < axial.Length; i++)
                axial[i] = new((short)HalfWord(brush + 0x24 + 2 * i), (short)HalfWord(brush + 0x34 + 2 * i),
                    _zone[brush + 0x40 + i]);
            result = new(brush, new(ModelVector(brush), ModelVector(brush + 16)), Word(brush + 12),
                System.Array.AsReadOnly(axial), System.Array.AsReadOnly(records), System.Array.AsReadOnly(points),
                System.Array.AsReadOnly(equations), edges, edges < 0 ? 0 : (int)edgeCount);
            _models.ModelBrushes[slot] = result;
        }
        return true;
    }

    private bool PackedOrArray(int pointerField, uint count, int stride, int alignment)
    {
        uint pointer = Word(pointerField);
        if (pointer == Inline)
            return Array(count, stride, out _, out _, alignment);
        if (pointer is > 0 and < Insert)
            Streams?.CheckRange(pointer, pointerField, _block, (long)count * stride, alignment);
        return pointer != Insert;
    }

    private bool ImagePointer(int field) => ImagePointer(field, out _);

    private bool ImagePointer(int field, out WaWModelImage? image) => ImagePointer(field, out image, out _);

    private bool ImagePointer(int field, out WaWModelImage? image, out (uint Pointer, string? Text) name)
    {
        using var fixup = AssetPointer(field, CoD5AssetTypePS3.image, out uint pointer);
        image = null;
        name = default;
        if (pointer < Insert)
        {
            _models?.Images.TryGetValue(pointer, out image);
            _models?.ImageNames.TryGetValue(pointer, out name);
            return true;
        }

        int header = _file, nameIndex = _strings.Count;
        int aliasOffset = (_block + 3) & ~3;
        if (!ReserveAlias(pointer) || !Image(out image))
            return false;
        if (_models == null)
            return true;
        uint namePointer = Word(header + 0x30);
        name = (namePointer, image?.Name ?? (namePointer == Inline ? ReadModelString(nameIndex) : null));
        if (pointer == Insert)
        {
            uint address = WaWModelReadContext.Block4Pointer(aliasOffset);
            _models.ImageNames[address] = name;
            if (image != null)
                _models.Images[address] = image;
        }
        return true;
    }

    private bool LightDefinition(bool collect = false)
    {
        using var frame = Streams?.PushTemporary();
        if (!Take(0x10, out int header) || !AssetName(CoD5AssetTypePS3.lightdef, ReferenceWord(header)))
            return false;
        int nameIndex = _strings.Count;
        uint pointer = Word(header + 4);
        if (!ImagePointer(header + 4, out var image))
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
        if (!Take(0x18, out int header) || !AssetName(CoD5AssetTypePS3.font, ReferenceWord(header)) ||
            !MaterialPointer(header + 0x0C, out var material) ||
            !MaterialPointer(header + 0x10, out var glowMaterial))
            return false;

        const int glyphSize = 0x18;
        uint pointer = ReferenceWord(header + 0x14);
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
        using var frame = Streams?.PushTemporary();
        image = null;
        int firstString = _strings.Count;
        if (!Take(0x34, out int header) || !AssetName(CoD5AssetTypePS3.image, ReferenceWord(header + 0x30)))
            return false;

        bool streamed = _zone[header + 0x2B] != 0;
        if (Word(header + 0x2C) == 0 || (streamed && _models == null))
            return true;

        int mipCount = _zone[header + 5];
        if (mipCount == 0)
            return !streamed || UnknownStreamedImage(header);

        int format = _zone[header + 4] & 0x9F; // Strip the linear and unnormalized flags.
        int width = HalfWord(header + 0x0C);
        int height = HalfWord(header + 0x0E);
        int depth = HalfWord(header + 0x10);
        if (width == 0 || height == 0 || depth == 0)
            return streamed && UnknownStreamedImage(header);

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
            return streamed && UnknownStreamedImage(header);
        bool compressed = format is >= 0x86 and <= 0x88;

        bool cubemap = _zone[header + 7] != 0;
        var levels = _models == null ? null : new WaWImageMip[mipCount];
        long faceSize = 0;
        for (int mip = 0; mip < mipCount; mip++)
        {
            int columns = compressed ? (width + 3) / 4 : width;
            int rows = compressed ? (height + 3) / 4 : height;
            long levelSize = (long)columns * rows * depth * bytesPerUnit;
            if (levels != null)
                levels[mip] = new(width, height, depth, faceSize, levelSize);
            faceSize += levelSize;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            depth = Math.Max(1, depth / 2);
        }

        // Non-streaming blocks 5 and 6 read the packed payload. Alignment
        // applies to the size of a mip chain per face, with no block 4 allocation.
        long faceStride = (faceSize + 127) & ~127L;
        long size = faceStride * (cubemap ? 6 : 1);
        if (streamed && size > int.MaxValue)
            return UnknownStreamedImage(header);
        int payloadStart = _file;
        if (!streamed && !TakeBuffer(size, 128, _zone[header + 0x12] == 1 ? 5 : 6))
            return false;
        if (_models != null)
        {
            uint namePointer = Word(header + 0x30);
            string? name = namePointer == Inline && _strings.Count > firstString ? ReadModelString(firstString) : null;
            image = new WaWModelImage(name, namePointer, header, _file, format, Word(header + 0x14),
                cubemap, streamed, System.Array.AsReadOnly(levels!), (int)faceStride);
            _models.ImageRecords.Add(image);
            if (streamed)
                _models.AddStreamedImage(_zone[header + 0x12] == 1 ? 0 : 1, size, image);
            else
                image.FileOffset = payloadStart;
        }
        return true;
    }

    private bool UnknownStreamedImage(int header)
    {
        // Its bytes are delayed, so we can still read subsequent asset bodies.
        _models!.UnknownDescriptorOffset ??= header;
        return true;
    }

    private string ReadModelString(int index)
    {
        var text = _strings[index];
        return System.Text.Encoding.Latin1.GetString(_zone.Slice(text.FileOffset, text.Length));
    }
}
