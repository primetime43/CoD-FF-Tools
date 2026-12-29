namespace FastFileLib;

/// <summary>PC and Wii leaf and vertex arrays, in file offsets. Packed addresses are one-based.</summary>
internal readonly record struct WaWInlineBrushTables(int Nodes, int NodeCount, int Indices, int IndexCount,
    int Vertices, int VertexCount, bool HasBoxBrush)
{
    // Derive the block-relative addresses only if the serialized references account for
    // both arrays exactly, including alignment that consumes no bytes in the file.
    internal bool[] WorldBrushes(byte[] zone, WaWCollisionMap map, uint maskFilter, out uint vertexAddress, out uint indexAddress)
    {
        vertexAddress = indexAddress = 0;
        if (Nodes < 0 || Indices < 0 || Vertices < 0 || IndexCount <= 0 || VertexCount <= 0 ||
            NodeCount <= 0 || Nodes != Indices + 2L * IndexCount || Vertices < Nodes + 20L * NodeCount ||
            map.BrushOffset < Vertices + 12L * VertexCount || zone.Length < 0x28) return [];

        uint block = map.LittleEndian ? 4u : 7u;
        long blockStart = ((long)block << 29) + 1;
        long capacity = map.Word(zone.AsSpan(8 + (int)block * 4));
        if (capacity > 1L << 29) return [];
        var lists = new List<(uint Pointer, int Count, uint Mask)>();
        int inline = Nodes + 20 * NodeCount;
        var local = new bool[map.BrushCount];
        for (int i = 0; i < NodeCount; i++)
        {
            int n = Nodes + i * 20;
            int count = (short)map.Half(zone.AsSpan(n + 2));
            if (count <= 0) continue;
            uint pointer = map.Word(zone.AsSpan(n + 8));
            if (pointer != uint.MaxValue)
            {
                lists.Add((pointer, count, map.Word(zone.AsSpan(n + 4))));
                continue;
            }

            // Inline lists can include movable submodels. Exclude them even if a
            // brush also appears in a packed world list.
            if (count > (Vertices - inline) / 2) return [];
            for (int j = 0; j < count; j++, inline += 2)
            {
                int index = map.Half(zone.AsSpan(inline));
                // The separate box brush at +0xB8 can occupy the slot after the array.
                if (index == local.Length && HasBoxBrush) continue;
                if (index >= local.Length) return [];
                local[index] = true;
            }
        }
        if (lists.Count == 0) return [];
        lists.Sort((a, b) => a.Pointer.CompareTo(b.Pointer));
        long first = lists[0].Pointer - blockStart;
        if (first < 0 || (first & 1) != 0) return [];
        int cursor = 0;
        var world = new bool[map.BrushCount];
        foreach (var (pointer, count, contents) in lists)
        {
            if (pointer - blockStart != first + 2L * cursor || count > IndexCount - cursor) return [];
            uint mask = 0;
            for (int j = 0; j < count; j++, cursor++)
            {
                int index = map.Half(zone.AsSpan(Indices + cursor * 2));
                if (index >= world.Length) return [];
                mask |= map.Word(zone.AsSpan(map.BrushOffset + index * 80 + 12));
                if ((contents & maskFilter) != 0) world[index] = true;
                else local[index] = true;
            }
            // A saved disable leaves the broad phase conservatively including players.
            if (mask != contents && (mask | WaWPlayerClip.Player) != contents) return [];
        }
        if (cursor != IndexCount) return [];
        static long Align4(long n) => (n + 3) & ~3L;
        long nodes = Align4(first + IndexCount * 2L);
        long vertices = Align4(nodes + inline - Nodes) + (Vertices - inline);
        if (vertices + 12L * VertexCount > capacity) return [];
        int used = 0;
        for (int i = 0; i < map.BrushCount; i++)
        {
            int brush = map.BrushOffset + i * 80;
            uint count = map.Word(zone.AsSpan(brush + 72));
            uint pointer = map.Word(zone.AsSpan(brush + 76));
            if (count > VertexCount - used || pointer - blockStart != vertices + 12L * used) return [];
            used += (int)count;
            world[i] &= !local[i];
        }
        if (used != VertexCount) return [];
        indexAddress = lists[0].Pointer;
        vertexAddress = (uint)(blockStart + vertices);
        return world;
    }
}
