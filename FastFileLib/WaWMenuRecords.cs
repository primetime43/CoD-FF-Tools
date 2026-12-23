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
}

public sealed record WaWMenu(int StartOffset, int EndOffset, WaWMenuText Name, IReadOnlyList<WaWMenuItem> Items)
{
    public WaWModelMaterial Background { get; init; }
    public WaWMenuText OnEscape { get; init; }
}

public readonly record struct WaWMenuSlot(int BlockOffset, uint Pointer, WaWMenu? Menu);

public sealed record WaWMenuList(int DeclaredCount, int HeaderEndOffset, IReadOnlyList<WaWMenuSlot> Slots);
