using System.Buffers.Binary;

namespace FastFileLib;

/// <summary>One local preset or active constraint slot, including those nested inside other assets.</summary>
public sealed class WaWFixedPhysicsEdit
{
    private readonly WaWPhysicsAsset _before;
    private readonly WaWPhysicsAsset _after;
    private readonly int _slot;
    private readonly (int Field, float Value)[] _fields;
    private readonly int _start;
    public int Pool { get; }
    public int Offset => _start + _fields[0].Field;
    public int Size => _start + _fields[^1].Field + 4 - Offset;
    public WaWPhysicsAsset Updated => _after;

    public WaWFixedPhysicsEdit(int pool, WaWPhysicsPreset before, WaWPhysicsPreset after)
    {
        Pool = pool;
        _before = before;
        _after = after;
        _start = before.Offset;
        _fields = WaWValueEditor.PresetFields(before, after);
        Validate(before == after);
    }

    public WaWFixedPhysicsEdit(int pool, WaWPhysicsConstraints before, int slot, float distance, float damping,
        float power, float spinScale, float minimumAngle, float maximumAngle)
    {
        if (!WaWValueEditor.CanEditConstraints(before) || (uint)slot >= before.DeclaredCount)
            throw new InvalidDataException("Choose an active constraint from a local definition.");
        Pool = pool;
        _before = before;
        _slot = slot;
        var rows = before.Slots.ToArray();
        var original = rows[slot];
        _start = original.Offset;
        rows[slot] = original with { Distance = distance, Damping = damping, Power = power, SpinScale = spinScale,
            MinimumAngle = minimumAngle, MaximumAngle = maximumAngle };
        _after = before with { Slots = Array.AsReadOnly(rows) };
        _fields = WaWValueEditor.ConstraintFields(original, rows[slot]);
        Validate(original == rows[slot]);
    }

    private void Validate(bool unchanged)
    {
        if (unchanged || _fields.Any(f => !float.IsFinite(f.Value)))
            throw new InvalidDataException("Change a setting and use only finite values.");
    }

    private bool Matches(WaWPhysicsAsset current, WaWPhysicsAsset expected)
    {
        if (expected is WaWPhysicsPreset preset) return current == preset;
        if (current is not WaWPhysicsConstraints a || expected is not WaWPhysicsConstraints b ||
            a.Offset != b.Offset || a.Name != b.Name || a.DeclaredCount != b.DeclaredCount ||
            !WaWValueEditor.CanEditConstraints(a)) return false;
        // A fresh walk allocates new material details. Compare only the serialized binding.
        var row = a.Slots[_slot];
        var target = b.Slots[_slot];
        return row.Material.Pointer == target.Material.Pointer && (row with { Material = target.Material }) == target;
    }

    private WaWPhysicsAsset Read(byte[] zone, WaWPhysicsAsset asset, bool pc)
    {
        var reader = new WaWNativeFields(zone, pc);
        if (asset is WaWPhysicsPreset preset)
            return reader.Preset(_start, preset.Name, preset.SoundAliasPrefix) with { NativePlatform = preset.NativePlatform };
        var definition = (WaWPhysicsConstraints)asset;
        var rows = definition.Slots.ToArray();
        var row = rows[_slot];
        rows[_slot] = reader.Constraint(_start, row.First.Name, row.Second.Name, row.Material);
        return definition with { Slots = Array.AsReadOnly(rows) };
    }

    public WaWAssetRange Apply(byte[] zone, Platform platform, WaWAssetRange owner) =>
        CheckRecord(zone, platform, owner, false);

    private WaWAssetRange CheckRecord(byte[] zone, Platform platform, WaWAssetRange owner, bool verify)
    {
        if (platform is not (Platform.PC or Platform.Wii) || platform != _before.NativePlatform ||
            owner.PoolOffset != Pool || owner.StartOffset < 0 || owner.EndOffset > zone.Length ||
            _start < owner.StartOffset || _start > owner.EndOffset - (_before is WaWPhysicsPreset ? 48 : 152) ||
            owner.PhysicsAssets == null)
            throw new InvalidDataException("Invalid physics owner or platform.");
        var assets = owner.PhysicsAssets.ToArray();
        int index = Array.FindIndex(assets, a => a.Offset == _before.Offset);
        bool pc = platform == Platform.PC;
        if (index < 0 || assets[index].NativePlatform != platform ||
            !Matches(assets[index], _before) && !Matches(assets[index], _after) ||
            !Matches(assets[index], Read(zone, assets[index], pc)))
            throw new InvalidDataException($"The physics record at 0x{_start:X} changed. Reopen it.");
        if (Matches(assets[index], _after)) return owner;
        if (verify)
            throw new InvalidDataException($"The physics settings at 0x{_start:X} do not match the expected values.");
        foreach (var (field, value) in _fields)
        {
            var dest = zone.AsSpan(_start + field, 4);
            if (pc) BinaryPrimitives.WriteSingleLittleEndian(dest, value);
            else BinaryPrimitives.WriteSingleBigEndian(dest, value);
        }
        assets[index] = Read(zone, assets[index], pc);
        return owner with { PhysicsAssets = Array.AsReadOnly(assets) };
    }

    internal static void Check(byte[] zone, Platform platform, IReadOnlyList<WaWAssetRange>? previews,
        IReadOnlyCollection<WaWFixedPhysicsEdit>? edits, bool reopened)
    {
        if (edits is not { Count: > 0 }) return;
        var owners = (previews ?? []).Where(r => r.PhysicsAssets != null).ToDictionary(r => r.PoolOffset);
        var seen = new HashSet<int>();
        foreach (var edit in edits)
        {
            if (!seen.Add(edit.Offset) || !owners.TryGetValue(edit.Pool, out var asset))
                throw new InvalidDataException($"Missing or duplicate physics record at 0x{edit.Offset:X}.");
            owners[edit.Pool] = edit.CheckRecord(zone, platform, asset, reopened);
        }
    }
}
