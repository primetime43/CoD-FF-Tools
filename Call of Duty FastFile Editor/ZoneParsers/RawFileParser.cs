using System.Text;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.ZoneParsers
{
    /// <summary>
    /// Thin shim over <see cref="FastFileLib.RawFileScanner"/>. The lib is the
    /// canonical parser — this just adapts <see cref="RawFileLocation"/> results
    /// into Editor-flavored <see cref="RawFileNode"/>s so the rest of the Editor
    /// (tree views, asset record processor, raw file service) doesn't have to
    /// change. Adding format support or fixing parsing bugs goes in the lib,
    /// not here.
    /// </summary>
    public static class RawFileParser
    {
        /// <summary>
        /// Adapts a lib <see cref="RawFileLocation"/> into an Editor
        /// <see cref="RawFileNode"/>. The tree uses the inline name offset or
        /// the header offset to identify the rawfile entry.
        /// </summary>
        internal static RawFileNode ToRawFileNode(RawFileLocation loc)
        {
            var encoding = loc.HeaderSize == 24 ? Mw2Pc64RawFileEditor.TextEncoding(loc.Data) : Encoding.UTF8;
            return new RawFileNode
            {
                TextEncoding = encoding,
                PatternIndexPosition = loc.NameOffset >= 0 ? loc.NameOffset : loc.HeaderOffset,
                StartOfFileHeader = loc.HeaderOffset,
                CodeStartPosition = loc.DataOffset,
                HeaderSize = loc.HeaderSize,
                FileName = loc.Name,
                MaxSize = loc.DataSize,
                RawFileBytes = loc.Data,
                RawFileContent = RawFileNode.IsMediaFile(loc.Name) ? string.Empty : encoding.GetString(loc.Data),
                RawFileEndPosition = loc.EndOffset,
                IsCompressed = loc.WasCompressed,
                CompressedSize = loc.CompressedSize,
            };
        }

    }
}
