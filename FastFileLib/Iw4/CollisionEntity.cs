using System.Numerics;

namespace FastFileLib.Iw4;

public readonly record struct CollisionInstance(int Offset, int ModelPointer, Vector3 Origin, Vector3 Center, Vector3 HalfSize)
{
    public bool HasBounds => float.IsFinite(Center.LengthSquared()) && float.IsFinite(HalfSize.LengthSquared()) &&
        HalfSize.X >= 0 && HalfSize.Y >= 0 && HalfSize.Z >= 0;
}

public sealed record CollisionEntity(int Offset, int Group, int Type, Quaternion Rotation, Vector3 Origin,
    int ModelPointer, int? ModelOffset, int Health, int Contents)
{
    public int? InferredModelOffset { get; internal set; }
    public Matrix4x4? Transform => float.IsFinite(Origin.LengthSquared()) &&
        MathF.Abs(Rotation.LengthSquared() - 1) < 0.01f
        ? Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Rotation)) * Matrix4x4.CreateTranslation(Origin)
        : null;

    internal static void MatchWorld(XAssetList list, int capacity)
    {
        var bodies = list.Assets.Select(a => a.XAssetPtr?.Result).ToArray();
        var maps = bodies.OfType<CollisionMap>().ToArray();
        var worlds = bodies.OfType<GfxWorld>().ToArray();
        if (maps.Length != 1 || worlds.Length != 1 || maps[0].DynamicModelCount == 0) return;
        var map = maps[0];
        var world = worlds[0].Header;
        if (map.NamePtr.Kind != PointerKind.Offset || map.NamePtr.Raw != world.Name.Raw) return;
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
        if (map.DynamicEntities.All(e => e.Group == 0))
            MatchArray(map.DynamicEntities, end, capacity);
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
            rows[target.Index].InferredModelOffset = rows[(target.Pointer.Offset - origin - field) / stride].ModelOffset;
    }
}
