namespace FastFileLib;

/// <summary>Shared display LOD policy for placed models, ordered nearest to farthest.</summary>
internal static class MapPropLod
{
    internal const int MaxVertices = 4_000_000;
    internal const int MaxIndices = 12_000_000;

    internal static int Automatic(Func<int, (long Triangles, long Vertices, bool CanReduce)> measure)
    {
        for (int detail = 0; ; detail++)
        {
            var (triangles, vertices, canReduce) = measure(detail);
            if (!canReduce || (triangles <= 300_000 && vertices <= 450_000))
                return detail;
        }
    }

    internal static int Select(int count, bool highDetail, Func<int, (int Available, int Total)> surfaces,
        int detail = 0)
    {
        int fallback = -1;
        int start = Math.Min(detail, count - 1);
        for (int step = 0; step < count; step++)
        {
            // Try coarser levels before returning to finer ones for missing geometry.
            int index = !highDetail ? count - 1 - step :
                start + step < count ? start + step : count - step - 1;
            var (available, total) = surfaces(index);
            if (available == 0) continue;
            if (!highDetail || available == total) return index;
            if (fallback < 0) fallback = index;
        }
        return fallback;
    }
}
