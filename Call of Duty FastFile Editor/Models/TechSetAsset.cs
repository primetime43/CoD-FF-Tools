namespace Call_of_Duty_FastFile_Editor.Models
{
    /// <summary>
    /// Represents a MaterialTechniqueSet asset from the zone file.
    /// TechniqueSets define shader rendering passes for materials.
    /// </summary>
    public class TechSetAsset : IAssetRecordUpdatable
    {
        /// <summary>
        /// Total number of technique slots in a TechniqueSet.
        /// PS3: CoD4=26, WaW=51, MW2=37
        /// PC:  CoD4=34, WaW=59, MW2=48
        /// </summary>
        public const int TECHNIQUE_COUNT_PS3_WAW = FastFileLib.WaWTechSetReader.TechniqueCount;
        public const int TECHNIQUE_COUNT = TECHNIQUE_COUNT_PS3_WAW; // Default to PS3 WaW

        /// <summary>
        /// Name of the technique set.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>The target of a serialized asset-name reference, when present.</summary>
        public string? ReferencedName { get; set; }

        public FastFileLib.Platform? NativePlatform { get; set; }
        public bool HasSlotDetails { get; set; }

        /// <summary>
        /// World vertex format value (0x00 to 0x0B typically).
        /// </summary>
        public byte WorldVertFormat { get; set; }

        /// <summary>
        /// Whether the techset has been uploaded to GPU.
        /// </summary>
        public bool HasBeenUploaded { get; set; }

        /// <summary>
        /// Number of active techniques in this set (non-null pointers).
        /// </summary>
        public int ActiveTechniqueCount { get; set; }

        /// <summary>
        /// Array of technique info for each slot.
        /// Index corresponds to technique type (e.g., 0=depth, 1=build shadowmap, etc.)
        /// </summary>
        public TechniqueInfo[] Techniques { get; set; } = new TechniqueInfo[TECHNIQUE_COUNT];

        /// <summary>
        /// Offset where the asset header starts in the zone file.
        /// </summary>
        public int StartOffset { get; set; }

        /// <summary>
        /// Implements IAssetRecordUpdatable.StartOfFileHeader.
        /// </summary>
        public int StartOfFileHeader
        {
            get => StartOffset;
            set => StartOffset = value;
        }

        /// <summary>
        /// Offset where the asset data ends in the zone file.
        /// </summary>
        public int EndOffset { get; set; }

        /// <summary>
        /// Implements IAssetRecordUpdatable.EndOfFileHeader.
        /// </summary>
        public int EndOfFileHeader => EndOffset;

        /// <summary>
        /// Additional parsing information.
        /// </summary>
        public string AdditionalData { get; set; } = string.Empty;

        public void UpdateAssetRecord(ref ZoneAssetRecord record)
        {
            record.Name = Name;
            record.HeaderStartOffset = StartOffset;
            record.AssetRecordEndOffset = EndOffset;
            record.Content = ReferencedName is { } target
                ? $"Reference to {target}"
                : $"Techniques: {ActiveTechniqueCount}/{Techniques.Length}, VertFormat: 0x{WorldVertFormat:X2}";
        }
    }

    /// <summary>
    /// Information about a single technique within a TechniqueSet.
    /// </summary>
    public class TechniqueInfo
    {
        /// <summary>
        /// Whether this technique slot has data (pointer was non-null).
        /// </summary>
        public bool IsPresent { get; set; }

        /// <summary>The serialized address of a shared technique, when present.</summary>
        public uint? PackedPointer { get; set; }

        public IReadOnlyList<TechniquePassInfo> Passes { get; set; } = [];

        /// <summary>
        /// Name of the technique.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Technique flags.
        /// </summary>
        public ushort Flags { get; set; }

        /// <summary>
        /// Number of passes in this technique.
        /// </summary>
        public ushort PassCount { get; set; }

        /// <summary>
        /// Offset where this technique starts in the zone.
        /// </summary>
        public int StartOffset { get; set; }

        /// <summary>
        /// Offset where this technique ends in the zone.
        /// </summary>
        public int EndOffset { get; set; }
    }

    public sealed record TechniquePassInfo(int Offset, string VertexDeclaration, string VertexShader,
        string PixelShader, int ArgumentCount)
    {
        public string? WiiResource { get; init; }
        public string? ArgumentLayout { get; init; }
        public FastFileLib.Iw4.MaterialPass? Iw4Pass { get; init; }
        public FastFileLib.WaWTechSetPass? WaWPass { get; init; }
        public FastFileLib.WaWShaderProgram? VertexProgram { get; init; }
        public FastFileLib.WaWShaderProgram? PixelProgram { get; init; }
    }
}
