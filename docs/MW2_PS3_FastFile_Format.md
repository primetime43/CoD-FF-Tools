# MW2 PS3 FastFile & Zone Format Documentation

This document details the MW2 PS3 FastFile (.ff) and Zone file formats discovered during the development of CoD-FF-Tools. This information was gathered through reverse engineering and binary analysis of working MW2 PS3 mod files.

---

## Table of Contents

1. [Overview](#overview)
2. [Two-Level Compression](#two-level-compression)
3. [FastFile Header Structure](#fastfile-header-structure)
4. [Zone File Structure](#zone-file-structure)
5. [Asset Table Format](#asset-table-format)
6. [Raw File Format](#raw-file-format)
7. [Footer Format](#footer-format)
8. [Key Differences from CoD4/WaW](#key-differences-from-cod4waw)
9. [Common Pitfalls](#common-pitfalls)

---

## Overview

MW2 PS3 FastFiles use a more complex format compared to CoD4 and WaW. The key characteristics are:

- **Platform**: PlayStation 3 (Big-Endian byte order)
- **Magic**: `IWffu100` (unsigned format)
- **Version**: `0x0000010D` (269 decimal)
- **Two-level compression**: FF-level blocks + zone-level raw file compression

---

## Two-Level Compression

MW2 PS3 uses two distinct compression layers:

### FF-Level Compression (Outer Layer)

The FastFile itself is compressed in 64KB blocks using **raw deflate** (zlib without header).

| Property | Value |
|----------|-------|
| Algorithm | Deflate (no zlib header) |
| Block size | 65536 bytes (0x10000) |
| Length prefix | 2 bytes, big-endian |
| End marker | `0x00 0x01` |

**Important**: The compressed blocks do NOT have the zlib header bytes (`0x78 0x9C`). The 2-byte zlib header must be stripped when compressing.

```
FF Block Structure:
[2-byte length BE][raw deflate data][2-byte length BE][raw deflate data]...[0x00 0x01]
```

### Zone-Level Compression (Inner Layer)

Individual raw files within the zone CAN be compressed using **standard zlib** (with header).

| Property | Value |
|----------|-------|
| Algorithm | Zlib (with 0x78 header) |
| Header bytes | `0x78` followed by `0x01`, `0x5E`, `0x9C`, or `0xDA` |
| Per-file | Each raw file compressed independently |

**Note**: Not all raw files are compressed. The compression is indicated by the `compressedLen` field in the raw file header.

---

## FastFile Header Structure

MW2 PS3 uses an extended header format with additional fields beyond CoD4/WaW.

### Standard Header (12 bytes)

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0x00 | 8 | magic | `IWffu100` for unsigned |
| 0x08 | 4 | version | `0x0000010D` (big-endian) |

### Extended Header (follows standard header)

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0x0C | 1 | allowOnlineUpdate | Usually `0x01` for patch files |
| 0x0D | 8 | fileCreationTime | Windows FILETIME format |
| 0x15 | 4 | region | Region code (usually `0x00000001`) |
| 0x19 | 4 | entryCount | Number of 20-byte records |
| 0x1D | var | entries | `entryCount * 0x14` bytes (if any) |
| var | 4 | fileSize | Actual FF file size on disk (big-endian) |
| var+4 | 4 | maxFileSize | Separate maximum size field (big-endian) |

The first compressed block starts at `0x25 + entryCount * 0x14`. The load files have four entries (stream at 0x75), Rust has 3,896 and Boneyard has 6,596. `Mw2ConsoleHeader` bounds this table against the physical file length before reading the size words. The [image stream table](#image-stream-table) below describes the sampled entries. The maximum can exceed the stored size. Even the original patch sample differs from the stored size by two bytes, so report discrepancies separately from the stream offset.

### Image stream table

The following interpretation comes from comparing PS3 samples. It has not been confirmed against external archives. Each streamed GfxImage in loader order corresponds to four consecutive records. Unused trailing slots are zero. Each field is a big-endian 32-bit word.

| Offset | Inferred meaning |
| --- | --- |
| +0x00 | Archive ID, observed 1 through 4 |
| +0x04 | Start of stored blocks |
| +0x08 | Exclusive end of stored blocks |
| +0x0C | Skip within first expanded 64 KiB block |
| +0x10 | Logical byte offset, low 16 bits equal the skip |

Subtract the preceding resolution's full chain size from the current size to obtain this slot's contribution. The first slot contributes its full size. Stored ranges can share blocks. Logical contributions are disjoint in each sampled table. Rounding logical starts down and ends up to 64 KiB yields consistent stored offsets wherever a block boundary repeats. None of these addresses point into the zone or the containing FF.

Run `ffcli assets sample.ff --image-streams` for the individual ranges. A standalone zone lacks this table. The archive filenames, compression and physical contents remain unverified. The [texture preview](IW4_Zone_Read_Path.md#ps3-color-map-previews) can read expanded logical data using +0x10 and the archive ID. Stored block offsets cannot substitute for logical offsets.
### Example Header Hex Dump

```
00: 49 57 66 66 75 31 30 30  IWffu100 (magic)
08: 00 00 01 0D              version = 0x10D
0C: 01                       allowOnlineUpdate = 1
0D: XX XX XX XX XX XX XX XX  fileCreationTime
15: 00 00 00 01              region = 1
19: 00 00 00 00              entryCount = 0
1D: 00 02 DA 21              fileSize (example: 186913)
21: 00 02 DA 21              maxFileSize (same)
25: [compressed blocks start]
```

---

## Zone File Structure

The decompressed zone file has a specific structure that differs from CoD4/WaW.

### Zone Header (52 bytes for MW2 PS3)

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0x00 | 4 | XFile.Size | Payload length from 0x24, including the asset list |
| 0x04 | 4 | externalSize | External allocation (usually 0) |
| 0x08 | 4 | blockSizeTemp | Varies, 0x3B4 in patch_mp |
| 0x0C | 4 | blockSizePhysical | Usually 0 |
| 0x10 | 4 | blockSizeRuntime | Usually 0 |
| 0x14 | 4 | blockSizeVirtual | Usually 0 |
| 0x18 | 4 | blockSizeLarge | Block 4 allocation |
| 0x1C | 4 | blockSizeCallback | Usually 0 |
| 0x20 | 4 | blockSizeVertex | Varies, 0x1000 in patch_mp |
| 0x24 | 4 | scriptStringCount | Number of slots including null entries |
| 0x28 | 4 | scriptStringsPtr | Inline or null when empty |
| 0x2C | 4 | assetCount | Number of assets |
| 0x30 | 4 | assetsPtr | `0xFFFFFFFF` placeholder |

The 36-byte XFile header precedes the 16-byte asset list. The exclusive payload end is `0x24 + XFile.Size` in the sampled IW4 layouts. The block sizes describe memory requirements. All twelve samples have zero padding after the payload up to a 64 KiB boundary. See [IW4 coverage and limits](IW4_Zone_Read_Path.md#mw2-ps3-coverage-and-limits).
## Asset Table Format

The asset table follows the zone header and any script strings.

**Note**: For mod files without script strings, the asset table starts immediately after the 52-byte header at offset `0x34`. Offset `0x30` holds the `assetsPtr` placeholder (`0xFFFFFFFF`), which is the last header field — not the first asset entry.

### Entry Format (8 bytes per entry)

The sampled IW4 files use `[type][ptr]`. A stored offset can occupy a pool slot without an inline body. The following table describes the separate legacy mod layout with `[ptr][type]` records.

| Offset | Size | Field | Value |
|--------|------|-------|-------|
| 0x00 | 4 | pointer | `0xFFFFFFFF` (placeholder) |
| 0x04 | 4 | type | `0x000000XX` (asset type ID, big-endian) |

```
Example at offset 0x34:  FF FF FF FF 00 00 00 23  (rawfile type 0x23)
```

**Verified**: This `[ptr][type]` format has been confirmed working by comparing a functional mod's zone file against a broken one. The working mod used `FF FF FF FF 00 00 00 23` format.

### Asset Type IDs (MW2 PS3)

| Type | ID | Hex |
|------|-----|-----|
| rawfile | 35 | 0x23 |
| localize | 26 | 0x1A |

### Asset Table Structure

```
[Entry 0: rawfile]  FF FF FF FF 00 00 00 23
[Entry 1: rawfile]  FF FF FF FF 00 00 00 23
...
[Entry N: rawfile]  FF FF FF FF 00 00 00 23  <- Final entry (footer)
```

The asset count includes all raw files + localized entries + 1 final entry for the footer.

---

## Raw File Format

Retail PS3 raw files use a 16-byte root, including the first file. The legacy ZoneBuilder layout adds a four-byte marker before the first root. The catalog distinguishes these layouts at the declared pool boundary.

### Legacy First Raw File Header (20 bytes)

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0x00 | 4 | marker1 | `0xFFFFFFFF` |
| 0x04 | 4 | marker2 | `0xFFFFFFFF` |
| 0x08 | 4 | compressedLen | Compressed data size (big-endian) |
| 0x0C | 4 | uncompressedLen | Original data size (big-endian) |
| 0x10 | 4 | pointer | `0xFFFFFFFF` |
| 0x14 | var | filename | Null-terminated ASCII string |
| var | var | data | Zlib-compressed data (if compressedLen > 0) |

### Standard Raw File Headers (16 bytes)

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0x00 | 4 | marker | `0xFFFFFFFF` |
| 0x04 | 4 | compressedLen | Compressed data size (big-endian) |
| 0x08 | 4 | uncompressedLen | Original data size (big-endian) |
| 0x0C | 4 | pointer | `0xFFFFFFFF` |
| 0x10 | var | filename | Null-terminated ASCII string |
| var | var | data | Zlib-compressed data (if compressedLen > 0) |

### Raw File Packing

**Critical**: Raw files are packed tightly with **NO separators** between them. Each file's `FFFFFFFF` header starts immediately after the previous file's data ends.

```
[File 0 header (20 bytes)][filename\0][compressed data]
[File 1 header (16 bytes)][filename\0][compressed data]  <- No gap!
[File 2 header (16 bytes)][filename\0][compressed data]
...
```

Compressed buffers end at the declared stored length. Plain buffers include one trailing zero after the logical content, including binary files such as `savedata/icon0.png`.

### Compression Detection

A positive `compressedLen` selects zlib even if both sizes are equal. The decoder must produce exactly `len` bytes within that allocation. A compressed empty script still needs a complete zlib stream.

### Editing raw files

The editor and `ffcli patch` use the same MW2 PS3 writer. Text edits remain pending until Save or Save As. Inject File asks before immediately saving the selected game path. The CLI operates on decompressed zones.

```powershell
ffcli patch patch_mp.zone maps/mp/mp_afghan.gsc replacement.gsc --keep-allocation
ffcli patch custom.zone scripts/new.gsc new.gsc --add
```

- Fixed compressed slots retain their original `compressedLen` and zero-fill spare bytes, as observed in a modified patch. Plain fixed slots require an exact byte count.
- The writer resizes only the final run of verified inline raw files. It adjusts XFile.Size and LARGE by the stored byte difference, preserves the footer and recalculates zero block padding. Earlier records keep their allocation because moving later mixed assets could invalidate packed addresses.
- Adding a path requires an entirely inline raw-only pool and a verified footer. The new slot and body precede the footer. For retail-style zones the inferred LARGE increase counts the eight-byte pool slot, name with terminator and stored buffer. The legacy builder counts the serialized record instead.
- Rename preserves name length before mixed assets. In an inline raw tail, compressed allocations can grow or shrink independently of the logical data length. Transfer moves that capacity between two compressed files. Deleting a slot requires an inline raw-only pool with a verified footer and at least one remaining file.
- Boneyard, Rust, Oilrig and Forest Contingency samples end with a 17-byte record containing an in-range LARGE name pointer, two zero lengths and an inline NUL. The catalog infers a footer and reports the name as unresolved. This remains a partial decode.
- Bulk extraction appends the header offset and a sequence number to colliding output names. Original game paths in the zone remain unchanged.
- The writer reopens the zone and compares replacements and untouched bodies before saving. Offline checks cover sample fixed-slot replacements and synthetic structural edits. In-game behavior remains unverified.

---

### Restructuring localized strings and string tables

Select a decoded entry in **Asset Pool → Edit assets → Export portable asset**. The resulting `.mw2.json` file contains the resolved strings. Edit its **Value** or **Rows**, then use **Replace from portable asset** on the same name and type. Use **Import new localized string or table** to add a distinct name to a compatible destination. For example, these are two separate files.

```json
{"Name":"EXAMPLE_LABEL","Value":"New text"}
```

```json
{"Name":"mp/example.csv","Rows":[["key","value"],["one","1"]]}
```

Names are ASCII. Localized text is Latin-1. Tables need nonempty rectangular rows of ASCII strings. Empty strings are valid cells. The writer preserves row order, emits inline cell text and recomputes each 32-bit hash by multiplying the previous hash by 31 and adding the lowercase byte, starting at zero. This matched all 127,560 cells checked in patch_mp, code_post_gfx_mp and mp_rust. Non-ASCII cell hashing remains unverified.

- Pool additions and removals require a complete inline pool of raw files, localized strings and tables with a verified final footer. New records precede that footer. Native zones count the pool and children in LARGE and align the table cell arrays to four bytes. Legacy builder zones retain the first raw marker and serialized size convention.
- In mixed retail zones the editor can replace a table in a trailing run of tables followed only by inline raw or localized records. It uses the verified LARGE cell addresses to update direct XString references and rejects the edit if another table would lose shared text. It checks every later table's name, dimensions, hashes and resolved cells. A localized replacement requires an inline raw or localized tail. Earlier tables in patch_mp are export-only.
- Structural changes require a clean document and confirmation to save immediately. Existing zone and FastFile contents must still match the open source. The editor refuses a FastFile rebuild with an image stream table. References by name in scripts remain unchanged. The staged save verifies decompressed bytes before replacing the destination. These are offline checks.

## Footer Format

The footer is the final "raw file" entry in the zone, containing the zone name.

### MW2 PS3 Footer (16 bytes + name)

| Offset | Size | Field | Value |
|--------|------|-------|-------|
| 0x00 | 4 | marker | `0xFFFFFFFF` |
| 0x04 | 4 | compressedLen | `0x00000000` |
| 0x08 | 4 | uncompressedLen | `0x00000000` |
| 0x0C | 4 | pointer | `0xFFFFFFFF` |
| 0x10 | var | zoneName | Null-terminated string + extra null |

```
FF FF FF FF 00 00 00 00 00 00 00 00 FF FF FF FF [zonename] 00 00
```

Locate the footer through the asset walk. The XFile size includes it in the sampled IW4 files.

---

## Key Differences from CoD4/WaW

| Feature | CoD4/WaW | MW2 PS3 |
|---------|----------|---------|
| Zone header size | 52 bytes | 52 bytes (Xbox 360: 48, PC: 56) |
| Asset table entry order | Varies | `[type][ptr]` in IW4 samples, `[ptr][type]` in legacy mods |
| Raw file asset type ID | 0x21 (CoD4), 0x22 (WaW) | 0x23 |
| Localize asset type ID | 0x18 (CoD4), 0x19 (WaW) | 0x1A |
| First raw file header | 12 bytes | 16 bytes, 20 in the legacy mod layout |
| Other raw file headers | 12 bytes | 16 bytes |
| Footer size | 12 bytes | 16 bytes |
| Raw file compression | No | Yes (zlib) |
| MemAlloc1 value | 0x0F70 (CoD4), 0x10B0 (WaW) | Varies (patch 0x03B4) |
| MemAlloc2 value | 0x00 (CoD4), 0x05F8F0 (WaW) | Varies (patch 0x1000) |

---

## Common Pitfalls

These are bugs that were discovered during development that caused game crashes:

### 1. Adding Null Separators Between Raw Files
**Wrong**: Adding `0x00` after each raw file's data
**Correct**: Raw files are packed tightly with no separators

### 2. Using Wrong Zone Header Size
**Wrong**: Treating MW2 PS3 as a 48-byte header (pool starting at `0x30`)
**Correct**: 52-byte header — `assetsPtr` placeholder at `0x30`, asset pool at `0x34` (48 bytes is the MW2 Xbox 360 variant)

### 3. Including Zlib Header in FF Blocks
**Wrong**: Keeping `0x78 0x9C` in FF-level compressed blocks
**Correct**: Strip the 2-byte zlib header for raw deflate

### 4. Mixing legacy mod and retail layouts

Keep the source table order and first raw file layout. The legacy mod builder uses an additional marker at the first raw file. Applying that rule to the standard IW4 reader would displace every subsequent body.
## References

- CoD Research Wiki: https://codresearch.dev/
- Original MW2 PS3 mod files analyzed for format verification
- RPCS3 emulator used for testing

---

*Document created during CoD-FF-Tools development for GitHub Issue #54*
*Last updated: January 2025*
