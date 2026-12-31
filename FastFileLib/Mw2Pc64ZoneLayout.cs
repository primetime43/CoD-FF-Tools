using System.Buffers.Binary;

namespace FastFileLib;

/// <summary>
/// Steam MW2 PC 64-bit zone rules (issue #67). Both PC builds use FastFile version
/// 0x114. Only the decompressed XAssetList distinguishes this layout from classic PC.
/// See docs/MW2_PC_FastFile_Format.md for the sample offsets and read-only limits.
/// </summary>
internal static class Mw2Pc64ZoneLayout
{
    internal static readonly ZoneAssetLayout Layout = new(HeaderSize: 0x48, PointerSize: 8);

    /// <summary>Check both padded counts and both full-width XAssetList pointers.</summary>
    internal static bool MatchesHeader(byte[]? data)
    {
        if (data == null || data.Length < Layout.HeaderSize) return false;
        uint Word(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
        int scripts = Layout.ScriptCountOffset;
        int assets = Layout.AssetCountOffset;
        return Word(scripts + 4) == 0 && Word(assets + 4) == 0 && Word(assets) > 0 &&
            Layout.ReadPointer(data, assets + Layout.PointerSize, pc: true) == Layout.Inline &&
            Layout.ReadPointer(data, scripts + Layout.PointerSize, pc: true) == (Word(scripts) == 0 ? 0UL : Layout.Inline);
    }

    /// <summary>ZoneSize counts bytes from the start of XAssetList, including its 32 bytes.</summary>
    internal static bool TryGetPayloadEnd(byte[] zone, out int end)
    {
        end = 0;
        if (zone.Length < Layout.HeaderSize) return false;
        long declared = (long)Layout.ScriptCountOffset + BinaryPrimitives.ReadUInt32LittleEndian(zone);
        if (declared < Layout.HeaderSize || declared > zone.Length) return false;
        end = (int)declared;
        return true;
    }

    /// <summary>Read a 16-byte pool slot. The upper bytes of the padded type must be zero.</summary>
    internal static bool TryReadPoolRecord(byte[] data, int offset, out uint typeId)
    {
        typeId = 0;
        if (offset < 0 || offset > data.Length - Layout.RecordSize) return false;
        ulong typeWord = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset));
        if (typeWord > byte.MaxValue ||
            Layout.ReadPointer(data, offset + Layout.PointerSize, pc: true) != Layout.Inline)
            return false;
        typeId = (uint)typeWord;
        return true;
    }
}
