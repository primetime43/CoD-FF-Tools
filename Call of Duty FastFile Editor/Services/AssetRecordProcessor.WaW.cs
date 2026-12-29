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
        if (references == null)
            return new AssetRecordCollection { UpdatedRecords = records, WaWStructure = structure, Catalog = structure.Catalog };
        var result = new AssetRecordCollection
        {
            UpdatedRecords = records,
            WaWStructure = structure,
            Catalog = structure.Catalog,
            WaWAssetRanges = references.AssetRanges,
            WaWDependencies = WaWAssetDependencies.Read(references),
            WaWVerifiedEndOffset = references.VerifiedEndOffset,
            WaWVerifiedEndBlockOffset = references.VerifiedEndBlockOffset
        };

        var techniques = WaWTechniqueReferences.Create(WaWTechniqueReferences.EnumerateSets(references), references);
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
            {
                var recordTable = StringTable.FromWaW(table);
                recordTable.WaWPool = range.PoolOffset;
                result.StringTables.Add(recordTable);
            }
            if (references.TechSets.TryGetValue(i, out var set))
                result.TechSets.Add(CoD5GameDefinition.CreateTechSetAsset(zone, set, techniques));
            if (range.WeaponPreview != null)
                result.Weapons.Add(ReadWaWWeapon(zone, range));
            if (range.Images is { } images)
                foreach (var image in images)
                    result.Images.Add(ReadWaWImage(zone, range, image));
            else if (range.TypeId == (uint)CoD5AssetTypePS3.image)
                result.Images.Add(ReadWaWImage(zone, range, null));
            AddMaterials(result, range);
        }

        ApplyVerifiedWaWRawFiles(zone, references, result, records);
        ApplyVerifiedWaWLocalize(zone, references, result, records);
        ApplyVerifiedWaWMenus(zone, references, result, records);
        ResolveWaWSharedText(zone, false, result, records, references);
        return result;
    }

    private static void AddMaterials(AssetRecordCollection result, WaWAssetRange range)
    {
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

    internal static WeaponAsset ReadWaWWeapon(byte[] zone, WaWAssetRange range, WeaponAsset? existing = null)
    {
        var header = WaWWeaponDefinition.Header(zone, range);
        var weapon = existing ?? new WeaponAsset();
        weapon.InternalName = WaWWeaponDefinition.DisplayLabel(range);
        weapon.DisplayName = range.WeaponDisplayName ?? string.Empty;
        weapon.StartOffset = range.StartOffset;
        weapon.EndOffset = range.EndOffset;
        weapon.HeaderSize = header.Length;
        weapon.HasVerifiedOffset = true;
        weapon.AdditionalData = range.IsXbox360 ? "Xbox 360 WeaponDef" : $"{range.WeaponPlatform} WeaponDef";

        int Read(int offset) => WaWWeaponDefinition.Field(offset).ReadBits(zone.AsSpan(range.StartOffset), range.WeaponPlatform == Platform.PC);
        float Float(int offset) => BitConverter.Int32BitsToSingle(Read(offset));
        weapon.WeapType = (WeaponType)Read(0x144);
        weapon.WeapClass = (WeaponClass)Read(0x148);
        weapon.PenetrateType = (PenetrateType)Read(0x14C);
        weapon.ImpactType = (ImpactType)Read(WaWWeaponDefinition.Impact);
        weapon.ImpactName = WaWWeaponDefinition.Field(WaWWeaponDefinition.Impact).Format((int)weapon.ImpactType);
        weapon.InventoryType = (WeaponInventoryType)Read(0x154);
        weapon.FireType = (WeaponFireType)Read(0x158);
        weapon.StartingAmmo = Read(WaWWeaponDefinition.StartingAmmo);
        weapon.MaxAmmo = Read(WaWWeaponDefinition.MaxAmmo);
        weapon.ClipSize = Read(WaWWeaponDefinition.ClipSize);
        weapon.Damage = Read(WaWWeaponDefinition.Damage);
        weapon.MinDamage = Read(WaWWeaponDefinition.MinDamage);
        weapon.MeleeDamage = Read(WaWWeaponDefinition.MeleeDamage);
        weapon.FireTime = Read(WaWWeaponDefinition.FireTime);
        weapon.ReloadAddTime = Read(0x470);
        weapon.ReloadEmptyAddTime = Read(0x474);
        weapon.AdsTransInTime = Read(0x570);
        weapon.AdsZoomFov = Float(0x510);
        weapon.HipSpreadMin = Float(0x53C);
        weapon.HipSpreadMax = Float(0x548);
        weapon.MoveSpeedScale = Float(0x504);
        return weapon;
    }

    private static ImageAsset ReadWaWImage(byte[] zone, WaWAssetRange range, WaWModelImage? data)
    {
        int start = data?.HeaderOffset ?? range.StartOffset;
        ushort Field16(int offset) => BinaryPrimitives.ReadUInt16BigEndian(zone.AsSpan(start + offset));
        int Field32(int offset) => BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(start + offset));

        return new ImageAsset
        {
            WaWImage = data,
            Name = data?.Name ?? (start == range.StartOffset ? range.Name : null) ?? $"Image at 0x{start:X}",
            MapType = data?.NativePlatform == Platform.PC ? BinaryPrimitives.ReadInt32LittleEndian(zone.AsSpan(start)) : Field32(0),
            Width = (ushort)(data?.Width ?? Field16(0x24)),
            Height = (ushort)(data?.Height ?? Field16(0x26)),
            Depth = (ushort)(data?.Depth ?? Field16(0x28)),
            DataSize = data?.PayloadSize ?? Field32(0x20),
            DataOffset = data?.FileOffset ?? -1,
            Category = zone[start + (data?.NativePlatform switch { Platform.PC => 0x1E, Platform.Wii => 0x42, _ => 0x2A })],
            IsStreaming = data?.IsStreamed ?? zone[start + 0x2B] != 0,
            TextureFormat = data is { NativePlatform: not Platform.PS3 } ? (byte)data.Format : (byte)(zone[start + 4] & 0x9F),
            StartOffset = start,
            EndOffset = data?.EndOffset ?? range.EndOffset,
            AdditionalData = start == range.StartOffset ? "Asset Pool" : range.Name ?? $"0x{range.StartOffset:X}"
        };
    }
}
