namespace FastFileLib.Iw4;

public sealed class GameWorldMp(ZonePointer<string> name, int glassPointer, GameWorldGlass? glass)
    : BaseAsset(XAssetType.GameMapMp)
{
    public ZonePointer<string> Name => name;
    public override string? GetDisplayName => Name.Result;
    public int GlassPointer => glassPointer;
    public GameWorldGlass? Glass => glass;
}

public sealed record GameWorldGlass(int Offset, ushort DamageToWeaken, ushort DamageToDestroy,
    IReadOnlyList<GlassPieceState> Pieces, IReadOnlyList<GlassGroup> Groups);
public readonly record struct GlassPieceState(ushort DamageTaken, ushort CollapseTime,
    int LastStateChangeTime, byte ImpactDirection, byte ImpactX, byte ImpactY);
public sealed record GlassGroup(ZonePointer<string> Name, ushort ScriptName, ushort[] PieceIndices);

internal static partial class CollisionMapReader
{
    public static BaseAsset ReadGameMap(ref ZoneReadContext c)
    {
        int start = c.Position;
        var name = c.ReadPointer<string>();
        int glass = c.ReadInt32();
        GenericReader.ResolveStringPointerNow(ref c, name);
        return new GameWorldMp(name, glass, ReadGlass(ref c, glass, start)) { Offset = start };
    }

    private static GameWorldGlass? ReadGlass(ref ZoneReadContext c, int pointer, int start)
    {
        if (pointer == 0) return null;
        if (pointer is not (-1 or -2))
            throw new InvalidDataException($"Unsupported GameWorld glass pointer at 0x{start:X}.");
        int data = c.Position;
        c.SkipLarge(128);
        var root = c.Span.Slice(data, 128);
        int count = Word(root, 4), groups = Word(root, 12);
        // Boneyard has an inline marker for an empty name array.
        if (count < 0 || Word(root, 0) != (count == 0 ? 0 : -1) ||
            groups < 0 || Word(root, 16) != -1 && (groups != 0 || Word(root, 16) != 0) ||
            count + (long)groups > (c.Span.Length - c.Position) / 12)
            throw new InvalidDataException($"Unsupported glass data at 0x{data:X}.");
        var pieces = new GlassPieceState[count];
        c.Blocks?.LargeWalk?.ArrayBytes(c.Position, count * 12);
        for (int i = 0; i < pieces.Length; i++)
        {
            pieces[i] = new(c.ReadUInt16(), c.ReadUInt16(), c.ReadInt32(), c.ReadByte(), c.ReadByte(), c.ReadByte());
            c.Skip(1);
        }
        int rows = c.Position;
        c.SkipLarge(groups * 12);
        var names = new GlassGroup[groups];
        for (int i = 0; i < groups; i++)
        {
            var row = c.Span[(rows + i * 12)..];
            var name = new ZonePointer<string>(Word(row, 0));
            GenericReader.ResolveStringPointerNow(ref c, name);
            int length = U16(row, 6);
            if (Word(row, 8) != (length == 0 ? 0 : -1) || length > (c.Span.Length - c.Position) / 2)
                throw new InvalidDataException($"Invalid glass index array in group {i}.");
            var indices = new ushort[length];
            c.Blocks?.LargeWalk?.ArrayBytes(c.Position, length * 2, 2);
            for (int j = 0; j < length; j++)
                if ((indices[j] = c.ReadUInt16()) >= count)
                    throw new InvalidDataException($"Invalid glass piece in group {i}.");
            names[i] = new(name, (ushort)U16(row, 4), indices);
        }
        return new(data, (ushort)U16(root, 8), (ushort)U16(root, 10), pieces, names);
    }
}
