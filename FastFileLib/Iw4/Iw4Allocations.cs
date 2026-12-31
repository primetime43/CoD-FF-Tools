namespace FastFileLib.Iw4;

/// <summary>Block-4 pool addresses and PHYSICAL allocation measurements, independent of file offsets.</summary>
public sealed class Iw4Allocations
{
    public int? PoolBlockOffset { get; private set; }
    public int PoolBytes { get; private set; }
    public int PackedImageBytes { get; internal set; }
    public int PhysicalBytes { get; internal set; }
    public int InferredImageLinks { get; internal set; }
    public int InferredMaterialHandles { get; internal set; }
    public int InferredLodGroups { get; internal set; }
    public int ResolvedLargeBuffers { get; internal set; }
    public int InferredLargeBuffers { get; internal set; }
    public int SharedAttributeCount { get; internal set; }
    public int ResolvedAttributes { get; internal set; }
    public int ImageCount { get; internal set; }
    internal int? LargePrefixFileEnd { get; set; }
    public int? LargePrefixEnd { get; internal set; }
    public int? LargeTablePrefixEnd => LargePrefixEnd;
    public int? ReplayedLargeBytes { get; internal set; }
    public int CheckedIntermediateBytes { get; internal set; }
    public int CheckedSoundLists { get; internal set; }
    public int CheckedTableCells { get; internal set; }
    public int ResolvedLargeDirect { get; internal set; }
    public int ResolvedLargeAliases { get; internal set; }
    public int AliasCount { get; private set; }
    public int ResolvedAliases { get; private set; }

    private XAsset[] _slots = [];

    // Plain inline pool definitions already have an alias cell in the pool. Only the
    // insert marker can reserve another cell outside it.
    internal IEnumerable<T> PoolDefinitions<T>() where T : BaseAsset
    {
        foreach (var slot in _slots)
            if (slot.XAssetPtr is { Raw: -1, Result: T asset } && slot.Type == asset.Type)
                yield return asset;
    }

    internal void RegisterPool(XAsset[] slots, int offset, int capacity)
    {
        int bytes = checked(slots.Length * ZoneAssetPool.RecordSize);
        if (offset < 0 || offset > capacity - (long)bytes) return;
        _slots = slots;
        PoolBlockOffset = offset;
        PoolBytes = bytes;
    }

    // Only call for a known asset wrapper. A direct pointer at the same address has different semantics.
    internal void BindAlias<T>(ZonePointer<T> pointer) where T : BaseAsset
    {
        if (pointer.Kind != PointerKind.Offset) return;
        AliasCount++;
        if (pointer.StreamBlockIndex != (int)ZoneStreamBlock.Large || PoolBlockOffset is not int start)
            return;

        // Each XAsset is [type, header]. The address must be the header cell of a loaded slot.
        int relative = pointer.Offset - start - sizeof(int);
        if (relative < 0 || relative >= PoolBytes || relative % ZoneAssetPool.RecordSize != 0)
            return;
        int index = relative / ZoneAssetPool.RecordSize;
        var slot = _slots[index];
        if (slot.XAssetPtr is not { Kind: PointerKind.Inline, Result: T target } || target.Type != slot.Type)
            return;
        pointer.PoolIndex = index;
        pointer.SetResult(target);
        ResolvedAliases++;
    }
}
