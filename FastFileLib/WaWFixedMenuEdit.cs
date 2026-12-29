namespace FastFileLib;

/// <summary>Fixed properties of a local WaW menu. The owning list and menu header must be verified again on save.</summary>
public sealed class WaWFixedMenuEdit
{
    private readonly Platform _target;
    private readonly byte[] _bytes;
    public int Header { get; }
    public string Name { get; }
    public string Field { get; }
    public int Offset => Header + Layout(_target, Field).Offset;
    public ReadOnlySpan<byte> Value => _bytes;

    private WaWFixedMenuEdit(Platform target, int header, string name, string field, byte[] bytes)
    {
        _target = target;
        Header = header;
        Name = name;
        Field = field;
        _bytes = bytes;
    }

    public static (int Offset, int Size) Layout(Platform platform, string field)
    {
        if (platform is not (Platform.PS3 or Platform.PC or Platform.Xbox360 or Platform.Wii))
            throw new ArgumentOutOfRangeException(nameof(platform));
        bool wii = platform == Platform.Wii, pc = platform == Platform.PC;
        int color = wii ? 0x48 : pc ? 0x58 : 0x64;
        int stride = wii ? 4 : 16;
        return field switch
        {
            "rect" => (4, 16),
            "foreColor" => (color, stride),
            "backColor" => (color + stride, stride),
            "borderColor" => (color + 2 * stride, stride),
            "outlineColor" => (color + 3 * stride, stride),
            "focusColor" => (wii ? 0xAC : pc ? 0xEC : 0x104, stride),
            "disableColor" => (wii ? 0xB0 : pc ? 0xFC : 0x114, stride),
            "fullScreen" => (wii ? 0x60 : pc ? 0xA0 : 0xAC, wii ? 1 : 4),
            _ => throw new InvalidDataException($"Unsupported menu field '{field}'.")
        };
    }

    public static WaWFixedMenuEdit Create(Platform platform, int header, string name, string field, ReadOnlySpan<float> values)
    {
        var (offset, size) = Layout(platform, field);
        if (header < 0 || header > int.MaxValue - offset - size || string.IsNullOrEmpty(name) || name.StartsWith(','))
            throw new InvalidDataException("Select a locally defined menu.");
        return new(platform, header, name, field, Encode(platform, field, values));
    }

    internal static bool Valid(string field, ReadOnlySpan<float> values)
    {
        if (values.Length != (field == "fullScreen" ? 1 : 4)) return false;
        foreach (float value in values)
            if (!float.IsFinite(value) || field == "fullScreen" && value is not (0 or 1) ||
                field is not ("rect" or "fullScreen") && value is < 0 or > 1)
                return false;
        return true;
    }

    internal static byte[] Encode(Platform platform, string field, ReadOnlySpan<float> values)
    {
        int size = Layout(platform, field).Size;
        if (!Valid(field, values))
            throw new InvalidDataException("Use four finite coordinates, four colors between 0 and 1, or 0 or 1 for fullScreen.");
        var bytes = new byte[size];
        for (int i = 0; i < values.Length; i++)
        {
            float value = values[i];
            if (size == 1)
                bytes[0] = (byte)value;
            else if (values.Length == 4 && size == 4)
                bytes[i] = (byte)MathF.Round(value * 255);
            else
                FastFileConstants.WriteUInt32(bytes, i * 4, field == "fullScreen" ? (uint)value :
                    BitConverter.SingleToUInt32Bits(value), platform == Platform.PC);
        }
        return bytes;
    }

    public static bool CanEdit(ZoneAssetCatalog catalog, IReadOnlyList<WaWAssetRange> ranges, int header, string name) =>
        LocalMenus(catalog, ranges).Any(m => m.Header == header && m.Name == name);

    private static IEnumerable<(int Header, string Name)> LocalMenus(ZoneAssetCatalog catalog, IReadOnlyList<WaWAssetRange> ranges)
    {
        if (!catalog.HasNativeLayout || catalog.MenuReferences is not { } resolver) yield break;
        foreach (var asset in ranges)
        {
            if (asset.MenuList == null || asset.Name is not { Length: > 0 } || asset.Name.StartsWith(',') ||
                !catalog.Entries.Any(e => e.PoolOffset == asset.PoolOffset && e.Editable)) continue;
            foreach (var slot in asset.MenuList.Slots)
                if (slot.Pointer >= uint.MaxValue - 1 && slot.Menu is { } menu &&
                    menu.StartOffset >= asset.StartOffset && menu.EndOffset <= asset.EndOffset &&
                    resolver.ReadMenuText(menu.Name) is { Length: > 0 } name && !name.StartsWith(','))
                    yield return (menu.StartOffset, name);
        }
    }

    internal static void Check(byte[] data, Platform platform, ZoneAssetCatalog catalog,
        List<WaWAssetRange>? ranges, IReadOnlyCollection<WaWFixedMenuEdit>? edits, bool reopened)
    {
        if (edits is not { Count: > 0 }) return;
        if (!catalog.HasNativeLayout || ranges == null || catalog.MenuReferences == null)
            throw new InvalidDataException("Editing menus requires a complete native allocation walk.");
        var menus = LocalMenus(catalog, ranges).ToDictionary(m => m.Header, m => m.Name);
        var seen = new HashSet<int>();
        foreach (var edit in edits)
        {
            var (offset, size) = Layout(platform, edit.Field);
            if (!menus.TryGetValue(edit.Header, out string? name) || name != edit.Name ||
                edit._target != platform || edit.Value.Length != size || !seen.Add(edit.Header + offset))
                throw new InvalidDataException($"Missing, changed or duplicate menu field at 0x{edit.Header:X}.");
            var current = data.AsSpan(edit.Header + offset, size);
            if (reopened)
            {
                if (!current.SequenceEqual(edit.Value))
                    throw new InvalidDataException($"Menu {edit.Name} did not retain {edit.Field}.");
                continue;
            }
            edit.Value.CopyTo(current);
        }
    }
}
