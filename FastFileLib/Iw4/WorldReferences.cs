using System.Numerics;

namespace FastFileLib.Iw4;

public sealed record WorldSurface(int FirstVertex, int VertexCount, int FirstIndex, int TriangleCount,
    ZonePointer<Material> Material)
{
    public uint LayerOffset { get; init; }
    public byte LightmapIndex { get; init; }
    public byte ReflectionProbeIndex { get; init; }
    public int BaseVertex { get; init; }
    public int? InferredMaterialIndex { get; internal set; }
}

public sealed record WorldPlacement(Vector3 Origin, float Scale, ZonePointer<XModel> Model)
{
    public byte ReflectionProbeIndex { get; init; }
    public Matrix4x4? Transform { get; init; }
    public WaWPropPose? Pose => (Collider?.Transform ?? Transform) is { } basis
        ? new(Origin, WaWPropPose.ReadAngles(basis), Scale) : null;
    public CollisionInstance? Collider { get; internal set; }
    public WorldInstance? Instance { get; init; }
    public int? InferredModelIndex { get; internal set; }
}

public readonly record struct WorldInstance(Vector3 Center, Vector3 HalfSize, Vector3 ReferencePoint);

// Infer ranges only from typed fields and complete arrays. Keep these observations separate from
// resolved pointers so neither a writer nor a dependency validator can treat them as proven.
internal static class WorldReferences
{
    internal static void Match(GfxWorldHeader world, Iw4Allocations allocations, int capacity)
    {
        if (allocations.PoolBlockOffset is not int pool) return;
        int lower = pool + allocations.PoolBytes;
        var cells = world.Surfaces.Select(s => s.Material)
            .Where(p => IsLargeOffset(p) && p.Offset >= lower).ToArray();
        if (cells.Length < 2 || world.Materials.Length < 2) return;

        // The extreme aliases must span the entire table, leaving a single possible origin.
        int start = cells.Min(p => p.Offset);
        int size = world.Materials.Length * 8;
        if (start % 4 != 0 || start > capacity - size || cells.Max(p => p.Offset) - start != size - 8)
            return;
        foreach (var p in cells)
        {
            int delta = p.Offset - start;
            if (delta % 8 != 0 || world.Materials[delta / 8] is not { Kind: PointerKind.Inline, Result: not null })
                return;
        }
        world.InferredMaterialBlockOffset = start;
        foreach (var surface in world.Surfaces)
            if (IsLargeOffset(surface.Material) && surface.Material.Offset >= start)
                surface.InferredMaterialIndex = (surface.Material.Offset - start) / 8;

        MatchPlacements(world, start + size, capacity);
    }

    private static void MatchPlacements(GfxWorldHeader world, int lower, int capacity)
    {
        const int stride = 44, field = 28;
        var rows = world.Placements;
        // The first repeat must have a single possible earlier inline provider.
        if (rows.Length < 3 || rows[0].Model.Kind != PointerKind.Inline || !IsLargeOffset(rows[1].Model))
            return;
        int start = rows[1].Model.Offset - field;
        if (start % 4 != 0 || start < lower || start > capacity - rows.Length * stride) return;
        bool secondProvider = false;
        for (int i = 1; i < rows.Length; i++)
        {
            var p = rows[i].Model;
            if (!IsLargeOffset(p) || p.Offset < lower) continue;
            int delta = p.Offset - start - field;
            if (delta < 0 || delta % stride != 0 || delta / stride >= i ||
                rows[delta / stride].Model is not { Kind: PointerKind.Inline, Result: not null })
                return;
            secondProvider |= delta != 0;
        }
        if (!secondProvider) return;
        world.InferredPlacementBlockOffset = start;
        foreach (var row in rows)
            if (IsLargeOffset(row.Model) && row.Model.Offset >= start)
                row.InferredModelIndex = (row.Model.Offset - start - field) / stride;
    }

    private static bool IsLargeOffset(Pointer p) =>
        p.Kind == PointerKind.Offset && p.StreamBlockIndex == (int)ZoneStreamBlock.Large;
}
