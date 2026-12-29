using System.Buffers.Binary;
using System.Text;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>Counts serialized children at the current stream position. Shared pointers consume no file bytes.</summary>
internal sealed partial class InlineAssetReader(byte[] data, GameVersion game, bool pc, bool wii, bool collectPreviews = false)
{
    private const uint Inline = uint.MaxValue;
    private const uint Insert = Inline - 1;
    private int _cursor;
    private bool Mw2 => game == GameVersion.MW2;
    private bool Cod4 => game == GameVersion.CoD4;
    private bool WaWXbox => game == GameVersion.WaW && !pc && !wii;

    internal bool HasPackedTextures { get; private set; }
    internal bool HasLocalSamplers { get; private set; }
    internal bool HasLocalSettings { get; private set; }
    internal bool HasPackedConstants { get; private set; }
    internal bool HasPlacements { get; private set; }
    internal bool HasLocalConstants { get; private set; }

    internal bool TryRead(string type, int start, out string name, out int end)
    {
        name = "";
        PreviewImages = null;
        HasLocalImage = false;
        PreviewMaterials = null;
        PreviewTechniqueSet = null;
        PreviewEffect = null;
        PreviewImpact = null;
        _physics = null;
        _font = null;
        _packIndex = null;
        _destructible = null;
        HasLocalEmitters = false;
        HasPackedTextures = HasLocalSamplers = HasLocalSettings = false;
        HasPlacements = HasPackedConstants = HasLocalConstants = false;
        PreviewAnimation = null;
        PreviewMenuList = null;
        PreviewModel = null;
        PreviewWeapon = null;
        PreviewSound = null;
        PreviewDriver = null;
        PreviewCollision = null;
        PreviewEntities = null;
        PreviewCommon = null;
        PreviewLights = null;
        PreviewLightDefinition = null;
        HasPrimaryLights = false;
        PreviewWorld = null;
        PreviewNavigation = null;
        HasNavigationLinks = false;
        end = _cursor = start;
        try
        {
            if (WaWXbox && type is not ("menufile" or "sound")) return false;
            name = type switch
            {
                "sound" when game == GameVersion.WaW => WaWSound(),
                "impactfx" when game == GameVersion.WaW && wii => WiiImpactEffects(),
                "packindex" when game == GameVersion.WaW && wii => WiiPackIndex(),
                "physpreset" when game == GameVersion.WaW && (pc || wii) => PhysicsPreset(),
                "physconstraints" when game == GameVersion.WaW && wii => WiiConstraints(),
                "fx" when game == GameVersion.WaW && (pc || wii) => Effect(collectPreviews),
                "lightdef" when game == GameVersion.WaW && wii => WiiLight(),
                "font" when game == GameVersion.WaW && wii => WiiFont(),
                "destructibledef" when game == GameVersion.WaW && wii => WiiDestructible(),
                "snddriverglobals" when game == GameVersion.WaW && wii => WiiSoundDriver(),
                "xanim" when game == GameVersion.WaW && pc => WaWAnimation(),
                "weapon" when game == GameVersion.WaW && (pc || wii) => WaWWeapon(),
                "menufile" => Mw2 ? PcMenuList() : MenuList(),
                "stringtable" => StringTable(),
                "sndcurve" when Mw2 => Name(Take(136)),
                "techset" => TechniqueSet(),
                "material" => Material(),
                "image" when pc || wii => Image(standalone: true),
                "com_map" when game == GameVersion.WaW => CommonWorld(),
                "col_map_sp" or "col_map_mp" when game == GameVersion.WaW && (pc || wii) => CollisionWorld(),
                "map_ents" when game == GameVersion.WaW && (pc || wii) => MapEntities(),
                "game_map_sp" or "game_map_mp" when game == GameVersion.WaW && (pc || wii) => GameWorld(),
                "gfx_map" when game == GameVersion.WaW && (pc || wii) => GraphicsWorld(),
                "xmodel" when game == GameVersion.WaW && (pc || wii) => Model(preview: collectPreviews),
                _ => ""
            };
            if (_cursor == start) return false;
            bool sharedName = game == GameVersion.WaW && (pc || wii) &&
                type is ("game_map_sp" or "game_map_mp" or "col_map_sp" or "col_map_mp" or "map_ents") ||
                type is "material" or "techset" ||
                wii && type is ("xmodel" or "physpreset" or "physconstraints" or "fx" or "weapon" or "lightdef" or "sound" or "impactfx");
            bool emptyImpactName = wii && type == "impactfx" && Word(start) == Inline;
            if (name.Length == 0 && !emptyImpactName && (!sharedName || !IsSharedPointer(Word(start)))) return false;
            end = _cursor;
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Unsupported or malformed inline asset.");
    }

    internal WaWNativeBlock? Block { get; init; }
    private uint Pointer(int field, string kind, bool asset = false) => Block?.Pointer(field, kind, asset, _cursor) ?? Word(field);
    private string ReadText(int field) => Text(Block?.Pointer(field, "string") ?? Word(field));
    // Record only known name fields while consuming the native stream. For a
    // packed string the completed block walk resolves the original allocation.
    private void RecordName(CoD5AssetTypePS3 type, uint pointer, string? text, bool lookup = false)
    {
        if (Block?.CollectNames != true || pointer == 0) return;
        int length = text?.Length ?? 0;
        Block.NamedAsset(type, new(pointer, pointer == Inline ? _cursor - length - 1 : -1, length), lookup);
    }

    private int Temporary(int size) => Take(size, alignment: 0);

    private int Take(long count, int stride = 1, int alignment = 4, string? kind = null, bool collision = false)
    {
        int start = _cursor;
        Require(count >= 0 && count <= (data.Length - start) / stride);
        _cursor += (int)count * stride;
        if (alignment != 0 && _cursor != start && Block != null)
        {
            if (collision) Block.AllocateCollision(start, _cursor - start, alignment, kind, stride);
            else Block.Allocate(start, _cursor - start, alignment, kind, stride);
        }
        return start;
    }

    private uint Word(int p) => FastFileConstants.ReadUInt32(data, p, pc);
    private ushort Half(int p) => pc ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p))
        : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p));

    private bool IsSharedPointer(uint pointer) =>
        (pointer >> 28) == (Mw2 ? 3u : 8u) && (pointer & 0x0FFFFFFF) != 0;

    private string? TextField(int field, out WaWMenuText source)
    {
        uint pointer = Pointer(field, "string");
        Require(pointer is 0 or Inline || IsSharedPointer(pointer));
        int offset = _cursor;
        string? text = pointer == Inline ? Text(pointer) : null;
        source = new(pointer, text == null ? -1 : offset, text?.Length ?? 0);
        return text;
    }

    private string Text(uint pointer)
    {
        if (pointer != Inline) return "";
        int end = Array.IndexOf(data, (byte)0, _cursor);
        Require(end >= _cursor);
        int start = _cursor;
        _cursor = end + 1;
        Block?.String(start, _cursor - start);
        return Encoding.Latin1.GetString(data, start, end - start);
    }

    internal bool TryReadSharedRawFile(int start, out int end)
    {
        end = start;
        if (!(pc || wii) || game != GameVersion.WaW || start > data.Length - 13 ||
            !IsSharedPointer(Word(start)) || Word(start + 8) != Inline) return false;
        uint size = Word(start + 4);
        if (size > data.Length - start - 13 || data[start + 12 + (int)size] != 0) return false;
        end = start + 13 + (int)size;
        return true;
    }

    internal bool TryReadLocalize(int start, out string name, out int end)
    {
        name = "";
        end = start;
        if (start > data.Length - 8) return false;
        uint value = Word(start), key = Word(start + 4);
        if (!pc && !wii && (value != Inline || key != Inline)) return false;
        if ((value != Inline && !IsSharedPointer(value)) || (key != Inline && !IsSharedPointer(key)))
            return false;
        int text = start + 8;
        if (value == Inline)
        {
            int terminator = Array.IndexOf(data, (byte)0, text);
            if (terminator < 0) return false;
            text = terminator + 1;
        }
        end = text;
        if (key != Inline) return true;
        int keyEnd = Array.IndexOf(data, (byte)0, text);
        if (keyEnd <= text) return false;
        name = Encoding.Latin1.GetString(data, text, keyEnd - text);
        end = keyEnd + 1;
        return true;
    }

    private string Name(int header, bool allowShared = false)
    {
        if (allowShared && IsSharedPointer(Word(header)))
        {
            Block?.Pointer(header, "string");
            return "";
        }
        string name = ReadText(header);
        Require(name.Length != 0);
        return name;
    }

    private string PcMenuList()
    {
        var context = new Iw4.ZoneReadContext(data, _cursor, pc: true);
        var list = Iw4.MenufileReader.Read(ref context);
        context.ResolveQueued();
        _cursor = context.Position;
        return list.GetDisplayName ?? "";
    }

    private string StringTable()
    {
        int h = Take(16);
        string name = Name(h);
        uint columns = Word(h + 4), rows = Word(h + 8);
        Require(columns <= int.MaxValue && rows <= int.MaxValue && Word(h + 12) == Inline);
        int stride = Mw2 ? 8 : 4;
        int cells = Take((long)columns * rows, stride);
        int end = _cursor;
        for (int p = cells; p < end; p += stride) Text(Word(p));
        return name;
    }

    internal bool HasPrimaryLights { get; private set; }
    private WaWCommonWorld? PreviewCommon { get; set; }
    private IReadOnlyList<WaWPrimaryLight>? PreviewLights { get; set; }
    private WaWLightDefinition? PreviewLightDefinition { get; set; }
    private readonly Dictionary<int, string> _lightNames = [];

    private string CommonWorld()
    {
        int h = Temporary(0x40);
        string name = Name(h);
        int lights = CountedArray(h + 8, 0x48);
        int lightsEnd = _cursor;
        var records = collectPreviews ? new WaWPrimaryLight[(lightsEnd - lights) / 0x48] : [];
        int firstName = ((name.Length + 4) & ~3) + lightsEnd - lights;
        for (int light = lights; light < lightsEnd; light += 0x48)
        {
            uint pointer = Pointer(light + 0x44, "string");
            Require(pointer is 0 or Inline || IsSharedPointer(pointer));
            int relative = firstName + (_cursor - lightsEnd);
            string definition = Text(pointer);
            RecordName(CoD5AssetTypePS3.lightdef, pointer, definition, lookup: true);
            if (wii && definition.Length != 0) _lightNames.TryAdd(relative, definition);
            if (data[light] is >= 1 and <= 3) HasPrimaryLights = true;
            if (!collectPreviews) continue;
            int index = (light - lights) / 0x48;
            records[index] = WaWPrimaryLight.Read(data.AsSpan(light), light, index,
                definition.Length == 0 ? null : definition, pc);
        }
        int water = CountedArray(h + 0x20, 8);
        var cells = collectPreviews ? new WaWWaterCell[Word(h + 0x20)] : [];
        for (int i = 0; i < cells.Length; i++)
        {
            int cell = water + i * 8;
            cells[i] = new((short)Half(cell), (sbyte)data[cell + 2], data[cell + 3], Word(cell + 4));
        }
        int grid = CountedArray(h + 0x38, 12);
        int gridEnd = _cursor;
        var burnable = collectPreviews ? new WaWBurnableCell[Word(h + 0x38)] : [];
        for (int entry = grid; entry < gridEnd; entry += 12)
        {
            uint samples = Word(entry + 8);
            Require(samples is 0 or Inline);
            int start = samples == 0 ? -1 : Take(32);
            if (collectPreviews)
                burnable[(entry - grid) / 12] = new((int)Word(entry), (int)Word(entry + 4), samples,
                    start < 0 ? default : data.AsMemory(start, 32));
        }
        if (collectPreviews)
        {
            WaWGridBounds Bounds(int p) => new((int)Word(p), (int)Word(p + 4), (int)Word(p + 8), (int)Word(p + 12));
            PreviewLights = Array.AsReadOnly(records);
            PreviewCommon = new(Word(h + 4) != 0, Word(h + 8), Bounds(h + 0x10), Word(h + 0x20),
                Array.AsReadOnly(cells), Bounds(h + 0x28), Word(h + 0x38), Array.AsReadOnly(burnable));
        }
        return name;
    }

    private int CountedArray(int field, int stride)
    {
        uint count = Word(field);
        Require(Word(field + 4) == (count == 0 ? 0 : Inline));
        return Take(count, stride);
    }

    private string TechniqueSet()
    {
        int size = Cod4 ? 0x74 : Mw2 ? 0xCC : wii ? 0xD8 : 0xF8;
        int h = Temporary(size);
        Require(Word(h) == Inline || IsSharedPointer(Word(h)));
        string name = ReadText(h);
        RecordName(CoD5AssetTypePS3.techset, Word(h), name);
        Require(name.Length > 0 || Word(h) != Inline);
        // The final Wii word is runtime state. It is outside the technique pointer array.
        int end = h + size - (wii ? 4 : 0);
        int first = h + (wii ? 8 : 12);
        var slots = CollectGraphics ? new WaWTechnique[(end - first) / 4] : null;
        var names = CollectGraphics ? new List<WaWTechSetString>() : null;
        for (int field = first; field < end; field += 4)
        {
            uint pointer = Pointer(field, "technique");
            if (pointer != Inline)
            {
                Require(pointer == 0 || IsSharedPointer(pointer));
                if (slots != null) slots[(field - first) / 4] = new(pointer, null, 0, [], -1, -1, -1);
                continue;
            }
            int technique = Take(8, kind: "technique");
            int count = Half(technique + 6);
            Require(count != 0 && (Word(technique) == Inline || IsSharedPointer(Word(technique))));
            int stride = Cod4 ? 84 : wii ? 28 : 20;
            int passes = Take(count, stride);
            var details = slots == null ? null : new WaWTechSetPass[count];
            for (int j = 0; j < count; j++)
            {
                var pass = Pass(passes + j * stride);
                if (details == null) continue;
                details[j] = pass;
                if (pass.VertexShaderName is { } vs) names!.Add(vs);
                if (pass.PixelShaderName is { } ps) names!.Add(ps);
            }
            var label = TechniqueText(technique);
            if (slots != null)
                slots[(field - first) / 4] = new(pointer, label, Half(technique + 4), Array.AsReadOnly(details!),
                    technique, _cursor, -1) { NamePointer = Word(technique) };
        }
        if (slots != null)
            PreviewTechniqueSet = new(Word(h) == Inline ? new WaWTechSetString(h + size, -1, name.Length) : null,
                data[h + 4], Array.AsReadOnly(slots), names!.AsReadOnly(), h, _cursor, -1)
                { NamePointer = Word(h), NativePlatform = pc ? Platform.PC : Platform.Wii };
        return name;
    }

    private WaWTechSetString? TechniqueText(int field)
    {
        uint pointer = Block?.Pointer(field, "string") ?? Word(field);
        int offset = _cursor;
        string name = Text(pointer);
        return pointer == Inline ? new(offset, -1, name.Length) : null;
    }

    private WaWTechSetPass Pass(int p)
    {
        if (wii)
        {
            uint resource = Pointer(p + 8, "resource", asset: true);
            var name = resource >= Insert ? TechniqueText(Take(8, kind: "resource")) : null;
            return new(p, 0, 0, null, 0, null, 0)
                { WiiResourceName = name, WiiResourcePointer = resource, BlockOffset = -1 };
        }
        if (Pointer(p, "declaration") == Inline)
        {
            int decl = Take(Cod4 ? 64 : Mw2 ? 100 : 104, kind: "declaration");
            if (Mw2) Text(Word(decl));
        }
        // Xbox 360 CoD4 stores a shader per vertex format followed by the pixel shader.
        WaWTechSetString? vertex = null, pixel = null;
        int counts = p + (Cod4 ? 72 : 12);
        for (int field = p + 4; field < counts; field += 4)
        {
            string shaderType = field == p + 4 ? "vertex shader" : "pixel shader";
            if (Pointer(field, shaderType) < Insert) continue;
            int shader = Take(16, kind: shaderType);
            var shaderName = TechniqueText(shader);
            if (field == p + 4) vertex = shaderName;
            else pixel = shaderName;
            if (Cod4)
            {
                if (Word(shader + 4) == Inline) Take(Half(shader + 12));
                if (Word(shader + 8) == Inline) Take(Half(shader + 14));
            }
            else if (Pointer(shader + 8, "program") == Inline)
                Take(Half(shader + 12), 4, kind: "program");
        }
        int n = data[counts] + data[counts + 1] + data[counts + 2];
        uint arguments = Pointer(counts + (Cod4 ? 8 : 4), "arguments");
        var pass = CollectGraphics ? new WaWTechSetPass(p, Word(p), Word(p + 4), vertex, Word(p + 8), pixel, n)
        {
            PerPrimitiveCount = data[counts], PerObjectCount = data[counts + 1], StableCount = data[counts + 2],
            CustomSamplerFlags = data[counts + 3], ArgumentPointer = arguments, BlockOffset = -1
        } : default;
        if (arguments != Inline) return pass;
        int args = Take(n, 8, kind: "arguments");
        for (int j = 0; j < n; j++)
        {
            int arg = args + j * 8;
            if (Half(arg) is 1 or 7 && Pointer(arg + 4, "literal") == Inline) Take(16, kind: "literal");
        }
        return pass;
    }

    private WaWTechSet? PreviewTechniqueSet { get; set; }

    private List<WaWPhysicsAsset>? _physics;
    private WaWFont? _font;
    private WaWPackIndex? _packIndex;

    internal bool HasPreview => _destructible != null || _physics != null || _font != null || _packIndex != null ||
        PreviewEffect != null || PreviewImpact != null || PreviewTechniqueSet != null || PreviewImages != null || PreviewMaterials != null ||
        PreviewModel != null || PreviewSound != null || PreviewWeapon != null || PreviewDriver != null ||
        PreviewNavigation != null || PreviewWorld != null || PreviewCollision != null || PreviewEntities != null ||
        PreviewCommon != null || PreviewLightDefinition != null || PreviewMenuList != null;

    internal WaWAssetRange WithPreview(WaWAssetRange range, string type)
    {
        var weapon = type == "weapon" ? PreviewWeapon : null;
        var material = type == "material" ? PreviewMaterials?.FirstOrDefault() : null;
        return range with
        {
            MenuList = type == "menufile" ? PreviewMenuList : null,
            Destructible = _destructible, PhysicsAssets = _physics?.AsReadOnly(), Font = _font, PackIndex = _packIndex,
            Effect = PreviewEffect, ImpactEffects = PreviewImpact,
            TechniqueSet = type == "techset" ? PreviewTechniqueSet : null,
            Images = PreviewImages?.AsReadOnly(), MaterialDetails = PreviewMaterials?.AsReadOnly(),
            Image = type == "image" ? PreviewImages?.FirstOrDefault() : null,
            Material = material == null ? null : BindMaterial(Inline, material),
            Model = type == "xmodel" ? PreviewModel : null,
            Sound = type == "sound" ? PreviewSound : null, SoundDriverGlobals = PreviewDriver,
            InlineWeaponPlatform = weapon == null ? null : pc ? Platform.PC : Platform.Wii,
            WeaponPreview = weapon, WeaponDisplayName = weapon?.FieldNames.GetValueOrDefault(4),
            UnresolvedNamePointer = string.IsNullOrEmpty(range.Name) && type is "sound" or "weapon" ? Word(range.StartOffset) : null,
            Navigation = PreviewNavigation, CommonWorld = PreviewCommon, PrimaryLights = PreviewLights,
            LightDefinition = type == "lightdef" ? PreviewLightDefinition : null,
            MapEntities = PreviewEntities, GraphicsWorld = PreviewWorld, CollisionMap = PreviewCollision
        };
    }

    private List<WaWModelImage>? PreviewImages { get; set; }
    private List<WaWMaterialDetails>? PreviewMaterials { get; set; }
    private bool CollectGraphics => collectPreviews && game == GameVersion.WaW && (pc || wii);

    private readonly Dictionary<uint, WaWTechSet> _techniqueSlots = [];
    private readonly Dictionary<uint, WaWModelMaterial> _materialSlots = [];
    internal ILookup<int, uint>? MaterialAliases { get; set; }
    private readonly Dictionary<uint, WaWModelImage> _imageSlots = [];

    internal void RememberSlot(uint pointer, WaWAssetRange range)
    {
        if (range.Model is { } model) ModelSlots[pointer] = model;
        if (range.Effect != null) _effectSlots[pointer] = (range.Name, range.StartOffset);
        if (range.TechniqueSet is { } set) _techniqueSlots[pointer] = set;
        if (range.Material is { } material) _materialSlots[pointer] = material;
        if (range.Image is { } image) _imageSlots[pointer] = image;
    }

    private static WaWModelMaterial BindMaterial(uint pointer, WaWMaterialDetails details)
    {
        var textures = details.Textures.Entries;
        var color = textures.FirstOrDefault(t => t.NameHash == 0xA0AB1041).Image;
        return new(pointer, details.Name, color) { Details = details, PreviewImage = textures.Count == 1 ? textures[0].Image : null };
    }

    private WaWModelMaterial MaterialBinding(uint pointer)
    {
        if (pointer < Insert)
            return _materialSlots.TryGetValue(pointer, out var linked) ? linked with { Pointer = pointer } : new(pointer, null);
        string name = Material();
        return CollectGraphics ? BindMaterial(pointer, PreviewMaterials![^1]) : new(pointer, name);
    }

    private string Material()
    {
        int header = Temporary(Cod4 ? 0x48 : game == GameVersion.WaW && pc ? 0x70 : 0x60);
        int pointers = _cursor - 16;
        int counts = pointers - (Mw2 ? 8 : Cod4 ? 6 : 5);
        Require(Word(header) == Inline || IsSharedPointer(Word(header)));
        string name = ReadText(header);
        RecordName(CoD5AssetTypePS3.material, Word(header), name);
        if (WaWXbox)
        {
            Require(!data.AsSpan(header + 4, 0x5C).ContainsAnyExcept((byte)0));
            return name;
        }
        for (int i = 0; i < 3; i++)
            Require((data[counts + i] == 0) == (Word(pointers + 4 + 4 * i) == 0));
        uint setPointer = Pointer(pointers, "techset", asset: true);
        string? technique = setPointer >= Insert ? TechniqueSet() : null;
        var set = setPointer >= Insert ? PreviewTechniqueSet : _techniqueSlots.GetValueOrDefault(setPointer);
        if (set?.Name is { } label) technique = Encoding.Latin1.GetString(data, label.FileOffset, label.Length);
        bool local = game == GameVersion.WaW && (pc || wii) && name.Length > 0 && name[0] != ',';
        var textures = CollectGraphics && Word(pointers + 4) == Inline ? new WaWMaterialTexture[data[counts]] : null;
        if (Pointer(pointers + 4, "textures") == Inline)
        {
            int stride = Mw2 || Cod4 ? 12 : 16;
            int list = Take(data[counts], stride, kind: "textures");
            int end = _cursor;
            for (int p = list; p < end; p += stride)
            {
                Require(data[p + 7] != 11); // Water uses a separate simulation structure.
                if (local && WaWFixedRenderingEdit.ValidSampler(new(data[p + 6]))) HasLocalSamplers = true;
                uint resource = Pointer(p + stride - 4, "image", asset: true);
                string? imageName = resource >= Insert ? Image() : null;
                if (textures != null)
                {
                    var image = imageName == null ? _imageSlots.GetValueOrDefault(resource) : PreviewImages![^1];
                    textures[(p - list) / stride] = new(Word(p), data[p + 4], data[p + 5], data[p + 6],
                        data[p + 7], data[p + 8], resource, image?.Name, image)
                    {
                        NativePlatform = pc ? Platform.PC : Platform.Wii, SamplerOffset = p + 6
                    };
                }
            }
        }
        int constants = Pointer(pointers + 8, "constants") == Inline ? Take(data[counts + 1], 32, 16, "constants") : -1;
        int states = Pointer(pointers + 12, "states") == Inline ? Take(data[counts + 2], 8, kind: "states") : -1;
        if (game == GameVersion.WaW && (pc || wii))
        {
            HasPackedTextures |= Word(pointers + 4) is not (0 or Inline);
            HasLocalSettings |= local && states >= 0 &&
                WaWFixedRenderingEdit.ValidSettings(data[header + 5], data[header + 6], data[header + 7]);
            HasPackedConstants |= Word(pointers + 8) is not (0 or Inline);
            if (constants >= 0 && local)
                for (int i = 0; i < data[counts + 1] && !HasLocalConstants; i++)
                    HasLocalConstants = WaWMaterialConstant.IsFinite(WaWMaterialConstant.ReadValue(data, constants + 32 * i + 16, pc));
        }
        if (CollectGraphics)
        {
            var values = new WaWMaterialConstant[constants < 0 ? 0 : data[counts + 1]];
            for (int i = 0; i < values.Length; i++)
            {
                int p = constants + i * 32;
                values[i] = new(Word(p), Encoding.Latin1.GetString(data, p + 4, 12).Split('\0')[0],
                    WaWMaterialConstant.ReadValue(data, p + 16, pc)) { ValueOffset = p + 16 };
            }
            var words = new WaWMaterialState[states < 0 ? 0 : data[counts + 2]];
            for (int i = 0; i < words.Length; i++)
                words[i] = new(0, new WaWMaterialStateWords(Word(states + i * 8), Word(states + i * 8 + 4)));
            var draw = data.AsSpan(header + 8);
            int indices = header + (pc ? 0x20 : 0x18);
            var settings = new WaWMaterialSettings(data[header + 4], data[header + 5], data[header + 6], data[header + 7],
                pc ? BinaryPrimitives.ReadUInt64LittleEndian(draw) : BinaryPrimitives.ReadUInt64BigEndian(draw),
                Word(header + 16), Word(header + 20), (WaWMaterialFlags)data[counts + 3], (WaWCameraRegion)data[counts + 4],
                Array.AsReadOnly(data.AsSpan(indices, counts - indices).ToArray()));
            (PreviewMaterials ??= []).Add(new(header, _cursor, Word(header), name, setPointer, set,
                new(Word(pointers + 4), data[counts], Array.AsReadOnly(textures ?? [])),
                new(Word(pointers + 8), data[counts + 1], Array.AsReadOnly(values)),
                new(Word(pointers + 12), data[counts + 2], Array.AsReadOnly(words)), settings)
                { NativePlatform = pc ? Platform.PC : Platform.Wii, TechniqueSetName = technique });
            if (MaterialAliases != null)
                foreach (uint address in MaterialAliases[header])
                    _materialSlots[address] = BindMaterial(address, PreviewMaterials[^1]);
        }
        return name;
    }

    internal bool HasLocalImage { get; private set; }

    private string Image(bool standalone = false)
    {
        if (Cod4)
        {
            // Xbox 360 streamed 2D image and its load definition.
            int image = Take(0x28);
            Require(Word(image) == 3 && Word(image + 4) == Insert && Word(image + 24) == Inline);
            string imageName = Text(Word(image + 36));
            int loadDefinition = Take(0x44);
            Require(Word(loadDefinition + 12) == Inline);
            return imageName;
        }
        int h = Temporary(wii ? 0x54 : Mw2 ? 0x20 : 0x24);
        int nameField = _cursor - 4;
        string name = ReadText(nameField);
        RecordName(CoD5AssetTypePS3.image, Word(nameField), name);
        int payload = _cursor;
        if (wii)
        {
            Block?.InlineOnly(h + 0x44);
            Block?.InlineOnly(h + 0x10);
            if (Word(h + 0x44) == Inline) Take(Word(h + 0x38), alignment: 0);
            if (Word(h + 0x10) == Inline) Take(28);
        }
        else if (Pointer(h + (Mw2 ? 0 : 4), "load definition", asset: true) >= Insert)
        {
            int load = Temporary(16);
            Take(Word(load + 12), alignment: 0);
        }
        if (CollectGraphics || game == GameVersion.WaW && (pc || wii) && standalone)
        {
            var image = WaWModelImage.ReadNative(data, h, payload, _cursor, name, pc);
            HasLocalImage = image.CanReplace(data);
            if (CollectGraphics) (PreviewImages ??= []).Add(image);
        }
        return name;
    }

    private string WiiSoundDriver()
    {
        int header = Temporary(WaWSoundDriverGlobals.HeaderSize);
        var settings = WaWSoundDriverGlobals.Read(data, header, out _);
        Require(settings != null);
        if (collectPreviews) PreviewDriver = settings;
        return Name(header);
    }

    internal WaWXAnim? PreviewAnimation { get; private set; }

    private string WaWAnimation()
    {
        int h = Temporary(0x58);
        string name = Name(h);
        int width = Half(h + 14) > 255 ? 2 : 1;
        int Stream(int field, uint count, int stride)
        {
            uint pointer = Word(h + field);
            Require(pointer == 0 || pointer == Inline);
            return pointer == Inline ? Take(count, stride, Math.Min(stride, 4)) : -1;
        }
        byte boneCount = data[h + 0x1B], notifyCount = data[h + 0x1C];
        int bones = Stream(0x30, boneCount, 2);
        int notifies = Stream(0x50, notifyCount, 8);
        WaWXAnimRootStream move = default, turn = default;
        Require(Word(h + 0x54) is 0 or Inline);
        if (Word(h + 0x54) == Inline)
        {
            int delta = Take(8);
            Require(Word(delta) is 0 or Inline && Word(delta + 4) is 0 or Inline);
            if (Word(delta) != 0)
            {
                int translation = Take(4);
                int count = Half(translation);
                if (count == 0)
                {
                    int value = Take(12);
                    move = new(value, 0, value, 1, 4);
                }
                else
                {
                    int frames = Take(28);
                    int keys = Take(count + 1, width, 1);
                    int stride = data[translation + 2] == 0 ? 2 : 1;
                    Block?.InlineOnly(frames + 24);
                    int values = Word(frames + 24) != 0 ? Take(count + 1, 3 * stride, stride == 2 ? 4 : 1) : -1;
                    move = new(frames, keys, values, count + 1, stride);
                }
            }
            if (Word(delta + 4) != 0)
            {
                int count = Half(Take(4));
                int frames = Take(4);
                if (count == 0) turn = new(frames, 0, frames, 1, 4);
                else
                {
                    int keys = Take(count + 1, width, 1);
                    Block?.InlineOnly(frames);
                    int values = Word(frames) != 0 ? Take(count + 1, 4) : -1;
                    turn = new(frames, keys, values, count + 1, 4);
                }
            }
        }
        var streams = new WaWXAnimStreams(h, Stream(0x34, Half(h + 4), 1),
            Stream(0x38, Half(h + 6), 2), Stream(0x3C, Half(h + 8), 4),
            Stream(0x40, Word(h + 0x20), 2), Stream(0x44, Half(h + 10), 1),
            Stream(0x48, Half(h + 12), 4), Stream(0x4C, Word(h + 0x24), width), move, turn, Pc: true);
        if (collectPreviews)
        {
            float Scalar(int p) => BitConverter.UInt32BitsToSingle(Word(p));
            var tracks = new WaWXAnimBone[bones < 0 ? 0 : boneCount];
            for (int i = 0; i < tracks.Length; i++) tracks[i] = new(Half(bones + i * 2));
            var events = new WaWXAnimNotify[notifies < 0 ? 0 : notifyCount];
            for (int i = 0; i < events.Length; i++)
                events[i] = new(Half(notifies + i * 8), Scalar(notifies + i * 8 + 4));
            PreviewAnimation = new(Half(h + 14), Scalar(h + 0x28), data[h + 16] != 0, data[h + 17] != 0,
                boneCount, notifyCount, Array.AsReadOnly(tracks), Array.AsReadOnly(events))
            {
                Streams = streams, Frequency = Scalar(h + 0x2C), AssetType = data[h + 0x1D],
                EmptyMotionStreams = boneCount == 0 && WaWXAnim.NoMotionSamples(data.AsSpan(h, 0x58), streams),
                UsesBindTranslationOffsets = data[h + 0x1D] == 2,
                TrackGroupCounts = Array.AsReadOnly(data.AsSpan(h + 0x12, 9).ToArray())
            };
        }
        return name;
    }

    private void Aliases(int start, int count)
    {
        for (int i = 0; i < count; i++)
            Alias(start + i * 4);
    }

    private readonly Dictionary<uint, WaWMenuText> _aliasNames = [];

    private WaWMenuText Alias(int field)
    {
        uint pointer = Pointer(field, "alias");
        Require(pointer != Insert);
        if (pointer != Inline)
        {
            if (pointer != 0 && _aliasNames.TryGetValue(pointer, out var shared))
            {
                Block?.NamedAsset(CoD5AssetTypePS3.sound, shared, lookup: true);
                Block?.RememberWeaponText(field, pointer, shared);
            }
            return new(pointer, -1, 0);
        }
        int offset = Take(4, kind: "alias");
        int address = (Block?.Cursor ?? 0) - 4;
        string text = ReadText(offset);
        var source = new WaWMenuText(Word(offset), Word(offset) == Inline ? offset + 4 : -1, text.Length);
        if (Block != null && (Block.CollectNames || Block.SharedArrays != null))
        {
            uint wrapper = WaWModelReadContext.Block4Pointer(address);
            _aliasNames[wrapper] = source;
            Block.RememberWeaponText(field, wrapper, source);
            Block.NamedAsset(CoD5AssetTypePS3.sound, source, lookup: true);
        }
        return source;
    }

    // Counts are in records. Runtime buffers and packed aliases never advance the file cursor.
    private int InlineArray(int field, long count, int stride, bool shared = false, int alignment = 4, string? kind = null, bool collision = false)
    {
        uint pointer = Word(field);
        if (kind != null) Block?.ArrayPointer(field, kind, count, stride);
        else if (shared) Block?.InlineOnly(field);
        if (pointer == Inline) return Take(count, stride, alignment, kind, collision);
        Require(pointer == 0 && count == 0 || shared && IsSharedPointer(pointer));
        return -1;
    }

    private WaWPhysicsText PhysicsText(int offset)
    {
        uint pointer = Pointer(offset, "string");
        return new(pointer, pointer == Inline ? Text(pointer) : null);
    }

    private void ConstraintRows(int first, int end, WaWPhysicsConstraint[]? slots = null)
    {
        for (int row = first; row >= 0 && row < end; row += 0x98)
        {
            var a = PhysicsText(row + 0x14);
            var b = PhysicsText(row + 0x24);
            var material = MaterialBinding(Pointer(row + 0x8C, "material", asset: true));
            if (slots != null)
                slots[(row - first) / 0x98] = new WaWNativeFields(data, pc).Constraint(row, a, b, material);
        }
    }

    // Keep the preview's objects so weapons, effects and placements see the same
    // skeleton as the XModel browser. Publish aliases only after a complete allocation walk.
    private readonly List<(int Header, int Table, WaWModel Model, WaWModelSurface[] Surfaces)> _modelArrays = [];

    internal void ResolveMeshArrays(IReadOnlyDictionary<int, int> shared)
    {
        if (shared.Count == 0) return;
        foreach (var (table, draws) in _worldArrays)
            for (int i = 0; i < draws.Length; i++)
                draws[i] = ResolveWiiDraw(table + i * WiiWorldSurfaceSize + 16, draws[i], shared);

        foreach (var (header, table, model, surfaces) in _modelArrays)
        {
            model.BoneNameOffset = shared.GetValueOrDefault(header + 8, model.BoneNameOffset);
            model.ParentOffset = shared.GetValueOrDefault(header + 12, model.ParentOffset);
            model.ClassificationOffset = shared.GetValueOrDefault(header + 24, model.ClassificationOffset);
            model.BonePoseOffset = shared.GetValueOrDefault(header + 28, model.BonePoseOffset);
            for (int j = 0; j < surfaces.Length; j++)
            {
                int s = table + j * (wii ? 0x4C : 0x40);
                int shift = wii ? 0 : 4;
                var surface = surfaces[j];
                int positions = pc ? shared.GetValueOrDefault(s + 28, surface.PositionOffset) : surface.PositionOffset;
                surfaces[j] = surface with
                {
                    IndexOffset = shared.GetValueOrDefault(s + 8 + shift, surface.IndexOffset),
                    PositionOffset = positions,
                    SecondaryVertexOffset = pc && positions >= 0 ? positions + 16 : surface.SecondaryVertexOffset,
                    WiiDraw = wii ? ResolveWiiDraw(s, surface.WiiDraw, shared) : null,
                    Skin = surface.Skin is { } skin ? skin with
                    {
                        BlendOffset = shared.GetValueOrDefault(s + 20 + shift, skin.BlendOffset),
                        RigidOffset = shared.GetValueOrDefault(s + 36 + shift, skin.RigidOffset)
                    } : null
                };
            }
        }
    }

    internal WaWModel? PreviewModel { get; private set; }

    private string Model(bool preview = false)
    {
        int h = Temporary(0xE4);
        string name = Name(h, allowShared: wii);
        RecordName(CoD5AssetTypePS3.xmodel, Word(h), name);
        int bones = data[h + 4], children = bones - data[h + 5], surfaces = data[h + 6];
        Require(children >= 0);
        if (wii)
        {
            for (int field = h + 8; field <= h + 36; field += 4)
                Require(Word(field) is 0 or Inline || IsSharedPointer(Word(field)));
            Require(surfaces == 0 || Word(h + 32) != 0);
        }
        if (Block != null)
        {
            Block.InlineOnly(h + 32);
            Block.InlineOnly(h + 36);
            Block.InlineOnly(h + (wii ? 0x8C : 0x98));
            Block.InlineOnly(h + (wii ? 0x98 : 0xA4));
            if (wii) Block.InlineOnly(h + 0xBC);
            Require(Word(h + 0xE0) == 0);
            Block.InlineOnly(h + 0xD8);
            Block.InlineOnly(h + 0xDC);
        }
        int BoneArray(int offset, int count, int stride, int alignment, string kind)
        {
            Block?.ArrayPointer(h + offset, kind, count, stride);
            return Word(h + offset) == Inline ? Take(count, stride, alignment, kind) : -1;
        }
        int names = BoneArray(8, bones, 2, 2, "bone names");
        int parents = BoneArray(12, children, 1, 1, "bone parents");
        BoneArray(16, children, 8, 2, "bone rotations");
        BoneArray(20, children, 16, 4, "bone translations");
        int classes = BoneArray(24, bones, 1, 1, "bone classes");
        int poses = BoneArray(28, bones, 32, 4, "bone poses");
        int surfaceTable = _cursor;
        var meshes = new WaWModelSurface[preview && Word(h + 32) == Inline ? surfaces : 0];
        var materials = new WaWModelMaterial[preview ? surfaces : 0];
        if (Word(h + 32) == Inline)
        {
            int stride = wii ? 0x4C : 0x40;
            int list = Take(surfaces, stride);
            for (int j = 0; j < surfaces; j++)
            {
                int s = list + j * stride;
                int blend = s + (wii ? 12 : 16);
                ushort one = Half(blend), two = Half(blend + 2), three = Half(blend + 4), four = Half(blend + 6);
                int weightCount = one + 3 * two + 5 * three + 7 * four;
                int weights = Word(blend + 8) == Inline ? Take(weightCount, 2, 2, "weights") : -1;
                int vertices = Half(s + 2), triangles = Half(s + 4);
                int positions = !wii && Word(s + 28) == Inline ? Take(vertices, 32, 16, "model vertices") : -1;
                int rigidField = s + (wii ? 32 : 36);
                if (Block != null)
                {
                    Block.ArrayPointer(s + (wii ? 8 : 12), "model indices", triangles, 6);
                    Block.ArrayPointer(blend + 8, "weights", weightCount, 2);
                    if (!wii) Block.ArrayPointer(s + 28, "model vertices", vertices, 32);
                    Block.ArrayPointer(rigidField + 4, "rigid groups", Word(rigidField), 12);
                }
                int rigid = -1;
                if (Word(rigidField + 4) == Inline)
                {
                    rigid = Take(Word(rigidField), 12, kind: "rigid groups");
                    int end = _cursor;
                    for (int p = rigid; p < end; p += 12)
                    {
                        Block?.InlineOnly(p + 8);
                        if (Word(p + 8) != Inline) continue;
                        int tree = Take(40);
                        Block?.InlineOnly(tree + 28);
                        Block?.InlineOnly(tree + 36);
                        if (Word(tree + 28) != 0) Take(Word(tree + 24), 16, 16);
                        if (Word(tree + 36) != 0) Take(Word(tree + 32), 2, 2);
                    }
                }
                int indices = Word(s + (wii ? 8 : 12)) == Inline ? Take(triangles, 6, 16, "model indices") : -1;
                WaWWiiDraw? draw = wii ? WiiSurfaceStreams(s, out positions) : null;
                if (preview)
                    meshes[j] = new(vertices, triangles, positions, indices, pc && positions >= 0 ? positions + 16 : -1)
                    {
                        TileMode = data[s], Flags = data[s + 1], Word06 = Half(s + 6),
                        Interleaved = pc, LittleEndian = pc, WiiDraw = draw,
                        Skin = Word(rigidField) <= vertices
                            ? new WaWModelSkin(weights, one, two, three, four, rigid, (int)Word(rigidField), pc) : null
                    };
            }
        }
        int materialTable = -1;
        if (Word(h + 36) == Inline)
        {
            int list = materialTable = Take(surfaces, 4);
            for (int j = 0; j < surfaces; j++)
            {
                uint pointer = Pointer(list + j * 4, "material", asset: true);
                var material = MaterialBinding(pointer);
                if (preview) materials[j] = material;
            }
        }
        WaWModelCollisionSurface[] collisions = [];
        if (wii)
        {
            if (Word(h + 0x8C) == Inline)
            {
                uint count = Word(h + 0x90);
                int start = Take(count, 36);
                if (preview)
                {
                    collisions = new WaWModelCollisionSurface[count];
                    for (int i = 0; i < collisions.Length; i++)
                    {
                        int field = start + 36 * i;
                        collisions[i] = new(WaWModelBounds.Read(data.AsSpan(field)), (int)Word(field + 24),
                            Word(field + 28), Word(field + 32));
                    }
                }
            }
            if (Word(h + 0x98) == Inline) Take(bones, 40);
            if (Word(h + 0xBC) == Inline) Take(Half(h + 0x2C), 24);
        }
        else
        {
            if (Word(h + 0x98) == Inline)
            {
                int list = Take(Word(h + 0x9C), 44);
                int end = _cursor;
                for (int p = list; p < end; p += 44)
                {
                    Block?.InlineOnly(p);
                    if (Word(p) == Inline) Take(Word(p + 4), 48);
                }
            }
            if (Word(h + 0xA4) != 0) Take(bones, 40);
        }
        if (Pointer(h + 0xD4, "physpreset", asset: true) >= Insert) PhysicsPreset();
        for (int p = h + 0xD8; p <= h + 0xDC; p += 4)
            if (Word(p) == Inline) PhysicsGeometry();
        Require(Word(h + 0xE0) < Insert);
        if (preview)
        {
            var lods = new List<WaWModelLod>();
            for (int i = 0; i < 4; i++)
            {
                int field = h + 0x28 + i * (wii ? 24 : 28);
                int count = Half(field + 4), first = Half(field + 6);
                if (count > 0 && first <= meshes.Length - count)
                    lods.Add(new(i, BitConverter.UInt32BitsToSingle(Word(field)), first, count));
            }
            int lodHeader = h + (wii ? 0xB8 : 0xC4);
            int collisionLod = (short)Half(lodHeader + 2);
            // Wii can keep a separate collision-only surface range after the four display LODs.
            WaWModelLod? dedicated = null;
            if (wii && collisionLod == 4 && Half(h + 0x88) > 0 &&
                Half(h + 0x8A) <= meshes.Length - Half(h + 0x88))
                dedicated = new(4, 0, Half(h + 0x8A), Half(h + 0x88));
            PreviewModel = new WaWModel(bones, bones - children, names, parents, poses, meshes, materials, lods)
            {
                MaterialTableOffset = materialTable,
                AssetName = name, ClassificationOffset = classes, DeclaredSurfaces = (byte)surfaces,
                DeclaredLods = Half(lodHeader), CollisionLod = collisionLod, DedicatedCollisionLod = dedicated,
                DeclaredCollisionSurfaces = Word(h + (wii ? 0x90 : 0x9C)), CollisionSurfaces = Array.AsReadOnly(collisions),
                Contents = Word(h + (wii ? 0x94 : 0xA0)), Radius = BitConverter.UInt32BitsToSingle(Word(lodHeader - 28)),
                Bounds = new(WaWCollisionMap.ReadVector(data.AsSpan(lodHeader - 24), pc),
                    WaWCollisionMap.ReadVector(data.AsSpan(lodHeader - 12), pc)),
                InlinePlatform = pc ? Platform.PC : Platform.Wii
            };
            _modelArrays.Add((h, surfaceTable, PreviewModel, meshes));
        }
        return name;
    }

    private string PhysicsPreset()
    {
        int preset = Temporary(0x30);
        var name = PhysicsText(preset);
        RecordName(CoD5AssetTypePS3.physpreset, Word(preset), name.Value);
        var prefix = PhysicsText(preset + 0x1C);
        if (collectPreviews)
            (_physics ??= []).Add(new WaWNativeFields(data, pc).Preset(preset, name, prefix) with
                { NativePlatform = pc ? Platform.PC : Platform.Wii });
        return name.Value ?? "";
    }

    private void PhysicsGeometry()
    {
        int h = Take(20);
        Block?.InlineOnly(h + 4);
        int entries = CountedArray(h, 68);
        int end = _cursor;
        for (int p = entries; p < end; p += 68)
        {
            Block?.InlineOnly(p);
            if (Word(p) != Inline) continue;
            int brush = Take(96);
            Block?.InlineOnly(brush + 32);
            Block?.InlineOnly(brush + 48);
            Block?.InlineOnly(brush + 76);
            uint sides = Word(brush + 28);
            if (Word(brush + 32) == Inline)
            {
                int list = Take(sides, 12);
                int listEnd = _cursor;
                // The trailing plane pointer can reuse this contiguous set of side planes.
                int inlinePlanes = 0;
                for (int side = list; side < listEnd; side += 12)
                {
                    Block?.InlineOnly(side);
                    if (Word(side) == Inline) inlinePlanes++;
                }
                Take(inlinePlanes, 20, kind: "physics plane");
            }
            if (Word(brush + 48) == Inline) Take(Word(brush + 80));
            if (Word(brush + 76) == Inline) Take(Word(brush + 72), 12);
            Block?.ArrayPointer(brush + 84, "physics plane", sides, 20);
            if (Word(brush + 84) == Inline) Take(sides, 20, kind: "physics plane");
        }
    }
}
