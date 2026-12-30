using System.Buffers.Binary;

namespace FastFileLib.Iw4;

public sealed class FxWorld : BaseAsset
{
    public FxWorld() : base(XAssetType.FxMap) { }
    public required ZonePointer<string> NamePtr { get; init; }
    public required GlassDefinition[] Definitions { get; init; }
    public int PieceCount { get; init; }
    public int PieceOffset { get; init; }
    public int GeometryCount { get; init; }
    public int GeometryOffset { get; init; }
    public override string? GetDisplayName => NamePtr.Result;
}

public sealed record GlassDefinition(ZonePointer<PhysPreset> Preset,
    ZonePointer<Material> Material, ZonePointer<Material> ShatteredMaterial);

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
        for (int i = 0; i < defs; i++)
        {
            c.Skip(24);
            definitions[i] = new(c.ReadPointer<PhysPreset>(PhysicsReader.ReadPreset),
                MaterialReader.ReadMaterialPointer(ref c), MaterialReader.ReadMaterialPointer(ref c));
            c.Skip(8);
        }
        // All definition roots precede their inline dependencies. Runtime glass
        // allocations at +0x38 through +0x58 do not consume serialized bytes.
        c.ResolveQueued();
        c.Skip(checked(pieces * 2));
        int pieceOffset = c.Position;
        c.Skip(checked(pieces * 52));
        for (int i = 0; i < pieces; i++)
            if (c.Span[pieceOffset + i * 52 + 48] >= defs)
                throw new InvalidDataException($"Unknown glass definition on piece {i} at 0x{pieceOffset + i * 52:X}.");
        int geometryOffset = c.Position;
        c.Skip(checked(geometry * 4));
        parent.Position = c.Position;
        return new FxWorld
        {
            Offset = start, NamePtr = name, Definitions = definitions,
            PieceCount = pieces, PieceOffset = pieceOffset,
            GeometryCount = geometry, GeometryOffset = geometryOffset
        };
    }

    private static int Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data[offset..]);
}
