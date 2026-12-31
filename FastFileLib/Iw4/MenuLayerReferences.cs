namespace FastFileLib.Iw4;

// A PS3 material alias addresses the background pointer cell in a previous
// item. Follow only contiguous typed spans, never a file-offset approximation.
internal static class MenuLayerReferences
{
    private const int ItemBytes = 460;
    private const int BackgroundOffset = 172;

    internal static void Match(MenuDef[] menus, ItemDef[] items, int largeSize)
    {
        var references = items.Select(i => i.Window?.Background)
            .OfType<ZonePointer<Material>>().Where(IsLarge).Select(p => p.Offset).ToHashSet();
        if (references.Count < 2) return;
        var matches = new Dictionary<int, Material?>();
        foreach (var menu in menus)
        {
            if (menu.Items?.Result is not { Length: >= 2 } slots) continue;
            for (int i = 0; i < slots.Length - 1; i++)
            {
                // The next layer reuses the previous layer's rectangle expressions.
                // Require the same two distinct addresses in both layers, and
                // their exact separation in the serialized statement records.
                if (slots[i].Kind != PointerKind.Inline || slots[i].IsInsert ||
                    slots[i].Result?.FloatExpressions?.Result is not [var x, var y, var h, var w, ..] ||
                    slots[i + 1].Result?.FloatExpressions?.Result is not [var a, var b, var c, var d, ..] ||
                    x.Target != a.Target || y.Target != b.Target || h.Target != c.Target || w.Target != d.Target ||
                    x.Target == y.Target || h.Target == w.Target || x.Target == h.Target ||
                    x.Expression is not { Kind: PointerKind.Inline } first ||
                    h.Expression is not { Kind: PointerKind.Inline } second ||
                    !IsLarge(y.Expression) || !IsLarge(w.Expression) ||
                    a.Expression?.Raw != y.Expression!.Raw || b.Expression?.Raw != y.Expression.Raw ||
                    c.Expression?.Raw != w.Expression!.Raw || d.Expression?.Raw != w.Expression.Raw)
                    continue;

                int file = first.SourceOffset, block = y.Expression.Offset;
                if (file < 0 || !Statement(first, ref file, ref block) || block != w.Expression.Offset ||
                    !Statement(second, ref file, ref block)) continue;
                var cells = new List<(int Address, Material Material)>();
                for (int j = i + 1; j < slots.Length; j++)
                {
                    var slot = slots[j];
                    if (slot.Kind != PointerKind.Inline || slot.IsInsert || slot.SourceOffset != file || slot.SourceLength != ItemBytes ||
                        slot.Result is not { Window: { } window } item || block > largeSize - ItemBytes)
                        break;
                    int address = block + BackgroundOffset;
                    file += ItemBytes;
                    block += ItemBytes;
                    if (!String(window.NamePtr, ref file, ref block) ||
                        !String(window.GroupPtr, ref file, ref block)) break;
                    if (window.Background is { Kind: PointerKind.Inline } material)
                    {
                        // Material root in TEMP, reference name in LARGE.
                        if (material.IsInsert || material.SourceOffset != file || material.SourceLength != 168 ||
                            material.Result?.Info.NamePtr is not { Kind: PointerKind.Inline, Result: { } name } pointer ||
                            !name.StartsWith(',')) break;
                        file += material.SourceLength;
                        if (!String(pointer, ref file, ref block)) break;
                        if (references.Contains(address)) cells.Add((address, material.Result));
                    }
                    if (item.FloatExpressions is not { Kind: PointerKind.Inline, IsInsert: false, Result: { } expressions } array ||
                        array.SourceOffset != file || array.SourceLength != expressions.Length * 8) break;
                    file += array.SourceLength;
                    block = Align(block) + array.SourceLength;
                    bool complete = true;
                    foreach (var expression in expressions)
                        if (!Statement(expression.Expression, ref file, ref block)) { complete = false; break; }
                    if (!complete || !Statement(item.VisibleExp, ref file, ref block)) break;
                }
                if (cells.Count < 2) continue;
                foreach (var (address, material) in cells)
                    if (!matches.TryAdd(address, material) && matches[address] != material)
                        matches[address] = null;
            }
        }
        foreach (var item in items)
            if (item.Window?.Background is { } bg && IsLarge(bg) &&
                matches.TryGetValue(bg.Offset, out var material))
                item.InferredBackground = material;
    }

    private static bool IsLarge(Pointer? p) => p is { Kind: PointerKind.Offset,
        StreamBlockIndex: (int)ZoneStreamBlock.Large } && p.Offset % 4 == 0;

    private static int Align(int n) => (n + 3) & ~3;

    private static bool String(ZonePointer<string>? p, ref int file, ref int block)
    {
        if (p?.Kind != PointerKind.Inline) return true;
        if (p.IsInsert || p.SourceOffset != file || p.SourceLength <= 0) return false;
        file += p.SourceLength;
        block += p.SourceLength;
        return true;
    }

    private static bool Statement(ZonePointer<Statement>? p, ref int file, ref int block)
    {
        if (p?.Kind != PointerKind.Inline) return true;
        if (p.IsInsert || p.SourceOffset != file || p.SourceLength != 24 ||
            p.Result?.Entries is not { Kind: PointerKind.Inline, IsInsert: false } entries ||
            entries.SourceOffset != file + 24 || entries.SourceLength != p.Result.NumEntries * 12)
            return false;
        file += 24 + entries.SourceLength;
        block += 24 + entries.SourceLength;
        return true;
    }
}
