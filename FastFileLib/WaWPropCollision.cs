using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWCollisionTriangle(Vector3 A, Vector3 B, Vector3 C, uint Contents)
{
    internal const uint PlayerMask = 0x10001; // solid or player clip
    public bool BlocksPlayer => (Contents & PlayerMask) != 0;
}

/// <summary>Pairs original draw indices with static collision records before any poses change.</summary>
public sealed class WaWPropCollision
{
    private readonly Dictionary<int, int> _pairs = [];
    private readonly Dictionary<int, IReadOnlyList<int>> _copies = [];
    private readonly HashSet<int> _ambiguous = [];
    private readonly bool _linked;
    private readonly WaWGraphicsWorld _world;
    internal WaWAssetRange Clip { get; }

    public WaWPropCollision(byte[] zone, IReadOnlyList<WaWAssetRange> ranges, WaWGraphicsWorld world)
    {
        _world = world;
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
            map.Word(zone.AsSpan(Clip.StartOffset + 0x10)) != map.StaticModelCount ||
            map.Word(zone.AsSpan(Clip.StartOffset + 0x14)) != uint.MaxValue)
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
            uint pointer = map.Word(zone.AsSpan(draw.PointerOffset));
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
                !Identical(first.InstanceOffset, world.Models[i].InstanceOffset, first.RecordSize) ||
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

        if (world.GeometryOnly && owners.Count < map.StaticModels.Count)
        {
            // A collider with no known owner could belong to an apparently visual-only draw.
            var unmatched = map.StaticModels.Where((_, i) => !owners.ContainsKey(i)).Select(c => c.ModelPointer).ToHashSet();
            for (int i = 0; i < world.Models.Count; i++)
                if (!_pairs.ContainsKey(i) && unmatched.Contains(map.Word(zone.AsSpan(world.Models[i].PointerOffset))))
                    _ambiguous.Add(i);
        }

        bool Identical(int a, int b, int size) => a >= 0 && b >= 0 && a <= zone.Length - size && b <= zone.Length - size &&
            zone.AsSpan(a, size).SequenceEqual(zone.AsSpan(b, size));
        bool SameMap(WaWAssetRange r) => string.Equals(name, MapName(r), StringComparison.OrdinalIgnoreCase);
        static string? MapName(WaWAssetRange r) => Path.GetFileNameWithoutExtension(r.Name?.Replace('\\', '/'));
    }

    /// <summary>All original draw indices in an interchangeable group, including the selected copy.</summary>
    public IReadOnlyList<int> Copies(int drawIndex) => _copies.GetValueOrDefault(drawIndex) ?? [];

    internal int ColliderOffset(int drawIndex) =>
        Find(drawIndex) is int link ? Clip.CollisionMap!.Value.StaticModels[link].Offset : -1;

    public int? Find(int drawIndex)
    {
        if ((uint)drawIndex >= _world.Models.Count)
            throw new InvalidDataException($"Missing draw instance #{drawIndex}.");
        if (_world.GeometryOnly && (Clip.CollisionMap == null || _world.Models[drawIndex].BoundsOffset < 0 ||
            _world.Models[drawIndex].Model == null))
            throw new InvalidDataException("Cannot verify the matching collision map, XModel or placement bounds.");
        if (_ambiguous.Contains(drawIndex))
            throw new InvalidDataException($"XModel #{drawIndex} has no unique matching collision transform.");
        if (!_pairs.TryGetValue(drawIndex, out int index)) return null;
        if (_world.GeometryOnly && _world.Models[drawIndex].InlinePlatform != Platform.Wii)
            throw new InvalidDataException("Cannot verify static collision records for this platform.");
        if (_linked) throw new InvalidDataException("Linked collision sectors prevent safe placement edits.");
        return index;
    }

    /// <summary>Collision LOD in world space. Never substitute the current display LOD.</summary>
    public WaWCollisionTriangle[] ReadMesh(byte[] zone, int drawIndex, WaWPropPose? pose = null)
    {
        if (_ambiguous.Contains(drawIndex) || !_pairs.TryGetValue(drawIndex, out int index)) return [];
        var draw = _world.Models[drawIndex];
        if (draw.Model is not { } model) return [];
        var lod = model.DedicatedCollisionLod ?? model.Lods.FirstOrDefault(l => l.Index == model.CollisionLod);
        if (lod.SurfaceCount == 0 || lod.SurfaceCount != model.CollisionSurfaces.Count ||
            lod.FirstSurface < 0 || lod.FirstSurface > model.Surfaces.Count - lod.SurfaceCount) return [];

        var c = Clip.CollisionMap!.Value.StaticModels[index];
        var x = c.InverseAxisX;
        var y = c.InverseAxisY;
        var z = c.InverseAxisZ;
        if (!Matrix4x4.Invert(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0,
            z.X, z.Y, z.Z, 0, 0, 0, 0, 1), out var transform)) return [];
        var original = transform;
        original.Translation = c.Origin;
        if (pose is { } edit)
        {
            if (!draw.TryReadPose(zone, out var angles, out float scale) || !(scale > 0)) return [];
            transform = edit.Angles == angles ? transform * (edit.Scale / scale) : edit.Rotation * edit.Scale;
        }
        transform.Translation = pose?.Position ?? c.Origin;
        if (_world.GeometryOnly && (!float.IsFinite(c.Minimum.LengthSquared() + c.Maximum.LengthSquared()) ||
            Vector3.Min(c.Minimum, c.Maximum) != c.Minimum)) return [];
        var result = new List<WaWCollisionTriangle>();
        for (int i = 0; i < lod.SurfaceCount; i++)
        {
            var surface = model.Surfaces[lod.FirstSurface + i];
            if (!surface.TryReadMesh(zone, out var points, out var indices)) return [];
            if (_world.GeometryOnly)
                foreach (int vertex in indices)
                    if (!Inside(Vector3.Transform(points[vertex], original))) return [];
            for (int j = 0; j < points.Length; j++) points[j] = Vector3.Transform(points[j], transform);
            for (int j = 0; j < indices.Length; j += 3)
            {
                Vector3 a = points[indices[j]], b = points[indices[j + 1]], d = points[indices[j + 2]];
                result.Add(new(a, b, d, model.CollisionSurfaces[i].Contents));
            }
        }
        return result.ToArray();

        // Allow a small rounding error when reconstructing the world-space points
        // from a native inverse transform. Reject meshes outside the stored collider.
        bool Inside(Vector3 point) => float.IsFinite(point.LengthSquared()) &&
            Vector3.DistanceSquared(point, Vector3.Clamp(point, c.Minimum, c.Maximum)) <= 0.25f;
    }

    internal IEnumerable<int> DrawIndices => _pairs.Keys;
    internal bool BelongsTo(WaWGraphicsWorld world) => _world == world;
    internal WaWWorldModel Draw(int index) => _world.Models[index];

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
