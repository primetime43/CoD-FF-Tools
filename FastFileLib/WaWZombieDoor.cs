using System.Globalization;

namespace FastFileLib;

public enum WaWDoorKind { Door, DoubleDoor, Debris, Window }

/// <summary>Indices are local to one map_ents list. A purchase affects all use triggers for the same target.</summary>
public sealed record WaWZombieDoor(string Target, WaWDoorKind Kind, int[] Triggers, int[] Parts, string? ReadOnlyReason)
{
    public static bool IsDoor(IReadOnlyDictionary<string, string> fields) =>
        Classify(fields) != null && !string.IsNullOrWhiteSpace(fields.GetValueOrDefault("target"));

    private static WaWDoorKind? Classify(IReadOnlyDictionary<string, string> fields) =>
        (fields.GetValueOrDefault("classname"), fields.GetValueOrDefault("targetname")) switch
        {
            ("trigger_use", "zombie_door") => WaWDoorKind.Door,
            ("trigger_use", "zombie_double_door") => WaWDoorKind.DoubleDoor,
            ("trigger_use", "zombie_debris") => WaWDoorKind.Debris,
            ("script_struct", "exterior_goal") => WaWDoorKind.Window,
            _ => null
        };

    public static IEnumerable<WaWZombieDoor> Read(IReadOnlyList<IReadOnlyDictionary<string, string>> fields)
    {
        string Field(int i, string key) => fields[i].GetValueOrDefault(key) ?? "";
        var indices = Enumerable.Range(0, fields.Count);
        var parts = indices.Where(i => Field(i, "classname") is "script_brushmodel" or "script_model" or "script_struct")
            .ToLookup(i => Field(i, "targetname"));
        var uses = indices.Where(i => Field(i, "classname") == "trigger_use").ToLookup(i => Field(i, "target"));
        foreach (var group in indices.Where(i => IsDoor(fields[i])).GroupBy(i => Field(i, "target")))
        {
            var kind = Classify(fields[group.First()])!.Value;
            var linked = parts[group.Key].AsEnumerable();
            // The double-door script looks up hinges by target and leaves by target + "_door".
            if (kind == WaWDoorKind.DoubleDoor) linked = linked.Concat(parts[group.Key + "_door"]);
            int[] models = linked.ToArray();
            string? reason = null;
            if (kind == WaWDoorKind.Window)
                reason = "Rebuildable barrier. Its script awards points for repairs.";
            else if (group.Any(i => Field(i, "script_noteworthy") == "electric_door"))
                reason = "Power opens this door. Its stored cost is not a purchase price.";
            else if (group.Any(i => Classify(fields[i]) != kind) || uses[group.Key].Count() != group.Count())
                reason = "Different trigger types share this target.";
            else if (!models.Any(i => Field(i, "classname") is "script_model" or "script_brushmodel"))
                reason = "No linked door or debris model was found.";
            else if (group.Any(i => !TryCost(Field(i, "zombie_cost"), out _)))
                reason = "A trigger has no valid stored purchase cost.";
            yield return new(group.Key, kind, group.ToArray(), models, reason);
        }
    }

    internal static bool TryCost(string text, out int cost) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out cost);

    // Existing localized prompts are registered by literal add_zombie_hint calls in the loaded scripts.
    public static IReadOnlyDictionary<string, int[]> ReadPrompts(IEnumerable<(string File, string Text)> scripts)
    {
        var prices = new Dictionary<string, SortedSet<int>> { ["door"] = [], ["debris"] = [] };
        foreach (var (file, text) in scripts)
        {
            if (!file.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase) ||
                !text.Contains("add_zombie_hint", StringComparison.OrdinalIgnoreCase)) continue;
            var doc = new WaWScriptDocument(file, text);
            if (doc.Reader.Diagnostics.Count != 0) continue;
            var calls = doc.Reader.Calls.Where(c => c.Arguments == 2 &&
                c.Function.Equals("add_zombie_hint", StringComparison.OrdinalIgnoreCase)).Select(c => c.Position).ToHashSet();
            foreach (var function in doc.Functions)
            {
                if (!calls.Any(p => p >= function.Offset && p < function.End)) continue;
                var tokens = doc.Reader.FunctionTokens(function);
                for (int i = 0; i + 3 < tokens.Length; i++)
                {
                    if (!calls.Contains(tokens[i].Offset) || tokens[i + 3].Text != ",") continue;
                    string key = tokens[i + 2].Text;
                    foreach (var (kind, costs) in prices)
                    {
                        string prefix = $"\"default_buy_{kind}_";
                        if (key.StartsWith(prefix, StringComparison.Ordinal) && key.EndsWith('"') &&
                            TryCost(key[prefix.Length..^1], out int cost)) costs.Add(cost);
                    }
                }
            }
        }
        return prices.ToDictionary(p => p.Key, p => p.Value.ToArray());
    }
}
