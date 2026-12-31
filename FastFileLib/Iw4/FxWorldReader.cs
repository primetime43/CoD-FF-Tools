using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib.Iw4;

public sealed class FxWorld : BaseAsset
{
    public FxWorld() : base(XAssetType.FxMap) { }
    public required ZonePointer<string> NamePtr { get; init; }
    public required GlassDefinition[] Definitions { get; init; }
    public GlassPiece[] Pieces { get; init; } = [];
    public int PieceCount { get; init; }
    public int PieceOffset { get; init; }
    public int GeometryCount { get; init; }
    public int GeometryOffset { get; init; }

    internal void ResolveDefinitionCells(Iw4Allocations stats, int capacity)
    {
        if (stats.LargePrefixEnd is not int prefix || Definitions.Length < 2 ||
            Definitions[0] is not { Preset.Result: { } preset, Material.Result: { } material,
                ShatteredMaterial.Result: { } shattered } ||
            Definitions.Skip(1).Any(d => d.InferredSource != 0)) return;
        // The repeated triplet was checked while reading. Now verify its
        // absolute location against the independently calculated array base.
        long start = (prefix + 3L) & ~3L;
        if (start + 44L * Definitions.Length > capacity || Definitions[1].Preset.Offset != start + 24) return;
        foreach (var d in Definitions.Skip(1))
        {
            d.Preset.SetResult(preset);
            d.Material.SetResult(material);
            d.ShatteredMaterial.SetResult(shattered);
            d.InferredSource = null;
            stats.ResolvedLargeAliases += 3;
        }
    }
    public override string? GetDisplayName => NamePtr.Result;
}

public sealed record GlassDefinition(ZonePointer<PhysPreset> Preset,
    ZonePointer<Material> Material, ZonePointer<Material> ShatteredMaterial)
{
    public float HalfThickness { get; init; }
    public Vector4 TextureAxes { get; init; }
    public int? InferredSource { get; internal set; }
}

public sealed record GlassPiece(int Index, int Offset, int Definition, Vector3 Origin, Quaternion Rotation,
    float Radius, float TwiceArea, Vector2 TextureOrigin, Vector2[] Outline);

internal static class FxWorldReader
{
    // PS3 mp_boneyard has initialized glass. mp_rust has an empty system.
    public static FxWorld Read(ref ZoneReadContext parent)
    {
        int start = parent.Position;
        var c = parent.ChildContext();
        var name = c.ReadPointer<string>();
        c.Skip(0x70);
        var root = c.Span.Slice(start, 0x74);
        GenericReader.ResolveStringPointerNow(ref c, name);
        int defs = Word(root, 0x0C);
        int pieces = Word(root, 0x18);
        int geometry = Word(root, 0x30);
        if (defs < 0 || defs > (c.Span.Length - c.Position) / 44 ||
            pieces < 0 || pieces > Word(root, 0x10) || geometry < 0 || geometry > Word(root, 0x28) ||
            Word(root, 0x34) != (defs == 0 ? 0 : -1) || Word(root, 0x5C) != (pieces == 0 ? 0 : -1) ||
            Word(root, 0x60) != (pieces == 0 ? 0 : -1) || Word(root, 0x64) != (geometry == 0 ? 0 : -1))
            throw new InvalidDataException($"Invalid FxWorld glass counts or pointers at 0x{start:X}.");

        var definitions = new GlassDefinition[defs];
        c.Blocks?.LargeWalk?.ArrayBytes(c.Position, defs * 44);
        for (int i = 0; i < defs; i++)
        {
            int row = c.Position;
            c.Skip(24);
            definitions[i] = new(c.ReadPointer<PhysPreset>(PhysicsReader.ReadPreset),
                MaterialReader.ReadMaterialPointer(ref c), MaterialReader.ReadMaterialPointer(ref c))
            {
                HalfThickness = Float(c.Span, row),
                TextureAxes = new(Float(c.Span, row + 4), Float(c.Span, row + 8),
                    Float(c.Span, row + 12), Float(c.Span, row + 16))
            };
            c.Skip(8);
        }
        // A single earlier inline triplet and three consecutive LARGE addresses are
        // required for a shared definition. Keep this inference separate from pointer results.
        if (defs > 1 && definitions[0] is { Preset.Raw: -1, Material.Raw: -1, ShatteredMaterial.Raw: -1 })
        {
            var source = definitions[1].Preset;
            if (source.Kind == PointerKind.Offset && source.StreamBlockIndex == (int)ZoneStreamBlock.Large &&
                source.Offset % 4 == 0 && c.Blocks is { } blocks &&
                blocks.Allocations.PoolBlockOffset is int pool && source.Offset - 24L >= pool + blocks.Allocations.PoolBytes &&
                source.Offset - 24L + 44L * defs <= blocks.LargeSize &&
                definitions.Skip(1).All(d => d.Preset.Raw == source.Raw && d.Material.Raw == source.Raw + 4 &&
                    d.ShatteredMaterial.Raw == source.Raw + 8))
                foreach (var definition in definitions.Skip(1)) definition.InferredSource = 0;
        }
        // All definition roots precede their inline dependencies. Runtime glass
        // allocations at +0x38 through +0x58 do not consume serialized bytes.
        c.ResolveQueued();
        c.SkipLarge(checked(pieces * 2), 2);
        int pieceOffset = c.Position;
        c.SkipLarge(checked(pieces * 52));
        for (int i = 0; i < pieces; i++)
            if (c.Span[pieceOffset + i * 52 + 48] >= defs)
                throw new InvalidDataException($"Unknown glass definition on piece {i} at 0x{pieceOffset + i * 52:X}.");
        int geometryOffset = c.Position;
        c.SkipLarge(checked(geometry * 4));
        parent.Position = c.Position;
        return new FxWorld
        {
            Offset = start, NamePtr = name, Definitions = definitions,
            PieceCount = pieces, PieceOffset = pieceOffset,
            Pieces = ReadPieces(c.Span, pieceOffset, pieces, geometryOffset, geometry),
            GeometryCount = geometry, GeometryOffset = geometryOffset
        };
    }

    private static GlassPiece[] ReadPieces(ReadOnlySpan<byte> zone, int start, int count, int geometry, int entries)
    {
        // Only the intact, four-corner layout has been verified. Other layouts still
        // consume their declared spans and cannot shift subsequent asset boundaries.
        if (count == 0 || entries != 4L * count || count > MapPropLod.MaxVertices / 4) return [];
        for (int i = 0; i < count; i++)
            if (zone[start + 52 * i + 49] != 4 || BinaryPrimitives.ReadUInt16BigEndian(zone[(start + 52 * i + 50)..]) != 0)
                return [];
        var pieces = new List<GlassPiece>();
        for (int i = 0; i < count; i++)
        {
            int offset = start + 52 * i;
            var row = zone[offset..];
            var rotation = new Quaternion(WaWGraphicsWorld.ReadVector(row), Float(row, 12));
            var origin = WaWGraphicsWorld.ReadVector(row[16..]);
            float radius = Float(row, 28), area = Float(row, 44);
            var uv = new Vector2(Float(row, 32), Float(row, 36));
            if (!(rotation.LengthSquared() is > 0.99f and < 1.01f) || !float.IsFinite(origin.LengthSquared()) ||
                !float.IsFinite(uv.LengthSquared()) || !(radius > 0 && area > 0) || !float.IsFinite(radius + area)) continue;
            var points = new Vector2[4];
            for (int j = 0; j < 4; j++)
            {
                var point = zone[(geometry + i * 16 + j * 4)..];
                points[j] = new(BinaryPrimitives.ReadInt16BigEndian(point) / 32f,
                    BinaryPrimitives.ReadInt16BigEndian(point[2..]) / 32f);
            }
            float sum = 0;
            bool convex = true;
            for (int j = 0; j < 4; j++)
            {
                var a = points[j];
                var b = points[(j + 1) % 4];
                var d = points[(j + 2) % 4];
                sum += a.X * b.Y - a.Y * b.X;
                if (a.LengthSquared() > radius * radius + 0.01f ||
                    (b.X - a.X) * (d.Y - b.Y) >= (b.Y - a.Y) * (d.X - b.X)) convex = false;
            }
            if (convex && MathF.Abs(sum + area) <= 0.01f)
                pieces.Add(new(i, offset, row[48], origin, Quaternion.Normalize(rotation), radius, area, uv, points));
        }
        return pieces.ToArray();
    }

    private static float Float(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleBigEndian(data[offset..]);
    private static int Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data[offset..]);
}
