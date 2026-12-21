namespace FastFileLib;

/// <summary>Maps packed PS3 technique pointers to inline technique headers.</summary>
public sealed class WaWTechniqueReferences
{
    private const uint Block4 = 0x80000000;
    private const uint OffsetMask = 0x1FFFFFFF;
    private readonly Dictionary<uint, WaWTechnique> _exact = new();
    private readonly Dictionary<uint, WaWTechnique> _matched = new();

    public static WaWTechniqueReferences Create(IEnumerable<WaWTechSet> exact, IEnumerable<WaWTechSet> recovered,
        IReadOnlyDictionary<int, IReadOnlySet<uint>>? followingFxNamePointers = null)
    {
        var result = new WaWTechniqueReferences();
        foreach (var set in exact)
        {
            foreach (var slot in set.Techniques)
                if (slot.Pointer == uint.MaxValue)
                    result._exact.TryAdd(Block4 + (uint)slot.BlockOffset + 1, slot);
        }

        // Recovered bodies were parsed with a zero block cursor. Compare the relative
        // starts of their inline techniques with the distinct shared addresses used
        // later in the same body. A repeated pointer needs an independent anchor.
        var bodies = recovered.OrderBy(set => set.StartOffset).ToArray();
        var positions = new int?[bodies.Length];
        for (int i = bodies.Length - 1; i >= 0; i--)
        {
            var set = bodies[i];
            positions[i] = FindLayoutBase(set);
            if (positions[i] == null)
            {
                IReadOnlySet<uint>? followingNames = null;
                followingFxNamePointers?.TryGetValue(set.EndOffset, out followingNames);
                positions[i] = FindLayoutBase(set, minReferences: 1, followingFxNames: followingNames);
            }
            if (positions[i] == null && i + 1 < bodies.Length && positions[i + 1] is int nextBase &&
                set.EndOffset == bodies[i + 1].StartOffset)
                positions[i] = FindAdjacentLayoutBase(set, bodies[i + 1], nextBase);
        }

        int previousEnd = 0;
        for (int i = 0; i < bodies.Length; i++)
        {
            if (positions[i] is not int position)
                continue;
            int firstTechnique = position + bodies[i].Techniques.First(slot => slot.Pointer == uint.MaxValue).BlockOffset;
            if (firstTechnique < previousEnd)
                return result;
            previousEnd = position + bodies[i].EndBlockOffset;
        }
        for (int i = 0; i < bodies.Length; i++)
        {
            if (positions[i] is not int position)
                continue;
            foreach (var slot in bodies[i].Techniques)
                if (slot.Pointer == uint.MaxValue)
                    result._matched.Add(Block4 + (uint)(position + slot.BlockOffset) + 1, slot);
        }

        return result;
    }

    public bool TryResolve(uint pointer, out WaWTechnique technique, out bool matchedByLayout)
    {
        matchedByLayout = false;
        if (_exact.TryGetValue(pointer, out technique))
            return true;
        matchedByLayout = _matched.TryGetValue(pointer, out technique);
        return matchedByLayout;
    }

    private static int? FindLayoutBase(WaWTechSet set, int minReferences = 3, int? alignedEnd = null,
        int nextNameBytes = 0, IReadOnlySet<uint>? followingFxNames = null)
    {
        var inline = new List<(int Slot, int Offset)>();
        var shared = new List<(int Slot, int Offset)>();
        for (int slot = 0; slot < set.Techniques.Count; slot++)
        {
            var technique = set.Techniques[slot];
            if (technique.Pointer == uint.MaxValue)
                inline.Add((slot, technique.BlockOffset));
            else if (technique.Pointer != 0 && (technique.Pointer - 1) >> 29 == 4)
                shared.Add((slot, (int)((technique.Pointer - 1) & OffsetMask)));
        }
        if (shared.Select(reference => reference.Offset).Distinct().Count() < minReferences)
            return null;

        var candidates = new HashSet<int>();
        foreach (var (slot, offset) in shared)
            foreach (var source in inline)
                if (source.Slot < slot && offset >= source.Offset && ((offset - source.Offset) & 3) == 0)
                    candidates.Add(offset - source.Offset);

        int? match = null;
        foreach (int candidate in candidates)
        {
            int end = candidate + set.EndBlockOffset;
            if (end > OffsetMask + 1)
                continue;
            if (alignedEnd is int nextTechnique && ((end + nextNameBytes + 3) & ~3) != nextTechnique)
                continue;
            if (minReferences == 1 && alignedEnd == null &&
                !HasLocalShaderNameAnchor(set, candidate, end) &&
                followingFxNames?.Contains(Block4 + (uint)end + 1) != true)
                continue;
            var local = shared.Where(reference => reference.Offset >= candidate && reference.Offset < end).ToArray();
            if (local.Select(reference => reference.Offset).Distinct().Count() < minReferences ||
                local.Any(reference => !inline.Any(source =>
                    source.Slot < reference.Slot && source.Offset == reference.Offset - candidate)))
                continue;
            if (match != null)
                return null;
            match = candidate;
        }
        return match;
    }

    private static bool HasLocalShaderNameAnchor(WaWTechSet set, int position, int end)
    {
        bool found = false;
        foreach (var reference in set.PackedShaderNames)
        {
            uint address = reference.Pointer - 1;
            int offset = (int)(address & OffsetMask);
            if (address >> 29 != 4 || offset < position || offset >= end)
                continue;

            // A packed shader name may reuse another shader's inline XString.
            // Only earlier strings can anchor this allocation.
            if (!set.ShaderNames.Any(name => name.FileOffset < reference.FileOffset &&
                    position + name.BlockOffset == offset))
                return false;
            found = true;
        }
        return found;
    }

    private static int? FindAdjacentLayoutBase(WaWTechSet set, WaWTechSet next, int nextBase)
    {
        if (next.Name is not { } name)
            return null;
        var first = next.Techniques.FirstOrDefault(slot => slot.Pointer == uint.MaxValue);
        if (first.Pointer != uint.MaxValue)
            return null;

        // A contiguous next TechSet fixes its first aligned technique address after
        // its name. Use that boundary as separate evidence for a local shared slot.
        return FindLayoutBase(set, minReferences: 1, alignedEnd: nextBase + first.BlockOffset,
            nextNameBytes: name.Length + 1);
    }
}
