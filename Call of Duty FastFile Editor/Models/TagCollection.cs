using FastFileLib;
using System.Text;

namespace Call_of_Duty_FastFile_Editor.Models
{
    public class TagCollection
    {
        public List<ZoneAsset_TagEntry> TagEntries { get; set; } = new List<ZoneAsset_TagEntry>();
        public int TagSectionStartOffset { get; set; }
        /// <summary>
        /// The end offset of the tag section, which is the first 0x00 after the last tag.
        /// So this includes the last tag + the 0x00 terminator.
        /// </summary>
        public int TagSectionEndOffset { get; set; }
    }

    public class ZoneAsset_TagEntry
    {
        public string? Tag { get; set; }
        public int? OffsetDec { get; set; }
        public int? ScriptStringIndex { get; set; }
    }

    /// <summary>
    /// Parses script strings (tags) from the zone file.
    /// </summary>
    public static class TagOperations
    {
        public static TagCollection? FindTags(ZoneFile zone)
        {
            if (zone?.Data == null || zone.ScriptStringCount == 0) return null;
            var file = zone.ParentFastFile;
            if (!ZoneAssetPool.TryReadScriptStrings(zone.Data, file.GameVersionEnum, file.IsXbox360, file.IsPC,
                file.IsWii, out int stringsStart, out int table, out var slots))
                return null;

            var tags = new TagCollection { TagSectionStartOffset = stringsStart, TagSectionEndOffset = table };
            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                tags.TagEntries.Add(new ZoneAsset_TagEntry
                {
                    ScriptStringIndex = i,
                    OffsetDec = slot.Offset,
                    Tag = slot.Offset is int start ? Encoding.Latin1.GetString(zone.Data, start, slot.Length) : null
                });
            }
            return tags;
        }

        /// <summary>
        /// Gets the count of tags in a zone (uses header field for accuracy).
        /// </summary>
        public static int GetTagCount(ZoneFile zone)
        {
            // Use the ScriptStringCount from the zone header - it's already parsed and accurate
            return (int)(zone?.ScriptStringCount ?? 0);
        }
    }
}
