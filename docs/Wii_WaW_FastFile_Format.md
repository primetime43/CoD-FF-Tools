# WaW Wii FastFile Format

## FastFile Container

| File offset | Contents |
|-------------|----------|
| `0x00`–`0x07` | `IWffu100` |
| `0x08`–`0x0B` | `00 00 01 9B` (version `0x19B`, big-endian) |
| `0x0C`–EOF | One zlib stream ending at its zlib trailer |

## Zone Layout

Wii uses big-endian fields and a 56-byte zone header. Fields through `BlockSizeVertex` share the [52-byte header offsets](ZoneFileFormat.md#zone-header-52-bytes). The extra `BlockSizeIndex` word shifts the asset-list fields four bytes.

| Zone offset | Field | `credits.zone` example |
|-------------|-------|------------------------|
| `0x24` | `BlockSizeIndex` | `0x00009890` |
| `0x28` | `ScriptStringCount` | `205` |
| `0x2C` | `ScriptStringsPtr` | `0xFFFFFFFF` |
| `0x30` | `AssetCount` | `1045` |
| `0x34` | `AssetsPtr` | `0xFFFFFFFF` |
| `0x38` | First byte after the header | Script-string data when present |

In the retail example, `ZoneSize` is the decompressed length minus `0x28`. Allocation values are zone-specific. The generic key `BlockSizeIndex` records the size of the [Wii collision block](#wii-map-memory-blocks) in the sampled zones.

Each inline asset record is `[type BE][0xFFFFFFFF]`. WaW Wii uses `CoD5AssetTypePC` IDs, including `0x07` for `techset`, `0x08` for `image`, `0x17` for `localize` and `0x20` for `rawfile`. The rawfile size field is big-endian.

## Tool Support

Wii XAnims in the samples follow the big-endian 0x5C-byte console header with eleven groups at +0x12. The reader retains track offsets, root motion and event markers for playback and resolves names through the Wii script string table. See [timing edits](ZoneFileFormat.md#waw-fixed-layout-saves).

The editor uses [fixed-layout saves](ZoneFileFormat.md#waw-fixed-layout-saves) for verified Wii zones. Wii TechSets use a 0xD8-byte header with technique slots starting at +8, excluding the final runtime word. Empty menu lists can have an inline pointer and zero children. The observed console animation header is 0x5C bytes. The sound driver record has a fixed 0x5C04-byte body followed by its inline name. The editor exposes these settings read-only. These observations improve range coverage in partial files such as `common.ff` and `code_post_gfx_mp.ff`. See [sample coverage](SupportedFormats.md#waw-editor-coverage-beyond-ps3).

The same-platform builder preserves the source `BlockSizeTemp` and `BlockSizeVertex` on same-platform rebuilds. Retail `ber1.ff` passed a byte-for-byte zone round-trip. Edited rawfiles have been tested in-game on Wii hardware for both WaW and CoD4 Reflex.

### WaW Wii serialized assets

These layouts come from a structural walk of the sampled Wii files. The reader follows inline fields in order and stops on an unknown layout. Shared references consume no additional serialized body. The sizes describe file bytes. Runtime allocation, hardware rendering and all individual settings have not been verified. See [InlineAssetReader](../FastFileLib/InlineAssetReader.cs) and [Wii child streams](../FastFileLib/InlineAssetReader.Wii.cs).

| Asset | Observed structure |
|---|---|
| Weapon | 0xAE0-byte root. Known pointer fields through +0x9A8 follow the weapon child order. Flame tables at +0x99C and +0x9A0 have a 0x1DC-byte body, name, material references and four sound aliases. The additional fixed tail remains opaque. The [weapon editor](ZoneFileFormat.md#native-weapon-fields) supports 392 header fields, resolved accuracy points and 106 floats per flame table. Three flags use the first byte of a four-byte slot. [Weapon bindings](ZoneFileFormat.md#native-weapon-links) use 16-bit big-endian script IDs and four-byte sound alias slots. The viewer keeps embedded model bindings and references to known model pool slots. The allocation walk resolved 33 shared weapon names in the samples. A packed name without a verified target remains read-only and displays its address. See [packed link edits](ZoneFileFormat.md#native-weapon-links). |
| Effect | 0x24-byte root. Three counts at +0x10 through +0x18 give the total number of 0x100-byte elements. Each can own sample arrays, visuals, additional effect names and a trail. Model and material visuals use Wii readers. [Local emitters and curves](ZoneFileFormat.md#waw-pc-and-wii-effects) support fixed-size edits. The audit found 10,103 emitters and 42 trails across 28 files. |
| Impact effects | Eight-byte header and optional 16 rows of 35 effect pointers each. An inline empty name occurs in the samples. Eight tables contained 3,396 nonempty slots, all linked to known effect records. A named reference may still need a provider. |
| Physics | 0x30-byte preset or an eight-byte constraints header followed by 16 slots of 0x98 bytes. The samples contained 46 standalone and 59 embedded presets. Of these, 85 allowed [fixed-size edits](ZoneFileFormat.md#waw-pc-and-wii-physics). The two standalone constraint tables had no active slots. Embedded tables in `ber1.ff` had eight active slots. |
| Destructible | 0x14-byte root followed by the optional pristine model and 0xF8-byte pieces. Each piece contains five 0x28-byte stages before the piece fields. The viewer follows inline models and verified earlier model slots. [Health edits](ZoneFileFormat.md#waw-wii-destructibles) keep that layout intact. |
| Sound | 12-byte list header, 0x74-byte aliases and 20-byte sound file descriptors. Kind 2 can store a directory and filename. Kind 1 can own a 0xA8-byte sample header with name at +0, byte count at +4 and data pointer at +0xA4. Kind 3 has paths followed by an optional primed sample at +16 (data pointer and byte count). The viewer exposes verified volume, pitch and distance ranges. |
| Pack index | 0x1C-byte header with tag 0x304B4150 at +4, count at +0x0C and a pointer to 12-byte entries at +0x18. Each entry stores a hash, offset and size. Both `sound.pak` indexes declare 13,291 entries, 2,048-byte alignment and a data start of 159,744. |
| Lights and fonts | A 16-byte light definition can own an image at +4. A 24-byte font header can own two materials and 24-byte glyphs. |

### Wii font materials

The 24-byte header stores the name, pixel height, glyph count, normal and glow material pointers and glyph pointer, in that order. A glyph stores the 16-bit code, signed X and Y offsets, advance, width and height followed by four big-endian UV floats at +8.

[Font material resolution](../FastFileLib/InlineAssetReader.Wii.cs) uses a relationship inferred from the sampled fonts. In an inserted material pair (`0xFFFFFFFE`), each glow binding can reference the image pointer at +12 of the corresponding 16-byte normal texture binding. The reader checks the binding hashes, inline image names and pointer spacing. It accounts for the four-byte insertion slot, material name, aligned binding table, image names and aligned eight-byte states to derive the expected pair of block addresses. A later font must reference both addresses and the earlier pair must be unique. Without that evidence the viewer leaves the packed links unresolved.

For the preview, a matching-size `alphaMap` (hash `0x0A301628`) supplies glyph coverage over the `colorMap` (`0xA0AB1041`). For a named external material the viewer can use a single matching image from a same-platform companion. It decodes that image using the companion's own zone offsets. These rules affect previews only.

### Wii materials and images

The 51 technique state indices start at +0x18. Wii techniques use 28-byte passes. The viewer shows the resource at +8, retaining a packed pointer when no name is available. State records contain two big-endian words. See [sampler, sort key and atlas edits](ZoneFileFormat.md#waw-pc-and-wii-materials-and-images) for the byte fields, sample evidence and write limits.

The 0x60-byte material stores texture, constant and state counts at +0x4B through +0x4D. The four pointers starting at +0x50 select the technique set and those tables. The 0x54-byte image stores map type at +0, width and height at +4 and +6, GX format at +8, mip flag at +9, byte count at +0x38, 16-bit dimensions at +0x3C, pixel pointer at +0x44 and name pointer at +0x50. The inline pixel stream follows the name. Each face stores successive levels in whole tiles down to 1 × 1 when mipmapped.

[PNG replacement](ZoneFileFormat.md#replacing-a-texture-from-a-png) writes GX tiles in the original order. CMPR uses four 4 × 4 blocks per 8 × 8 tile with big-endian RGB565 endpoints and high-bit-first selector pairs. Alpha below 128 selects transparency. I4 and I8 store grayscale. IA8 stores alpha and intensity. RGBA8 separates the alpha/red and green/blue planes. RGB5A3 uses opaque 5-bit channels or 3-bit alpha with 4-bit channels. C8 uses one RGB5A3 palette across the stored mip levels. The encoder uses weighted median cuts if the reduced colors exceed 256 entries. It preserves unused palette entries and the separate 28-byte descriptor. Review the quantized result before saving.

The audit decoded all 48,803 stored face and level combinations from 7,595 images. Formats included CMPR, I4, I8, IA8, RGB5A3, RGBA8 and C8. The 295 C8 records had a 512-byte palette at the end of the pixel payload and a separate 28-byte descriptor selected by +0x10. Its +16 field matched the palette offset. RGB5A3 palette interpretation is inferred from the samples. Colors and face orientation have not been checked against a running Wii.

### Wii XModel geometry

For [resizing](ZoneFileFormat.md#waw-fixed-layout-saves), the allocation walk treats the model header as temporary. In the sampled common and startup files, type 4 vertex data and GX command lists align to 32 bytes in block 4. The optional float positions at surface +0x48 align to 16. Type 1 attributes use four-byte alignment. These are memory boundaries inferred from packed references and final block sizes. They add no bytes to the file. A shared array must fit a previous allocation, and the draw bindings must reference recorded attribute starts. Wii map previews can still decode surfaces without a complete allocation walk.

The 0xE4-byte model starts with the name pointer, bone, root and surface counts. Bone children precede surfaces. The surface and material pointers are at +0x20 and +0x24. Four 24-byte LOD records start at +0x28. Within each LOD, the surface count is at +4 and the first surface is at +6. Collision records use a 36-byte stride, bone information uses 40 bytes, and the optional array at +0xBC uses 24 bytes per first-LOD surface.

The collision surface pointer is at +0x8C and the count at +0x90. A 36-byte record stores the bounds, bone at +24, contents at +28 and flags at +32. The model stores contents at +0x94, radius at +0x9C, bounds at +0xA0 and the number of display LODs at +0xB8. The signed collision LOD at +0xBA can be 4. In this case two shorts at +0x88 and +0x8A give a separate collision surface count and first surface index. The editor keeps that range out of the display LOD picker.

Each 0x4C-byte surface can have blend data, rigid groups, collision trees and triangle indices. Its final fields describe these additional streams.

| Offset | Child |
|---|---|
| +0x3C, +0x40 | Count and pointer for 32-byte vertex array descriptors. Type 1 uses the count at +2, byte stride at +6, fractional precision in the low five bits at +9 and data pointer at +0x1C. A type 4 descriptor, including one after a type 1 descriptor, can supply 16-byte float positions and skin data. |
| +0x44 | Optional 64-byte draw header. The binding count and pointer are at +0x1C and +0x24. Eight-byte bindings identify position, normal, color and UV arrays by IDs 9, 10, 11 and 13. The command pointer and byte length are at +0x2C and +0x30. |
| +0x48 | Optional 16-byte position records. When paired with direct triangle indices and no decoded draw list, the viewer labels these as secondary geometry. |

[The draw reader](../FastFileLib/WaWWiiDraw.cs) handles triangle lists (0x90) and strips (0x98). The position and normal index modes are bits 9–10 and 11–12 of the word at +0x34. UV uses bits 0–1 at +0x38. Mode 2 selects a byte and mode 3 a big-endian short. The model preview combines the position, normal, optional color and UV indices, maintains alternating winding and skips repeated vertices joining strips. The face count at +0x3C can include dropped degenerates.

The viewer selects a drawable LOD when available. On `mp_makin.ff`, the first model supplied two surfaces and 197 triangles at LOD 1. GLB export includes skinning when the selected geometry has a complete bind pose and weights. The four blend counts start at surface +0x0C, the blend pointer at +0x14 and the rigid count and pointer at +0x20 and +0x24. The [skin reader](../FastFileLib/WaWModelSkin.cs) checks big-endian joint offsets in units of 64. For ordinary GX draws with one position per source vertex, the position index selects the weights. When counts differ and no type 4 program is available, only uniform weights are safe. Eight sampled surfaces have several rigid groups without a verified mapping. Their geometry remains static. The 3,273 surface records without drawable geometry all had null descriptor and draw pointers. Some decoded meshes extend beyond their apparent model bounds. The preview has not been checked against Wii rendering.

### Wii skin program

The following interpretation comes from the supplied files. The [decoder](../FastFileLib/WaWWiiSkin.cs) uses the type 4 descriptor's big-endian position count at +2. The pointer at +4 addresses 16-byte input records. The 32-bit count at +28 includes additional influence records. The pointers at +8 and +12 address weights and instructions. The halfword at +24 counts two-byte weight words and the byte at +26 counts 64-byte instruction blocks. The position and normal bindings describe a 28-byte output stride. Model draws keep distinct vertices across color seams, without simulating a color shader.

Each opcode is a big-endian halfword. All except 10 and 13 take one halfword operand.

| Opcode | Observed behavior |
| --- | --- |
| 11, 15 | Queue a count of record pairs, then begin the next queued batch. The purpose of the operand on 15 is unknown. Samples use 0 through 4. |
| 1, 2, 3 | Set joints A and B from the high and low bytes, or set A or B individually. |
| 4, 5, 6 | Emit the specified number of rigid A, rigid B or weighted A/B positions. Each weighted position consumes two weight bytes. |
| 7, 8, 9 | Add A, B or both to previously emitted two-joint positions. Each addition consumes two weight bytes and a big-endian target index. A single addition uses the low byte. |
| 12, 13 | Flush a count of output pairs and close the batch. Batches containing only additions close without a flush. |
| 10 | End the program. Ignore unused bytes in its final block. |

The reader checks counts, joint ranges, distinct influences, batch boundaries and weight consumption. Byte totals from 254 through 256 are normalized to one. The last pair may contain an unused position, which a draw must never index. The output is indexed by GX position, so vertices split by other attributes retain the same weights.

Across 1,957 type 4 surfaces, each of 1,085,126 decoded joint and weight combinations had a counterpart among the same surface's conventional weights within 1.5 units on a 255 scale. This comparison checks the combinations present, without establishing the correspondence of individual original and GX vertices. A separate playback check exercised five character and clip pairs from `ber1.ff`.

### Shared draw commands

Both world surfaces and XModels can reuse earlier GX commands. [The Wii reader](../FastFileLib/InlineAssetReader.Wii.cs) records a command list when the last inline attribute array ends at the draw header and its binding supplies a block 4 address. Subtract one from that packed address, add the array bytes, 64 header bytes and eight bytes per binding, round up to 32, then add one. No alignment bytes are consumed from the file. The reference must match that address, the command byte length, triangle count, both format words and the kind of surface. Ambiguous references remain unresolved.

For XModels, a complete [allocation walk](../FastFileLib/WaWNativeBlock.cs) can also establish a typed draw command target directly. Both draws must agree on byte length, triangle count and ordered index widths. This permits reuse between different channels that consume the same index widths. The same walk resolves shared bone, weight, program and vertex arrays only when the requested elements fit within an earlier allocation of the right type and stride, starting at an element boundary.

A shared list uses the referring surface's attribute buffers. The mesh reader requires usable arrays, complete command boundaries and valid attribute indices. The observed model references recovered 1,297 additional prop colliders on the supplied maps.

### Wii map memory blocks

The [allocation reader](../FastFileLib/WaWNativeBlock.cs) follows two independent memory cursors in file order. These rules were inferred from packed references and observed allocation totals across 26 Wii map FastFiles. Both sizes are big-endian. Addresses below include the one-based pointer bias.

| Header offset | Block | Address of first byte | Observed data |
| --- | --- | --- | --- |
| 0x18 | 4 | 0x80000001 | Asset table, strings, shared planes, game-world trees and inline asset data |
| 0x24 | 7 | 0xE0000001 | Collision instances, sides, edges, nodes, leaf indices, vertices, triangles, partitions and brushes |

A side stored in block 7 can refer to a plane in block 4. When a script grows before that plane, the writer recalculates the plane address including alignment. The side moves in the serialized file, while its block 7 address stays fixed. A pointer into the border array stays fixed as well. Only verified pointer fields participate. The [round-trip tests](../FastFileCLI.Tests/WiiWaWMapRoundTripTests.cs) exercise this distinction and combine script growth with navigation and light edits.

The [collision reader](../FastFileLib/InlineAssetReader.Collision.cs) aligns triangle indices to two bytes, walkability data to one and brush records to 16. A 20-byte partition uses the byte at +1 for its border count and the pointer at +16 for its 28-byte border records. A zero-count span may start immediately after the final border. Nonempty spans must fit. The brush vertex count at +72 constrains the pointer at +76. The path tree in the game world uses 16-byte nodes in block 4. A packed child must land on a node boundary.

### Wii world geometry

The [graphics world](ZoneFileFormat.md#waw-pc-and-wii-map-records) has a 0x3DC-byte header and 96-byte surfaces at the pointer at +0x2D4. Material is at surface +44. Descriptor count, descriptor pointer and draw pointer are at +76, +80 and +84. Unlike XModels these records have no final position pointer. Position arrays can use a 12-byte float stride. Bindings can include color and multiple texture coordinate arrays. The decoder consumes each declared index and uses channel 9 for position and 13 for UV.

The count at +0x40 and array at +0x44 describe 36-byte groups. Each contains a surface-index array pointer at +20, name pointer at +24, apparent byte size at +28 and unsigned 16-bit count at +32. On `mp_makin.ff`, the 90 groups cover exactly the 1,328 surfaces with no draw pointer. The group names alone do not establish a provider file.

For a world draw with inline commands, the last inline attribute can supply a block 4 address through its binding at +4. When that array ends exactly at the draw record, add its byte length, the 64-byte draw header and eight bytes per binding to its unpacked address. Align to 32 and repack. A later world draw can reuse these commands when the pointer at draw +44, byte length, triangle count and both format words match. This sample-derived calculation consumes no extra file bytes.

The [allocation walk](../FastFileLib/WaWNativeBlock.cs) supplies another source of verified addresses. After a complete walk, the world and XModel readers resolve shared attribute pointers at descriptor +28, including a UV array reused within one draw. The requested range must fit the previous allocation at the same stride and start on an element boundary. A shared color descriptor before position and normal moves to the third binding only when its address matches channel 11. A world draw can also reuse an earlier model's commands at the exact allocation start when the byte length, triangle count and ordered index widths agree. Each draw uses its own attributes. The decoder checks every index against that draw's array counts.

Across 26 local Wii worlds the scene decoded 9,720 static surfaces with 521,303 triangles. Resolving shared arrays recovered 647 surfaces and shared command lists recovered another four. The other 46,183 surface records comprised 45,560 grouped surfaces without resolved draws, 613 local draws outside brush zero and 10 other unresolved surfaces. These counts describe the supplied zones. They do not establish whether additional files provide the missing geometry.

The [navigation reader](../FastFileLib/InlineAssetReader.World.cs) decodes big-endian node and link tables, chain indices, visibility and inline trees in both game-world types. The 15 campaign and eight multiplayer maps with links had 302,291 directed links. Offline tests removed and restored selections across all 23 maps, including whole outgoing lists. The restored zones matched the originals byte for byte. The editor keeps [restore records](ZoneFileFormat.md#waw-fixed-layout-saves) in the declared visibility allocation. Retail behavior has not been tested.

The common world stores big-endian [primary lights](ZoneFileFormat.md#waw-fixed-layout-saves). In the sampled Wii maps, the collision and graphics worlds share a packed block 4 address for the earlier inline common-world name. The reader requires the same aligned address and matching map name before using that address as a base. The first definition string is at `base + align4(mapNameBytesIncludingNul) + 72 * lightCount`. Further inline strings follow consecutively. Only exact recorded string starts resolve, including shared names used by later `lightdef` assets. Other addresses remain unresolved. This relationship is inferred from the samples. All 560 named lights matched definitions across 26 maps. Attenuation images may still be external.

Static model count is at +0x288. Instances at +0x2DC have 64-byte records. The three axis vectors at +0 already include the scale at +48. Translation starts at +36 and the XModel reference is at +56. Map rendering uses complete display LODs only. Secondary position arrays remain available for individual model inspection.

[Placement editing](ZoneFileFormat.md#waw-fixed-layout-saves) uses big-endian floats and local XModel bounds at +0xA0. It preserves the trailing 12 bytes of each instance. The halfword at +62 does not consistently identify a collider. The editor pairs by shared model pointer, origin and compatible inverse axes. Nine `static_peleliu_sandbag` placements on `mp_hangar.ff` and 25 on `pel2b.ff` matched by pointer and origin but had differing draw and collision scales. They remain locked. A verified transform link can be saved even when the collision triangles are unavailable for walking.

For walking, the collision map points to 80-byte static model records at +0x14. Each record has an XModel reference at +4, origin at +8, three inverse axes at +20 and world bounds at +56. [Collision pairing](../FastFileLib/WaWPropCollision.cs) checks the pointer, position and inverse transform against the graphics instance. The declared collision LOD must have one surface per collision record. Transformed triangles must fit the stored bounds within half a world unit. This tolerance is an editor check. The sampled maps contain ambiguous matches and unavailable meshes that the preview skips.

Many Wii surfaces declare triangles without serialized draw lists. The viewer skips them, unresolved arrays and local brush geometry. The separate collision overlay can help locate missing scenery. The observed water data at +0x3C8 and +0x3D4 uses 700-byte and 24-byte records respectively. These sizes describe the observed stream boundaries. Shader behavior remains unverified.

### Embedded Wii audio

The [mix offsets and scaling](ZoneFileFormat.md#waw-fixed-layout-saves) were inferred from the local data. For 1,379 distinct list-name and variant-index pairs present on both PC and Wii, all pitch minima and maxima matched the PC values multiplied by 4,096 and truncated. The same comparison at scale 32,768 matched 1,349 volume minima and 1,317 maxima. All 104,499 Wii variants had ordered ranges. Platform values can differ. The editor always uses the values from the open file. Probability and reverb are unverified on Wii.

The tested loaded samples contain a 160-byte metadata block at +4. A primed buffer starts with the same block. Offsets below are relative to this block.

| Offset | Observed content |
| --- | --- |
| +0 | Full compressed byte count, excluding metadata |
| +8, +12 | Sample frames and rate in Hz |
| +16, +76 | 60-byte DSP ADPCM channel records. A zero second record indicates mono. |
| Per channel +0, +4, +8 | Start nibble 2, inclusive final nibble, zero |
| Per channel +12 | Eight pairs of signed big-endian predictor coefficients |
| Per channel +44, +48 | Initial gain and predictor/scale, followed by two signed history samples |

The supported layout stores whole channels sequentially, each padded to 32 bytes. Each 8-byte frame encodes 14 samples. The WAV exporter checks the declared size, sample count, channel headers and frame predictors before returning interleaved signed 16-bit PCM. It decodes only available whole frames of mono primes. Stereo primes remain unsupported. These rules come from local samples and do not establish runtime loop or mix behavior.

## CoD4 Wii (Reflex Edition)

Reflex uses the same container and zone header size with version `0x1A2` and the CoD4 Xbox 360 asset IDs. Its `techset`, `image` and `rawfile` IDs are `0x06`, `0x07` and `0x20`. The Reflex-specific `packindex` is `0x22`. Retail `_temp` files can have a zero `ScriptStringsPtr` when the count is zero. `_load` files contain load-screen assets, and `_loose` files can contain texture pack indexes for `.pak` archives.

Pass the game explicitly when compressing a bare Reflex zone because it shares WaW Wii's header layout.

```powershell
ffcli compress map_temp.zone map_temp.ff --game cod4 --platform wii
```
