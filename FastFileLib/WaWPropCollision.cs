using System.Numerics;
using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileLib;

/// <summary>Pairs original draw indices with static collision records before any poses change.</summary>
public sealed class WaWPropCollision
{
    private readonly Dictionary<int, int> _pairs = [];
    private readonly Dictionary<int, IReadOnlyList<int>> _copies = [];
    private readonly HashSet<int> _ambiguous = [];
    private readonly bool _linked;
    internal WaWAssetRange Clip { get; }

    public WaWPropCollision(byte[] zone, IReadOnlyList<WaWAssetRange> ranges, WaWGraphicsWorld world)
    {
        var asset = ranges.FirstOrDefault(r => r.GraphicsWorld == world);
        if (asset.GraphicsWorld == null)
            throw new InvalidDataException("Missing graphics world in the parsed asset ranges.");
        string? name = MapName(asset);
        if (string.IsNullOrEmpty(name)) return;
        var clips = ranges.Where(r => r.CollisionMap.HasValue && SameMap(r)).ToArray();
        if (clips.Length == 0) return;
        if (clips.Length != 1 || ranges.Count(r => r.GraphicsWorld != null && SameMap(r)) != 1)
            throw new InvalidDataException("Multiple maps share this name. Cannot identify the matching collision map.");
        Clip = clips[0];
        var map = Clip.CollisionMap!.Value;
        if (map.StaticModelCount == 0) return;
        if (map.StaticModels.Count != map.StaticModelCount || Clip.EndOffset > zone.Length ||
            ReadUInt32BigEndian(zone.AsSpan(Clip.StartOffset + 0x10)) != map.StaticModelCount ||
            ReadUInt32BigEndian(zone.AsSpan(Clip.StartOffset + 0x14)) != uint.MaxValue)
            throw new InvalidDataException("Cannot verify the static collision array.");

        var byOrigin = map.StaticModels.Select((c, i) => (Collider: c, Index: i))
            .ToLookup(pair => (pair.Collider.ModelPointer, pair.Collider.Origin));
        _linked = map.StaticModels.Any(c => c.NextInSector != 0);
        var owners = new Dictionary<int, int>();
        var repeated = new Dictionary<(uint, Vector3), List<int>>();
        for (int i = 0; i < world.Models.Count; i++)
        {
            var draw = world.Models[i];
            if (!draw.TryReadTransform(zone, out var transform)) continue;
            uint pointer = ReadUInt32BigEndian(zone.AsSpan(draw.InstanceOffset + 0x20));
            if (pointer is < 0x80000001 or > 0xA0000000) continue;
            var key = (pointer, transform.Translation);
            var candidates = byOrigin[key];
            if (candidates.Count() > 1)
            {
                if (!repeated.TryGetValue(key, out var draws)) repeated.Add(key, draws = []);
                draws.Add(i);
            }
            foreach (var (collider, index) in candidates)
            {
                if (!Matches(collider, transform)) continue;
                if (!_pairs.TryAdd(i, index)) _ambiguous.Add(i);
                if (!owners.TryAdd(index, i))
                {
                    _ambiguous.Add(owners[index]);
                    _ambiguous.Add(i);
                }
            }
            if (!_pairs.ContainsKey(i) && candidates.Any()) _ambiguous.Add(i);
        }

        // Some maps contain stacked copies with identical records on both sides.
        // In that case any bijection is equivalent. Use serialized order consistently.
        foreach (var (key, draws) in repeated)
        {
            var colliders = byOrigin[key].ToArray();
            if (draws.Count != colliders.Length || !_pairs.ContainsKey(draws[0])) continue;
            var first = world.Models[draws[0]];
            if (first.BoundsOffset < 0 || draws.Any(i =>
                !Identical(first.InstanceOffset, world.Models[i].InstanceOffset, 0x3C) ||
                !Identical(first.BoundsOffset, world.Models[i].BoundsOffset, 0x1C)) ||
                colliders.Any(c => !Identical(colliders[0].Collider.Offset, c.Collider.Offset, 0x50))) continue;

            var copies = draws.AsReadOnly();
            for (int i = 0; i < draws.Count; i++)
            {
                _pairs[draws[i]] = colliders[i].Index;
                _copies[draws[i]] = copies;
                _ambiguous.Remove(draws[i]);
            }
        }

        bool Identical(int a, int b, int size) => a >= 0 && b >= 0 && a <= zone.Length - size && b <= zone.Length - size &&
            zone.AsSpan(a, size).SequenceEqual(zone.AsSpan(b, size));
        bool SameMap(WaWAssetRange r) => string.Equals(name, MapName(r), StringComparison.OrdinalIgnoreCase);
        static string? MapName(WaWAssetRange r) => Path.GetFileNameWithoutExtension(r.Name?.Replace('\\', '/'));
    }

    /// <summary>All original draw indices in an interchangeable group, including the selected copy.</summary>
    public IReadOnlyList<int> Copies(int drawIndex) => _copies.GetValueOrDefault(drawIndex) ?? [];

    public int? Find(int drawIndex)
    {
        if (_ambiguous.Contains(drawIndex))
            throw new InvalidDataException($"XModel #{drawIndex} has no unique matching collision transform.");
        if (!_pairs.TryGetValue(drawIndex, out int index)) return null;
        if (_linked) throw new InvalidDataException("Linked collision sectors prevent safe placement edits.");
        return index;
    }

    internal static bool Matches(WaWCollisionInstance c, Matrix4x4 transform)
    {
        // The draw axes are quantized. The collision record stores a float inverse.
        const float tolerance = 0.003f;
        return c.Origin == transform.Translation &&
            Vector3.Distance(Vector3.TransformNormal(c.InverseAxisX, transform), Vector3.UnitX) <= tolerance &&
            Vector3.Distance(Vector3.TransformNormal(c.InverseAxisY, transform), Vector3.UnitY) <= tolerance &&
            Vector3.Distance(Vector3.TransformNormal(c.InverseAxisZ, transform), Vector3.UnitZ) <= tolerance;
    }
}
