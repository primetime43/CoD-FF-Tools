using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace FastFileLib;

public enum WaWWeaponTableKind { Accuracy, Flame, Sound, Material, ScriptId, ReadOnly }

public sealed record WaWWeaponTableField(int Offset, int Parent, string Group, string Name,
    WaWWeaponTableKind Kind, string Value)
{
    public bool Numeric => Kind is WaWWeaponTableKind.Accuracy or WaWWeaponTableKind.Flame;
    public int WriteOffset { get; internal init; } = Offset;
    public int Size => Kind == WaWWeaponTableKind.ScriptId ? 2 : WriteOffset == Offset ? 4 : Value.Length;
    public IReadOnlyList<string> Choices { get; internal init; } = [];
    public IReadOnlyList<string> Uses { get; internal init; } = [];
    public bool Editable => Numeric || Choices.Count > 0;
}

/// <summary>One draft per physical slot. A curve or table can have several owners.</summary>
public sealed class WaWWeaponTableEditor
{
    private readonly Dictionary<int, WaWWeaponTableField> _slots = [];
    private readonly Dictionary<int, Dictionary<string, uint>> _targets = [];
    private readonly Dictionary<int, string> _changes = [];
    public IReadOnlyList<WaWWeaponTableField> Fields { get; }
    public IEnumerable<WaWWeaponTableField> Modified => _changes.Keys.Select(offset => _slots[offset]);
    public int Count => _changes.Count;
    public string Value(int offset) => _changes.GetValueOrDefault(offset) ?? _slots[offset].Value;

    private static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static int Role(int offset) => offset < 0xF0 ? 0xE0 : offset < 0x118 ? 0xF0 : 0x118;

    internal static IEnumerable<WaWWeaponTableField> Rows(WaWAssetRange asset)
    {
        if (asset.WeaponPreview is not { } preview) yield break;
        foreach (var curve in preview.Accuracy)
        {
            string group = $"{curve.Target} · {(curve.Original ? "Original" : "Current")}";
            for (int i = 0; i < curve.Points.Count; i++)
            {
                int offset = curve.FileOffset + i * 8;
                yield return new(offset, curve.HeaderOffset, group, $"Point {i} X", WaWWeaponTableKind.Accuracy, Number(curve.Points[i].X));
                yield return new(offset + 4, curve.HeaderOffset, group, $"Point {i} Y", WaWWeaponTableKind.Accuracy, Number(curve.Points[i].Y));
            }
        }
        foreach (var table in preview.FlameTables)
        {
            int parent = table.FirstPerson ? 0x99C : 0x9A0;
            string group = table.FirstPerson ? "First person" : "Third person";
            for (int i = 0; i < table.Values.Count; i++)
                yield return new(table.FileOffset + 4 * i, parent, group, WaWFlameTable.Parameters[i],
                    WaWWeaponTableKind.Flame, Number(table.Values[i]));
            yield return new(table.FileOffset + 424, parent, group, "Name", WaWWeaponTableKind.ReadOnly, table.Name ?? "—");
            for (int i = 0; i < WaWFlameTable.MaterialSlots.Count; i++)
            {
                string? name = table.Materials.GetValueOrDefault(i).Name;
                yield return new(table.FileOffset + 428 + 4 * i, parent, group, "Material · " + WaWFlameTable.MaterialSlots[i],
                    string.IsNullOrEmpty(name) ? WaWWeaponTableKind.ReadOnly : WaWWeaponTableKind.Material, name ?? "—");
            }
            for (int i = 0; i < WaWFlameTable.SoundSlots.Count; i++)
            {
                string? sound = table.Sounds.GetValueOrDefault(i);
                yield return new(table.FileOffset + 460 + 4 * i, parent, group,
                    "Sound · " + WaWFlameTable.SoundSlots[i], sound == null ? WaWWeaponTableKind.ReadOnly : WaWWeaponTableKind.Sound, sound ?? "—");
            }
        }
        if (preview.BounceOffset >= 0)
            foreach (var (i, sound) in preview.BounceSounds)
                yield return new(preview.BounceOffset + 4 * i, 0x270, "Bounce sounds", $"Surface {i}", WaWWeaponTableKind.Sound, sound);
        foreach (var (offset, name) in preview.FieldNames.OrderBy(pair => pair.Key))
        {
            if (offset is >= 0xE0 and < 0x140)
                yield return new(asset.StartOffset + offset, offset, "Script strings",
                    WaWWeaponDefinition.Field(offset).Name, WaWWeaponTableKind.ScriptId, name);
            else if (preview.Materials.ContainsKey(offset))
                yield return new(asset.StartOffset + offset, offset, "Materials",
                    WaWWeaponDefinition.Field(offset).Name, WaWWeaponTableKind.Material, name);
        }
    }

    public WaWWeaponTableEditor(byte[] zone, WaWAssetRange weapon, IReadOnlyList<WaWAssetRange> ranges,
        WaWZoneValidation? structure)
    {
        Fields = [];
        if (!WaWWeaponDefinition.CanEdit(weapon)) return;
        var preview = weapon.WeaponPreview!;
        var rows = Rows(weapon).ToArray();
        var uses = rows.Select(r => r.Offset).Distinct().ToDictionary(x => x, _ => new List<string>());
        var sounds = new List<(int Offset, bool Bounce, string Name, uint Pointer)>();
        var scripts = new List<(int Role, string Name, ushort Id)>();
        foreach (var owner in ranges.Where(WaWWeaponDefinition.CanEdit))
        {
            foreach (var row in Rows(owner))
            {
                if (uses.TryGetValue(row.Offset, out var users))
                    users.Add($"{owner.Name} · {row.Group}");
                if (row.Kind == WaWWeaponTableKind.Sound &&
                    owner.WeaponPreview!.TableSounds.TryGetValue(row.Offset, out var address) &&
                    BinaryPrimitives.ReadUInt32BigEndian(zone.AsSpan(row.Offset)) == uint.MaxValue)
                    sounds.Add((row.Offset, row.Parent == 0x270, row.Value, address.Pointer));
                if (row.Kind == WaWWeaponTableKind.ScriptId)
                    scripts.Add((Role(row.Parent), row.Value, BinaryPrimitives.ReadUInt16BigEndian(zone.AsSpan(row.Offset))));
            }
        }
        var materials = structure == null ? null : new WaWMaterialEditor(structure, ranges);
        var fields = new List<WaWWeaponTableField>();
        foreach (var row in rows)
        {
            var choices = new Dictionary<string, uint>(StringComparer.Ordinal);
            int write = row.Offset;
            if (row.Kind == WaWWeaponTableKind.ScriptId)
            {
                foreach (var tag in scripts.Where(t => t.Role == Role(row.Parent)))
                    choices.TryAdd(tag.Name, tag.Id);
            }
            else if (row.Kind == WaWWeaponTableKind.Material && materials != null &&
                structure!.MaterialLinks.FirstOrDefault(l => l.FieldOffset == row.Offset) is { IsPacked: true } link)
            {
                foreach (var target in materials.Targets(link))
                    choices.TryAdd(target.Material.Name!, target.Pointer);
            }
            else if (row.Kind == WaWWeaponTableKind.Sound && preview.TableSounds.TryGetValue(row.Offset, out var storage))
            {
                uint pointer = BinaryPrimitives.ReadUInt32BigEndian(zone.AsSpan(row.Offset));
                var candidates = sounds.Where(s => s.Bounce == (row.Parent == 0x270));
                if (pointer == uint.MaxValue && storage.InlineText >= 0)
                {
                    write = storage.InlineText;
                    foreach (var sound in candidates.Where(s => s.Name.Length == row.Value.Length))
                        choices.TryAdd(sound.Name, 0);
                }
                else if (pointer == storage.Pointer)
                {
                    foreach (var sound in candidates.Where(s => s.Offset < row.Offset))
                        choices.TryAdd(sound.Name, sound.Pointer);
                }
            }
            choices.Remove(row.Value);
            var field = row with { Uses = uses[row.Offset], WriteOffset = write, Choices = choices.Keys.Order().ToArray() };
            fields.Add(field);
            _slots[row.Offset] = field;
            _targets[row.Offset] = choices;
        }
        Fields = fields;
    }

    public void Set(int offset, string value)
    {
        if (!_slots.TryGetValue(offset, out var field))
            throw new InvalidDataException($"Unknown weapon table field at 0x{offset:X}.");
        if (value == field.Value) { _changes.Remove(offset); return; }
        if (field.Numeric)
        {
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !float.IsFinite(number))
                throw new InvalidDataException($"Enter a finite number using a decimal point for {field.Name}.");
            value = Number(number);
        }
        else if (!_targets[offset].ContainsKey(value))
            throw new InvalidDataException($"Choose an available replacement for {field.Name}.");
        if (value == field.Value) _changes.Remove(offset);
        else _changes[offset] = value;
    }

    internal void Stage(byte[] staged, WaWAssetRange weapon, IReadOnlyList<WaWAssetRange> ranges,
        WaWZoneValidation structure, Dictionary<int, string> expected)
    {
        var current = new WaWWeaponTableEditor(staged, weapon, ranges, structure);
        foreach (var field in Modified)
        {
            int offset = field.Offset;
            if (!current._slots.TryGetValue(offset, out var slot) || slot.Kind != field.Kind ||
                slot.Parent != field.Parent || slot.WriteOffset != field.WriteOffset || slot.Value != field.Value ||
                !slot.Uses.SequenceEqual(field.Uses))
                throw new InvalidDataException($"The binding for {field.Name} changed. Reopen the weapon.");
            string value = Value(offset);
            current.Set(offset, value);
            var bytes = staged.AsSpan(field.WriteOffset, field.Size);
            if (field.Numeric)
                BinaryPrimitives.WriteSingleBigEndian(bytes, float.Parse(value, CultureInfo.InvariantCulture));
            else if (field.Kind == WaWWeaponTableKind.ScriptId)
                BinaryPrimitives.WriteUInt16BigEndian(bytes, checked((ushort)current._targets[offset][value]));
            else if (field.WriteOffset != offset)
                Encoding.Latin1.GetBytes(value, bytes);
            else
                BinaryPrimitives.WriteUInt32BigEndian(bytes, current._targets[offset][value]);
            if (offset >= weapon.StartOffset && offset < weapon.StartOffset + WaWWeaponDefinition.HeaderSize)
                expected.Add(field.Parent, value.TrimStart(','));
        }
    }

    internal void Verify(WaWAssetRange before, WaWAssetRange after)
    {
        var expected = Rows(before).Select(row => _changes.TryGetValue(row.Offset, out var value)
            ? row with { Value = value } : row);
        if (!expected.SequenceEqual(Rows(after)))
            throw new InvalidDataException($"Weapon tables for '{before.Name}' did not resolve as expected.");
    }
}
