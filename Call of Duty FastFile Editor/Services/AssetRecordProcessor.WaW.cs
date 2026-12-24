using System.Buffers.Binary;
using Call_of_Duty_FastFile_Editor.GameDefinitions;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using CoD5AssetTypePS3 = FastFileLib.GameDefinitions.CoD5AssetTypePS3;

namespace Call_of_Duty_FastFile_Editor.Services;

public static partial class AssetRecordProcessor
{
    private static AssetRecordCollection ReadWaWPs3Assets(byte[] zone, List<ZoneAssetRecord> records)
    {
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        // Keep the editor's partial view available if validation stopped before the asset list.
        references ??= WaWStringReferences.Create(zone, false, [], collectTechSets: true, collectAssetRanges: true,
            collectNamedAssets: true);
        var result = new AssetRecordCollection
        {
            UpdatedRecords = records,
            WaWStructure = structure,
            WaWAssetRanges = references.AssetRanges,
            WaWExternalReferences = WaWAssetDependencies.Read(references).ExternalReferences,
            WaWVerifiedEndOffset = references.VerifiedEndOffset,
            WaWVerifiedEndBlockOffset = references.VerifiedEndBlockOffset
        };

        var techniques = WaWTechniqueReferences.Create(references.TechSets.Values.Concat(references.AssetRanges
            .SelectMany(range => range.MaterialDetails ?? []).Select(material => material.TechniqueSet)
            .OfType<WaWTechSet>()).DistinctBy(set => set.StartOffset), references);
        result.WaWTechniques = techniques;
        for (int i = 0; i < references.AssetRanges.Count && i < records.Count; i++)
        {
            var range = references.AssetRanges[i];
            var record = records[i];
            if (range.PoolOffset != record.AssetPoolRecordOffset || range.TypeId != (uint)record.AssetType_COD5)
                break;

            record.Name = range.Name ?? string.Empty;
            record.HeaderStartOffset = range.StartOffset;
            record.AssetRecordEndOffset = range.EndOffset;
            record.Size = range.EndOffset - range.StartOffset;
            record.AdditionalData = "Range verified";
            records[i] = record;

            if (range.StringTable is { } table)
                result.StringTables.Add(StringTable.FromWaW(table));
            if (references.TechSets.TryGetValue(i, out var set))
                result.TechSets.Add(CoD5GameDefinition.CreateTechSetAsset(zone, set, techniques));
            if (range.WeaponPreview != null)
                result.Weapons.Add(ReadWaWWeapon(zone, range));
            if (range.TypeId == (uint)CoD5AssetTypePS3.image)
                result.Images.Add(ReadWaWImage(zone, range));
            if (range.MaterialDetails is { } materials)
                foreach (var material in materials)
                    result.Materials.Add(new MaterialAsset
                    {
                        Name = material.Name ?? "Unnamed",
                        StartOfFileHeader = material.Offset,
                        EndOffset = material.EndOffset,
                        TextureCount = material.Textures.DeclaredCount,
                        ConstantCount = material.Constants.DeclaredCount,
                        StateBitsCount = material.States.DeclaredCount,
                        TechniqueSetName = material.TechniqueSetName ?? "",
                        AdditionalData = material.Offset == range.StartOffset ? "Asset Pool" : range.Name ?? $"0x{range.StartOffset:X}",
                        IsStructuredView = true,
                        WaWDetails = material
                    });
        }

        ApplyVerifiedWaWRawFiles(zone, references, result, records);
        ApplyVerifiedWaWLocalize(zone, references, result, records);
        ApplyVerifiedWaWMenus(zone, references, result, records);
        ResolveWaWSharedText(zone, false, result, records, references);
        return result;
    }

    internal static WeaponAsset ReadWaWWeapon(byte[] zone, WaWAssetRange range)
    {
        int Field(int offset) => BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(range.StartOffset + offset));

        return new WeaponAsset
        {
            InternalName = range.Name ?? string.Empty,
            DisplayName = range.WeaponDisplayName ?? string.Empty,
            StartOffset = range.StartOffset,
            EndOffset = range.EndOffset,
            HeaderSize = 0x9AC,
            HasVerifiedOffset = true,
            WeapType = (WeaponType)Field(0x144),
            WeapClass = (WeaponClass)Field(0x148),
            PenetrateType = (PenetrateType)Field(0x14C),
            ImpactType = (ImpactType)Field(0x150),
            InventoryType = (WeaponInventoryType)Field(0x154),
            FireType = (WeaponFireType)Field(0x158),
            Damage = Field(0x3EC),
            MaxAmmo = Field(0x404),
            ClipSize = Field(0x408),
            MinDamage = -1,
            MeleeDamage = -1,
            FireTime = -1,
            AdditionalData = "Structure-based (COD5)"
        };
    }

    private static ImageAsset ReadWaWImage(byte[] zone, WaWAssetRange range)
    {
        int start = range.StartOffset;
        ushort Field16(int offset) => BinaryPrimitives.ReadUInt16BigEndian(zone.AsSpan(start + offset));
        int Field32(int offset) => BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(start + offset));

        var image = new ImageAsset
        {
            Name = range.Name ?? string.Empty,
            MapType = Field32(0),
            Width = Field16(0x24),
            Height = Field16(0x26),
            Depth = Field16(0x28),
            DataSize = Field32(0x20),
            Category = zone[start + 0x2A],
            IsStreaming = zone[start + 0x2B] != 0,
            TextureFormat = (byte)(zone[start + 4] & 0x9F),
            StartOffset = start,
            EndOffset = range.EndOffset,
            AdditionalData = "Structure-based (COD5)"
        };
        if (range.Image is { IsStreamed: false, FileOffset: >= 0 } data)
        {
            image.DataOffset = data.FileOffset;
            image.RawData = zone.AsSpan(data.FileOffset, data.BaseMipSize).ToArray();
        }
        return image;
    }
}
