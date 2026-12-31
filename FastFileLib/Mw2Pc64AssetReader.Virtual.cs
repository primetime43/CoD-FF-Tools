using System.Text;

namespace FastFileLib;

internal sealed partial class Mw2Pc64AssetReader
{
    // Block 3 holds strings and nested allocations. Asset headers live in TEMP.
    // Runtime alignment and pointer insertion change this cursor, never the file position.
    private const long Block3 = 0x30000000;
    private long? virtualOffset;
    private readonly Dictionary<ulong, (int Start, int Length)> strings = [];

    private void Anchor(long offset)
    {
        virtualOffset = offset >= 0 && offset < U(0x14) && offset < 0x10000000 ? offset : null;
    }

    private void Allocate(int bytes, int alignment)
    {
        if (virtualOffset is not long offset) return;
        long next = ((offset + alignment - 1) & -alignment) + bytes;
        virtualOffset = next <= U(0x14) && next <= 0x10000000 ? next : null;
    }

    private void RememberString(int start, int length)
    {
        if (virtualOffset is not long offset) return;
        Allocate(length + 1, 1);
        if (virtualOffset == null) return;
        ulong pointer = (ulong)(Block3 + offset + 1);
        if (!strings.TryAdd(pointer, (start, length)))
            strings[pointer] = (-1, 0); // conflicting allocations cannot supply a shared value
    }

    private string? SharedString(ulong pointer)
    {
        return strings.TryGetValue(pointer, out var source) && source.Start >= 0
            ? Encoding.UTF8.GetString(data, source.Start, source.Length) : null;
    }

    // Only anchor to the leaf-brush array when the nonempty leaves partition
    // the entire inline array, with every packed pointer agreeing on its base.
    private void AnchorLeaves(int c, int leaves, int brushes)
    {
        if (leaves < 0 || brushes < 0 || U(c + 136) <= 0) return;
        long first = 0, consumed = 0;
        for (int i = 0; i < U(c + 120); i++)
        {
            int leaf = leaves + i * 24;
            int count = (short)H(leaf + 2);
            if (count <= 0) continue;
            long address = (long)Ptr(leaf + 8);
            if (consumed == 0) first = address;
            if (address != first + consumed * 2 || address >> 28 != 3) return;
            consumed += count;
        }
        if (consumed != U(c + 136)) return;
        Anchor(first - Block3 - 1);
        Allocate(leaves - brushes, 2);
        Allocate(pos - leaves, 4);
    }
}
