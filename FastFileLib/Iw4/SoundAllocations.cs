namespace FastFileLib.Iw4;

// An inline list name is also referenced by each alias. Check a consecutive
// run against these independent addresses before publishing any bindings.
internal sealed class SoundAllocations
{
    private readonly Dictionary<int, Pointer> _targets = [];
    private readonly Dictionary<int, ZonePointer<string>> _strings = [];
    private long _cursor;
    private void Align() => _cursor = (_cursor + 3) & ~3L;

    public static void Resolve(XAssetList pool, byte[] zone, int end, int capacity, Iw4Allocations stats, LargeAllocationWalk links)
    {
        if (stats.PoolBlockOffset is not int start || stats.ReplayedLargeBytes != null) return;
        int floor = stats.LargePrefixEnd ?? start + stats.PoolBytes;
        var replay = new SoundAllocations();
        var assets = pool.Assets;
        int previousEnd = stats.LargePrefixFileEnd is int file
            ? Array.FindIndex(assets, a => a.XAssetPtr?.SourceOffset == file) : -1;
        void Bridge(int limit, int fileEnd, int blockEnd)
        {
            if (previousEnd < 0 || limit <= previousEnd || blockEnd < floor ||
                assets[previousEnd].XAssetPtr is not { HasSourceSpan: true } begin) return;
            for (int j = previousEnd; j < limit; j++)
            {
                if (assets[j].XAssetPtr is not { Raw: -1, HasSourceSpan: true }) return;
                if (assets[j].Type is not (XAssetType.Techset or XAssetType.MenuFile or XAssetType.Material
                    or XAssetType.RawFile or XAssetType.XModel or XAssetType.Fx or XAssetType.XAnim or XAssetType.Weapon)) return;
            }
            int before = stats.CheckedIntermediateBytes;
            links.Finish(pool, zone, fileEnd, blockEnd, stats, interval: (begin.SourceOffset, floor));
            if (stats.CheckedIntermediateBytes > before && stats.LargePrefixEnd == floor &&
                stats.LargePrefixFileEnd == begin.SourceOffset)
            {
                stats.LargePrefixEnd = blockEnd;
                stats.LargePrefixFileEnd = fileEnd;
            }
        }

        for (int i = 0; i < assets.Length;)
        {
            if (assets[i].XAssetPtr is not { Raw: -1, HasSourceSpan: true, Result: SoundList }) { i++; continue; }
            int first = i;
            while (i < assets.Length && assets[i].XAssetPtr is { Raw: -1, HasSourceSpan: true, Result: SoundList }) i++;
            var lists = assets[first..i].Select(a => (SoundList)a.XAssetPtr!.Result!).ToArray();
            bool contiguous = lists[0].Offset == stats.LargePrefixFileEnd;
            if (lists[0].NamePtr?.Raw != -1 || lists[0].Aliases.Aliases.Count == 0) continue;
            int origin = lists[0].Aliases.Aliases[0].Iw4Details!.Strings[0].Offset;
            if (origin < floor || (contiguous || first == 0) && origin != floor ||
                !Check(lists, origin, capacity)) continue;

            // A gap made entirely of supported roots has independently
            // measured boundaries on both sides.
            Bridge(first, lists[0].Offset, origin);
            previousEnd = i;
            // Publish in loader order so no reference can see a future provider.
            replay._cursor = origin;
            foreach (var list in lists)
            {
                replay.Add(list, stats);
                list.CheckedAllocations = true;
            }
            stats.CheckedSoundLists += lists.Length;
            floor = (int)replay._cursor;
            if (stats.LargePrefixFileEnd == lists[0].Offset)
            {
                stats.LargePrefixEnd = floor;
                int next = i;
                while (next < assets.Length && assets[next].XAssetPtr is
                    { Raw: -1, HasSourceSpan: true, Result: Leaderboard or SoundCurve })
                {
                    var body = assets[next++].XAssetPtr!.Result;
                    if (body is Leaderboard board)
                    {
                        replay.Text(board.Name);
                        if (board.Columns.Count > 0) replay.Align();
                        replay._cursor += board.Columns.Count * 32L;
                        foreach (var column in board.Columns)
                        {
                            replay.Text(column.Name);
                            replay.Text(column.StatName);
                        }
                    }
                    else if (body is SoundCurve curve) replay.Text(curve.Name);
                }
                if (replay._cursor > capacity)
                {
                    foreach (int invalid in replay._strings.Keys.Where(k => k >= floor).ToArray())
                        replay._strings.Remove(invalid);
                    break;
                }
                stats.LargePrefixEnd = floor = (int)replay._cursor;
                stats.LargePrefixFileEnd = next == assets.Length ? end : assets[next].XAssetPtr?.SourceOffset;
            }
        }
        if (stats.CheckedSoundLists == 0) return;
        Bridge(assets.Length, end, capacity);
        if (stats.LargePrefixFileEnd == end && stats.LargePrefixEnd == capacity)
        {
            stats.ReplayedLargeBytes = capacity;
            stats.LargePrefixEnd = null;
        }
        links.ResolveTextRange(replay._strings, 0, stats);
        foreach (var asset in assets)
            if (asset.XAssetPtr?.Result is SoundList list) list.RefreshAliases();
    }

    private static bool Check(SoundList[] lists, int origin, int capacity)
    {
        var run = new SoundAllocations { _cursor = origin };
        int anchors = 0;
        foreach (var list in lists)
        {
            if (list.NamePtr is { Raw: -1 } && list.Aliases.Aliases.Count > 0)
            {
                var address = list.Aliases.Aliases[0].Iw4Details!.Strings[0];
                if (address.StreamBlockIndex != (int)ZoneStreamBlock.Large ||
                    run._cursor != address.Offset || list.Aliases.Aliases.Any(a => a.NamePointer != (uint)address.Raw))
                    return false;
                anchors++;
            }
            if (!run.Add(list, null) || run._cursor > capacity) return false;
        }
        return anchors >= 2;
    }

    private void Text(ZonePointer<string> text)
    {
        if (text.Raw != -1) return;
        _strings.Add((int)_cursor, text);
        _cursor += text.SourceLength;
    }

    private bool Add(SoundList list, Iw4Allocations? stats)
    {
        Text(list.NamePtr!);
        var rows = list.Aliases.Aliases;
        if (rows.Count == 0) return true;
        Align();
        int row = (int)_cursor;
        _cursor += 100L * rows.Count;
        foreach (var alias in rows)
        {
            var d = alias.Iw4Details!;
            if (d.Speakers.IsInsert || d.File.IsInsert || d.Strings.Any(p => p.IsInsert)) return false;
            if (stats != null) Bind(d, stats);
            foreach (var text in d.Strings) Text(text);
            if (d.File.Raw == -1) _targets.Add(row + 20, d.File);
            if (d.Loaded is { Kind: PointerKind.Inline, Result: { } sound })
            {
                if (d.Loaded.IsInsert)
                {
                    Align();
                    _targets.Add((int)_cursor, d.Loaded);
                    _cursor += 4;
                }
                Text(d.LoadedName!);
                if (sound.TableOffset != null)
                {
                    Align();
                    _cursor += 4L * sound.TableCount;
                }
            }
            if (d.Curve.Kind == PointerKind.Inline)
            {
                if (d.Curve.IsInsert) return false;
                _targets.Add(row + 80, d.Curve);
                Text(d.Curve.Result!.Name);
            }
            if (d.Speakers.Raw == -1)
            {
                Align();
                _targets.Add((int)_cursor, d.Speakers);
                _cursor += 408;
                Text(d.Speakers.Result!.Name);
            }
            row += 100;
        }
        return true;
    }

    private void Bind(SoundAliasDetails d, Iw4Allocations stats)
    {
        void Link<T>(ZonePointer<T> pointer, bool cell = false) where T : class
        {
            if (pointer.Result != null || pointer.StreamBlockIndex != (int)ZoneStreamBlock.Large ||
                !_targets.TryGetValue(pointer.Offset, out var target) ||
                target is not ZonePointer<T> { Result: { } value }) return;
            pointer.SetResult(value);
            if (cell) stats.ResolvedLargeAliases++;
            else stats.ResolvedLargeDirect++;
        }

        if (d.Loaded is { Kind: PointerKind.Offset } link)
        {
            Link(link, true);
            if (link.Result is { } sound)
                d.File.SetResult(d.File.Result! with
                {
                    Loaded = sound, Name = sound.Name, EmbeddedOffset = sound.EmbeddedOffset,
                    EmbeddedBytes = sound.EmbeddedBytes
                });
        }
        Link(d.File, true);
        Link(d.Curve, true);
        Link(d.Speakers);
    }
}
