using System.Buffers.Binary;

namespace FastFileLib;

/// <summary>A fixed-width Wii piece health or model-stage threshold change.</summary>
public sealed class WaWFixedDestructibleEdit
{
    private readonly string? _name;
    private readonly int _start, _end, _pieceOffset;
    private readonly uint _count, _model;
    private readonly ushort _tag;
    private readonly WaWMenuText _pieceName;
    public int Pool { get; }
    private readonly int _original;
    private readonly int _word;
    public int Offset { get; }
    public int Piece { get; }
    public int? Stage { get; }

    public static WaWFixedDestructibleEdit BaseHealth(WaWAssetRange asset, int piece, int health) =>
        new(asset, piece, null, health);

    public static WaWFixedDestructibleEdit BreakHealth(WaWAssetRange asset, int piece, int stage, float fraction) =>
        new(asset, piece, stage, BitConverter.SingleToInt32Bits(fraction));

    private WaWFixedDestructibleEdit(WaWAssetRange owner, int piece, int? stage, int word)
    {
        if (owner.Destructible?.NativePlatform != Platform.Wii)
            throw new InvalidDataException("Select a Wii destructible definition.");
        Offset = WaWDestructibleEditor.ValidateField(owner, piece, stage, word);
        var record = owner.Destructible.Pieces[piece];
        Pool = owner.PoolOffset;
        _name = owner.Name;
        _start = owner.StartOffset;
        _end = owner.EndOffset;
        _count = owner.Destructible.DeclaredPieceCount;
        _pieceOffset = record.Offset;
        _tag = record.TagId;
        _pieceName = record.Name;
        _model = stage is int slot ? record.Stages[slot].ModelPointer : 0;
        Piece = piece;
        Stage = stage;
        _original = Value(record);
        _word = word;
    }

    private int Value(WaWDestructiblePiece piece) => Stage is int slot
        ? BitConverter.SingleToInt32Bits(piece.Stages[slot].BreakHealth) : piece.BaseHealth;

    public WaWAssetRange Apply(byte[] zone, WaWAssetRange current) => CheckField(zone, current, false);

    private WaWAssetRange CheckField(byte[] zone, WaWAssetRange current, bool reopened)
    {
        if (current.Destructible is not { NativePlatform: Platform.Wii } definition ||
            current.PoolOffset != Pool || current.Name != _name ||
            current.StartOffset != _start || current.EndOffset != _end ||
            current.StartOffset < 0 || current.EndOffset > zone.Length ||
            Offset < current.StartOffset || Offset > current.EndOffset - 4 ||
            definition.DeclaredPieceCount != _count ||
            WaWDestructibleEditor.ValidateField(current, Piece, Stage, _word) != Offset)
            throw new InvalidDataException("The destructible definition changed. Reopen it before editing.");

        var piece = definition.Pieces[Piece];
        int value = Value(piece);
        var field = zone.AsSpan(Offset, 4);
        if (piece.Offset != _pieceOffset || piece.TagId != _tag || piece.Name != _pieceName ||
            Stage is int index && piece.Stages[index].ModelPointer != _model ||
            BinaryPrimitives.ReadInt32BigEndian(field) != value || value != _word && (reopened || value != _original))
            throw new InvalidDataException($"Unexpected destructible field at 0x{Offset:X}.");
        if (value == _word) return current;

        var pieces = definition.Pieces.ToArray();
        if (Stage is int slot)
        {
            var stages = piece.Stages.ToArray();
            stages[slot] = stages[slot] with { BreakHealth = BitConverter.Int32BitsToSingle(_word) };
            pieces[Piece] = piece with { Stages = Array.AsReadOnly(stages) };
        }
        else pieces[Piece] = piece with { BaseHealth = _word };
        BinaryPrimitives.WriteInt32BigEndian(field, _word);
        return current with { Destructible = definition with { Pieces = Array.AsReadOnly(pieces) } };
    }

    internal static void Check(byte[] zone, Platform platform, IReadOnlyList<WaWAssetRange>? previews,
        IReadOnlyCollection<WaWFixedDestructibleEdit>? edits, bool reopened)
    {
        if (edits is not { Count: > 0 }) return;
        if (platform != Platform.Wii || previews == null)
            throw new InvalidDataException("Wii destructible edits require a verified Wii zone.");
        var owners = previews.Where(a => a.Destructible != null).ToDictionary(a => a.PoolOffset);
        var seen = new HashSet<int>();
        foreach (var edit in edits)
        {
            if (!seen.Add(edit.Offset) || !owners.TryGetValue(edit.Pool, out var current))
                throw new InvalidDataException($"Missing or duplicate destructible field at 0x{edit.Offset:X}.");
            owners[current.PoolOffset] = edit.CheckField(zone, current, reopened);
        }
    }
}
