using System.Numerics;

namespace FastFileLib;

/// <summary>Indices are local to a single verified map_ents list, never shared across maps.</summary>
public sealed record WaWWallBuy(string Weapon, int Trigger, IReadOnlyList<int> Members, string? Problem)
{
    public static IEnumerable<WaWWallBuy> Read(IReadOnlyList<IReadOnlyDictionary<string, string>> entities)
    {
        var indices = Enumerable.Range(0, entities.Count);
        var named = indices.ToLookup(i => entities[i].GetValueOrDefault("targetname"), StringComparer.OrdinalIgnoreCase);
        var referring = indices.ToLookup(i => entities[i].GetValueOrDefault("target"), StringComparer.OrdinalIgnoreCase);
        foreach (int trigger in named["weapon_upgrade"])
        {
            var fields = entities[trigger];
            if (fields.GetValueOrDefault("classname") != "trigger_use" ||
                !fields.TryGetValue("zombie_weapon_upgrade", out string? weapon) || string.IsNullOrWhiteSpace(weapon)) continue;

            var group = new List<int> { trigger };
            string? problem = null;
            while (entities[group[^1]].GetValueOrDefault("target") is { Length: > 0 } target)
            {
                var matches = named[target].ToArray();
                if (matches.Length != 1 || referring[target].Count() != 1 || group.Contains(matches[0]) ||
                    group.Count >= 3 || entities[matches[0]].GetValueOrDefault("classname") is not ("script_model" or "script_brushmodel"))
                {
                    problem = $"Cannot move this group. Target '{target}' is missing, shared or unsupported.";
                    break;
                }
                group.Add(matches[0]);
            }
            if (group.Any(i => !WaWMapEntities.TryReadVector(entities[i].GetValueOrDefault("origin"), out _)))
                problem = "A linked entity has no valid origin.";
            yield return new(weapon, trigger, group, problem);
        }
    }

    public Dictionary<int, Vector3> Move(IReadOnlyList<IReadOnlyDictionary<string, string>> entities, Vector3 destination)
    {
        if (Problem != null) throw new InvalidOperationException(Problem);
        var current = Read(entities).SingleOrDefault(w => w.Trigger == Trigger);
        if (current == null || current.Problem != null || current.Weapon != Weapon || !Members.SequenceEqual(current.Members))
            throw new InvalidOperationException("Wall buy links changed. Reopen the wall buy list.");
        Vector3 Origin(int index) => WaWMapEntities.TryReadVector(entities[index]["origin"], out var value)
            ? value : throw new InvalidDataException("Invalid wall buy origin.");
        var delta = destination - Origin(Trigger);
        var moved = Members.ToDictionary(i => i, i => i == Trigger ? destination : Origin(i) + delta);
        foreach (var point in moved.Values)
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z))
                throw new InvalidDataException("Enter finite coordinates.");
        return moved;
    }
}
