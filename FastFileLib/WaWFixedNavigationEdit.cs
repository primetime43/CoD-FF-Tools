namespace FastFileLib;

/// <summary>One set of directed link changes for a verified native game world.</summary>
public sealed class WaWFixedNavigationEdit
{
    private readonly WaWNavigationGraph _original;
    private readonly Dictionary<(int Node, int Link), bool> _changes;
    internal int Pool { get; }

    public WaWFixedNavigationEdit(int pool, WaWNavigationGraph original,
        IReadOnlyDictionary<(int Node, int Link), bool> changes)
    {
        Pool = pool;
        _original = original;
        _changes = new(changes);
    }

    internal void Check(byte[] originalZone, byte[] bytes, List<WaWAssetRange> ranges, bool reopened)
    {
        var asset = ranges.FirstOrDefault(r => r.PoolOffset == Pool);
        if (asset.Navigation is not { Layout: { } layout } current || _original.Layout is not { } prior ||
            layout.Header != asset.StartOffset || layout.Header != prior.Header || layout.VisibilityEnd != prior.VisibilityEnd ||
            layout.VisibilityEnd > asset.EndOffset || current.Nodes.Count != _original.Nodes.Count ||
            current.Data == null || _original.Data == null || !current.Data.Visibility.Span.SequenceEqual(_original.Data.Visibility.Span) ||
            !current.Data.ChainForNode.SequenceEqual(_original.Data.ChainForNode) ||
            !current.Data.NodeForChain.SequenceEqual(_original.Data.NodeForChain))
            throw new InvalidDataException($"Missing or changed navigation data in pool slot 0x{Pool:X}.");

        for (int n = 0; n < current.Nodes.Count; n++)
        {
            var before = _original.Nodes[n];
            var after = current.Nodes[n];
            if (before.Links.Count != after.Links.Count ||
                before with { Links = after.Links, DeclaredLinks = after.DeclaredLinks } != after)
                throw new InvalidDataException($"Navigation node {n} changed.");
            for (int i = 0; i < before.Links.Count; i++)
            {
                var link = before.Links[i];
                bool removed = reopened && _changes.TryGetValue((n, i), out bool value) ? value : link.IsRemoved;
                if (link with { Offset = after.Links[i].Offset, IsRemoved = removed } != after.Links[i])
                    throw new InvalidDataException($"Navigation link {n} → {link.TargetIndex} changed unexpectedly.");
            }
        }
        if (!reopened)
        {
            if (prior != layout || _changes.Count == 0)
                throw new InvalidDataException("A navigation edit is empty or stale.");
            WaWNavigationLinkEditor.CreatePatch(originalZone, current, _changes).CopyTo(bytes, layout.Header);
            return;
        }

        // The inverse must put every byte back, including counts, chain tables and any older restore records.
        var inverse = _changes.Keys.ToDictionary(k => k, k => _original.Nodes[k.Node].Links[k.Link].IsRemoved);
        var restored = WaWNavigationLinkEditor.CreatePatch(bytes, current, inverse);
        if (!restored.AsSpan().SequenceEqual(originalZone.AsSpan(prior.Header, prior.VisibilityEnd - prior.Header)))
            throw new InvalidDataException($"Navigation changes in {asset.Name} could not be reversed exactly.");
    }
}
