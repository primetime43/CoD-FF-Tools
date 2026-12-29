using Call_of_Duty_FastFile_Editor.Services;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.Models
{
    public class StringTable : IAssetRecordUpdatable
    {
        public StringTable()
        {

        }

        public int RowCount { get; set; }
        public int RowCountOffset { get; set; }
        public int ColumnCount { get; set; }
        public int ColumnCountOffset { get; set; }
        public required string TableName { get; set; }
        public int TableNameOffset { get; set; }
        public int DataStartPosition { get; set; }
        public int DataEndPosition { get; set; }

        public int StartOfFileHeader { get; set; }
        public int EndOfFileHeader { get; set; }


        // Each item is (Offset, Text).
        public List<(int Offset, string Text)>? Cells { get; set; }
        public WaWStringTable? WaWTable { get; set; }
        internal int? WaWPool { get; set; }
        internal bool FixedCellSize { get; set; }
        internal WaWStringTable? PendingTable { get; set; }
        internal WaWStringTable? CurrentTable => PendingTable ?? WaWTable;
        public int CellCount => WaWTable?.Cells.Count ?? Cells?.Count ?? 0;
        internal string?[]? ViewerHeaders { get; set; }

        public string AdditionalData { get; set; }

        public static StringTable FromWaW(WaWStringTable table) => new()
        {
            WaWTable = table,
            TableName = table.Name,
            RowCount = table.RowCount,
            ColumnCount = table.ColumnCount,
            RowCountOffset = table.HeaderOffset + 8,
            ColumnCountOffset = table.HeaderOffset + 4,
            TableNameOffset = table.HeaderOffset + 0x10,
            StartOfFileHeader = table.HeaderOffset,
            EndOfFileHeader = table.CellArrayOffset,
            DataStartPosition = table.StringDataOffset,
            DataEndPosition = table.EndOffset
        };

        public void UpdateAssetRecord(ref ZoneAssetRecord assetRecord)
        {
            assetRecord.Name = this.TableName;

            // Use the new Cells list to build a single string of all cell text
            if (Cells != null)
            {
                // If you only want the text:
                assetRecord.Content = string.Join(", ", Cells.Select(c => c.Text));

                // Alternatively, if you want offsets too (in hex):
                // assetRecord.Content = string.Join("; ", Cells.Select(c => $"0x{c.Offset:X}: {c.Text}"));
            }
            else
            {
                assetRecord.Content = string.Empty;
            }

            assetRecord.HeaderStartOffset = this.StartOfFileHeader;
            assetRecord.HeaderEndOffset = this.EndOfFileHeader;
            assetRecord.AdditionalData = this.AdditionalData;
            assetRecord.AssetDataStartPosition = this.DataStartPosition;
            assetRecord.AssetDataEndOffset = this.DataEndPosition;
            assetRecord.AssetRecordEndOffset = this.DataEndPosition + 1;
        }
    }
}
