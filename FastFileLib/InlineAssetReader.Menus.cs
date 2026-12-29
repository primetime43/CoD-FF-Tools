using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal sealed partial class InlineAssetReader
{
    internal bool HasLocalMenu { get; private set; }
    internal bool CollectMenus { get; init; }
    private bool CollectMenuData => CollectGraphics || CollectMenus;
    internal WaWMenuList? PreviewMenuList { get; private set; }
    internal int MenuArrayBlock { get; private set; }

    private string MenuList()
    {
        HasLocalMenu = false;
        int h = Temporary(12);
        string name = Name(h);
        int headerEnd = _cursor;
        if (wii && game == GameVersion.WaW && Word(h + 4) == 0 && Word(h + 8) == Inline)
        {
            // An empty inline pointer array still aligns the stream before the next menu list.
            Block?.Allocate(_cursor, 0);
            MenuArrayBlock = Block?.Cursor ?? 0;
            if (CollectMenuData) PreviewMenuList = new(0, headerEnd, []);
            return name;
        }
        int menus = CountedArray(h + 4, 4);
        int end = _cursor;
        MenuArrayBlock = (Block?.Cursor ?? 0) - (end - menus);
        var slots = CollectMenuData ? new WaWMenuSlot[(end - menus) / 4] : null;
        for (int p = menus; p < end; p += 4)
        {
            uint pointer = Pointer(p, "menu", asset: true);
            var menu = pointer >= Insert ? Menu() : null;
            if (slots != null) slots[(p - menus) / 4] = new(-1, pointer, menu);
        }
        if (slots != null) PreviewMenuList = new(slots.Length, headerEnd, Array.AsReadOnly(slots));
        return name;
    }

    private int BackgroundOffset => wii ? 0x58 : pc ? 0x98 : 0xA4;

    private WaWMenuText MenuString(int field)
    {
        int offset = _cursor;
        uint pointer = Pointer(field, "string");
        string text = Text(pointer);
        return new(pointer, pointer == Inline ? offset : -1, text.Length);
    }

    private WaWModelMaterial Window(int h, out WaWMenuText name, out WaWMenuText group)
    {
        name = MenuString(h);
        group = MenuString(h + (wii ? 0x2C : 0x34));
        return MaterialBinding(Pointer(h + BackgroundOffset, "material", asset: true));
    }

    private WaWMenu? Menu()
    {
        int size = wii ? 0xC8 : pc ? 0x120 : Cod4 ? 0x134 : 0x138;
        int h = Temporary(size);
        var background = Window(h, out var name, out var group);
        Block?.NamedAsset(CoD5AssetTypePS3.menu, name);
        HasLocalMenu |= Block?.IsLocalMenuName(name) == true;
        var font = MenuString(h + BackgroundOffset + 4);
        int open = h + size - (wii ? 0x44 : 0x5C);
        var onOpen = MenuString(open);
        var onFocus = MenuString(open + 4);
        var onClose = MenuString(open + 8);
        var onEscape = MenuString(open + 12);
        var keys = Keys(open + 16);
        List<WaWMenuStatement>? statements = CollectMenuData ? [] : null;
        Statement(open + 20, statements);
        var allowed = MenuString(open + 28);
        var sound = MenuString(open + 32);
        Statement(h + size - 20, statements);
        Statement(h + size - 12, statements);

        uint count = Word(h + BackgroundOffset + 12);
        uint items = Word(h + size - 4);
        Require(items == Inline || items == 0 && count == 0);
        int list = Take(count, 4);
        int end = _cursor;
        var pointers = CollectMenuData ? new uint[count] : null;
        List<WaWMenuItem>? records = CollectMenuData ? [] : null;
        for (int p = list; p < end; p += 4)
        {
            uint pointer = Word(p);
            Require(pointer is 0 or Inline);
            int slot = (p - list) / 4;
            if (pointers != null) pointers[slot] = pointer;
            if (pointer == Inline) MenuItem(slot, records);
        }
        return records == null ? null : new WaWMenu(h, _cursor, name, records.AsReadOnly())
        {
            DeclaredItems = count, ItemPointers = Array.AsReadOnly(pointers!), Background = background, Group = group,
            Font = font, OnOpen = onOpen, OnFocus = onFocus, OnClose = onClose, OnEscape = onEscape,
            AllowedBinding = allowed, SoundName = sound, Keys = keys, Statements = statements!.AsReadOnly()
        };
    }

    private IReadOnlyList<WaWMenuKey> Keys(int field)
    {
        List<WaWMenuKey>? keys = null;
        while (Word(field) != 0)
        {
            int key = Take(12);
            var action = MenuString(key + 4);
            if (CollectMenuData) (keys ??= []).Add(new((int)Word(key), action));
            field = key + 8;
        }
        return keys == null ? [] : keys.AsReadOnly();
    }

    private void Statement(int field, List<WaWMenuStatement>? statements)
    {
        uint count = Word(field);
        if (Word(field + 4) == 0)
        {
            if (count != 0) statements?.Add(new(field, count, []));
            return;
        }
        int entries = Take(count, 4);
        int end = _cursor;
        List<WaWMenuToken>? tokens = statements == null ? null : [];
        for (int p = entries; p < end; p += 4)
        {
            if (Pointer(p, "token") != Inline) continue;
            int token = Take(12, kind: "token");
            uint kind = Word(token), type = Word(token + 4);
            Require(kind <= 1);
            var operand = kind == 1 && type == 2 ? MenuString(token + 8) : default;
            tokens?.Add(new((p - entries) / 4, kind, type, Word(token + 8), operand));
        }
        statements?.Add(new(field, count, tokens!.AsReadOnly()));
    }

    private void MenuItem(int slot, List<WaWMenuItem>? records)
    {
        int size = wii ? 0x120 : pc ? 0x178 : Cod4 ? 0x1D4 : 0x1D8;
        int h = Take(size);
        var background = Window(h, out var name, out var group);
        int text = h + (wii ? 0x88 : pc ? 0xE0 : 0x134);
        uint type = wii ? data[h + 0x70] : Word(text - 44);
        var label = MenuString(text);
        int keys = h + size - (pc || wii ? 0x60 : 0x6C);
        Span<WaWMenuText> actions = stackalloc WaWMenuText[11];
        for (int p = text + 12; p < keys; p += 4) actions[(p - text - 12) / 4] = MenuString(p);
        var handlers = Keys(keys);
        var enable = MenuString(keys + 4);
        Require(Pointer(keys + 12, "sound", asset: true) < Insert); // Inline focus sounds have a separate layout.
        WaWMenuEditField? edit = null;
        WaWMenuText enumDvar = default;
        uint typeData = Word(h + size - 72);
        if (typeData != 0)
        {
            // Only the enum arm uses a packed string. Other variants use this word as a presence flag.
            switch (type)
            {
                case 0 or 4 or 9 or 10 or 11 or 14 or 16 or 17 or 18 or 22 or 23:
                    int e = Take(32);
                    if (records != null)
                        edit = new(Float(e), Float(e + 4), Float(e + 8), Float(e + 12),
                            (int)Word(e + 16), (int)Word(e + 20), (int)Word(e + 24), (int)Word(e + 28));
                    break;
                case 6:
                    ListBox();
                    break;
                case 12:
                    // Two arrays of strings, then numeric options and the count/flags.
                    int multi = Take(wii ? 100 : 392);
                    int end = multi + (wii ? 64 : 256);
                    for (int p = multi; p < end; p += 4) ReadText(p);
                    break;
                case 13:
                    enumDvar = MenuString(h + size - 72);
                    break;
                default:
                    Require(typeData < Insert);
                    break;
            }
        }
        int visible = h + size - 64;
        List<WaWMenuStatement>? statements = records == null ? null : [];
        for (int p = visible; p < h + size; p += 8) Statement(p, statements);
        if (records == null) return;
        var condition = statements!.FirstOrDefault(s => s.FieldOffset == visible);
        var literal = Literal(condition);
        bool? enabled = literal is { Kind: 1, Type: 0 } value ? value.Value != 0 : null;
        var visibility = (Word(h + (wii ? 0x40 : 0x50)) & 4) == 0 || enabled == false
            ? WaWMenuVisibility.Hidden : condition != null && enabled == null
                ? WaWMenuVisibility.RuntimeConditional : WaWMenuVisibility.Visible;
        var expression = statements!.FirstOrDefault(s => s.FieldOffset == visible + 8);
        records.Add(new(slot, h, name, label)
        {
            Background = background, Type = type, Group = group, Visibility = visibility, CanShowOnFocus = enabled != false,
            TextExpression = Literal(expression)?.Text ?? default,
            VisibilityConditions = condition is { DeclaredCount: >= 4 and <= 64 } && condition.Tokens.Count == condition.DeclaredCount
                ? WaWPs3AssetReader.ReadComparisons(condition.Tokens.ToArray()) : null,
            MouseEnterText = actions[0], MouseExitText = actions[1], MouseEnter = actions[2], MouseExit = actions[3],
            Action = actions[4], OnAccept = actions[5], OnFocus = actions[6], LeaveFocus = actions[7], Dvar = actions[8],
            DvarTest = actions[9], OnSelectionChange = actions[10], EnableDvar = enable, EnumDvar = enumDvar,
            Keys = handlers, Statements = statements!.AsReadOnly(), EditField = edit,
            Slider = type == 10 && edit is { } range && actions[8].Pointer != 0 && float.IsFinite(range.Maximum - range.Minimum)
                && range.Minimum < range.Maximum && range.Default >= range.Minimum && range.Default <= range.Maximum
                ? new(actions[8], range.Minimum, range.Maximum, range.Default) : null
        });

        float Float(int field) => BitConverter.UInt32BitsToSingle(Word(field));

        static WaWMenuToken? Literal(WaWMenuStatement? statement) => statement?.Tokens switch
        {
            [var token] when statement.DeclaredCount == 1 => token,
            [var open, var token] when statement.DeclaredCount == 2 && open.IsOperator(0x10) => token,
            [var open, var token, var close] when statement.DeclaredCount == 3 && open.IsOperator(0x10) && close.IsOperator(1) => token,
            _ => null
        };
    }

    private void ListBox()
    {
        int size = wii ? 160 : pc ? 364 : Cod4 ? 360 : 384;
        int list = Take(size);
        ReadText(list + (wii ? 128 : pc ? 288 : 308));
        for (int p = list + size - (Cod4 ? 4 : 12); p < list + size; p += 4)
            if (Pointer(p, "material", asset: true) >= Insert) Material();
    }
}
