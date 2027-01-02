using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI
{
    /// <summary>
    /// A structured report viewer that walks the FastFile + Zone byte layout and
    /// presents each section (header, asset pool, raw files and image streams) with
    /// parsed fields, address ranges, and a hex/ASCII dump - similar to the
    /// PS2 MET File Editor "report" view requested in issue #60.
    /// </summary>
    public partial class FileReportForm : Form
    {
        private readonly FastFile _fastFile;
        private readonly ZoneAssetCatalog _catalog;
        private readonly WaWZoneValidation? _structure;
        private readonly Dictionary<(int Start, string Type), ZoneAssetEntry> _byStart;
        private readonly byte[] _ffBytes = [];
        private readonly byte[] _zoneBytes;        // decompressed zone bytes
        private readonly List<RawFileNode> _rawFiles;
        private readonly List<LocalizedEntry> _localized;
        private readonly bool _isXbox360;
        private readonly bool _isPC;


        public FileReportForm(FastFile fastFile,
                              List<RawFileNode> rawFiles,
                              List<LocalizedEntry> localizedEntries, ZoneAssetCatalog catalog,
                              WaWZoneValidation? structure)
        {
            InitializeComponent();

            _catalog = catalog;
            _structure = structure;
            _byStart = catalog.Entries.Where(e => e.Verified).ToDictionary(e => (e.Body!.StartOffset, e.TypeName));
            _fastFile = fastFile ?? throw new ArgumentNullException(nameof(fastFile));
            _rawFiles = rawFiles ?? new List<RawFileNode>();
            _localized = localizedEntries ?? new List<LocalizedEntry>();

            _isXbox360 = fastFile.IsXbox360;
            _isPC = fastFile.IsPC;

            // Load raw FF bytes if the source file exists on disk
            try
            {
                if (!_fastFile.IsFromZoneFile && File.Exists(_fastFile.FfFilePath))
                    _ffBytes = File.ReadAllBytes(_fastFile.FfFilePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _ffBytes = [];
            }

            _zoneBytes = _fastFile.OpenedFastFileZone?.Data ?? Array.Empty<byte>();

            PopulateTopBar();
            BuildSectionsTree();
        }

        private void PopulateTopBar()
        {
            fileNameLabel.Text = $"File: {(_fastFile.IsFromZoneFile ? Path.GetFileName(_fastFile.ZoneFilePath) : _fastFile.FastFileName)}";

            string ffSize = _ffBytes.Length > 0
                ? $"FF size: 0x{_ffBytes.Length:X} ({_ffBytes.Length:N0} bytes)"
                : _fastFile.IsFromZoneFile ? "Loaded from .zone" : "FF size unavailable";
            ffSizeLabel.Text = ffSize;

            zoneSizeLabel.Text = _zoneBytes.Length > 0
                ? $"Zone size: 0x{_zoneBytes.Length:X} ({_zoneBytes.Length:N0} bytes)"
                : "Zone size: -";
        }

        // -----------------------------------------------------------------
        //  Tree building
        // -----------------------------------------------------------------

        private void BuildSectionsTree()
        {
            sectionsTree.BeginUpdate();
            sectionsTree.Nodes.Clear();

            // ----- FastFile-level sections -----
            if (_ffBytes.Length >= 12)
            {
                var ffRoot = new TreeNode("FastFile (compressed)")
                {
                    Tag = BuildFastFileSummarySection()
                };
                ffRoot.Nodes.Add(NewSectionNode("FastFile Header", BuildFastFileHeaderSection()));

                var (headerEnd, dataStart, chunked) = FastFileProcessor.GetStoredLayout(
                    _ffBytes, _fastFile.GameVersionEnum, _isPC, _fastFile.IsSigned);
                if (headerEnd > 12)
                    ffRoot.Nodes.Add(NewSectionNode("MW2 Extended Header", BuildMW2ExtendedHeaderSection(headerEnd)));
                if (dataStart > headerEnd)
                {
                    string name = _fastFile.IsGhostsFile || _fastFile.IsMW3File ? "Index and stream metadata" :
                        chunked ? "Authentication header and first hash chunk" : "Streaming header and hash table";
                    string text = $"Stored metadata before compressed data at 0x{dataStart:X}.";
                    if (!_fastFile.IsGhostsFile && !_fastFile.IsMW3File && !chunked)
                        text += $"\r\nHash table at 0x{FastFileConstants.Xbox360SignedHashTableStart:X} – 0x{FastFileConstants.Xbox360SignedHashTableEnd - 1:X} inclusive." +
                            $"\r\nAuthentication data at 0x{FastFileConstants.Xbox360SignedHashTableEnd:X} – 0x{FastFileConstants.Xbox360SignedAuthDataEnd - 1:X} inclusive.";
                    ffRoot.Nodes.Add(NewSectionNode(name, new Section
                    {
                        Title = name, Data = _ffBytes, StartOffset = headerEnd, Length = dataStart.Value - headerEnd,
                        DumpStart = headerEnd, DumpLength = Math.Min(dataStart.Value - headerEnd, 32),
                        Fields = text, Summary = text
                    }));
                }
                var body = BuildCompressedDataSection(dataStart ?? headerEnd, dataStart.HasValue, chunked);
                ffRoot.Nodes.Add(NewSectionNode(body.Title, body));
                ffRoot.Expand();
                sectionsTree.Nodes.Add(ffRoot);
            }

            // ----- Zone-level sections -----
            if (_zoneBytes.Length > 0)
            {
                var report = ZoneHeaderInspector.Build(_zoneBytes, _fastFile.GameVersionEnum, _isXbox360, _isPC,
                    _fastFile.IsWii, _fastFile.IsGhostsFile, _zoneBytes.LongLength,
                    _catalog.Entries.Count, _structure, _catalog);
                var zoneRoot = new TreeNode("Zone (decompressed)")
                {
                    Tag = BuildZoneSummarySection(report)
                };
                zoneRoot.Nodes.Add(NewSectionNode("Zone Header", BuildZoneHeaderSection(report)));
                zoneRoot.Nodes.Add(NewSectionNode("Asset Pool", BuildAssetPoolSection(report)));

                if (_rawFiles.Count > 0)
                {
                    var rawRoot = new TreeNode($"Raw Files ({_rawFiles.Count})")
                    {
                        Tag = BuildRawFilesSummarySection()
                    };
                    foreach (var rf in _rawFiles.OrderBy(r => r.StartOfFileHeader))
                    {
                        string display = string.IsNullOrEmpty(rf.FileName) ? "(unnamed)" : rf.FileName;
                        rawRoot.Nodes.Add(NewSectionNode(display, BuildRawFileSection(rf)));
                    }
                    zoneRoot.Nodes.Add(rawRoot);
                }

                if (_localized.Count > 0)
                {
                    var locRoot = new TreeNode($"Localized Strings ({_localized.Count})")
                    {
                        Tag = BuildLocalizedSummarySection()
                    };
                    // Cap drilldown to a reasonable number to keep tree fast
                    foreach (var entry in _localized.Take(500))
                    {
                        string display = string.IsNullOrEmpty(entry.Key) ? $"Unresolved key at 0x{entry.StartOfFileHeader:X}" : entry.Key;
                        locRoot.Nodes.Add(NewSectionNode(display, BuildLocalizedEntrySection(entry)));
                    }
                    if (_localized.Count > 500)
                    {
                        locRoot.Nodes.Add(new TreeNode($"... {_localized.Count - 500} more not shown"));
                    }
                    zoneRoot.Nodes.Add(locRoot);
                }

                // Delayed images and other assets can follow the last script or localized entry.
                foreach (var part in report.Sections.Where(p => p.Start >= report.HeaderBytes.Length && p.Name != "Asset table"))
                {
                    int length = part.End - part.Start;
                    string description = $"{part.Name} in the decompressed zone.\r\n{length:N0} bytes at 0x{part.Start:X} – 0x{part.End - 1:X} inclusive.";
                    zoneRoot.Nodes.Add(NewSectionNode(part.Name, new Section
                    {
                        Title = part.Name, Data = _zoneBytes, StartOffset = part.Start, Length = length,
                        DumpStart = part.Start, DumpLength = Math.Min(128, length), Fields = description, Summary = description
                    }));
                }

                zoneRoot.Expand();
                sectionsTree.Nodes.Add(zoneRoot);
            }

            sectionsTree.EndUpdate();

            // Auto-select first node
            if (sectionsTree.Nodes.Count > 0)
                sectionsTree.SelectedNode = sectionsTree.Nodes[0];
        }

        private static TreeNode NewSectionNode(string text, Section section)
        {
            return new TreeNode(text) { Tag = section };
        }

        private void SectionsTree_AfterSelect(object? sender, TreeViewEventArgs e)
        {
            if (e.Node?.Tag is Section section)
            {
                RenderReport(section);
                RenderSummary(section);
                statusLabel.Text = section.Length == 0 ? section.Title :
                    $"{section.Title}  ·  0x{section.StartOffset:X} – 0x{section.EndOffset:X} inclusive  ·  {section.Length:N0} bytes";
            }
            else
            {
                reportRichTextBox.Clear();
                summaryTextBox.Clear();
                statusLabel.Text = "Ready";
            }
        }

        // -----------------------------------------------------------------
        //  Section builders
        // -----------------------------------------------------------------

        private Section BuildFastFileSummarySection()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"FastFile: {_fastFile.FastFileName}");
            sb.AppendLine($"Full Path: {_fastFile.FfFilePath}");
            sb.AppendLine();
            sb.AppendLine($"Game: {_fastFile.GameVersionEnum}");
            sb.AppendLine($"Platform: {_fastFile.Platform}");
            sb.AppendLine($"Magic: {_fastFile.FastFileMagic}");
            sb.AppendLine($"Version: 0x{_fastFile.GameVersion:X} ({_fastFile.GameVersion})");
            sb.AppendLine($"Signed: {(_fastFile.IsSigned ? "Yes" : "No")}");
            sb.AppendLine($"Total file size: {FastFileInfo.FormatFileSize(_ffBytes.Length)}");

            return new Section
            {
                Title = "FastFile Summary",
                Data = _ffBytes,
                StartOffset = 0,
                Length = _ffBytes.Length,
                DumpStart = 0,
                DumpLength = 0,   // no hex dump for summary
                Fields = sb.ToString(),
                Summary = sb.ToString()
            };
        }

        private Section BuildFastFileHeaderSection()
        {
            var fields = new StringBuilder();
            string magic = Encoding.ASCII.GetString(_ffBytes, 0, 8);
            fields.AppendLine($"Magic            : '{magic}'  (offset 0x00, 8 bytes)");
            fields.AppendLine($"Version (raw)    : {ToHex(_ffBytes, 8, 4)}  (offset 0x08, 4 bytes)");
            fields.AppendLine($"Version (BE u32) : 0x{ReadU32BE(_ffBytes, 8):X8}");
            fields.AppendLine($"Version (LE u32) : 0x{ReadU32LE(_ffBytes, 8):X8}");
            fields.AppendLine();
            fields.AppendLine($"Detected game    : {_fastFile.GameVersionEnum}");
            fields.AppendLine($"Detected platform: {_fastFile.Platform}");
            fields.AppendLine($"Signed           : {(_fastFile.IsSigned ? "Yes" : "No")}");

            var summary = new StringBuilder();
            summary.AppendLine($"Header starts at address: 0 (0x00000000)");
            summary.AppendLine($"Header ends at address: 11 (0x0000000B)");
            summary.AppendLine($"Length of the header: 12 (0x0C)");
            summary.AppendLine($"Magic: {magic}");
            summary.AppendLine($"Version: 0x{_fastFile.GameVersion:X}");

            return new Section
            {
                Title = "FastFile Header",
                Data = _ffBytes,
                StartOffset = 0,
                Length = 12,
                DumpStart = 0,
                DumpLength = 12,
                Fields = fields.ToString(),
                Summary = summary.ToString()
            };
        }

        private Section BuildMW2ExtendedHeaderSection(int headerEnd)
        {
            const int pos = 12;
            int extHeaderLen = headerEnd - pos;
            var fields = new StringBuilder();
            fields.AppendLine($"allowOnlineUpdate : 0x{_ffBytes[pos]:X2}  (offset 0x{pos:X})");
            fields.AppendLine($"fileCreationTime  : {ToHex(_ffBytes, pos + 1, 8)}  (offset 0x{pos + 1:X})");
            if (!_isPC)
            {
                uint region = ReadU32BE(_ffBytes, pos + 9);
                uint entryCount = ReadU32BE(_ffBytes, pos + 13);
                int sizes = headerEnd - 8;
                uint fileSize = ReadU32BE(_ffBytes, sizes);
                uint maxFileSize = ReadU32BE(_ffBytes, sizes + 4);
                fields.AppendLine($"region            : 0x{region:X8} ({DecodeRegion(region)})  (offset 0x{pos + 9:X})");
                fields.AppendLine($"entryCount        : {entryCount}  (offset 0x{pos + 13:X})");
                if (entryCount > 0)
                    fields.AppendLine($"entries           : {sizes - pos - 17} bytes  (offset 0x{pos + 17:X})");
                fields.AppendLine($"fileSize          : 0x{fileSize:X8} ({fileSize:N0} bytes)  (offset 0x{sizes:X})");
                fields.AppendLine($"maxFileSize       : 0x{maxFileSize:X8} ({maxFileSize:N0} bytes)  (offset 0x{sizes + 4:X})");
            }

            var summary = new StringBuilder();
            summary.AppendLine($"Extended header starts at: 0x{pos:X}");
            summary.AppendLine($"Extended header ends at  : 0x{pos + extHeaderLen - 1:X}");
            summary.AppendLine($"Length                   : {extHeaderLen} (0x{extHeaderLen:X})");
            summary.AppendLine($"Actual FF size on disk   : 0x{_ffBytes.Length:X} bytes");

            return new Section
            {
                Title = "MW2 Extended Header",
                Data = _ffBytes,
                StartOffset = pos,
                Length = extHeaderLen,
                DumpStart = pos,
                DumpLength = Math.Min(extHeaderLen, 64),
                Fields = fields.ToString(),
                Summary = summary.ToString()
            };
        }

        private Section BuildCompressedDataSection(int start, bool known, bool chunked)
        {
            string title = !known ? "Stored data (layout unknown)" :
                chunked ? "Compressed data and interleaved metadata" : "Compressed Data";
            int len = _ffBytes.Length - start;
            var fields = new StringBuilder();
            if (known)
                fields.AppendLine($"First compressed data at 0x{start:X}.");
            else
                fields.AppendLine("The compressed stream offset could not be confirmed.");
            fields.AppendLine($"Stored length including framing: {len:N0} bytes (0x{len:X})");
            if (chunked) fields.AppendLine("MW2 chunk groups can include additional hash chunks.");
            if (_zoneBytes.Length > 0 && len > 0)
            {
                fields.AppendLine($"Current zone size: {_zoneBytes.Length:N0} bytes");
                fields.AppendLine($"Stored length / zone size: {(double)len / _zoneBytes.Length:P1}");
            }
            if (len >= 2) fields.AppendLine($"Last two bytes: {ToHex(_ffBytes, _ffBytes.Length - 2, 2)}");

            return new Section
            {
                Title = title, Data = _ffBytes, StartOffset = start, Length = len,
                DumpStart = start, DumpLength = Math.Min(len, 48),
                Fields = fields.ToString(), Summary = fields.ToString()
            };
        }

        private Section BuildZoneSummarySection(ZoneHeaderReport report)
        {
            var zone = _fastFile.OpenedFastFileZone;
            var sb = new StringBuilder();
            sb.AppendLine($"Zone size      : {_zoneBytes.Length:N0} bytes (0x{_zoneBytes.Length:X})");
            if (!report.HeaderBytes.IsEmpty)
                sb.AppendLine($"Declared assets: {zone.AssetCount:N0}");
            sb.AppendLine($"Pool records   : {zone.ZoneFileAssets?.ZoneAssetRecords?.Count ?? 0:N0}");
            sb.AppendLine($"Raw files read : {_rawFiles.Count}");
            sb.AppendLine($"Localized read : {_localized.Count}");
            sb.AppendLine();
            foreach (var field in report.Fields.Where(f => f.Name.StartsWith("BlockSize", StringComparison.Ordinal)))
                sb.AppendLine($"{field.DisplayName,-25} {field.Hex}  ({field.Value})");

            return new Section
            {
                Title = "Zone Summary",
                Data = _zoneBytes,
                StartOffset = 0,
                Length = _zoneBytes.Length,
                DumpStart = 0,
                DumpLength = 0,
                Fields = sb.ToString(),
                Summary = sb.ToString()
            };
        }

        private Section BuildZoneHeaderSection(ZoneHeaderReport report)
        {
            int hdrSize = report.HeaderBytes.Length;
            var fields = new StringBuilder();
            foreach (var f in report.Fields)
            {
                if (f.Severity == ZoneFieldSeverity.Section)
                {
                    fields.AppendLine();
                    fields.AppendLine(f.Name);
                    continue;
                }

                string marker = f.Severity switch
                {
                    ZoneFieldSeverity.Good => "[ OK ]",
                    ZoneFieldSeverity.Warning => "[WARN]",
                    ZoneFieldSeverity.Critical => "[CRIT]",
                    _ => "      "
                };
                fields.Append($"  {marker} {f.Offset,-5} {f.DisplayName,-25}: {f.Hex} ({f.Decimal})");
                if (!string.IsNullOrWhiteSpace(f.Status))
                    fields.Append($"  — {f.Status}");
                fields.AppendLine();
            }

            var summary = new StringBuilder();
            summary.AppendLine(report.Headline);
            summary.AppendLine();
            string banner = report.OverallSeverity switch
            {
                ZoneFieldSeverity.Good => "OK: ",
                ZoneFieldSeverity.Warning => "WARNING: ",
                ZoneFieldSeverity.Critical => "CRITICAL: ",
                _ => ""
            };
            summary.AppendLine(banner + report.Health);

            // List the fields that need attention so the right-hand pane is actionable.
            var flagged = report.Fields
                .Where(f => f.Severity == ZoneFieldSeverity.Warning || f.Severity == ZoneFieldSeverity.Critical)
                .ToList();
            if (flagged.Count > 0)
            {
                summary.AppendLine();
                summary.AppendLine("Issues:");
                foreach (var f in flagged)
                    summary.AppendLine($"  - {f.DisplayName}: {f.Status}");
            }

            return new Section
            {
                Title = "Zone Header",
                Data = _zoneBytes,
                StartOffset = 0,
                Length = hdrSize,
                DumpStart = 0,
                DumpLength = hdrSize,
                Fields = fields.ToString(),
                Summary = summary.ToString()
            };
        }

        private Section BuildAssetPoolSection(ZoneHeaderReport report)
        {
            var zone = _fastFile.OpenedFastFileZone;
            var table = report.Sections.FirstOrDefault(s => s.Name == "Asset table");
            int start = table?.Start ?? zone.AssetPoolStartOffset;
            int end = table?.End ?? zone.AssetPoolEndOffset;
            if (start < 0 || end <= start || end > _zoneBytes.Length)
                return new Section { Title = "Asset Pool", Data = _zoneBytes,
                    Fields = "No asset table range available.", Summary = $"Declared assets: {zone.AssetCount:N0}" };

            int len = end - start;
            var records = _catalog.Entries.Where(row => row.TypeId.HasValue).ToArray();
            var layouts = records.Select(row => row.Order).Distinct();
            int stride = zone.AssetLayout.RecordSize;
            int invalid = len / stride - records.Length;
            var fields = new StringBuilder();
            fields.AppendLine($"Asset pool range (inclusive): 0x{start:X} – 0x{end - 1:X}");
            if (!report.HeaderBytes.IsEmpty) fields.AppendLine($"Declared assets: {zone.AssetCount:N0}");
            fields.AppendLine($"Records read: {records.Length:N0} of {len / stride:N0}");
            if (invalid != 0 || len % stride != 0)
                fields.AppendLine($"Unrecognized records: {invalid:N0}. Extra bytes: {len % stride}.");
            fields.AppendLine($"Record order: {string.Join(", ", layouts)}  ·  {(_isPC ? "little" : "big")}-endian");
            string summary = fields.ToString();
            fields.AppendLine();
            fields.AppendLine("Type ID counts");
            foreach (var group in records.GroupBy(row => row.TypeId).OrderByDescending(g => g.Count()))
                fields.AppendLine($"  0x{group.Key:X2}  {group.First().TypeName,-18}  {group.Count():N0}");
            fields.AppendLine();
            fields.AppendLine(_catalog.FormatCoverage());

            return new Section
            {
                Title = "Asset Pool", Data = _zoneBytes, StartOffset = start, Length = len,
                DumpStart = start, DumpLength = Math.Min(len, 16 * stride),
                Fields = fields.ToString(), Summary = summary
            };
        }

        private int EntryEnd(int start, string type, int fallback, StringBuilder? fields = null)
        {
            if (!_byStart.TryGetValue((start, type), out var entry))
            {
                fields?.AppendLine("No verified pool association. Showing the individual reader's range.");
                return fallback;
            }
            fields?.AppendLine($"Pool record {entry.Index + 1} at 0x{entry.PoolOffset:X}  ·  {entry.Level}  ·  {(entry.Editable ? "Editable" : "Read-only")}");
            return entry.Body!.EndOffset;
        }

        private Section BuildRawFilesSummarySection()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Total raw files: {_rawFiles.Count}");
            sb.AppendLine();
            long totalBytes = _rawFiles.Sum(r => (long)r.MaxSize);
            sb.AppendLine($"Decoded size   : {totalBytes:N0} bytes (0x{totalBytes:X})");
            int firstOffset = _rawFiles.Count > 0 ? _rawFiles.Min(r => r.StartOfFileHeader) : 0;
            int lastEnd = _rawFiles.Count > 0 ? _rawFiles.Max(r => EntryEnd(r.StartOfFileHeader, "rawfile", r.RawFileEndPosition)) : 0;
            sb.AppendLine($"Span (inclusive): 0x{firstOffset:X} .. 0x{lastEnd - 1:X}");
            sb.AppendLine();
            sb.AppendLine("Largest files:");
            foreach (var rf in _rawFiles.OrderByDescending(r => r.MaxSize).Take(10))
                sb.AppendLine($"  {rf.MaxSize,10:N0}  {rf.FileName}");

            return new Section
            {
                Title = "Raw Files Summary",
                Data = _zoneBytes,
                StartOffset = firstOffset,
                Length = Math.Max(0, lastEnd - firstOffset),
                DumpStart = firstOffset,
                DumpLength = 0,
                Fields = sb.ToString(),
                Summary = sb.ToString()
            };
        }

        private Section BuildRawFileSection(RawFileNode rf)
        {
            var fields = new StringBuilder();
            int end = EntryEnd(rf.StartOfFileHeader, "rawfile", rf.RawFileEndPosition, fields);
            fields.AppendLine($"File             : {rf.FileName}");
            fields.AppendLine();
            fields.AppendLine("FILE ENTRY HEADER");
            fields.AppendLine($"  Location       : 0x{rf.StartOfFileHeader:X} - 0x{rf.EndOfFileHeader:X}");
            fields.AppendLine($"  Length         : {rf.EndOfFileHeader - rf.StartOfFileHeader + 1} bytes (0x{rf.EndOfFileHeader - rf.StartOfFileHeader + 1:X})");
            fields.AppendLine($"  Header size    : {rf.HeaderSize} bytes");
            fields.AppendLine();
            int stored = rf.IsCompressed ? rf.CompressedSize : rf.MaxSize;
            fields.AppendLine("FILE DATA");
            fields.AppendLine($"  Start          : 0x{rf.CodeStartPosition:X}");
            if (stored > 0) fields.AppendLine($"  Last data byte : 0x{rf.CodeStartPosition + stored - 1:X}");
            fields.AppendLine($"  Stored size    : {stored:N0} bytes");
            fields.AppendLine($"  Decoded size   : {rf.MaxSize:N0} bytes");

            var summary = new StringBuilder();
            summary.AppendLine($"Header starts at address: {rf.StartOfFileHeader} (0x{rf.StartOfFileHeader:X})");
            summary.AppendLine($"Header ends at address: {rf.EndOfFileHeader} (0x{rf.EndOfFileHeader:X})");
            summary.AppendLine($"Length of the header: {rf.EndOfFileHeader - rf.StartOfFileHeader + 1} (0x{rf.EndOfFileHeader - rf.StartOfFileHeader + 1:X})");
            summary.AppendLine($"Length of the name: {rf.FileName?.Length ?? 0} (0x{rf.FileName?.Length ?? 0:X})");
            summary.AppendLine($"Path: {rf.FileName}");
            summary.AppendLine($"Offset: {rf.CodeStartPosition} (0x{rf.CodeStartPosition:X})");
            summary.AppendLine($"Size: {rf.MaxSize} (0x{rf.MaxSize:X})");
            summary.AppendLine($"Stored size: {stored:N0} bytes");

            // Show header bytes + first slice of data
            int dumpStart = rf.StartOfFileHeader;
            int dumpLen = Math.Min(end - rf.StartOfFileHeader, 128);

            return new Section
            {
                Title = $"Raw File: {rf.FileName}",
                Data = _zoneBytes,
                StartOffset = rf.StartOfFileHeader,
                Length = end - rf.StartOfFileHeader,
                DumpStart = dumpStart,
                DumpLength = dumpLen,
                Fields = fields.ToString(),
                Summary = summary.ToString()
            };
        }

        private Section BuildLocalizedSummarySection()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Total localized entries: {_localized.Count}");
            int firstOffset = _localized.Count > 0 ? _localized.Min(l => l.StartOfFileHeader) : 0;
            int lastEnd = _localized.Count > 0 ? _localized.Max(l => EntryEnd(l.StartOfFileHeader, "localize", l.EndOfFileHeader)) : 0;
            sb.AppendLine($"Span (inclusive): 0x{firstOffset:X} .. 0x{lastEnd - 1:X}");
            return new Section
            {
                Title = "Localized Strings Summary",
                Data = _zoneBytes,
                StartOffset = firstOffset,
                Length = Math.Max(0, lastEnd - firstOffset),
                DumpStart = firstOffset,
                DumpLength = 0,
                Fields = sb.ToString(),
                Summary = sb.ToString()
            };
        }

        private Section BuildLocalizedEntrySection(LocalizedEntry entry)
        {
            var fields = new StringBuilder();
            int end = EntryEnd(entry.StartOfFileHeader, "localize", entry.EndOfFileHeader, fields);
            fields.AppendLine($"Key            : {entry.Key}");
            fields.AppendLine($"Localized text : {entry.DisplayText}");
            fields.AppendLine();
            fields.AppendLine($"Entry (inclusive): 0x{entry.StartOfFileHeader:X} - 0x{end - 1:X}");
            if (entry.KeyStartOffset > 0)
                fields.AppendLine($"Key offset     : 0x{entry.KeyStartOffset:X}");
            if (entry.SharedTextPointer is uint pointer)
                fields.AppendLine($"Shared text    : 0x{pointer:X8}" +
                    (entry.SharedTextOffset is int offset ? $" at zone offset 0x{offset:X}" : " (unresolved)"));

            var summary = new StringBuilder();
            summary.AppendLine($"Key: {entry.Key}");
            summary.AppendLine($"Length of value: {entry.TextBytes.Length} (0x{entry.TextBytes.Length:X})");
            summary.AppendLine($"Length of key  : {entry.KeyBytes.Length} (0x{entry.KeyBytes.Length:X})");
            summary.AppendLine($"Entry starts at: 0x{entry.StartOfFileHeader:X}");
            summary.AppendLine($"Last entry byte: 0x{end - 1:X}");

            int dumpStart = entry.StartOfFileHeader;
            int dumpLen = Math.Min(end - entry.StartOfFileHeader, 128);

            return new Section
            {
                Title = $"Localized: {entry.Key}",
                Data = _zoneBytes,
                StartOffset = entry.StartOfFileHeader,
                Length = end - entry.StartOfFileHeader,
                DumpStart = dumpStart,
                DumpLength = dumpLen,
                Fields = fields.ToString(),
                Summary = summary.ToString()
            };
        }

        // -----------------------------------------------------------------
        //  Rendering
        // -----------------------------------------------------------------

        private void RenderReport(Section section)
        {
            reportRichTextBox.SuspendLayout();
            reportRichTextBox.Clear();

            // Title banner
            AppendCentered(section.Title.ToUpperInvariant());
            if (section.Length > 0) AppendLine($"  Location (inclusive): 0x{section.StartOffset:X} - 0x{section.EndOffset:X}");
            AppendLine($"  Size: {section.Length:N0} bytes (0x{section.Length:X})");
            AppendLine();

            // Parsed fields
            if (!string.IsNullOrWhiteSpace(section.Fields))
            {
                AppendLine("FIELDS");
                AppendLine(new string('-', 60));
                AppendText(section.Fields);
                AppendLine();
            }

            // Hex/ASCII dump
            if (section.DumpLength > 0 && section.Data != null)
            {
                AppendLine("HEX / ASCII DUMP");
                AppendLine(new string('-', 60));
                AppendText(BuildHexDump(section.Data, section.DumpStart, section.DumpLength));

                int total = Math.Min(section.Length, section.Data.Length - section.StartOffset);
                if (section.DumpLength < total)
                    AppendLine($"\n  ... showing {section.DumpLength} of {total} bytes");
            }

            reportRichTextBox.SelectionStart = 0;
            reportRichTextBox.ScrollToCaret();
            reportRichTextBox.ResumeLayout();
        }

        private void RenderSummary(Section section)
        {
            summaryTextBox.Text = section.Summary ?? string.Empty;
        }

        private void AppendCentered(string text)
        {
            const int width = 70;
            int pad = Math.Max(0, (width - text.Length) / 2);
            reportRichTextBox.AppendText(new string(' ', pad) + text + Environment.NewLine);
            reportRichTextBox.AppendText(new string('=', width) + Environment.NewLine + Environment.NewLine);
        }

        private void AppendLine(string text = "")
        {
            reportRichTextBox.AppendText(text + Environment.NewLine);
        }

        private void AppendText(string text)
        {
            reportRichTextBox.AppendText(text);
        }

        // -----------------------------------------------------------------
        //  Helpers
        // -----------------------------------------------------------------

        private static string BuildHexDump(byte[] data, int start, int length)
        {
            if (data == null || start < 0 || start >= data.Length)
                return string.Empty;

            length = Math.Min(length, data.Length - start);
            var sb = new StringBuilder();

            // Header
            sb.AppendLine("  Offset(h)   00 01 02 03 04 05 06 07  08 09 0A 0B 0C 0D 0E 0F   ASCII");
            sb.AppendLine();

            for (int i = 0; i < length; i += 16)
            {
                int rowOffset = start + i;
                int rowLen = Math.Min(16, length - i);

                sb.Append($"  {rowOffset:X8}    ");

                // Hex bytes
                for (int j = 0; j < 16; j++)
                {
                    if (j == 8) sb.Append(' ');
                    if (j < rowLen)
                        sb.Append($"{data[rowOffset + j]:X2} ");
                    else
                        sb.Append("   ");
                }

                sb.Append("  ");

                // ASCII
                for (int j = 0; j < rowLen; j++)
                {
                    byte b = data[rowOffset + j];
                    sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private static string ToHex(byte[] data, int offset, int length)
        {
            if (data == null || offset + length > data.Length) return "(out of range)";
            var sb = new StringBuilder(length * 3);
            for (int i = 0; i < length; i++)
                sb.Append(data[offset + i].ToString("X2") + (i < length - 1 ? " " : ""));
            return sb.ToString();
        }

        private static uint ReadU32BE(byte[] data, int offset)
        {
            return (uint)((data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3]);
        }

        private static uint ReadU32LE(byte[] data, int offset)
        {
            return (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));
        }

        private static string DecodeRegion(uint region)
        {
            return region switch
            {
                0x01 => "English",
                0x02 => "French",
                0x03 => "German",
                0x04 => "Italian",
                0x05 => "Spanish",
                0x06 => "British",
                0x07 => "Russian",
                0x08 => "Polish",
                0x09 => "Korean",
                0x0A => "Taiwanese",
                0x0B => "Japanese",
                0x0C => "Chinese",
                0x0D => "Thai",
                0x0E => "Leet",
                0x0F => "Czech",
                _ => "Unknown"
            };
        }

        /// <summary>
        /// Represents a logical section of the file for the report view.
        /// </summary>
        private class Section
        {
            public string Title { get; set; } = "";
            public byte[] Data { get; set; } = [];
            public int StartOffset { get; set; }
            public int Length { get; set; }
            public int DumpStart { get; set; }
            public int DumpLength { get; set; }
            public string Fields { get; set; } = "";
            public string Summary { get; set; } = "";

            public int EndOffset => Length > 0 ? StartOffset + Length - 1 : StartOffset;
        }
    }
}
