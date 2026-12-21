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

In the retail example, `ZoneSize` is the decompressed length minus `0x28`. Allocation values are zone-specific. `BlockSizeIndex` semantics remain unverified.

Each inline asset record is `[type BE][0xFFFFFFFF]`. WaW Wii uses `CoD5AssetTypePC` IDs, including `0x07` for `techset`, `0x08` for `image`, `0x17` for `localize` and `0x20` for `rawfile`. The rawfile size field is big-endian.

## Tool Support

The editor supports rawfile and localize edits and preserves the source `BlockSizeTemp` and `BlockSizeVertex` on same-platform rebuilds. Retail `ber1.ff` passed a byte-for-byte zone round-trip. Edited rawfiles have been tested in-game on Wii hardware for both WaW and CoD4 Reflex.

## CoD4 Wii (Reflex Edition)

Reflex uses the same container and zone header size with version `0x1A2` and the CoD4 Xbox 360 asset IDs. Its `techset`, `image` and `rawfile` IDs are `0x06`, `0x07` and `0x20`. The Reflex-specific `packindex` is `0x22`. Retail `_temp` files can have a zero `ScriptStringsPtr` when the count is zero. `_load` files contain load-screen assets, and `_loose` files can contain texture pack indexes for `.pak` archives.

Pass the game explicitly when compressing a bare Reflex zone because it shares WaW Wii's header layout.

```powershell
ffcli compress map_temp.zone map_temp.ff --game cod4 --platform wii
```
