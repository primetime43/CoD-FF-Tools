using System.Buffers.Binary;

namespace FastFileLib;

/// <summary>A verified change to one existing packed native material pointer.</summary>
public sealed class WaWFixedMaterialAssignment
{
    private readonly Platform _platform;
    private readonly int _index, _definition;
    private readonly WaWMaterialLink _before, _after;
    private readonly string _ownerType;
    public string OriginalName { get; }
    public string TargetName { get; }
    public int Offset => _before.FieldOffset;

    public WaWFixedMaterialAssignment(WaWMaterialEditor editor, WaWMaterialLink selected, WaWMaterialDetails target)
    {
        if (editor.NativeCatalog is not { HasNativeLayout: true } catalog ||
            target.NativePlatform is not (Platform.PC or Platform.Wii or Platform.Xbox360))
            throw new InvalidDataException("Reopen a fully verified PC, Wii or Xbox 360 zone to replace this assignment.");
        var links = catalog.MaterialLinks;
        _index = Find(links, l => l == selected);
        var replacement = editor.Targets(selected).FirstOrDefault(t => t.Material.Offset == target.Offset &&
            t.Material.Name == target.Name && t.Material.NativePlatform == target.NativePlatform);
        if (replacement.Pointer == 0)
            throw new InvalidDataException("Choose a compatible earlier material for an independent packed field.");
        _definition = Find(links, l => l.Address == replacement.Pointer && !l.IsPacked);
        _platform = target.NativePlatform;
        _ownerType = editor.OwnerType(selected);
        _before = selected;
        _after = selected with { Pointer = replacement.Pointer, MaterialOffset = target.Offset };
        OriginalName = editor.Definition(selected.MaterialOffset)!.Name!;
        TargetName = target.Name!;
    }

    private static int Find(IReadOnlyList<WaWMaterialLink> links, Func<WaWMaterialLink, bool> match)
    {
        for (int i = 0; i < links.Count; i++)
            if (match(links[i])) return i;
        throw new InvalidDataException("The material link has changed. Reopen the material.");
    }

    private void Write(byte[] bytes)
    {
        if (_platform == Platform.PC) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(Offset), _after.Pointer);
        else BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(Offset), _after.Pointer);
    }

    // The editor already holds the staged bytes on Save. Library callers can supply the original instead.
    internal static void Check(ZoneAssetCatalog catalog, IReadOnlyList<WaWAssetRange>? ranges, Platform platform,
        IReadOnlyCollection<WaWFixedMaterialAssignment>? edits, byte[]? destination = null, bool relocated = false)
    {
        if (edits is not { Count: > 0 }) return;
        if (ranges == null || !catalog.HasNativeLayout)
            throw new InvalidDataException("Material assignments require a complete allocation walk.");
        var editor = new WaWMaterialEditor(catalog, ranges);
        var links = catalog.MaterialLinks;
        var seen = new HashSet<int>();
        foreach (var edit in edits)
        {
            if (edit._platform != platform || !seen.Add(edit.Offset) || edit._index >= links.Count ||
                edit._definition >= edit._index)
                throw new InvalidDataException("Missing, duplicate or incompatible material assignment.");
            var current = links[edit._index];
            var definition = links[edit._definition];
            var invalid = $"Material assignment at 0x{edit.Offset:X} no longer matches the verified link.";
            if (editor.ReadOnlyReason(current) != null || editor.OwnerType(current) != edit._ownerType ||
                current.AssetIndex != edit._before.AssetIndex || definition.IsPacked || definition.Address == 0 ||
                editor.Definition(definition.MaterialOffset) is not { } target || target.Name != edit.TargetName ||
                target.NativePlatform != platform || editor.Definition(current.MaterialOffset) is not { } material ||
                !editor.Compatible(current, definition))
                throw new InvalidDataException(invalid);

            if (destination != null && current == edit._before)
            {
                if (material.Name != edit.OriginalName || definition.Address != edit._after.Pointer ||
                    definition.MaterialOffset != edit._after.MaterialOffset)
                    throw new InvalidDataException(invalid);
                continue;
            }
            // A resize can shift both file offsets and packed addresses. Load order stays fixed.
            if (!relocated && current != edit._after || current.Pointer != definition.Address ||
                current.MaterialOffset != definition.MaterialOffset)
                throw new InvalidDataException(invalid);
        }
        if (destination != null)
            foreach (var edit in edits) edit.Write(destination);
    }

    private IReadOnlyList<WaWAssetRange> Read(byte[] zone, out ZoneAssetCatalog catalog)
    {
        if (_platform != Platform.Xbox360)
            return ZoneAssetCatalog.ReadWaWInlinePreviews(zone, _platform, out catalog);
        catalog = ZoneAssetCatalog.ReadVerifiedWaWXbox360(zone, out var walk);
        return walk.AssetRanges;
    }

    public void Apply(byte[] zone)
    {
        var ranges = Read(zone, out var catalog);
        if (_index >= catalog.MaterialLinks.Count || catalog.MaterialLinks[_index] != _before)
            throw new InvalidDataException("The selected material assignment has changed.");
        var expected = catalog.MaterialLinks.ToArray();
        expected[_index] = _after;
        var original = zone.AsSpan(Offset, 4).ToArray();
        try
        {
            Check(catalog, ranges, _platform, [this], zone);
            var updated = Read(zone, out var after);
            Check(after, updated, _platform, [this]);
            if (!expected.SequenceEqual(after.MaterialLinks))
                throw new InvalidDataException("The change would affect another material assignment.");
        }
        catch
        {
            original.CopyTo(zone, Offset);
            throw;
        }
    }
}
