using System.Globalization;
using System.Text;

namespace FastFileLib;

/// <summary>One opt-in change to an existing control in the target menu.</summary>
public sealed class WaWMenuSetting
{
    public string Menu { get; }
    public string Item { get; }
    public string Field { get; }
    public string OriginalValue => Target.Text;
    public string SourceValue { get; }
    public bool Selected { get; set; }

    internal WaWImportMenu.Value Target { get; }
    internal byte[] Bytes { get; }
    internal int Asset { get; }
    internal int Block { get; }

    internal WaWMenuSetting(WaWImportMenu menu, string item, string field, WaWImportMenu.Value target,
        string value, byte[] bytes, int block)
    {
        Menu = menu.Name;
        Item = item;
        Field = field;
        Target = target;
        SourceValue = value;
        Bytes = bytes;
        Asset = menu.Index;
        Block = block;
    }
}

internal sealed class WaWImportMenu(int index, string name, Platform platform)
{
    internal int Index => index;
    internal string Name => name;
    private readonly Platform _platform = platform;
    private readonly List<Window> _windows = [];
    private uint _declaredItems;
    private bool _missingIdentity;

    internal sealed record Value(int Offset, string Text, float[]? Numbers = null)
    {
        internal string Expected { get; set; } = Text;
    }

    private sealed record Window(int Slot, string Name, uint Type, string Group, string Dvar)
    {
        internal string Label => Slot == -1 ? "Menu" : $"#{Slot} {Name}".TrimEnd();
        internal Dictionary<string, Value> Fields { get; } = [];
    }

    private static string Format(float[] values) =>
        string.Join(" ", values.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));

    internal static bool Read(byte[] zone, Platform platform, WaWStringReferences walk, ZoneAssetEntry entry,
        List<WaWImportMenu> menus, List<string> excluded)
    {
        if (entry.Index >= walk.AssetRanges.Count) return false;
        var range = walk.AssetRanges[entry.Index];
        if (range.MenuList == null || range.PoolOffset != entry.PoolOffset ||
            range.StartOffset != entry.Body!.StartOffset || range.EndOffset != entry.Body.EndOffset) return false;
        bool handled = false;
        foreach (var slot in range.MenuList.Slots)
        {
            // A packed slot uses a definition already visited at its owner.
            if (slot.Pointer < uint.MaxValue - 1 || slot.Menu is not { } menu ||
                menu.StartOffset < range.StartOffset || menu.EndOffset > range.EndOffset) continue;
            var name = walk.ReadMenuText(menu.Name);
            handled = true;
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith(','))
            {
                excluded.Add($"menu · external or unresolved · {name ?? entry.Body.Name}");
                continue;
            }
            var definition = new WaWImportMenu(entry.Index, name, platform) { _declaredItems = menu.DeclaredItems };
            menus.Add(definition);
            var root = new Window(-1, name, 0, "", "");
            definition._windows.Add(root);
            ReadWindow(root, menu.StartOffset);
            ReadString(root, "onOpen", menu.OnOpen);
            ReadString(root, "onFocus", menu.OnFocus);
            ReadString(root, "onClose", menu.OnClose);
            ReadString(root, "onEscape", menu.OnEscape);
            foreach (var item in menu.Items)
            {
                string? Resolve(WaWMenuText text) => text.Pointer == 0 ? "" : walk.ReadMenuText(text);
                if (Resolve(item.Name) is not { } itemName || Resolve(item.Group) is not { } group ||
                    Resolve(item.Dvar) is not { } dvar)
                {
                    definition._missingIdentity = true;
                    excluded.Add($"menu · {name} · unresolved identity for item #{item.Slot}");
                    continue;
                }
                var control = new Window(item.Slot, itemName, item.Type, group, dvar);
                definition._windows.Add(control);
                ReadWindow(control, item.Offset);
                ReadString(control, "text", item.Text);
                ReadString(control, "text expression", item.TextExpression);
                ReadString(control, "action", item.Action);
                ReadString(control, "onAccept", item.OnAccept);
                ReadString(control, "onFocus", item.OnFocus);
                ReadString(control, "leaveFocus", item.LeaveFocus);
                ReadString(control, "onSelectionChange", item.OnSelectionChange);
                ReadString(control, "mouseEnter", item.MouseEnter);
                ReadString(control, "mouseExit", item.MouseExit);
                ReadString(control, "mouseEnterText", item.MouseEnterText);
                ReadString(control, "mouseExitText", item.MouseExitText);
            }
        }
        return handled;

        void ReadString(Window window, string field, WaWMenuText text)
        {
            if (text.Pointer == 0) return;
            if (walk.ReadMenuText(text) is not { } value)
            {
                excluded.Add($"menu · {entry.Body.Name} · {window.Label} · unresolved {field}");
                return;
            }
            window.Fields.Add(field, new(text.Pointer == uint.MaxValue ? text.InlineOffset : -1, value));
        }

        void ReadWindow(Window window, int start)
        {
            ReadField("rect");
            ReadField("foreColor");
            ReadField("backColor");
            ReadField("borderColor");
            ReadField("outlineColor");
            if (window.Slot < 0)
            {
                ReadField("focusColor");
                ReadField("disableColor");
                ReadField("fullScreen");
            }

            void ReadField(string field)
            {
                var (offset, size) = WaWFixedMenuEdit.Layout(platform, field);
                int file = start + offset;
                bool pc = platform == Platform.PC;
                float[] values = new float[field == "fullScreen" ? 1 : 4];
                for (int i = 0; i < values.Length; i++)
                    values[i] = size == 1 ? zone[file] :
                        size == 4 && values.Length == 4 ? zone[file + i] / 255f :
                        field == "fullScreen" ? FastFileConstants.ReadUInt32(zone, file, pc) :
                        BitConverter.UInt32BitsToSingle(FastFileConstants.ReadUInt32(zone, file + 4 * i, pc));
                window.Fields.Add(field, new(file, Format(values), values));
            }
        }
    }

    internal static IReadOnlyList<WaWMenuSetting> Compare(List<WaWImportMenu> source, List<WaWImportMenu> targets,
        WaWStringReferences walk, WaWBlock4Relocation trace, List<string> excluded, ref int identical, out int matched)
    {
        matched = 0;
        var settings = new List<WaWMenuSetting>();
        var lookup = targets.ToLookup(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var addresses = new Dictionary<int, int>();
        if (source.Count > 0 && targets.Count > 0)
        {
            var shared = trace.ReferencedAddresses();
            foreach (int address in walk.StringAddresses)
                if (!shared.Contains(address) && walk.TryResolve(WaWModelReadContext.Block4Pointer(address), out int file, out _))
                    addresses[file] = address;
        }

        foreach (var group in source.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            var matches = lookup[group.Key];
            if (group.Count() != 1 || matches.Count() != 1)
            {
                excluded.Add($"menu · {group.Key} · {(matches.Any() ? "ambiguous name" : "no local target definition")}");
                continue;
            }
            matched++;
            var incoming = group.Single();
            var target = matches.Single();
            int before = settings.Count, skipped = excluded.Count;
            // Anonymous controls are common. A matching slot alone is unsafe when a platform
            // has added a row. Require the entire ordered control layout in that case.
            static (string, uint, string, string) Identity(Window w) => (w.Name.ToUpperInvariant(), w.Type, w.Group, w.Dvar);
            var controls = target._windows.Skip(1).ToLookup(Identity);
            var originals = incoming._windows.Skip(1).ToLookup(Identity);
            bool sameLayout = !incoming._missingIdentity && !target._missingIdentity &&
                incoming._declaredItems == target._declaredItems &&
                incoming._windows.Skip(1).Select(w => (w.Slot, Identity(w)))
                    .SequenceEqual(target._windows.Skip(1).Select(w => (w.Slot, Identity(w))));
            int unmatched = 0;
            for (int i = 0; i < incoming._windows.Count; i++)
            {
                var from = incoming._windows[i];
                Window to;
                if (i == 0 || sameLayout) to = target._windows[i];
                else if ((from.Name.Length > 0 || from.Dvar.Length > 0) && originals[Identity(from)].Count() == 1 &&
                    controls[Identity(from)].Count() == 1) to = controls[Identity(from)].Single();
                else { unmatched++; continue; }

                foreach (var (field, value) in from.Fields)
                {
                    string context = $"menu · {target.Name} · {to.Label} · {field}";
                    if (!to.Fields.TryGetValue(field, out var current))
                    {
                        excluded.Add($"{context} · missing target field");
                        continue;
                    }
                    if (value.Text == current.Text) continue;
                    if (value.Numbers is { } numbers)
                    {
                        if (!WaWFixedMenuEdit.Valid(field, current.Numbers) || !WaWFixedMenuEdit.Valid(field, numbers))
                        {
                            excluded.Add($"{context} · invalid coordinates, flag or color");
                            continue;
                        }
                        var bytes = WaWFixedMenuEdit.Encode(target._platform, field, numbers);
                        string encoded = bytes.Length == 4 && numbers.Length == 4
                            ? Format(bytes.Select(b => b / 255f).ToArray()) : value.Text;
                        if (encoded != current.Text)
                            settings.Add(new(target, to.Label, field, current, encoded, bytes, -1));
                    }
                    else if (!addresses.TryGetValue(current.Offset, out int block))
                        excluded.Add($"{context} · shared or unresolved target string");
                    else if (value.Text.Length >= 16_384)
                        excluded.Add($"{context} · exceeds the menu string limit");
                    else
                        settings.Add(new(target, to.Label, field, current, value.Text,
                            Encoding.Latin1.GetBytes(value.Text + "\0"), block));
                }
            }
            if (unmatched > 0)
                excluded.Add($"menu · {target.Name} · {unmatched} unmatched controls (different layout or ambiguous identity)");
            if (before == settings.Count && skipped == excluded.Count) identical++;
        }
        return settings.AsReadOnly();
    }

    internal static byte[] Apply(byte[] zone, Platform platform, ref WaWStringReferences walk,
        WaWBlock4Relocation trace, WaWMenuSetting[] edits)
    {
        foreach (var edit in edits)
        {
            edit.Target.Expected = edit.SourceValue;
            if (edit.Block < 0) edit.Bytes.CopyTo(zone, edit.Target.Offset);
        }
        var strings = edits.Where(e => e.Block >= 0).OrderBy(e => e.Target.Offset).ToArray();
        if (strings.Length == 0) return zone;
        var adjusted = trace.ResizeStrings(zone, walk, strings.Select(s =>
            (s.Asset, -1, s.Block, s.OriginalValue.Length + 1, s.Bytes.Length)));
        int delta = strings.Sum(s => s.Bytes.Length - s.OriginalValue.Length - 1);
        byte[] output = new byte[checked(zone.Length + delta)];
        int source = 0, destination = 0;
        foreach (var edit in strings)
        {
            int length = edit.Target.Offset - source;
            adjusted.AsSpan(source, length).CopyTo(output.AsSpan(destination));
            destination += length;
            edit.Bytes.CopyTo(output, destination);
            destination += edit.Bytes.Length;
            source = edit.Target.Offset + edit.OriginalValue.Length + 1;
        }
        adjusted.AsSpan(source).CopyTo(output.AsSpan(destination));
        bool pc = platform == Platform.PC;
        FastFileConstants.WriteUInt32(output, 0, checked((uint)(FastFileConstants.ReadUInt32(zone, 0, pc) + (long)delta)), pc);
        FastFileConstants.WriteUInt32(output, FastFileConstants.BlockSizeLargeOffset, (uint)trace.RequiredSize, pc);
        var after = WaWStringReferences.InspectForResize(output, platform);
        trace.VerifyLayout(walk, after);
        walk = after;
        return output;
    }

    internal static void Verify(List<WaWImportMenu> expected, List<WaWImportMenu> saved)
    {
        if (expected.Count != saved.Count)
            throw new InvalidDataException("The number of local menus changed.");
        foreach (var (menu, actual) in expected.Zip(saved))
        {
            if (menu.Index != actual.Index || menu.Name != actual.Name ||
                menu._declaredItems != actual._declaredItems || menu._windows.Count != actual._windows.Count)
                throw new InvalidDataException($"Could not verify target menu '{menu.Name}'.");
            foreach (var (window, current) in menu._windows.Zip(actual._windows))
            {
                if (window.Slot != current.Slot || window.Name != current.Name || window.Type != current.Type ||
                    window.Group != current.Group || window.Dvar != current.Dvar || window.Fields.Count != current.Fields.Count)
                    throw new InvalidDataException($"Control changed in '{menu.Name}' at {window.Label}.");
                foreach (var (field, value) in window.Fields)
                    if (!current.Fields.TryGetValue(field, out var result) || value.Expected != result.Text)
                        throw new InvalidDataException($"Could not verify '{menu.Name}' · {window.Label} · {field}.");
            }
        }
    }
}
