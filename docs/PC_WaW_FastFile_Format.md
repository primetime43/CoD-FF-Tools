# WaW PC FastFile Format

## FastFile Container

| File offset | Contents |
|-------------|----------|
| `0x00`–`0x07` | `IWffu100` |
| `0x08`–`0x0B` | `83 01 00 00` (version `0x183`, little-endian) |
| `0x0C`–EOF | One zlib stream ending at its zlib trailer |

## Zone Layout

PC uses the [52-byte zone header](ZoneFileFormat.md#zone-header-52-bytes) in little-endian order. The seven block-size fields end at `BlockSizeVertex` (`0x20`). `ScriptStringCount` is at `0x24`, `AssetCount` is at `0x2C`, and the section after the header starts at `0x34`. The asset table follows any script-string data. Each inline record contains a little-endian type word and `0xFFFFFFFF`. A record viewed four bytes into the table can appear pointer-first.

| Asset | PC type ID |
|-------|------------|
| `techset` | `0x07` |
| `image` | `0x08` |
| `menufile` | `0x15` |
| `localize` | `0x17` |
| `rawfile` | `0x20` |
| `stringtable` | `0x21` |

The [12-byte rawfile header](ZoneFileFormat.md#raw-file-entry-format) also stores its size field little-endian. Retail samples including `default.ff`, `patch.ff`, and `credits.ff` store `ZoneSize` as the decompressed length minus `0x24`. `BlockSizeLarge`, `BlockSizeTemp`, and `BlockSizeVertex` are zone-specific values. For example, `BlockSizeTemp` is `0x1C` in `default.ff` and `0x200364` in `credits.ff`.

## Tool Support

The editor uses [fixed-layout saves](ZoneFileFormat.md#waw-fixed-layout-saves) for verified PC zones. Menu ranges are available for inspection. PC-to-PC rebuilds preserve source allocation values when available. Builds from scratch use `ZoneBuilder` defaults. Retail samples have passed byte-for-byte zone round-trips through decompression and recompression. In-game verification of edited PC output is pending.

### PC materials and images

The 59 technique state indices start at +0x20. The eight bytes at +0x18 were zero in all sampled definitions. The 0xF8-byte TechSet has 59 pointers starting at +0x0C. Its techniques use 20-byte passes. State records contain two little-endian words. See [sampler, sort key and atlas edits](ZoneFileFormat.md#waw-pc-and-wii-materials-and-images) for the byte fields, sample evidence and write limits.

The 0x70-byte material stores texture, constant and state counts at +0x5B through +0x5D. Four pointers starting at +0x60 select the technique set and those tables. The 0x24-byte image has map type at +0, load pointer at +4, 16-bit dimensions at +0x18 and name pointer at +0x20. After the name, an inline 16-byte load definition supplies a level count at +0, dimensions at +2, format at +8 and byte count at +12. A zero level count indicated a complete chain in the samples.

[PNG replacement](ZoneFileFormat.md#replacing-a-texture-from-a-png) accepts a complete local face. A load definition with a zero level count must contain the complete chain down to 1 × 1. A count of one accepts just the base level. Other explicit counts remain unsupported. The encoder writes little-endian A8R8G8B8 and luminance bytes for L8. X8R8G8B8 (preserving X), A8L8, DXT1, DXT3 and DXT5 have synthetic replacement tests only. The external IWI loader does not grant write access to those files.

Of 601 image records, 61 were references and 520 load definitions had no pixel payload. The remaining 20 decoded as little-endian A8R8G8B8 (21) or L8 (50), including five cubemaps. The check covered 225 face and mip combinations. The three remaining X8R8G8B8 headers describe one cube and two 2D images. The PC sample folder contained no external texture archives.

### External PC textures

Use **Images → Load PC textures** and select one or more `.iwd` archives or loose `.iwi` files. To change the selection, select the full set of sources together. **Clear textures** releases the links. These are preview and export inputs only. A zone refresh after saving rechecks the bindings. Opening a different file starts with its own sources.

[WaWPcTextureSet](../FastFileLib/WaWPcTextureSet.cs) compares loose basenames or the complete path under `images/` in an IWD ZIP with the requested image name, ignoring case. Archive contents are read into memory without extracting files. Duplicate requested names in the chosen sources are ambiguous and skipped. A matching definition needs 2D dimensions, depth 1 and the same pixel format. The viewer keeps up to 256 MiB of matched IWI files. An empty result preserves the previous links. Missing packed pointers and reference-only headers lack enough information to match.

The 28-byte [IWI v6 header](https://github.com/rehan-remade/universal-modder/blob/main/knowledge/games/call-of-duty-world-at-war/waw-mod-tools-fastfiles-iwds-and-zombies.md#texture-library--iwi-v6-format) stores magic `IWi`, version 6, format and flags, then three little-endian 16-bit dimensions. Four little-endian file lengths at +12 describe the first four picmip levels. The reader checks each present level against the file end while walking backwards to byte 28. It accepts a single level when bit 1 is set and otherwise expects a full chain. Supported 2D format IDs are 1, 3, 4, 11, 12 and 13 for A8R8G8B8, A8L8, L8, DXT1, DXT3 and DXT5 respectively. External cubemaps, volumes and RGB24 are unsupported. External byte offsets never become zone offsets.

An offline integration check used generated IWI data in a test archive with the names, formats and sizes of 62 real `credits.ff` headers. They linked to 22 XModel surfaces. Map export included six textures on 95,538 of 192,094 triangles. The check covered preview, export and clearing links. Retail IWD decoding and in-game appearance remain unverified.

### Retail PC body observations

The following little-endian layouts are based on the files in the [WaW sample audit](SupportedFormats.md#waw-editor-coverage-beyond-ps3).

- XAnim uses a 0x58-byte header. Bone and notify counts at +0x1B and +0x1C describe arrays at +0x30 and +0x50. The optional delta pointer is at +0x54. Indices are two bytes when the frame count exceeds 255. The sample files have nine groups starting at +0x12. The first five describe identity, animated planar, animated full, constant planar and constant full rotations. Planar keys store Z and W. Full keys store X, Y, Z and W. The [decoder](../FastFileLib/WaWXAnimDecoder.cs) normalizes signed little-endian shorts and checks that all streams are consumed. The final four groups describe translations. See [timing edits](ZoneFileFormat.md#waw-fixed-layout-saves).
- XModel uses a 0xE4-byte header. Four 28-byte LOD slots start at +0x28. Each 0x40-byte surface has vertex and triangle counts at +2 and +4, index data at +0x0C and interleaved vertices at +0x1C. Positions are three little-endian floats at the start of each 32-byte vertex. Each triangle uses three little-endian 16-bit indices. Inline blend data precedes vertices. Rigid groups and their optional collision trees precede indices.
- The XModels browser reads inline bind poses and previews available meshes. After the allocation walk succeeds, it also resolves shared bone, pose, blend, rigid group, vertex and index buffers. Each packed target must start on an element boundary and fit within an earlier allocation of the matching type and stride. The preview decoded geometry and skin weights on all 940 surfaces of 70 model records in `localized_mp_castle.ff`. A GLB check on the first model of `credits.ff` produced six surfaces and 4,556 triangles at LOD 0. The four influence counts start at surface +0x10. The blend pointer is at +0x18 and the rigid count and pointer are at +0x24 and +0x28. Joint offsets in both arrays are little-endian multiples of 64. The weight for the first joint is the remaining fraction after the other unsigned 16-bit weights. Complete meshes with verified bind poses and weights support skinned GLB export. At vertex +16 the reader exposes the little-endian color word. The packed word at +20 stores V then U in little-endian half floats. For each direction at +24 and +28, subtract 127 from the first three bytes and multiply by `(byte3 + 192) / 32385`. Across 938,156 sampled triangles the median absolute dot product of the decoded tangent with the U direction was 0.989, versus 0.110 with the axes swapped. This is sample evidence. The Vertices tab shows the decoded tangent and normal. GLB exports UVs and normalized normals. The sampled PC model materials lacked embedded color pixels.
- The 0x9AC-byte weapon root can own model, alias, material, string and accuracy graph data. Unhandled inline effects and flame tables stop the reader. The editor retains inline string slots and embedded models. Known packed model references resolve through prior model pool slots. The 392 [fixed weapon fields](ZoneFileFormat.md#native-weapon-fields) use little-endian reads and writes. Resolved accuracy points are read-only. Only `syrette` in `patch.ff` was present for PC testing. Its four editable [packed animation links](ZoneFileFormat.md#native-weapon-links) reuse earlier XStrings. Its three notetrack keys and three sound values use little-endian 16-bit script IDs. The Bindings tab can reassign those IDs by role.
- Sound aliases have a 0xB8 stride. The eight editable [mix fields](ZoneFileFormat.md#waw-fixed-layout-saves) are little-endian floats. They belong to the alias and can be changed even when the clip is stored elsewhere. A streamed file descriptor uses 20 bytes, kind 2, directory at +8 and filename at +12. Kind 1 can own a 12-byte loaded sample header (name, data pointer, size). Kind 3 adds a primed sample pointer at +16. The primed header has a name pointer followed by the data pointer and length. The six embedded previews in the sample set are partial MS ADPCM WAV streams. The sound viewer reads declared RIFF chunks and exports only complete audio blocks, updating the RIFF, fact and data sizes. Full streams stored elsewhere and unresolved shared descriptors remain unavailable.
- [Physics presets](ZoneFileFormat.md#waw-pc-and-wii-physics) use a 0x30-byte body. The sample set contained five embedded presets in `credits.ff` and three localized multiplayer files. All five passed little-endian edit, reopen and reversal checks. Standalone PC presets have synthetic coverage only.
- [Effects](ZoneFileFormat.md#waw-pc-and-wii-effects) have a 0x24-byte root and 0x100-byte elements. `credits.ff` contains six local definitions and one reference. The editor reads 28 elements with 267 velocity and 198 appearance samples. Timing, motion, counts and fixed-size curves use little-endian scalars. The PC files supplied for the audit had no impact tables or trails.
- The [graphics world](ZoneFileFormat.md#waw-pc-and-wii-map-records) has a 0x320-byte header. Index count and pointer are at +0x10 and +0x14. Vertex count and pointer are at +0x34 and +0x38. Each 44-byte vertex starts with XYZ floats and contains UV at +20. The surface array pointer is at +0x2A8. Each 52-byte record gives the vertex base at +4, 16-bit vertex and triangle counts at +8 and +10, first index at +12, and material pointer at +20. Indices are unsigned 16-bit values relative to the vertex base.
- Game worlds use little-endian [path nodes and links](ZoneFileFormat.md#waw-fixed-layout-saves). The supplied `credits.ff` has 26 nodes and no outgoing links. The intro and outro have no nodes. The viewer supports these read-only cases. Removal and restoration were exercised on synthetic little-endian single-player and multiplayer graphs.
- The common world uses little-endian [primary lights](ZoneFileFormat.md#waw-fixed-layout-saves). Each of `credits.ff`, `intro_pac.ff` and `outro.ff` has one active directional light. RGB and direction edits passed offline save and reopen checks. Point lights and spotlights have synthetic PC coverage only.
- Static model count is at +0x25C. The instance array at +0x2B0 uses 92-byte records. Translation starts at +4, the three unscaled axis vectors at +16, uniform scale at +52 and XModel reference at +56. The 33 placements in `credits.ff` resolve to two models. Each transformed mesh fits its corresponding stored bounds within two game units. [Placement editing](ZoneFileFormat.md#waw-fixed-layout-saves) uses little-endian floats and the local model bounds at +0xAC for rotations. All 33 placements passed offline translation, rotation and scale checks. The PC samples support visual checks only. Editing a matched PC static collider remains disabled.
- [First-person walking](ZoneFileFormat.md#waw-pc-and-wii-map-records) uses little-endian planes, brush sides and player clip flags. The plane pointer in the graphics header is at +0x10C. All three PC maps in the sample set had static brushes. Only `credits.ff` had additional sloping or angled sides. No sample contained terrain triangles or static model colliders.
- The large Bink raw file in `ui.ff` exceeds the recovery scanner's 10 MB limit. At a known PC raw file boundary, a larger `.bik` requires a BIK signature, matching embedded length plus eight bytes and the raw terminator. The editor offers the original bytes for export and keeps them out of the text editor.
