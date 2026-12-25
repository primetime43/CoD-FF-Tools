using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using System.Text;

namespace Call_of_Duty_FastFile_Editor.ZoneParsers
{
    /// <summary>Adapts verified IW6 data at the exact offsets from the asset table walk.</summary>
    public static class GhostsAssetWalker
    {
        public static List<RawFileNode> ReadFiles(byte[] zone, ZoneAssetCatalog catalog)
        {
            var files = new List<RawFileNode>();
            foreach (var entry in catalog.Entries)
            {
                if (entry.Body is not { Verified: true, Name: { } name } range) continue;
                int start = range.StartOffset;
                if (entry.TypeName == "luafile")
                {
                    int length = FastFileConstants.ReadBigEndianInt32(zone, start + 4);
                    files.Add(BuildLuaFileNode(zone, new GhostsLuaFile(start, range.EndOffset - length,
                        range.EndOffset, length, name)));
                }
                else if (entry.TypeName is "rawfile" or "image")
                {
                    int length = FastFileConstants.ReadBigEndianInt32(zone, start + 8);
                    int data = range.EndOffset - length;
                    files.Add(BuildWrappedNode(zone, new GhostsAssetHeader(start, data, range.EndOffset,
                        FastFileConstants.ReadBigEndianInt32(zone, start + 4), length, name,
                        data - name.Length - 1 - start == GhostsZoneLayout.LongHeaderGross)));
                }
            }
            return files;
        }

        private static RawFileNode BuildWrappedNode(byte[] zone, GhostsAssetHeader h)
        {
            byte[] body = new byte[h.DecompressedLen];
            Buffer.BlockCopy(zone, h.BodyStart, body, 0, h.DecompressedLen);
            bool isText = LooksTextual(body);
            return new RawFileNode
            {
                FileName          = h.Name,
                StartOfFileHeader = h.HeaderOffset,
                HeaderSize        = h.BodyStart - h.HeaderOffset,
                CodeStartPosition = h.BodyStart,
                RawFileEndPosition = h.BodyEnd,
                MaxSize           = h.DecompressedLen,
                CompressedSize    = h.CompressedLen,
                IsCompressed      = false,
                RawFileBytes      = body,
                RawFileContent    = isText ? Encoding.UTF8.GetString(body) : null,
                AdditionalData    = $"Ghosts inline ({(h.IsLong ? "long" : "short")} header)",
            };
        }

        private static RawFileNode BuildLuaFileNode(byte[] zone, GhostsLuaFile lua)
        {
            byte[] body = new byte[lua.ByteCodeLen];
            Buffer.BlockCopy(zone, lua.BodyStart, body, 0, lua.ByteCodeLen);
            // IW6 HavokScript bytecode. The original Lua source isn't shipped —
            // IW6 ships only compiled bytecode in a non-standard custom format
            // (format byte 0x0D) whose chunk layout isn't fully reverse-engineered.
            // Show the format-agnostic extracted-strings summary so the user
            // still gets useful signal (menu/widget/function names) without
            // depending on a working disassembler.
            //
            // FastFileLib's IW6LuaBytecodeReader / IW6LuaDisassembler hold the
            // partial format work for future investigation; they don't drive
            // the viewer until the format is mapped end-to-end.
            var summary = LuaBytecodeInspector.Inspect(body);
            string content = LuaBytecodeInspector.FormatSummaryText(lua.Name, summary);
            return new RawFileNode
            {
                FileName          = lua.Name,
                StartOfFileHeader = lua.HeaderOffset,
                HeaderSize        = lua.BodyStart - lua.HeaderOffset,
                CodeStartPosition = lua.BodyStart,
                RawFileEndPosition = lua.BodyEnd,
                MaxSize           = lua.ByteCodeLen,
                CompressedSize    = lua.ByteCodeLen,
                IsCompressed      = false,
                RawFileBytes      = body,
                RawFileContent    = content,
                AdditionalData    = "Ghosts luafile (Lua 5.1 HavokScript bytecode)",
            };
        }

        private static bool LooksTextual(byte[] body)
        {
            if (body.Length == 0) return true;
            int printable = 0;
            for (int i = 0; i < body.Length; i++)
            {
                byte b = body[i];
                if (b == 0x09 || b == 0x0A || b == 0x0D || (b >= 0x20 && b < 0x7F))
                    printable++;
            }
            return printable * 10 >= body.Length * 9;
        }
    }
}
