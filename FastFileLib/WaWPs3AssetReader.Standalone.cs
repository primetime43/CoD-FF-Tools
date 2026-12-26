namespace FastFileLib;

public sealed record WaWModelPieces(uint DeclaredCount, uint ArrayPointer, IReadOnlyList<WaWModelPiece> Pieces);
public readonly record struct WaWModelPiece(int Offset, uint ModelPointer, WaWModel? Model,
    uint Word04, uint Word08, uint Word0C);

public sealed record WaWPackIndex(uint Magic, uint Timestamp, uint DeclaredCount, uint Alignment,
    uint DataStart, uint EntriesPointer, IReadOnlyList<WaWPackEntry> Entries);
public readonly record struct WaWPackEntry(uint Hash, uint Offset, uint Size);

internal ref partial struct WaWPs3AssetReader
{
    // Load_XAssetHeader loads type 0 directly in block 4, like a collision map's piece list.
    private bool ModelPieces(bool collect)
    {
        if (!Array(1, 0x0C, out int header, out _) || !XString(ReferenceWord(header)))
            return false;
        uint count = Word(header + 4), pointer = Word(header + 8);
        WaWModelPiece[] pieces = [];
        if (pointer != 0)
        {
            const int stride = 0x10;
            int blockStart = (_block + 3) & ~3;
            if (!Array(count, stride, out int start, out int end))
                return false;
            if (collect)
                pieces = new WaWModelPiece[count];
            for (int piece = start; piece < end; piece += stride)
            {
                if (!ModelPointer(piece, out var model))
                    return false;
                if (model != null)
                    _models!.ModelAliases[WaWModelReadContext.Block4Pointer(blockStart + piece - start)] = model;
                if (collect)
                    pieces[(piece - start) / stride] = new(piece, Word(piece), model,
                        Word(piece + 4), Word(piece + 8), Word(piece + 12));
            }
        }
        if (collect)
            _models!.ModelPieces = new(count, pointer, System.Array.AsReadOnly(pieces));
        return true;
    }

    private bool PackIndex()
    {
        if (!Take(0x1C, out int header) || !XString(ReferenceWord(header)))
            return false;
        uint count = Word(header + 0x0C), pointer = Word(header + 0x18);
        WaWPackEntry[] entries = [];
        if (pointer != 0)
        {
            const int stride = 12;
            if (!Array(count, stride, out int start, out int end))
                return false;
            if (_models != null)
            {
                entries = new WaWPackEntry[count];
                for (int row = start; row < end; row += stride)
                    entries[(row - start) / stride] = new(Word(row), Word(row + 4), Word(row + 8));
            }
        }
        if (_models != null)
            _models.PackIndex = new(Word(header + 4), Word(header + 8), count, Word(header + 0x10),
                Word(header + 0x14), pointer, System.Array.AsReadOnly(entries));
        return true;
    }
}
