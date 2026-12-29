namespace FastFileLib;

/// <summary>One native float slot identified by the weapon, its pointer field and the resolved file offset.</summary>
public readonly record struct WaWFixedWeaponTableEdit(int Pool, int Parent, int Offset, uint Before, uint After)
{
    internal static bool Supports(Platform platform, WaWWeaponTableKind kind) =>
        kind == WaWWeaponTableKind.Accuracy && platform is Platform.Xbox360 or Platform.Wii ||
        kind == WaWWeaponTableKind.Flame && platform == Platform.Wii;

    internal static bool ValidOwner(byte[] data, WaWAssetRange owner, int parent)
    {
        if (!WaWWeaponDefinition.IsLocal(owner.Name)) return false;
        if (parent is not (0x888 or 0x88C or 0x890 or 0x894)) return true;
        // The stream uses the current count for both arrays. Don't modify a graph
        // when a separate original count disagrees with that layout.
        int target = owner.StartOffset + (parent is 0x88C or 0x894 ? 4 : 0);
        bool pc = owner.WeaponPlatform == Platform.PC;
        return FastFileConstants.ReadUInt32(data, target + 0x890, pc) == 0 ||
            FastFileConstants.ReadUInt32(data, target + 0x898, pc) == FastFileConstants.ReadUInt32(data, target + 0x8A0, pc);
    }

    internal static void Check(byte[] data, Platform platform, IReadOnlyList<WaWAssetRange>? ranges,
        IReadOnlyCollection<WaWFixedWeaponTableEdit>? edits, bool reopened)
    {
        if (edits is not { Count: > 0 }) return;
        if (ranges == null) throw new InvalidDataException("Missing weapon table ranges.");
        var targets = edits.Select(e => e.Offset).ToHashSet();
        if (targets.Count != edits.Count)
            throw new InvalidDataException("A shared weapon table value was edited more than once.");

        var slots = new HashSet<(int Pool, int Parent, int Offset)>();
        foreach (var owner in ranges)
        {
            if (owner.WeaponPreview == null || owner.WeaponPlatform != platform) continue;
            foreach (var row in WaWWeaponTableEditor.Rows(owner))
            {
                if (!Supports(platform, row.Kind) || !targets.Contains(row.Offset)) continue;
                if (!ValidOwner(data, owner, row.Parent))
                    throw new InvalidDataException($"Unverified owner or count for weapon data at 0x{row.Offset:X}.");
                slots.Add((owner.PoolOffset, row.Parent, row.Offset));
            }
        }
        bool pc = platform == Platform.PC;
        foreach (var edit in edits)
        {
            if (!slots.Contains((edit.Pool, edit.Parent, edit.Offset)) ||
                !float.IsFinite(BitConverter.UInt32BitsToSingle(edit.Before)) ||
                !float.IsFinite(BitConverter.UInt32BitsToSingle(edit.After)))
                throw new InvalidDataException($"Invalid weapon table value at 0x{edit.Offset:X}.");
            // The editor supplies its live, already staged buffer. Library callers can supply the original.
            uint current = FastFileConstants.ReadUInt32(data, edit.Offset, pc);
            if (current != edit.After && (reopened || current != edit.Before))
                throw new InvalidDataException($"Stale weapon table value at 0x{edit.Offset:X}.");
        }
        if (!reopened)
            foreach (var edit in edits) FastFileConstants.WriteUInt32(data, edit.Offset, edit.After, pc);
    }
}
