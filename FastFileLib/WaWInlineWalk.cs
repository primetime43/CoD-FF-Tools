namespace FastFileLib;

/// <summary>Resolved static world brushes and their additional clipping planes on PC and Wii.</summary>
internal sealed record WaWInlineWalk(bool[] World, WaWMapTable<WaWBrushSide> Sides, uint SideAddress,
    WaWMapTable<WaWPlane> Planes, uint PlaneAddress)
{
    internal static WaWInlineWalk? Read(byte[] zone, WaWCollisionMap map, int header, int planes, int sides, int bsp)
    {
        if (map.InlineBrushes is not { } tables || map.BrushOffset < 0 || map.BrushCount == 0) return null;
        var world = tables.WorldBrushes(zone, map, WaWCollisionTriangle.PlayerMask, out _, out uint indices);
        if (world.Length == 0) return null;

        uint Word(int field) => map.Word(zone.AsSpan(header + field));
        uint planeCount = Word(8), planeAddress = Word(12);
        uint sideCount = Word(0x20), edges = Word(0x28), nodes = Word(0x30), leaves = Word(0x38);

        // The packed leaf indices immediately follow the leaves. Only the edge byte
        // stream can require alignment between the side and leaf index allocations.
        long sideAddress = indices - leaves * 44L - nodes * 8L - ((edges + 3L) & ~3L) - sideCount * 12L;
        long block = map.LittleEndian ? 0x80000001L : 0xE0000001L;
        if (sideAddress < block || ((sideAddress - block) & 3) != 0 ||
            (sideCount != 0 && sides + sideCount * 12L + edges + nodes * 8L + leaves * 44L != tables.Indices) ||
            (nodes != 0 && bsp + nodes * 8L + leaves * 44L != tables.Indices)) return null;

        int used = 0;
        for (int i = 0; i < map.BrushCount; i++)
        {
            int brush = map.BrushOffset + i * 80;
            uint count = map.Word(zone.AsSpan(brush + 28));
            uint pointer = map.Word(zone.AsSpan(brush + 32));
            if (count > 1024 || count > sideCount - used ||
                pointer != (count == 0 ? 0 : sideAddress + used * 12L)) return null;
            used += (int)count;
        }
        if (used != sideCount) return null;

        var sideTable = new WaWMapTable<WaWBrushSide>(sides, sideCount, 12, map.ReadSide);
        var planeTable = new WaWMapTable<WaWPlane>(planes, planeCount, 20, map.ReadPlane);
        if (sideCount == 0 && nodes == 0) return new(world, sideTable, 0, planeTable, 0);

        // The collision header points back into block 4 of the preceding graphics world.
        // Accept a shared plane table only when the BSP and side references also agree.
        long start = planeAddress - 0x80000001L;
        long capacity = map.Word(zone.AsSpan(24));
        if (planes < 0 || start < 0 || (start & 3) != 0 || capacity > 1L << 29 ||
            start + planeCount * 20L > capacity || planeCount == 0) return null;
        int first = int.MaxValue, last = -1;
        for (int i = 0; i < sideCount; i++)
            if (!CheckPlane(sides + i * 12)) return null;
        for (int i = 0; i < nodes; i++)
            if (!CheckPlane(bsp + i * 8)) return null;
        if (first != 0 || last != planeTable.Count - 1) return null;
        return new(world, sideTable, (uint)sideAddress, planeTable, planeAddress);

        bool CheckPlane(int field)
        {
            int index = WaWPlayerClip.TableIndex(map.Word(zone.AsSpan(field)), planeAddress, planeTable, 1);
            if (index < 0) return false;
            first = Math.Min(first, index);
            last = Math.Max(last, index);
            var plane = planeTable.Read(zone, index);
            return float.IsFinite(plane.Distance) && MathF.Abs(plane.Normal.LengthSquared() - 1) < 0.001f;
        }
    }
}
