using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace FastFileLib;

internal readonly record struct WaWMenuComparisonMember(string? Name, bool IsReference, int? ItemCount);

internal static class WaWMenuComparisonPreview
{
    public static WaWMenuComparisonMember ReadMember(WaWMenuSlot slot, WaWStringReferences references)
    {
        if (slot.Menu is not { } menu || references.ReadMenuText(menu.Name) is not { Length: > 0 } name)
            return new WaWMenuComparisonMember(null, slot.Pointer != 0, null);
        return new WaWMenuComparisonMember(name.TrimStart(','), name.StartsWith(','), menu.Items.Count);
    }

    public static string RenderList(IEnumerable<WaWMenuComparisonMember> members) =>
        string.Join('\n', members.Select(member => member.Name == null
            ? (member.IsReference ? "(unresolved slot)" : "(empty slot)")
            : member.IsReference ? $"{member.Name} · reference" : $"{member.Name} · definition · {member.ItemCount} items"));

    public static string RenderMenu(byte[] zone, WaWMenu menu, WaWStringReferences references)
    {
        var text = new StringBuilder();
        int header = menu.StartOffset;
        Field("", "menu", references.ReadMenuText(menu.Name));
        Window("", header, menu.Background);
        Field("", "full screen", Word(header + 0xAC).ToString(CultureInfo.InvariantCulture));
        Field("", "item slots", Word(header + 0xB0).ToString(CultureInfo.InvariantCulture));
        Field("", "focus color", Floats(header + 0x104, 4));
        Field("", "disabled color", Floats(header + 0x114, 4));
        Field("", "on escape", references.ReadMenuText(menu.OnEscape));
        foreach (var item in menu.Items)
        {
            Field("", $"item {item.Slot + 1}", references.ReadMenuText(item.Name) ?? "(unnamed)");
            Field("  ", "type", Word(item.Offset + 0x108).ToString(CultureInfo.InvariantCulture));
            Field("  ", "group", references.ReadMenuText(item.Group));
            Window("  ", item.Offset, item.Background);
            Field("  ", "text", references.ReadMenuText(item.Text));
            Field("  ", "expression text", references.ReadMenuText(item.TextExpression));
            Field("  ", "text alignment", FormattableString.Invariant(
                $"{Word(item.Offset + 0x118)}, {Floats(item.Offset + 0x11C, 3)}"));
            Field("  ", "visibility", item.Visibility.ToString());
            if (item.VisibilityConditions is { } conditions)
                foreach (var condition in conditions)
                    Field("  ", "visibility condition", FormattableString.Invariant(
                        $"{condition.Variable}({references.ReadMenuText(condition.Name)}) {(condition.Equal ? "==" : "!=")} {condition.Number?.ToString("R", CultureInfo.InvariantCulture) ?? references.ReadMenuText(condition.Text)}"));
            Field("  ", "action", references.ReadMenuText(item.Action));
            Field("  ", "on focus", references.ReadMenuText(item.OnFocus));
            Field("  ", "leave focus", references.ReadMenuText(item.LeaveFocus));
            if (item.Slider is { } slider)
                Field("  ", "slider", FormattableString.Invariant(
                    $"{references.ReadMenuText(slider.Dvar)}, {slider.Minimum:R} to {slider.Maximum:R}, default {slider.Default:R}"));
        }
        return text.ToString().TrimEnd('\n');

        void Window(string indent, int offset, WaWModelMaterial material)
        {
            Field(indent, "rect", FormattableString.Invariant(
                $"{Floats(offset + 4, 4)}, align {Word(offset + 0x14)}/{Word(offset + 0x18)}"));
            Field(indent, "style", Word(offset + 0x38).ToString(CultureInfo.InvariantCulture));
            Field(indent, "foreground", Floats(offset + 0x64, 4));
            Field(indent, "background color", Floats(offset + 0x74, 4));
            Field(indent, "material", material.Name ?? (material.Pointer != 0 ? "(unresolved)" : null));
        }

        uint Word(int offset) => BinaryPrimitives.ReadUInt32BigEndian(zone.AsSpan(offset, 4));

        string Floats(int offset, int count) => string.Join(", ", Enumerable.Range(0, count)
            .Select(i => BitConverter.UInt32BitsToSingle(Word(offset + i * 4)).ToString("R", CultureInfo.InvariantCulture)));

        void Field(string indent, string name, string? value)
        {
            if (value == null)
                return;
            text.Append(indent).Append(name).Append(": ");
            foreach (char c in value)
                switch (c)
                {
                    case '\\': text.Append("\\\\"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\t': text.Append("\\t"); break;
                    default:
                        if (char.IsControl(c))
                            text.Append("\\x").Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
                        else
                            text.Append(c);
                        break;
                }
            text.Append('\n');
        }
    }
}
