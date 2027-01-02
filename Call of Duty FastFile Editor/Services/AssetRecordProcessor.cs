using Call_of_Duty_FastFile_Editor.GameDefinitions;
using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.ZoneParsers;
using CoD5AssetTypePS3 = FastFileLib.GameDefinitions.CoD5AssetTypePS3;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Call_of_Duty_FastFile_Editor.Services
{
    public static partial class AssetRecordProcessor
    {
        internal static int GetAssetTypeValue(FastFile fastFile, ZoneAssetRecord record)
        {
            if (fastFile.IsCod4File && fastFile.IsPC)
                return (int)record.AssetType_COD4_PC;
            // CoD4 Wii uses the Xbox 360 enum (rawfile=0x20 etc), verified against retail
            // Reflex zones. Asymmetric vs CoD5 Wii (which uses the PC enum) — IW and
            // Treyarch made different enum-cleanup choices for the Wii port.
            if (fastFile.IsCod4File && (fastFile.IsXbox360 || fastFile.IsWii))
                return (int)record.AssetType_COD4_Xbox360;
            if (fastFile.IsCod4File)
                return (int)record.AssetType_COD4;
            // Wii uses the PC enum (no shader asset slots), so the type byte is stored in
            // AssetType_COD5_PC even though the file is big-endian.
            if (fastFile.IsCod5File && (fastFile.IsPC || fastFile.IsWii))
                return (int)record.AssetType_COD5_PC;
            if (fastFile.IsCod5File && fastFile.IsXbox360)
                return (int)record.AssetType_COD5_Xbox360;
            if (fastFile.IsCod5File)
                return (int)record.AssetType_COD5;
            if (fastFile.IsMW2File && fastFile.IsPC)
                return (int)record.AssetType_MW2_PC;
            if (fastFile.IsMW2File && fastFile.IsXbox360)
                return (int)record.AssetType_MW2_Xbox360;
            if (fastFile.IsMW2File)
                return (int)record.AssetType_MW2;
            if (fastFile.IsMW3File)
                return (int)record.AssetType_MW3;
            if (fastFile.IsGhostsFile)
                return (int)record.AssetType_Ghosts;
            return 0;
        }

        // Bodies must come from the same table and exact pool slots used by the report and hex view.
        public static AssetRecordCollection ProcessAssetRecords(FastFile file, List<ZoneAssetRecord> records)
        {
            var zone = file.OpenedFastFileZone;
            if (file is { IsCod5File: true, IsXbox360: false, IsPC: false, IsWii: false })
                return ReadWaWPs3Assets(zone.Data, records);

            var result = new AssetRecordCollection { UpdatedRecords = records };
            if (file.IsMW3File)
            {
                try
                {
                    var patch = new FastFileLib.Mw3Ps3RawFiles(zone.Data);
                    result.Mw3Patch = patch;
                    result.Catalog = patch.Catalog;
                    result.RawFileNodes = patch.Locations.Select(RawFileParser.ToRawFileNode).ToList();
                }
                catch (Exception ex) when (ex is InvalidDataException or System.Text.DecoderFallbackException)
                {
                    // An unsupported body does not invalidate the independently parsed asset table.
                    result.Catalog = FastFileLib.ZoneAssetCatalog.Read(zone.Data, zone.AssetPoolStartOffset,
                        records.Count, file.GameVersionEnum);
                    result.Mw3ReadError = ex.Message;
                }
                return result;
            }
            if (records.Count == 0 || records.Count != zone.AssetCount)
                return result;

            FastFileLib.Iw4.Iw4ZoneReadResult? walk = null;
            if (file.IsMW2File && !file.IsXbox360 && !file.IsPC &&
                !FastFileLib.ZoneAssetCatalog.HasExtendedMw2Header(zone.Data, zone.AssetPoolStartOffset, records.Count, false))
            {
                walk = new FastFileLib.Iw4.Iw4ZoneReader(zone.Data).Read();
                if (!file.IsFromZoneFile && walk.ReachedPayloadEnd &&
                    FastFileLib.Iw4.Iw4ImageStreams.AttachFile(walk, file.FfFilePath) is { } error)
                    System.Diagnostics.Debug.WriteLine($"MW2 image stream table unavailable: {error}");
            }

            List<FastFileLib.WaWAssetRange>? previews = file.IsCod5File && (file.IsWii || file.IsPC) ? [] : null;
            FastFileLib.WaWStringReferences? xbox = null;
            result.Catalog = file.IsCod5File && file.IsXbox360
                ? FastFileLib.ZoneAssetCatalog.ReadWaWXbox360(zone.Data, zone.AssetPoolStartOffset, records.Count, out xbox, collectDependencies: true)
                : FastFileLib.ZoneAssetCatalog.FromTable(zone.Data, zone.AssetPoolStartOffset,
                    records.Count, file.GameVersionEnum, file.IsXbox360, file.IsPC, file.IsWii, walk, previews,
                    collectDependencies: file.IsCod5File);
            result.WaWDependencies = result.Catalog.Dependencies;
            if (previews != null)
            {
                result.WaWAssetRanges = previews;
                foreach (var range in previews)
                {
                    if (range.TechniqueSet is { } set)
                        result.TechSets.Add(CoD5GameDefinition.CreateTechSetAsset(zone.Data, set));
                    AddMaterials(result, range);
                    foreach (var image in range.Images ?? [])
                        result.Images.Add(ReadWaWImage(zone.Data, range, image));
                }
            }
            if (xbox != null)
            {
                result.WaWAssetRanges = xbox.AssetRanges;
                result.WaWVerifiedEndOffset = xbox.VerifiedEndOffset;
                result.WaWVerifiedEndBlockOffset = xbox.VerifiedEndBlockOffset;
                foreach (var range in xbox.AssetRanges)
                {
                    AddMaterials(result, range);
                    if (range.MatchesType(CoD5AssetTypePS3.techset) && range.Name is { Length: > 1 } name && name[0] == ',')
                        result.TechSets.Add(new TechSetAsset
                        {
                            Name = name, ReferencedName = name[1..], NativePlatform = FastFileLib.Platform.Xbox360,
                            StartOffset = range.StartOffset, EndOffset = range.EndOffset, Techniques = []
                        });
                }
            }
            foreach (var range in result.WaWAssetRanges)
                if (range.WeaponPreview != null)
                    result.Weapons.Add(ReadWaWWeapon(zone.Data, range));
            if (file.IsGhostsFile)
            {
                result.RawFileNodes = GhostsAssetWalker.ReadFiles(zone.Data, result.Catalog);
                return result;
            }
            result.RawFileNodes = FastFileLib.RawFileScanner.ReadVerified(zone.Data, result.Catalog,
                file.GameVersionEnum, file.IsPC, includeFooter: false).Select(RawFileParser.ToRawFileNode).ToList();
            if (walk != null)
                Iw4AssetBridge.Populate(zone, walk, result);

            foreach (var entry in result.Catalog.Entries)
            {
                if (entry.Body is not { Verified: true } body) continue;
                var record = records[entry.Index];
                if (record.AssetPoolRecordOffset != entry.PoolOffset)
                    throw new InvalidDataException($"Asset table changed at record #{entry.Index + 1}.");

                if (body.Iw4Preview is { } preview)
                {
                    result.Iw4Previews.Add(entry.PoolOffset, preview);
                    AddMaterials(result, preview);
                }
                record.Name = body.Name ?? string.Empty;
                record.HeaderStartOffset = body.StartOffset;
                record.AssetRecordEndOffset = body.EndOffset;
                record.Size = body.EndOffset - body.StartOffset;
                record.AdditionalData = entry.Detail;
                if (walk == null && file.IsMW2File && !file.IsPC && !file.IsXbox360 && entry.TypeName == "stringtable" &&
                    FastFileLib.Mw2Ps3DataEditor.InlineTable(zone.Data, body.StartOffset, out int end) is { } iw4Table &&
                    end == body.EndOffset)
                    result.StringTables.Add(Iw4AssetBridge.ToStringTable(iw4Table));
                if ((file.IsCod5File || file.IsCod4File && !file.IsXbox360 && !file.IsPC && !file.IsWii) &&
                    entry.TypeName == "stringtable" &&
                    FastFileLib.WaWStringTableReader.TryRead(zone.Data, body.StartOffset, file.IsPC, out var table) &&
                    table.EndOffset == body.EndOffset)
                {
                    var resolved = result.Catalog.ResolvedTables.GetValueOrDefault(entry.PoolOffset);
                    var model = StringTable.FromWaW(resolved ?? table);
                    model.WaWPool = entry.PoolOffset;
                    model.FixedCellSize = !file.IsXbox360 && resolved == null;
                    result.StringTables.Add(model);
                }
                if (walk == null && entry.TypeName == "localize" && body.Full)
                {
                    var localized = body.LocalizedText is { } text
                        ? new LocalizedEntry
                        {
                            Key = body.Name!,
                            TextBytes = zone.Data.AsSpan(text.TextOffset, text.TextLength).ToArray(),
                            StartOfFileHeader = body.StartOffset, EndOfFileHeader = body.EndOffset,
                            KeyStartOffset = text.KeyOffset, SharedTextPointer = text.TextPointer,
                            SharedTextOffset = text.TextPointer.HasValue ? text.TextOffset : null,
                            IsSharedTextSource = text.IsShared && !text.TextPointer.HasValue
                        }
                        : CoD5GameDefinition.TryParseLocalizeAtOffset(zone.Data, body.StartOffset, body.EndOffset).entry;
                    if (localized != null)
                    {
                        localized.StartOfFileData = body.StartOffset + zone.AssetLayout.PointerSize * 2;
                        localized.EndOfFileData = body.EndOffset;
                        localized.LayoutReadOnly = zone.AssetLayout.IsMw2Pc64 || file.IsCod5File && !entry.Editable && body.LocalizedText?.IsShared != true;
                        localized.AdditionalData = entry.Detail;
                        result.LocalizedEntries.Add(localized);
                        record.Content = localized.DisplayText;
                    }
                }
                records[entry.Index] = record;
            }
            if (xbox != null)
                ApplyVerifiedWaWMenus(zone.Data, xbox, result, records);
            else if (result.Catalog.MenuReferences is { } menus)
                ApplyVerifiedWaWMenus(zone.Data, menus, result, records, file.IsPC, file.IsWii);
            if (file.IsCod5File && file.IsXbox360)
                ResolveWaWSharedText(zone.Data, true, result, records, xbox);
            return result;
        }

        private static void ResolveWaWSharedText(byte[] zoneData, bool isXbox360, AssetRecordCollection result,
            List<ZoneAssetRecord> records, FastFileLib.WaWStringReferences? references = null)
        {
            var tables = result.StringTables.Select(table => table.WaWTable!).ToArray();
            bool hasSharedLocalize = result.LocalizedEntries.Any(entry => entry.SharedTextPointer.HasValue);
            if (!hasSharedLocalize && !(isXbox360 && tables.Length != 0) && !tables.Any(table => table.Cells.Any(cell => cell.IsUnresolved)))
                return;

            int lastLocalizeOffset = hasSharedLocalize ? result.LocalizedEntries.Max(entry => entry.StartOfFileHeader) : -1;
            var resolver = references ?? FastFileLib.WaWStringReferences.Create(zoneData, isXbox360, tables, lastLocalizeOffset);
            var sharedOffsets = new HashSet<int>();
            var resolvedEntries = new Dictionary<int, LocalizedEntry>();
            foreach (var entry in result.LocalizedEntries)
            {
                if (entry.SharedTextPointer is not uint pointer || !resolver.TryResolve(pointer, out int offset, out var bytes))
                    continue;

                entry.SharedTextOffset = offset;
                entry.TextBytes = bytes.ToArray();
                sharedOffsets.Add(offset);
                resolvedEntries.TryAdd(entry.StartOfFileHeader, entry);
            }

            var resolvedTables = resolver.ResolveTables(tables);
            for (int i = 0; i < resolvedTables.Count; i++)
            {
                result.StringTables[i].WaWTable = resolvedTables[i];
                foreach (var cell in resolvedTables[i].Cells)
                {
                    if (cell.Pointer != uint.MaxValue && cell.StringOffset is int offset)
                        sharedOffsets.Add(offset);
                }
            }

            foreach (var entry in result.LocalizedEntries)
            {
                int inlineTextOffset = entry.StartOfFileHeader + 8;
                entry.IsSharedTextSource = entry.KeyStartOffset > inlineTextOffset && sharedOffsets.Contains(inlineTextOffset);
            }

            int localizeId = FastFileLib.FastFileConstants.GetLocalizeAssetType(FastFileLib.GameVersion.WaW, isXbox360, isPC: false);
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                int type = isXbox360 ? (int)record.AssetType_COD5_Xbox360 : (int)record.AssetType_COD5;
                if (type == localizeId && resolvedEntries.TryGetValue(record.HeaderStartOffset, out var entry))
                {
                    record.Content = entry.LocalizedText;
                    records[i] = record;
                }
            }
        }

        private static void ApplyVerifiedWaWRawFiles(byte[] zoneData, FastFileLib.WaWStringReferences references,
            AssetRecordCollection result, List<ZoneAssetRecord> records)
        {
            var verified = FastFileLib.RawFileScanner.ReadVerified(zoneData, result.Catalog, FastFileLib.GameVersion.WaW, false, includeFooter: false)
                .Select(RawFileParser.ToRawFileNode).ToDictionary(node => node.StartOfFileHeader);
            for (int i = 0; i < references.AssetRanges.Count && i < records.Count; i++)
            {
                var range = references.AssetRanges[i];
                var record = records[i];
                if (record.AssetPoolRecordOffset != range.PoolOffset ||
                    !verified.TryGetValue(range.StartOffset, out var node))
                    continue;
                node.AdditionalData = "Structure-based (COD5)";
                node.UpdateAssetRecord(ref record);
                records[i] = record;
            }

            result.RawFileNodes = verified.Values.OrderBy(node => node.StartOfFileHeader).ToList();
        }

        private static void ApplyVerifiedWaWMenus(byte[] zoneData, FastFileLib.WaWStringReferences resolver,
            AssetRecordCollection result, List<ZoneAssetRecord> records, bool pc = false, bool wii = false)
        {
            var menus = new List<MenuList>();
            var modelsByOffset = new Dictionary<int, MenuDef>();
            var reader = new Cod5MenuDeserializer(zoneData, 0, isBigEndian: !pc, isPC: pc, isWii: wii);
            var ranges = pc || wii ? result.WaWAssetRanges : resolver.AssetRanges;
            var indexes = result.Catalog.Entries.ToDictionary(e => e.PoolOffset, e => e.Index);
            foreach (var range in ranges)
            {
                if (range.MenuList == null || !indexes.TryGetValue(range.PoolOffset, out int i) ||
                    i >= records.Count || result.Catalog.Entries[i].TypeId != range.TypeId)
                    continue;
                var record = records[i];
                if (record.AssetPoolRecordOffset != range.PoolOffset) continue;

                var list = ReadWaWMenuList(range, resolver, reader, modelsByOffset);
                menus.Add(list);
                list.UpdateAssetRecord(ref record);
                record.Size = range.EndOffset - range.StartOffset;
                records[i] = record;
            }

            result.MenuLists = menus;
        }

        private static MenuList ReadWaWMenuList(FastFileLib.WaWAssetRange range,
            FastFileLib.WaWStringReferences resolver, Cod5MenuDeserializer reader, Dictionary<int, MenuDef> modelsByOffset)
        {
            var source = range.MenuList!;
            bool standalone = range.TypeId == (uint)CoD5AssetTypePS3.menu;
            var list = new MenuList
            {
                Name = range.Name ?? (standalone ? "Unnamed menu" : "Unnamed menu file"),
                MenuCount = source.DeclaredCount,
                HasVerifiedRanges = true,
                StartOfFileHeader = range.StartOffset,
                EndOfFileHeader = source.HeaderEndOffset,
                DataStartOffset = source.HeaderEndOffset,
                DataEndOffset = range.EndOffset,
                AdditionalData = "Structure-based (COD5)"
            };
            foreach (var slot in source.Slots)
            {
                if (slot.Menu is not { } menu)
                    continue;
                if (!modelsByOffset.TryGetValue(menu.StartOffset, out var model))
                {
                    model = reader.ReadVerifiedMenu(menu, resolver);
                    modelsByOffset.Add(menu.StartOffset, model);
                }
                list.Menus.Add(model);
            }
            return list;
        }

        private static void ApplyVerifiedWaWLocalize(byte[] zoneData, FastFileLib.WaWStringReferences resolver,
            AssetRecordCollection result, List<ZoneAssetRecord> records)
        {
            if (resolver.AssetRanges.Count == 0 || records.Count == 0 ||
                resolver.AssetRanges[0].PoolOffset != records[0].AssetPoolRecordOffset)
                return;

            var entries = new List<LocalizedEntry>();
            for (int i = 0; i < resolver.AssetRanges.Count && i < records.Count; i++)
            {
                var range = resolver.AssetRanges[i];
                var record = records[i];
                if (range.TypeId != (uint)CoD5AssetTypePS3.localize ||
                    record.AssetType_COD5 != CoD5AssetTypePS3.localize || record.AssetPoolRecordOffset != range.PoolOffset)
                    continue;
                var (entry, _) = CoD5GameDefinition.TryParseLocalizeAtOffset(zoneData, range.StartOffset, range.EndOffset);
                if (entry == null)
                    continue;

                entry.AdditionalData = "Structure-based (COD5)";
                entries.Add(entry);
                entry.UpdateAssetRecord(ref record);
                record.HeaderStartOffset = range.StartOffset;
                record.Content = entry.DisplayText;
                record.AdditionalData = entry.AdditionalData;
                records[i] = record;
            }

            result.LocalizedEntries = entries;
        }

    }
}
