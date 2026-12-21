namespace FastFileLib;

internal ref partial struct WaWPs3AssetReplay
{
    private bool GameWorld()
    {
        const int nodeSize = 0x80;
        if (!Take(0x2C, out int world) || !XString(Word(world)))
            return false;

        uint nodeCount = Word(world + 4);
        if (Word(world + 8) != 0)
        {
            if (!Array(nodeCount, nodeSize, out int node, out int end))
                return false;

            // The script-string IDs are in the fixed node. Its link array follows the node table.
            for (; node < end; node += nodeSize)
                if (!WorldArray(node + 0x40, HalfWord(node + 0x3E), 0x0C))
                    return false;
        }

        // The dynamic node array at +0x0C is reserved in block 1.
        return WorldArray(world + 0x14, nodeCount, 2, 2) &&
            WorldArray(world + 0x18, nodeCount, 2, 2) &&
            WorldArray(world + 0x20, Word(world + 0x1C), 1, 1) && GameWorldTree(world);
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
