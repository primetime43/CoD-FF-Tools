// =============================================================================
// IW4 (MW2 PS3) zone reader — ported from Jacob Schroeder's FastFile
//   https://github.com/jacob-schroeder/FastFile
// Port of FastFile.Logic/Zone/XFileReadStreamBlocks.cs.
//
// The decompressed zone is read with ONE sequential cursor (ZoneReadContext.Position),
// but the IW4 loader also tracks a position PER stream block (TEMP/LARGE/VERTEX/…). Reads
// advance both the sequential cursor and the *active* block's position. Alignment and
// insert-cell reservation operate on the active block's position — which differs from the
// sequential Position by a per-block constant — so e.g. a shader's bytecode (allocated from
// TEMP while the surrounding asset is in LARGE) aligns to the TEMP cursor, not to Position.
// Getting that wrong is exactly what misaligned standalone materials/techsets.
// =============================================================================

namespace FastFileLib.Iw4;

internal sealed class ZoneReadStreamBlocks
{
    public Iw4Allocations Allocations { get; } = new();
    internal List<Material> Materials { get; } = [];
    internal List<GfxImage> Images { get; } = [];
    internal List<XModel> ModelDefinitions { get; } = [];
    internal List<Iw4ModelGeometry> Models { get; } = [];
    private readonly Dictionary<int, XSurface> _attributeBuffers = [];
    private readonly List<(XSurface Surface, int FileOffset)> _shared = [];

    internal void RecordAttributes(XSurface surface, int address, Pointer pointer)
    {
        if (address >= 0)
            _attributeBuffers.Add(address, surface);
        else if (pointer.Kind == PointerKind.Offset && pointer.StreamBlockIndex == (int)ZoneStreamBlock.Physical)
        {
            Allocations.SharedAttributeCount++;
            if (_attributeBuffers.TryGetValue(pointer.Offset, out var source) && source.VertexCount == surface.VertexCount)
                _shared.Add((surface, source.AttributeOffset));
        }
    }

    internal void FinishPhysical(bool complete)
    {
        Allocations.PhysicalBytes = _positions[(int)ZoneStreamBlock.Physical];
        if (!complete || Allocations.PhysicalBytes != BlockSize(ZoneStreamBlock.Physical)) return;
        foreach (var (surface, fileOffset) in _shared)
            surface.SharedAttributeOffset = fileOffset;
        Allocations.ResolvedAttributes = _shared.Count;
    }

    private const int MinBlockCount = 8; // XFILE_BLOCK.MAX_XFILE_COUNT

    private readonly int[] _blockSizes;
    private readonly int[] _positions;
    private readonly Stack<(int PreviousBlockIndex, int SavedPosition)> _stack = new();
    private int _activeBlockIndex;

    public ZoneReadStreamBlocks(int[] blockSizes)
    {
        int count = Math.Max(MinBlockCount, blockSizes.Length);
        _blockSizes = new int[count];
        _positions = new int[count];
        for (int i = 0; i < blockSizes.Length && i < count; i++)
            _blockSizes[i] = blockSizes[i];

        _positions[(int)ZoneStreamBlock.Temp] = BlockSize(ZoneStreamBlock.Temp);
        // LARGE starts with the script pointer array and its inline strings at offset zero.
        _activeBlockIndex = (int)ZoneStreamBlock.Temp;
    }

    internal LargeAllocationWalk? LargeWalk { get; private set; }

    public void RegisterPool(XAsset[] slots, int offset)
    {
        Allocations.RegisterPool(slots, offset, LargeSize);
        if (Allocations.PoolBlockOffset.HasValue && slots.All(s => s.Type is
            XAssetType.Techset or XAssetType.MenuFile or XAssetType.Menu or XAssetType.Weapon or
            XAssetType.StringTable or XAssetType.StructuredDataDef or XAssetType.Localize or XAssetType.RawFile))
            LargeWalk = new();
    }

    public int LargeSize => BlockSize(ZoneStreamBlock.Large);
    public int ActiveBlockIndex => _activeBlockIndex;
    public int ActivePosition => _positions[_activeBlockIndex];

    public void PushStreamBlock(ZoneStreamBlock block) => PushStreamBlock((int)block);

    public void PushStreamBlock(int blockIndex)
    {
        if (blockIndex < 0 || blockIndex >= _positions.Length)
            throw new InvalidDataException($"Invalid XFile stream block index {blockIndex:N0}.");

        var previousBlockIndex = _activeBlockIndex;
        _activeBlockIndex = blockIndex;
        // Save the block-being-pushed-to's current position (the reference records it AFTER switching).
        _stack.Push((previousBlockIndex, _positions[_activeBlockIndex]));
    }

    public void PopStreamBlock()
    {
        if (_stack.Count == 0)
            throw new InvalidDataException("Cannot pop an XFile stream block because the stack is empty.");

        var (previousBlockIndex, savedPosition) = _stack.Pop();
        // TEMP is scratch: its position is rolled back on pop (other blocks keep their advances).
        if (_activeBlockIndex == (int)ZoneStreamBlock.Temp)
            _positions[_activeBlockIndex] = savedPosition;

        _activeBlockIndex = previousBlockIndex;
    }

    /// <summary>Aligns the active block's position and returns the padding amount.</summary>
    public int AlignAndGetPadding(int alignment)
    {
        if (alignment <= 0)
            throw new InvalidDataException($"Cannot align XFile stream block with invalid alignment {alignment:N0}.");

        var position = ActivePosition;
        var remainder = position % alignment;
        if (remainder == 0)
            return 0;

        var padding = alignment - remainder;
        _positions[_activeBlockIndex] = position + padding;
        return padding;
    }

    public void Align(int alignment) => AlignAndGetPadding(alignment);

    public void Advance(int byteCount)
    {
        if (byteCount < 0)
            throw new InvalidDataException($"Cannot advance an XFile stream block by a negative byte count: {byteCount:N0}.");

        _positions[_activeBlockIndex] += byteCount;
    }

    private int BlockSize(ZoneStreamBlock block)
    {
        int index = (int)block;
        return index >= 0 && index < _blockSizes.Length ? _blockSizes[index] : 0;
    }
}
