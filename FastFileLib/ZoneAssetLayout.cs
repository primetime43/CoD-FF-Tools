using System.Buffers.Binary;

namespace FastFileLib;

/// <summary>Serialized XAssetList layout. Counts stay 32-bit even when pointer slots widen.</summary>
public readonly record struct ZoneAssetLayout(int HeaderSize, int PointerSize)
{
    public int RecordSize => PointerSize * 2;
    public int ScriptCountOffset => HeaderSize - 2 * RecordSize;
    public int AssetCountOffset => HeaderSize - RecordSize;
    // Width drives shared pointer reads and display. Format-specific behavior uses IsMw2Pc64.
    public bool Is64Bit => PointerSize == 8;
    public bool IsMw2Pc64 => this == Mw2Pc64ZoneLayout.Layout;

    public static ZoneAssetLayout Detect(byte[]? zone, GameVersion game, bool xbox, bool pc, bool wii)
    {
        if (game == GameVersion.MW2 && pc && !xbox && !wii && Mw2Pc64ZoneLayout.MatchesHeader(zone))
            return Mw2Pc64ZoneLayout.Layout;
        return new(FastFileConstants.GetZoneHeaderSize(game, xbox, pc, wii), 4);
    }

    public ulong ReadPointer(byte[] data, int offset, bool pc) => Is64Bit
        ? BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset))
        : FastFileConstants.ReadUInt32(data, offset, pc);

    public ulong Inline => Is64Bit ? ulong.MaxValue : uint.MaxValue;
}
