using System.Buffers.Binary;

namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool GameWorld()
    {
        const int nodeSize = 0x80;
        if (!Take(0x2C, out int world) || !XString(ReferenceWord(world)))
            return false;

        uint nodeCount = Word(world + 4);
        WaWNavigationNode[] nodes = [];
        int firstNode = -1, linksStart = -1;
        bool editable = Word(world + 8) == Inline && nodeCount is > 1 and <= ushort.MaxValue;
        if (Word(world + 8) != 0)
        {
            if (!Array(nodeCount, nodeSize, out firstNode, out int end))
                return false;
            linksStart = end;

            if (_models != null)
                nodes = new WaWNavigationNode[nodeCount];
            // The script-string IDs are in the fixed node. Its link array follows the node table.
            for (int node = firstNode; node < end; node += nodeSize)
            {
                const int linkSize = 0x0C;
                int count = HalfWord(node + 0x3E);
                if (!WorldArray(node + 0x40, (uint)count, linkSize, out int firstLink))
                    return false;
                if (_models == null)
                    continue;

                var links = new List<WaWNavigationLink>(firstLink >= 0 ? count : 0);
                if (firstLink >= 0)
                    for (int link = firstLink; link < firstLink + count * linkSize; link += linkSize)
                    {
                        int target = HalfWord(link + 4);
                        float distance = BinaryPrimitives.ReadSingleBigEndian(_zone[link..]);
                        if (target < nodeCount && float.IsFinite(distance) && distance >= 0)
                            links.Add(new WaWNavigationLink(target, distance, _zone[link + 7] != 0)
                            {
                                Offset = link, DisconnectCount = _zone[link + 6], BadPlaceCounts = Word(link + 8)
                            });
                    }
                editable &= links.Count == count && (Word(node + 0x40) is 0 or Inline);
                nodes[(node - firstNode) / nodeSize] = new WaWNavigationNode(ModelVector(node + 0x14), Word(node), links.AsReadOnly())
                {
                    SpawnFlags = HalfWord(node + 4), TargetName = HalfWord(node + 6), LinkName = HalfWord(node + 8),
                    Noteworthy = HalfWord(node + 10), Target = HalfWord(node + 12), AnimationScript = HalfWord(node + 14),
                    AnimationFunction = (int)Word(node + 16), Angle = Single(node + 0x20),
                    Forward = new(Single(node + 0x24), Single(node + 0x28)), Radius = Single(node + 0x2C),
                    MinUseDistanceSquared = Single(node + 0x30), OverlapFirst = (short)HalfWord(node + 0x34),
                    OverlapSecond = (short)HalfWord(node + 0x36), ChainId = (short)HalfWord(node + 0x38),
                    ChainDepth = (short)HalfWord(node + 0x3A), ChainParent = (short)HalfWord(node + 0x3C),
                    DeclaredLinks = (ushort)count,
                    State = new(Word(node + 0x44), (int)Word(node + 0x48), (int)Word(node + 0x4C),
                        (int)Word(node + 0x50), (int)Word(node + 0x54), (int)Word(node + 0x58),
                        (short)HalfWord(node + 0x5C), (short)HalfWord(node + 0x5E), (short)HalfWord(node + 0x60),
                        (short)HalfWord(node + 0x62), (int)Word(node + 0x64), Word(node + 0x68), Word(node + 0x6C),
                        Word(node + 0x70), Single(node + 0x74), Single(node + 0x78), Single(node + 0x7C))
                };
            }
        }
        int linksEnd = _file;

        // The dynamic node array at +0x0C is reserved in block 1.
        Runtime(world + 0x0C, nodeCount, 16, 16);
        if (!WorldArray(world + 0x14, nodeCount, 2, out int chains, 2) ||
            !WorldArray(world + 0x18, nodeCount, 2, out int reverse, 2) ||
            !WorldArray(world + 0x20, Word(world + 0x1C), 1, out int visibility, 1))
            return false;
        int visibilityEnd = _file;
        List<WaWPathTreeNode>? tree = _models == null ? null : [];
        if (!GameWorldTree(world, tree))
            return false;
        if (_models != null)
        {
            _models.Navigation = new WaWNavigationGraph(nodes);
            if (editable && Word(world + 0x20) == Inline &&
                Word(world + 0x14) is 0 or Inline && Word(world + 0x18) is 0 or Inline)
            {
                int visibilityBytes = (int)(((long)nodeCount * (nodeCount - 1) + 7) / 8);
                var layout = new WaWNavigationLayout(world, firstNode, linksStart, linksEnd, visibility, visibilityBytes, visibilityEnd);
                _models.Navigation = WaWNavigationLinkEditor.ReadGraph(_zone, nodes, layout) ?? _models.Navigation;
            }
            // Removed links occupy a private tail and are not part of the visibility bitset.
            int length = _models.Navigation.Layout?.VisibleBytes ?? (visibilityEnd - visibility);
            _models.Navigation.Data = new(nodeCount, Word(world + 0x10), PathIndices(chains, nodeCount),
                PathIndices(reverse, nodeCount), Word(world + 0x1C),
                visibility < 0 ? default : _zone.Slice(visibility, length).ToArray(),
                Word(world + 0x24), tree!.AsReadOnly());
        }
        return true;
    }

    private IReadOnlyList<ushort> PathIndices(int offset, uint count)
    {
        if (offset < 0) return [];
        var indices = new ushort[count];
        for (int i = 0; i < indices.Length; i++) indices[i] = HalfWord(offset + i * 2);
        return System.Array.AsReadOnly(indices);
    }

    private bool GameWorldTree(int world, List<WaWPathTreeNode>? tree)
    {
        const int treeNodeSize = 0x10;
        if (Word(world + 0x28) == 0)
            return true;
        int rootBlock = (_block + 3) & ~3;
        if (!Array(Word(world + 0x24), treeNodeSize, out int root, out int end))
            return false;

        var addresses = tree == null ? null : new Dictionary<uint, int>();
        var children = new Stack<(int Parent, bool Right)>();
        int rootIndex = 0;
        for (; root < end; root += treeNodeSize, rootIndex++)
        {
            int node = root;
            int nodeBlock = rootBlock + rootIndex * treeNodeSize;
            while (true)
            {
                // A negative split axis denotes a leaf. Axes 0 through 2 are branches.
                int indices = -1;
                if ((int)Word(node) < 0)
                {
                    if (!WorldArray(node + 0x0C, Word(node + 8), 2, out indices, 2))
                        return false;
                }
                else
                {
                    // Push right first to consume the left subtree first.
                    if (ReferenceWord(node + 0x0C) == Inline)
                        children.Push((tree?.Count ?? 0, true));
                    if (ReferenceWord(node + 8) == Inline)
                        children.Push((tree?.Count ?? 0, false));
                }

                addresses?.Add(WaWModelReadContext.Block4Pointer(nodeBlock), tree!.Count);
                tree?.Add(new(node, rootIndex, (int)Word(node), Single(node + 4), Word(node + 8),
                    Word(node + 0x0C), PathIndices(indices, Word(node + 8))));
                if (!children.TryPop(out var child))
                    break;
                if (tree != null)
                {
                    if (child.Right) tree[child.Parent].RightIndex = tree.Count;
                    else tree[child.Parent].LeftIndex = tree.Count;
                }
                nodeBlock = (_block + 3) & ~3;
                if (!Array(1, treeNodeSize, out node, out _))
                    return false;
            }
        }
        // Packed branches can point forward to another root in the same contiguous table.
        if (tree != null)
            foreach (var branch in tree)
            {
                if (branch.Axis < 0) continue;
                if (addresses!.TryGetValue(branch.First, out int left)) branch.LeftIndex = left;
                if (addresses.TryGetValue(branch.Second, out int right)) branch.RightIndex = right;
            }
        return true;
    }
}
