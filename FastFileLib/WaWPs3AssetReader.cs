using System.Buffers.Binary;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>Reads PS3 WaW assets in file order and tracks their zone stream allocations during validation.</summary>
internal ref partial struct WaWPs3AssetReader
{
    private const uint Inline = uint.MaxValue;
    private const uint Insert = uint.MaxValue - 1;
    private const int FxElementSize = 0x100;
    private readonly ReadOnlySpan<byte> _zone;
    private readonly int _blockLimit;
    private bool _xboxEffects;
    private readonly List<WaWTechSetString> _strings;
    private int _file;
    private int _block;
    private readonly bool _collectMenus;
    private WaWMenuList? _menuList;
    private WaWCollisionMap? _collisionMap;
    private WaWMapEntities? _mapEntities;
    private readonly WaWModelReadContext? _models;
    private WaWZoneStreams? Streams => _models?.Streams;
    private readonly List<WaWNamedAsset>? _namedAssets;
    private List<WaWPhysicsAsset>? _physicsAssets;
    private List<WaWMaterialDetails>? _materialDetails;

    private WaWPs3AssetReader(ReadOnlySpan<byte> zone, int file, int block, int blockLimit, bool collectMenus,
        WaWModelReadContext? models, bool collectNamedAssets)
    {
        _zone = zone;
        _file = file;
        _block = block;
        _blockLimit = blockLimit;
        _strings = [];
        _collectMenus = collectMenus;
        _menuList = null;
        _collisionMap = null;
        _mapEntities = null;
        _models = models;
        _namedAssets = collectNamedAssets ? [] : null;
        _physicsAssets = null;
        _materialDetails = null;
    }

    public static bool TryRead(ReadOnlySpan<byte> zone, CoD5AssetTypePS3 type, int file, int block, int blockLimit,
        bool collectMenus, bool collectNamedAssets, WaWModelReadContext? models,
        out int endFile, out int endBlock, out IReadOnlyList<WaWTechSetString> strings,
        out WaWMenuList? menuList, out WaWCollisionMap? collisionMap, out WaWMapEntities? mapEntities,
        out IReadOnlyList<WaWNamedAsset> namedAssets, out IReadOnlyList<WaWPhysicsAsset> physicsAssets,
        out IReadOnlyList<WaWMaterialDetails> materialDetails)
    {
        endFile = file;
        endBlock = block;
        strings = [];
        menuList = null;
        collisionMap = null;
        mapEntities = null;
        namedAssets = [];
        physicsAssets = [];
        materialDetails = [];
        var reader = new WaWPs3AssetReader(zone, file, block, blockLimit, collectMenus, models, collectNamedAssets);
        bool success = type switch
        {
            CoD5AssetTypePS3.xmodelpieces => reader.ModelPieces(collect: models != null),
            CoD5AssetTypePS3.packindex => reader.PackIndex(),
            CoD5AssetTypePS3.loaded_sound => reader.StandaloneLoadedSound(),
            CoD5AssetTypePS3.physpreset => reader.PhysicsPreset(),
            CoD5AssetTypePS3.physconstraints => reader.PhysicsConstraints(),
            CoD5AssetTypePS3.destructibledef => reader.Destructible(),
            CoD5AssetTypePS3.menufile => reader.MenuList(),
            CoD5AssetTypePS3.menu => reader.StandaloneMenu(),
            CoD5AssetTypePS3.fx => reader.Effect(collect: models != null),
            CoD5AssetTypePS3.impactfx => reader.ImpactEffects(),
            CoD5AssetTypePS3.xanim => reader.Animation(),
            CoD5AssetTypePS3.sound => reader.Sound(collect: models != null),
            CoD5AssetTypePS3.xmodel => reader.Model(collect: models != null),
            CoD5AssetTypePS3.material => reader.Material(),
            CoD5AssetTypePS3.image => reader.Image(),
            CoD5AssetTypePS3.col_map_sp or CoD5AssetTypePS3.col_map_mp => reader.CollisionMap(),
            CoD5AssetTypePS3.map_ents => reader.MapEntitiesPointer(Inline, out reader._mapEntities),
            CoD5AssetTypePS3.com_map => reader.CommonWorld(),
            CoD5AssetTypePS3.game_map_sp or CoD5AssetTypePS3.game_map_mp => reader.GameWorld(),
            CoD5AssetTypePS3.gfx_map => reader.GraphicsWorld(),
            CoD5AssetTypePS3.lightdef => reader.LightDefinition(collect: true),
            CoD5AssetTypePS3.font => reader.Font(),
            CoD5AssetTypePS3.weapon => reader.Weapon(),
            CoD5AssetTypePS3.snddriverglobals => reader.SoundDriverGlobals(),
            _ => false
        };
        if (!success)
            return false;
        endFile = reader._file;
        endBlock = reader._block;
        strings = reader._strings;
        menuList = reader._menuList;
        collisionMap = reader._collisionMap;
        mapEntities = reader._mapEntities;
        if (reader._namedAssets is { Count: > 0 } names)
            namedAssets = names;
        if (reader._physicsAssets is { } physics)
            physicsAssets = physics;
        if (reader._materialDetails is { } materials)
            materialDetails = materials;
        return true;
    }

    private bool SoundDriverGlobals()
    {
        if (!Take(WaWSoundDriverGlobals.HeaderSize, out int header) || !XString(ReferenceWord(header)))
            return false;
        var settings = WaWSoundDriverGlobals.Read(_zone, header, out var failure);
        if (_models != null)
        {
            _models.ReadFailure = failure;
            _models.SoundDriverGlobals = settings;
        }
        return settings != null;
    }

    private bool CommonWorld()
    {
        if (!Take(0x40, out int world) || !XString(ReferenceWord(world)))
            return false;

        WaWPrimaryLight[]? records = null;
        if (Word(world + 0x0C) != 0)
        {
            const int lightSize = 0x48;
            uint count = Word(world + 0x08);
            if (!Array(count, lightSize, out int lights, out int end))
                return false;
            if (_models != null)
                records = new WaWPrimaryLight[count];
            for (int light = lights; light < end; light += lightSize)
            {
                uint namePointer = ReferenceWord(light + 0x44);
                int nameIndex = _strings.Count;
                if (!XString(namePointer))
                    return false;
                if (records != null)
                {
                    int index = (light - lights) / lightSize;
                    records[index] = new WaWPrimaryLight(index, _zone[light],
                        WaWGraphicsWorld.ReadVector(_zone[(light + 0x08)..]),
                        WaWGraphicsWorld.ReadVector(_zone[(light + 0x14)..]),
                        WaWGraphicsWorld.ReadVector(_zone[(light + 0x20)..]),
                        BinaryPrimitives.ReadSingleBigEndian(_zone[(light + 0x2C)..]),
                        BinaryPrimitives.ReadSingleBigEndian(_zone[(light + 0x30)..]),
                        BinaryPrimitives.ReadSingleBigEndian(_zone[(light + 0x34)..]),
                        namePointer, _strings.Count > nameIndex ? ReadModelString(nameIndex) : null)
                    {
                        RecordOffset = light, CanUseShadowMap = _zone[light + 1] != 0,
                        Exponent = _zone[light + 2], Priority = (sbyte)_zone[light + 3],
                        CullDistance = (short)HalfWord(light + 4), ExpandedCosine = Single(light + 0x38),
                        RotationLimit = Single(light + 0x3C), TranslationLimit = Single(light + 0x40)
                    };
                }
            }
        }
        if (_models != null)
            _models.PrimaryLights = records;

        uint waterCount = Word(world + 0x20), burnableCount = Word(world + 0x38);
        if (!WorldArray(world + 0x24, waterCount, 8, out int waterStart) ||
            !WorldArray(world + 0x3C, burnableCount, 12, out int burnStart))
            return false;
        WaWWaterCell[] water = _models != null && waterStart >= 0 ? new WaWWaterCell[waterCount] : [];
        for (int i = 0; i < water.Length; i++)
        {
            int cell = waterStart + i * 8;
            water[i] = new((short)HalfWord(cell), (sbyte)_zone[cell + 2], _zone[cell + 3], Word(cell + 4));
        }
        WaWBurnableCell[] burnable = _models != null && burnStart >= 0 ? new WaWBurnableCell[burnableCount] : [];
        for (int i = 0; burnStart >= 0 && i < burnableCount; i++)
        {
            int cell = burnStart + i * 12;
            if (!WorldArray(cell + 8, 32, 1, out int samples))
                return false;
            if (_models != null)
                burnable[i] = new((int)Word(cell), (int)Word(cell + 4), Word(cell + 8),
                    samples < 0 ? default : _zone.Slice(samples, 32).ToArray());
        }
        if (_models != null)
            _models.CommonWorld = new(Word(world + 4) != 0, Word(world + 8),
                GridBounds(world + 0x10), waterCount, System.Array.AsReadOnly(water),
                GridBounds(world + 0x28), burnableCount, System.Array.AsReadOnly(burnable));
        return true;
    }

    private WaWGridBounds GridBounds(int start) => new((int)Word(start), (int)Word(start + 4),
        (int)Word(start + 8), (int)Word(start + 12));

    private bool MenuList()
    {
        if (!Take(0x0C, out int header) || !XString(ReferenceWord(header)))
            return false;
        uint count = Word(header + 4);
        if (count > int.MaxValue)
            return false;
        int headerEnd = _file;
        List<WaWMenuSlot>? menus = _collectMenus ? [] : null;
        if (Word(header + 8) != 0)
        {
            int blockStart = (_block + 3) & ~3;
            if (!Array(count, 4, out int pointers, out int end))
                return false;
            for (int field = pointers; field < end; field += 4)
            {
                using var fixup = AssetPointer(field, CoD5AssetTypePS3.menu, out uint pointer);
                WaWMenu? menu = null;
                if (pointer >= Insert && (!ReserveAlias(pointer) || !Menu(out menu)))
                    return false;
                menus?.Add(new WaWMenuSlot(blockStart + field - pointers, pointer, menu));
            }
        }
        if (menus != null)
            _menuList = new WaWMenuList((int)count, headerEnd, menus.AsReadOnly());
        return true;
    }

    private bool StandaloneMenu()
    {
        if (!Menu(out var menu))
            return false;
        if (menu != null)
            _menuList = new WaWMenuList(1, menu.StartOffset + 0x138, [new WaWMenuSlot(-1, Inline, menu)]);
        return true;
    }

    private bool Menu(out WaWMenu? menu)
    {
        using var frame = Streams?.PushTemporary();
        menu = null;
        List<WaWMenuStatement>? statements = _collectMenus ? [] : null;
        if (!Take(0x138, out int header) || !Window(header, out var name, out var group, out var background) ||
            !MenuText(ReferenceWord(header + 0xA8), out var font) || !MenuText(ReferenceWord(header + 0xDC), out var open) ||
            !MenuText(ReferenceWord(header + 0xE0), out var focus) || !MenuText(ReferenceWord(header + 0xE4), out var close) ||
            !MenuText(ReferenceWord(header + 0xE8), out var onEscape) ||
            !KeyHandlers(Word(header + 0xEC), out var keys) || !Statement(header + 0xF0, statements, out _, out _) ||
            !MenuText(ReferenceWord(header + 0xF8), out var binding) || !MenuText(ReferenceWord(header + 0xFC), out var sound) ||
            !Statement(header + 0x124, statements, out _, out _) || !Statement(header + 0x12C, statements, out _, out _))
            return false;

        List<WaWMenuItem>? items = _collectMenus ? [] : null;
        uint[] itemPointers = [];
        if (Word(header + 0x134) != 0)
        {
            if (!Array(Word(header + 0xB0), 4, out int pointers, out int end))
                return false;
            if (items != null) itemPointers = new uint[(end - pointers) / 4];
            for (int field = pointers; field < end; field += 4)
            {
                int slot = (field - pointers) / 4;
                if (items != null) itemPointers[slot] = Word(field);
                if (Word(field) != 0 && !MenuItem(slot, items))
                    return false;
            }
        }
        if (items != null)
            menu = new WaWMenu(header, _file, name, items.AsReadOnly())
            {
                DeclaredItems = Word(header + 0xB0), ItemPointers = System.Array.AsReadOnly(itemPointers),
                Background = background, OnEscape = onEscape, Group = group, Font = font, OnOpen = open,
                OnFocus = focus, OnClose = close, AllowedBinding = binding, SoundName = sound,
                Keys = keys, Statements = statements!.AsReadOnly()
            };
        return true;
    }

    private bool Window(int header, out WaWMenuText name, out WaWMenuText group, out WaWModelMaterial background)
    {
        background = default;
        group = default;
        uint pointer = Word(header + 0xA4);
        if (!MenuText(ReferenceWord(header), out name) || !MenuText(ReferenceWord(header + 0x34), out group) ||
            !MaterialPointer(header + 0xA4, out background))
            return false;
        background = background with { Pointer = pointer };
        return true;
    }

    private bool MenuItem(int slot, List<WaWMenuItem>? items)
    {
        int blockStart = (_block + 3) & ~3;
        if (!Align(4) || !TakeBlock(0x1D8, out int header) || !Window(header, out var name, out var group, out var background) ||
            !MenuText(ReferenceWord(header + 0x134), out var text) ||
            !MenuText(ReferenceWord(header + 0x140), out var enterText) || !MenuText(ReferenceWord(header + 0x144), out var exitText) ||
            !MenuText(ReferenceWord(header + 0x148), out var enter) || !MenuText(ReferenceWord(header + 0x14C), out var exit) ||
            !MenuText(ReferenceWord(header + 0x150), out var action) || !MenuText(ReferenceWord(header + 0x154), out var accept) ||
            !MenuText(ReferenceWord(header + 0x158), out var onFocus) ||
            !MenuText(ReferenceWord(header + 0x15C), out var leaveFocus) ||
            !MenuText(ReferenceWord(header + 0x160), out var itemDvar) || !MenuText(ReferenceWord(header + 0x164), out var test) ||
            !MenuText(ReferenceWord(header + 0x168), out var change) || !KeyHandlers(Word(header + 0x16C), out var keys) ||
            !MenuText(ReferenceWord(header + 0x170), out var enable) ||
            !SoundPointer(header + 0x178) ||
            !ItemType(Word(header + 0x108), header + 0x190, itemDvar, out var slider, out var edit,
                out var choices, out var enumDvar, out var listBox))
            return false;
        // The first item statement is visibleExp. The visible bit is in each client's dynamicFlags.
        uint conditionCount = Word(header + 0x198);
        List<WaWMenuStatement>? statements = items == null ? null : [];
        if (!Statement(header + 0x198, statements, out bool? constantVisibility, out _))
            return false;
        var conditions = statements is [{ Tokens: var tokens }] && conditionCount is >= 4 and <= 64 &&
            tokens.Count == conditionCount ? ReadComparisons(tokens.ToArray()) : null;
        if (!Statement(header + 0x1A0, statements, out _, out var textExpression))
            return false;
        for (int field = 0x1A8; field <= 0x1D0; field += 8)
            if (!Statement(header + field, statements, out _, out _))
                return false;
        if (_models != null && background.Pointer != 0 && (background.Name != null || background.NamePointer != 0 ||
            background.ColorImage != null || background.PreviewImage != null))
            _models.Materials[WaWModelReadContext.Block4Pointer(blockStart + 0xA4)] = background;
        if (items != null)
        {
            const uint windowVisible = 0x4;
            var visibility = (Word(header + 0x50) & windowVisible) == 0 || constantVisibility == false
                ? WaWMenuVisibility.Hidden
                : Word(header + 0x198) != 0 && constantVisibility == null
                    ? WaWMenuVisibility.RuntimeConditional
                    : WaWMenuVisibility.Visible;
            items.Add(new WaWMenuItem(slot, header, name, text)
            {
                Background = background, Visibility = visibility, TextExpression = textExpression,
                Group = group, Action = action, OnFocus = onFocus, LeaveFocus = leaveFocus,
                CanShowOnFocus = constantVisibility != false,
                VisibilityConditions = conditions, Statements = statements!.AsReadOnly(), Keys = keys,
                Type = Word(header + 0x108), MouseEnterText = enterText, MouseExitText = exitText,
                MouseEnter = enter, MouseExit = exit, OnAccept = accept, OnSelectionChange = change,
                Dvar = itemDvar, DvarTest = test, EnableDvar = enable, EditField = edit, Choices = choices, EnumDvar = enumDvar,
                Slider = slider, ListBox = listBox
            });
        }
        return true;
    }

    private bool MenuText(uint pointer, out WaWMenuText text)
    {
        int start = _file;
        text = new WaWMenuText(pointer, -1, 0);
        if (!XString(pointer))
            return false;
        if (pointer == Inline)
            text = new WaWMenuText(pointer, start, _file - start - 1);
        return true;
    }

    private bool ItemType(uint type, int field, WaWMenuText dvar, out WaWMenuSlider? slider,
        out WaWMenuEditField? edit, out WaWMenuChoices? choices, out WaWMenuText enumDvar, out WaWMenuListBox? listBox)
    {
        listBox = null;
        slider = null;
        edit = null;
        choices = null;
        enumDvar = new(0, -1, 0);
        // Only the enum variant loads a potentially shared string from this union.
        uint pointer = type == 13 ? ReferenceWord(field) : Word(field);
        switch (type)
        {
            case 0: case 4: case 9: case 10: case 11: case 14: case 16: case 17: case 18:
                if (pointer == 0)
                    return true;
                if (!Align(4) || !TakeBlock(0x20, out int editField))
                    return false;
                float min = BitConverter.UInt32BitsToSingle(Word(editField));
                float max = BitConverter.UInt32BitsToSingle(Word(editField + 4));
                float initial = BitConverter.UInt32BitsToSingle(Word(editField + 8));
                edit = new(min, max, initial, Single(editField + 12), (int)Word(editField + 16),
                    (int)Word(editField + 20), (int)Word(editField + 24), (int)Word(editField + 28));
                if (type == 10 && dvar.Pointer != 0 && float.IsFinite(min) && float.IsFinite(max - min) &&
                    min < max && float.IsFinite(initial) && initial >= min && initial <= max)
                    slider = new WaWMenuSlider(dvar, min, max, initial);
                return true;
            case 6:
                if (pointer == 0) return true;
                if (!Align(4) || !TakeBlock(0x180, out int list) ||
                    !MenuText(ReferenceWord(list + 0x134), out var click) || !MaterialPointer(list + 0x174, out var icon) ||
                    !MaterialPointer(list + 0x178, out var background) || !MaterialPointer(list + 0x17C, out var highlight))
                    return false;
                if (_collectMenus)
                {
                    var positions = new int[9];
                    for (int i = 0; i < positions.Length; i++) positions[i] = (int)Word(list + 4 * i);
                    var columns = new WaWMenuColumn[16];
                    for (int i = 0; i < columns.Length; i++)
                    {
                        int col = list + 0x34 + i * 16;
                        columns[i] = new((int)Word(col), (int)Word(col + 4), (int)Word(col + 8), (int)Word(col + 12));
                    }
                    listBox = new(list, positions, Single(list + 0x24), Single(list + 0x28), (int)Word(list + 0x2C),
                        (int)Word(list + 0x30), columns, click, Word(list + 0x138) != 0, Word(list + 0x13C) != 0,
                        Word(list + 0x140) != 0, MenuColor(list + 0x144), MenuColor(list + 0x154),
                        MenuColor(list + 0x164), icon, background, highlight);
                }
                return true;
            case 12:
                if (pointer == 0)
                    return true;
                if (!Align(4) || !TakeBlock(0x188, out int multi))
                    return false;
                Span<WaWMenuText> strings = stackalloc WaWMenuText[64];
                for (int i = 0; i < strings.Length; i++)
                    if (!MenuText(ReferenceWord(multi + i * 4), out strings[i]))
                        return false;
                if (_collectMenus)
                {
                    var slots = new WaWMenuChoice[32];
                    for (int i = 0; i < slots.Length; i++)
                        slots[i] = new(strings[i], strings[i + 32], Single(multi + 0x100 + i * 4));
                    choices = new((int)Word(multi + 0x180), Word(multi + 0x184) != 0, System.Array.AsReadOnly(slots));
                }
                return true;
            case 13:
                return MenuText(pointer, out enumDvar);
            default:
                return true; // The native union loader skips the other item types.
        }
    }

    private System.Numerics.Vector4 MenuColor(int offset) =>
        new(Single(offset), Single(offset + 4), Single(offset + 8), Single(offset + 12));

    private bool KeyHandlers(uint pointer, out IReadOnlyList<WaWMenuKey> keys)
    {
        keys = [];
        List<WaWMenuKey>? records = _collectMenus && pointer != 0 ? [] : null;
        while (pointer != 0)
        {
            if (!Align(4) || !TakeBlock(0x0C, out int handler) || !MenuText(ReferenceWord(handler + 4), out var script))
                return false;
            records?.Add(new((int)Word(handler), script));
            pointer = Word(handler + 8);
        }
        if (records != null) keys = records.AsReadOnly();
        return true;
    }

    private bool Statement(int header, List<WaWMenuStatement>? statements, out bool? constantBoolean, out WaWMenuText constantText)
    {
        constantBoolean = null;
        constantText = default;
        uint count = Word(header);
        if (Word(header + 4) == 0)
        {
            if (count != 0) statements?.Add(new(header, count, []));
            return true;
        }
        if (!Array(count, 4, out int pointers, out int end))
            return false;
        int literalIndex = count == 1 ? 0 : -1;
        List<WaWMenuToken>? tokens = statements == null ? null : [];
        bool? boolean = null;
        WaWMenuText text = default;
        for (int entry = pointers; entry < end; entry += 4)
        {
            if (Word(entry) == 0)
                continue;
            if (!Align(4) || !TakeBlock(0x0C, out int token))
                return false;
            uint kind = Word(token);
            uint type = Word(token + 4);
            int index = (entry - pointers) / 4;
            // The compiler also emits literals preceded by the opening-parenthesis opcode.
            if (index == 0 && count is 2 or 3 && kind == 0 && type == 0x10)
                literalIndex = 1;
            // An operand with data type 2 carries an XString in its value union.
            WaWMenuText operand = default;
            if (kind != 0 && type == 2 && !MenuText(ReferenceWord(token + 8), out operand))
                return false;
            tokens?.Add(new(index, kind, type, Word(token + 8), operand));
            if (index == literalIndex && kind == 1)
            {
                if (type == 0)
                    boolean = Word(token + 8) != 0;
                text = operand;
                if (count <= 2)
                    (constantBoolean, constantText) = (boolean, text);
            }
            else if (count == 3 && literalIndex == 1 && index == 2 && kind == 0 && type == 1)
                (constantBoolean, constantText) = (boolean, text);
        }
        statements?.Add(new(header, count, tokens!.AsReadOnly()));
        return true;
    }

    private static IReadOnlyList<WaWMenuComparison>? ReadComparisons(WaWMenuToken[] tokens)
    {
        if (!tokens[0].IsOperator(0x10))
            return null;
        var comparisons = new List<WaWMenuComparison>();
        int index = 1;
        while (index < tokens.Length)
        {
            if (tokens.Length - index == 1 && tokens[index].IsOperator(1))
                break;
            // Each term is a variable read compared with a literal, or a literal truth operand.
            if (tokens[index] is { Kind: 1, Type: 0, Value: not 0 })
                index++;
            else if (TryReadBoolean(tokens, ref index, out var boolean))
                comparisons.Add(boolean);
            else
            {
                if (tokens.Length - index < 5 || tokens[index].Kind != 0 ||
                    tokens[index].Type == (uint)WaWMenuVariable.DvarBool ||
                    !Enum.IsDefined((WaWMenuVariable)tokens[index].Type) || !tokens[index + 1].IsString ||
                    !tokens[index + 2].IsOperator(1) || tokens[index + 3] is not { Kind: 0, Type: 0x0C or 0x0D })
                    return null;
                var variable = (WaWMenuVariable)tokens[index].Type;
                var operand = tokens[index + 4];
                bool numeric = variable is WaWMenuVariable.DvarFloat or WaWMenuVariable.LocalInt;
                if (numeric ? operand is not { Kind: 1, Type: 0 or 1 } : !operand.IsString)
                    return null;
                float? number = numeric ? operand.Type == 0 ? (int)operand.Value
                    : BitConverter.UInt32BitsToSingle(operand.Value) : null;
                comparisons.Add(new WaWMenuComparison(variable, tokens[index + 1].Text,
                    tokens[index + 3].Type == 0x0C, number, operand.Text));
                index += 5;
            }
            if (index == tokens.Length || index == tokens.Length - 1 && tokens[index].IsOperator(1))
                break;
            if (!tokens[index++].IsOperator(0x0E) || index == tokens.Length)
                return null;
        }
        return comparisons.Count == 0 ? null : comparisons.AsReadOnly();
    }

    private static bool TryReadBoolean(WaWMenuToken[] tokens, ref int index, out WaWMenuComparison comparison)
    {
        comparison = default;
        bool inverted = tokens[index].IsOperator(7);
        int read = index + (inverted ? 1 : 0);
        if (tokens.Length - read < 3 || !tokens[read].IsOperator((uint)WaWMenuVariable.DvarBool) ||
            !tokens[read + 1].IsString || !tokens[read + 2].IsOperator(1))
            return false;

        comparison = new WaWMenuComparison(WaWMenuVariable.DvarBool, tokens[read + 1].Text, !inverted, 1, default);
        index = read + 3;
        return true;
    }

    // These two console assets share their stream layout. Xbox uses smaller
    // material headers inside FX, and inline Xbox models are not handled here.
    internal static bool TryReadXboxBody(byte[] zone, int start, bool effect, out string name, out int end)
    {
        name = "";
        end = start;
        var reader = new WaWPs3AssetReader(zone, start, 0, int.MaxValue, false, null, false)
            { _xboxEffects = effect };
        if (!(effect ? reader.Effect() : reader.Animation()) || reader.Word(start) != Inline ||
            reader._strings.Count == 0 || reader._strings[0].Length == 0) return false;
        var first = reader._strings[0];
        name = System.Text.Encoding.Latin1.GetString(zone, first.FileOffset, first.Length);
        end = reader._file;
        return true;
    }

    private bool Effect(bool collect = false)
    {
        using var frame = Streams?.PushTemporary();
        if (!Take(0x24, out int header) || !AssetName(CoD5AssetTypePS3.fx, ReferenceWord(header)))
            return false;

        uint looping = Word(header + 0x10);
        uint oneShot = Word(header + 0x14);
        uint emission = Word(header + 0x18);
        ulong count = (ulong)looping + oneShot + emission;
        bool hasElements = Word(header + 0x20) != 0;
        if (!hasElements && count != 0 && !_xboxEffects)
            return InvalidEffect(header + 0x20, $"FX declares {count} elements without an element array.");
        int blockStart = (_block + 3) & ~3;
        int elements = _file, end = _file;
        if (count > uint.MaxValue || hasElements && !Array((uint)count, FxElementSize, out elements, out end))
            return false;
        List<WaWEffectElement>? records = collect ? new((int)count) : null;
        for (int element = elements; element < end; element += FxElementSize)
        {
            List<WaWEffectReference>? references = collect ? [] : null;
            int velocity = -1, appearance = -1;
            int velocityCount = _zone[element + 0xB6] + 1, appearanceCount = _zone[element + 0xB7] + 1;
            WaWEffectTrail? trail = null;
            if (Word(element + 0xB8) != 0 && !Array((uint)velocityCount, WaWEffectElement.VelocityStride, out velocity, out _) ||
                Word(element + 0xBC) != 0 && !Array((uint)appearanceCount, WaWEffectElement.AppearanceStride, out appearance, out _) ||
                !EffectVisuals(element, blockStart + element - elements, references))
                return false;
            int visualSlots = references?.Count ?? 0;
            if (!EffectString(element + 0xDC, WaWEffectReferenceKind.Effect, "On impact", references) ||
                !EffectString(element + 0xE0, WaWEffectReferenceKind.Effect, "On death", references) ||
                !EffectString(element + 0xE4, WaWEffectReferenceKind.Effect, "Emitted effect", references) ||
                (Word(element + 0xF8) != 0 && !EffectTrail(collect, out trail)))
                return false;

            if (records != null)
            {
                int index = records.Count;
                var group = index < looping ? WaWEffectElementGroup.Looping :
                    (uint)index < (ulong)looping + oneShot ? WaWEffectElementGroup.OneShot : WaWEffectElementGroup.Emission;
                records.Add(new WaWEffectElement(index, element, group, _zone[element + 0xB4], _zone[element + 0xB5],
                    Word(element), new WaWEffectTimeRange((int)Word(element + 0x28), (int)Word(element + 0x2C)),
                    new WaWEffectTimeRange((int)Word(element + 0x30), (int)Word(element + 0x34)),
                    group == WaWEffectElementGroup.Looping ? (int)Word(element + 4) : null,
                    group == WaWEffectElementGroup.Looping ? (int)Word(element + 8) : null, references!.AsReadOnly())
                {
                    VisualSlotCount = visualSlots,
                    VelocityOffset = velocity,
                    AppearanceOffset = appearance,
                    VelocityCount = velocity < 0 ? 0 : velocityCount,
                    AppearanceCount = appearance < 0 ? 0 : appearanceCount,
                    SpawnRange = FxRange(element + 0x0C), FadeIn = FxRange(element + 0x14), FadeOut = FxRange(element + 0x1C),
                    CullRadius = Single(element + 0x24), Origin = FxAxes(element + 0x38),
                    OffsetRadius = FxRange(element + 0x50), OffsetHeight = FxRange(element + 0x58),
                    Angles = FxAxes(element + 0x60), AngularVelocity = FxAxes(element + 0x78),
                    InitialRotation = FxRange(element + 0x90), Gravity = FxRange(element + 0x98),
                    Reflection = FxRange(element + 0xA0),
                    Atlas = new(_zone[element + 0xA8], _zone[element + 0xA9], _zone[element + 0xAA], _zone[element + 0xAB],
                        _zone[element + 0xAC], _zone[element + 0xAD], HalfWord(element + 0xAE)),
                    WindInfluence = Single(element + 0xB0),
                    CollisionMin = WaWGraphicsWorld.ReadVector(_zone[(element + 0xC4)..]),
                    CollisionMax = WaWGraphicsWorld.ReadVector(_zone[(element + 0xD0)..]),
                    EmissionDistance = FxRange(element + 0xE8), EmissionVariance = FxRange(element + 0xF0),
                    Trail = trail, SortOrder = _zone[element + 0xFC], LightingFraction = _zone[element + 0xFD],
                    UseItemClip = _zone[element + 0xFE],
                    SpawnCount = group == WaWEffectElementGroup.OneShot ? (int)Word(element + 4) : 0,
                    SpawnVariation = group == WaWEffectElementGroup.OneShot ? (int)Word(element + 8) : 0
                });
            }
        }
        if (records != null)
            _models!.Effect = new WaWEffect((int)looping, (int)oneShot, (int)emission, records.AsReadOnly())
            {
                Flags = Word(header + 4), TotalSize = Word(header + 8),
                LoopingLife = (int)Word(header + 12), Priority = _zone[header + 0x1C]
            };
        return true;
    }

    private bool EffectPointer(int field) => EffectPointer(field, out _);

    private bool EffectPointer(int field, out WaWEffectIdentity? target)
    {
        using var fixup = AssetPointer(field, CoD5AssetTypePS3.fx, out uint pointer);
        target = null;
        if (pointer < Insert)
        {
            if (_models != null && _models.EffectAliases.TryGetValue(pointer, out var resolved))
                target = resolved;
            return true;
        }

        // Insertion reserves a block 4 alias word before loading the temporary effect header.
        int aliasOffset = (_block + 3) & ~3;
        int start = _file;
        int nameIndex = _strings.Count;
        if (!ReserveAlias(pointer) || !Effect())
            return false;

        if (_models != null)
        {
            uint namePointer = Word(start);
            var name = namePointer == Inline ? _strings[nameIndex] : default;
            var identity = new WaWEffectIdentity(start,
                new WaWMenuText(namePointer, namePointer == Inline ? name.FileOffset : -1, name.Length));
            target = identity;
            if (pointer == Insert)
                _models.EffectAliases[WaWModelReadContext.Block4Pointer(aliasOffset)] = identity;
        }
        return true;
    }

    private bool ImpactEffects()
    {
        if (!Take(8, out int header) || !AssetName(CoD5AssetTypePS3.impactfx, ReferenceWord(header)))
            return false;
        if (Word(header + 4) == 0)
        {
            if (_models != null)
                _models.ImpactEffects = new WaWImpactEffects([]) { NamePointer = Word(header) };
            return true;
        }

        // Sixteen impact records, each with 31 surface and four flesh effect pointers.
        const int stride = WaWImpactEffects.SlotsPerRow * sizeof(uint);
        if (!Array(WaWImpactEffects.RowCount, stride, out int effects, out int end))
            return false;

        var rows = _models == null ? null : new WaWImpactEffectRow[WaWImpactEffects.RowCount];
        for (int row = effects; row < end; row += stride)
        {
            var slots = rows == null ? null : new WaWImpactEffectSlot[WaWImpactEffects.SlotsPerRow];
            for (int index = 0; index < WaWImpactEffects.SlotsPerRow; index++)
            {
                int field = row + index * sizeof(uint);
                uint pointer = Word(field);
                if (!EffectPointer(field, out var target))
                    return false;
                if (slots != null)
                    slots[index] = new WaWImpactEffectSlot(field, pointer, null, null) { Target = target };
            }
            if (rows != null)
            {
                int index = (row - effects) / stride;
                rows[index] = new WaWImpactEffectRow(index, System.Array.AsReadOnly(slots!));
            }
        }
        if (rows != null)
            _models!.ImpactEffects = new WaWImpactEffects(System.Array.AsReadOnly(rows)) { NamePointer = Word(header) };
        return true;
    }

    private bool EffectVisuals(int element, int elementBlock, List<WaWEffectReference>? references)
    {
        uint pointer = Word(element + 0xC0);
        byte type = _zone[element + 0xB4];
        uint count = _zone[element + 0xB5];
        if (type != 10 && count <= 1)
            return EffectVisual(type, element + 0xC0, elementBlock + 0xC0, "Visual 1", count == 0 ? null : references);
        if (pointer == 0)
            return true;
        int blockStart = (_block + 3) & ~3;
        if (!Array(count, type == 10 ? 8 : 4, out int visuals, out int end))
            return false;
        for (int visual = visuals; visual < end; visual += 4)
        {
            int index = (visual - visuals) / 4;
            string slot = references == null ? "" : type == 10
                ? $"Decal {index / 2 + 1}, material {index % 2 + 1}"
                : $"Visual {index + 1}";
            if (!EffectVisual(type, visual, blockStart + visual - visuals, slot, references))
                return false;
        }
        return true;
    }

    private bool EffectVisual(byte type, int field, int blockOffset, string slot, List<WaWEffectReference>? references)
    {
        uint pointer = Word(field);
        switch (type)
        {
            case 6:
                if (_xboxEffects && pointer >= Insert) return false;
                if (!ModelPointer(field, out var model))
                    return false;
                RecordEffectVisual(new WaWEffectReference(slot, field, WaWEffectReferenceKind.Model, pointer, model?.AssetName)
                    { NamePointer = model?.AssetNamePointer ?? 0, Model = model }, blockOffset, references);
                return true;
            case 7 or 8:
                return true;
            case 9:
                return EffectString(field, WaWEffectReferenceKind.SoundAlias, slot, references, includeEmpty: true);
            case 11:
                return EffectString(field, WaWEffectReferenceKind.Effect, slot, references, includeEmpty: true);
            default:
                if (_xboxEffects)
                    return pointer < Insert || Take(0x60, out int header) &&
                        !_zone.Slice(header + 4, 0x5C).ContainsAnyExcept((byte)0) && XString(Word(header));
                int body = _file;
                if (!MaterialPointer(field, out var material))
                    return false;
                RecordEffectVisual(new WaWEffectReference(slot, field, WaWEffectReferenceKind.Material, pointer, material.Name)
                    { NamePointer = pointer >= Insert ? Word(body) : 0, Material = material }, blockOffset, references);
                return true;
        }
    }

    private void RecordEffectVisual(WaWEffectReference reference, int blockOffset, List<WaWEffectReference>? references)
    {
        references?.Add(reference);
        if (_models != null && reference.Pointer != 0)
            _models.EffectVisualSlots[WaWModelReadContext.Block4Pointer(blockOffset)] = reference;
    }

    private bool EffectString(int field, WaWEffectReferenceKind kind, string slot,
        List<WaWEffectReference>? references, bool includeEmpty = false)
    {
        uint pointer = ReferenceWord(field);
        int nameIndex = _strings.Count;
        var type = kind == WaWEffectReferenceKind.SoundAlias ? CoD5AssetTypePS3.sound : CoD5AssetTypePS3.fx;
        if (!AssetName(type, pointer, lookup: true))
            return false;
        if (references != null && (includeEmpty || pointer != 0))
            references.Add(new WaWEffectReference(slot, field, kind, pointer,
                _strings.Count > nameIndex ? ReadModelString(nameIndex) : null));
        return true;
    }

    private WaWEffectRange FxRange(int offset) => new(Single(offset), Single(offset + 4));
    private WaWEffectAxes FxAxes(int offset) => new(FxRange(offset), FxRange(offset + 8), FxRange(offset + 16));

    private bool EffectTrail(bool collect, out WaWEffectTrail? result)
    {
        result = null;
        if (!Align(4) || !TakeBlock(0x1C, out int trail))
            return false;
        uint vertices = Word(trail + 0x0C), indices = Word(trail + 0x14);
        int vertexOffset = -1, indexOffset = -1;
        if (!_xboxEffects && vertices != 0 && Word(trail + 0x10) == 0)
            return InvalidEffect(trail + 0x10, $"FX trail declares {vertices} vertices without a vertex array.");
        if (!_xboxEffects && indices != 0 && Word(trail + 0x18) == 0)
            return InvalidEffect(trail + 0x18, $"FX trail declares {indices} indices without an index array.");
        if (Word(trail + 0x10) != 0 && !Array(vertices, WaWEffectTrail.VertexStride, out vertexOffset, out _) ||
            Word(trail + 0x18) != 0 && !Array(indices, 2, out indexOffset, out _))
            return false;
        if (!_xboxEffects)
        {
            for (int i = 0; i < indices; i++)
            {
                int field = indexOffset + 2 * i;
                ushort vertex = HalfWord(field);
                if (vertex >= vertices)
                    return InvalidEffect(field, $"FX trail index {i} selects vertex {vertex} with only {vertices} vertices.");
            }
        }
        if (collect)
            result = new(trail, (int)Word(trail), (int)Word(trail + 4), (int)Word(trail + 8),
                vertexOffset, (int)vertices, indexOffset, (int)indices);
        return true;
    }

    private bool InvalidEffect(int offset, string message)
    {
        if (_models != null)
            _models.ReadFailure = new(offset, message);
        return false;
    }

    private bool SoundPointer(int field)
    {
        using var fixup = AssetPointer(field, CoD5AssetTypePS3.sound, out uint pointer);
        if (pointer < Insert)
            return true;
        return ReserveAlias(pointer) && Sound();
    }

    private bool Sound(bool collect = false)
    {
        using var frame = Streams?.PushTemporary();
        const int aliasSize = 0xB8;
        if (!Take(0x0C, out int sound) || !AssetName(CoD5AssetTypePS3.sound, ReferenceWord(sound)))
            return false;
        uint pointer = ReferenceWord(sound + 4);
        uint count = Word(sound + 8);
        if (pointer != Inline)
        {
            if (collect)
                _models!.Sound = new WaWSoundAliasList(count, pointer, []);
            return pointer != Insert;
        }
        int blockStart = (_block + 3) & ~3;
        if (!Array(count, aliasSize, out int aliases, out int end))
            return false;
        List<WaWSoundAlias>? records = _models != null ? new((int)count) : null;
        for (int entry = aliases; entry < end; entry += aliasSize)
        {
            uint namePointer = ReferenceWord(entry);
            if (!SoundString(namePointer, out string? name) || !MenuText(ReferenceWord(entry + 8), out var subtitle) ||
                !MenuText(ReferenceWord(entry + 12), out var secondary) || !MenuText(ReferenceWord(entry + 16), out var chain))
                return false;
            uint filePointer = ReferenceWord(entry + 0x14);
            WaWSoundFile? file = null;
            if (filePointer == Inline && !SoundFile(out file) || filePointer == Insert)
                return false;
            records?.Add(new WaWSoundAlias(entry, name,
                BitConverter.UInt32BitsToSingle(Word(entry + 0x1C)), BitConverter.UInt32BitsToSingle(Word(entry + 0x20)),
                BitConverter.UInt32BitsToSingle(Word(entry + 0x24)), BitConverter.UInt32BitsToSingle(Word(entry + 0x28)),
                Word(entry + 0x84), filePointer, file)
            {
                NamePointer = namePointer, SubtitleSource = subtitle, SecondarySource = secondary, ChainSource = chain,
                NameHash = Word(entry + 0x04),
                Sequence = Word(entry + 0x18),
                DistanceMin = Single(entry + 0x2C),
                DistanceMax = Single(entry + 0x30),
                ReverbDistanceMax = Single(entry + 0x34),
                SlavePercentage = Single(entry + 0x38),
                Probability = Single(entry + 0x3C),
                LfePercentage = Single(entry + 0x40),
                CenterPercentage = Single(entry + 0x44),
                EnvelopeMin = Single(entry + 0x48),
                EnvelopeMax = Single(entry + 0x4C),
                EnvelopePercentage = Single(entry + 0x50),
                PriorityMin = Single(entry + 0x54),
                PriorityMax = Single(entry + 0x58),
                PriorityThresholdMin = Single(entry + 0x5C),
                PriorityThresholdMax = Single(entry + 0x60),
                ReverbSend = Single(entry + 0x64),
                Word68 = Word(entry + 0x68),
                Word6C = Word(entry + 0x6C),
                OcclusionLevel = Single(entry + 0x70),
                OcclusionWetDry = Single(entry + 0x74),
                MoveTime = Word(entry + 0x78),
                StartDelay = Word(entry + 0x7C),
                SpeakerMap = Word(entry + 0x80),
                VolumeFalloffCurve = Word(entry + 0x88),
                ReverbFalloffCurve = Word(entry + 0x8C),
                VolumeMinFalloffCurve = Word(entry + 0x90),
                ReverbMinFalloffCurve = Word(entry + 0x94),
                LimitType = Word(entry + 0x98),
                Word9C = Word(entry + 0x9C),
                EntityLimitCount = Word(entry + 0xA0),
                WordA4 = Word(entry + 0xA4),
                RandomizeType = Word(entry + 0xA8),
                WordAC = Word(entry + 0xAC),
                WordB0 = Word(entry + 0xB0),
                WordB4 = Word(entry + 0xB4),
            });
        }
        if (records != null)
        {
            var shared = records.AsReadOnly();
            _models!.SoundAliasArrays[WaWModelReadContext.Block4Pointer(blockStart)] = shared;
            if (collect)
                _models.Sound = new WaWSoundAliasList(count, pointer, shared);
        }
        return true;
    }

    private bool SoundFile(out WaWSoundFile? result)
    {
        result = null;
        int blockStart = (_block + 3) & ~3;
        if (!Align(4) || !TakeBlock(0x14, out int file))
            return false;
        byte type = _zone[file];
        if (type == 1)
        {
            using var fixup = AssetPointer(file + 4, CoD5AssetTypePS3.loaded_sound, out uint pointer);
            if (!LoadedSound(pointer, out var sound))
                return false;
            if (_models != null)
            {
                result = new WaWSoundFile(type, null, sound?.Name, sound?.EmbeddedBytes)
                {
                    Exists = _zone[file + 1] != 0, Loaded = sound,
                    LoadedSoundPointer = pointer, NamePointer = sound?.NamePointer ?? 0, EmbeddedOffset = sound?.EmbeddedOffset
                };
                uint slot = WaWModelReadContext.Block4Pointer(blockStart + 4);
                if (sound != null)
                    _models.LoadedSounds[slot] = sound;
                else if (pointer != 0)
                    _models.LoadedSoundSlots[slot] = pointer;
            }
        }
        else
        {
            uint directoryPointer = ReferenceWord(file + 8);
            uint namePointer = ReferenceWord(file + 0x0C);
            if (!SoundString(directoryPointer, out string? directory) || !SoundString(namePointer, out string? name))
                return false;
            uint raw = ReferenceWord(file + 0x10);
            WaWPrimedSound? prime = null;
            uint? embeddedBytes = null;
            int? embeddedOffset = null;
            if (raw == Inline)
            {
                // The header and filename allocate in block 4. The payload uses block 6.
                int primeBlock = (_block + 3) & ~3;
                if (!Align(4) || !TakeBlock(0x0C, out int header) || !SoundString(ReferenceWord(header), out string? blobName))
                    return false;
                if (Word(header + 4) != 0)
                {
                    embeddedBytes = Word(header + 8);
                    embeddedOffset = _file;
                    if (!TakeBuffer(embeddedBytes.Value, 2048))
                        return false;
                }
                if (_models != null)
                {
                    prime = new(Word(header), blobName, Word(header + 4), Word(header + 8), embeddedOffset);
                    _models.PrimedSounds[WaWModelReadContext.Block4Pointer(primeBlock)] = prime;
                }
            }
            else if (raw == Insert)
            {
                return false;
            }
            if (_models != null)
                result = new WaWSoundFile(type, directory, name, embeddedBytes)
                {
                    Exists = _zone[file + 1] != 0, StreamHash = Word(file + 4), PrimePointer = raw, Prime = prime,
                    DirectoryPointer = directoryPointer, NamePointer = namePointer, EmbeddedOffset = embeddedOffset
                };
        }
        if (result != null)
            _models!.SoundFiles[WaWModelReadContext.Block4Pointer(blockStart)] = result;
        return true;
    }

    private bool StandaloneLoadedSound()
    {
        if (!LoadedSound(Inline, out var sound))
            return false;
        if (_models != null)
            _models.LoadedSound = sound;
        return true;
    }

    private bool LoadedSound(uint pointer, out WaWLoadedSound? result)
    {
        using var frame = Streams?.PushTemporary();
        result = null;
        if (pointer < Insert)
            return true;
        int blockStart = (_block + 3) & ~3;
        if (!ReserveAlias(pointer) || !Take(0x28, out int header) || !SoundString(ReferenceWord(header), out string? name))
            return false;
        int data = header + 4;
        uint? embeddedBytes = Word(data + 0x20) != 0 ? Word(data) : null;
        int? embeddedOffset = embeddedBytes.HasValue ? _file : null;
        int table = -1;
        uint count = Word(data + 0x18);
        if (embeddedBytes is uint bytes && !TakeBuffer(bytes, 128) ||
            Word(data + 0x1C) != 0 && !Array(count, 4, out table, out _))
            return false;
        if (_models != null)
        {
            var words = new uint[table < 0 ? 0 : count];
            for (int i = 0; i < words.Length; i++) words[i] = Word(table + i * 4);
            result = new WaWLoadedSound(name, Word(header), embeddedBytes, embeddedOffset)
            {
                DataSize = Word(data), BufferPointer = Word(data + 0x20), TablePointer = Word(data + 0x1C),
                HeaderWords = [Word(data + 4), Word(data + 8), Word(data + 12), Word(data + 16), Word(data + 20)],
                Table = System.Array.AsReadOnly(words),
                TableOffset = table < 0 ? null : table, TableCount = count
            };
            if (pointer == Insert)
                _models.LoadedSounds[WaWModelReadContext.Block4Pointer(blockStart)] = result;
        }
        return true;
    }

    private bool SoundString(uint pointer, out string? name)
    {
        name = null;
        int index = _strings.Count;
        if (!XString(pointer))
            return false;
        if (_models != null && _strings.Count > index)
            name = ReadModelString(index);
        return true;
    }

    private bool Animation()
    {
        if (!Take(0x5C, out int header) || !XString(ReferenceWord(header)))
            return false;
        ushort frames = HalfWord(header + 0x0E);
        byte boneCount = _zone[header + 0x1D];
        byte notifyCount = _zone[header + 0x1E];
        int indexSize = frames > byte.MaxValue ? 2 : 1;
        int bones = -1, notifies = -1;
        WaWXAnimRootStream translation = default, rotation = default;
        bool success = (Word(header + 0x34) == 0 || Array(boneCount, 2, out bones, out _, 2)) &&
            (Word(header + 0x54) == 0 || Array(notifyCount, 8, out notifies, out _)) &&
            (Word(header + 0x58) == 0 || AnimationDelta(indexSize, out translation, out rotation));
        if (!success ||
            !AnimationArray(header, 0x38, HalfWord(header + 4), 1, out int bytes) ||
            !AnimationArray(header, 0x3C, HalfWord(header + 6), 2, out int shorts) ||
            !AnimationArray(header, 0x40, HalfWord(header + 8), 4, out int ints) ||
            !AnimationArray(header, 0x44, Word(header + 0x24), 2, out int randomShorts) ||
            !AnimationArray(header, 0x48, HalfWord(header + 10), 1, out int randomBytes) ||
            !AnimationArray(header, 0x4C, HalfWord(header + 12), 4, out int randomInts) ||
            !AnimationArray(header, 0x50, Word(header + 0x28), indexSize, out int indices))
            return false;
        if (_models != null)
        {
            var boneInfo = new WaWXAnimBone[bones >= 0 ? boneCount : 0];
            for (int i = 0; i < boneInfo.Length; i++)
                boneInfo[i] = new WaWXAnimBone(HalfWord(bones + 2 * i));
            var notifyInfo = new WaWXAnimNotify[notifies >= 0 ? notifyCount : 0];
            for (int i = 0; i < notifyInfo.Length; i++)
            {
                int item = notifies + 8 * i;
                notifyInfo[i] = new WaWXAnimNotify(HalfWord(item), BitConverter.UInt32BitsToSingle(Word(item + 4)));
            }
            _models.Animation = new WaWXAnim(frames, BitConverter.UInt32BitsToSingle(Word(header + 0x2C)),
                _zone[header + 0x10] != 0, _zone[header + 0x11] != 0,
                boneCount, notifyCount, System.Array.AsReadOnly(boneInfo), System.Array.AsReadOnly(notifyInfo))
            {
                Streams = new WaWXAnimStreams(header, bytes, shorts, ints, randomShorts, randomBytes, randomInts, indices, translation, rotation),
                UsesBindTranslationOffsets = _zone[header + 0x1F] == 2, AssetType = _zone[header + 0x1F],
                Frequency = Single(header + 0x30), TrackGroupCounts = System.Array.AsReadOnly(_zone.Slice(header + 0x12, 11).ToArray())
            };
        }
        return true;
    }

    private bool AnimationArray(int header, int pointer, uint count, int width, out int offset)
    {
        offset = -1;
        uint value = Word(header + pointer);
        if (value == 0)
            return true;
        if (!Array(count, width, out int start, out _, width))
            return false;
        if (value == Inline)
            offset = start;
        return true;
    }

    private bool AnimationDelta(int indexSize, out WaWXAnimRootStream move, out WaWXAnimRootStream turn)
    {
        move = turn = default;
        if (!Align(4) || !TakeBlock(8, out int delta))
            return false;
        if (Word(delta) != 0)
        {
            if (!Align(4) || !TakeBlock(4, out int translation))
                return false;
            uint count = HalfWord(translation);
            if (count == 0)
            {
                if (!TakeBlock(12, out int values))
                    return false;
                move = new WaWXAnimRootStream(values, 0, values, 1, 4);
            }
            else
            {
                if (!TakeBlock(28, out int frames) || !TakeBlock((int)(count + 1) * indexSize, out int keys))
                    return false;
                int width = _zone[translation + 2] == 0 ? 2 : 1;
                int values = -1;
                if (Word(frames + 24) != 0 && !Array(count + 1, 3 * width, out values, out _, width == 2 ? 4 : 1))
                    return false;
                move = new WaWXAnimRootStream(frames, keys, values, (int)count + 1, width);
            }
        }

        if (Word(delta + 4) == 0)
            return true;
        if (!Align(4) || !TakeBlock(4, out int rotation))
            return false;
        uint rotations = HalfWord(rotation);
        if (rotations == 0)
        {
            if (!TakeBlock(4, out int value))
                return false;
            turn = new WaWXAnimRootStream(value, 0, value, 1, 2);
            return true;
        }
        if (!TakeBlock(4, out int quaternionFrames) || !TakeBlock((int)(rotations + 1) * indexSize, out int indices))
            return false;
        int samples = -1;
        if (Word(quaternionFrames) != 0 && !Array(rotations + 1, 4, out samples, out _))
            return false;
        turn = new WaWXAnimRootStream(quaternionFrames, indices, samples, (int)rotations + 1, 2);
        return true;
    }

    private bool Strings(int header, ReadOnlySpan<int> fields)
    {
        foreach (int field in fields)
            if (!XString(ReferenceWord(header + field)))
                return false;
        return true;
    }

    private bool AssetName(CoD5AssetTypePS3 type, uint pointer, bool lookup = false) =>
        AssetName(type, pointer, out _, lookup);

    private bool AssetName(CoD5AssetTypePS3 type, uint pointer, out WaWMenuText name, bool lookup)
    {
        if (!MenuText(pointer, out name))
            return false;
        if (pointer != 0)
            _namedAssets?.Add(new WaWNamedAsset(type, name, lookup));
        return true;
    }

    private bool XString(uint pointer)
    {
        Streams?.RecordReference(pointer);
        if (pointer != Inline)
            return pointer != Insert;
        int length = _zone.Slice(_file, Math.Min(16_384, _zone.Length - _file)).IndexOf((byte)0);
        int start = _block;
        if (length < 0 || !TakeBlock(length + 1, out int file))
            return false;
        _strings.Add(new WaWTechSetString(file, start, length));
        return true;
    }

    private bool ReserveAlias(uint pointer) => pointer != Insert || (Align(4) && Allocate(4));

    private bool Array(uint count, int stride, out int start, out int end, int alignment = 4)
    {
        start = end = _file;
        if (count > (uint)(_zone.Length - _file) / stride)
            return FailedRead((long)count * stride);
        if (!Align(alignment) ||
            !TakeBlock((int)count * stride, out start))
            return false;
        end = _file;
        return true;
    }

    private bool Align(int alignment)
    {
        Streams?.Relocation?.Align(_block, alignment);
        return Allocate((-_block) & (alignment - 1));
    }

    private bool Allocate(int size)
    {
        if (size > _blockLimit - _block)
        {
            if (_models != null)
                _models.ReadFailure = new(_file, $"Block 4 needs 0x{size:X} bytes at 0x{_block:X}, with 0x{_blockLimit - _block:X} available.");
            return false;
        }
        _block += size;
        return true;
    }

    private bool TakeBlock(int size, out int offset)
    {
        if (!ReadBytes(size, out offset) || !Allocate(size))
            return false;
        Streams?.MapFields(offset, _block - size, size);
        return true;
    }

    // A non-null runtime pointer reserves memory, without consuming packed bytes.
    private void Runtime(int field, long count, long stride, int alignment = 4)
    {
        if (Streams != null && Word(field) != 0)
            Streams.AllocateRuntime(count, stride, alignment, field);
    }

    private bool TakeBuffer(long size, int alignment, int block = 6) =>
        TakeBuffer(size, alignment, out _, block);

    private bool TakeBuffer(long size, int alignment, out long start, int block = 6)
    {
        start = _models?.AllocateBuffer(block, size, alignment, _file) ?? -1;
        if (size > int.MaxValue) return FailedRead(size);
        return ReadBytes((int)size, out _);
    }

    private bool FailedRead(long size)
    {
        if (_models != null)
            _models.ReadFailure = new(_file, $"Read requested 0x{size:X} bytes with 0x{_zone.Length - _file:X} remaining.");
        return false;
    }

    // Fixed asset headers live in the current temporary frame.
    private bool Take(int size, out int offset)
    {
        Streams?.Allocate(0, size, 4, _file);
        return ReadBytes(size, out offset);
    }

    private bool ReadBytes(int size, out int offset)
    {
        offset = _file;
        if (size > _zone.Length - _file)
            return FailedRead(size);
        _file += size;
        return true;
    }

    private uint Word(int offset) => BinaryPrimitives.ReadUInt32BigEndian(_zone[offset..]);
    private uint ReferenceWord(int field)
    {
        uint pointer = Word(field);
        Streams?.Relocation?.Reference(field, pointer);
        return pointer;
    }
    private WaWZoneStreams.AliasWrite? AssetPointer(int field, CoD5AssetTypePS3 type, out uint pointer)
    {
        pointer = Word(field);
        return Streams?.BeginAlias(pointer, field, _block, _file, type.ToString());
    }

    private ushort HalfWord(int offset) => BinaryPrimitives.ReadUInt16BigEndian(_zone[offset..]);
}
