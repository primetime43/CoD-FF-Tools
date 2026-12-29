namespace FastFileLib;

/// <summary>A single verified difference. Platform defaults can differ, so each change is opt-in.</summary>
public sealed class WaWWeaponSetting
{
    private readonly WaWImportWeapon _target;
    private readonly int _bits;

    public string Weapon => _target.Name;
    public WaWWeaponField Field { get; }
    public string OriginalValue { get; }
    public string SourceValue { get; }
    public bool Selected { get; set; }

    internal WaWWeaponSetting(WaWImportWeapon target, WaWWeaponField field, string original, string source, int bits)
    {
        _target = target;
        Field = field;
        OriginalValue = original;
        SourceValue = source;
        _bits = bits;
    }

    internal void Apply(byte[] zone)
    {
        // Apply before any variable-length edits. Keep the expected scalar values for the fresh walk.
        FastFileConstants.WriteUInt32(_target.Header, Field.Offset, unchecked((uint)_bits), _target.Platform == Platform.PC);
        _target.Header.AsSpan(Field.Offset, 4).CopyTo(zone.AsSpan(_target.Start + Field.Offset, 4));
    }
}

internal sealed record WaWImportWeapon(int Index, string Name, Platform Platform, int Start, byte[] Header)
{
    private static readonly WaWWeaponField[] Scalars = WaWWeaponDefinition.Fields.Where(f => f.Editable).ToArray();

    private int Read(WaWWeaponField field) => field.ReadBits(Header, Platform == Platform.PC);

    internal static IReadOnlyList<WaWWeaponSetting> Compare(List<WaWImportWeapon> source,
        List<WaWImportWeapon> targets, List<string> excluded, ref int identical, out int matched)
    {
        matched = 0;
        var settings = new List<WaWWeaponSetting>();
        var lookup = targets.ToLookup(w => w.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var group in source.GroupBy(w => w.Name, StringComparer.OrdinalIgnoreCase))
        {
            var matches = lookup[group.Key];
            if (group.Count() != 1 || matches.Count() != 1)
            {
                string reason = matches.Any() ? "ambiguous weapon name" : "no editable target weapon";
                foreach (var weapon in group)
                    excluded.Add($"weapon · {reason} · #{weapon.Index + 1} {weapon.Name}");
                continue;
            }

            matched++;
            var incoming = group.Single();
            var target = matches.Single();
            int before = settings.Count;
            var unsupported = new List<string>();
            foreach (var field in Scalars)
            {
                int from = incoming.Read(field), to = target.Read(field);
                string value = field.Format(from, incoming.Platform);
                string original = field.Format(to, target.Platform);
                if (value == original) continue;
                // Decode both sides and re-encode for the destination. Wii byte flags in
                // particular do not have the same representation on the other platforms.
                if (!field.TryEncode(value, incoming.Platform, out int decoded) || decoded != from ||
                    !field.TryEncode(original, target.Platform, out int current) || current != to ||
                    !field.TryEncode(value, target.Platform, out int bits))
                {
                    unsupported.Add(field.Name);
                    continue;
                }
                settings.Add(new(target, field, original, value, bits));
            }
            if (unsupported.Count > 0)
                excluded.Add($"weapon · {incoming.Name} · unsupported differences · {string.Join(", ", unsupported)}");
            else if (before == settings.Count)
                identical++;
        }
        return settings.AsReadOnly();
    }

    internal static void Verify(List<WaWImportWeapon> expected, List<WaWImportWeapon> saved)
    {
        if (expected.Count != saved.Count)
            throw new InvalidDataException("The number of editable target weapons changed.");
        foreach (var (weapon, actual) in expected.Zip(saved))
        {
            // Packed references can relocate. Check every scalar, including unchecked ones.
            if (weapon.Index != actual.Index || weapon.Name != actual.Name ||
                Scalars.Any(field => weapon.Read(field) != actual.Read(field)))
                throw new InvalidDataException($"Could not verify the converted settings for '{weapon.Name}'.");
        }
    }
}
