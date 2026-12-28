namespace FastFileLib;

public enum FastFileLineChange { Equal, Removed, Added, Changed }

public readonly record struct FastFileDiffLine(int? OriginalNumber, string? OriginalText,
    int? PatchNumber, string? PatchText, FastFileLineChange Change);

public sealed record FastFileTextDiffResult(IReadOnlyList<FastFileDiffLine> Lines, bool UsedFallback)
{
    // Navigation uses aligned row indexes. A replacement counts on both sides of the diff.
    public (int[] Starts, int Added, int Removed) Summarize()
    {
        List<int> starts = [];
        int added = 0, removed = 0;
        for (int i = 0; i < Lines.Count; i++)
        {
            var line = Lines[i];
            if (line.Change == FastFileLineChange.Equal) continue;
            if (i == 0 || Lines[i - 1].Change == FastFileLineChange.Equal) starts.Add(i);
            if (line.OriginalNumber.HasValue) removed++;
            if (line.PatchNumber.HasValue) added++;
        }
        return (starts.ToArray(), added, removed);
    }
}

public static class FastFileTextDiff
{
    /// <summary>Restore selected aligned rows, retaining the pending file's other lines and padding.</summary>
    public static string RevertLines(string original, string pending, IReadOnlySet<int> rows)
    {
        string before = original.TrimEnd('\0'), after = pending.TrimEnd('\0');
        var lines = Compare(before, after).Lines;
        if (rows.Any(i => (uint)i >= lines.Count)) throw new ArgumentOutOfRangeException(nameof(rows));
        if (!rows.Any(i => lines[i].Change != FastFileLineChange.Equal)) return pending;

        // Diff rows omit separators. Keep the separator of each retained line, using the
        // original boundary when restoring lines after a previously unterminated last line.
        var result = new System.Text.StringBuilder();
        int left = 0, right = 0;
        string? separator = null;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            string oldEnding = Ending(before, ref left, line.OriginalText);
            string newEnding = Ending(after, ref right, line.PatchText);
            bool restore = rows.Contains(i) && line.Change != FastFileLineChange.Equal;
            string? text = restore ? line.OriginalText : line.PatchText;
            if (text == null) continue;
            if (separator != null) result.Append(separator.Length == 0 ? "\n" : separator);
            result.Append(text);
            separator = restore || newEnding.Length == 0 ? oldEnding : newEnding;
        }
        return result.Append(pending.AsSpan(after.Length)).ToString();

        static string Ending(string source, ref int position, string? text)
        {
            if (text == null) return "";
            position += text.Length;
            if (position == source.Length) return "";
            char c = source[position++];
            if (c == '\r' && position < source.Length && source[position] == '\n')
            {
                position++;
                return "\r\n";
            }
            return c == '\n' ? "\n" : c.ToString();
        }
    }

    /// <summary>Aligns a line diff. A null input represents a file absent from that side.</summary>
    public static FastFileTextDiffResult Compare(string? original, string? patch, Func<string, string>? alignmentKey = null)
    {
        string[] a = Split(original);
        string[] b = Split(patch);
        string[] aKeys = alignmentKey == null ? a : a.Select(alignmentKey).ToArray();
        string[] bKeys = alignmentKey == null ? b : b.Select(alignmentKey).ToArray();
        int prefix = 0;
        while (prefix < a.Length && prefix < b.Length && aKeys[prefix] == bKeys[prefix])
            prefix++;
        int suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix &&
            aKeys[a.Length - suffix - 1] == bKeys[b.Length - suffix - 1])
            suffix++;

        int aCount = a.Length - prefix - suffix;
        int bCount = b.Length - prefix - suffix;
        var matches = FindMatches(aKeys, bKeys, prefix, prefix, aCount, bCount);
        bool usedFallback = false;
        var lines = new List<FastFileDiffLine>(Math.Max(a.Length, b.Length));
        int left = 0, right = 0;
        while (left < prefix)
            AddMatch(left, right);
        if (matches != null)
            foreach (var (i, j) in matches)
                AddMatch(i, j);
        else
        {
            // Unique lines can still align large rewrites with many small edits spread across them.
            foreach (var (i, j) in FindAnchors(aKeys, bKeys, prefix, aCount, bCount))
            {
                AlignBefore(i, j);
                AddMatch(i, j);
            }
            AlignBefore(a.Length - suffix, b.Length - suffix);
        }
        while (left < a.Length - suffix || right < b.Length - suffix)
            AddChange(a.Length - suffix, b.Length - suffix);
        while (left < a.Length)
            AddMatch(left, right);
        return new FastFileTextDiffResult(lines, usedFallback);

        void AlignBefore(int endA, int endB)
        {
            var block = FindMatches(aKeys, bKeys, left, right, endA - left, endB - right);
            if (block != null)
                foreach (var (i, j) in block)
                    AddMatch(i, j);
            else
                usedFallback = true;
            while (left < endA || right < endB)
                AddChange(endA, endB);
        }

        void AddMatch(int i, int j)
        {
            while (left < i || right < j)
                AddChange(i, j);
            var change = a[left] == b[right] ? FastFileLineChange.Equal : FastFileLineChange.Changed;
            lines.Add(new FastFileDiffLine(left + 1, a[left], right + 1, b[right], change));
            left++;
            right++;
        }

        void AddChange(int endA, int endB)
        {
            bool hasA = left < endA;
            bool hasB = right < endB;
            // A new statement just before an edited one shouldn't displace the matching assignment.
            // Look only within surplus lines so both sides retain their order and replacement count.
            int surplus = (endB - right) - (endA - left);
            if (hasA && hasB && surplus != 0 && alignmentKey == null)
            {
                if (surplus > 0) hasA = !BetterMatchAhead(a[left], b, right, surplus);
                else hasB = !BetterMatchAhead(b[right], a, left, -surplus);
            }
            lines.Add(new FastFileDiffLine(hasA ? left + 1 : null, hasA ? a[left++] : null,
                hasB ? right + 1 : null, hasB ? b[right++] : null,
                hasA && hasB ? FastFileLineChange.Changed : hasA ? FastFileLineChange.Removed : FastFileLineChange.Added));
        }
    }

    private static bool BetterMatchAhead(string text, string[] candidates, int index, int surplus)
    {
        var line = text.AsSpan().TrimStart();
        int current = line.CommonPrefixLength(candidates[index].AsSpan().TrimStart());
        for (int i = 1; i <= Math.Min(surplus, 12); i++)
        {
            int match = line.CommonPrefixLength(candidates[index + i].AsSpan().TrimStart());
            if (match >= 4 && match > current) return true;
        }
        return false;
    }

    private static string[] Split(string? text) => string.IsNullOrEmpty(text) ? [] : text.ReplaceLineEndings("\n").Split('\n');

    private static IReadOnlyList<(int, int)> FindAnchors(string[] a, string[] b, int first, int aCount, int bCount)
    {
        var left = UniqueLines(a, first, aCount);
        var right = UniqueLines(b, first, bCount);
        var candidates = new List<(int Left, int Right, int Previous)>();
        var rightEnds = new List<int>();
        var anchorEnds = new List<int>();
        for (int i = first; i < first + aCount; i++)
        {
            string line = a[i];
            if (left[line] < 0 || !right.TryGetValue(line, out int j) || j < 0)
                continue;
            int length = ~rightEnds.BinarySearch(j); // Right indexes are unique.
            int index = candidates.Count;
            candidates.Add((i, j, length == 0 ? -1 : anchorEnds[length - 1]));
            if (length == rightEnds.Count)
            {
                rightEnds.Add(j);
                anchorEnds.Add(index);
            }
            else
            {
                rightEnds[length] = j;
                anchorEnds[length] = index;
            }
        }
        if (anchorEnds.Count == 0)
            return [];

        var anchors = new (int, int)[anchorEnds.Count];
        int next = anchorEnds[^1];
        for (int position = anchors.Length - 1; position >= 0; position--)
        {
            var (i, j, previous) = candidates[next];
            anchors[position] = (i, j);
            next = previous;
        }
        return anchors;

        static Dictionary<string, int> UniqueLines(string[] lines, int start, int count)
        {
            var positions = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = start; i < start + count; i++)
                if (!positions.TryAdd(lines[i], i))
                    positions[lines[i]] = -1;
            return positions;
        }
    }

    // Myers line alignment. Bound the edit trace so unrelated large scripts still open.
    private static List<(int, int)>? FindMatches(string[] a, string[] b, int startA, int startB, int aCount, int bCount)
    {
        if (aCount == 0 || bCount == 0)
            return [];
        int maxDistance = Math.Min(512, aCount + bCount);
        if (Math.Abs(aCount - bCount) > maxDistance)
            return null;

        int offset = maxDistance + 1;
        var furthest = new int[2 * offset + 1];
        var trace = new List<int[]>();
        for (int distance = 0; distance <= maxDistance; distance++)
        {
            for (int diagonal = -distance; diagonal <= distance; diagonal += 2)
            {
                int k = offset + diagonal;
                int previous = PreviousDiagonal(furthest, k, diagonal, distance);
                int x = furthest[previous] + (previous < k ? 1 : 0);
                int y = x - diagonal;
                while (x < aCount && y < bCount && a[startA + x] == b[startB + y])
                {
                    x++;
                    y++;
                }
                furthest[k] = x;
                if (x >= aCount && y >= bCount)
                    return Backtrack(aCount, bCount);
            }
            trace.Add((int[])furthest.Clone());
        }
        return null;

        List<(int, int)> Backtrack(int x, int y)
        {
            var matches = new List<(int, int)>();
            for (int distance = trace.Count; distance > 0; distance--)
            {
                int diagonal = x - y;
                var previous = trace[distance - 1];
                int k = PreviousDiagonal(previous, offset + diagonal, diagonal, distance);
                int previousX = previous[k];
                int previousY = previousX - (k - offset);
                while (x > previousX && y > previousY)
                    matches.Add((startA + --x, startB + --y));
                x = previousX;
                y = previousY;
            }
            while (x > 0 && y > 0)
                matches.Add((startA + --x, startB + --y));
            matches.Reverse();
            return matches;
        }

        static int PreviousDiagonal(int[] previous, int k, int diagonal, int distance) =>
            diagonal == -distance || (diagonal != distance && previous[k - 1] < previous[k + 1]) ? k + 1 : k - 1;
    }
}
