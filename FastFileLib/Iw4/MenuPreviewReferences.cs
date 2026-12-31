namespace FastFileLib.Iw4;

// PS3 preview evidence only. Preserve every serialized pointer, including unresolved ones.
internal static class MenuPreviewReferences
{
    public static void Match(MenuList[] lists, int largeSize)
    {
        var menus = lists.SelectMany(l => l.Menus?.Result ?? [])
            .Select(p => p.Result).OfType<MenuDef>().ToArray();
        var items = menus.SelectMany(m => m.Items?.Result ?? [])
            .Select(p => p.Result).OfType<ItemDef>().ToArray();

        // Repeated handles in other HUDs refer to the same typed resource. Never
        // use an address with conflicting candidates or cross pointer types.
        var materials = items.Where(i => i.InferredBackground != null)
            .GroupBy(i => i.Window!.Background!.Raw)
            .Where(g => g.Select(i => i.InferredBackground).Distinct().Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().InferredBackground);
        var labels = items.Where(i => i.InferredText != null)
            .GroupBy(i => i.Text!.Raw)
            .ToDictionary(g => g.Key, g => g.Select(i => i.InferredText).Distinct().ToArray() is [var text] ? text : null);
        var strings = MatchStrings(menus, items, largeSize);
        MatchRepeatedLabels(items, labels, strings, largeSize);
        foreach (var menu in menus)
            if (menu.Window?.NamePtr is { Kind: PointerKind.Offset } name &&
                strings.TryGetValue(name.Raw, out var value) && !value.StartsWith('@'))
                menu.InferredName = value;

        foreach (var item in items)
        {
            if (item.Window?.Background is { Kind: PointerKind.Offset } bg)
                item.InferredBackground = materials.GetValueOrDefault(bg.Raw);
            if (item.Text is { Kind: PointerKind.Offset } text)
                item.InferredText = labels.GetValueOrDefault(text.Raw) ?? strings.GetValueOrDefault(text.Raw);
            else if (item.Text is { Kind: PointerKind.Null } && Literal(item) is { } literal)
                item.InferredText = literal.Result?.StringPtr?.Result ?? strings.GetValueOrDefault(literal.Raw);
        }
        MenuLayerReferences.Match(menus, items, largeSize);
    }

    // The samples suggest that the compiler interns strings in first-use order. A repeated pointer may
    // occur on several differently positioned controls. Require a matching
    // control and a unique assignment in both directions of allocation order.
    private static void MatchRepeatedLabels(ItemDef[] items, Dictionary<int, string?> labels,
        Dictionary<int, string> strings, int largeSize)
    {
        var sources = items.Where(i => i.Text is { Kind: PointerKind.Inline, Result.Length: > 0 } &&
            i.Window?.RectClient != null).OrderBy(i => i.Text!.SourceOffset).ToArray();
        if (sources.Length == 0 || (long)items.Length * sources.Length > 2_000_000) return;
        var order = new Dictionary<ItemDef, int>();
        for (int i = 0; i < items.Length; i++) order.TryAdd(items[i], i);
        MatchPopupButtons(items, sources, order, labels, strings, largeSize);

        var groups = items.Select((item, index) => (item, index))
            .Where(x => x.item.Text is { Kind: PointerKind.Offset, StreamBlockIndex: (int)ZoneStreamBlock.Large } text &&
                text.Offset < largeSize && !strings.ContainsKey(text.Raw) && !labels.ContainsKey(text.Raw))
            .GroupBy(x => x.item.Text!.Raw).OrderBy(g => g.Key).ToArray();
        if (groups.Length < 4) return;
        var candidates = groups.Select(group => sources.Where(source =>
            order[source] < group.First().index && group.Any(x => SameControl(source, x.item))).ToArray()).ToArray();
        if (candidates.Count(c => c.Length > 0) < 4) return;
        // Disambiguate adjacent typed labels only when a single pair matches
        // their relative spacing within one alignment pad.
        for (int i = 1; i < groups.Length; i++)
        {
            int stride = groups[i].Key - groups[i - 1].Key;
            if (candidates[i - 1].Length <= 1 && candidates[i].Length <= 1) continue;
            if ((long)candidates[i - 1].Length * candidates[i].Length > 4096) continue;
            var matches = (from left in candidates[i - 1]
                           from right in candidates[i]
                           let distance = right.Text!.SourceOffset - left.Text!.SourceOffset
                           where distance > 0 && stride - distance is >= 0 and < 4
                           select (left, right)).Take(2).ToArray();
            if (matches is [var pair])
            {
                candidates[i - 1] = [pair.left];
                candidates[i] = [pair.right];
            }
        }
        var first = new int[groups.Length];
        int lower = -1;
        for (int i = 0; i < candidates.Length; i++)
        {
            if (candidates[i].Length == 0) continue;
            var next = candidates[i].FirstOrDefault(s => s.Text!.SourceOffset > lower);
            if (next == null) return;
            first[i] = lower = next.Text!.SourceOffset;
        }
        int upper = int.MaxValue;
        for (int i = candidates.Length - 1; i >= 0; i--)
        {
            if (candidates[i].Length == 0) continue;
            var last = candidates[i].Last(s => s.Text!.SourceOffset < upper);
            upper = last.Text!.SourceOffset;
            if (first[i] == upper)
                labels.Add(groups[i].Key, last.Text.Result);
        }
    }

    // Check the three associated fields on shared popup buttons. The
    // background handle sits at +172 in the 460-byte item, immediately
    // followed in LARGE by the inline name and group strings.
    private static void MatchPopupButtons(ItemDef[] items, ItemDef[] sources, Dictionary<ItemDef, int> order,
        Dictionary<int, string?> labels, Dictionary<int, string> strings, int largeSize)
    {
        var buttons = sources.Where(i => i.Window is
            { NamePtr.Kind: PointerKind.Inline, GroupPtr.Kind: PointerKind.Inline,
              Background.Kind: PointerKind.Inline } && i.Window.NamePtr.HasSourceSpan).ToArray();
        foreach (var item in items)
        {
            if (item.Text is not { Kind: PointerKind.Offset, StreamBlockIndex: (int)ZoneStreamBlock.Large } text ||
                text.Offset >= largeSize || item.Window is not
                { NamePtr.Kind: PointerKind.Offset, GroupPtr.Kind: PointerKind.Offset,
                  Background.Kind: PointerKind.Offset } w ||
                w.NamePtr.Raw - w.Background.Raw != 460 - 172 ||
                w.GroupPtr.StreamBlockIndex != text.StreamBlockIndex ||
                w.NamePtr.StreamBlockIndex != text.StreamBlockIndex ||
                w.Background.StreamBlockIndex != text.StreamBlockIndex ||
                w.GroupPtr.Offset >= text.Offset || w.NamePtr.Offset >= w.GroupPtr.Offset)
                continue;
            var matches = buttons.Where(b => order[b] < order[item] && SameControl(b, item, sharedGroup: true) &&
                b.Window!.NamePtr!.SourceLength == w.GroupPtr.Offset - w.NamePtr.Offset).Take(2).ToArray();
            if (matches is [var button] && !labels.ContainsKey(text.Raw) && !strings.ContainsKey(text.Raw))
                labels.Add(text.Raw, button.Text!.Result);
        }
    }

    private static bool SameControl(ItemDef a, ItemDef b, bool sharedGroup = false)
    {
        if (a.Window?.RectClient is not { } x || b.Window?.RectClient is not { } y)
            return false;
        return a.Type == b.Type && a.Window.Style == b.Window.Style && a.Window.OwnerDraw == b.Window.OwnerDraw &&
            (sharedGroup || a.Window.GroupPtr?.Raw == b.Window.GroupPtr?.Raw) &&
            a.TextScale == b.TextScale && a.TextStyle == b.TextStyle && a.FontEnum == b.FontEnum &&
            a.TextAlignMode == b.TextAlignMode && a.TextAlignX == b.TextAlignX && a.TextAlignY == b.TextAlignY &&
            x.X == y.X && x.Y == y.Y && x.W == y.W && x.H == y.H &&
            x.HorzAlign == y.HorzAlign && x.VertAlign == y.VertAlign;
    }

    // Only the observed two-entry literal form. Do not execute UI scripts or
    // substitute arbitrary string operands from conditional expressions.
    internal static string? LiteralText(ItemDef item) => Literal(item)?.Result?.StringPtr?.Result;

    private static ZonePointer<ExpressionString>? Literal(ItemDef item) =>
        item.TextExp?.Result?.Entries?.Result is
            [{ Type: 0, Data.Op: (OperationEnum)16 },
             { Type: 1, Data.Operand: { DataType: ExpDataType.VAL_STRING, Internals.StringVal: var text } }]
            ? text : null;

    private static Dictionary<int, string> MatchStrings(MenuDef[] menus, ItemDef[] items, int largeSize)
    {
        // Inline strings in the shared UI table are packed without alignment.
        // Infer its translation only from a unique consensus of typed operands.
        if (menus.Select(m => m.ExpressionData?.Result?.UiStrings?.Strings?.Result)
            .OfType<ZonePointer<string>[]>().ToArray() is not [var table])
            return [];
        var entries = table.Where(p => p.Kind == PointerKind.Inline && p.HasSourceSpan && p.Result != null).ToArray();
        if (entries.Length == 0 || entries.Length > 4096) return [];
        for (int i = 1; i < entries.Length; i++)
            if (entries[i].SourceOffset != entries[i - 1].SourceOffset + entries[i - 1].SourceLength)
                return [];

        var addresses = items.Select(Literal).OfType<ZonePointer<ExpressionString>>()
            .Where(p => p.Kind == PointerKind.Offset && p.StreamBlockIndex == (int)ZoneStreamBlock.Large &&
                        p.Offset < largeSize).Select(p => p.Offset).Distinct().Take(128).ToArray();
        if (addresses.Length < 4) return [];
        var votes = new Dictionary<int, int>();
        foreach (int address in addresses)
            foreach (var entry in entries)
            {
                if (!entry.Result!.StartsWith('@')) continue;
                int delta = address - entry.SourceOffset;
                votes[delta] = votes.GetValueOrDefault(delta) + 1;
            }
        var best = votes.OrderByDescending(v => v.Value).Take(2).ToArray();
        if (best.Length == 0 || best[0].Value < 4 || best[0].Value * 2 <= addresses.Length ||
            best.Length == 2 && best[1].Value == best[0].Value)
            return [];
        int shift = best[0].Key;
        if (entries[0].SourceOffset + shift < 0 ||
            (long)entries[^1].SourceOffset + shift + entries[^1].SourceLength > Math.Min(largeSize, 1 << 28))
            return [];
        return entries.ToDictionary(e => 0x40000001 + e.SourceOffset + shift, e => e.Result!);
    }
}
