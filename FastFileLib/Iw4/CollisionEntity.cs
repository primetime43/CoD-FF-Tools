using System.Numerics;

namespace FastFileLib.Iw4;

public readonly record struct CollisionInstance(int Offset, int ModelPointer, Vector3 Origin, Vector3 Center, Vector3 HalfSize)
{
    public Matrix4x4? Transform { get; init; }

    internal static Matrix4x4? ReadTransform(ReadOnlySpan<byte> row, Vector3 origin)
    {
        var x = WaWGraphicsWorld.ReadVector(row[16..]);
        var y = WaWGraphicsWorld.ReadVector(row[28..]);
        var z = WaWGraphicsWorld.ReadVector(row[40..]);
        var inverse = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        if (!float.IsFinite(origin.LengthSquared()) || !Matrix4x4.Invert(inverse, out var forward)) return null;
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                if (!float.IsFinite(forward[i, j])) return null;
        forward.Translation = origin;
        return forward;
    }

    internal bool Matches(WorldPlacement placement)
    {
        if (!HasBounds || Transform is not { } actual || placement.Transform is not { } expected ||
            Origin != placement.Origin) return false;
        // The coarsest packed direction component uses 10 signed bits.
        float tolerance = placement.Scale * (0.5f / 511 + 0.00001f);
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                if (MathF.Abs(actual[i, j] - expected[i, j]) > tolerance) return false;
        return true;
    }

    public bool HasBounds => float.IsFinite(Center.LengthSquared()) && float.IsFinite(HalfSize.LengthSquared()) &&
        HalfSize.X >= 0 && HalfSize.Y >= 0 && HalfSize.Z >= 0;
}

public sealed record CollisionEntity(int Offset, int Group, int Type, Quaternion Rotation, Vector3 Origin,
    int ModelPointer, int? ModelOffset, int Health, int Contents)
{
    internal ZonePointer<XModel>? ModelLink { get; init; }
    public int? InferredModelOffset { get; internal set; }
    public Matrix4x4? Transform => float.IsFinite(Origin.LengthSquared()) &&
        MathF.Abs(Rotation.LengthSquared() - 1) < 0.01f
        ? Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Rotation)) * Matrix4x4.CreateTranslation(Origin)
        : null;

    internal static void MatchWorld(XAssetList list, int capacity)
    {
        var bodies = list.Assets.Select(a => a.XAssetPtr?.Result).ToArray();
        var maps = bodies.OfType<CollisionMap>().ToArray();
        foreach (var collision in maps)
            collision.DynamicEntities = collision.DynamicEntities.Select(row =>
                row.ModelLink?.Result is { } model ? row with { ModelOffset = model.Offset } : row).ToArray();
        var worlds = bodies.OfType<GfxWorld>().ToArray();
        if (maps.Length != 1 || worlds.Length != 1) return;
        var map = maps[0];
        var world = worlds[0].Header;
        if (map.NamePtr.Kind != PointerKind.Offset || map.NamePtr.Raw != world.Name.Raw) return;
        MatchStatic(map, world);
        world.DynamicEntities = map.DynamicEntities;
        if (world.InferredPlacementBlockOffset is not int start) return;
        int end = start + world.Placements.Length * 44;
        foreach (var entity in map.DynamicEntities)
        {
            var p = new Pointer(entity.ModelPointer);
            int delta = p.Offset - start - 28;
            if (entity.ModelOffset == null && p.StreamBlockIndex == (int)ZoneStreamBlock.Large &&
                delta >= 0 && delta % 44 == 0 && delta / 44 < world.Placements.Length &&
                world.Placements[delta / 44].Model is { Kind: PointerKind.Inline, Result: { } model })
                entity.InferredModelOffset = model.Offset;
        }
        // Two serialized groups need independent allocation origins.
        if (map.DynamicEntities.All(e => e.Group == 0) && map.DynamicEntities.Any(e => e.ModelOffset == null))
            MatchArray(map.DynamicEntities, end, capacity);
    }

    private static void MatchStatic(CollisionMap map, GfxWorldHeader world)
    {
        if (map.StaticInstances.Count == 0) return;
        var byOrigin = new Dictionary<Vector3, int>();
        for (int i = 0; i < world.Placements.Length; i++)
        {
            var origin = world.Placements[i].Origin;
            if (!byOrigin.TryAdd(origin, i)) byOrigin[origin] = -1;
        }
        foreach (var group in map.StaticInstances.GroupBy(c => c.Origin))
        {
            if (!byOrigin.TryGetValue(group.Key, out int i) || i < 0 || group.Count() != 1) continue;
            var instance = group.First();
            var placement = world.Placements[i];
            if (!instance.Matches(placement)) continue;
            var pointer = new Pointer(instance.ModelPointer);
            if (pointer.Kind != PointerKind.Offset) continue;
            if (placement.Model.Kind == PointerKind.Inline)
            {
                if (world.InferredPlacementBlockOffset is not int start ||
                    pointer.StreamBlockIndex != (int)ZoneStreamBlock.Large ||
                    pointer.Offset != start + i * 44 + 28) continue;
            }
            else if (placement.Model.Raw != instance.ModelPointer) continue;
            placement.Collider = instance;
            map.MatchedStaticCount++;
        }
    }

    // Only accept a unique array origin supported by several distinct aliases to earlier inline fields.
    private static void MatchArray(IReadOnlyList<CollisionEntity> rows, int lower, int capacity)
    {
        const int stride = 92, field = 32;
        var targets = rows.Select((row, i) => (Pointer: new Pointer(row.ModelPointer), Index: i))
            .Where(t => t.Pointer.Kind == PointerKind.Offset && t.Pointer.StreamBlockIndex == (int)ZoneStreamBlock.Large &&
                t.Pointer.Offset >= lower).ToArray();
        if (targets.Select(t => t.Pointer.Offset).Distinct().Take(3).Count() < 3) return;
        int? match = null;
        int budget = 1_000_000;
        for (int i = 0; i < targets[0].Index; i++)
        {
            int start = targets[0].Pointer.Offset - field - i * stride;
            if (start < lower || start % 4 != 0 || start > capacity - rows.Count * stride) continue;
            bool valid = true;
            foreach (var target in targets)
            {
                if (--budget < 0) return;
                int delta = target.Pointer.Offset - start - field;
                if (delta < 0 || delta % stride != 0 || delta / stride >= target.Index ||
                    rows[delta / stride] is not { ModelPointer: -1 or -2, ModelOffset: not null })
                {
                    valid = false;
                    break;
                }
            }
            if (!valid) continue;
            if (match.HasValue) return;
            match = start;
        }
        if (match is not int origin) return;
        foreach (var target in targets)
            if (rows[target.Index].ModelOffset == null)
                rows[target.Index].InferredModelOffset = rows[(target.Pointer.Offset - origin - field) / stride].ModelOffset;
    }
}
