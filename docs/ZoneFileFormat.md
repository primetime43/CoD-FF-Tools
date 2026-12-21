# Zone File Format Documentation

This document describes the zone file format for Call of Duty FastFiles (CoD4, WaW, MW2) based on reverse engineering and testing.

## Overview

A zone file is the decompressed content of a FastFile (.ff). Zone offsets below are byte offsets from the start of the decompressed zone.

## Block-Framed FastFile Structure

```
[8 bytes]  Magic: "IWffu100" (unsigned) or "IWff0100" (signed)
[4 bytes]  Version (big-endian):
           - CoD4: 0x00000001
           - WaW:  0x00000183
           - MW2:  0x0000010D
[N bytes]  Compressed blocks (each block: 2-byte length + compressed data)
[2 bytes]  End marker: 0x00 0x01
```

### Compressed Block Format

Each compressed block:
```
[2 bytes]  Block length (big-endian) - length of compressed data
[N bytes]  Compressed data (zlib without 2-byte header, WITH 4-byte Adler-32 checksum)
```

**Important:** The compressed data is zlib format with the 2-byte header stripped but the 4-byte Adler-32 checksum retained.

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

## Zone Header (52 bytes)

The zone header consists of two structures: **XFile** (memory block allocation) and **XAssetList** (asset metadata).

### XFile Structure (Bytes 0x00-0x23)

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0x00 | 4 | ZoneSize | Declared zone size. The asset scan uses the actual decompressed byte length for bounds. |
| 0x04 | 4 | ExternalSize | External resource allocation (usually 0x00000000) |
| 0x08 | 4 | BlockSizeTemp | XFILE_BLOCK_TEMP allocation (big-endian) |
| 0x0C | 4 | BlockSizePhysical | XFILE_BLOCK_PHYSICAL allocation (usually 0x00000000) |
| 0x10 | 4 | BlockSizeRuntime | XFILE_BLOCK_RUNTIME allocation (usually 0x00000000) |
| 0x14 | 4 | BlockSizeVirtual | XFILE_BLOCK_VIRTUAL allocation (usually 0x00000000) |
| 0x18 | 4 | BlockSizeLarge | XFILE_BLOCK_LARGE allocation (big-endian) |
| 0x1C | 4 | BlockSizeCallback | XFILE_BLOCK_CALLBACK allocation (usually 0x00000000) |
| 0x20 | 4 | BlockSizeVertex | XFILE_BLOCK_VERTEX allocation in the 52-byte layout |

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

The [inline reader](../FastFileLib/WaWZoneAssetList.cs) reserves room for the full asset table before reading strings. It accepts up to 16,384 string slots, 4,096 bytes per inline string including the terminator, and 100,000 asset records. Unsupported pointer values, missing terminators, truncated tables and out-of-range type IDs fail the scan. For zones with script strings, `ffcli report` flags scan failures and omits the type counts. The editor tries its legacy parser after a failed inline scan.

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

### Asset Type IDs

| Game | RawFile Type | Localize Type |
|------|--------------|---------------|
| CoD4 | 0x21 (33) | 0x18 (24) |
| WaW PS3 | 0x22 (34) | 0x19 (25) |
| WaW Xbox 360 | 0x21 (33) | 0x18 (24) |
| WaW PC / Wii | 0x20 (32) | 0x17 (23) |
| MW2 | 0x23 (35) | 0x1A (26) |

The inline WaW type ID ranges are `0x00`–`0x24` on PS3 and `0x00`–`0x23` on Xbox 360.

### Rawfile and Localize Zones Built by ZoneBuilder

`ZoneBuilder` appends a final rawfile entry in its rawfile/localize output.

```
Asset Table = [RawFile entries] + [Localize entries] + [1 Final RawFile entry]
AssetCount = RawFileCount + LocalizeCount + 1
```

## Raw File Entry Format

Rawfile entry layout depends on game + platform. `FastFileLib.RawFileScanner` is the canonical parser — call it instead of pattern-scanning by hand.

### CoD4 / WaW (all platforms) — 12-byte header
```
[4 bytes]  Marker: 0xFF 0xFF 0xFF 0xFF
[4 bytes]  Data size (big-endian)
[4 bytes]  Pointer marker: 0xFF 0xFF 0xFF 0xFF
[N bytes]  Filename (null-terminated ASCII string)
[N bytes]  File data
[1 byte]   Null terminator: 0x00
```
PC zones use the same BE size field here — only the outer zone header switches endianness on PC.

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

## Footer Section

### CoD4/WaW Footer (12+ bytes)
```
[4 bytes]  Marker: 0xFF 0xFF 0xFF 0xFF
[4 bytes]  Padding: 0x00 0x00 0x00 0x00
[4 bytes]  Marker: 0xFF 0xFF 0xFF 0xFF
[N bytes]  Zone name (null-terminated with extra null)
```

### MW2 Footer (16+ bytes)
```
[4 bytes]  Marker: 0xFF 0xFF 0xFF 0xFF
[4 bytes]  Padding: 0x00 0x00 0x00 0x00
[4 bytes]  Padding: 0x00 0x00 0x00 0x00
[4 bytes]  Marker: 0xFF 0xFF 0xFF 0xFF
[N bytes]  Zone name (null-terminated with extra null)
```

## Padding

The zone file is padded with null bytes to align to a 64KB (0x10000) boundary.

## Common Issues and Solutions

### Issue: Game crashes on load
**Cause:** Missing or incorrect MemAlloc1/MemAlloc2 values
**Solution:** Ensure correct memory allocation values for the game version

### Issue: Game hangs/infinite loading
**Cause:** Incorrect AssetCount (missing +1 for final entry)
**Solution:** AssetCount must include all entries including the final rawfile entry

### Issue: Corrupted data after decompression
**Cause:** Missing Adler-32 checksum in compressed blocks
**Solution:** Use zlib compression and strip only the 2-byte header, keep the 4-byte checksum

### Issue: FF file not recognized
**Cause:** Missing end marker
**Solution:** Ensure FF file ends with 0x00 0x01 after last compressed block

## Patching vs Rebuilding

When modifying zone files:

### Patching (modifying existing zone)
- Only update ZoneSize header field
- Do NOT modify BlockSizeLarge (it's for memory allocation, set at creation)
- Shift data and update raw file size fields as needed

### Rebuilding (creating new zone)
- Calculate all header values fresh
- Include correct MemAlloc values
- Include final rawfile entry in asset table
- Count all assets including final entry for AssetCount
- Pad to 64KB boundary

**Recommendation:** When increasing raw file sizes, rebuild the zone from scratch rather than patching. This ensures all values are correctly calculated.

## References

- CoD Research: https://github.com/primetime43/CoD-Research
- FastFileLib source code
- Zone.md documentation
