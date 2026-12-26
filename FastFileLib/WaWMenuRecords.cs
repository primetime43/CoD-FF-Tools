namespace FastFileLib;

public readonly record struct WaWMenuText(uint Pointer, int InlineOffset, int InlineLength);

public enum WaWMenuVisibility
{
    Visible,
    Hidden,
    RuntimeConditional
}

public enum WaWMenuVariable
{
    DvarBool = 0x1D,
    DvarFloat = 0x1E,
    DvarString = 0x1F,
    LocalInt = 0x3A,
    LocalString = 0x3D
}

public readonly record struct WaWMenuComparison(WaWMenuVariable Variable, WaWMenuText Name,
    bool Equal, float? Number, WaWMenuText Text);

public readonly record struct WaWMenuSlider(WaWMenuText Dvar, float Minimum, float Maximum, float Default);

public readonly record struct WaWMenuKey(int Key, WaWMenuText Script);
public readonly record struct WaWMenuColumn(int Position, int Width, int MaxChars, int Alignment);
public sealed record WaWMenuListBox(int Offset, IReadOnlyList<int> PositionWords, float ElementWidth, float ElementHeight,
    int ElementStyle, int ColumnCount, IReadOnlyList<WaWMenuColumn> Columns, WaWMenuText OnDoubleClick,
    bool NotSelectable, bool NoScrollBars, bool UsePaging, System.Numerics.Vector4 SelectBorder,
    System.Numerics.Vector4 DisableColor, System.Numerics.Vector4 FocusColor, WaWModelMaterial SelectIcon,
    WaWModelMaterial Background, WaWModelMaterial Highlight);
public readonly record struct WaWMenuToken(int Slot, uint Kind, uint Type, uint Value, WaWMenuText Text)
{
    internal bool IsOperator(uint type) => Kind == 0 && Type == type;
    internal bool IsString => Kind == 1 && Type == 2 && Text.Pointer != 0;
}
public sealed record WaWMenuStatement(int FieldOffset, uint DeclaredCount, IReadOnlyList<WaWMenuToken> Tokens);
public sealed record WaWMenuChoice(WaWMenuText Label, WaWMenuText Text, float Value);
public sealed record WaWMenuChoices(int Count, bool UsesStrings, IReadOnlyList<WaWMenuChoice> Slots);
public readonly record struct WaWMenuEditField(float Minimum, float Maximum, float Default, float Range,
    int MaxChars, int NextFieldChars, int MaxPaintChars, int PaintOffset);

public sealed record WaWMenuItem(int Slot, int Offset, WaWMenuText Name, WaWMenuText Text)
{
    public WaWModelMaterial Background { get; init; }
    public WaWMenuVisibility Visibility { get; init; }
    public WaWMenuText TextExpression { get; init; }
    public WaWMenuText Group { get; init; }
    public WaWMenuText Action { get; init; }
    public WaWMenuText OnFocus { get; init; }
    public WaWMenuText LeaveFocus { get; init; }
    public bool CanShowOnFocus { get; init; }
    public IReadOnlyList<WaWMenuComparison>? VisibilityConditions { get; init; }
    public WaWMenuSlider? Slider { get; init; }
    public uint Type { get; init; }
    public WaWMenuText MouseEnterText { get; init; }
    public WaWMenuText MouseExitText { get; init; }
    public WaWMenuText MouseEnter { get; init; }
    public WaWMenuText MouseExit { get; init; }
    public WaWMenuText OnAccept { get; init; }
    public WaWMenuText Dvar { get; init; }
    public WaWMenuText DvarTest { get; init; }
    public WaWMenuText OnSelectionChange { get; init; }
    public WaWMenuText EnableDvar { get; init; }
    public WaWMenuText EnumDvar { get; init; }
    public WaWMenuEditField? EditField { get; init; }
    public WaWMenuChoices? Choices { get; init; }
    public WaWMenuListBox? ListBox { get; init; }
    public IReadOnlyList<WaWMenuKey> Keys { get; init; } = [];
    public IReadOnlyList<WaWMenuStatement> Statements { get; init; } = [];
}

public sealed record WaWMenu(int StartOffset, int EndOffset, WaWMenuText Name, IReadOnlyList<WaWMenuItem> Items)
{
    public uint DeclaredItems { get; init; }
    public IReadOnlyList<uint> ItemPointers { get; init; } = [];
    public WaWModelMaterial Background { get; init; }
    public WaWMenuText OnEscape { get; init; }
    public WaWMenuText Group { get; init; }
    public WaWMenuText Font { get; init; }
    public WaWMenuText OnOpen { get; init; }
    public WaWMenuText OnFocus { get; init; }
    public WaWMenuText OnClose { get; init; }
    public WaWMenuText AllowedBinding { get; init; }
    public WaWMenuText SoundName { get; init; }
    public IReadOnlyList<WaWMenuKey> Keys { get; init; } = [];
    public IReadOnlyList<WaWMenuStatement> Statements { get; init; } = [];
}

public readonly record struct WaWMenuSlot(int BlockOffset, uint Pointer, WaWMenu? Menu);

public sealed record WaWMenuList(int DeclaredCount, int HeaderEndOffset, IReadOnlyList<WaWMenuSlot> Slots);
