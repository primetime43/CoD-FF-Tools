using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal sealed partial class InlineAssetReader
{
    internal void ResolveLightNames(List<ZoneAssetBody> bodies, List<WaWAssetRange>? previews)
    {
        if (_lightNames.Count == 0) return;
        var common = bodies.Where(b => b.TypeId == (uint)CoD5AssetTypePC.com_map).ToArray();
        var graphics = bodies.Where(b => b.TypeId == (uint)CoD5AssetTypePC.gfx_map).ToArray();
        if (common.Length != 1 || graphics.Length != 1 || common[0].StartOffset >= graphics[0].StartOffset ||
            !string.Equals(Path.GetFileNameWithoutExtension(common[0].Name), graphics[0].Name, StringComparison.OrdinalIgnoreCase))
            return;
        uint address = Word(graphics[0].StartOffset);
        if (!IsSharedPointer(address) || ((address - 1) & 3) != 0 ||
            !bodies.Any(b => b.TypeId is (uint)CoD5AssetTypePC.col_map_sp or (uint)CoD5AssetTypePC.col_map_mp &&
                Word(b.StartOffset) == address)) return;

        // The common-world name is followed in block 4 by the aligned light array and
        // consecutive inline definition strings. Resolve only recorded string starts.
        string? Resolve(uint pointer) => IsSharedPointer(pointer) && pointer > address
            ? _lightNames.GetValueOrDefault((int)(pointer - address)) : null;
        for (int i = 0; i < bodies.Count; i++)
        {
            var body = bodies[i];
            if (body.TypeId == (uint)CoD5AssetTypePC.lightdef && body.StartOffset > common[0].StartOffset &&
                Resolve(Word(body.StartOffset)) is { } name)
                bodies[i] = body with { Name = name, Detail = "Resolved shared light name" };
        }
        if (previews == null) return;
        for (int i = 0; i < previews.Count; i++)
        {
            var range = previews[i];
            if (range.PrimaryLights is { } lights)
            {
                var resolved = lights.Select(l => l with
                {
                    DefinitionName = l.DefinitionName ?? Resolve(l.DefinitionNamePointer)
                }).ToArray();
                previews[i] = range with { PrimaryLights = Array.AsReadOnly(resolved) };
            }
            if (range.LightDefinition != null && range.StartOffset > common[0].StartOffset &&
                Resolve(Word(range.StartOffset)) is { } name)
                previews[i] = range with { Name = name };
        }
    }

    private string WiiPackIndex()
    {
        int h = Temporary(0x1C);
        string name = Name(h);
        Require(Word(h + 4) == 0x304B4150 && (Word(h + 24) == Inline || Word(h + 12) == 0));
        Block?.InlineOnly(h + 24);
        int start = Take(Word(h + 12), 12);
        if (collectPreviews)
        {
            var entries = new WaWPackEntry[Word(h + 12)];
            for (int i = 0, p = start; i < entries.Length; i++, p += 12)
                entries[i] = new(Word(p), Word(p + 4), Word(p + 8));
            _packIndex = new(Word(h + 4), Word(h + 8), Word(h + 12), Word(h + 16), Word(h + 20),
                Word(h + 24), Array.AsReadOnly(entries));
        }
        return name;
    }

    private string WiiFont()
    {
        int h = Temporary(24);
        string name = Name(h);
        var normal = MaterialBinding(Pointer(h + 12, "material", asset: true));
        var glow = MaterialBinding(Pointer(h + 16, "material", asset: true));
        uint pointer = Pointer(h + 20, "glyphs"), count = Word(h + 8);
        Require(pointer != Insert);
        int start = pointer == Inline ? Take(count, 24, kind: "glyphs") : -1;
        if (collectPreviews)
        {
            var glyphs = new WaWFontGlyph[start < 0 ? 0 : count];
            for (int i = 0; i < glyphs.Length; i++)
                glyphs[i] = WaWFontGlyph.Read(data.AsSpan(start + i * 24));
            _font = new((int)Word(h + 4), count, normal, glow, pointer, Array.AsReadOnly(glyphs))
                { NativePlatform = Platform.Wii };
        }
        return name;
    }

    // A font may insert both materials. The glow bindings then reference the normal
    // material's image pointer fields. Accept this relationship only when another
    // font also references both insertion slots at the calculated block 4 addresses.
    internal void ResolveFontMaterials(List<WaWAssetRange> previews)
    {
        var fonts = previews.Select((r, i) => (r.Font, Index: i)).Where(x => x.Font != null).ToArray();
        if (fonts.Length < 2) return;
        var candidates = new List<(int Index, uint Main, uint Glow)>();
        foreach (var (font, index) in fonts)
        {
            if (font is not { Material: { Pointer: Insert, Details: { } normal },
                GlowMaterial: { Pointer: Insert, Details: { } glow } } ||
                normal.NamePointer != Inline || normal.Name == null || normal.TechniqueSetPointer >= Insert ||
                normal.Textures.Pointer != Inline || normal.Constants.Pointer != 0 || normal.States.Pointer != Inline ||
                glow.Textures.Pointer != Inline) continue;
            var images = normal.Textures.Entries;
            var links = glow.Textures.Entries;
            if (images.Count == 0 || images.Count != links.Count) continue;
            // Four bytes for the insertion slot, then the name and an aligned texture table.
            uint table = (uint)((4 + normal.Name.Length + 1 + 3) & ~3);
            uint first = links[0].ResourcePointer;
            if (!IsSharedPointer(first) || first <= 0x80000000 + table + 12 || ((first - 1) & 3) != 0) continue;
            uint main = first - table - 12;
            uint end = main + table + (uint)images.Count * 16;
            bool valid = true;
            for (int i = 0; i < images.Count; i++)
            {
                if (images[i].ResourcePointer != Inline || images[i].Image is not { Name: { } name } image ||
                    Word(image.HeaderOffset + 0x50) != Inline || Word(image.HeaderOffset + 0x10) == Inline ||
                    images[i].NameHash != links[i].NameHash || links[i].ResourcePointer != first + i * 16 ||
                    links[i].Image != null)
                {
                    valid = false;
                    break;
                }
                end += (uint)name.Length + 1;
            }
            if (!valid) continue;
            uint second = ((end - 1 + 3) & ~3u) + 1 + (uint)normal.States.Entries.Count * 8;
            if (IsSharedPointer(second) && !_materialSlots.ContainsKey(main) && !_materialSlots.ContainsKey(second))
                candidates.Add((index, main, second));
        }

        foreach (var (index, main, second) in candidates)
        {
            if (candidates.Count(c => c.Main == main || c.Glow == second) != 1) continue;
            var users = fonts.Where(f => f.Index > index && f.Font!.Material.Pointer == main &&
                f.Font.GlowMaterial.Pointer == second).ToArray();
            if (users.Length == 0) continue;
            var source = previews[index].Font!;
            var normal = source.Material.Details!;
            var glow = source.GlowMaterial.Details!;
            var resolved = glow.Textures.Entries.Select((t, i) =>
            {
                var image = normal.Textures.Entries[i].Image!;
                return t with { ImageName = image.Name, Image = image };
            }).ToArray();
            glow.Textures = glow.Textures with { Entries = Array.AsReadOnly(resolved) };
            previews[index] = previews[index] with { Font = source with { GlowMaterial = BindMaterial(Insert, glow) } };
            foreach (var (font, user) in users)
                previews[user] = previews[user] with { Font = font! with
                    { Material = BindMaterial(main, normal), GlowMaterial = BindMaterial(second, glow) } };
        }
    }

    private string WiiLight()
    {
        int h = Temporary(16);
        string name = ReadText(h);
        uint pointer = Pointer(h + 4, "image", asset: true);
        if (pointer >= Insert) Image();
        if (collectPreviews)
        {
            var image = pointer >= Insert ? PreviewImages![^1] : _imageSlots.GetValueOrDefault(pointer);
            PreviewLightDefinition = new(pointer, image?.Name, image, data[h + 8], (int)Word(h + 12));
        }
        return name;
    }

    private WaWDestructibleDefinition? _destructible;

    private string WiiDestructible()
    {
        int h = Temporary(20);
        string name = Name(h);
        var pristine = ReadModel(h + 4);
        Require(Word(h + 12) == Inline || Word(h + 8) == 0);
        Block?.InlineOnly(h + 12);
        int pieces = Take(Word(h + 8), 0xF8);
        int end = _cursor;
        var fields = new WaWNativeFields(data, false);
        var details = collectPreviews ? new List<WaWDestructiblePiece>() : null;
        for (int p = pieces; p < end; p += 0xF8)
        {
            var stages = collectPreviews ? new WaWDestructibleStage[5] : null;
            for (int i = 0; i < 5; i++)
            {
                int stage = p + i * 0x28;
                var model = ReadModel(stage);
                var effect = ReadEffect(stage + 12);
                var sound = Alias(stage + 16);
                TextField(stage + 20, out var notify);
                TextField(stage + 24, out var loop);
                var first = ReadModel(stage + 28);
                var second = ReadModel(stage + 32);
                var third = ReadModel(stage + 36);
                if (stages != null)
                    stages[i] = fields.Stage(stage, model, effect, sound, notify, loop, first, second, third);
            }
            TextField(p + 0xC8, out var pieceName);
            if (Pointer(p + 0xE0, "physconstraints", asset: true) >= Insert) WiiConstraints();
            var damage = Alias(p + 0xE8);
            var burnEffect = ReadEffect(p + 0xEC);
            var burn = Alias(p + 0xF0);
            details?.Add(fields.Piece(p, pieceName, stages!, damage, burnEffect, burn));
        }
        if (details != null)
            _destructible = new(Word(h + 4), Word(h + 8), Word(h + 16), details.AsReadOnly())
                { PristineModel = pristine, NativePlatform = Platform.Wii };
        return name;

        WaWModel? ReadModel(int field)
        {
            uint pointer = Pointer(field, "xmodel", asset: true);
            if (pointer < Insert) return ModelSlots.GetValueOrDefault(pointer);
            Model(preview: collectPreviews);
            return PreviewModel;
        }

        WaWMenuText ReadEffect(int field)
        {
            uint pointer = Pointer(field, "fx", asset: true);
            int header = _cursor;
            string? effectName;
            if (pointer >= Insert) effectName = Effect();
            else if (_effectSlots.TryGetValue(pointer, out var target)) (effectName, header) = target;
            else return new(pointer, -1, 0);
            return Word(header) == Inline ? new(Inline, header + 0x24, effectName?.Length ?? 0) :
                new(Word(header), -1, 0);
        }
    }

    private string WiiConstraints()
    {
        const int stride = 0x98, slots = 16;
        int h = Temporary(8 + stride * slots);
        Require(Word(h + 4) <= slots);
        var name = PhysicsText(h);
        RecordName(CoD5AssetTypePS3.physconstraints, Word(h), name.Value);
        var rows = collectPreviews ? new WaWPhysicsConstraint[slots] : null;
        ConstraintRows(h + 8, h + 8 + stride * slots, rows);
        if (rows != null)
            (_physics ??= []).Add(new WaWPhysicsConstraints(h, name, Word(h + 4), Array.AsReadOnly(rows))
                { NativePlatform = Platform.Wii });
        return name.Value ?? "";
    }

    private readonly Dictionary<uint, WaWWiiAttribute> _wiiArrays = [];
    private readonly record struct WiiCommandKey(uint Pointer, uint Length, uint Triangles, uint Format, uint TexFormat, bool World);
    private readonly Dictionary<WiiCommandKey, int> _wiiCommands = [];
    private WaWWiiDraw? ResolveWiiDraw(int surface, WaWWiiDraw? draw, IReadOnlyDictionary<int, int> shared)
    {
        // Two GX formats may share a list when they consume the same ordered index widths.
        // Only accept the typed target of a previously read draw.
        if (draw == null)
        {
            if (!_pendingDraws.TryGetValue(surface, out var pending) ||
                !shared.TryGetValue(pending.Header + 44, out int commands) ||
                !_commandSources.TryGetValue(commands, out var original) ||
                original.Length != pending.Draw.Length || original.TriangleCount != pending.Draw.TriangleCount ||
                !original.Channels.Select(c => c.IndexSize).SequenceEqual(pending.Draw.Channels.Select(c => c.IndexSize)))
                return null;
            draw = pending.Draw with { Offset = commands };
        }
        foreach (ref var channel in draw.Channels.AsSpan())
            if (shared.TryGetValue(channel.SourceField, out int offset))
                channel = channel with { Offset = offset };
        if (draw.Skin is not { } program) return draw;
        return draw with
        {
            Skin = program with
            {
                Weights = shared.GetValueOrDefault(program.Descriptor + 8, program.Weights),
                Program = shared.GetValueOrDefault(program.Descriptor + 12, program.Program)
            }
        };
    }

    private readonly Dictionary<int, WaWWiiDraw> _commandSources = [];
    private readonly Dictionary<int, (int Header, WaWWiiDraw Draw)> _pendingDraws = [];

    // Wii separates vertex attributes, draw commands and optional float positions.
    // The runtime pointers at +0x18 and in the draw header do not consume bytes.
    private WaWWiiDraw? WiiSurfaceStreams(int surface, out int positions, bool world = false)
    {
        WaWWiiDraw? result = null;
        WaWWiiSkin? skin = null;
        List<WaWWiiAttribute>? channels = collectPreviews ? [] : null;
        Block?.InlineOnly(surface + 0x40);
        Block?.InlineOnly(surface + 0x44);
        if (!world) Block?.InlineOnly(surface + 0x48);
        if (Word(surface + 0x40) == Inline)
        {
            int list = Take(Word(surface + 0x3C), 32);
            int end = _cursor;
            for (int field = list; field < end; field += 32)
            {
                if (Half(field) == 4)
                {
                    Block?.ArrayPointer(field + 4, "skinned vertices", Word(field + 28), 16);
                    Block?.ArrayPointer(field + 8, "skin weights", Half(field + 24), 2);
                    Block?.ArrayPointer(field + 12, "skin program", data[field + 26], 64);
                    int source = Word(field + 4) == Inline ? Take(Word(field + 28), 16, 32, "skinned vertices") : -1;
                    if (Word(field + 4) != 0)
                    {
                        Require(Word(field + 28) >= Half(field + 2));
                        var vertices = new WaWWiiAttribute(source, Half(field + 2), 16, 0) { SourceField = field + 4 };
                        channels?.Insert(0, vertices);
                        channels?.Insert(1, vertices);
                    }
                    int weights = Word(field + 8) == Inline ? Take(Half(field + 24), 2, 2, "skin weights") : -1;
                    int program = Word(field + 12) == Inline ? Take(data[field + 26], 64, alignment: 2, kind: "skin program") : -1;
                    if (!world && collectPreviews)
                        skin = new(field, weights, program);
                    continue;
                }
                Require(Half(field) == 1 && data[field + 6] != 0);
                ReadText(field + 24);
                int count = Half(field + 2), stride = data[field + 6];
                uint pointer = Word(field + 28);
                Require(pointer == Inline || IsSharedPointer(pointer) || count == 0 && pointer == 0);
                Block?.ArrayPointer(field + 28, "vertex attributes", count, stride);
                int offset = pointer == Inline ? Take(count, stride, 4, "vertex attributes") : -1;
                if (_wiiArrays.TryGetValue(pointer, out var shared) && shared.Count == count && shared.Stride == stride)
                    offset = shared.Offset;
                channels?.Add(new WaWWiiAttribute(offset, count, stride, data[field + 9] & 31) { SourceField = field + 28 });
            }
        }
        if (Word(surface + 0x44) == Inline)
        {
            int draw = Take(64);
            int bindings = Word(draw + 0x24) == Inline ? Take(Word(draw + 0x1C), 8) : -1;
            uint pointer = Word(draw + 44), length = Word(draw + 48), triangles = Word(draw + 60);
            Block?.InlineOnly(draw + 0x24);
            if (Block != null && bindings >= 0)
                for (int b = bindings; b < _cursor; b += 8)
                    Block.Pointer(b + 4, "vertex attributes");
            Block?.ArrayPointer(draw + 44, "draw commands", length, 1);
            int commands = pointer == Inline ? Take(length, alignment: 32, kind: "draw commands") : -1;
            if (channels != null && bindings >= 0 && channels.Count == Word(draw + 28) &&
                channels.Count is >= 2 and <= 12 && data[bindings] == 9 && triangles <= int.MaxValue && length <= int.MaxValue)
            {
                // A shared color array can precede inline position and normal data.
                // Its own packed address must agree with the color binding to reorder it.
                if (channels.Count >= 4 && data[bindings + 16] == 11 &&
                    channels[0].Stride == 4 && IsSharedPointer(Word(channels[0].SourceField)) &&
                    Word(channels[0].SourceField) == Word(bindings + 20))
                {
                    var color = channels[0];
                    channels.RemoveAt(0);
                    channels.Insert(2, color);
                }
                int tex = -1, colorIndex = -1;
                for (int i = 0; i < channels.Count; i++)
                {
                    int field = bindings + i * 8, id = data[field];
                    // A type 4 descriptor supplies both position and normal. The binding describes
                    // the 28-byte output after skinning, not the 16-byte serialized input.
                    int stride = skin != null && i < 2 ? 28 : channels[i].Stride;
                    if (id is < 9 or > 20 || (i > 0 && id <= data[field - 8]) ||
                        (skin != null && i == 1 && id != 10) ||
                        data[field + 3] != stride && (world || data[field + 3] != 0))
                    {
                        tex = -1;
                        break;
                    }
                    uint format = id < 13 ? Word(draw + 52) >> (9 + 2 * (id - 9)) : Word(draw + 56) >> (2 * (id - 13));
                    channels[i] = Bind(channels[i], field, format);
                    if (id == 11) colorIndex = i;
                    if (id == 13) tex = i;
                }
                if (tex >= 0 && (world || ValidModelChannels(channels, bindings)))
                {
                    commands = ResolveCommands(channels[^1], channels.Count);
                    var batch = new WaWWiiDraw(channels.ToArray(), tex, commands, (int)length, (int)triangles)
                        { Skin = skin, ColorChannel = colorIndex };
                    if (commands >= 0)
                    {
                        if (pointer == Inline) _commandSources[commands] = batch;
                        result = batch;
                    }
                    else if (IsSharedPointer(pointer))
                        _pendingDraws[surface] = (draw, batch);
                }
            }

            int ResolveCommands(WaWWiiAttribute last, int count)
            {
                var key = new WiiCommandKey(pointer, length, triangles, Word(draw + 52), Word(draw + 56), world);
                if (IsSharedPointer(pointer))
                    return _wiiCommands.GetValueOrDefault(key, -1);
                if (pointer != Inline) return -1;
                // The final inline array's binding gives its block 4 address. The draw
                // header and bindings follow it, then commands align to 32 in memory.
                uint address = Word(bindings + (count - 1) * 8 + 4);
                int size = last.Count * last.Stride;
                if (last.Offset >= 0 && size > 0 && last.Offset + size == draw && IsSharedPointer(address))
                {
                    uint end = address - 1 + (uint)(size + 64 + count * 8);
                    uint packed = ((end + 31) & ~31u) + 1;
                    key = key with { Pointer = packed };
                    if (IsSharedPointer(packed) && !_wiiCommands.TryAdd(key, commands))
                        _wiiCommands[key] = -1;
                }
                return commands;
            }
        }
        positions = !world && Word(surface + 0x48) == Inline ? Take(Half(surface + 2), 16, 16) : -1;
        return result;

        bool ValidModelChannels(List<WaWWiiAttribute> arrays, int start)
        {
            if (arrays.Count is not (3 or 4) || data[start + (arrays.Count - 1) * 8] != 13 ||
                arrays[^1].Stride != 4) return false;
            if (data[start + 8] == 11)
                return arrays.Count == 3 && arrays[0].Stride == 12 && arrays[1].Stride == 4;
            int stride = skin == null ? 6 : 16;
            return data[start + 8] == 10 && arrays[0].Stride == stride && arrays[1].Stride == stride &&
                (arrays.Count == 3 || data[start + 16] == 11 && arrays[2].Stride == 4);
        }

        WaWWiiAttribute Bind(WaWWiiAttribute array, int binding, uint format)
        {
            uint pointer = Word(binding + 4);
            if (array.Offset >= 0 && array.Count > 0 && IsSharedPointer(pointer))
                _wiiArrays.TryAdd(pointer, array);
            return array with { IndexSize = (int)(format & 3) - 1 };
        }
    }
}
