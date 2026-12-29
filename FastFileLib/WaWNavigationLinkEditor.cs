using System.Buffers.Binary;

namespace FastFileLib;

public static class WaWNavigationLinkEditor
{
    private const int LinkSize = 12;
    private const byte RemovedLinkTag = 0xD7;

    // The engine indexes visibility by node pair. Its loader consumes the declared
    // byte count, so a tail of removed records preserves all following allocations.
    internal static WaWNavigationGraph? ReadGraph(ReadOnlySpan<byte> zone, WaWNavigationNode[] nodes, WaWNavigationLayout layout)
    {
        var reader = new WaWPathReader(zone, layout.LittleEndian);
        int bytes = layout.VisibilityEnd - layout.Visibility - layout.VisibleBytes;
        if (bytes < 0 || bytes % LinkSize != 0)
            return null;
        if (bytes == 0)
            return new WaWNavigationGraph(nodes, layout);

        int tail = layout.VisibilityEnd - bytes;
        var removed = new Dictionary<int, Dictionary<int, WaWNavigationLink>>();
        for (int offset = tail; offset < layout.VisibilityEnd; offset += LinkSize)
        {
            var record = zone.Slice(offset, LinkSize);
            int node = reader.HalfWord(offset + 8);
            int target = reader.HalfWord(offset + 4);
            float distance = reader.Single(offset);
            if (record[11] != RemovedLinkTag || node >= nodes.Length || target >= nodes.Length ||
                !float.IsFinite(distance) || distance < 0)
                return null;
            if (!removed.TryGetValue(node, out var byIndex))
                removed.Add(node, byIndex = new());
            if (!byIndex.TryAdd(record[10], new WaWNavigationLink(target, distance, record[7] != 0)
                { IsRemoved = true, Offset = offset, DisconnectCount = record[6] }))
                return null;
        }
        var merged = (WaWNavigationNode[])nodes.Clone();
        foreach (var (node, byIndex) in removed)
        {
            var links = new WaWNavigationLink[nodes[node].Links.Count + byIndex.Count];
            if (links.Length > ushort.MaxValue || byIndex.Keys.Any(index => index >= links.Length) ||
                zone.Slice(layout.Nodes + node * 128 + 64, 4).ContainsAnyExcept((byte)0xFF))
                return null;
            int active = 0;
            for (int i = 0; i < links.Length; i++)
                links[i] = byIndex.TryGetValue(i, out var link) ? link : nodes[node].Links[active++];
            merged[node] = nodes[node] with { Links = Array.AsReadOnly(links) };
        }
        return new WaWNavigationGraph(merged, layout);
    }

    public static WaWNavigationGraph WithEdits(WaWNavigationGraph graph, IReadOnlyDictionary<(int Node, int Link), bool> edited)
    {
        var nodes = graph.Nodes.ToArray();
        foreach (var group in edited.GroupBy(pair => pair.Key.Node))
        {
            int node = group.Key;
            var links = nodes[node].Links.ToArray();
            foreach (var (key, removed) in group)
                links[key.Link] = links[key.Link] with { IsRemoved = removed };
            nodes[node] = nodes[node] with { Links = Array.AsReadOnly(links) };
        }
        return new WaWNavigationGraph(nodes, graph.Layout) { Data = graph.Data };
    }

    public static byte[] CreatePatch(ReadOnlySpan<byte> zone, WaWNavigationGraph graph,
        IReadOnlyDictionary<(int Node, int Link), bool> edited)
    {
        if (graph.Layout is not { } layout || layout.VisibilityEnd > zone.Length)
            throw new InvalidDataException("This navigation graph has no verified link storage.");
        if (edited.Keys.Any(key => (uint)key.Node >= graph.Nodes.Count ||
            (uint)key.Link >= graph.Nodes[key.Node].Links.Count))
            throw new InvalidDataException("The selected navigation link is unavailable.");

        var reader = new WaWPathReader(zone, layout.LittleEndian);
        byte[] patch = zone[layout.Header..layout.VisibilityEnd].ToArray();
        void WriteHalf(int p, ushort value)
        {
            if (layout.LittleEndian) BinaryPrimitives.WriteUInt16LittleEndian(patch.AsSpan(p), value);
            else BinaryPrimitives.WriteUInt16BigEndian(patch.AsSpan(p), value);
        }
        var removed = new List<(int Node, int Link, int Offset)>();
        int cursor = layout.LinksStart - layout.Header;
        for (int node = 0; node < graph.Nodes.Count; node++)
        {
            int count = 0;
            var links = graph.Nodes[node].Links;
            for (int index = 0; index < links.Count; index++)
            {
                var link = links[index];
                var record = zone.Slice(link.Offset, LinkSize);
                if (reader.HalfWord(link.Offset + 4) != link.TargetIndex)
                    throw new InvalidDataException("A link has changed since the zone was read.");
                bool remove = edited.TryGetValue((node, index), out var value) ? value : link.IsRemoved;
                if (remove)
                {
                    if (index > byte.MaxValue || (!link.IsRemoved && record[8..].IndexOfAnyExcept((byte)0) >= 0))
                        throw new InvalidDataException("This link has extra stored data and cannot be removed with the verified layout.");
                    removed.Add((node, index, link.Offset));
                    continue;
                }
                record.CopyTo(patch.AsSpan(cursor, LinkSize));
                if (link.IsRemoved)
                    patch.AsSpan(cursor + 8, 4).Clear();
                cursor += LinkSize;
                count++;
            }
            WriteHalf(layout.Nodes - layout.Header + node * 0x80 + 0x3E, checked((ushort)count));
        }
        var tables = zone[layout.LinksEnd..(layout.Visibility + layout.VisibleBytes)];
        tables.CopyTo(patch.AsSpan(cursor));
        cursor += tables.Length;
        foreach (var (node, index, offset) in removed)
        {
            zone.Slice(offset, 8).CopyTo(patch.AsSpan(cursor));
            WriteHalf(cursor + 8, (ushort)node);
            patch[cursor + 10] = (byte)index;
            patch[cursor + 11] = RemovedLinkTag;
            cursor += LinkSize;
        }
        if (cursor != patch.Length)
            throw new InvalidDataException("The navigation edit changed the verified asset size.");
        FastFileConstants.WriteUInt32(patch, 0x1C, (uint)(layout.VisibleBytes + removed.Count * LinkSize), layout.LittleEndian);
        return patch;
    }
}
