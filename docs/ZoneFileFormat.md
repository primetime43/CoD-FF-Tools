# Zone File Format Documentation

This document describes the zone file format for Call of Duty FastFiles (CoD4, WaW, MW2) based on reverse engineering and testing.

## Overview

A zone file is the decompressed content of a FastFile (.ff). Zone offsets below are byte offsets from the start of the decompressed zone.

**File → Open Zone File** and **Tools → Compress Zone to FastFile** share a game and platform picker. The editor uses the header and file length to suggest the original format. Confirm both fields before proceeding. For example, CoD4 console zones share a layout, so the picker defaults to PS3 even for some Xbox 360 files. Selecting a platform specifies how to interpret the existing bytes. It does not convert the assets. Compression writes a staged FastFile and verifies its decompressed bytes against the input zone before replacing the destination.

## MW3 PS3 patch zones

These observations come from BLUS30838 update 1.21. The signed `IWff0100` version 0x70 patches have a big-endian stream count at byte 25 and `IWffS100` at 37 + 20 × count. At 128 KiB past that marker, each big-endian 16-bit size precedes a raw DEFLATE block expanding to 64 KiB.

The first big-endian word excludes the 40-byte header and trailing block padding. Script string and asset lists start at offsets 40 and 48. The UI patches contain type 0x19 slots with stored block-4 references. These remain pool records only. A leading compiled script (0x26) has a 24-byte header, a terminated name, compressed data and bytecode. Inline raw files (0x25) use the IW4 console 16-byte header, a terminated ASCII name and zlib data.

The editor checks leading script and raw file boundaries. For mixed zones, identification after other asset types relies on name and zlib framing, inline fields, decoded lengths and matching the pool count. The Raw Files tree shows these text candidates separately. The Asset Pool only associates a name and byte range with a slot when the leading walk confirms it. Only use offline copies. Saving updates decoded lengths and zero-pads shorter compressed streams within their original slots. Recompression can exceed the slot even for a small change. Reopen the original patch to recover its exact compressed bytes. No pool changes, relocation or retail signing are supported.

## Block-Framed FastFiles

This layout describes the standard unsigned CoD4 and WaW PS3 block stream. See the [PC](PC_WaW_FastFile_Format.md) and [Wii](Wii_WaW_FastFile_Format.md) notes for their single-stream containers and the [MW2 PS3 reference](MW2_PS3_FastFile_Format.md) for its extended header.

```
[8 bytes]  Magic: "IWffu100"
[4 bytes]  Version (big-endian):
           - CoD4: 0x00000001
           - WaW:  0x00000183
[N bytes]  Compressed blocks (each block: 2-byte length + compressed data)
[2 bytes]  End marker: 0x00 0x01
```

Each block stores a big-endian length followed by that many bytes. The tool writes zlib data with the first two header bytes removed and the Adler-32 trailer retained.
```
0x0001                      End of stream
0x0000 with ≥64 KiB left    Copy the next 64 KiB verbatim (observed in WaW PS3 UI files)
0x0000 with <64 KiB left    Accepted as end of stream by the reader
Other value N               Read and inflate the next N bytes
```

### WaW Xbox 360 TU7 Update FastFiles

Unsigned single-player TU7 update files use `IWffu100`, the big-endian version `0x00000183`, and one zlib stream starting at `0x0C`. The zlib trailer ends the file. The editor and CLI recognize `playlists.info` as a rawfile. The editor preserves the framing on save, and `ffcli compress <zone> <output.ff> --game waw --platform xbox360 --original <update.ff>` reuses it from an original file.

## Zone File Structure

This example uses a 52-byte header and rawfile/localize asset bodies. Retail zones can contain other asset types in table order.

```
[52 bytes]   Zone Header
[N bytes]    Script String Pointer Table and Inline Strings (when present)
[N bytes]    Asset Table (8 bytes per entry)
[N bytes]    Raw Files Section
[N bytes]    Localized Strings Section (optional)
[N bytes]    Footer Section
[N bytes]    Padding (to 64KB boundary)
```

<a id="zone-header-52-bytes"></a>

## Zone header layouts

The **Zone Header** tab and `ffcli zoneheader` read the decompressed zone. Each four-byte field is little-endian on PC and big-endian on the supported consoles. The header contains an **XFile** allocation table followed by a 16-byte **XAssetList**. The number of memory blocks determines where the asset list begins.

| Layout | Platforms | Memory blocks | Script string count | Asset count |
|---|---|---|---|---|
| 48 bytes | MW2 Xbox 360 | 0–5 | `0x20` | `0x28` |
| 52 bytes | CoD4 and WaW on PS3, Xbox 360 and PC, plus MW2 PS3 | 0–6 | `0x24` | `0x2C` |
| 56 bytes | CoD4 and WaW on Wii, plus MW2 PC | 0–7 | `0x28` | `0x30` |

For the sampled MW2 PS3 zones, the exclusive payload end is `0x24 + XFile.Size`. The 16-byte asset list is part of that size. The seven block sizes vary with content. The [block 4 pool](IW4_Zone_Read_Path.md#block-4-and-shared-assets) starts after the script table and its strings, aligned to four bytes in memory. For a complete walk, the inspector compares block 1 at +0x0C against the [PHYSICAL allocation estimate](IW4_Zone_Read_Path.md#physical-allocations-and-xmodel-previews). The [IW4 walk](IW4_Zone_Read_Path.md#mw2-ps3-coverage-and-limits) checks the payload boundary separately from zero padding and reports where an unsupported asset interrupts parsing. An unset size in a table-only buffer cannot establish a verified payload end. MW2 PS3 uses [80-byte image roots](IW4_Zone_Read_Path.md#ps3-images-and-streaming-metadata) with up to four streaming entries. A streaming byte count alone consumes no pixel data from the zone. The [shared geometry preview](IW4_Zone_Read_Path.md#shared-xmodel-geometry-in-large) uses allocation order to infer some block 4 buffers. These links are read-only. The legacy ZoneBuilder layout has separate size and raw file conventions.
**Show raw values** switches between readable values and the exact unsigned decimal and hexadecimal words. Hover over a cell for both representations. **Copy report** includes the offsets, values, explanations and check results. The CLI JSON keeps the historical field names as keys in `name` and provides the layout-specific `label` and formatted `value`.

**Zone Header → View hex** and **View → Zone Hex View** share one read-only window for the full decompressed zone. Switch between **Structure** and **Assets** without losing your byte selection. Double-click a field on the Zone Header tab to jump straight to its four bytes. In **Structure**, select a header field or a whole section to highlight its bytes in both hex and ASCII.

Offsets start at zero in the decompressed zone. Use **Ctrl+G** to jump to a hexadecimal offset. Click a byte to inspect it, drag in either column to select a range, or hold Shift while using the arrow keys. **Copy selected bytes** copies hex in stored order, which differs from the decoded hexadecimal number on little-endian files. With the byte grid focused, **Ctrl+Shift+C** copies hex and **Ctrl+C** copies the visible ASCII representation.

The first three outlines cover the size fields, memory block declarations and asset list header. Block allocations describe memory requirements and do not give file offsets. On WaW consoles the viewer also separates script pointers, script strings and the asset table when the table reader locates them. On WaW PS3 a complete asset walk and matching stream boundaries allow separate outlines for asset data, delayed image streams and trailing bytes. Other bytes remain grouped as **Zone data**. For truncated or unsupported headers, the View menu still opens the raw bytes as a single section.

**View → File Report** shows inclusive byte ranges. FastFile offsets refer to the stored file, while zone offsets refer to the decompressed buffer. MW2 PC has a 9-byte preamble after the outer header. MW2 consoles use 25 bytes plus 20 per entry. Signed MW2 files with an `IWffs100` header have two initial 8 KiB chunks before compressed data. Subsequent hash chunks remain part of the stored span. Compressed IW4 raw files occupy exactly their compressed length, while uncompressed IW4 buffers include a trailing null.

In **Assets**, filter by name, type or offset. Use **Table record** to select the eight-byte pool entry and **Asset data** to return to the associated body. The End column is exclusive, so size equals end minus start. The inspector also shows the inclusive range for comparison with the report. WaW PS3 selections use the verified pool offset and type. **Asset data** is disabled for pool-only rows. Legacy candidate headers do not establish the end of the asset body.

On WaW PS3, the tab uses the [structural validator](#offline-fastfile-validation) during the asset read. It compares each allocation with the space required by this file. A partial read leaves unverified blocks marked as partial. Other layouts show declared sizes without assuming a single patch's memory requirements apply to every file. Header checks do not cover script compilation or external dependencies.

### WaW PS3 XFile structure (bytes 0x00–0x23)

The block names below describe what the WaW PS3 loader puts in each stream. The same offsets can serve different purposes on other platforms.

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0x00 | 4 | ZoneSize | Bytes after the 36-byte XFile header, including the 16-byte XAssetList. The declared end is `0x24 + ZoneSize`. The reader recognizes zero padding up to the next 64 KiB boundary and reports other trailing bytes separately. |
| 0x04 | 4 | ExternalSize | External resource allocation |
| 0x08 | 4 | Block 0 | Peak temporary storage for headers and nested reads |
| 0x0C | 4 | Block 1 | Runtime allocations |
| 0x10 | 4 | Block 2 | First delayed image stream |
| 0x14 | 4 | Block 3 | Second delayed image stream |
| 0x18 | 4 | Block 4 | Asset table, strings, arrays and pointer slots |
| 0x1C | 4 | Block 5 | Immediate image data |
| 0x20 | 4 | Block 6 | Buffers and images, including streamed model vertices and audio |

### XAssetList Structure (Bytes 0x24-0x33)

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0x24 | 4 | ScriptStringCount | Number of script-string pointer slots, including null slots |
| 0x28 | 4 | ScriptStringsPtr | `0xFFFFFFFF` for an inline list. Zero is accepted for an empty list. |
| 0x2C | 4 | AssetCount | Number of 8-byte asset records |
| 0x30 | 4 | AssetsPtr | `0xFFFFFFFF` for an inline table. Zero is accepted for an empty table. |

### WaW PS3 and Xbox 360 Asset Scan

Both platforms use the 52-byte header above. Counts, pointer words and asset type IDs are unsigned 32-bit big-endian values.

| Region | Start offset | How to read it |
|--------|--------------|----------------|
| Script-string pointer table | `0x34` | Read `ScriptStringCount` words. A `0x00000000` slot consumes no string bytes. A `0xFFFFFFFF` slot consumes one inline string. |
| Inline string data | `0x34 + 4 × ScriptStringCount` | Visit the slots in order. For each inline string, advance through its terminating `00`. An empty string consumes one byte. |
| Asset table | Immediately after the inline string data | Read `AssetCount` records with no alignment padding. Within each record, `+0x00` is the type ID and `+0x04` is `0xFFFFFFFF`. |
| First byte after the table | `AssetTableStart + 8 × AssetCount` | This is the start of the serialized asset data. |

The [inline reader](../FastFileLib/WaWZoneAssetList.cs) reserves room for the full asset table before reading strings. It accepts up to 16,384 string slots, 4,096 bytes per inline string including the terminator, and 100,000 asset records. Unsupported pointer values, missing terminators, truncated tables and out-of-range type IDs fail validation.

For WaW PS3 and Xbox 360, the editor and `ffcli report --asset-ranges` walk asset bodies from the end of that table in declared order. The editor populates asset viewers from verified ranges. At an unsupported or malformed body, the Asset Pool shows where verification stopped and lists subsequent records by their declared types. A full walk also reports when the resulting block 4 cursor differs from the header. For WaW Xbox 360 and PC, **Zone Header** and `ffcli zoneheader` report the verified payload boundary and block 4 size when the native reader confirms them. The Wii check also requires block 7. Other memory allocations on these platforms remain declared values.

The editor's Tags view shows the zero-based slot index for each validated WaW script string. A null slot has no string offset. An empty inline string shows its terminator's offset.

For unsigned PS3-to-Xbox 360 and Xbox 360-to-PS3 conversion, the converter validates the full inline table before remapping IDs and preserves the script-string bytes. It reports the record index and offset when an asset requires a target-platform body, including PS3 vertex shaders and the platform-specific material, pixel shader, techset, image, loaded sound and graphics map layouts.

#### Worked example

With `ScriptStringCount = 3` and `AssetCount = 2`, the string data starts at `0x34 + 3 × 4 = 0x40`.

| Zone offset | Bytes or record | Result |
|-------------|-----------------|--------|
| `0x34`, `0x38`, `0x3C` | `00000000`, `FFFFFFFF`, `FFFFFFFF` | Null slot, then two inline strings |
| `0x40`–`0x41` | `61 00` | `a` plus terminator |
| `0x42` | `00` | Empty string |
| `0x43`–`0x4A` | Type `0x08`, then `FFFFFFFF` | `vertexshader` on PS3, `techset` on Xbox 360 |
| `0x4B`–`0x52` | Rawfile type, then `FFFFFFFF` | `0x22` on PS3, `0x21` on Xbox 360 |
| `0x53` | First byte after the table | Exclusive end of the reported asset range |

### WaW dependency graph

Open **Inspect → Graph** to see the assets referenced outside the current FastFile. The editor checks the active file first and includes compatible files from the open project. Use **Add FastFiles** or **Scan Folder** to check more files from the same platform. Select a node to narrow the list and filter by asset name, type, source or provider. Hover over a row for source details and matching paths. Double-click the row to clear the pool filters and select the originating record in **Asset Pool**. In the pool, select a record and click **References** to see its external links. You can also enter the displayed pool number, such as `#12`, in the graph filter. Press Escape in the filter to clear it.

[WaWAssetDependencies](../FastFileLib/WaWAssetDependencies.cs) uses each platform's pool IDs and byte order. For example, the technique set ID is `0x09` on PS3, `0x08` on Xbox 360 and `0x07` on PC and Wii. The graph converts these to a common type name for comparison and keeps the original pool index and zone offset. Xbox 360, PC and Wii require a complete walk with matching allocation and payload boundaries. The PS3 graph can show a verified prefix and flags partial coverage.

A leading comma on an asset reference names a dependency. Some fields, such as a weapon's animation names, are lookups even without a comma. The readers follow supported inline and packed fields, including nested materials, images, effects, sounds and menus. Repeated uses of one type and name in the same source record count once. A local definition removes the target from the external list. Other files match by type and case-insensitive name. Multiple files can provide a target. **Unresolved** means no matching definition has been read from the files checked. The graph cannot establish load order, runtime script choices or dependencies in fields the reader does not decode.

### Memory Block Defaults Used by ZoneBuilder

| Game | BlockSizeTemp (0x08) | BlockSizeVertex (0x20) |
|------|----------------------|------------------------|
| CoD4 | 0x00000F70 | 0x00000000 |
| WaW PS3 | 0x000010B0 | 0x0005F8F0 |
| WaW Xbox 360 | 0x00000A90 | 0x00000000 |
| MW2 | 0x000003B4 | 0x00001000 |

### Size Fields Written by ZoneBuilder

```
ZoneSize = AssetTableSize + RawFilesSize + LocalizedSize + FooterSize
BlockSizeLarge = RawFilesSize + LocalizedSize
```

## Asset Table

Each asset entry is 8 bytes:
```
[3 bytes]  Padding: 0x00 0x00 0x00
[1 byte]   Asset Type ID
[4 bytes]  Pointer marker: 0xFF 0xFF 0xFF 0xFF
```

### Pool identity and coverage

[ZoneAssetPool](../FastFileLib/ZoneAssetPool.cs) locates the table after the script-string pointer array and its inline strings. A null first slot followed by an inline slot can resemble a type-zero asset. The declared slot count determines where the pointer array ends. The table can start on an unaligned byte. PC type words are little-endian. Some tables put the pointer first. MW2 code_post_gfx tables can contain a stored pointer in a `snddriverglobals` slot. This slot retains its type and position without claiming an inline body.

[ZoneAssetCatalog](../FastFileLib/ZoneAssetCatalog.cs) joins body information by decompressed pool offset and platform type ID. The pool index is zero-based internally and displayed from 1. Body ends are exclusive. Duplicate assignments, overlapping bodies and out-of-bounds ranges lose their body association. The hex viewer selects the eight bytes of the pool record for an unassociated slot. The editor reads asset bodies from the structural walk even when some tabs are hidden. An unsupported layout or a malformed body ends sequential decoding. Later table entries stay visible with their types and pool offsets. No search through later payloads supplies missing names or offsets.

Open **Asset Pool → Coverage** and double-click a count to filter the pool by type and coverage. The totals include hidden tabs. **View → File Report** and `ffcli report file.ff` use the same catalog. Add `--asset-ranges` for the verified body list. For WaW PS3, the validator also exposes coverage separately from its load checks.

| Count | Meaning |
|---|---|
| Full | Verified body with decoded content. Examples include inline raw files, resolved localized strings and WaW string tables with all cell values accounted for. |
| Partial | A named reference, unresolved data, or a body for which the reader cannot account for the required local content. |
| Unsupported | Only the pool slot is available. This includes entries after an interrupted walk. |
| Verified | The reader established the byte range. This count overlaps Full and Partial. |
| Editable | The editor supports at least one field or payload edit. For example, a weapon can expose editable fields while its full structure remains partial. |

Full, Partial and Unsupported sum to the number of cataloged pool slots. Coverage describes the readers' capabilities for this file. It cannot establish that the game will load the zone or that an external dependency exists.

The [WaW PS3 decoding audit](WaW_PS3_Asset_Decoding_Audit.md) separates partially decoded definitions, range-only reads and named references. It includes a repeatable check of payloads and preview data by asset type.

The WaW PS3 catalog consumes the validator's stream walk. The WaW Xbox 360 reader preserves native type IDs and dispatches only the explicitly supported layouts in `WaWStringReferences.XboxReaderType`. The inline-only fallback is limited to legacy tables with no block 4 allocation. A failed structural read stops at that slot. MW2 PS3 uses the IW4 pointer walk, including queued children up to the next top-level inline body or the successful end of the walk. The fixed root structure alone can exclude strings and other child data. The legacy readers follow consecutive inline raw files and localized strings using the platform byte order. A nonempty script or asset array requires its inline pointer. Null script slots retain their indexes and consume no string bytes.

The following readers advance from the current body offset using the selected game and platform. A verified byte range alone does not enable content editing. Unknown layouts and failed bounds checks stop the walk at the affected slot. The reader does not search ahead for another asset name or header.

| Game and platform | Supported layout |
|---|---|
| WaW Xbox 360 | Named TechSet (0xD8) and material (0x60) references, menus, localized text, raw files, tables, XAnims, XModels, weapons, sound aliases and supported FX. |
| WaW PC and Wii | TechSets, materials, images, menu lists, string tables and common worlds. Both readers walk native XModels, animations, weapons and supported sounds. [PC](PC_WaW_FastFile_Format.md) and [Wii](Wii_WaW_FastFile_Format.md) use different vertex streams. Wii also handles FX, impact tables, physics, destructibles, lights, fonts, sound driver settings and pack indexes. |
| CoD4 Xbox 360 | TechSets, menu lists, string tables, material references and streamed 2D menu materials with a 0x28-byte image and a 0x44-byte load definition. |
| MW2 Xbox 360 | Named TechSet reference with a 0x90-byte header. |
| MW2 PC | TechSets, material and image records, menu lists, sound curves and string tables. The PC menu reader uses little-endian fields, one player slot, a 0x190-byte menu and 0x17C-byte items. |
| MW2 PS3 | The IW4 registry also reads addon map entities, sound lists, loaded sounds, curves and leaderboards. |
| Ghosts PS3 | The declared pool follows the tag array, tag strings and optional known DLC word. The inflated body walk accepts supported consecutive inline wrappers and Lua files. See [Ghosts format notes](Ghosts_FastFile_Format.md). |

#### WaW Xbox 360 material and TechSet references

The Xbox 360 patch samples store a `0x60`-byte material header or a `0xD8`-byte TechSet header followed by the name. Each header starts with an inline name pointer (`0xFFFFFFFF`). All remaining header bytes are zero. The name starts with a comma, includes at least one target byte and ends with NUL. A nonzero header payload needs a native definition reader. The zero bytes in a reference provide no shader settings.

[WaWZoneStreams](../FastFileLib/WaWZoneStreams.cs) records each material field in loader order and follows packed pointers to previously loaded slots. The catalog publishes links only after checking the entire Xbox 360 walk, block 4 allocation and payload end. Keep the consuming pool index, field offset, pointer value and target record offset separate. In each patch 41 inline names and 245 packed uses produced 286 assignments. Grouping by source record and target name gave 153 external material links in Graph. Each exported reference retains its leading comma, exact byte range and assignments. Its JSON `definition` is null.

[Material assignment editing](../FastFileLib/WaWMaterialEditor.cs) accepts direct, independent packed fields that resolve to an earlier named reference. Xbox 360 weapon icon fields at `+0x3D8`, `+0x3E0`, `+0x610` and `+0x61C` can use other weapon icons. Item backgrounds at `+0xA4` can use backgrounds from the same parsed item type. This restriction is an editor precaution inferred from the patches. The external definitions are needed to check visual compatibility. Model, effect, reticle, inline and shared pointer fields remain read-only.

[WaWFixedMaterialAssignment](../FastFileLib/WaWFixedMaterialAssignment.cs) changes one big-endian pointer. It checks the original link before writing and compares the complete list of material links after staging. Saving checks the owner, target name and direct address again after any relocation. In each patch the decompressed result of changing 166 fields matched a copy with just those words replaced. Reversing the assignments restored every byte.

A [synthetic resize test](../FastFileCLI.Tests/WaWXbox360AssetTests.cs) grew a preceding raw file by three bytes. Four-byte alignment moved the referenced slot by four bytes. The second model still resolved the first model's material after reopening. Shrinking back restored the source bytes. In each of the four local patch variants a separate check grew all 48 raw files by three bytes apiece, saved a new FastFile and reopened it through the companion reader. All 286 fields moved and retained their original owner, field position within the owner and target name. Reversing the edits reproduced each original decompressed zone.

When converting, the type remapper updates declared pool fields. Controller resource names inside payloads are preserved. The target platform needs to supply the corresponding resources.

#### WaW Xbox 360 layout observations

The following sizes are inferred from the multiplayer patch variants. The model and weapon readers share compatible child ordering with PS3. Xbox IDs are retained on each range, including references. Numeric IDs alone cannot select a PS3 layout.

| Structure | Observed Xbox 360 fields |
|---|---|
| XModel | 0xD4 bytes. Bone and surface counts at +4 and +6. Surface stride 0x74. |
| XSurface | Index pointer at +0x08. Interleaved vertex pointer at +0x18, stride 0x20. Rigid group count at +0x3C and pointer at +0x40. |
| Physics geometry list | 0x18 bytes before the 0x14-byte list fields. |
| Weapon | 0x9AC-byte root followed by referenced children in field order. Preview is read-only. |
| Loaded sound | 0xA0 bytes. Audio pointer and byte count at +4 and +8. Seek count and pointer at +0x98 and +0x9C. |

#### WaW fixed-layout saves

[Menu edits](../FastFileLib/WaWFixedMenuEdit.cs) require a verified native allocation walk on Xbox 360, PC and Wii. The writer matches the local definition by header offset and resolved name within an editable list. It derives the field offset, width and byte order from the [platform layout](Menu_Parsing.md#waw-menu-binary-layout-cod5). It rejects duplicate fields and out-of-range values. It checks the encoded values on a fresh walk after a fixed-size edit. For a combined resize it checks the fields before relocation, then runs the normal resize and staged reopen checks. Shared menu slots continue to refer to the original definition.

[WaWFixedLayoutSave](../FastFileLib/WaWFixedLayoutSave.cs) checks the original and the reopened copy. Every declared slot must have a verified range. The last range must end at the declared payload boundary, with only zero padding after it. Xbox 360 also requires a matching block 4 cursor. PC and Wii always check the file stream. A second walk verifies block 4 where the native allocation rules are supported. Other runtime blocks remain unverified.

- [Image edits](../FastFileLib/WaWFixedImageEdit.cs) require a local PC or Wii payload and a complete asset walk. The writer finds the original header in the owning asset, checks the platform, name, format, face stride, mip ranges and expected bytes, then verifies the encoded bytes after reopening. Duplicate faces and stale layouts fail. For Wii C8, the single face includes the 512-byte palette and excludes the trailing descriptor. External textures have no writable zone offset.
- [Navigation edits](../FastFileLib/WaWFixedNavigationEdit.cs) change one direction at a time. The writer checks the loaded nodes, link order, chain arrays and visibility against a fresh walk. On reopen it checks every link state, then reverses the request in memory and requires an exact match from the world header through the end of visibility. Incomplete layouts and unrecognized visibility tails stay read-only.
- [Primary lights](../FastFileLib/WaWPrimaryLightEditor.cs) use the original common-world pool slot, light index, record offset and platform byte order. The writer checks the loaded record before applying a change and compares the reopened record with the expected values. Duplicate or stale edits fail. RGB is linear and nonnegative. Only directional lights and spotlights can change direction. Only point lights and spotlights can change position or range. Spotlight half-angles must satisfy 0° ≤ inner ≤ outer ≤ 90°. Definition pointers, flags, grid data and baked lighting stay intact.
- [Placement edits](../FastFileLib/WaWFixedPlacementEdit.cs) check the graphics pool slot, original draw, bounds and matching collider against a fresh walk. A shared XModel slot and a matching collision map are required. The writer replaces the 52-byte transform at draw +4 on PC or +0 on Wii and the first 24 bytes of the corresponding 28-byte bounds record. Rotation projects the eight local box corners. Other changes preserve the original extents relative to scale and origin. Matched Wii colliders follow the draw. The reopened draw must retain the same collision partner or remain visual only. Duplicate edits and unsafe links abort the staged save.
- [Player clips](../FastFileLib/WaWPlayerClip.cs) on PC and Wii require a verified [collision map](#waw-pc-and-wii-map-records). Changing player blocking flips only bit `0x10000` in the contents word at brush +12. Resizing requires a player-only box with no extra planes and eight distinct, unshared corners. The writer updates the float triples at +0 and +16 and the eight 12-byte vertices in their original order. Bounds must stay within the loaded box so the existing spatial index still covers it. The writer checks pool, brush index, offset, original state and geometry before editing and verifies the decoded result after reopening. No index, node or material changes.
- [Entity moves](../FastFileLib/WaWFixedEntityEdit.cs) use the PC or Wii pool slot that owns the inline entity text. The owner may be a collision map or standalone `map_ents`. The writer matches the header, text range and loaded Latin-1 text, then applies all moves together using opening-brace offsets in the original text. It checks the resulting origins in entity order and verifies the entire text after reopening. A missing string, ambiguous record, duplicate origin, invalid vector or insufficient space prevents writing.
- [Wii destructible edits](#waw-wii-destructibles) change one big-endian word per field. The editor rechecks threshold order after undo, redo or individual revert.
- [Physics edits](../FastFileLib/WaWFixedPhysicsEdit.cs) target a local preset or one active constraint slot within a verified pool record. The save checks the owning record, platform, child offset, name and serialized settings before writing and after reopening. Duplicate targets and stale values fail the save.
- [Material rendering edits](../FastFileLib/WaWFixedRenderingEdit.cs) require a named local PC or Wii definition. A packed texture table anywhere in the walk disables sampler edits independently of constant or header edits. The save checks the owning pool slot, platform, material name and header offset, target bytes and, for a sampler, binding identity and index. It checks them again after reopening. A duplicate field, mismatched binding or stale value stops the save.
- [Shader constants](../FastFileLib/WaWFixedMaterialEdit.cs) require a named local PC or Wii material with an inline table. A packed constant table anywhere in the walk disables these edits because the reader cannot rule out shared values. The writer matches each vector by owner pool slot, material offset, index, value offset, hash, stored name and expected value. It rejects duplicate writes and non-finite components. Reopening checks the same fields with the new vector. An embedded material uses the pool slot of its containing asset.
- [Animation timing](../FastFileLib/WaWFixedAnimationEdit.cs) requires a named local XAnim, a nonzero frame count at +0x0E and a positive finite frequency within a relative tolerance of 0.00001 of the frame rate divided by the frame count. The editor writes the new rate and recalculated frequency together. PC uses little-endian floats at +0x28 and +0x2C. Xbox 360 and Wii use big-endian floats at +0x2C and +0x30. This operation leaves keys, root motion and normalized event times untouched. Timing eligibility is independent of the availability of a matching skeleton.
- A raw replacement uses its original allocation by default. Shorter replacements leave zero-filled space. Without a resize the header, length, terminator and metadata footer stay in place.
- For eligible Xbox 360, PC and Wii files, `rawAllocations` maps **original raw file header offsets in the zone** to requested byte lengths. A size-only shrink may discard trailing zero padding. An explicit replacement must fit the requested size. The editor keeps typed edits and **Resize Raw File** pending until Save or Save As. Longer scripts grow automatically unless a size was explicitly requested. Space transfers require a clean document and save immediately.
- [Localized values](#localized-text-relocation) use Latin-1. Both pointers must be inline. Known shared sources are read-only. PC and Wii leave localized text read-only when packed string aliases prevent identification of shared values.
- [Sound mix edits](../FastFileLib/WaWFixedSoundEdit.cs) require a named local list and an inline alias array. The writer checks the pool slot, list header, ordinal and row offset. Shared array pointers disable mix editing for that pool because another list may use the same rows. Sharing an audio descriptor is safe. The writer leaves the descriptor, buffers and all other variants unchanged.
- For named local weapons, the saver matches each write to the verified pool slot, header start and [native field](#native-weapon-fields). It rejects conflicting writes, references, unresolved names and unsupported values.
- [WaWNativeBlock](../FastFileLib/WaWNativeBlock.cs) traces PC and Wii script slots, pool records, inline raw files, localized strings, string tables, menu lists, techniques, materials and images. It also traces sounds, effects, models, physics presets, weapons and animations. Animation headers are temporary. Weapon sound aliases use four-byte pointer wrappers. Every range must agree with the file reader. Every packed field must point to a previously loaded string start, matching array or typed asset slot. An inserted asset reserves a four-byte pointer slot. The final cursor must equal the declared block 4 size. These rules come from the sample layouts and reference targets. They do not simulate the entire engine.
- PC and Wii raw and localization headers are temporary. Table headers and pointer arrays align to four bytes. Material constants align to 16. Wii image payloads are outside block 4 while their inline 28-byte descriptors contribute to it. Alignment changes the allocation cursor without consuming file bytes. The writer replays those boundaries, translates only recorded pointer fields and checks all unaffected strings after reopening. Lengths and packed addresses are little-endian on PC and big-endian on Wii.
- PC `credits.ff`, `intro_pac.ff` and `outro.ff` exercise common, graphics, game and collision worlds. The graphics and collision records can share planes. An array reference must land on an element of an earlier allocation of the same kind and stride, with room for the requested elements. Some brushes in `credits.ff` use the side-array start for empty adjacency data. The reader checks that the six axial faces and every referenced brush side have zero edge offsets and counts before accepting this empty list. A brush with zero sides must have a null side pointer. Shared raw names resolve through known string starts. The empty final records in the intro and outro zones remain protected.
- In the Wii startup and common zones, the reader follows menu lists, fonts, shader resources, light definitions, impact effects, physics constraints, sound driver globals and pack indices. Empty inline menu arrays still align to four. The XAnim walk uses the 0x5C console header. Wii loaded audio aligns to 32 bytes in block 4. PC loaded audio and PC primed sample bytes are outside this block. See [Wii model allocations](Wii_WaW_FastFile_Format.md) for GX data.
- Wii maps use an independent [block 7 collision allocation](Wii_WaW_FastFile_Format.md#wii-map-memory-blocks). The walk includes destructible pieces, graphics data, game worlds and common worlds. Both the block 4 and block 7 sizes must match. The editor and CLI retain the legacy JSON field name `BlockSizeIndex` for the word at 0x24 and display **Collision** on WaW Wii. A successful report covers those two blocks and the payload boundary. Other memory sizes remain declared values.
- With that walk, raw files may grow before other supported assets and both localized values and [table cells](#waw-string-tables) may change length. Shared localized entries and the text they reference stay read-only. Bink movies and metadata footers cannot be resized.
- On PC and Wii a raw file may reuse a previously loaded string for its name. The packed name pointer at +0 must resolve to a string start. The length at +4 uses platform byte order. With an inline payload marker at +8 the data starts at +12 and ends with a separate NUL. Both walks must agree on the record boundaries. Edits change the payload and relocate the pointer if its owner moves. Export with header serializes a private inline name. The empty final extensionless record remains a protected footer, including when its name is shared.
- Ordinary raw file allocations are capped at 10,000,000 bytes. PC Bink replacements must fit the exact original allocation, start with `BIK` and store the payload length minus eight as a little-endian word at +4 within the movie. This allows the large movie in PC `ui.ff` without raising the general size limit.
- Without a verified block 4 walk on PC and Wii, a [table](#waw-string-tables) can follow other verified assets. From that table through the last record, every asset must be a fully decoded raw file, an inline localization entry or a table with only inline or null cells. Earlier assets cannot refer forward to this text. Later shared references are a reason to keep the table read-only. Only nonempty inline values of unchanged Latin-1 byte length are writable.
- In that fallback mode, [WaWRawFileResize](../FastFileLib/WaWRawFileResize.cs) walks backward from the verified payload end. The resizable suffix must consist of contiguous, fully decoded 12-byte raw file headers with inline name and payload markers. The empty metadata footer contributes to the size and remains protected. A shared name, Bink video, reference or different asset type ends the suffix. Earlier assets stay at their original offsets.
- The block 4 allocation for this suffix is the sum of serialized lengths minus 12 bytes per temporary header. This is inferred from local raw-only samples. The reader requires room for the suffix and asset table, and exact equality when they are the entire block with zero script strings. For mixed files this is a lower bound. The preceding allocations are not simulated. Both the payload and block 4 lengths change by the byte delta, using little-endian fields on PC and big-endian fields on Wii. The staged copy must retain all asset identities and predicted boundaries and contain every requested byte.
- A standalone 52-byte little-endian zone can have zero script strings and a null script table pointer. The WaW PC header fallback accepts this when the inline asset table has a positive count that fits the declared payload. The FastFile header is still preferred when available.
- On Xbox 360 the writer verifies fixed edits at their original offsets first. [WaWRawFileResize](../FastFileLib/WaWRawFileResize.cs) splices the selected raw payloads in file order, including any size changes before other asset types. The payload size changes by the file byte delta. The block 4 size follows the Xbox loader walk with downstream alignment replayed. Only recorded pointer fields are relocated. A fresh walk checks identities, boundaries, resized bytes, strings and table values. Variable-length table edits then use stable pool slots. The staged save checks the bytes and asset walk again on reopen.
- [WaWZoneSave](../FastFileLib/WaWZoneSave.cs) stages the output, reopens it and compares every prepared byte before replacing files. The fixed-layout verifier also compares asset identities, offsets and coverage. A failed container replacement restores the previous working zone. PS3 uses its own validation and relocation rules with the same staging helper.

Sound offsets are relative to the alias row. PC uses little-endian floats and Xbox 360 uses big-endian floats. Wii stores volume and pitch as unsigned big-endian fixed-point values and distances as big-endian floats.

| Mix setting | PC and Xbox 360 (0xB8 stride) | Wii (0x74 stride) |
| --- | --- | --- |
| Volume min and max | +0x1C, +0x20 | +0x1A, +0x1C in units of 1/32768 |
| Pitch min and max | +0x24, +0x28 | +0x1E, +0x20 in units of 1/4096 |
| Distance min and max | +0x2C, +0x30 | +0x24, +0x28 |
| Probability and reverb send | +0x3C, +0x64 | Unverified, left untouched |

Ranges must be finite, nonnegative and ordered. Pitch must be positive and representable. Volume, probability and reverb send cannot exceed one. Wii rounds down to whole stored units. See the [Wii sound notes](Wii_WaW_FastFile_Format.md#embedded-wii-audio) for the evidence and limits.

#### Changing the WaW Xbox 360, PC and Wii asset pool

Use **Asset Pool → Edit assets** in a standalone document with a verified native layout. Save pending edits first. The editor requests confirmation before immediately writing a structural change. Use **Save As** first to keep the original. A normal raw file resize or localized text edit still stays pending.

- Add a raw file from its original bytes, or enter a localized key and Latin-1 value. **Import new asset body** also accepts a serialized string table. Export preserves the exact body bytes, including unresolved fields.
- Select a supported record to rename, replace or remove it. Use a self-contained body from the same format with the suffix `.rawfile.asset`, `.localize.asset` or `.stringtable.asset`. Replacement uses the stored name. Serialized bodies have no platform tag. The reader checks the destination layout but cannot identify the source platform from the suffix.
- The final empty extensionless raw file is protected. Bink raw files are excluded. Rename requires an inline name. A packed pointer to a removed slot or allocation blocks the edit. The editor leaves references by name unchanged, including script paths.

[`WaWZoneRebuilder`](../FastFileLib/WaWZoneRebuilder.cs) takes one edit against current offsets. It inserts the record and body before the footer, otherwise at the end. It preserves the script slots and uses the native type IDs, pool order, header size and byte order. The file table follows the script strings immediately. The table in block 4 starts on a four-byte boundary. A temporary RawFile header takes 12 bytes and a Localize header takes eight. A StringTable header and cell array each align to four bytes in block 4. The writer measures the inserted body at its destination, replays later alignments, translates known packed pointers and checks the resulting asset walk and untouched bytes. [`WaWFixedLayoutSave`](../FastFileLib/WaWFixedLayoutSave.cs) then stages and reopens the rebuilt zone or FastFile. The editor refreshes its offsets after each successful write.

#### Localized text relocation

On Xbox 360, PC and Wii, an editable `localize` record has two inline markers in an eight-byte temporary header, followed by a NUL-terminated value and key. The two strings occupy consecutive bytes in block 4. Changing the value moves its key. A reference to that key moves with it. A reference to the value itself prevents the edit.

`WaWFixedLayoutSave.Save` accepts original zone header offsets in `textByHeader`. It checks the catalog before mapping the edits to stable pool slots. On verified native layouts, longer text grows automatically. The editor sets `shrinkLocalizedText` to save shorter and empty values at their exact lengths. The library default retains space padding for shorter values. Without verified allocations the writer rejects growth and keeps the original length. Values must fit Latin-1 and cannot contain NUL. The Xbox 360 reader accepts at most 16,383 bytes before the terminator.

Raw file resizes run first. [WaWStringTableEditor](../FastFileLib/WaWStringTableEditor.cs) then combines localization and table changes in loader order. The writer tracks file size and block 4 size independently, replays later alignments and translates recorded packed references. A fresh walk checks asset identities, table contents, requested localized values and unaffected strings. The staged FastFile must decompress to the prepared bytes before the original can be replaced.

#### Native weapon fields

`WaWWeaponDefinition` describes the shared `0x9AC` prefix. The fixed-layout writer preserves the rest of the Wii `0xAE0` header. PC stores little-endian words. Xbox 360 and Wii store big-endian words. Both the current value and replacement must pass the field check.

| Kind | Fields | Accepted values |
| --- | ---: | --- |
| Float | 263 | Finite single-precision values, including negative recoil |
| Count and milliseconds | 26 and 45 | Nonnegative signed 32-bit values |
| Signed | 2 | Any signed 32-bit value |
| Choice | 20 | Defined option indices |
| Flag | 36 on PC and Wii, 33 on Xbox 360 | Zero or one in the native encoding |

The Wii samples store **Yes** as `01 00 00 00` for Can use in vehicle (`+0x5F0`), No drops or raises (`+0x5F4`) and No ADS auto reload (`+0x62C`). The last three bytes must be zero. The Xbox 360 samples only contained zeros at these offsets, so those three flags stay locked there. Other supported flags use 32-bit zero or one.

An offline comparison of all 392 values against same-name PS3 records found exact matches for 55 Xbox 360 weapons and the one PC weapon. Among 90 matching Wii names, 13 field offsets had different values for at least one weapon. The editor preserves each file's own values. The evidence is sample-based. Header edits leave pointers, script IDs, runtime identifiers and derived values untouched. Changes to child arrays have separate checks. The editor does not check whether a new weapon classification has all the required resources in game.

**Accuracy and flame values.** The Xbox 360 reader tracks knot arrays in its model buffer registry. For Wii and PC, `InlineAssetReader` attaches children after the native allocation pass matches the catalog boundaries. For each accuracy target the loader walks the name, current points and original points. The two current pointers at `+0x888/88C` and two original pointers at `+0x890/894` use the target counts at `+0x898/89C`. Each point holds two native floats. An original pointer also requires the corresponding original count at `+0x8A0/8A4` to agree before editing. A packed pointer must fall on a point boundary and the declared count must fit in the earlier knot allocation. PC decoding is covered by a synthetic fixture only.

Wii first-person and third-person flame pointers at `+0x99C/9A0` reference `0x1DC` bytes each. Only the first 106 floats are editable. The name, material and sound slots beginning at byte 424 remain untouched. The available Xbox 360 patches have no flame tables.

`WaWFixedWeaponTableEdit` checks the owning pool slot, parent pointer field, resolved data offset and finite float bits against a fresh walk. The input may contain the original value or the pending value already applied in memory. A reopened slot must match the pending bits. The editor tracks one change per physical value, including when current and original curves share storage. It lists the affected bindings for confirmation. Array lengths, point ordering and resource bindings are preserved. The tool does not infer gameplay limits for individual values.

The offline round trip covered 224 distinct Xbox 360 and 6,874 Wii child values. Reversing the combined header and child edits restored the full zone bytes.

| Example weapon fields | Header offsets in field order |
| --- | --- |
| Starting ammo, maximum ammo, clip size | `0x3EC`, `0x404`, `0x408` |
| Base, player, melee, minimum and minimum player damage | `0x420`, `0x42C`, `0x430`, `0x914`, `0x918` |
| Fire delay, melee delay, fire interval (ms) | `0x438`, `0x43C`, `0x448` |
| Reload, empty reload, reload add, empty reload add (ms) | `0x464`, `0x46C`, `0x470`, `0x474` |
| Aim down sights transition in and out (ms) | `0x570`, `0x574` |

#### Native weapon links

The PC and Wii allocation pass records direct XStrings, sound alias wrappers and child arrays. The preview uses that information only when the pool slots and asset ranges agree. A shared name must point to a previously loaded string start. The same rule applies to a shared Wii weapon name even when no dependency graph is requested. A packed sound link selects a four-byte wrapper, which in turn references an XString. The bounce table has 31 entries. The two flame tables can each contain eight material bindings and four sound aliases. Material, effect and model previews use known asset slots. Missing definitions may still require companion files.

`WaWWeaponLinkEditor` offers earlier bindings from local weapons in the same platform and file. A packed field can reuse the matching type of link. View models, world models, attachments, mounted weapons and alternate weapons retain their respective roles. Animations, effects and sounds are grouped by type, so the user must check the intended behavior. Inline markers, null fields, owners without a resolved name, material slots and unresolved targets are excluded from these edits. Candidate names come from references, which are not proof of a local definition.

`WaWFixedWeaponLinkEdit` checks the original slot and targets by name. Applying an edit rereads the catalog and refreshes the graph. Saving verifies the requested name at the same pool slot and field after reopening, including after a raw file resize or string table relocation. The editor leaves the named asset itself unchanged.

The **Bindings** tab resolves 48 unsigned 16-bit script IDs in the native byte order. IDs index the zone's original script table, including empty slots. Only populated IDs with a resolved name appear. Replacements reuse an ID observed in the same role on a local weapon. The editor writes just the two-byte ID and preserves the string table.

| WeaponDef offset | Count | Role |
| --- | ---: | --- |
| `+0xE0` | 8 | Hide tags |
| `+0xF0` | 20 | Notetrack sound keys |
| `+0x118` | 20 | Notetrack sound values |

Bounce sounds use the table at `+0x270`. Flame sounds start at byte 460 of the corresponding flame table. A private inline alias can reuse an equal-length name from the same family. References to either the wrapper or its nested string lock that inline replacement. A packed slot can reuse an earlier inline wrapper. Changing an entry on a shared table affects all its owners. The editor tracks edits by physical location and verifies each reopened binding by pool record, parent field and slot index. All changes in a batch resolve against the same input before any binding is written.

The sample check resolved 4,616 populated script IDs on Xbox 360, six on PC and 5,226 on Wii. Offline saves changed 16 bindings in four Xbox 360 patches, two in PC `patch.ff` and 83 in 24 Wii files. Each file was saved from both original and staged bytes. The reopened zone matched the requested edits byte for byte. The PC sample contained only notetrack keys and values. PC bounce alias tests used a synthetic fixture.

An offline test changed 16 Xbox 360 links across four patch variants, one animation on PC and 86 links across 25 Wii files. The tested Xbox 360 patch did not contain local definitions matching its weapon link names. Its three local animations were a dog traversal and two prone bayonet actions. Each check saved from both the original and the already edited buffer. The reopened bytes agreed and only the chosen pointer words changed. Synthetic tests grew and shrank an earlier raw file and reversed a packed link on all three platforms.

These checks do not certify signatures, compile scripts or exercise the retail loader.

#### Structure and child ordering

| Technique set | Header bytes | Pass bytes |
|---|---:|---:|
| CoD4 Xbox 360 | 0x74 | 84 |
| WaW PC | 0xF8 | 20 |
| WaW Wii | 0xD8 | 28 |
| MW2 PC | 0xCC | 20 |

The slot array begins at +0x0C on PC and +0x08 on Wii. Wii reserves the final word outside the array. Each inline technique has an eight-byte header with the pass count at +6. Read the pass array, platform-specific declarations, shaders and arguments, then the technique name. A shared technique consumes no additional file bytes.

WaW common worlds have a 0x40-byte header. Count and pointer pairs at +0x08, +0x20 and +0x38 describe 0x48-byte lights, eight-byte records and 12-byte grid records. Light names follow the light array. Grid entries can each have a 32-byte child. The graphics world is a separate asset.

### WaW PC and Wii materials and images

[InlineAssetReader](../FastFileLib/InlineAssetReader.cs) reads the material name, technique set, texture table and inline image children before constants and render states. A 16-byte binding contains the name hash at +0, sampler at +6, semantic at +7 and resource pointer at +12. The preview uses the color map hash `0xA0AB1041` where a surface has decoded UVs. The constant count and pointer are at +0x5C and +0x68 on PC, +0x4C and +0x58 on Wii. Each 32-byte constant has a hash at +0, a 12-byte name at +4 and four floats at +0x10. Only those final 16 bytes are editable. The floats use little-endian order on PC and big-endian order on Wii. Each inline state is a pair of native-endian 32-bit words. The inspector and material manifest preserve these words and interpret them with the [T4 state masks](../FastFileLib/WaWRenderState.cs). The masks are inferred from shared T4 definitions and consistent sample values. The state words themselves remain read-only.

The material header stores a sort key at +5 and atlas rows and columns at +6 and +7. Editing requires a complete inline state table. The editor accepts sort keys 0–63 as a conservative limit. Observed keys reached 48 on PC and 59 on Wii. Set both atlas dimensions to zero or both to positive byte values. State indices start at +0x20 and span 59 slots on PC. On Wii they start at +0x18 and span 51 slots. A value of 0xFF marks an unused slot. Exclude empty reference headers when interpreting these indices.

The binding sampler byte uses bits 0–2 for the texture filter, 3–4 for the mip filter and 5–7 for U, V and W clamping. The reader saw 21,257 bindings in the sample set. Only named local definitions with a complete inline binding table and known filters are editable. Changing the byte keeps the image pointer and pixels intact. The preview shows the source image. The editor does not emulate the game's sampler or shader.

A TechSet has a 0xF8-byte header with 59 slots at +0x0C on PC and a 0xD8-byte header with 51 slots at +0x08 on Wii. Wii excludes the last word. Each inline technique starts with a name pointer, 16-bit flags and a 16-bit pass count. The pass array comes before pass children and the technique name. A packed technique pointer consumes no inline body. PC passes are 20 bytes with declaration, vertex shader and pixel shader pointers, three argument counts, a flags byte and an argument pointer. Wii passes are 28 bytes. The resource pointer at +8 can own an eight-byte record followed by its name. Other Wii pass fields remain opaque. The inspector leaves unresolved pointers visible and keeps native passes read-only.

The same block 4 pool addressing described below can resolve an earlier TechSet, material or image. Resolution requires the exact pointer word and matching asset type. A shared binding adds no serialized bytes. Other packed targets can remain unresolved. The asset browser lists each serialized definition once under its owning record. The archive writer re-reads that platform's zone before exporting.

#### PC and Wii material assignments

[WaWNativeBlock](../FastFileLib/WaWNativeBlock.cs) records a material link when the reader visits a typed pointer. A pool definition publishes its pointer word after the asset loads. A persistent child field can publish its own address inside an allocated array. An insertion marker (`0xFFFFFFFE`) also reserves a four-byte slot in block 4. Temporary header bytes supply no persistent slot. File order alone cannot order the links, since a batch of parent records can precede all of its children.

The preview pass uses the verified addresses to bind embedded materials as well as pool assets. The graphics world material pointer is at byte 20 of each 52-byte PC surface or byte 44 of each 96-byte Wii surface. For an XModel, surface index `i` uses the pointer at byte `4 * i` of its material array.

[WaWFixedMaterialAssignment](../FastFileLib/WaWFixedMaterialAssignment.cs) changes one four-byte packed field in native byte order. Its destination must be an earlier local definition with a known address, matching TechSet name and the same ordered texture hashes and semantics. An assignment cannot target another editable alias. Reject a field when another link uses its address. Reparse after applying, compare the entire material link sequence and verify the target again on save. If a raw file or table shifts the data, recheck the consuming slot and the defining slot by load order and verify that the relocated pointer resolves to the same definition. None of these checks executes the material shader.

#### PC and Wii image payloads

[Pixel decoding](../FastFileLib/WaWModelImage.Native.cs) checks dimensions, face count, stored size and complete mip chains. It accepts only known storage layouts. See the [PC](PC_WaW_FastFile_Format.md#pc-materials-and-images) and [Wii](Wii_WaW_FastFile_Format.md#wii-materials-and-images) observations. Eligible embedded textures support [fixed-size replacement](#waw-fixed-layout-saves). A PC image with a validated load definition and zero stored pixel bytes can use [external textures](PC_WaW_FastFile_Format.md#external-pc-textures) for viewing and export. The reader keeps the original header, zero zone payload size and absent pixel offset. Export rechecks the external binding against the freshly read zone.

### WaW PC and Wii physics

The reader follows the owning record's pointers to each standalone or embedded definition. [Field decoding](../FastFileLib/WaWPhysicsFields.cs) uses little-endian scalars on PC and big-endian scalars on Wii. The field meanings follow the PS3 layout and the observed sample boundaries. Runtime behavior has not been verified on either platform.

| Definition | Editable 32-bit floats relative to the record or slot |
| --- | --- |
| PC and Wii preset (0x30 bytes) | Mass +0x08, bounce +0x0C, friction +0x10, bullet force scale +0x14, explosive force scale +0x18, piece spread fraction +0x20, piece upward velocity +0x24, gravity scale +0x2C |
| Wii constraint slot (0x98 bytes) | Distance +0x68, damping +0x6C, power +0x70, spin scale +0x80, minimum angle +0x84 and maximum angle +0x88 |

A Wii table has a name pointer and an active count followed by 16 slots, totaling 0x988 bytes. Only slots below the declared count can change. The reader rejects counts over 16. The editor requires a complete walk and a resolved local name. Comma-prefixed references remain read-only. Edits preserve the preset type, sound prefix, flags, endpoint names, material pointers, inactive slots and adjacent data. The [value checks](../FastFileLib/WaWValueEditor.cs) reject nonfinite settings, negative edits to distance or damping and reversed angle limits.

### WaW Wii destructibles

The [Wii reader](../FastFileLib/InlineAssetReader.Wii.cs) reads the name, pristine model pointer, piece count, array pointer and flags from the 0x14-byte header. It takes all 0xF8-byte pieces before reading any of their children. Each piece begins with five 0x28-byte stages. The primary model at +0 is followed by a remaining-health fraction at +4, flags at +8, effect, sound wrapper, two text pointers and three more model pointers. Child links can use earlier model and effect pool slots. Unverified addresses remain visible as pointers.

Piece fields begin at +0xC8 with a name pointer. Script string IDs at +0xCC and +0xF4 use the Wii string table. Parent and damage settings precede the constraint pointer at +0xE0 and integer base health at +0xE4. The final links at +0xE8, +0xEC and +0xF0 are sound, effect and sound. Field names follow the shared PS3 structure. The Wii sample walk and byte comparisons establish storage and linkage. Runtime interpretation has not been tested.

[Fixed edits](../FastFileLib/WaWFixedDestructibleEdit.cs) require a named local definition and a complete piece array. Base health must be positive. A threshold requires a model pointer and an existing fraction in (0, 1]. Active thresholds must decrease in stage order. The writer checks the asset identity and range, piece name, tag, offset, stage binding and field value on a fresh walk and after reopening. It rejects duplicate targets. Other fields and inactive slots remain intact.

### WaW Xbox 360 effects

The Xbox 360 [console reader](../FastFileLib/WaWPs3AssetReader.cs) retains the native FX type 0x1B. It tracks serialized offsets separately from block 4. A local definition in the patch samples has a 0x24-byte header and big-endian 0x100-byte emitters with the timing and sample fields in the table below. The reader accepts only null or inline array markers for the elements, velocities and appearance samples. A record without local elements supplies no editable emitter. Visual children use Xbox 360 resource layouts.

The [fixed-layout save](../FastFileLib/WaWFixedLayoutSave.cs) uses the Xbox walk again before applying edits and after decompressing the staged file. Both passes require full pool coverage and the declared block 4 size. A named reference never supplies a local emitter, even when a companion supplies its preview.

### WaW PC and Wii effects

[InlineAssetReader.Effects](../FastFileLib/InlineAssetReader.Effects.cs) reads a 0x24-byte header, the name and the element array at +0x20. The three counts at +0x10, +0x14 and +0x18 give the number of looping, one-shot and emission elements in that order. Read all 0x100-byte elements first, then their children in element order. Scalars are little-endian on PC and big-endian on Wii. This layout is based on the supplied files and shared WaW structures.

| Element offset | Interpretation |
| --- | --- |
| +0x04, +0x08 | Loop interval and repeat count, or one-shot count and variation |
| +0x28, +0x30 | Delay and lifetime in milliseconds, each with a base and amplitude |
| +0xB0, +0xB4, +0xB5 | Wind influence float, element type byte and visual count byte |
| +0xB6, +0xB7 | Interval counts. Each present table has one more sample than intervals. |
| +0xB8, +0xBC | Velocity samples (96 bytes each) followed by appearance samples (48 bytes each). The preview interprets colors as four RGBA bytes. |
| +0xC0 | Visual union. Models and materials follow the platform reader. Sound aliases and runners use names. Decals have two material slots per visual. |
| +0xDC, +0xE0, +0xE4 | Impact, death and emitted effect names |
| +0xF8 | Optional 0x1C-byte trail header, 20-byte vertices and 16-bit indices |

[Emitter edits](../FastFileLib/WaWFixedEmitterEdit.cs) preserve pointers and array lengths. Changing a loop schedule requires a finite original schedule whose last spawn matches the duration at header +0x0C. Each edit recalculates the maximum over all looping emitters. A Wii lifetime may start at zero with positive variation. [Curve edits](../FastFileLib/WaWFixedCurveEdit.cs) require contiguous local samples. Velocity edits update the corresponding displacement by integrating the velocity difference. Saving checks the emitter identity, sample offsets and values against a fresh walk and again after reopening.

The Wii impact table contains 16 rows of 31 surface and four flesh pointers. Resolve packed references only through known preceding effect pool slots. A resolved slot can itself point to a named reference. Unidentified shared strings and other packed addresses supply no inferred asset names.

### WaW PC and Wii map records

The [world reader](../FastFileLib/InlineAssetReader.World.cs) and [collision reader](../FastFileLib/InlineAssetReader.Collision.cs) follow native byte order and serialized child order. These are observations from the [sample audit](SupportedFormats.md#waw-editor-coverage-beyond-ps3). Field semantics beyond the decoded portions remain tentative.

- Graphics worlds use different [PC](PC_WaW_FastFile_Format.md) and [Wii](Wii_WaW_FastFile_Format.md) headers. Both store a surface count at +0x18. Brush zero's 56-byte record gives the static surface count at +48 and first surface at +52. The display can reuse the graphics base name when another world has the same packed name pointer.
- Game worlds on PC and Wii use a 44-byte header. The array at +4/+8 contains 128-byte nodes. A node's 16-bit count at +62 and pointer at +64 describe the 12-byte links following the node table. Chains at header +20 and +24 contain one 16-bit index per node. Visibility at +28/+32 precedes the 16-byte tree roots at +36/+40. Inline children follow in preorder. Packed branches retain their addresses. The editor does not infer their targets from nearby file offsets.
- [Link removal](../FastFileLib/WaWNavigationLinkEditor.cs) compacts the outgoing lists and shifts the chains and visibility bitset within the same allocation. The original bitset uses `ceil(nodes × (nodes − 1) / 8)` bytes in the sampled Wii graphs with links. Each removed link adds a 12-byte restore record after the bitset, counted in the visibility length. This editor-defined record keeps the first eight link bytes, the source node as a native 16-bit index, the original one-byte slot and a final 0xD7 marker. Removal requires a zero final word in the active link and a slot no greater than 255. This preserves the later tree and asset offsets. The offline checks do not establish how the retail game treats the extra visibility bytes.
- Common worlds on PC and Wii use a 0x40-byte header. Count and pointer pairs at +0x08, +0x20 and +0x38 describe primary lights (72 bytes each), water cells (8 bytes) and burnable cells (12 bytes). The light array precedes its inline definition strings in record order. Each light's +0x44 word can be null, inline or a shared address. Each burnable cell has signed X and Y coordinates and a pointer at +8 to an optional 32-byte sample block following the array. The 29 sample maps had 23,093 burnable cells and no water cells. Water decoding has synthetic coverage only.
- [Wii world draws](Wii_WaW_FastFile_Format.md#wii-world-geometry) and XModels can share vertex attributes and command lists. A complete block 4 walk resolves array fields to byte offsets only when the element stride, alignment and allocation bounds match. Reusing a command list through this walk also requires an earlier draw at that exact offset with matching byte length, triangle count and ordered index widths. Surface groups alone supply no vertices.
- Static models use the draw section at +0x25C on PC and +0x288 on Wii. Its count, 28-byte bounds array pointer and placement array pointer are at +0, +72 and +84. The placement's +56 packed XModel reference can address the pointer word in a previous pool slot. In the observed type-first pools its block 4 offset is `align4(tableStart - zoneHeaderSize) + 8 * slotIndex + 4`. The packed value is `0x80000001 + offset`. Only previously decoded model slots are eligible. A reference to the type word or an unknown slot never selects a substitute model.
- Game worlds use a 44-byte root, 128-byte navigation nodes and 12-byte links. The pointer at +12 is for runtime space. Two short arrays and visibility bytes precede the tree. Tree nodes are 16 bytes. Negative axes denote leaves with short indices. Inline branches are read depth first.
- Collision maps use a 0x14C-byte root. The leaf brush table precedes the leaf nodes, which can point to Wii block 7. Vertices use three floats, faces use three short indices, and the walkable bitset rounds up to whole 32-bit words. Brushes have an 80-byte stride. Wii entity headers can declare a length with a null pointer, which contributes no text to the file.
- [Brush table validation](../FastFileLib/WaWInlineBrushTables.cs) uses the signed count at +2, contents at +4 and pointer at +8 of each 20-byte leaf brush node with a positive count. Packed references must partition the entire 16-bit index table. The observed one-based addresses use block 4 on PC and block 7 on Wii. The combined brush flags must match the leaf contents, allowing the leaf to retain the player bit after disabling player collision. Inline lists exclude their brushes from editing. The separate inline box at root +0xB8 can occupy index `brushCount` in those lists.
- Starting at the first packed index address, advance by the index bytes, align to four, advance by the nodes and inline indices, then align to four again. Add the serialized leaf surface and collision vertex bytes to reach the brush vertex table. The count at brush +72 and pointer at +76 must describe contiguous ranges that account for every vertex inside the declared block. All 29 sample maps followed this layout. Editable brushes require finite vertices and bounds, no solid bit and six axial materials that agree with the contents when the player bit is set.
- [Walking](../FastFileLib/WaWInlineWalk.cs) uses the shared plane count at +8 and the packed plane address at +12. The preceding graphics world must have the same packed name reference and plane count. Its inline plane pointer is at +0x10C on PC and +0x148 on Wii. The first four floats of each 20-byte plane give the normal and distance. The reader checks the block 4 capacity, plane indices, unit normals and finite distances. References from the 12-byte brush sides and 8-byte BSP nodes must include the first and last plane. The assignment is inferred from the supplied files.
- To find the packed side address, subtract the 44-byte leaves, 8-byte BSP nodes, edge bytes rounded up to four, and 12-byte sides from the first leaf index address. Each brush's count at +28 and pointer at +32 must account for its consecutive side range. A failed check disables walking without changing the serialized asset boundary. [Walk simulation](../FastFileLib/WaWWalkWorld.cs) uses only terrain triangles with resolved blocking materials, static world brushes and matched model collision meshes. The viewer omits scripted motion and ambiguous colliders.
- The 12-byte `map_ents` header has a name pointer at +0, text pointer at +4 and byte count at +8 in native byte order. For editing, the text pointer must be inline and the count must include exactly one terminating NUL. Positions use three finite numbers. The [origin writer](../FastFileLib/WaWMapEntityOriginEditor.cs) pads shorter results with spaces before the NUL. Growth uses that padding first, then removes spaces between adjacent quoted keys and values as needed. Individual text offsets can change inside the allocation. Always reopen before using new offsets. Restoring coordinates after compaction can leave different whitespace.
- A raw file with a packed name and inline payload consumes 12 header bytes, its declared length and a final NUL. Its bytes remain read-only while the name is unresolved.

### Menu lists and other legacy records

The legacy menu list has a 12-byte header, name and array of menu pointers. Read each inline menu's window, events, expressions and item pointer array before reading the items. Wii uses 0xC8-byte menus, 0x120-byte items and 100-byte multi-choice records with eight options. WaW PC uses 0x120 and 0x178 bytes for menus and items. WaW Xbox 360 uses 0x138 and 0x1D8 bytes, and CoD4 Xbox 360 uses 0x134 and 0x1D4 bytes. An external menu reference can consume a header and name without any items.

MW2 PS3 addon map entities begin with a 36-byte header, followed by the name, NUL-terminated entity text of the declared length and trigger arrays with strides 8, 32 and 20. PS3 MW2 sound aliases use 100-byte records, 16-byte sound files and 28-byte loaded sound headers. The seek table precedes the audio data. WaW Xbox 360 uses 184-byte aliases, 20-byte sound files and 160-byte loaded sound headers with audio before the seek table.

The Xbox 360 samples store an inline buffer pointer at +4, byte count at +8, sample rate at +0x64, channel byte at +0x68, seek word count at +0x98 and seek pointer at +0x9C. The observed single-stream XMA1 layout has a stream count, packet count and one start sample per 2,048-byte packet. [WaWSoundAudio](../FastFileLib/WaWSoundAudio.cs) checks the counts, packet sequence and increasing sample offsets. It converts the seek words to little-endian and copies the compressed packets unchanged into a RIFF file. This layout is inferred from the tested patches. No loop metadata is reconstructed.

For supported PC and Wii localization records, inline value and key strings appear in that order. Shared pointers consume no string bytes. A shared key or value leaves the record read-only. A stored MW2 sound-driver pointer occupies only a pool slot and has no body to highlight. The next inline record starts at the unchanged file cursor.


### Asset Type IDs

| Game / platform | RawFile Type | Localize Type |
|------|--------------|---------------|
| CoD4 PS3 | 0x21 (33) | 0x18 (24) |
| CoD4 Xbox 360 / Wii | 0x20 (32) | 0x17 (23) |
| CoD4 PC | 0x1F (31) | 0x16 (22) |
| WaW PS3 | 0x22 (34) | 0x19 (25) |
| WaW Xbox 360 | 0x21 (33) | 0x18 (24) |
| WaW PC / Wii | 0x20 (32) | 0x17 (23) |
| MW2 PS3 | 0x23 (35) | 0x1A (26) |
| MW2 Xbox 360 | 0x22 (34) | 0x19 (25) |
| MW2 PC | 0x24 (36) | 0x1B (27) |

The inline WaW type ID ranges are `0x00`–`0x24` on PS3 and `0x00`–`0x23` on Xbox 360.

### Rawfile and Localize Zones Built by ZoneBuilder

`ZoneBuilder` appends a final rawfile entry in its rawfile/localize output.

```
Asset Table = [RawFile entries] + [Localize entries] + [1 Final RawFile entry]
AssetCount = RawFileCount + LocalizeCount + 1
```

## Raw File Entry Format

Use `ZoneAssetCatalog.FromZone` and `RawFileScanner.ReadVerified` for an entire zone. The reader checks the name and exact start and end offsets for each decoded raw file. `TryParseAt` handles a known record boundary, including a standalone exported record at offset zero. The older `FindRawFiles` API is for fragment recovery only.

The CLI lists, extracts and patches verified files and reports the first unverified record. Size-changing legacy patches require a complete walk. The editor checks the original raw file and localization counts before a fresh rebuild. The compiler and converter reject incomplete raw file sets. An empty extensionless raw file in the last pool slot is treated as the zone footer and regenerated by the builder. Earlier empty files are kept.

Uncompressed payloads require a trailing NUL outside the declared length. For MW2 a compressed payload must contain a complete zlib stream producing the declared uncompressed size within its stored length. The console builder's extra leading word can occur only at the first body boundary. A preceding pool pointer is outside that body.

### CoD4 PS3 inline patches

One modified unsigned PS3 patch contained 89 inline raw files and an empty, extensionless raw file footer. Its 90 pool records run from `0x34` to `0x304`. The last body ends at `0x1F9C14`, followed by zero padding. Block 4 equals that end offset and the declared zone size is the end offset minus `0x24`. This is evidence from a modified patch only.

[CoD4Ps3RawFileEditor](../FastFileLib/CoD4Ps3RawFileEditor.cs) also recognizes the project's `ZoneBuilder` layout. It counts the zone from `0x34` and sets block 4 to the serialized body bytes before the footer, excluding the pool. Inline localized entries may follow the raw files in this layout. Their Latin-1 values keep their original allocation, with spaces added for shorter replacements.

Both resize paths require an empty script list, complete inline records, a footer and matching sizes. The editor stages text and size changes until **Save** or **Save As**. The CLI accepts `patch` and `--keep-allocation`. The shared splice preserves the pool, unrelated bytes, footer and padding. The save checks the reopened zone and shifted record boundaries before replacing the destination.

The catalog also reads inline CSV tables at type `0x22` using WaW's 16-byte header and four-byte cell pointers. This layout has synthetic test coverage only. Shared cells remain unresolved. Tables are read-only and disable resizing. The walk stops at the first unknown body.

### CoD4 / WaW inline rawfile (12-byte header)
```
[4 bytes]  Name pointer (0xFFFFFFFF for an inline name)
[4 bytes]  Data size (little-endian on PC, big-endian on PS3/Xbox 360/Wii)
[4 bytes]  Data pointer (0xFFFFFFFF for an inline payload)
[N bytes]  Filename (null-terminated ASCII string)
[size]     File data
[1 byte]   Null terminator: 0x00
```

### WaW PS3 rawfile with a shared name

Asset type `0x22` loads a 12-byte big-endian header in block 0. The same header describes inline and shared names.

| Header offset | Field | Meaning |
|---|---|---|
| `+0x00` | Name pointer | `0xFFFFFFFF` stores a NUL-terminated name immediately after the header. A packed pointer reuses a previously loaded string and consumes no name bytes. |
| `+0x04` | Payload length | Number of file-data bytes before the trailing NUL. |
| `+0x08` | Payload presence | The game loads a payload when this word is nonzero. The records below use `0xFFFFFFFF`, the value supported by the verified reader. |

Subtract one from a packed pointer before decoding it. The high three bits select the stream block and the low 29 bits give the byte offset within that block. For example, `0x803568D1` resolves to block 4 at `0x3568D0`. Block offsets are separate from offsets in the decompressed zone.

The inline name and its NUL occupy block 4 when present. A present payload also occupies block 4, with byte alignment and one trailing NUL. With a shared name, the payload starts at `header + 0x0C`. An empty present payload still stores one `00` byte, giving the record a packed size of `0x0D` and advancing block 4 by one byte.

The asset stream in each retail sample ends with that empty shared-name record. Its pointer resolves to the first script string, which is the map name. Record ends are exclusive offsets in the decompressed zone. The zone file can extend beyond the last asset.

| Resolved name | Asset index | Zone header offset | Packed name pointer | Zone payload offset | Record end | Block 4 end |
|---|---:|---:|---:|---:|---:|---:|
| `mp_makin_day` | 862 | `0x2E663DD` | `0x803568D1` | `0x2E663E9` | `0x2E663EA` | `0x1CE757D` |
| `mp_kneedeep` | 1112 | `0x3B0E0B2` | `0x8045F385` | `0x3B0E0BE` | `0x3B0E0BF` | `0x27EA30D` |
| `nazi_zombie_factory` | 5461 | `0x68B071A` | `0x81552F9F` | `0x68B0726` | `0x68B0727` | `0x34A2D14` |

### MW2 PS3 / Xbox 360 — subsequent files (16-byte header)
```
[4 bytes]  Marker: 0xFF 0xFF 0xFF 0xFF
[4 bytes]  Compressed length (big-endian)
[4 bytes]  Uncompressed length (big-endian)
[4 bytes]  Pointer marker: 0xFF 0xFF 0xFF 0xFF
[N bytes]  Filename (null-terminated ASCII string)
[N bytes]  zlib-compressed file data (full zlib header)
```

### MW2 PS3 / Xbox 360 — first file (20-byte header)
Same as the 16-byte form but with an extra leading `0xFF 0xFF 0xFF 0xFF` marker.

### MW2 PC — 16-byte header, little-endian size fields
Same shape as the MW2 console 16-byte form, but `compressedLen` and `uncompressedLen` are stored little-endian. Reading them as BE produces nonsense (e.g. `0x18000000` for a 24-byte payload).

## Localized String Entry Format

Each localized string entry:
```
[8 bytes]  Marker: 0xFF 0xFF 0xFF 0xFF 0xFF 0xFF 0xFF 0xFF
[N bytes]  Value string (null-terminated)
[N bytes]  Reference key (null-terminated)
```

On all four WaW platforms, the first word is the text pointer and the second is the key pointer. For an inline key, a packed text pointer consumes no string bytes before the key. PC and Wii can also resolve packed keys when the complete block 4 walk succeeds. The editor uses the block 4 map below to display and export the shared text. Shared entries and known inline sources are read-only in the Localize tab. Unresolved values show their pointer and are skipped in Localize export.

## WaW target base conversion

The [converter workflow](SupportedFormats.md#import-into-a-target-copy) calls [FastFileConverter.ConvertWithBase](../FastFileLib/FastFileConverter.cs). The three paths identify the source FastFile, the target FastFile and a separate output. The review callback sets `Selected` on individual `Changes`, `WeaponSettings` and `MenuSettings` and returns whether to proceed. Returning false or clearing every selection cancels before output. The older `ConvertUsingBaseZone` compatibility method still builds a portable patch.

1. [WaWPatch](../FastFileLib/WaWPatch.cs) reads portable source definitions from verified ranges. [WaWTargetPatch](../FastFileLib/WaWTargetPatch.cs) requires a complete target allocation walk. It matches type and name case-insensitively, normalizes slash direction and retains the spelling of existing target paths. Ambiguous matches stop conversion. A binary raw file compares by exact bytes, localization by value and a table by dimensions and resolved cells, including nulls.
2. Review additions and differences. Only portable assets and eligible console animations can add records. Base-only scripts can be removed explicitly. Other target records without a selected replacement stay in the output. The converter checks for protected payloads, shared localized values, external users of table data and Bink video before offering changes.
3. Apply selected vertex buffers, image data, weapon and fixed menu settings at verified base offsets. Resize selected menu strings and refresh body offsets before resizing raw files in loader order. Use stable pool slots for localized values and [table cell edits](../FastFileLib/WaWStringTableEditor.cs) after raw file growth. A table with new dimensions or a new null slot needs a whole body written in target byte order. A consumer of the original body can prevent replacement.
4. [WaWZoneRebuilder](../FastFileLib/WaWZoneRebuilder.cs) reads current offsets for each structural edit. It inserts selected additions before the target footer when present. The target script strings, unrelated assets and streamed tail stay in the zone. [Block 4 relocation](../FastFileLib/WaWBlock4Relocation.cs) accounts for pool growth and alignment and rejects dangling references.
5. Reread the merged zone and compare the original record sequence, footer, expected count and portable content. [FastFileSaveService](../FastFileLib/FastFileSaveService.cs) stages the unsigned output, reopens it and checks the decompressed bytes before replacing the destination.

### Porting mod menu scripts

The `WaWImportItem.IsScript` flag identifies raw GSC and CSC files. The preset changes the selection on **Changes** only. Configuration, localization, string tables and settings can be selected separately. A changed script replaces the payload at its existing slot. A new script gets a native raw file record. The converter leaves the destination script string table intact.

[WaWConversionChecks](../FastFileLib/WaWConversionChecks.cs) parses verified GSC and CSC payloads with the editor's script reader. `WaWImportReview.AnalyzeCompatibility()` evaluates the current selection, combining incoming scripts with retained base versions and excluding checked removals. It also checks retained scripts for references to removed paths. The converter recomputes the report before applying imports. `ConversionResult.CompatibilityReport` exposes findings and function evidence. `CheckCompatibility()` and `ConversionResult.Compatibility` expose findings alone. The portable review callback runs for omissions, findings or function evidence. Canceling either review leaves the destination untouched.

Both `ConvertPatch` and `ConvertWithBase` accept optional `referenceFiles`. The converter detects each WaW FastFile's platform, reads the asset catalog and uses verified raw file records. Source companions contribute control layouts. Target companions also contribute verified asset names, script definitions and examples of calls. They add no records to the output. Script paths use the caller's extension and case-insensitive slash normalization. Planned scripts take precedence over companions for the same path. Conflicting companion versions leave the path ambiguous.

[WaWControlLayouts](../FastFileLib/WaWControlLayouts.cs) reads bind and unbind commands within each CFG separately. It compares keys by action, preferring a corresponding layout when available, and shows conflicts when different layouts disagree. It cannot determine the active runtime layout. Script checks skip comments and closed developer sections. [WaWConversionRules.json](../FastFileLib/WaWConversionRules.json) supplies review hints for platform calls and Dvars, control names, command arguments and asset calls. Asset checks correlate literal arguments such as the effect name in `loadfx` with verified definitions of the same type and name. A matching name alone cannot establish identical asset content. Computed values may be missed. Run the console validator with companions after building.

### Target function profiles

[WaWCompatibilityDatabase](../FastFileLib/WaWCompatibilityDatabase.cs) looks for a script definition first. An unresolved qualified call or function handle stays unknown. For unqualified calls it checks the supplied target profile, script events, then applicable PS3 binding tables. The built-in PS3 data combines BLUS30192 SP and MP names for GSC globals, GSC methods and CSC globals. It cannot establish the exact mode, signature or other platforms' registrations. A call seen in the target base or a target reference is reported as an observation only. Missing evidence never proves incompatibility.

To supply additional research, select a JSON file alongside the references. This example uses a fictional name and evidence.

```json
{
  "game": "WaW",
  "platform": "Xbox360",
  "functions": [
    { "kind": "gsc.method", "name": "exampleOnly", "status": "supported", "evidence": "Example build and registration table" }
  ]
}
```

Use the exact target platform (`PS3`, `Xbox360`, `PC` or `Wii`). Each entry needs a kind (`gsc.global`, `gsc.method`, `csc.global` or `csc.method`), a name, a status (`supported` or `incompatible`) and evidence. Include the build, mode and research source in the evidence. The converter trusts this supplied assessment and rejects contradictory profile entries for the same name and kind. An explicit incompatibility is advisory. The converter leaves the scripts and controls unchanged.

`WaWImportReview.BaseOnlyScripts` is offered only with complete source and target walks, all raw files accounted for, at least one source script and no blocked incoming scripts. A target script with known external allocation users cannot be removed. The script reader checks includes and explicit script paths in calls and function handles. `ReferencedBy` reports the first known incoming user. An empty result can also mean the reader missed a dynamic or external dependency.

Each `WaWBaseScript.Remove` defaults to false. Selecting any removal requires all incoming scripts. After checking imports against their original pool slots, the converter removes the chosen records in descending index order. Each removal performs a fresh relocation. A final walk checks the remaining count, footer, every incoming script and all retained portable values. A failure stops the operation before publishing the copy.

Offline checks with nine local WaW patches covered six Xbox 360 → PS3 and three PS3 → Xbox 360 conversions. With all script changes and all eligible removals selected, the normalized paths and script bytes matched the source after decompression in each case. Eight patches contained 39 scripts each and one contained 45. Some removed scripts were referenced by name. Exact script parity can still require other FastFiles. These checks used existing local bases, including a modified Xbox patch, and did not run the game.

### Importing native data into a target copy

* [Console animations](../FastFileLib/WaWAnimationImport.cs) use the shared big-endian 0x5C XAnimParts layout. Require an inline name, inline or null child pointers, valid timing, resolved tracks and decodable motion or a valid event-only clip. Translate bone and event IDs to unique destination script slots by exact name. Preserve the motion samples, delta streams and notify times. Measure each self-contained body at its destination alignment and reopen it with the target reader. No new script slots are created.
* [Visual imports](../FastFileLib/WaWVisualAssets.cs) require a unique local match. Xbox 360 interleaves the position and attribute streams at a 32-byte stride. PS3 stores two 16-byte streams. Check LOD partitions, bones, bind transforms, triangle indices, skin weights, local ownership and bounds before replacing XYZ and the packed attributes. Keep the fourth position word, skin, collision and material bindings. Shared destination vertex buffers are excluded.
* Local images must have matching width, height and face count. An identical platform and storage layout permits a direct mip-chain transfer. Otherwise decode each changed base face and regenerate the target chain with its native encoder. Compression and palette conversion can lose detail. External images and Xbox 360 texture payloads have no supported conversion path here. Reopen the named assets and compare the affected bytes after all shifts.

### Importing weapon settings

[WaWWeaponImport](../FastFileLib/WaWWeaponImport.cs) compares editable local definitions with a unique, case-insensitive internal name on both sides. It skips missing and ambiguous matches. A named external reference cannot supply a weapon body. `MatchedWeapons` counts matched pairs even when every compatible value is identical. The review starts with all weapon differences unchecked because a difference alone cannot establish whether a user edited the value.

[WaWWeaponDefinition](../FastFileLib/WaWWeaponDefinition.cs) defines the shared scalar fields in the 0x9AC-byte header prefix. The converter reads PC words little-endian and console words big-endian. A differing field must round-trip through the editor's value codec on each side. The incoming value must also encode on the destination. For example, Wii stores true in the first byte at +0x5F0, +0x5F4 and +0x62C. Xbox 360 skips those three flags because their encoding is unconfirmed. Invalid choices and nonfinite floats stay excluded.

Each selection writes four bytes in the target representation. References, script IDs, identifiers, derived words, accuracy curves, child data and the extra Wii header tail stay native. After resizing and insertion, the converter locates the weapons again by pool index and checks their names and every editable scalar against the expected target, including unchecked fields. Portable patches without a base omit weapons.

### Importing menu settings

[WaWMenuImport](../FastFileLib/WaWMenuImport.cs) reads menu definitions from verified lists and supported standalone records using the [platform menu layouts](Menu_Parsing.md). It compares local menu names case-insensitively. A shared menu slot uses the original definition and sees its changes. External definitions, unresolved names and duplicate matches stay excluded. A portable patch without a target base omits menus.

- The converter matches a control using its name, type, group and Dvar. If the layouts differ, the identity must be unique on both sides and have a name or Dvar. Anonymous or repeated controls require matching declared item counts and the same ordered slots and identities. This matters for `ingameoptions`, which contains 64 items in the tested PS3 patch and 68 on Xbox 360.
- Rectangles and foreground, background, border and outline colors apply to both menu and item windows. Menus also support focus color, disabled color and full screen. [WaWFixedMenuEdit](../FastFileLib/WaWFixedMenuEdit.cs) validates the numbers and encodes them in the target representation. Wii colors round to RGBA bytes and the full-screen flag uses one byte. The review shows the value that will be stored.
- Text, literal text expressions, menu open/focus/close/escape scripts and item actions, accept, focus, selection and mouse handlers require an existing independent inline target string. Packed source strings can supply a resolved value. Missing fields, packed or shared target strings and replacements longer than 16,383 bytes stay excluded. Key bindings, runtime expressions, scripts inside other structures, materials, fonts and sound pointers remain native.
- Selected strings are written in serialized order with a NUL terminator. Block 4 relocation replays alignment between individual strings and subsequent item arrays, updates recorded packed pointers and verifies untouched strings. A fresh walk checks supported controls and fields, including unchecked values. The converter does not execute actions, translate platform commands or resolve new runtime dependencies.

### Offline conversion checks

| Source → target base | Selected imports | Reopened records |
|---|---|---:|
| PS3 → Xbox 360 `patch_mp` | 2 raw replacements and 8 additions. All 55 Xbox weapons and 22 models remained. | 372 |
| Xbox 360 → PS3 `patch_mp` | 12 raw files and 1 localized value | 392 |
| PS3 → PC `patch_mp` | 31 raw files, 136 localized values and 3 tables | 195 |
| PS3 → Wii `code_post_gfx_mp` | 275 changes. Four shared localized values and three tables used by other target records stayed protected. | 3,923 |

[Menu import tests](../FastFileCLI.Tests/WaWMenuImportTests.cs) check all 16 platform pairs with shared menu slots, growing and shrinking strings, aligned controls, packed references and a later raw resize. Offline menu changes on copies of PS3 `patch_mp` (381 records), Xbox 360 `patch_mp` (364), Wii `common_mp` (6,263) and PC `patch_mp` (27) reversed to each original decompressed zone byte for byte. PC used a temporary source with known label, action, rectangle and color changes.

[Weapon import tests](../FastFileCLI.Tests/WaWWeaponImportTests.cs) compare every output zone byte across all 16 platform pairs and check cancellation, incompatible fields and missing weapons. In a temporary PS3 `patch_mp` copy, three values on `30cal_bipod_mp` were changed. Importing those values into Xbox 360 `patch_mp` reproduced the expected 364-record zone byte for byte. Separate damage imports reopened on Wii `common_mp` (6,263 records), PS3 `patch_mp` (381) and PC `patch.ff` (214, using a PC `syrette` edit).

The [platform matrix tests](../FastFileCLI.Tests/WaWTargetPatchTests.cs) cover all 16 source and target combinations, including same-platform imports. [Xbox tests](../FastFileCLI.Tests/WaWXbox360AssetTests.cs) reverse a raw resize and addition around a shared model material pointer. [Shared table tests](../FastFileCLI.Tests/WaWFixedLayoutSaveTests.cs) check that a table reshape cannot break a localized value. These checks cover offline structure and content. Game startup, script execution and retail acceptance of unsigned files remain unverified.

## WaW patch rebuilds

[WaWPatch](../FastFileLib/WaWPatch.cs) reads only catalogued bodies with verified boundaries. [ZoneBuilder](../FastFileLib/ZoneBuilder.cs) writes the target asset table, raw files, localized strings, optional string tables and one empty rawfile containing the zone name. The new script-string list is empty. The target reader checks the footer, asset counts, raw payloads, localized names and values, and table dimensions and cell values before compression. PS3 additionally runs the structural validator.

The WaW payload size includes the 16-byte XAssetList. The declared end is `ZoneSize + 0x28` on Wii and `ZoneSize + 0x24` on PS3, Xbox 360 and PC. PC and Wii patch outputs use a null pointer for the empty script-string list and end at the footer. Xbox 360 updates rebuilt for Xbox 360 retain their original single-stream framing. Fresh unsigned Xbox 360 and PS3 outputs use block framing.

The block 4 calculation counts eight bytes per pool record, rawfile names and buffers, localized strings and the footer name and empty buffer. Rawfile and localization headers use temporary memory. String table headers and pointer arrays begin at four-byte-aligned block addresses. This alignment adds no serialized bytes. PC and Wii rebuilds keep same-platform temporary and vertex allocations. Cross-platform builds use the raw-only sample values of `0x1C` and zero respectively. Those values are an inference for portable patches with tables and localization.

## WaW String Tables

PS3 type `0x23`, Xbox 360 type `0x22` and Wii type `0x21` use a 16-byte big-endian StringTable header. PC uses type `0x21` with little-endian fields and cell pointers.

| Header offset | Field |
|---------------|-------|
| `+0x00` | Name pointer |
| `+0x04` | Column count |
| `+0x08` | Row count |
| `+0x0C` | Cell array pointer |

For an inline name and array, the NUL-terminated CSV path follows the header, then `rows × columns` four-byte cell pointers in row order. A `0 × 0` table has only the header and path in the packed file. The inline cell strings follow the array. A zero cell pointer consumes no bytes. `0xFFFFFFFF` consumes one string through its NUL. Shared references use stream offsets and consume no string bytes at this position.

For a shared cell, subtract one from the stored pointer. The high three bits select the stream block and the low 29 bits give its offset. The editor tracks block 4 string starts while reading the script strings, asset records, and supported asset bodies. All four WaW platforms support `localize`, `rawfile`, and `stringtable` in verified layouts. Block 4 alignment does not advance the packed file cursor. Range verification stops at the first unsupported body.

On all four WaW platforms with verified allocation tracking, [WaWStringTableEditor](../FastFileLib/WaWStringTableEditor.cs) identifies an edit by asset pool offset and zero-based row-major cell index. The PS3 save plan applies these edits after raw file resizing and placement removals. It checks the original values at the new file offsets, writes replacement strings in loader order, and updates the zone length, block 4 allocation and affected packed pointers. Editing a shared cell gives it private inline text. When an inline owner changes, other table cells using its text get their own copies. A remaining reference from another kind of asset into the replaced text blocks the save.

The Xbox 360 reader checks packed cells against strings already loaded in block 4. It tracks strings used by other asset types separately so the editor can flag their owners as read-only. The writer replays block alignment and translates pointers at recorded fields only. It rejects incomplete walks, unresolved or forward string references, allocation failures and unexpected changes to asset identities or other cell values. In the four available Xbox 360 patch variants, the 128-byte aligned loaded audio payloads account for the declared 0x53000 bytes in block 5. This block assignment is inferred from those files.

Offline checks changed private values in all three tables per Xbox 360 patch, reopened the FastFiles and reversed the edits to recover identical decompressed zones. Separate edits detached shared cells in the leaderboard and map tables. PC and Wii checks changed and reversed 6,559 private cells across 75 tables and 11,642 independent localized values. The eight zones matched their original bytes. Separate localization checks also restored all 898 editable strings in PC `credits.ff` and 1,829 in Wii `common_mp.ff`. The reverse operation looked up each localized entry by pool index after table growth moved the later headers. Separate edits detached 29,293 shared cells. Restoring a value after saving a detached cell does not recreate the packed reference. WinForms checks covered pending edits, revert, save and reopen on PC `mp/playerstatstable.csv`, `maps/collectiblestable.csv`, `mp/zombiemode.csv` and Wii `mp/statstable.csv`, `mp/leaderboardlookup.csv` and `mp/didyouknow.csv`. The last table is followed by materials with shared names. These tests do not establish retail game compatibility.

The writer preserves dimensions, distinguishes null pointers from empty inline strings and checks every cell after reading the result back. The reader limits apply to edits too. Each cell allows up to 16,383 Latin-1 characters without embedded NUL. Inline text including terminators must fit within 8 MiB per table.

### WaW PS3 asset range verification

`ffcli report` and the editor's Asset Pool use the same verifier. The CLI prints the number of verified ranges, the packed zone end, and the block-4 cursor against the header size. Add `--asset-ranges` to list each verified record's type, pool offset, and packed zone range. A verified end is exclusive. If verification stops, the next record has a known start and an unknown end.

Asset names come from inline strings and resolved packed references. The Asset Pool shows FX basenames and labels comma-prefixed entries as named references. The full FX path is searchable and available on hover. The CLI reports the stored name. The editor reads inline localization keys at verified record boundaries, including keys with hyphens such as `PATCH_STG-44_UPGRADED`.

| Asset | Fixed header | Inline data read |
| --- | --- | --- |
| Menu list | `0x0C` | Name, menu pointer array, and inline menus |
| Model pieces (`0x00`) | `0x0C` | Block 4 header, name, array of `0x10`-byte pieces and nested model pointers |
| Pixel shader (`0x07`) | `0x14` | Name and optional program, same layout as a TechSet pixel shader |
| Vertex shader (`0x08`) | `0x0C` | Name and optional program, same layout as a TechSet vertex shader |
| Loaded sound (`0x0C`) | `0x28` | Name, optional audio buffer and trailing word table |
| Pack index (`0x24`) | `0x1C` | Name and array of 12-byte archive entries |
| Menu | `0x138` | Window and script strings, key handlers, expression tokens, and `0x1D8`-byte items |
| XAnim | `0x5C` | Name, bone script-string IDs, notetracks, optional root-motion data, and track data arrays |
| Effect | `0x24` | Name and `0x100`-byte elements followed by samples, visuals, effect-name references, and trail data |
| Impact effect table | `0x08` | Name and 16 records with 35 effect pointers each |
| Sound alias list | `0x0C` | Name and `0xB8`-byte aliases followed by their strings and optional sound files |
| Sound driver globals | `0x5C04` | Inline name |
| XModel | `0xD4` | Skeleton arrays, `0x50`-byte surfaces and their buffers, materials, collision data, physics geometry and constraints |
| Physics preset | `0x30` | Name and sound alias prefix |
| Physics constraints | `0x988` | Name, then strings and material references from 16 embedded `0x98`-byte records |
| Material | `0xD0` | Name, TechSet pointer, `0x10`-byte textures, constants, and state-bit pointers |
| Image | `0x34` | Name at `+0x30`, followed by any non-streaming payload |
| Common world (`com_map`) | `0x40` | Name, primary lights, and two grid arrays |
| Graphics world (`gfx_map`) | `0x330` | Name at `+0x04`, indices, cells, lights, vertices, visibility, and draw data |
| Game world (`game_map_sp`, `game_map_mp`) | `0x2C` | Name, path nodes, links, visibility, and node trees |
| Collision map (`col_map_sp`, `col_map_mp`) | `0x14C` | Collision geometry, brushes, models, visibility, entities, and constraints |
| Light definition | `0x10` | Name and attenuation image |
| Font | `0x18` | Name, two materials, and `0x18`-byte glyph records |
| Weapon | `0x9AC` | Names, model and material references, effects, sound-name wrappers, accuracy graph points and flame tables |

TechSets use the layout below. Most fixed headers load in temporary block 0. StringTable headers, names, and persistent arrays allocate in block 4. Sound buffers and some surface vertex buffers consume file bytes in block 6.

Non-streaming images consume packed payload bytes in block 5 or 6. Streamed images allocate in blocks 2 and 3 with 128-byte alignment and store their pixels after the last asset body. The reader resolves those offsets when the asset ranges, both stream sizes, and the declared zone end agree. Mip sizing uses the embedded format, channel remap, dimensions, and mip count, with each cubemap face rounded to 128 bytes. Supported formats include B8, G8B8, A8R8G8B8, D8R8G8B8, DXT1, DXT23, and DXT45.

### WaW PS3 local content checks

The [catalog builder](../FastFileLib/WaWStringReferences.cs) distinguishes a verified byte range from a decoded definition. After shared strings, tables and aliases have been resolved, [WaWAssetContent](../FastFileLib/WaWAssetContent.cs) checks the records available to the caller. Full means the definition meets its type's local data checks. Metadata-only reads can yield lower coverage. The editor checks editing permissions separately. A top-level comma reference remains Partial even when its entire local stub was read. Nested references may have a known name while the referenced resource still lives in another FastFile.

| Data | What the reader retains and checks |
|---|---|
| Sound | Alias settings, subtitle, secondary and chain strings, file type, loaded buffer and table ranges, stream names and prime data. The alias words at `+0x68`, `+0x6C`, `+0x9C`, `+0xA4`, `+0xAC`, `+0xB0` and `+0xB4` retain their numeric values. Their meanings are unconfirmed. The five extra loaded-sound header words are also available as numbers. |
| Physics and destructibles | Preset flags, 16 constraint slots with target indices, positions, limits, damping, scale and material. A piece has five stages with health, flags, effects, sounds, notifications and model slots. The damage multipliers follow the stage array. |
| Menus | Item pointers preserve sparse slot numbers. Scripts, key handlers and statement tokens retain their fields and string sources. The type 6 list box spans `0x180` bytes with a column count at `+0x30`, 16 column slots at `+0x34`, a double-click script at `+0x134` and three materials starting at `+0x174`. Edit, multiple-choice and enum data use separate union branches. Expression storage and runtime execution are separate concerns. |
| Weapons and animation | Empty XStrings have resolved offsets distinct from missing bindings. The reader checks both flame tables by slot, accuracy knots, bone names, events, track groups and pose decoding. XModels expose declared counts, flags, LOD part masks, bone data, rigid groups and surface buffers. The audit reads vertex, skin and index data separately. |
| Rendering | Material tables and texture links, technique passes and arguments, shader programs, image mip and face spans, FX visual slots, samples and trails. A program with a named external shader has a local identity only. Water texture resources with unsupported layouts still prevent a full material result. |
| Common and game worlds | Primary lights, water cells, burnable cells and their 32-byte sample sets, navigation state, chains, visibility, path links and tree nodes. Branch children can be inline or packed pointers to another node, including a later root. Only exact block addresses resolve. Removed links occupy a separate tail after visibility bytes. |
| Collision and graphics worlds | The two readers share the block 4 plane registration. [Map tables](../FastFileLib/WaWMapTables.cs) decode rows on demand from the same decompressed zone. Collision data includes BSP nodes, leaves, brushes, borders, submodels, visibility, model transforms, dynamic entities and constraints. Graphics data includes sky, cells, portals, probes, light regions, shadow geometry and LOD ranges. Runtime allocations remain separate from file offsets. |

These checks do not prove every numeric field's meaning, every shader's behavior or the availability of external files. See the [sample audit](WaW_PS3_Asset_Decoding_Audit.md) for tested coverage. The [OpenAssetTools T4 structures](https://github.com/Laupetin/OpenAssetTools/blob/main/src/Common/Game/T4/T4_Assets.h) are useful for field names. PS3 sizes, array counts, big-endian values and pointer handling follow the console layout.

### WaW PS3 standalone asset readers

The BLUS30192 single-player and multiplayer dispatchers select 32 of the 37 database IDs. Both skip `ui_map` (21) and `aitype`, `mptype`, `character`, `xmodelalias` (30–33). See the comparisons at SP `0x001C8F98..0x001C908C` and MP `0x0023E390..0x0023E484`, and WaW Online Research's `ghidra/reports/sp/typed-asset-pointer-loaders.md` and `asset-dispatch-followthrough.md`. When one of the five IDs appears with an inline body marker, the validator reports `asset-no-loader` at the pool record and leaves the rest unverified.

- **Model pieces** use a four-byte-aligned header in block 4. The name, count and array pointer are at `+0/4/8`. Read the entire array before following the XModel pointer at the start of each piece. The other three words remain raw. The collision map reader shares this layout. MP `Load_XModelPieces` starts at `0x00234578`.
- **Pack indexes** use a temporary header with the name followed by magic, timestamp, entry count, alignment, data start and array pointer. When the pointer is present, the loader reads `count × 12` bytes in block 4. MP `Load_PackIndex` at `0x0022D898` confirms the count at `+0x0C` and pointer at `+0x18`. The hash, stored offset and size labels follow the [T4 pack structures](https://github.com/Laupetin/OpenAssetTools/blob/main/src/Common/Game/T4/T4_Assets.h#L4160-L4181) and [entry array rule](https://github.com/Laupetin/OpenAssetTools/blob/main/src/ZoneCode/Game/T4/XAssets/PackIndex.txt). The viewer preserves the stored units.
- **Loaded sounds** use the same reader as sound alias children. When `+0x24` is populated, `+0x04` gives the audio byte count in block 6, aligned to 128 bytes. A nonzero pointer at `+0x20` adds the number of block 4 words specified at `+0x1C`. Later aliases can target the loaded sound's pool slot.
- **Standalone shaders** use the [TechSet shader reader](#waw-console-techsets). A later pass can use the pool slot of an earlier shader of the same stage. A missing program pointer with nonzero size is rejected.

Double-click a record in its tab or **Asset Pool** to inspect the stored fields. The standalone sound viewer also provides playback and MP3 export when audio is available.

### WaW PS3 image levels and faces

The [image reader](../FastFileLib/WaWPs3AssetReader.Models.cs) uses the RSX texture descriptor in the `0x34`-byte image header. The format at `+0x04` (masked with `0x9F`) and channel remap at `+0x08` determine the byte layout. The level count is at `+0x05`, the cubemap flag at `+0x07`, and the big-endian width, height and depth at `+0x0C`, `+0x0E` and `+0x10`. The name pointer is at `+0x30`. See the WaW Online Research reports `ghidra/reports/mp/image-asset-layout.md` and `ghidra/reports/sp/image-asset-layout.md` for the sizing routine.

Each face contains the declared mip levels in order, starting with level 0. Halve each dimension with integer division, clamping to one. B8, G8B8 and the two 32-bit formats consume 1, 2 and 4 bytes per texel respectively. DXT uses whole 4 × 4 blocks, including at 2 × 2 and 1 × 1. DXT1 uses 8 bytes per block and DXT3/5 use 16. Only the complete face is padded. For example, a 16 × 16 DXT1 cube with five levels uses offsets 0, 128, 160, 168 and 176 within each 256-byte face.

[WaWModelImage.DecodeMip](../FastFileLib/WaWModelImage.cs) reads `FileOffset + face * FaceStride + Mips[level].Offset`. Faces 0–5 follow file order. Swizzled texel addressing uses each level's dimensions. The Images tab includes embedded definitions under their owning asset and keeps the original pool indices unchanged. The Materials viewer uses the same decoder. **Ignore alpha** affects only the preview. The selected PNG retains its original alpha. Volume textures, unsupported pitch or remap combinations, and unresolved streams have no pixel preview.

#### Replacing a texture from a PNG

Double-click a local image in **Images** or **Asset Pool**, or select a binding in **Materials → Textures**. Choose **Replace from PNG…** and supply a PNG with the dimensions of mip 0, even when viewing a smaller level. For a cubemap select the face first. The confirmation displays the encoded base level. **Replace texture** updates the open zone for every use of that image. **File → Save As** writes a verified copy.

[WaWImageReplacement](../FastFileLib/WaWImageReplacement.cs) checks the current descriptor and original face bytes before applying. The [encoder](../FastFileLib/WaWModelImage.Encoding.cs) rebuilds exactly the stored levels, area-averaging each channel independently, including edges at odd dimensions. It leaves the header, other faces and PS3 alignment padding untouched. PC and Wii use [native encoders](../FastFileLib/WaWModelImage.NativeEncoding.cs) and [fixed-layout saving](#waw-fixed-layout-saves). The PS3 save plan accepts edits in delayed image streams only at an original verified face offset with the exact unpadded chain length.

| Stored format | PNG conversion |
|---|---|
| B8, G8B8 | Grayscale, with alpha retained in G8B8 |
| A8R8G8B8, D8R8G8B8 | Full RGB with alpha in A8R8G8B8. D8R8G8B8 preserves the unused byte. |
| DXT1 | RGB565 endpoints with 2-bit selectors. Alpha below 128 uses the transparent selector. |
| DXT3, DXT5 | RGB565 endpoints with 4-bit explicit alpha or interpolated alpha respectively. |

DXT compression is lossy. The editor preserves the existing channel layout. Supply packed maps with their channels already arranged for the shader. The encoder does not renormalize normal maps or apply color-space conversions.

Menu item type 6 loads a `0x180`-byte list box. Its inline action string at `+0x134` precedes three optional materials at `+0x174`, `+0x178`, and `+0x17C`. The item expressions follow this payload.

For PS3 multiplayer menus, `ui_mp.ff` supplies base definitions and `code_post_gfx_mp.ff` supplies localized text and button textures. Item backgrounds use the material pointer at window offset `+0xA4`, including packed references to earlier item fields in block 4. The preview uses the material's color texture or its sole image. See [Menus tab](Menu_Parsing.md#menus-tab) for dependency loading and visibility.

The reader reaches the declared block 4 size for the retail PS3 multiplayer patch (381 records), `code_post_gfx.ff` (3,143), and `code_post_gfx_mp.ff` (3,614). The multiplayer patch ends at file offset `0x2685BE` after the empty `patch_mp` rawfile and its buffer NUL.

The [shared-name rawfile samples](#waw-ps3-rawfile-with-a-shared-name) also verify through the final record and match the declared block 4 size. After a rawfile resize, the tool recalculates the block 4 size, including downstream alignment.

#### WaW PS3 rawfile-only block 4 repair

Some custom builds store the entire unpadded zone length in the block 4 word at `0x18`. In a zone containing only inline rawfiles, with no script strings, block 4 holds the pool, names and payloads including their terminators. The 52-byte zone header and the 12-byte temporary header of each rawfile are outside that allocation. Count the final empty rawfile when calculating the excess.

The reader reports `block4-whole-zone` only after all records have been read, with inline names and payloads, no delayed image bytes and an empty extensionless footer. The body end must equal both the declared block 4 size and the XFile size plus `0x24`. The difference from the measured allocation must equal `52 + 12 × record count`. Unrecognized size discrepancies still fail validation.

**File → Save As** corrects this layout without requiring a payload edit. The editor checks the original bytes, writes the measured allocation as a big-endian word and verifies the reopened copy. Rawfile edits also recalculate the allocation. The verified save rejects output that still contains the whole-zone size.

#### Saving WaW PS3 edits in the editor

See the [operation and save timing table](WaW_PS3_Editing.md#choose-the-operation) for immediate commands such as injection, space transfer and asset pool changes.

The editor keeps changes in memory until **Save** or **Save As**. This includes raw file text and allocation changes, supported weapon and menu edits, localization edits that fit their original allocation, and map entity, light and navigation edits. Material settings, shader literals, effect emitters, physics settings, sound mixes and animation timing use the same workflow.

**Save As** writes a separate FastFile and makes it the active document. Switching raw files keeps pending edits. Closing or opening another document prompts to save or discard them.

Open **File → Review changes** or click **Review changes** in the status bar. Filter by name, type or zone offset and select a row to compare the loaded and pending values.

Raw files and menu text open side by side with the full original and pending text. Each side has its own line numbers. Red minus signs mark removals and green plus signs mark additions. A replacement counts once on each side. **Previous change** and **Next change** jump between groups of consecutive edits and wrap at the ends. Scroll to see unchanged lines. The summary reports changes in trailing zero padding separately from script lines.

For raw files, select a changed row in the comparison and choose **Revert selected lines**. Use Ctrl or Shift to select several rows. This immediately restores deleted lines, removes added lines and replaces edited lines with their originals in memory. Unchanged rows in the selection are ignored. The file is unchecked so a subsequent whole-file revert cannot accidentally discard the remaining edits. If the restored text would exceed a pending explicit allocation, increase or revert that allocation first.

To discard entire edits, check their rows in the upper list and choose **Revert checked**. An explicit allocation change has its own row. Checked rows stay checked when filtered out. Closing the inspector cancels unapplied checkboxes. Any line reverts already applied stay in memory.

Use **Edit → Undo** (Ctrl+Z) or **Redo** (Ctrl+Y or Ctrl+Shift+Z) in the main editor. History covers pending WaW PS3 edits including map changes and inspector reverts. Consecutive typing in one document groups until a 750 ms pause. A new edit after undo clears redo. History keeps up to 100 steps, trimming older steps when retained text and byte patches exceed 64 MiB while keeping at least the most recent step. Successful saves, structural rebuilds and reloading or closing the file reset history. A failed save leaves edits available.

The inspector groups values that must be restored together, such as an animation's frame rate and frequency, a single emitter's settings or one placement's transform and associated collision. Weapon fields, navigation links, raw text and explicit allocations can be reverted independently. When restoring a longer script, also revert its allocation if the original text no longer fits. A placement hidden by a pending removal keeps its pose edit until reverted or saved. Operations that immediately rebuild the zone already require pending changes to be saved first.

**Save** preserves a raw file's existing allocation when the edited text fits. Larger text requests a verified resize automatically. Use **Resize Raw File** to set a specific allocation or reclaim trailing padding. The CLI's `patch` command resizes to the supplied length by default. Use `--keep-allocation` to pad a shorter replacement.

WaW PS3 reads inline raw file bodies in asset table order. Appending a payload at the end would put the next read at the wrong position. The editor and CLI keep every record in place in the table and resize the payload where the loader expects it. They apply all pending size changes in one pass over the source bytes.

File offsets move by the cumulative change in payload lengths. Block 4 addresses also account for alignment at each subsequent allocation. A one-byte increase can consume one byte of alignment padding and leave the next address unchanged. The loader records packed pointer fields as it reads each structure. Only these fields are eligible for updates. This includes nested collision brush references, game world path tree branches and graphics world portal targets. The editor checks the resized layout and compares the strings at their predicted addresses. It refuses incomplete walks and pointers into resized payloads.

The shared save service stages FastFiles alongside their destination and reopens them before replacement. It compares the complete decompressed stream to the supplied zone. For tools starting with a rebuilt zone, this check begins after asset selection and cannot find omissions from the rebuild.

WaW PS3 editor saves additionally use the strict frame reader and check the asset ranges and block allocations. The editor starts with the original working zone, records expected fixed edits and checks each reopened raw file replacement against its requested allocation and content. It pairs records by pool offset and type and computes the expected pointer updates again from the source. All remaining asset bytes, the table and trailing data must stay intact. The status bar reports the verified range count and the changes saved. A validation failure keeps the pending edits available for retry.

#### Portable localized strings and string tables

On WaW PS3, Xbox 360, PC and Wii, **Asset Pool → Edit assets → Export portable asset** writes resolved text to `.waw.json`. The same actions accept MW2 PS3 `.mw2.json` files with the [shared JSON format](MW2_PS3_FastFile_Format.md#restructuring-localized-strings-and-string-tables). **Import new localized string or table** adds a distinct name. **Replace from portable asset** requires the same name and type and can change a table's dimensions. **Edit and resize localized string** changes an editable value directly. Structural changes require a clean standalone document and confirmation to save immediately.

The destination writer builds its own pointers, table layout and byte order. WaW preserves null cells separately from empty strings and accepts Latin-1 cell text. MW2 requires non-null ASCII cells for hashing. A WaW table name must end in `.csv`. Unresolved references cannot be exported as portable text. Existing serialized body actions remain available.

#### Changing the WaW PS3 asset pool

The [injection walkthrough](WaW_PS3_Editing.md#where-the-bytes-move) diagrams the table and body insertion points. The [worked example](WaW_PS3_Editing.md#worked-example) accounts for each byte of a new GSC and distinguishes file growth from block 4 allocation.

Use **Asset Pool → Edit assets** to add a raw file or localized string. Select a verified row to rename, remove, export or replace its serialized body. **Resize raw file** uses the same pending edit as the Raw Files tab. Pool changes, raw file injection and expanding a localized string beyond its original allocation require a clean document. The editor asks before saving structural changes immediately. Use **Save As** first to work on a copy.

[`WaWPs3ZoneRebuilder`](../FastFileLib/WaWPs3ZoneRebuilder.cs) selects the PS3 layout for the [shared rebuilder](../FastFileLib/WaWZoneRebuilder.cs). It takes one edit at a time. Pass the current asset body's zone offset and use the returned zone for the next operation. For a new asset the reader inserts an eight-byte type and pointer record before the final empty raw file marker, with the body in matching load order. A zone without a marker gets the new record at the end. The reader keeps the existing script string table. The first pool slot starts at the script table end in the file and at its four-byte aligned position in block 4.

[`WaWBlock4Relocation`](../FastFileLib/WaWBlock4Relocation.cs) accounts for the table size change, then recalculates alignment and body allocations in load order. It translates recorded references to retained pool slots, strings and nested data. A surviving pointer into a removed slot or replaced allocation stops the operation. So do shared names, duplicate names of the same type, attempts to remove the footer and changes that would discard a separate runtime or data allocation.

The new XFile size includes the asset list and delayed image data and excludes trailing padding. After reading the result again, the rebuilder checks the record count, block 4 end, retained names, string addresses, bytes of each retained body after pointer updates and the entire streamed tail. The editor then stages and reopens the output through `WaWPs3VerifiedSave`.

**Export asset body** writes the exact range from the body start up to its exclusive end. Keep the `name.type.asset` suffix for import. Import and replacement accept a single self-contained PS3 body, including its stored name. A body that depends on another pool slot, shared string or separate stream can be exported for inspection but cannot be imported independently. Script string IDs must already match the destination table. Named links in scripts and other assets are left unchanged, so check those references after a rename or removal. Structural verification cannot establish in-game behavior.

#### Offline FastFile validation

Open **FastFileValidatorGUI.exe**, choose **Tools → Validate FastFile…** in the editor, or use the standalone `ffvalidate` CLI. All three use `FastFileLib.WaWBootDiagnostics` with the shared console reader. The `WaWPs3Validator.Validate` entry point retains its PS3 behavior. Choose one saved World at War PS3 or Xbox 360 FastFile or zone and select **Validate**, or run `ffvalidate patch_mp.ff`. This checks the file structure, asset ranges, seven memory blocks, known packed pointers and script sources.

**Game folder…** selects a directory to search recursively on each validation. You can also drop the folder into the window. Both Windows interfaces remember the folder in `%LOCALAPPDATA%\CoD-FF-Tools\validator-game-folder.txt`. **Clear folder** forgets it. The CLI only searches a folder supplied with `--game-folder`.

**Boot diagnostics** groups findings by evidence. Errors identify failed checks. A likely cause links a missing script to its removal from the original. Runtime clues match filenames in a supplied log. Unverified references need more information. A partial load set alone cannot establish a missing dependency. Repeated unverified script issues are abbreviated in the initial view. Search by code or use **Script checks** for every occurrence. Static GSC/CSC parsing ignores trailing NUL padding in fixed-size allocations and still diagnoses a NUL followed by more source bytes.

After a supported WaW console save the editor checks the saved file in the background. **Validation** shows a summary for that saved version. Save As uses the prior file for comparison when available. An in-place FastFile save can use the existing `.ff.bak`, which might predate several edits. The Windows converter checks successful console output against the target base when one was used. These checks neither undo a completed save nor prove a successful launch.

**Show optional checks** includes these independent inputs.

| Option | How to use it |
| --- | --- |
| Intended console / `--target ps3` or `--target xbox360` | Flag a detected platform mismatch. Detection uses container framing and zone header conventions. A zone alone may lack a unique platform identifier. |
| Working original / `--original` | Supply a known working copy of the same patch and platform. Compares sizes, counts, allocations and errors. A complete walk of both files enables matching by type, name and occurrence. Raw files compare payloads. Other serialized records can change solely because addresses moved. |
| Emulator log / `--log` | Choose a plain text RPCS3 or Xenia log. The last 4 MiB are searched for up to 12 recent error lines naming the patch or related scripts. Logs can refer to earlier runs. Only matching excerpts are included in findings. Review paths, source and log excerpts before sharing JSON. |

**Add companion files…** supplies additional FastFiles or zones. **Choose source zone…** checks a rebuilt FastFile against the exact decompressed bytes used to build it. For a zone input, **Choose comparison zone…** compares two saved zones. Collapsing the options keeps the selections active. Changing the input clears manual selections and the complete-set flag while keeping the game folder.

The standalone GUI accepts one file path at startup. In either window, **Overview** groups unverified references. **All results** lists individual issues. **Errors only** includes missing assets in a complete load set. **Script checks** shows source diagnostics. **Asset references** includes the providers of resolved assets. **Save JSON…** always exports the complete report using the CLI schema, regardless of the current filter.

Xbox 360 uses its native asset IDs, allocation cursors and pointer checks. Unsigned block builds use the console frame reader, and single-stream updates use the zlib reader with a checksum check. Signed Xbox files use the existing decompressor. Signature and full container verification remain incomplete. The PS3 delayed-image size calculation does not apply to Xbox 360. Nonempty Xbox blocks 2 or 3 remain unverified. Automatic companion selection on Xbox uses the PS3 startup filenames as hints, with each candidate checked for console compatibility.

The unsigned PS3 container check requires `IWffu100`, big-endian version `0x183`, valid length-prefixed zlib or stored frames, and a `0x0001` end marker followed by optional zero padding. It reads frames in order and fails at the first broken frame. In the zone, `DB_AllocZoneMemoryBlocks` consumes seven block sizes from the 36-byte XFile header before the loader walks the 16-byte XAssetList. `ZoneSize + 0x24` must reach the end of the asset bodies and streamed data. Older tool-built rawfile zones that excluded the full 52-byte header produce a legacy-size warning. New WaW PS3 builds include the XAssetList in `ZoneSize`. These checks run independently of the optional zone comparison.

```powershell
ffvalidate patch_mp.ff --game-folder "D:\WaW\USRDIR"
ffvalidate patch_mp.ff --target xbox360 --original clean/patch_mp.ff --log xenia.log --json
dotnet run --project FastFileValidator -- "patch_mp.ff" --expect-zone "patch_mp.zone" --provider "common_mp.ff" --json
```

**Automatic selection.** The validator uses two BLUS30192 startup request tables documented in WaW Online Research. See `ghidra/reports/mp/map-asset-override-boundary.md` at `0x008627C4` and `ghidra/reports/sp/bone-resource-loading-lifecycle-20261028.md` at `0x008A3D3C`.

| Input | Candidate FastFiles, excluding the input |
|---|---|
| Multiplayer startup file | `code_post_gfx_mp`, `patch_mp`, `common_mp`, `patch_ui_mp`, `ui_mp` |
| Single-player startup file | `code_post_gfx`, `patch`, `common`, `patch_ui`, `ui` |
| Recognized map, map patch or loading screen | First three startup files for the mode and the same map's `_load`, `_patch` and base files |

The map rules use `mp_` for multiplayer and `nazi_zombie_` for Zombies. Campaign names require a matching world definition. Map selection omits UI files because they can be released at a level transition. The lists describe possible providers. They cannot establish which files a running game loaded or which conflicting definition won.

Only `.ff` candidates under the selected folder are considered automatically. Matching ignores case and Windows copy suffixes such as ` (1)`. A manual selection overrides discovery for that zone name. If multiple compatible copies remain, choose one manually. For an unrecognized input name, add companions manually and clear the folder to skip discovery. **All results** and JSON `report.companionSearch` show selected paths, names with no compatible copy and incompatible files skipped. An unavailable candidate such as an optional map patch does not by itself fail validation. Folder selection never asserts that the load set is complete.

Repeat `--provider` for each base or patch file loaded alongside the input. With a partial set, references without a matching provider are **unverified**. Set `--complete-load-set` only when the supplied files cover the intended load set. References still absent from the verified provider definitions are then **missing**. A provider must pass the same structure and known packed pointer checks as the input to supply definitions. If a provider fails these checks or the input asset walk stops early, unresolved references remain **unverified**.

The JSON output is versioned under `schemaVersion` and includes `report.status`, `report.platform` and `report.boot` with findings and optional comparison details. Exit codes are `0` for passed checks, `1` for failures, `2` for command usage errors, and `3` for incomplete checks. A passing result covers only the checks listed in the report.

**Zone reads.** The shared asset reader walks the table in order. A failed bounded read reports the record, type, cursor and requested size where available. An unrecognized layout stops the walk with incomplete coverage. **All results** and the CLI show the required and declared bytes for each block. In JSON, `report.structure.blocks` marks a partial calculation with `complete: false`. A complete calculation can still report a size error.

| Block | XFile size field | How the validator calculates usage |
|---|---|---|
| 0 | `0x08` | Peak temporary space. The 16-byte XAssetList stays live. Asset headers align to 4 bytes and shader programs to 16. Popping a nested frame restores the enclosing cursor. |
| 1 | `0x0C` | Runtime arrays for materials, navigation, collision, visibility and lighting. Non-null fields reserve aligned space without consuming file bytes. |
| 2, 3 | `0x10`, `0x14` | Delayed image data. Image location at `+0x12` selects block 2 for location 1 and block 3 otherwise. Mip chains align to 128 bytes per face. |
| 4 | `0x18` | Script strings, asset table, inline strings, arrays and insertion slots, including padding for each allocation. |
| 5 | `0x1C` | Immediate image data at location 1, aligned to 128 bytes. |
| 6 | `0x20` | Other immediate images, streamed model vertices, world layers and sound buffers. Vertex data aligns to 16 bytes. Sound buffers align to 128 or 2048 bytes depending on the layout. |

The validator checks each block separately. Blocks 0, 1, 5 and 6 allow spare capacity. Fully read blocks 2, 3 and 4 must match their declared sizes, with a warning for the recognized legacy rawfile layout in block 4. The first overflow in a tracked allocation identifies its source offset. A runtime size that cannot fit a 32-bit unsigned value stops accounting for that block.

**Packed pointers.** For an ordinary packed word, the high three bits of `pointer - 1` select the block and the low 29 bits give the byte offset. The validator simulates the following operations in load order. It keeps the original zone bytes intact.

| Operation | What the validator requires |
|---|---|
| Load an inline asset | `0xFFFFFFFF` reads a child definition. `0xFFFFFFFE` also reserves one aligned four-byte insertion slot in block 4 before the read. A zero field supplies no definition. |
| Publish a definition | After the child loads, its persistent pointer field and any insertion slot refer to the same definition. Temporary block 0 fields have no persistent slot. A completed top-level asset fills the pointer half of its eight-byte XAsset entry. |
| Resolve an alias | The target slot must already contain a definition of the expected type. A field loaded through another alias retains the original definition. Forward, self, empty and wrong-type targets fail even if the address fits the block. Shader program aliases must match the stage and byte count. |
| Resolve a direct pointer | Techniques, vertex declarations and shader literals require an earlier object of the right kind. Tracked model buffers and material tables must cover the requested elements. Streamed secondary model vertices use 16-byte alignment in block 6. Other tracked arrays use their block 4 layout. |

**All results** and the CLI show separate counts for asset table aliases, nested aliases and direct data pointers. In JSON these are `report.structure.verifiedAssetAliases`, `verifiedNestedAliases` and `verifiedDirectPointers`. The total `report.verifiedPackedPointers` also includes verified strings. A checked string that resolves only in a later asset is an error. A provider has its own slot table. External named references are handled separately.

An `asset-alias` error identifies the referring record, expected type, pointer and target address. A `pointer-target` error means that a direct reference passed the block bounds check but lacked matching data of the required size. The issue's `zoneOffset` locates the referring field in the decompressed zone. These checks cover known fields. Some arrays still receive only range and alignment checks. The validator cannot guarantee a successful game load.

**Corruption tests.** Run `dotnet test FastFileCLI.Tests/FastFileCLI.Tests.csproj --filter FullyQualifiedName~WaWAssetDependenciesTests` to exercise the synthetic fixtures. The recompression cases validate a clean FastFile, change one pointer in a copy of the zone, then rebuild the FastFile through the shared save service. They require a readable container and the same failure code, pointer and zone offset as direct zone validation.

**Research references.** In WaW Online Research, see `ghidra/reports/sp/high-confidence-asset-and-animation-identities.md` for `DB_InsertPointer` (SP `0x001D8350`), `DB_ConvertOffsetToAlias` (`0x001D8428`), `DB_ConvertOffsetToPointer` (`0x001D8470`), `DB_PushStreamPos`, `DB_PopStreamPos`, `DB_AllocStreamPos` and `DB_IncStreamPos`, and `clipmap-model-and-fastfile-helpers.md` for `DB_AllocZoneMemoryBlocks`. BLUS30192 SP loader addresses include `0x1A15DC` for XAssetList, `0x1A4F80` for image routing, `0x1A4E7C` for vertex data and `0x1A5414` and `0x1B83C8` for sound buffers.

#### Zombies gameplay script edits

`WaWZombieGameplay.Inspect` requests argument spans for parsed `set_zombie_var` calls in GSC and CSC scripts. It accepts custom paths and function names. Each active occurrence has its own position and ordinal. Literal keys link to direct `level.zombie_vars["key"]` reads, writes and compound updates across the loaded scripts. The editor skips scripts with parser diagnostics and duplicate paths. Comments, developer blocks, function handles and function definitions are excluded. Computed arguments without a safe edit target remain visible. Text offsets refer to decoded script characters.

Known names provide labels and ranges. Other literal defaults use integer, decimal, Boolean or plain string inputs. The standard helper's fourth argument can mark a numeric input as floating point. Scalar values are displayed before division. Additional controls for logic outside the helper use the parsed functions and active tokens of `_zombiemode.gsc`, `_zombiemode_perks.gsc` and `_zombiemode_weapons.gsc`.

In the sampled PS3 DLC scripts, `set_zombie_var` checks `mp/zombiemode.csv` before writing `level.zombie_vars`. For known numeric rules and numeric defaults backed by a local table entry, a standalone call can retain the helper and assign the chosen value immediately afterward. The assignment preserves the divisor, including percentage growth divided by 100. Subsequent edits update that assignment. Other editable calls change the literal argument in place to preserve control flow. The CSV and any other FastFile stay untouched. External tables and later assignments can still change the result.

Perk prices use the named cases in the vending function. Where Juggernog directly sets both current and maximum health, the two matching literals change together. A custom mystery box price is assigned after the localized hint lookup, once the map or entity cost has been selected. It also updates the fixed refund in the teddy bear branch. The price control requires both sites. Movement fallback applies only when the movement Dvar is empty. Forced moves and conditional rolls remain distinct.

The editor checks the source again before editing, applies replacements in descending position order and reparses each changed script before presenting a combined review. Saving uses the existing pending raw-file path. These checks do not execute the retail VM.

The editor also enables `WaWZombieGameplay.Inspect` with `includeAssignments: true`. **Level variables**, **Level arrays** and **Local arrays** list direct assignments such as `level.teleport_cost = 1500` and `level.open_chest_location[0] = "chest1"`. Scripts with these assignments alone can open the **Gameplay variables** page. Each row edits one literal in one statement. A later write may reset it during play. Existing specialized controls retain ownership of their linked edits and helper overrides.

The reader accepts literal integers, decimals, booleans and plain strings. Paths can include nested fields and fixed integer or string keys. Computed values, variable indices, compound updates and loop headers are excluded from editing. The reference list follows direct paths across loaded scripts of the same kind (GSC or CSC) and scopes local arrays to their file and function. Dynamic indices, aliases and execution order remain unresolved.

#### Zombies weapons, box draws and power-ups

The gameplay category list comes from parsed calls, function bodies and map entities in the opened WaW PS3 file. A base map and its patch can contain different versions of the same script. Review the version the game will load. This editor does not combine their contents.

- Weapon prices come from literal registrations in `init_weapons`. The sampled registration helper reads columns 1 and 2 of `mp/zombiemode.csv` for price and ammunition. A local table value takes precedence over the argument. Edits insert or update a weapon-specific assignment before precaching, after the table lookup. Automatic ammunition uses half the price rounded up to ten. Grenades and upgraded refills can follow separate branches. Localized prompts and artwork remain unchanged.
- The starting weapon dropdown intersects literal map inclusions with weapon registrations. The editor adds a guarded grant and equip call in the initial player loop. This preserves the original inventory. A registration does not prove that an item is switchable or that a later script will keep it equipped.
- The three-argument inclusion helper supports an eligibility flag independent of registration. On older maps with the verified single-draw loop, the editor filters the final candidate array including bonus copies. It leaves the wall purchase registration intact. An enabled flag permits selection subject to other restrictions. Entry counts, bonus multipliers and limits are branch-specific. They cannot predict fixed odds without player inventory and runtime state.
- Power-up toggles guard individual inclusion calls. The editor rejects a pool with no regular drop because Carpenter can be rerolled. The random percentage describes the roll that bypasses the score requirement. The score increment, its growth and the round cap are separate. The stock comparison against 2 on a 0–99 roll permits 3 outcomes. A percentage edit uses a greater-than-or-equal comparison so 0 and 100 are both representable. On the sampled scripts, duration edits update the initial timer, actual effect wait and both HUD resets together.
- Wall buys are use triggers named `weapon_upgrade` with a weapon key. Within one verified entity list, the editor follows unique target links to model and brush entities. A missing, shared, cyclic or unsupported link blocks the group move. It validates the combined origin patch before staging any member. The group keeps its offsets and orientation. The operation does not rebuild walls, collision geometry or lighting. Use Changes to review each origin before saving.

#### Zombie spawn overlay

In the WaW PS3 Map Editor, **Scene → Zombie spawns** reads the current map's verified entity list. Orange points represent tagged zombie actors, purple points represent riser locations and blue points represent dog actors or spawn locations. The counts describe authored markers. They do not predict simultaneous enemies.

The overlay links each named info_volume target to matching spawner targetnames. It draws cyan boxes from the associated clip map submodel's local minimum and maximum corners transformed by the entity origin and angles. A zone may span several boxes. These are bounds and can include space outside the actual brush. Groups without verified volume links keep their original names. The zone manager uses the volume target plus the dog or rise suffix for additional locations. Older maps can use the volume name plus the zombie rise suffix.

Activation conditions come from parsed map scripts and entity links. A selected incoming rule draws an arrow from the occupied zone toward the destination when both anchors are visible. An array of flags on one adjacency requires all listed flags. Separate links can provide alternatives. Gold squares identify linked triggers, including doors connected by an intermediate model. A trigger's displayed cost comes from the entity and can be overridden by scripts. Use **Open script** to inspect a rule. Computed flags, missing scripts, player occupancy and runtime changes limit what can be inferred offline.

**Move** enables the existing entity origin drag for a selected point. Changes use the normal pending origin, review and verified save workflow. Moving an origin leaves zone links, activation scripts, path nodes and volume shapes unchanged.

#### Zombies doors and barriers

In **Map Editor → Scene → Doors and barriers**, select a square or click a visible inline door surface. Blue squares mark doors, orange squares mark debris, and purple squares mark repair goals. The default filter shows doors and debris. Choose **Rebuildable barriers** to inspect windows. Turquoise dots and lines identify parts linked to the selection. Double-click a row to center the view on its origin. Markers remain available for scripted models and surfaces without a unique brush association.

The WaW PS3 reader groups `trigger_use` entities named `zombie_door`, `zombie_double_door` or `zombie_debris` by their exact `target` within one verified `map_ents` body. The blocker scripts find parts by matching `targetname`. Double doors also look up leaves with the `_door` suffix. A `script_struct` named `exterior_goal` points to repairable barrier pieces and a possible repair location. The game creates the actual repair trigger at runtime. Electric doors, repair goals, unresolved models, mixed trigger types and invalid prices are view only.

**Apply** stages one price for every purchase trigger on the target. **Reset** restores the original values for each side. The price choices come from literal `add_zombie_hint` calls in the loaded GSC scripts. A custom amount may lack a prompt. Scripts and other FastFiles can override behavior or supply additional text.

The editor saves only existing `zombie_cost` fields and combines them with pending origin edits against the original entity offsets. It preserves the text allocation and trailing NUL. Projects store the entity text offset, target and amount and resolve the group again when opened. These edits leave collision, target links, activation flags and scripts unchanged.

#### Dvar references and edits

`WaWDvars` indexes named operations in GSC, CSC and CFG text from verified raw files. The script reader captures argument spans only when requested. A script fallback is the first direct `setDvar` after an `if (getDvar("name") == "")` guard for the same name. Disabled blocks retain their source positions and are excluded from the file default summary. The CFG reader separates commands outside quoted strings and comments. Menu references use the decoded item fields, actions and visibility comparisons. Names built at runtime and calls through wrappers can be absent.

Raw-file positions are character offsets in the current text. Menu offsets refer to serialized items. Optional version 1 SP or MP catalog registration addresses belong to the executable. Catalog loading checks the schema and entry count, retains duplicate sites and decodes signed register values and floating-point bits. The user chooses the catalog. Its origin and match to a retail build are unverified.

An edit checks the original occurrence against the current text, replaces one literal and reads it back before review. Numeric CFG declarations use their own bounds. An external catalog does not constrain writes. The ordinary pending raw-file save path handles allocation changes, relocation and verification. The game may override or reject an assignment.

#### Script discovery and restoration

The editor records character spans of closed `/# … #/` sections while parsing the decoded script. Developer function discovery parses the interior of the Zombies developer section separately. These declarations stay out of normal symbol resolution. CFG bindings are read as lines from named text assets. No discovery step executes script code.

Developer Content parses file-level developer sections as declarations and wraps in-function sections in a temporary function to parse statements. It translates positions back to the original source. String switch labels are grouped with their shared body. Direct `GetDvar` switches and switches immediately following the assignment of that read to a local can expose commands. Other disabled string cases remain available for inspection.

Easter egg discovery uses the open file's script workspace, including local functions, includes and qualified calls. It considers `main` and directly called functions. Evidence includes suggestive identifiers, a named target with input and a response, or matching literal event or flag names between a trigger and a responding function in the same script. Event receivers may differ. The explorer follows leading literal arguments into direct `GetEnt` and `GetEntArray` lookups by `targetname`, including a literal prefix plus a parameter. It cannot prove reachability or interpret dynamic construction, reassignment, runtime spawning or load order. Map jumps use an entity with an origin and the matching graphics world's entity text offset.

The solo menu looks for one standalone disabled zero-argument initialization call to the chosen script in server-side `main`. The target can be a qualified script or a local developer initializer. If the script is external, the user selects a provider with a unique matching rawfile. No map filename determines eligibility. The editor copies compatible disabled handlers into the calling script, leaving the original dispatcher disabled. Supported actions include points, power, perk arguments from the command switch, round advance with a matching disabled `kill_round` hook, and simple custom commands that print a literal. A missing round hook omits that action. The known Zombies handler conventions still matter. Script inspection covers more commands than the controller can run.

The controller checks co-op or player count, split screen, online and system link settings and requires one living player. The editor reparses the proposal before review. Removal recreates the proposal and requires an exact match, including the source identifier comment. Normal verified rawfile saving handles growth and relocation.

The WaW Online Research reports under `ghidra/reports/sp/` document input methods in `script-method-player-controls.md`, mode selection in `ui-frame-mode-dispatch.md` and the limits of the native developer UI evidence in `retained-devgui-path.md`. The controller and input timing are editor choices. Offline structure and syntax checks cannot establish in-game behavior.

#### Script reads

The validator checks every named GSC and CSC rawfile in the input, including scripts that a particular map or game mode may never request. It reads the source at the verified RawFile buffer, checks termination, parses declarations and statements, and reports the first syntax error per script. It follows includes, file-qualified calls and function handles through the supplied definitions, visiting only referenced provider scripts. Names are matched case-insensitively with normalized path separators. Developer sections are skipped after checking delimiters, nesting and forbidden `#using_animtree` directives. Some valid language constructs outside the supported grammar may produce diagnostics.

**Source diagnostics.** The CLI and both windows display the owning file, script name, one-based line and column, zone byte offset, reason and source excerpt. A caret marks the diagnostic position. JSON issues retain the original `message`, `line`, `column` and `zoneOffset`. The additional `scriptReason`, `sourceLine` and one-based `caretColumn` support displaying the excerpt without reopening the file. The reader uses Latin-1 byte positions, handles CR, LF and CRLF, expands tabs to four-column stops for display and clips long lines to at most 80 source characters on either side of the position. Exported reports can therefore contain script text.

**Static script checks.** After discovering the referenced files, the validator checks calls and handles against declarations in the target script and its direct includes. This allows forward declarations and cycles. A missing function is an error when the relevant definitions are available. An unavailable include, conflicting source versions or multiple matching imports can leave a target unverified. A missing script file becomes an error when the supplied load set is complete.

Unqualified calls also use the BLUS30192 binding names in `WaWScriptBindings.cs`. These come from the PS3 tables described in WaW Online Research under `ghidra/reports/sp/script-coverage-*.md`, `script-method-*.md` and `script-client-bindings.md`. Server and client globals have separate lists. Method names use a shared list. The lists combine SP and MP names because the zone alone does not establish the mode. A match cannot confirm the receiver type, mode availability or native parameter signature.

The reader tracks parameters, assignments and `waittill` output variables. It intersects assignments across continuing branches and switch exits, accounts for loops that might never enter, and checks reads in a `for` update after the body and `continue` paths. It checks assignment targets, reserved names, vector arity, simple constant vector types, literal false loop conditions, animation-tree declarations, and duplicate or misplaced switch labels. It does not evaluate arbitrary expressions, prove all control-flow paths or emit bytecode. Extra script arguments produce a warning because shipped scripts also use this pattern. Omitted parameters are allowed. Indirect calls such as `[[callback]]()` require a runtime value to resolve.

The BLUS30192 compiler diagnostics in WaW Online Research's MP and SP executables identify these error categories. The MP checks at `0x004A72E4` and `0x004A76CC` compare zero-based local and switch indices with 63 and 511. The offline reader checks a maximum of 64 simultaneously tracked locals and 512 labels per switch. The integer case range of −8,298,498 through 8,388,607 comes from the unsigned index comparison at MP `0x004BD608` and SP `0x00517B70`. The reader approximates variable lifetime without reproducing the compiler's internal slot allocation.

Script issues include `sourceFile`, `scriptName`, one-based `line` and `column`, and the byte offset in that file's decompressed zone. `parsedScripts` counts input sources that passed syntax checks. `providerScripts` counts additional sources visited. `scriptLinks` counts call sites and handles across these parsed files as `scriptTargets`, `nativeNames`, `unresolved` or `indirectCalls`. Repeated unresolved names can share one diagnostic. `scriptsChecked` remains false for retail compilation. An otherwise clean input containing scripts returns **Incomplete** because the offline parser cannot establish runtime load order, emit retail bytecode or execute the game. Saving continues to check the serialized structure independently of script diagnostics.

The loader references in WaW Online Research are `ghidra/reports/sp/image-asset-layout.md` (PS3 payload helper at `0x001A4F80`), `ghidra/reports/sp/high-confidence-asset-and-animation-identities.md` (packed offsets and aliases), and `ghidra/reports/shared/sp-loading-animation-references.md` (PS3 script loader at `0x00504748`, source buffer at `0x005089A8`, compiler at `0x005031F8`). These describe the reverse-engineered routines and their evidence limits.

In `com_map`, count/pointer pairs at `+0x08/+0x0C`, `+0x20/+0x24`, and `+0x38/+0x3C` describe four-byte-aligned arrays with strides `0x48`, `0x08`, and `0x0C`. Inline light definition names follow the light array in record order, using the pointer at light offset `+0x44`. Entries in the last array with a nonzero pointer at `+0x08` each load an aligned 32-byte payload.

A primary light stores its type byte at `+0x00` (0 unused, 1 directional, 2 spot, 3 point), linear RGB at `+0x08`, direction at `+0x14`, origin at `+0x20`, and radius at `+0x2C`. Spotlight outer and inner half-angle cosines are at `+0x30` and `+0x34`. The beam extends opposite the stored direction. The light name resolves to a `lightdef`. Its `0x10`-byte header stores the name pointer at `+0x00`, attenuation image pointer at `+0x04`, sampler byte at `+0x08`, and lightmap lookup start at `+0x0C`.

**Map Editor → Scene → Lights** shows local light positions and draws the selected light's cone or radius. The inspector shows attenuation image names, including reference-only images such as Der Riese's `falloff_linear`. Directional lights are available in the light list. The overlay leaves the baked preview lighting in place.

**Edit light** stages fixed-size `com_map` edits. Directional lights support RGB and direction, point lights support RGB, position and range, and spotlights also support direction and cone half-angles. The gizmo updates immediately. **File → Save** writes the primary-light record. Baked lightmaps and the prop light grid require a lighting rebuild.

In `gfx_map`, the world header loads in block 0. Names, cells, light-grid data, and most draw arrays use block 4. The primary vertex array aligns to 16 bytes in block 4. Its secondary buffer consumes the byte count at `+0x4C` from the file in block 6. Runtime visibility arrays in block 1 reserve memory without consuming file bytes.

Both `game_map` variants store the header in block 0. Block 4 holds the inline name, `0x80`-byte path nodes followed by their `0x0C`-byte link arrays, two node-index arrays, visibility bytes, and `0x10`-byte tree nodes. Tree leaves have a negative split axis and can carry 16-bit node indices. Branches load inline children in order and reuse packed references. The dynamic node array at header offset `+0x0C` reserves space in block 1.

Each path node stores its type at `+0x00`, its three position floats at `+0x14`, and its link count and pointer at `+0x3E/+0x40`. Each link stores its distance at `+0x00`, a 16-bit target node index at `+0x04`, and the negotiation flag byte at `+0x07`. Node indices are zero-based in table order. A stored link is one-way when its target has no link back to the source.

**Map Editor → Scene → Navigation** displays the stored graph for the matching map. Click a node to highlight its outgoing links. Orange arrows indicate one-way links, and **Esc** clears the selection. The overlay displays zone data before any runtime path changes.

Select an outgoing link and use **Remove link** or **Restore link**, then **File → Save**. A link represents one direction. The editor removes its 12-byte record from the active list and adjusts the owning node's count. For verified visibility layouts, the engine indexes the first `ceil(nodeCount × (nodeCount − 1) / 8)` visibility bytes by node pair. The editor uses the freed bytes as a tail after that table to preserve the removed link and its original slot. The following tree and asset ranges keep their offsets, and removed links are available to restore after reopening.

| Retail PS3 zone | `gfx_map` start | `game_map` start | `game_map` end (exclusive) | Block 4 after `game_map` | Next asset |
| --- | --- | --- | --- | --- | --- |
| `mp_makin_day.ff` | `0x7579B0` | `0x1BC503F` | `0x1BFB536` | `0xE60AAC` | `col_map_mp` |
| `mp_kneedeep.ff` | `0xA53D37` | `0x271FE8E` | `0x27676B8` | `0x188CF1E` | `col_map_mp` |
| `nazi_zombie_factory.ff` | `0x3927C16` | `0x53AEF18` | `0x54145D7` | `0x22DCA98` | `col_map_sp` |

Both collision-map types share the PS3 loader. The fixed header is in block 0. Positions (`+0x58` count and `+0x5C` pointer) are three big-endian floats per vertex. Triangle indices (`+0x70` count and `+0x74` pointer) are three big-endian 16-bit indices per triangle. The brush array at `+0xA0` aligns to 16 bytes in block 4 and uses `0x50`-byte records. Dynamic-entity runtime arrays consume no file bytes. The editor shows the verified mesh and brush bounds in **Collision Map → Geometry**. The **Entities** and **Materials** tabs contain their respective search and export tools.

| Retail PS3 zone | Collision-map end (exclusive) | Block 4 after collision map |
| --- | --- | --- |
| `mp_makin_day.ff` | `0x2217AA1` | `0x147CC24` |
| `mp_kneedeep.ff` | `0x2D6EA7C` | `0x1E940EC` |
| `nazi_zombie_factory.ff` | `0x59D0E30` | `0x28990A4` |

The PS3 **Materials** tab lists the collision map’s `0x48`-byte material records. The geometry filter and color view follow each collision tree leaf’s material index and partition reference. The preview uses diagnostic colors for those assignments. In the preview, left-drag pans, right-drag orbits, the wheel zooms, and the arrow keys move along the map’s X/Y axes.

#### PS3 player collision brushes

In **Map Editor → Scene**, choose a **Collision mesh** opacity to blend material-colored collision triangles over the textured map. Choose **Collision mesh off** to hide just the triangles. **Brush bounds** draws boxes around the brushes in the overview. Clip outlines remain visible through walls, so orbit the view to check depth before editing.

A brush is a convex volume defined by six axial bounds and optional additional planes. It can stop players even where no visible surface exists. A **player clip** is a brush with the player collision flag. Some clips also affect AI, projectiles or other traces.

Open **Map Editor → Scene → Player clips**. **Player only** shows dedicated barriers. **All player clips** includes brushes with other collision flags. Orange outlines block players, dashed blue outlines are passable and gold marks the selection. Click again to cycle through overlapping brushes or double-click a list row to focus. The overlay projects the stored vertices and uses a labeled bounding box when they are unavailable.

**First person** keeps the player clip tool available in the scene. Use **Focus** to face the selected brush in Fly. Move with WASD, use Q/E for down/up, hold Shift to move faster and scroll to change speed. Drag empty space to turn or right-click for mouse look. Click or press Esc to release the mouse. Home returns to the starting position. Esc exits first person when no drag or mouse look is active.

In either view, select a **Resizable boxes** entry and drag a face handle. Red, green and blue indicate X, Y and Z. Minus moves the minimum face and plus moves the maximum. Turn the camera if an axis points straight toward you. Bounds update during the drag. Release to stage the change, or press Esc before releasing to cancel. **Apply bounds** is for typing coordinates.

**Let players pass** clears only the player bit. **Restore player collision** sets it again, including after reopening the saved file. **Reset brush** discards the pending changes to that brush. **File → Save As** writes and verifies a separate copy. Other brushes, terrain, props or game scripts may still block the same location.

| PS3 field | Meaning |
| --- | --- |
| Collision map +0x48 / +0x4C | Leaf brush index count and array. The editor requires a packed world node reference and excludes inline submodel lists. |
| Collision map +0x60 / +0x64 | Brush vertex count and array of 12-byte XYZ vectors. Previously labeled normals. |
| Brush +0x00 / +0x10 | Minimum and maximum XYZ coordinates. |
| Brush +0x0C | Contents mask. Player clipping uses 0x00010000. All six axial material masks must agree with the enabled mask. Solid brushes are excluded. |
| Brush +0x1C / +0x20 | Additional side count and side pointer. |
| Brush +0x24 | Six big-endian 16-bit axial material indices. |
| Brush +0x48 / +0x4C | Vertex count and packed pointer into the brush vertex table. |

**Resizable boxes** lists player-only brushes with no extra planes and eight distinct, unshared corners matching the bounds. **Apply bounds** updates both the bounds and the ordered corners. The new box must fit inside the loaded box so existing spatial partitions still cover it. Saving makes those smaller bounds the new limit. Keep the original FastFile to recover a larger box. The editor leaves leaf membership, adjacency data, material definitions and all array sizes intact.

#### PS3 map entities (`map_ents`, `0x12`)

The collision map’s pointer at `+0xB4` selects the `map_ents` body. `0xFFFFFFFF` loads a body inline. `0xFFFFFFFE` also reserves a four-byte-aligned alias slot in block 4. A packed pointer can reuse a body through a known slot. A null pointer has no entity body. A standalone `map_ents` asset uses the same body layout.

| Header offset | Big-endian field |
| --- | --- |
| `+0x00` | Map name XString pointer |
| `+0x04` | Entity text presence word |
| `+0x08` | Entity text byte count, including the trailing NUL in the retail samples |

The `0x0C`-byte header loads in block 0. An inline name precedes the text and occupies block 4. A packed name consumes no file bytes. If the text word is nonzero, exactly the declared count of bytes loads in block 4 with byte alignment. The **Entity browser** uses this range on PS3 WaW. It appears as the **Entities** tab when no rendered world is available. Double-click an entity with an `origin` or click **Show on map** to center it in **Map Editor → Scene**. If only collision geometry is available, the same action opens **Collision Map → Geometry**.

On **Map Editor → Scene**, toggle **Entities** to show markers with stored origins. Use the **All entities** dropdown to show a single class. Click a marker to identify it, double-click to select its entry in **Entity browser**, or drag it directly in the current view plane. When both views are available, the **Show on map** dropdown also offers **Collision Geometry**.

Use **Top (XY)** to preserve height or **Front (XZ)** and **Side (YZ)** to adjust it. **Esc** cancels a drag. **File → Save** writes pending origins into the current PS3 WaW FastFile or zone while preserving the entity payload size. The editor prompts to save on close. **Entity browser → Export → Entity file (.ent)** exports the edited text separately.

| Retail PS3 zone | Entity header | Text offset | Text bytes | Entities |
| --- | ---: | ---: | ---: | ---: |
| `mp_makin_day.ff` | `0x21E8FB7` | `0x21E8FC3` | 151,407 | 1,515 |
| `mp_kneedeep.ff` | `0x2D2A823` | `0x2D2A82F` | 245,202 | 2,345 |
| `nazi_zombie_factory.ff` | `0x5986C5A` | `0x5986C66` | 281,187 | 2,398 |

**Map Editor** appears after **Raw Files** when a selected PS3, PC or Wii WaW `gfx_map` has render geometry. **Scene** combines the rendered world, collision, entities, lights and navigation in one viewport. **Edit props** and **Player clips** take turns using the side panel. The collision mesh can stay on with either tool. Entity markers, lights, navigation and brush bounds are available in the overview.

**Entity browser** lists searchable entity properties. **Collision data** keeps the standalone geometry filters, materials and summary. Each section loads on first use. Available tools depend on the matching assets. Without a renderable graphics world, **Collision Map** and **Entities** remain separate tabs when their data is present.

The graphics world stores a brush model count at `+0x178` and a table pointer at `+0x17C`. Each `0x38`-byte row gives a surface count at `+0x30` and a first surface index at `+0x34`. Row zero contains static world geometry. Other rows use local vertices. Match the original row number to the entity's `model` value (`*N`), counting even empty rows. An empty row can have first surface `0xFFFFFFFF`.

The preview applies the entity's optional `angles` and then its `origin`. The same transformed positions feed GLB export. Moving an entity recalculates its brush vertices from the original zone. If the table exists but an inline model lacks a unique valid placement, the preview omits that model. Without a brush table the reader keeps the existing world surfaces.

On Der Riese, `*408` and `*409` belong to `warehouse_bridge` and `wnuen_bridge`. Their authored origins are `139 -1252 202` and `470 -1252 242`. The preview shows the stored pose. It does not execute the map's `bridge_init()` script, which raises the halves before power is switched on.

Double-click a matching asset row or press Enter in **Graphics World** to open its rendered map, **Game World** to show navigation, or **Common World** to show lights. The editor matches full map names first and accepts a unique matching filename stem when the assets use different paths. Overlays depend on the available map data.

Choose **Shaded** or **Wireframe** from the display dropdown. In **Shaded**, **Textures** shows material color maps and **Baked lighting** applies the zone's lightmaps and prop light grid. Draws without a usable baked sample use simple shading. **Fit** frames projected geometry near the dry collision bounds when available, with a margin for shoreline and props. Otherwise it fits the rendered mesh.

**Layers → Props** shows placed XModels. The viewer chooses model detail automatically. Enable **High detail** to prefer the first complete LOD, as in MW2. When no complete LOD exists, the PS3 reader can display the available surfaces of the first drawable LOD. PC and Wii inline models require a complete display LOD. The explicit detail override limits expanded props to four million vertices and four million triangles. Changing detail rebuilds prop geometry, material ranges and lighting for the selected LOD. It preserves the camera and pending placements. The GLB export uses the selected geometry. Collision and zone bytes are unchanged.

The viewer and library calls without an explicit detail choice start at the first LOD and step down across the scene until expanded props fit within 300,000 triangles and 450,000 vertices or all models reach their last level.

In **Map Editor → Scene**, enable **Edit props** and click a prop to highlight that instance. The panel identifies the XModel by name, original zero-based model index and draw record offset. In **Move**, drag the model itself to slide it over visible surfaces, including other props. The preview excludes the moving instance from picking and uses its rotated, scaled mesh to place it against the hit triangle's plane. Orientation stays fixed. This single contact does not check for overlap with nearby geometry. Moving off the map keeps the last valid position.

For precise moves, drag the red X, green Y or blue Z arrow. In **Rotate**, drag a ring around the corresponding axis. Turn the camera to expose an axis pointing directly at you or a ring viewed edge-on. Choose **World** or **Local** for the handles. **Snap** rounds displacement from the start of each drag in world units or degrees. Surface drags snap two axes and adjust the third to maintain contact. Esc during a drag restores the starting pose. Click empty space or press Esc again to clear the selection. In first person, right click toggles mouse look.

The numeric fields always use world position, pitch (Y), yaw (Z), roll (X) in degrees and positive uniform scale. Press **Enter** or **Apply** to use exact values independently of snapping. On WaW PS3 and eligible PC and Wii maps, releasing a drag or applying numeric values stages the placement for **File → Save** or **Save As**. **Reset prop** restores the last loaded placement and removes its pending change. Changes survive switching between worlds. Save before exporting a PNG or GLB. PC and Wii support fixed-size edits only.

**Static collision on WaW PS3 and Wii.** In **Map Editor → Scene → Edit props**, check the **Collision** field before moving a prop. **Linked #** identifies the static collider that follows the position, rotation and uniform scale when saved. **Visual only** means the editor found no matching static collider. **Edit blocked** indicates an ambiguous or unsafe link. The inspector explains the reason. **Reset prop** discards the pending pose for both records.

[WaWPropCollision](../FastFileLib/WaWPropCollision.cs) matches graphics and collision maps by name. It pairs original instances by shared XModel pointer, exact origin and compatible inverse axes. The draw and collider arrays can have different orders and counts. Normally the match must be unique in both directions.

**Stacked copies.** Some maps contain multiple identical placements at the same spot. Use **Select copy #** to cycle through the available instances in that stack. Moving or removing one copy leaves the others and their collision in place. The inspector groups copies by their original positions until the file is reloaded.

The editor treats a stack as interchangeable only when the draw and collider counts match, the complete draw records are identical (`0x3C` on PS3 or `0x40` on Wii), the `0x1C` draw bounds records are present and identical, and the full `0x50` collider records are identical. It pairs each list in serialized order. This is an editor convention because the shared records contain no individual pairing ID. The reopened zone must preserve each edited instance's collision link after relocation. Saving refuses newly created stacks or unresolved matches.

Each `0x50`-byte static collider starts with a sector link and padding, then the XModel pointer at `+0x04`. [WaWPropCollisionEdit](../FastFileLib/WaWPropCollisionEdit.cs) preserves those eight bytes and writes the world origin at `+0x08`, inverse scaled axes at `+0x14`, `+0x20` and `+0x2C`, and world minimum and maximum at `+0x38` and `+0x44`. All vectors use three big-endian floats. Translation preserves the precise inverse axes. Rotation uses the transposed rotation divided by the uniform scale and recomputes the world bounds from the union of transformed XModel collision surface boxes. If the model has no local surfaces, the editor transforms the previous world box through model space for conservative bounds.

World brushes, player clips, scripted entities, baked lighting, reflection probes, cell membership and visibility trees stay unchanged. An independent brush can still block the old location. Moving across cells may cause the object to disappear from some viewpoints. Test a separate saved copy in the game.

**Removing a static placement on WaW PS3.** In **Map Editor → Scene → Edit props**, select a prop and choose **Remove placement and collision**. The preview hides the prop immediately. Under **Pending removals**, select an instance and choose **Restore placement and collision** to undo before saving. Restoring also brings back any staged pose. **Save As** writes a separate copy. The collision data and exports reflect the removal after saving and reloading.

[WaWPropRemoval](../FastFileLib/WaWPropRemoval.cs) requires one graphics world and one matching collision map. Removal uses the same pairing rules as transforms. Each collision axis transformed by the packed draw basis must be within 0.003 of its unit axis. Missing or ambiguous pairs, inline models, linked sectors, emptying either array and crossing a 128-instance visibility allocation boundary block the operation.

The loader walks the original arrays in serialization order. The save removes the selected draw and its bounds, plus the paired 0x50-byte static record (count and array at collision header +0x10 and +0x14). It compacts the 16-bit model indices in cell trees (count +0x1E, pointer +0x20) and shadow geometry (count +2, pointer +8). Shared tree slices follow their first surviving element. Empty lists become null. Block 4 alignment and packed pointers are recalculated before splicing the file. The saver checks the edited zone and reopens the staged output before replacing the destination. This leaves the XModel asset, unrelated instances, world brushes, scripted entities and baked lighting intact.

Each `0x3C`-byte draw record has an origin at `+0x04`, three packed direction vectors at `+0x10`, `+0x14` and `+0x18`, a uniform scale at `+0x1C` and an XModel pointer at `+0x20`. The displayed angles are derived from the packed axes in degrees. At vertical pitch, the inspector reports the combined heading as yaw and sets roll to zero. Picking tests the active mesh against the camera ray, including opaque world surfaces. Transparent cutouts use base-level texture alpha, so hits near a filtered edge may differ from the shaded pixel.

The PS3 draw data at graphics world `+0x26C` holds the instance count at `+0x00`. Its `+0x54` draw array and optional `+0x48` bounds array use the same index. A bounds record has stride `0x1C` with two big-endian float vectors at `+0x00` and `+0x0C`. The writer preserves the final four bytes. Moving or scaling retains the original extents relative to the pivot, adjusted by the scale ratio. Rotation repacks the three signed 11/11/10 directions and derives conservative bounds from all eight local XModel box corners using the stored axes.

[WaWPropPlacementEdit](../FastFileLib/WaWPropPlacementEdit.cs) changes only the 28 transform bytes and, when present, the 24 bounds bytes. [WaWPs3SavePlan](../FastFileLib/WaWPs3SavePlan.cs) applies these edits before raw file relocation. Verification reparses the staged output, finds the graphics world by pool offset and the placement by draw index, and checks the model name, position, scale, packed directions and bounds. Rotated axes must match the intended orientation within packing precision. The normal whole-zone checks still apply before either destination is replaced.

Shaded maps, collision geometry, XModels and XAnim meshes use Direct3D 11 when the Windows graphics driver supports feature level 11.0. The **Map Editor → Scene** status bar shows **GPU · Direct3D 11** or **CPU · Software**. Hover over the software label for the reason. The editor automatically falls back to software on initialization or rendering errors. Wireframes and editor overlays still use WinForms drawing. XAnim bone transforms and skinning run on the CPU and update the GPU position buffer.

The hardware path keeps geometry and decoded texture levels on the GPU. Camera movement and animation playback use viewport resolution. Settled frames use a 3 × 3 sampling grid, reduced to 2 × 2 or native resolution if the larger frame would exceed 20 million pixels or the Direct3D texture limit. Tiled color maps use anisotropic filtering. Lightmap edges are clamped. The software map fallback uses reduced resolution during movement and a 3 × 3 sampling grid with bilinear filtering in parallel strips when stationary.

For `wc_l_sm_b0c0n0s0` and `w_l_sm_b0c0n0s0` with source-alpha blending, the preview multiplies texture alpha by the interpolated layer byte at vertex offset `+0x03` and draws these surfaces after opaque geometry.

**Surface detail** uses the active zone's PS3 material bindings on Direct3D 11 with **Textures** enabled. The preview samples stored DXT5 mip levels for normal maps (semantic 5, alpha and green as tangent X and Y) and specular maps (semantic 8, RGB intensity and alpha gloss). It derives the tangent frame from the surface UVs and adjusts the existing shading with the type 1 primary light. The lighting response is an approximation of the game shaders.

The reflection probe index is a byte at `+0x1D` in a `0x38` world surface and at `+0x2A` in a `0x3C` placed model draw record. These are zero-based indices into the graphics world's probe table. Index zero is reserved and Makin Day stores a solid red placeholder there. The preview skips zero, missing images and out-of-range indices. Specular surfaces sample the assigned six-face cube with blur based on gloss.

**Foliage** uses the alpha test from material technique slot 4 for the base pass. The Direct3D preview uses the same cutouts for the visible surface and its shadow. Supersampling softens leaf edges. Materials without a decoded test keep the half-alpha cutoff.

**Sun shadows** uses the type 1 primary light and the corresponding row in the graphics world's shadow table at `+0x264`. Each 12-byte row has two 16-bit counts followed by pointers to world surface indices and placed model indices, both 16-bit. The preview matches original indices even when a model was skipped. It also draws `w/shadowcaster` geometry into the depth pass only. The GPU caches a 2048 × 2048 depth map across camera moves. Shadow strength and filtering are preview approximations.

**Fog** is available in first person when the zone contains a matching `createart/<map>_art.gsc` raw file with a single literal `setVolFog` or `setExpFog` call in `main`. The preview uses the start distance, half distance and RGB color. Volumetric fog also uses the half height and base height. The editor previews the final settings without executing GSC or simulating transitions. Multiple calls and computed arguments leave fog unavailable.

**Water** appears for supported water geometry with decoded material constants. With **Textures** enabled, the preview uses `waterColor` for `w_water` and `wc_water`. For `wc_water_dynamic` it uses the stored `waterSkyColo` RGB and `waterColor` opacity. Vertex alpha modulates the result. **Surface detail** uses the shared sky cube for dynamic water, where local probes can create visible seams across open ocean. Other water surfaces prefer their local probe.

In first person, **Animate water** scrolls normal map layers using `waterScroll0`, `waterScroll1` and `waterScroll2` when **Water** and **Surface detail** are enabled. Dynamic water uses the semantic 2 foam texture when available. Animation starts off and pauses while the tab is hidden. This approximates moving ripples on fixed geometry. Reflections use stored images.

In first person with **Textures** enabled, the editor draws the graphics world's sky cube behind the camera-centered sky XModel. It looks up the model by the stored skybox name and uses its first LOD, UVs, material textures and cloud layers in surface order. Either source can be absent. The overview omits the sky background. Sky and surface detail appear in GPU PNG captures and are excluded from software rendering and GLB export.

**First person** in **Map Editor → Scene** requires **Shaded** mode and Direct3D 11. Pick an entity in the overview to start near it, or enter directly to use a player spawn. The camera uses the spawn's yaw when available. It starts 60 map units above the nearest world surface within 96 units below the origin, or 60 units above the origin when no nearby floor is found. Maps without a usable spawn open above the edge of the map facing the center.

| Control | First-person action |
| --- | --- |
| Left click inside the map | Start continuous mouse look. Click again or press Esc to release the pointer. |
| Drag with either mouse button or use the arrow keys | Look around without locking the pointer |
| W / S, A / D | Move forward and backward, strafe left and right |
| **Fly** / **Walk** | Switch between unrestricted flight and grounded collision testing |
| **I** or **Inspect** | Inspect the obstruction that stopped or deflected the last walking step |
| Q / E or C / Space | Descend and ascend in Fly |
| Mouse wheel | Adjust movement speed from 0.25× to 8× |
| Hold Shift | Temporarily move faster |
| Home or **Reset view** | Return to the starting position and direction |
| Esc with the pointer free or **Exit first person** | Restore the previous overview |

**Camera** shows the current speed. Its menu also lets you adjust mouse sensitivity and enable **Fly in view direction** so W and S follow the camera's pitch. Movement stays level by default. Settings last until the map preview is closed. Changing tabs or leaving the window releases the pointer and stops movement.

**Scene** starts first person in **Fly**. Choose **Walk** above open ground to test the current collision. The preview looks for room to stand up to 1,024 units below the camera's feet or one step above them. If there is no room, the camera stays in Fly. **Focus** on a player clip switches back to Fly to frame the whole brush.

**Inspecting obstructions.** Walk into an obstacle and release the movement key. The toolbar shows the original zone index of the blocking object. The orange-red outline marks the blocking triangle or the brush's bounding box. Angled brushes can occupy only part of that box. Open the arrow beside **Inspect** for the zone offset, bounds or triangle coordinates, and the material or model name when available.

- Press **I** with the viewport focused to select the blocking player clip or inspect a placed XModel. Placed XModels are editable on PS3 and read-only on Wii. The corresponding inspector opens in the same scene and keeps the camera position and direction. If a filter hides the clip, the editor clears the search and shows all player clips. Selection alone leaves the FastFile unchanged.
- For solid world brushes and terrain triangles, **I** opens read-only details. **No ground** indicates a drop or missing floor within step range. Walk away or switch to Fly to clear the report.
- The inspector reports one constraint from the editor's walking test, including a wall that deflects a diagonal step. Overlapping collision can still block the route after an edit. Walk into it again to check the next obstruction.

Walk approximates a standing player with a 30 × 30 unit footprint, height 70 and eye height 60. It checks the path every four units or less, follows slopes with an upward normal component of at least 0.65, and stops at drops or steps over 18 units. Use Fly to cross gaps. This preview omits movement physics such as jumping, crouching and falling, movable brush submodels and runtime scripts. The PNG export captures the current perspective. Moving the camera does not change the zone or the GLB scene.

The editor tests collision triangles with assigned materials, static world brushes and matched static XModel collision surfaces with solid or player clip contents (`0x00010001` mask). Packed brush side and plane pointers resolve relative to the block 4 addresses of the side and plane arrays. Walk uses the current player clip state regardless of display filters. Applying a placement change, removing a placement or restoring one invalidates the walking collision index.

In **Map Editor → Scene → Edit props**, select a placed XModel and enable **Show collision** to see its collision wireframe through the rendered surfaces. Cyan surfaces block the walking camera. Violet surfaces have other contents. The wireframe follows pending transforms. It uses the static collision record's inverse basis and the XModel's collision LOD, pairing each LOD surface with the corresponding collision surface's contents. If the match is ambiguous, the LOD or mesh is missing, or the counts disagree, the preview omits that placement's collision. Separate world brushes can still block passage.

**Load textures** appears when a color map has a named external image reference and usable UVs. Hover to see the names. Choose one or more WaW PS3 FastFiles or zones. The preview resolves the names against decoded image definitions in those files. Loaded textures apply to this preview and its exports. They leave the source zone unchanged.

**Export → Full 3D map (.glb)** includes the decoded world mesh and a separate node for each placed prop, even when props or textures are hidden. Coordinates use meters with Y up. Each prop has its own pivot at the stored origin, with its scale and rotation applied to its mesh. The export embeds the available color maps as PNGs and reports missing image names. It uses the same model detail level as the preview. Editor overlays, game scripts and runtime effects are excluded.

Lit materials use `KHR_materials_unlit` and linear `COLOR_0` samples from the world lightmaps or prop light grid. Standard viewers interpolate the world lighting across each triangle, which can soften shadows. For per-pixel lighting, custom importers can multiply the linear base color by the embedded lightmap in place of the vertex multiplier. Material `extras.lightmapTexture` indexes the glTF textures array and `extras.lightmapTexCoord` selects `TEXCOORD_1`. The lightmap PNG channels represent linear values. Scene `extras.primaryLights` records the active primary light settings in original WaW coordinates. These records do not add a second set of lights on top of the baked lighting.

**Export → Shaded view (.png)** uses the settled view's sampling quality at viewport resolution, including the selected textures, water, lighting and props. It excludes editor markers and guides and always uses shaded surfaces. GPU captures include the current water frame, fog and sun shadows when enabled. These Direct3D effects are unavailable in the software renderer. GLB retains the underlying terrain geometry and materials without the preview's terrain blending, water pass, fog or shadow map.

The shaded preview lowers its resolution during camera movement and redraws at full resolution when the camera stops.

The `0x38`-byte draw surfaces use the layer byte offset at `+0x00`, position batch base at `+0x04`, first vertex and vertex count at `+0x08` and `+0x0C`, and triangle count and first index at `+0x0E` and `+0x10`. The 16-bit indices are relative to the position batch. The material pointer is at `+0x18`. The lightmap index byte is at `+0x1C`, with `0x1F` indicating no lightmap. Adjacent batches give the layer stride. Material UVs start at layer record `+0x04` and lightmap UVs at `+0x0C`. Both are big-endian float pairs.

The world stores the lightmap count at `+0x130` and the pointer to 8-byte primary/secondary image pairs at `+0x134`. Makin Day, Knee Deep, and Der Riese use B8 primary images and A8R8G8B8 secondary images of half the primary's width. The secondary image stacks two RGB planes vertically. The editor combines those planes for a static lighting preview. The game's full lighting equation, including how it uses the primary image and alpha channels, remains unverified.

The `0x3C`-byte prop draw record stores its origin at `+0x04`, three signed 11/11/10-bit axes at `+0x10`, scale at `+0x1C`, and XModel pointer at `+0x20`.

The light grid starts at world `+0x138`. Its axes are at grid `+0x14/+0x18`. The pointer fields for row offsets, compressed runs, 4-byte entries and `0xA8`-byte color records are at `+0x1C/+0x24/+0x2C/+0x34`. Row offsets are big-endian halfwords in four-byte units, with `0xFFFF` indicating a missing row. Each row has a 12-byte header with column start/count, Z start/count, and first entry index. Runs specify column count and height in bytes. A nonempty run includes a relative Z start, stored as a little-endian halfword when the row's Z count exceeds 255. The first halfword of each entry indexes its color record.

Grid samples are spaced 32 units along X/Y and 64 along Z. The preview interpolates available samples around the prop origin, then uses six face averages from the stored 56 RGB directions to shade its triangles. This approximates the game's directional sampling and visibility checks.

#### PS3 XModel

In **XModels → Preview**, choose a level of detail and either **All surfaces** or one surface, then select **Export GLB**. Each file contains one selection in model space, converted to meters with Y up. The viewer's camera, wireframe, texture visibility and bone overlays have no effect on the export.

The binary glTF file keeps separate surface primitives, available material names, UVs, normals and decodable color maps embedded as PNGs. Shared images are stored once. Missing color maps leave the corresponding materials untextured. Game-specific shaders and collision shapes are excluded. Complete bind poses and vertex weights produce a skinned mesh. Otherwise the editor exports static geometry and reports the result. Use the XAnim preview to export an animation with its model.

An external reference requires the FastFile containing the model definition. If the selected range has missing or invalid geometry, export is disabled. You can still select an individual surface with complete geometry.

The `0xD4`-byte header starts in block 0. Bytes `+0x04` through `+0x06` give the bone, root, and surface counts. The skeleton pointer at `+0x08` supplies big-endian 16-bit script-string slots. The parent array at `+0x0C` stores the backward index distance for each non-root bone. Each `0x20`-byte pose record at `+0x1C` has its model-space translation at `+0x10`.

| Model offset | PS3 interpretation |
|---|---|
| `+0x10` | Local rotations for non-root bones. Normalize each group of four signed 16-bit XYZW components. |
| `+0x14` | Local translations. Consume 16 bytes per child, reading XYZ float triples at 12-byte intervals from the start. Some first-person arm models store all zeros here while retaining a valid model-space pose. |
| `+0x18` | One classification byte per bone. |
| `+0x88`, `+0x8C` | Collision surface pointer and count. Each `0x24`-byte record holds minimum and maximum XYZ, bone index, contents and surface flags. |
| `+0x90`, `+0x94` | Contents and bone information pointer. Each `0x28`-byte bone record holds minimum and maximum XYZ, offset XYZ and squared radius. |
| `+0x98`, `+0x9C`, `+0xB6` | Radius, minimum and maximum XYZ, then signed 16-bit collision LOD (`-1` for none). |
| `+0xC8`, `+0xCC` | Physics and collision geometry list pointers. |

Four `0x18`-byte LOD records start at `+0x28`. Each has a big-endian float distance and 16-bit surface count and first surface index at `+0x04` and `+0x06`. The `0x50`-byte surface records use big-endian XYZ floats at the start of each 16-byte position record (`+0x18` pointer) and three big-endian 16-bit vertex indices per triangle (`+0x08` pointer). In the secondary stream (`+0x24` pointer), the UV pair at vertex offset `+0x04` uses big-endian half floats. The model has one material slot per surface. Packed references can reuse an earlier slot. A material texture entry with semantic `2` identifies its color map.

When the surface byte at `+0x01` is zero and the word at `+0x30` is one, the secondary vertices use block 6. Otherwise they use block 4. Each inline array occupies 16 bytes per vertex at a 16-byte aligned block address. Block 6 also holds audio, image and world buffers. Their allocations affect the address of the next array. Alignment applies to the block cursor. The packed zone file has its own cursor.

A packed pointer at `+0x24` reuses a previously loaded secondary array, including one from an earlier model. Subtract one, take the high three bits as the block and the low 29 as the offset. For example, `0xC0000011` addresses block 6 at `0x10`. The reader requires the expected block, an exact array start and enough vertices in that array. A shared read consumes no new bytes.

**Vertices** reads individual records on demand. The secondary stream contains the raw color word, UVs and signed 11/11/10-bit normal and tangent directions at offsets 0, 4, 8 and 12. The fourth word of each position record remains raw. **Collision** shows model bounds, bone-linked collision surfaces, geometry and rigid groups.

Surface offsets `+0x30` and `+0x34` supply the rigid group count and pointer. Each 12-byte group contains four 16-bit values (bone byte offset, vertex count, first triangle and triangle count) and a tree pointer. Divide the bone offset by 64 for the bone index. Each `0x28`-byte tree contains translation and scale vectors followed by count/pointer pairs for nodes and leaves. Block 4 aligns the arrays to 16 and 2 bytes respectively.

- Each 16-byte node holds six unsigned 16-bit quantized bounds, a first child index and a count. The high count bit selects leaves. The low 15 bits give the child count.
- Each 16-bit leaf indexes triangles relative to the start of the **surface**. The high bit indicates two consecutive triangles when set and one when clear. The audit checks each range and sums triangle counts per group.

The `0x14`-byte geometry list holds count, entries pointer and center of mass. Each `0x44`-byte entry has a brush pointer, type, three orientation axes, origin and half lengths. The `0x60`-byte brush stores bounds, contents, six axial sides, a separate array of `0x0C`-byte additional sides, adjacency bytes, XYZ vertices and `0x14`-byte planes. A packed plane array pointer can reuse consecutive inline planes from the side records. The reader registers that run without advancing either cursor again.

Layout references include the WaW Online Research SP surface loader at `0x001A4758` and geometry loader at `0x001A9568` (MP `0x00219B50` and `0x0021E960`). [OpenAssetTools T4 definitions](https://github.com/Laupetin/OpenAssetTools/blob/main/src/Common/Game/T4/T4_Assets.h#L341-L518) provide field names. The PS3 collision surface omits the leading triangle pointer and count in that definition.

Select a model in **XModels** to preview its color maps, switch LODs, or inspect the bind-pose skeleton. **Textures** toggles the base-color preview. **Surfaces** lists the material and color-map names and opens individual meshes. Double-clicking a verified model in **Asset Pool** opens the same viewer in a separate window.

In **Bones**, **Unnamed root** and **Unnamed bone** indicate a script slot containing a zero-length string. **Unavailable** indicates that the reader could not resolve the name. Display labels never replace the script ID or participate in animation matching.

Use the type dropdown in **Asset Pool** to narrow the inventory to one asset type. Search within that type by name or offset.

| Retail PS3 zone | XModels | Surfaces decoded |
| --- | ---: | ---: |
| `mp_makin_day.ff` | 165 | 1,343 |
| `mp_kneedeep.ff` | 147 | 1,354 |
| `nazi_zombie_factory.ff` | 311 | 2,194 |

### WaW PS3 physics presets and constraints

`physpreset` (type `0x01`) has a `0x30`-byte fixed header. The first word is the name pointer. The signed type is at `+0x04`. Mass, bounce, friction, bullet force scale, and explosive force scale are big-endian float32 values at `+0x08` through `+0x18`. The next XString at `+0x1C` is the sound alias prefix. Spread fraction, upward velocity, and gravity scale are floats at `+0x20`, `+0x24`, and `+0x2C`. The viewer displays `+0x28` as a raw word.

`physconstraints` (type `0x02`) has a name pointer at `+0x00` and active count at `+0x04`. All 16 slots are serialized inline from `+0x08` with a `0x98` stride, for a fixed body of `0x988` bytes. The reader consumes that fixed body before visiting each slot's XStrings at `+0x14` and `+0x24` and its material pointer at `+0x8C`. The active count controls the default view.

| Slot offsets | Fields exposed by the inspector |
|--------------|---------------------------------|
| `+0x00`, `+0x04` | 16-bit constraint script-string ID and 32-bit constraint type |
| `+0x08`, `+0x10`, `+0x14` | First endpoint type, script-string ID and XString |
| `+0x18`, `+0x20`, `+0x24` | Second endpoint type, script-string ID and XString |
| `+0x60`, `+0x64` | Signed health bounds |
| `+0x8C` | Material reference |

The **Physics Presets** and **Physics Constraints** tabs include top-level entries and inline definitions read inside verified assets. **Stored in** identifies the owning asset for inline definitions. Double-click a local preset and choose **Edit preset…** to change the eight floats listed above. Changes affect every object using that preset. The editor requires finite numbers, nonnegative mass, bounce and friction, and a spread fraction from 0 to 1. Type, flags and text remain read-only.

In **Physics Constraints**, double-click a local definition, select an active slot and choose **Edit constraint…**. Distance, damping and power start at slot offsets `+0x68`, `+0x6C` and `+0x70`. Spin scale and the two angle limits start at `+0x80`, `+0x84` and `+0x88`. Enter finite numbers in the stored game units. New distance and damping values must be nonnegative, and a changed minimum angle cannot exceed the maximum. The editor preserves the scale vector between these fields, both endpoints and all unused slots.

Constraint tags use the zone's script-string slots, and shared XStrings resolve against the block 4 string map when available. **Show unused slots** exposes the remainder of the 16 stored records.

### WaW PS3 destructible definitions

`destructibledef` (type `0x03`) starts with a big-endian `0x14`-byte header in the temporary load block. Read the name XString at `+0x00` and pristine XModel pointer at `+0x04` first. The piece count is at `+0x08` and the piece array word at `+0x0C`. The reader presents `+0x10` as a raw word.

When the piece array word is nonzero, align the block 4 cursor to four bytes and consume all `count × 0xF8` serialized piece bytes as a contiguous array. Then walk the nested payloads for each piece in array order. Alignment advances the block cursor only.

| Record | Offset | Field |
|--------|--------|-------|
| Piece | `+0x00` through `+0xC7` | Five inline `0x28`-byte stages |
| Piece | `+0xC8` | Name XString |
| Piece | `+0xCC`, `+0xF4` | Big-endian 16-bit script-string handles |
| Piece | `+0xE0` | PhysConstraints pointer |
| Piece | `+0xE4` | Base health (signed big-endian int32) |
| Piece | `+0xE8`, `+0xEC`, `+0xF0` | Sound alias wrapper, FX pointer, second sound alias wrapper |
| Stage | `+0x00` | XModel pointer |
| Stage | `+0x04`, `+0x08` | Break health fraction (big-endian float32), flags |
| Stage | `+0x0C`, `+0x10` | FX pointer, sound alias wrapper |
| Stage | `+0x14`, `+0x18` | XStrings |
| Stage | `+0x1C`, `+0x20`, `+0x24` | Additional XModel pointers |

For each piece, visit the stage fixups in the order shown, followed by the piece name, constraints, first sound, FX and second sound. Packed asset pointers consume no inline payload. Inline sound alias wrappers allocate four bytes in block 4 and load the name XString using the same reader as weapon sound aliases.

In **Destructibles**, double-click a definition and select a piece and stage. The preview uses the stage's XModel and the regular model viewer. The picker switches between the pristine model, selected stage and any extra model slots. Each appears separately. Missing local meshes and empty slots are identified in the preview. Named references encountered while parsing are available in **Graph**.

**Apply health** changes one piece's base health to a positive integer. **Edit threshold…** changes the selected model stage's remaining health fraction, e.g. `0.5` for half. [WaWDestructibleEditor](../FastFileLib/WaWDestructibleEditor.cs) requires decreasing positive thresholds no greater than 1. Empty slots, stages without a model and nonpositive values such as the final `-0.01` in `mp_nachtfeuer.ff`'s `breakable_window` stay locked. This is an editor safeguard based on observed data. The preview selects models directly and does not simulate gameplay damage.

The structural reader completed all 1,156 asset ranges in `mp_bgate.ff`, all 1,263 in `mp_nachtfeuer.ff`, and all 3,720 in `nazi_zombie_asylum.ff`. Each final block 4 cursor matched the zone header.

### WaW PS3 effects

The `fx` asset (type `0x1C`) has a `0x24`-byte header. The name pointer is at `+0x00`. Flags, declared size and looping lifetime in milliseconds follow at `+0x04`, `+0x08` and `+0x0C`. The looping, one-shot and emission counts are at `+0x10`, `+0x14` and `+0x18`. Priority is a byte at `+0x1C`. The element array pointer at `+0x20` is required when any group has elements. The array stores those groups in order, with a `0x100`-byte stride.

| Element offset | Field |
| --- | --- |
| `+0x00` | Flags |
| `+0x04`, `+0x08` | Loop interval in milliseconds and repeat count for looping elements. One-shot elements store burst count and variation instead. |
| `+0x0C`, `+0x14`, `+0x1C` | Spawn, fade-in and fade-out ranges. Float ranges are big-endian base and amplitude pairs. |
| `+0x24` | Frustum cull radius |
| `+0x28`, `+0x30` | Spawn delay and lifetime as signed 32-bit base and amplitude pairs in milliseconds |
| `+0x38`, `+0x40`, `+0x48` | X, Y and Z spawn origin ranges |
| `+0x50`, `+0x58` | Spawn offset radius and height ranges |
| `+0x60`, `+0x78` | Spawn angles and angular velocity, each with three axis ranges |
| `+0x90`, `+0x98`, `+0xA0` | Initial rotation, gravity and reflection ranges |
| `+0xA8` | Atlas behavior, starting index, frame rate, loop count, column and row bit counts, then a big-endian 16-bit entry count |
| `+0xB0` | Wind influence |
| `+0xB4`, `+0xB5` | Visual type and count. Types 3, 4 and 5 are line, trail and cloud. |
| `+0xB6`–`+0xBC` | Velocity and appearance sample interval counts and pointers. An inline array contains one more sample than its interval count, at strides `0x60` and `0x30`. |
| `+0xC0` | Visual union. One direct pointer or an array for multiple visuals. Decal type 10 uses an array of two material pointers per visual. Type 6 uses models, types 7–8 have no visual asset, and types 9 and 11 use sound-alias and child-effect names. Other types use materials. |
| `+0xC4`, `+0xD0` | Minimum and maximum XYZ collision bounds |
| `+0xDC`, `+0xE0`, `+0xE4` | Impact, death and emitted effect names stored as XStrings |
| `+0xE8`, `+0xF0` | Emission distance and distance variance ranges |
| `+0xF8` | Trail data pointer |
| `+0xFC`–`+0xFE` | Sort order, lighting fraction and item clip bytes |

WaW Online Research identifies `Load_FxTrailDef` at SP `0x001A63B0` and MP `0x0021B7A8`. The `0x1C`-byte trail record contains signed scroll time in milliseconds, repeat distance and split distance, then vertex and index count/pointer pairs at `+0x0C` and `+0x14`. Each `0x14`-byte vertex stores five floats for XY position, XY normal and one texture coordinate. Each index is a big-endian unsigned halfword. The reader rejects missing arrays with nonzero counts, truncated buffers and indices outside the vertex array. Field names follow the [OpenAssetTools T4 FX structures](https://github.com/Laupetin/OpenAssetTools/blob/main/src/Common/Game/T4/T4_Assets.h#L3974-L4123).

Select an emitter to inspect **Settings**, **Velocity** and **Appearance**. Velocity has local and world rows per sample. Appearance has base and variation rows. **Trail** appears when the selected emitter has a trail definition. These tables read the same stored values as the preview and are read-only.

Packed model and material references can target a scalar visual slot or an array entry in block 4. The reader tracks those slots while walking effects.

Open an effect from the Effects tab or Asset Pool to inspect emitters and references. Named references use a leading comma and open a local definition by full asset name when available. The inspector shows the stored pointer when a reference name cannot be resolved.

#### Previewing sprites and trails and editing emitters

For an emitter with stored samples, **Edit curves…** plots each channel over 0–100% of particle lifetime. Select a point and drag vertically or type a value and press Enter. **Pick color…** sets RGB at the selected sample and preserves opacity. **Both colors** applies the chosen color channel or alpha to both RGBA states. With it off, **Variation** selects the second color or the additive size or velocity variation. Change the base lifetime and random lifetime range in **Edit emitter…**. Timing changes stretch the sample positions across the new lifetime.

[WaWEffectCurves](../FastFileLib/WaWEffectCurves.cs) previews a private copy of the selected emitter's sample tables. The original counts and sample times stay fixed. Local and world velocities use the stored per-interval values. For each edited axis the cumulative displacement change is the sum of the average velocity changes at the ends of each preceding interval, added to the original displacement. This preserves the baseline and avoids drift across repeated drags. The relationship was checked against serialized PS3 samples. The preview remains an approximation of in-game playback.

**Reset all** restores the curve draft. **Apply curves** checks the original bytes, writes only the selected emitter's sample range and reparses before committing. Applied health and curve edits appear in the Changes inspector. Use **File → Save** or **Save As** for verified output.

For local effects, **Edit emitter…** accepts a nonnegative cull radius at `+0x24` and wind influence at `+0xB0`. Editable ranges include X/Y/Z origin at `+0x38`, `+0x40`, `+0x48`, offset radius and height at `+0x50` and `+0x58`, initial rotation at `+0x90` and gravity at `+0x98`. Each range consists of big-endian float32 base and variation values. The preview samples origin and gravity. The game handles frustum culling and the preview does not simulate every emitter setting.

**Find definition…** looks for an exact FX name in another PS3 FastFile or zone and opens the match read-only. **Load materials…** matches named materials against another file and decodes their textures using that file's offsets. Both operations leave the current zone unchanged.

[WaWEffectPlayback](../FastFileLib/WaWEffectPlayback.cs) samples the two `0x30` local and world velocity frames at each time step. Each frame contains velocity and integrated displacement, each stored as base and variation vectors. The appearance sample stores two `0x18` states. Each contains RGBA bytes, rotation delta and total, two size floats and scale. The preview interpolates colors between the two states and treats the second state's rotation and size as variations. A fixed random seed keeps the same particle positions when seeking.

[Trail playback](../FastFileLib/WaWEffectPlayback.Trails.cs) treats each type 4 index pair as a cross-section edge. It sweeps the profile along a simulated straight path on the X axis. The game supplies the actual trajectory at runtime. **Straight path (units/s)** changes the preview speed without editing the asset. The default is 512 units per second. Use **Selected emitter only** to isolate a trail.

The preview samples sections at the stored split distance and at appearance keys. Displacement, gravity, rotation, size and color vary with section age. The first texture coordinate comes from distance divided by repeat distance plus elapsed time divided by signed scroll time. Zero scroll time disables scrolling. The second coordinate comes from the stored vertex. The renderer draws both sides and skips reversed edges with matching coordinates. These are preview conventions. Runtime movement, lighting and shader behavior can differ.

The preview approximates the emitter orientation, gravity, atlas selection and additive blending. It draws sprite-like elements as projected quads. Outlines identify unavailable textures. Screen distortion, ground decals, model meshes, dynamic lights, child effects, emitted particles and collision responses are outside this preview. Preview limits are 60 seconds, 2,048 scheduled sprites, 384 sprite draws and 4,096 trail quads per frame. Continuously looping trails use a five-second demonstration after the last scheduled start delay, within the duration limit.

**Edit emitter…** changes delay, lifetime, their variations, one-shot burst counts and finite loop schedules. Times are in milliseconds. The editor permits a maximum one-shot count including variation of 1,024. For finite loops the effect header word at `+0x0C` is the latest scheduled repeat, the maximum of `interval × (count − 1)` across all loops. The editor requires this to match before changing a schedule and recalculates it afterward. [WaWEffectEditor](../FastFileLib/WaWEffectEditor.cs) verifies the original and staged asset ranges and emitter values. **Apply changes** updates the open file in memory. **File → Save As** verifies the reopened bytes before committing the copy.

### WaW PS3 impact effects

`impactfx` (type `0x1D`) starts with an 8-byte temporary header containing a name XString pointer and a table-presence word. When the table is present, align the block 4 cursor to four bytes and consume 16 contiguous records of `0x8C` bytes before reading any embedded effects. A record holds 31 big-endian surface effect pointers followed by four flesh-variant pointers. Visit the pointers in row and slot order. Inline FX bodies follow the array. An inline alias reserves a four-byte block 4 slot before its FX body.

The **Impact Effects** inspector keeps the serialized name pointer after resolving the rows. An inline marker followed by a NUL and a shared pointer to a zero-length string both display as **Unnamed impact table**. The inspector shows which form was used. A null pointer and an unresolved packed pointer are separate cases. The label never replaces the stored string.

The inspector uses the engine's ordered surface names and shows numeric impact-row and flesh-variant indexes. It resolves packed effect handles through verified FX entries in the asset pool or recorded inline aliases. A reference can open its local FX definition when that definition has an Effects inspector. Named external targets appear under the impact table's source in **Graph**. An unknown packed handle stays visible at its original pointer value in the inspector.

The PS3 multiplayer `code_post_gfx_mp.ff` sample contains 519 populated slots and all 519 resolve to named FX in the same FastFile. The single-player `code_post_gfx.ff` sample stores a full table with null pointers.

### WaW PS3 sound driver globals

`snddriverglobals` (type `0x1B`) uses a `0x5C04`-byte temporary header. The word at `+0x00` is the name XString pointer. An inline asset name follows the entire header in the file. Five fixed arrays fill the rest of the header. Every row begins with a 32-byte name. Read the name up to the first NUL or the end of those 32 bytes. Numeric words use big-endian byte order.

| Offset | Slots | Stride | Table | Data after the name |
|---|---:|---|---|---|
| `0x0004` | 64 | `0x50` | Reverb presets | 12 floats for room, decay, reflections, reverb, diffusion, density and high-frequency settings |
| `0x1404` | 64 | `0x40` | Mixer buses | Volume modifier float, then seven integers for voice capacity, four flags, category and voice limit type |
| `0x2404` | 32 | `0x64` | Volume curves | Signed point count followed by space for eight pairs of floats |
| `0x3084` | 32 | `0x140` | Speaker maps | Four `0x48`-byte routes, each holding input and output counts followed by 16 float gains |
| `0x5884` | 16 | `0x38` | Master effects | Six floats for ring modulation and low-pass and high-pass settings |

The [PS3 reader](../FastFileLib/WaWSoundDriverGlobals.cs) checks curve and routing dimensions against their fixed storage. Field meanings follow the [OpenAssetTools T4 sound structures](https://github.com/Laupetin/OpenAssetTools/blob/main/src/Common/Game/T4/T4_Assets.h#L3878-L3944). The PS3 record size matches the WaW Online Research asset inventory and the table offsets were checked against both `code_post_gfx` samples.

Open **Sound Driver Globals** or double-click the asset in **Asset Pool**. The viewer is read-only. **Show unnamed slots** reveals entries with an empty name, including those with nonzero settings. Slot indexes and zone offsets stay in serialized order.

### WaW PS3 materials

`material` (type `0x06`) has a `0xD0`-byte temporary header. The name pointer is at `+0x00`, and the texture, constant, and render-state counts occupy bytes `+0x4B` through `+0x4D`. The TechSet pointer is at `+0xBC`, followed by the texture, constant, and render-state table pointers at `+0xC0`, `+0xC4`, and `+0xC8`. The state-entry index at `+0xB8` occupies block 1 without packed file bytes.

| Inline table | Alignment | Serialized layout |
|--------------|-----------|-------------------|
| Textures | Block 4, 4 bytes | `0x10` bytes per binding. Name hash at `+0x00`, name endpoint bytes at `+0x04` and `+0x05`, sampler at `+0x06`, semantic at `+0x07`, mature-content byte at `+0x08`, and resource pointer at `+0x0C`. Embedded image bodies follow the array. Semantic 11 is a water resource. |
| Constants | Block 4, 16 bytes | `0x20` bytes per constant. Big-endian name hash, 12-byte name, and four big-endian floats. |
| Render states | Block 4, 4 bytes | One pointer word per state entry. Each inline state points to two serialized 32-bit load words. |

The material header links each technique slot to its render state. The PS3 multiplayer registration routine at `0x005CF2A0` uses 51 slots. The runtime halfword arrays at `+0x50` and through the pointer at `+0xB8` are separate from the serialized byte indices.

| Header offset | Meaning |
| --- | --- |
| `+0x04..07` | Game flags, sort key, atlas rows and columns, one byte each |
| `+0x08..17` | 64-bit draw surface, 32-bit surface type mask and a raw 32-bit metadata word |
| `+0x18..4A` | One state table index per TechSet slot. `0xFF` means no binding. |
| `+0x4E..4F` | State flags and camera region |

A packed state pointer can refer to an earlier block 4 pointer field or insertion slot. The reader records each resolved field in load order so subsequent materials can reuse it. The [state decoder](../FastFileLib/WaWRenderState.cs) reads blending, alpha test, culling, color writes and wireframe from the first big-endian word. The second controls depth, polygon offset and front/back stencil. The texture sampler byte gives the filter in bits 0–2, mip filter in bits 3–4 and U/V/W clamp flags in bits 5–7. Mask and argument definitions follow the [OpenAssetTools T4 definitions](https://github.com/Laupetin/OpenAssetTools/blob/main/src/Common/Game/T4/T4_Assets.h).

The **Materials** tab lists standalone and embedded definitions. Its inspector shows texture sampling, images, shader constants, render states and the original words. **Open TechSet** follows a verified TechSet body and carries the selected material's bindings into the pass inspector. **Open Material** in the XModel **Surfaces** tab follows a verified material binding. An unresolved pointer remains visible in the relevant inspector.

**Uses** counts direct material pointer fields in this zone, including the field that owns an inline definition. The asset pool entry itself is excluded. Search by the referring asset's name to find its materials. Double-click a material and open **Assignments** to see each owner, slot and zone offset. A comma-prefixed name describes a reference. It cannot establish the shader layout of a missing definition.

For PS3 assignment edits the reader records the loaded material body, the field that points to it and its persistent block 4 slot in loader order. Arrays load before their child data, so sorting by file offset does not give that order. **Replace assignment** changes one big-endian packed pointer to an earlier local definition with a matching TechSet name and the same ordered texture hashes and semantics. It uses a published pool, insertion or inline pointer slot. Inline bodies, slots used by other pointers and font atlas assignments stay read-only. Reparse must resolve the requested body and preserve every other recorded link. Matching the layout does not guarantee that the artwork fits the mesh or that the game's shaders render it as intended.

In a local material, **Render states → Edit sort key and atlas…** changes the sort key, atlas rows and atlas columns at `+0x05` through `+0x07`. Each is a single byte. Set both dimensions to zero to disable the atlas or use positive values for both. These settings affect every use of the material. Changing the grid leaves the texture pixels intact.

**Shader constants** edits the four big-endian floats at offsets `+0x10` through `+0x1C` in a `0x20`-byte entry. Changes apply to every use of that material. Constants whose storage is shared by distinct material definitions are read-only.

In **Textures**, select a binding and choose **Apply sampling** to update its byte at `+0x06` in the `0x10`-byte entry. Bits 0–2 select filtering, bits 3–4 select mip filtering and bits 5–7 clamp U, V and W respectively. Unchecked axes wrap. Only private inline tables with known filters are editable. Water bindings stay read-only. The preview displays the source image without executing the game shader. Material edits are staged in memory for verified **Save** and **Save As**.

#### Exporting materials

Use **Export selected** for one or more rows, or **Export shown** for the current search results. Clear the filter to export all listed materials. In the inspector, **Export material** saves the current record and **Export texture as PNG** saves the selected texture at its decoded base resolution.

Material exports are ZIP archives created from the open zone, including applied edits that have not yet been saved. The archive contains three kinds of data.

- `materials.json` lists the selected records, direct assignments, TechSet names, material settings with slot indices, texture bindings with decoded sampling, shader constants and raw and decoded render states. A named reference has a null definition unless exactly one local material matches.
- `materials/*.bin` contains the packed bytes from each material's zone offset up to its exclusive end. Pointers can still depend on the original zone. A record is not a standalone loadable asset.
- `textures/*.png` contains one decoded base mip per available image offset. Bindings that share an image point to the same file. A null PNG path and a reason identify unavailable images, unsupported layouts or water data.

### WaW PS3 fonts

`font` (type `0x16`) has a big-endian `0x18`-byte temporary header. After the name XString, the header stores the signed pixel height at `+0x04`, glyph count at `+0x08`, main and glow material pointers at `+0x0C` and `+0x10`, and the glyph array pointer at `+0x14`. The material bodies are visited before reading an inline glyph array. The array aligns to four bytes in block 4. A packed glyph pointer can reuse a verified array with enough glyph records.

Each glyph is `0x18` bytes. The first two bytes are the character code. The signed X and Y bearings are at `+0x02` and `+0x03`. Horizontal advance, width, and height are unsigned bytes at `+0x04` through `+0x06`. Four normalized float32 texture coordinates `s0, t0, s1, t1` start at `+0x08`.

Open a row in **Fonts** to inspect its metrics and switch between the main and glow atlases. Select a glyph to mark its atlas rectangle. Enter sample text to render it from the selected atlas and list missing glyphs. In **Menus**, the preview font selector offers fonts with verified glyphs and atlas references from the FastFiles found by the menu dependency search. Choosing a font uses its glyph advances and bearings at the preview's existing text height. Labels containing characters outside the selected font continue to use the system preview font for those text runs. Runtime font selection and glow rendering remain outside the static menu preview.

### WaW PS3 animations

The `xanim` asset (`0x04`) stores the frame count as a big-endian halfword at `+0x0E`, loop and delta flags at `+0x10/+0x11`, and the frame rate as a float at `+0x2C`. Duration is frame count divided by frame rate.

**XAnims → Edit frame rate…** updates the rate and the frequency float at `+0x30` together. Frequency is the frame rate divided by the frame count. Zero-frame animations, references and clips with inconsistent timing remain read-only. A timing change keeps all frame data and normalized event positions intact, so an event stays on the same frame and its playback time changes.

The byte at `+0x1D` gives the total bone count. The pointer at `+0x34` leads to that many 16-bit script-string IDs. The notetrack count at `+0x1E` and pointer at `+0x54` describe 8-byte event records. Each event has a 16-bit script-string ID and a normalized time float at `+0x04`. The XAnims inspector resolves both sets of names from the zone's script-string slots.

The PS3 rotation groups at `+0x12`–`+0x18` specify identity, keyed two-byte, keyed four-byte, keyed six-byte, and constant two-, four-, and six-byte samples in order. Each packed sample stores signed ratios to an implicit component of `1`. Normalize the ratios with that component, then apply the stored sign and component order.

| Sample | Ratio fields from low bits | Divisors | Component order | Sign bit |
| --- | --- | --- | --- | --- |
| 16-bit | 14-bit | 8191 | Z and W, swapped if bit 14 is set | 15 |
| 32-bit | 9, 10, 10 bits | 255, 511, 511 | Rotate the four components left by bits 29–30 | 31 |
| 48-bit | 15, 15, 15 bits | 16383 each | Rotate the four components left by bits 45–46 | 47 |

The four translation groups at `+0x19`–`+0x1C` specify byte keys, halfword keys, constants, and bind translations. Keyed translations store per-axis minima and steps. Asset type `2` at `+0x1F` applies nonroot keys as offsets from the local bind position. First-person clips of type `1` supply the local position directly. Root-motion tracks are stored separately under the pointer at `+0x58`.

**Events without movement.** A clip with zero bones can still carry timed notifications. In both Wii copies of `o_spiderhole_idle_lid`, the delta flag is set and the inline delta record has two null pointers. There are no motion samples. The `end` marker at normalized time 1 resolves through a different script ID in each file. **Events only** requires consistent frame timing, valid marker times, a complete inline notification array, empty bone groups and empty sample counts and pointers. Either an empty inline delta or an undeclared, absent delta is accepted. A missing declared delta or a broken motion stream stays a decode error. The timeline plays and scrubs these markers without creating a skeleton or a synthetic pose.

**Root motion without bones.** A zero total at `+0x1D` is valid for a motion-only clip. The eight-byte delta record at the `+0x58` pointer contains separate translation and rotation pointers. Either branch can exist alone. WaW Online Research identifies the PS3 `Load_XAnimDeltaPart` routines at SP `0x001A7DC8` and MP `0x0021D1C0`.

- Each branch starts with a four-byte header. The first big-endian halfword is the key count minus one. Zero selects a constant XYZ float vector or a signed 16-bit ZW quaternion pair.
- A keyed translation has a 28-byte record with XYZ minima, XYZ steps and a sample pointer. Byte 2 of its four-byte header selects unsigned byte components when nonzero and unsigned halfwords otherwise. A keyed rotation stores a sample pointer and signed ZW pairs.
- The key indices follow the record, before the samples. Indices are bytes through 255 frames and big-endian halfwords above that. The decoder checks increasing indices, frame bounds and sample availability. Events remain independent of motion.

For motion-only clips, **Preview** shows the stored path with a gold current position and skips model searches. **Tracks** lists interpolated XYZ and yaw at each integer frame, including the endpoint. A dash indicates an absent channel. Opening Tracks pauses playback. Double-click a frame row to return to Preview at that position.

The XAnim preview matches decoded poses to XModel bones by name and animates the highest-detail mesh with its available textures. PS3 rigid vertex groups bind each run of vertices to one bone. The blend stream stores up to four bone offsets per vertex with 16-bit secondary weights. Both layouts store bone offsets in 64-byte units. Use **Bones** to show the skeleton over the mesh.

Track coverage shows how many clip bones the assembled model supplies. The picker suggests player bodies for third-person clips and first-person meshes for viewmodel clips. **Other bone matches** shows alternate rigs. **Add Model File** makes models from another WaW PS3 FastFile or zone available.

Player bodies pair with the matching `_player_head` variant. The head's root joins the same named body bone, and shared head joints use the body's pose. For first-person clips, direct animation names in the weapon definition select the viewmodel and its hands when available. The viewmodel root mounts on the hands' `tag_weapon`. Third-person clips can use **Held weapon** to mount an available world model on `tag_weapon_right`. Shared clips such as the prone bayonet animations can be used with multiple weapons, so the weapon choice is explicit.

The PS3 weapon definition stores 16 viewmodel pointers at `+0x0C`, the hands pointer at `+0x4C`, animation name slots beginning at `+0x50`, and 16 world model pointers beginning at `+0x384`. Preview attachments resolve these references by name across loaded zones.

**External XAnims.** A leading comma identifies a reference. Double-click it to inspect a local definition from the same game and platform. The viewer checks loaded sources before searching nearby files, recent files and configured folders. It skips other asset types and other references. A provider must contain a unique local XAnim matching the name case-insensitively. The viewer uses the first matching provider and displays its path, the reference offset and the definition offset. The definition supplies the script strings, samples and frame timing. The referencing zone stays unchanged. Use **Stop search**, **Choose FastFile…** or **Search folder…** if the provider is missing. File search order does not establish retail load order.

The XAnim viewer looks for companion FastFiles beside the open file, in recent files, and under recognized PS3 `USRDIR` folders. **Search Folder** adds a local folder to that search, including its subfolders. Duplicate model and weapon definitions favor the loaded patch. A partial installation works for the dependencies it contains. The preview reports a missing head, hands, or referenced viewmodel when it can identify the missing part.

**Export GLB** includes the selected preview's assembled mesh, skeleton, skin weights, and available color textures. The export converts Z-up coordinates to Y-up and uses 0.0254 meters per game unit. It samples at the clip's frame rate and bakes root motion when **Root motion** is checked. Each animation's `extras.notetracks` array stores event names, script IDs, normalized times, frames, and seconds. The loop flag is in `extras.loops`.

### WaW PS3 weapon definitions

Asset `0x1A` starts with a big-endian `0x9AC`-byte header. Offsets are relative to the verified body start, which can be unaligned in the file. [WaWWeaponDefinition.cs](../FastFileLib/WaWWeaponDefinition.cs) lists the 643 individual slots in order, including array elements. [WaWPs3AssetReader.Weapons.cs](../FastFileLib/WaWPs3AssetReader.Weapons.cs) consumes the associated inline data in loader order and preserves slot offsets when resolving names.

| Offset | Contents |
| --- | --- |
| `000–00B` | Internal, display and overlay names |
| `00C–04F` | 16 view models and hands |
| `050–0DF` | 35 animation names through `0xD8`, then a mode string at `0xDC` |
| `0E0–13F` | 16-bit script IDs for eight hidden tags and 20 notetrack key/value pairs |
| `144/148/154/158` | Weapon type, class, inventory and fire mode. Mode 1 is semi-automatic. |
| `274/278/27C` | Mounted weapon names for standing, crouching and prone |
| `384–3D7` | 16 world models followed by clip, rocket, knife, world knife and mounted model |
| `3EC/404/408/40C` | Starting ammo, max ammo, clip size and shot count. `3F0/3F8/410` are string pointers. |
| `420/42C/430` | Base, player and melee damage |
| `424/428` | Damage duration and interval as big-endian floats |
| `438/448/464/46C` | Fire delay, fire interval, normal and empty reload times in milliseconds |
| `504/508/50C/510` | Movement, aimed movement and sprint scales, then zoom FOV |
| `53C–568` | Hip spread limits, decay and modifiers |
| `570/574` | Aim down sights (ADS) entry and exit times in milliseconds |
| `598–5C8` | Hip and ADS sway |
| `4F4/5D4/60C/638/64C` | Mountable, bolt action, bayonet, alternate weapon name pointer and silenced |
| `680/6C4/740` | Projectile model and two arrays of 31 bounce coefficients |
| `7EC–82C/830/834–874` | ADS recoil, ADS spread and hip recoil |
| `880–8A7` | Accuracy graph names, knot pointers and counts. Original arrays use the same two load counts at `898/89C`. |
| `914/918/91C/920` | Minimum damage, minimum player damage and the two damage range floats |
| `930–97B` | 19 hit multipliers, with helmet at `934` and head at `938` |

**Quick Edit** opens Overview. **Advanced Edit** opens All fields. Search accepts names, resolved references or offsets. **Modified** shows pending changes across groups. **Apply changes** updates the in-memory zone. **File > Save** or **Save As** runs the verified save. A named reference has no editable local definition. Alternate and mounted weapons are separate definitions. Changing a flag cannot add an attachment, model or dependency.

**Preview & links** uses the exact XModel and XAnim slots in the selected definition. Choose a model, attachment or clip from the list, or double-click a blue field on **Definition**. **Linked weapons** follows alternate and mounted names. **Back** returns to the previous preview. The original definition remains the edit target. Selecting an attachment only changes the preview. **Find in FastFiles** checks recent files, nearby files and the configured dependency folders for a matching type and name. **Add file** loads a chosen PS3 FastFile or zone. The source label identifies which file supplies the preview. Missing models or animation tracks can leave a partial rig.

The PS3 multiplayer getters in WaW Online Research (`ghidra/reports/mp/weapon-asset-fields.md`) establish type, class, inventory, semi-auto, starting and maximum ammo, clip size, fire interval and bolt action. Remaining labels use the [T4 layout](https://github.com/Laupetin/OpenAssetTools/blob/main/src/Common/Game/T4/T4_Assets.h) and [loader rules](https://github.com/Laupetin/OpenAssetTools/blob/main/src/ZoneCode/Game/T4/XAssets/WeaponDef.txt), checked against the PS3 stream boundaries and sample values. The [T4 weapon importer](https://github.com/Laupetin/OpenAssetTools/blob/main/src/ObjCommon/Game/T4/Weapon/WeaponFields.h#L241-L242) stores damage duration and interval as floats. At `424/428` the eight sampled flame weapons have `3F800000/42C80000`, or 1 and 100. The editor preserves the raw scale. It offers named choices for clip, offhand, stance, reticle, icon, ammo counter, overlay, explosion, stickiness and guidance fields. Unknown enum values, numeric player animation and damage type IDs, pointers, derived values and array counts stay read-only.

#### Reassigning weapon links

Open **Weapons → Quick Edit → Definition → Reassign links**. Choose a replacement in the **Value** dropdown. **Original** keeps the current name. Use **Reset field** to undo a selection or **Modified** to review the batch. **Preview & links** shows the current assignments until **Apply changes** succeeds. Reopen the weapon to preview the new assignments. Use **File → Save As** to write a separate FastFile.

[WaWWeaponLinkEditor](../FastFileLib/WaWWeaponLinkEditor.cs) initially offers bindings from the open PS3 zone. A name already used by the zone can still depend on a companion FastFile at runtime. Files opened for preview do not supply new replacement choices.

Use **Add companion…** in **Definition** to choose a WaW PS3 FastFile or zone that loads alongside the weapon. New choices include the companion filename. [WaWWeaponProvider](../FastFileLib/WaWWeaponProvider.cs) checks the file with the PS3 validator and indexes actual definitions, excluding references and locally defined targets. Models must appear in the same weapon role, animations must have a weapon binding, and linked weapons must match a mounted stance or qualify as alternates. Sounds and effects match by asset type. These checks cannot establish skeleton compatibility or gameplay behavior.

Only the name is written to the weapon. The editor leaves companion files untouched and never imports their pointers, asset bodies or load order. The game must load the required definitions. Before committing a save, the editor reopens each selected companion, checks the definition and role again, and verifies the dependency on the reopened weapon. A missing or incompatible companion stops the save. Companion paths are kept in memory for the pending edits.

- Packed fields reuse an earlier binding of the same type. Models and effects use asset aliases, sounds use the address of the sound wrapper, and animations and linked weapons use XString addresses. Block 4 addresses encode the allocation offset plus one. Model roles keep view, world, hand and special models separate. Mounted weapons match the stance. Alternate targets come from other alternate links or local alternate-mode definitions.
- Companion links require a private inline name of the same Latin-1 byte length. Animations and weapon names use direct XStrings. Sounds require an inline four-byte wrapper with an inline name. XModel and FX references require an inline name beginning with a comma immediately after the `0xD4` or `0x24` header and no serialized children. The editor preserves the comma, terminator, insertion slot and wrapper. A packed user of the alias, wrapper or name locks the shared storage. Packed fields, embedded definitions, materials, empty slots and child tables cannot take new companion names.
- Apply validates the source, stages the full batch, reparses it and checks the requested names and unchanged weapon fields before updating the in-memory zone. The save plan checks the reopened links by asset pool slot and header offset before replacing the destination.

#### Weapon child data

- **AI accuracy** shows the stored X/Y pairs for AI vs AI and AI vs player. Current arrays start at pointers `888/88C`, originals at `890/894`. Each point contains two big-endian floats. The reader follows the order name, current, original for each target. It resolves shared arrays against previously read block 4 knot allocations with sufficient capacity. An unresolved pointer stays visible with its declared count. The chart joins points in stored order without assuming game units or interpolation rules.
- **Flame tables** shows the first-person and third-person records at pointers `99C/9A0`. The names at `994/998` are separate strings. Each `0x1DC`-byte record starts with 106 big-endian floats. A name pointer follows at `1A8`, eight material slots at `1AC`, and four sound wrappers at `1CC`. The table includes stream, lighting, fire, drips, smoke and collision settings. The viewer preserves the source offsets.
- The `270` pointer addresses 31 bounce sound slots. Each populated slot points to a wrapper containing an XString pointer. The loader resolves shared wrappers separately from shared strings. **Preview & links** lists populated slots by surface index.

**Editing child data** is available in Quick Edit and Advanced Edit for local PS3 weapons. In **AI accuracy**, select a curve and edit a point's X or Y value. The chart highlights the selected point and redraws when a value is committed. In **Flame tables**, select the first-person or third-person table and edit any of the 106 numeric parameters. Use finite values with a decimal point where needed. No units, point ordering or gameplay limits are inferred. Array lengths, graph and table names, empty slots and unresolved references stay fixed.

**Bindings** lists populated bounce sounds, weapon materials, hidden tags and notetrack mappings. Flame materials and sounds appear below the numeric settings in **Flame tables**. Choices come from the loaded zone.

- Hidden tags, notetrack keys and notetrack values reuse existing big-endian 16-bit script IDs from the same role. The script string table is unchanged. Check that the animation emits the selected key and that the corresponding sound exists.
- Packed sound slots can reuse earlier inline wrappers from the same family (bounce or flame). A private inline wrapper with a private inline name can take a name of the same byte length. The editor preserves each wrapper and terminator. A listed name may still require a companion FastFile.
- Material choices use the same layout, loading order and ownership checks as **Replace assignment** in Materials. Compatible layouts can still produce different results in the game.

[WaWWeaponTableEditor](../FastFileLib/WaWWeaponTableEditor.cs) tracks a single draft per physical field. Current and original curves can point to the same array. The editor lists shared bindings and asks for confirmation before applying. **Reset value** discards a draft. **Apply changes** stages definition and table edits together, reparses the zone and checks the affected values and other weapon tables. Use **Review changes** for individual reverts and **Save As** for a test copy. The save plan checks the logical slots again after reopening, including when a raw file resize moves the tables.

The sample audit covered 486 definitions across 23 FastFiles. All 392 editable values per definition round-tripped through display and parsing with identical bits. The audit resolved 864 accuracy arrays and decoded 16 flame tables. Temporary copies with changes to the two damage floats and 14 additional enum words per weapon passed verified save and reopen. This checks serialization. Individual field semantics, valid gameplay combinations and runtime behavior still need in-game confirmation.

### WaW PS3 sounds

Open a local sound from **Sounds** or **Asset Pool**, select a variant and choose **Edit variant…**. In addition to volume and pitch, the editor writes distance min/max at `+0x2C/+0x30`, probability at `+0x3C` and reverb send at `+0x64` as big-endian floats. Edited ranges require ordered endpoints, positive pitch and nonnegative distance. The editor accepts volume, probability and reverb send from 0 to 1. Playback and MP3 export use the original audio.

[WaWValueEditor](../FastFileLib/WaWValueEditor.cs) verifies the selected local alias or physics preset against the current zone and re-reads staged values before updating memory. **Apply changes** leaves the disk file untouched. Use **File → Save** or **Save As** to persist the edits and verify the rebuilt zone.

A sound alias list (`0x0B`) has a `0x0C`-byte header containing the name pointer, alias array pointer, and variant count. Each `0xB8`-byte alias has a name at `+0x00`, a SoundFile pointer at `+0x14`, volume min/max at `+0x1C/+0x20`, pitch min/max at `+0x24/+0x28`, and flags at `+0x84`. Volume and pitch are big-endian floats.

The `0x14`-byte SoundFile starts with a type byte. Type 1 points to a LoadedSound at `+0x04`. The streamed layout uses directory and filename XStrings at `+0x08/+0x0C` and an optional blob pointer at `+0x10`. Shared pointers can resolve to SoundFile records or to LoadedSound pointer slots in block 4. Inline audio payloads consume zone bytes outside the block 4 metadata.

From the Sounds tab or Asset Pool, open a sound and select a variant to play or export its MP3. The Effects inspector can open a sound alias in the current zone. Loaded sounds use the zone data, while streamed sounds use a nearby or manually selected sound pack. Primed sounds use the full pack entry when available. Exports of the embedded portion default to a `-preview.mp3` filename.

Use **Export Selected MP3s** on the Sounds tab to export all variants of the selected sounds to a folder. Batch export preserves the audio directory paths, numbers filename collisions, and lists variants it could not export.

PS3 sound packs begin with `0KAP`. The header gives the count, sector size, and data start at `+0x08/+0x0C/+0x10`. The sorted index begins at `0x14`, with 12-byte entries containing the path ID, sector relative to the data start, and byte size. The ID starts at 5381 and folds each lowercase, slash-normalized byte of the `.mp3` path as `id * 65599 + byte` modulo 2³². A zero result becomes one.

### WaW console TechSets

| Platform | Fixed header size | Technique pointers |
| --- | --- | --- |
| PS3 | `0xD4` | 51 words starting at `+0x08` |
| Xbox 360 TU7 | `0xD8` | 51 words starting at `+0x0C` |

On PS3 the fixed header loads into temporary block 0. The inline name at `+0x00` and inline technique data load into block 4. Null and packed technique pointers consume no inline bytes. An inline technique aligns to four bytes in block 4 and starts with an eight-byte header containing its name pointer, flags, and pass count. The `0x18`-byte pass records are read as an array, then each pass's inline data, then the technique name.

A leading comma marks a named asset reference. The retail PS3 multiplayer patch's `,2d` references `2d` and stores 51 null slots. Its total size is `0xD8`, including the `0xD4` fixed header and four name bytes.

Each PS3 pass starts with vertex declaration, vertex shader and pixel shader pointers. Bytes `+0x0C..0E` count per-primitive, per-object and stable arguments. The inspector preserves the custom sampler flags at `+0x0F` and the raw word at `+0x10`. A nonzero word at `+0x14` indicates an argument array. The `0x22`-byte vertex declaration holds a route count, an optional-source flag and storage for 16 source/destination byte pairs. Packed declarations and literal vectors reuse previously recorded block 4 addresses.

The vertex shader header is `0x0C` bytes and the pixel shader header is `0x14` bytes. Both start with the name pointer, program pointer, and bytecode size. The pixel header's remaining words are displayed as raw values. The loader reads the shader name before any inline program bytes. An insertion pointer reserves an aligned alias word in block 4. The shader header and inline program bytes themselves advance the packed file cursor in temporary block 0.

Packed shader pointers resolve against verified same-stage pass fields and insertion aliases. A packed program pointer resolves to recorded inline bytecode when its declared size matches. Each argument record stores a big-endian 16-bit type, 16-bit destination and 32-bit value.

| Type | Value | PS3 destination |
| --- | --- | --- |
| 0 / 6 | Material constant name hash | Vertex register / pixel parameter row |
| 1 / 7 | Pointer to four float32 values. Inline vectors follow the array. | Vertex register / pixel parameter row |
| 2 / 4 | Material sampler name hash / engine sampler index | Texture unit |
| 3 / 5 | Engine constant index (16 bits), first row and row count (one byte each) | Vertex register / pixel parameter row |

The stored program size includes the [Cg binary header and parameter metadata](https://github.com/RPCS3/rpcs3/blob/master/rpcs3/Emu/RSX/Program/CgBinaryProgram.h). [WaWCgProgram](../FastFileLib/WaWCgProgram.cs) checks revision 6 and the [stage profile](https://github.com/FirebirdTA01/PS3DK/blob/main/docs/tools/rsx-cg-compiler.md) (`0x1B5B` vertex, `0x1B5C` pixel). The 32-byte header contains total size at `+0x08`, parameter count and table offset at `+0x0C/10`, stage settings offset at `+0x14` and microcode size and offset at `+0x18/1C`. Offsets are relative to the program. Each 48-byte parameter record can reference a name, semantic, default vector and microcode patch locations. A pixel constant can have a register index of −1 and still bind by parameter row.

In **TechSets**, select a rendering pass and click **Inspect Pass…** to see the vertex layout, arguments and shader parameters. Double-click a shader column to open that shader's page directly. The inspector shows available program settings and microcode ranges. External or unrecognized programs retain their raw binding information. Inspection does not execute the shaders.

Double-click a PS3 TechSet or choose **View slots…** to inspect all 51 slots and the rendering passes for a selected technique. Shared slots show their packed pointer and resolve through the recorded block 4 offset. A comma reference can show its slots when the target definition is present in the zone.

In **Inspect Pass… → Arguments**, select a resolved vertex or pixel literal and choose **Edit literal…**. A type 1 or 7 argument can point to four big-endian floats shared by multiple passes. The editor updates the stored vector once and checks that every resolved binding to that offset reads the new value. This affects every pass and material using it. Shader code, binding pointers and unresolved arguments stay read-only.

These numeric edits are staged in memory. **File → Save** and **Save As** verify the rebuilt FastFile against the expected edits. Verification checks the serialized values and structure. Rendering, playback and physics behavior still require an in-game check.

Select a table in **String Tables** to preview it in the tab. Double-click or choose **Open in window** for a separate view. The grid and **Export CSV** show resolved text in its original cell. Hover over **Ref** to see an address outside the known string map. CSV writes those addresses as `[unresolved 0x…]` and leaves null cells blank.

The viewer recognizes numbered placeholder rows such as `a0,b1,c2` by their contents. **Show row 0** reveals them. Tables with a first text row offer **Use row 0 as headers**. **Column headers…** sets display names for any loaded table. CSV export includes row 0 and pending cell edits and excludes custom display names.

For a verified WaW PS3 table with resolved text, double-click a cell or press **F2** to compare its original and pending values. **Apply** stages only that cell. **Revert cell**, undo and redo, and **Review changes** work before **Save** or **Save As**. Project files retain staged edits. To edit row 0, reveal it or turn off **Use row 0 as headers** first.

## Footer Section

### CoD4/WaW Footer (12+ bytes)

This example shows an empty raw file with an inline name. A WaW PS3 zone can also end with a [shared-name marker](#waw-ps3-rawfile-with-a-shared-name) or have no marker. The [rebuilder](WaW_PS3_Editing.md#where-the-bytes-move) checks the last parsed record before choosing the insertion point. Delayed images and padding can follow the marker.

```
[4 bytes]  Inline name pointer: 0xFFFFFFFF
[4 bytes]  Payload length: 0
[4 bytes]  Inline data pointer: 0xFFFFFFFF
[N bytes]  Zone name including its NUL terminator
[1 byte]   Empty payload terminator: 0x00
```

### MW2 Footer (16+ bytes)
```
[4 bytes]  Marker: 0xFF 0xFF 0xFF 0xFF
[4 bytes]  Padding: 0x00 0x00 0x00 0x00
[4 bytes]  Padding: 0x00 0x00 0x00 0x00
[4 bytes]  Marker: 0xFF 0xFF 0xFF 0xFF
[N bytes]  Zone name (null-terminated with extra null)
```
