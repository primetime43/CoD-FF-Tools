using System.Numerics;
using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileLib;

/// <summary>One inline vector in a standalone or embedded PC or Wii material.</summary>
public readonly record struct WaWFixedMaterialEdit(int Pool, int Header, int Index,
    WaWMaterialConstant Expected, Vector4 Value)
{
    // A packed table can alias a preceding inline table, including one inside another asset.
    public static bool Supports(ZoneAssetCatalog catalog, Platform platform) =>
        platform is Platform.PC or Platform.Wii && WaWFixedLayoutSave.Supports(catalog, platform) &&
        !catalog.Entries.Any(e => e.Body?.HasPackedConstants == true);

    public static bool Local(WaWMaterialDetails material) =>
        material.NativePlatform is Platform.PC or Platform.Wii &&
        material.Name is { Length: > 0 } name && name[0] != ',' &&
        material.Constants is { Pointer: uint.MaxValue, DeclaredCount: > 0 } table &&
        table.Entries.Count == table.DeclaredCount;

    internal void Check(byte[] zone, Platform platform, WaWMaterialDetails material)
    {
        int offset = Expected.ValueOffset;
        bool pc = platform == Platform.PC;
        if (!Local(material) || material.NativePlatform != platform || material.Offset != Header ||
            (uint)Index >= material.Constants.Entries.Count || material.Constants.Entries[Index] != Expected ||
            offset < Header + 16 || offset > material.EndOffset - 16 || material.EndOffset > zone.Length ||
            FastFileConstants.ReadUInt32(zone, offset - 16, pc) != Expected.NameHash ||
            WaWMaterialConstant.ReadValue(zone, offset, pc) != Expected.Value ||
            !WaWMaterialConstant.IsFinite(Expected.Value) || !WaWMaterialConstant.IsFinite(Value))
            throw new InvalidDataException($"Invalid or stale material constant at 0x{Header:X}, index {Index}.");
    }

    internal void Write(byte[] zone, Platform platform)
    {
        for (int i = 0; i < 4; i++)
        {
            var field = zone.AsSpan(Expected.ValueOffset + i * 4, 4);
            if (platform == Platform.PC) WriteSingleLittleEndian(field, Value[i]);
            else WriteSingleBigEndian(field, Value[i]);
        }
    }

    public void Apply(byte[] zone, Platform platform, ZoneAssetCatalog catalog, WaWAssetRange owner, WaWMaterialDetails material)
    {
        if (!Supports(catalog, platform) || owner.PoolOffset != Pool || owner.MaterialDetails?.Contains(material) != true ||
            !catalog.Entries.Any(e => e.PoolOffset == owner.PoolOffset && e.Body?.StartOffset == owner.StartOffset &&
                e.Body.EndOffset == owner.EndOffset))
            throw new InvalidDataException("The material is read-only or its asset has changed.");
        Check(zone, platform, material);
        var entries = material.Constants.Entries.ToArray();
        entries[Index] = Expected with { Value = Value };
        Write(zone, platform);
        material.Constants = material.Constants with { Entries = Array.AsReadOnly(entries) };
    }
}
