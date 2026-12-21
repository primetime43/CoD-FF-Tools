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

The editor supports rawfile and localize edits, plus supported fields in parsed [menu files](Menu_Parsing.md). PC-to-PC rebuilds preserve source allocation values when available. Builds from scratch use `ZoneBuilder` defaults. Retail samples have passed byte-for-byte zone round-trips through decompression and recompression. In-game verification of edited PC output is pending.
