using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Call_of_Duty_FastFile_Editor.Models
{
    // not sure About this, revisit this. This is a global holder of the asset records to be accessible anywhere.
    public class AssetRecordCollection
    {
        internal FastFileLib.Mw3Ps3RawFiles? Mw3Patch { get; set; }
        internal string? Mw3ReadError { get; set; }
        public FastFileLib.ZoneAssetCatalog Catalog { get; set; } = FastFileLib.ZoneAssetCatalog.Empty;
        internal IReadOnlyList<FastFileLib.Iw4.Material> Iw4MenuMaterials { get; set; } = [];
        internal Dictionary<int, FastFileLib.Iw4.BaseAsset> Iw4Details { get; } = new();
        public Dictionary<int, FastFileLib.WaWAssetRange> Iw4Previews { get; } = new();
        public List<FastFileLib.Iw4.MapEntities> Iw4Entities { get; } = [];
        public Dictionary<int, FastFileLib.Iw4.CollisionMap> Iw4Collisions { get; } = new();
        public Dictionary<int, FastFileLib.Iw4.Iw4WorldGeometry> Iw4Worlds { get; } = new();
        public Dictionary<int, FastFileLib.Iw4.Iw4ModelGeometry> Iw4Models { get; } = new();
        public List<StructuredDataDefAsset> StructuredDataDefs { get; } = new();
        public List<RawFileNode> RawFileNodes { get; set; } = new List<RawFileNode>();
        public List<StringTable> StringTables { get; set; } = new List<StringTable>();
        public List<LocalizedEntry> LocalizedEntries { get; set; } = new List<LocalizedEntry>();
        public List<MenuList> MenuLists { get; set; } = new List<MenuList>();
        public List<MaterialAsset> Materials { get; set; } = new List<MaterialAsset>();
        public List<TechSetAsset> TechSets { get; set; } = new List<TechSetAsset>();
        public List<WeaponAsset> Weapons { get; set; } = new List<WeaponAsset>();
        internal FastFileLib.WaWPcTextureSet? PcTextures { get; set; }
        public List<ImageAsset> Images { get; set; } = new List<ImageAsset>();
        public List<ZoneAssetRecord> UpdatedRecords { get; set; } = new List<ZoneAssetRecord>();
        public IReadOnlyList<FastFileLib.WaWAssetRange> WaWAssetRanges { get; set; } = [];
        public FastFileLib.WaWAssetDependencies? WaWDependencies { get; set; }
        public FastFileLib.WaWZoneValidation? WaWStructure { get; set; }
        public int WaWVerifiedEndOffset { get; set; }
        public int WaWVerifiedEndBlockOffset { get; set; }
        public FastFileLib.WaWTechniqueReferences? WaWTechniques { get; set; }
    }

}
