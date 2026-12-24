using System.Buffers.Binary;

namespace FastFileLib;

internal ref partial struct WaWPs3AssetReader
{
    private bool GameWorld()
    {
        const int nodeSize = 0x80;
        if (!Take(0x2C, out int world) || !XString(Word(world)))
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
                            links.Add(new WaWNavigationLink(target, distance, _zone[link + 7] != 0) { Offset = link });
                    }
                editable &= links.Count == count && (Word(node + 0x40) is 0 or Inline);
                nodes[(node - firstNode) / nodeSize] = new WaWNavigationNode(
                    WaWGraphicsWorld.ReadVector(_zone[(node + 0x14)..]), Word(node), links.AsReadOnly());
            }
        }
        int linksEnd = _file;

        // The dynamic node array at +0x0C is reserved in block 1.
        Runtime(world + 0x0C, nodeCount, 16, 16);
        if (!WorldArray(world + 0x14, nodeCount, 2, 2) ||
            !WorldArray(world + 0x18, nodeCount, 2, 2) ||
            !WorldArray(world + 0x20, Word(world + 0x1C), 1, out int visibility, 1))
            return false;
        int visibilityEnd = _file;
        if (!GameWorldTree(world))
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
        }
        return true;
    }

    private bool GameWorldTree(int world)
    {
        const int treeNodeSize = 0x10;
        if (Word(world + 0x28) == 0)
            return true;
        if (!Array(Word(world + 0x24), treeNodeSize, out int root, out int end))
            return false;

        for (; root < end; root += treeNodeSize)
        {
            int node = root;
            int pendingChildren = 0;
            while (true)
            {
                // A negative split axis denotes a leaf. Axes 0 through 2 are branches.
                if ((int)Word(node) < 0)
                {
                    if (!WorldArray(node + 0x0C, Word(node + 8), 2, 2))
                        return false;
                }
                else
                {
                    // Process inline children left to right. Packed pointers add no file bytes.
                    if (Word(node + 8) == Inline)
                        pendingChildren++;
                    if (Word(node + 0x0C) == Inline)
                        pendingChildren++;
                }

                if (pendingChildren == 0)
                    break;
                pendingChildren--;
                if (!Array(1, treeNodeSize, out node, out _))
                    return false;
            }
        }
        return true;
    }
}
