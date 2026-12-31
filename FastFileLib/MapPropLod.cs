namespace FastFileLib;

/// <summary>Shared display LOD policy for placed models, ordered nearest to farthest.</summary>
internal static class MapPropLod
{
    internal const int MaxVertices = 4_000_000;
    internal const int MaxIndices = 12_000_000;

    internal static int Select(int count, bool highDetail, Func<int, (int Available, int Total)> surfaces)
    {
        int fallback = -1;
        for (int step = 0; step < count; step++)
        {
            int index = highDetail ? step : count - 1 - step;
            var (available, total) = surfaces(index);
            if (available == 0) continue;
            if (!highDetail || available == total) return index;
            if (fallback < 0) fallback = index;
        }
        return fallback;
    }
}
