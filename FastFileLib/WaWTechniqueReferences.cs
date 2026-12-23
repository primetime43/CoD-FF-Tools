namespace FastFileLib;

/// <summary>Maps packed PS3 technique pointers using their verified block offsets.</summary>
public sealed class WaWTechniqueReferences
{
    private readonly Dictionary<uint, WaWTechnique> _techniques = new();

    public static WaWTechniqueReferences Create(IEnumerable<WaWTechSet> sets)
    {
        var result = new WaWTechniqueReferences();
        foreach (var set in sets)
            foreach (var slot in set.Techniques)
                if (slot.Pointer == uint.MaxValue)
                    result._techniques.TryAdd(0x80000000 + (uint)slot.BlockOffset + 1, slot);

        return result;
    }

    public bool TryResolve(uint pointer, out WaWTechnique technique) => _techniques.TryGetValue(pointer, out technique);
}
