using System.Globalization;
using System.Text.Json;

namespace FastFileLib;

/// <summary>Optional registration evidence exported by the WaW PS3 Dvar research tools.</summary>
public sealed record WaWDvarCatalog(string Target, string Program, IReadOnlyList<WaWDvarUse> Registrations)
{
    public static WaWDvarCatalog Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 16 * 1024 * 1024) throw new InvalidDataException("The Dvar catalog exceeds 16 MiB.");
        return Read(stream);
    }

    public static WaWDvarCatalog Read(Stream stream)
    {
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        string? target = Text(root, "target");
        string? program = Text(root, "program");
        if (target is not ("sp" or "mp") || string.IsNullOrWhiteSpace(program) ||
            !root.TryGetProperty("schema_version", out var schema) || schema.ValueKind != JsonValueKind.Number ||
            !schema.TryGetInt32(out int version) || version != 1 ||
            !root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array ||
            !root.TryGetProperty("entry_count", out var count) || count.ValueKind != JsonValueKind.Number ||
            !count.TryGetInt32(out int size) || size != entries.GetArrayLength())
            throw new InvalidDataException("Expected a version 1 WaW SP or MP Dvar catalog with matching entry count.");

        var registrations = new List<WaWDvarUse>();
        foreach (var entry in entries.EnumerateArray())
        {
            string? name = Text(entry, "name"), type = Text(entry, "type"), site = Text(entry, "registration_call");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(site) ||
                type is not ("int" or "bool" or "enum" or "float" or "string" or "vec2" or "vec3" or "vec4" or "color"))
                throw new InvalidDataException($"Invalid Dvar registration at entry {registrations.Count + 1}.");
            string? value = type == "string" ? Text(entry, "string_default") : Number("raw_default");
            string? min = Number("raw_min"), max = Number("raw_max");
            string? domain = null;
            if (type == "enum" && entry.TryGetProperty("enum_values", out var options) && options.ValueKind == JsonValueKind.Array)
            {
                var labels = options.EnumerateArray().Select(x => x.GetString()).ToArray();
                if (int.TryParse(value, out int index) && index >= 0 && index < labels.Length)
                    value = labels[index] ?? value;
                if (labels.Length != 0) domain = string.Join(", ", labels);
            }
            string context = $"{program}  ·  Registration {site}  ·  {type}\n{Text(entry, "description")}";
            if (domain != null) context += "\nOptions  " + domain;
            registrations.Add(new(name, $"Engine {target.ToUpperInvariant()}", program, 0, -1, context,
                value, Type: type, Minimum: min, Maximum: max));

            string? Number(string key)
            {
                if (!entry.TryGetProperty(key, out var field) || field.ValueKind == JsonValueKind.Null) return null;
                // Ghidra can export a sign-extended 32-bit register as an unsigned 64-bit value.
                int raw;
                if (field.ValueKind == JsonValueKind.Number && field.TryGetUInt64(out ulong bits) &&
                    (bits <= uint.MaxValue || bits >= 0xFFFFFFFF80000000UL))
                    raw = unchecked((int)bits);
                else if (field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out int signed))
                    raw = signed;
                else
                    throw new InvalidDataException($"Invalid 32-bit {key} for {name}.");
                return type switch
                {
                    "bool" => raw == 0 ? "0" : "1",
                    "int" or "enum" => raw.ToString(CultureInfo.InvariantCulture),
                    "float" when BitConverter.Int32BitsToSingle(raw) is var f && float.IsFinite(f) => f.ToString("R", CultureInfo.InvariantCulture),
                    _ => null // Pointers and vectors cannot be presented as scalar values.
                };
            }
        }
        return new(target.ToUpperInvariant(), program, registrations);
    }

    private static string? Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
