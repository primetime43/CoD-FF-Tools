# MW2 PC FastFile layout

[Unsigned](#ff-compressed-layout--unsigned-mw2-pc) · [Signed](#ff-compressed-layout--signed-mw2-pc) · [Steam 64-bit](#steam-64-bit-zone-layout) · [Samples](#reference-samples)

Evidence comes from 11 retail samples and the [OpenAssetTools](https://github.com/Laupetin/OpenAssetTools) IW4 loader
(`ZoneLoaderFactoryIW4.cpp`, `ProcessorAuthedBlocks.cpp`, `ZoneConstantsIW4.h`, `IW4.h`).

## Platform differences

The classic reader uses a 56-byte zone header. [Steam 64-bit](#steam-64-bit-zone-layout) has its own layout and edit limits. Both FF variants save as unsigned when saving is supported.

| Aspect | MW2 PS3 | MW2 Xbox 360 | **MW2 PC** |
|---|---|---|---|
| Magic | `IWffu100` (unsigned) | `IWffu100` (unsigned) | `IWff0100` (signed) **or** `IWffu100` (unsigned) |
| Version bytes | `00 00 01 0D` (BE) | `00 00 01 0D` (BE) | `14 01 00 00` (**LE**, value `0x114`) |
| Outer compression | 64KB blocks (raw deflate) | Single zlib stream | Single zlib stream (unsigned) **or** authed chunks (signed) |
| Outer header before stream | 25 bytes (extended) | 25 bytes (extended) | 9 bytes (only `allowOnlineUpdate` + `fileCreationTime`) — region/entryCount/fileSize absent |
| Zone header size | 52 bytes (0x34, 7 blockSize slots) | 48 bytes (0x30, 6 blockSize slots — no `BlockSizeVertex`) | **56 bytes (0x38, 8 blockSize slots)** — same layout as Wii |
| Zone endianness | Big | Big | **Little** |
| Asset entry format | `[ptr][type BE]` | `[ptr][type BE]` | `[type LE][ptr]` |
| Asset type enum | `MW2AssetTypePS3` | `MW2AssetTypeXbox360` | `MW2AssetTypePC` (has both `vertexshader` and `vertexdecl`) |
| Rawfile header size fields | BE | BE | **LE** |

The PC zone layout is geometrically the same as **Wii WaW** (8 blockSize slots, asset
table at `0x38`), just with LE byte order.

## FF (compressed) layout — unsigned MW2 PC

```
00..07  IWffu100              (8 bytes, ASCII)
08..0B  14 01 00 00           (4 bytes, version 0x114 in little-endian)
0C      01                    allowOnlineUpdate (1 byte, usually 0x01)
0D..14  ?? ?? ?? ?? ?? ?? ?? ?? fileCreationTime (8 bytes, Windows FILETIME)
15..EOF [single zlib stream]  (starts with 78 DA / 78 9C / 78 5E / 78 01)
```

That's it — **no `region`, `entryCount`, or `fileSizes` fields**. The MW2 PS3/Xbox 360
25-byte extended header is truncated to just 9 bytes on PC. Decompression just feeds
bytes from offset `0x15` to end-of-file into a single `ZLibStream`.

Verified offsets in 3 unsigned MW2 PC samples (all start zlib at exactly `0x15`):

| File | Size | Decompressed |
|---|---|---|
| code_post_gfx.ff | 985 KB | 1,551,170 bytes |
| common.ff | 107.9 MB | 150,977,809 bytes |
| so_bridge.ff | 110.7 MB | 239,158,391 bytes |

## FF (compressed) layout — signed MW2 PC

Signed MW2 PC uses Infinity Ward's "authed chunks" format. The outer FF has the same
9-byte preamble at `0x15`, immediately followed by the `IWffs100` streaming magic and a
`DB_AuthHeader` containing the RSA-2048 signature and SHA-256 master block hashes:

```
00..07     IWff0100              (8 bytes, signed magic)
08..0B     14 01 00 00           (4 bytes, version 0x114 LE)
0C         01                    allowOnlineUpdate
0D..14     ?? × 8                fileCreationTime
15..2024   DB_AuthHeader         (8144 bytes — see breakdown below)
2025..2054 48 bytes padding      (AUTHED_CHUNK_SIZE 0x2000 − sizeof(DB_AuthHeader) 8144)
2055..end  Authed chunks         (groups of 257 × 0x2000 byte chunks)
```

### DB_AuthHeader breakdown (`IW4.h` from OpenAssetTools)

```c
struct DB_AuthHash      { char bytes[32];  };  // SHA-256
struct DB_AuthSignature { char bytes[256]; };  // RSA-2048

struct DB_AuthSubHeader {
    char fastfileName[32];
    unsigned int reserved;
    DB_AuthHash masterBlockHashes[244];  // 244 × 32 = 7808 bytes
};
// Total: 32 + 4 + 7808 = 7844 bytes

struct DB_AuthHeader {
    char magic[8];                          // "IWffs100"
    unsigned int reserved;
    DB_AuthHash subheaderHash;
    DB_AuthSignature signedSubheaderHash;
    DB_AuthSubHeader subheader;
};
// Total: 8 + 4 + 32 + 256 + 7844 = 8144 bytes
```

### Authed-chunk stream (`ProcessorAuthedBlocks.cpp` from OpenAssetTools)

```
AUTHED_CHUNK_SIZE             = 0x2000   (8KB per chunk)
AUTHED_CHUNK_COUNT_PER_GROUP  = 256      (data chunks per group)
```

From offset `0x2055` onwards, the file is a sequence of **groups**. Each group =
**257 chunks of 0x2000 bytes** (= 0x202000 = 2,105,344 bytes of FF, but only
256 × 0x2000 = 2 MiB of payload):

- **Chunk 0** of each group is *itself* the **hash table** — 256 × 32 = 8192 bytes
  of SHA-256 hashes, one per data chunk in the group. SHA-256(this chunk) must
  match the corresponding entry in `masterBlockHashes`. Contributes nothing to
  the zlib payload — *skip it*.
- **Chunks 1..256** are 8KB blobs of zlib-stream payload. SHA-256(chunk N) must
  match `chunkHashes[N - 1]` from chunk 0. Concatenate them and feed to a single
  `ZLibStream` to recover the zone.

After chunk 256, the next file chunk starts a fresh group with its own hash chunk.

The editor does **not** currently verify the SHA-256 hashes (no RSA signature check
either) — it just skips the hash chunks and decompresses the payload. The game would
of course validate everything; for read/edit purposes we trust the file is intact.

### Verified offsets in 6 signed MW2 PC samples

| File | Size | First zlib byte | Decompressed |
|---|---|---|---|
| mp_rust_load.ff | 24 KB | 0x4015 | 1,735 |
| mp_highrise_load.ff | 24 KB | 0x4015 | 1,743 |
| code_post_gfx_mp.ff | 168 KB | 0x4015 | 811,446 |
| common_mp.ff | 50.7 MB | 0x4015 | 98,065,199 |
| mp_rust.ff | 48.6 MB | 0x4015 | 93,650,037 |
| mp_highrise.ff | 71.2 MB | 0x4015 | 136,978,100 |

All signed samples have the **first data chunk start at exactly `0x4015`** — that's
`0x2055` (after auth header) + `0x2000` (the chunk-0 hash table). Subsequent groups
land at `0x4015 + N * 0x202000`.

## Steam 64-bit zone layout

Start with [Mw2Pc64ZoneLayout.cs](../FastFileLib/Mw2Pc64ZoneLayout.cs) for the Steam-specific functions. `MatchesHeader` identifies the padded list, `TryGetPayloadEnd` bounds the serialized data and `TryReadPoolRecord` validates one 16-byte record. [ZoneAssetLayout.Detect](../FastFileLib/ZoneAssetLayout.cs) selects the layout. Both PC versions share the script string walk in [ZoneAssetPool.cs](../FastFileLib/ZoneAssetPool.cs). Search for `IsMw2Pc64` to find the editor and converter restrictions. See [Mw2Pc64ZoneTests.cs](../FastFileCLI.Tests/Mw2Pc64ZoneTests.cs) for examples.

The [issue #67](https://github.com/primetime43/CoD-FF-Tools/issues/67) sample `iw4_credits.ff` uses the same unsigned container and version as classic PC files. Its allocation header still ends at `0x28`. The following offsets are based on this sample.

| Offset | Field |
|---|---|
| 0x28 | 32-bit script string count and four zero bytes |
| 0x30 | 64-bit script table pointer |
| 0x38 | 32-bit asset count and four zero bytes |
| 0x40 | 64-bit asset table pointer |
| 0x48 | Start of 8-byte script string slots |

The reader consumes the slots before the inline NUL-terminated strings. Null slots consume no string bytes. The 67 slots in this sample lead to a table at `0x60D` with 1,731 records ending at `0x723D` exclusive. Each record contains a little-endian type ID, four zero bytes and an eight-byte inline marker. The reader validates the full marker and the table bounds. The editor opens this layout on Asset Pool. Only verified inline text raw files are editable. The shared `Mw2Pc64AssetReader` walks the serialized bodies in pool order. It consumes inline data from full-width pointer fields and counts, without inserting file padding for runtime alignment. Its layouts are inferred from the Steam sample. Unsupported structures or truncated arrays stop the walk. Later records remain visible as pool entries.

- Raw files have a 24-byte header with a name pointer, two 32-bit lengths (compressed and uncompressed), and a buffer pointer. Localization has two eight-byte pointers (text, then key). Inline strings are indexed by their one-based virtual block 3 addresses. Packed strings resolve only at previously recorded starts. Missing or conflicting addresses stay unresolved.
- The virtual cursor is separate from the file position. The reader stops tracking across unsupported allocation layouts. It can resume when the leaf-brush references partition the full array or the first sound alias points back to its inline list name. The Steam sample indicates 128-byte brush and brush-bound alignment, four-byte alias alignment and eight-byte insertion slots. These allocation rules are inferred from this sample.
- Sound lists have a 24-byte header and 136-byte alias rows. The reader follows the five string fields, sound file, falloff curve and speaker map. It resolves repeated references using typed addresses for the file record, loaded-sound pointer slot, curve slot and speaker map. The 64-byte loaded-sound header holds a PCM descriptor at +8, byte count at +32 and sample pointer at +56. Export wraps supported whole 16-bit mono or stereo frames in a WAV header without changing sample bytes.
- Full sound coverage means the alias metadata and its links were decoded. Comma-prefixed references and streams may still require external audio. In the credits sample, 280 lists contain 986 aliases and 69 distinct embedded PCM buffers. All 11 shared localization values and seven shared sound names resolve.
- The shared read-only previews use 32-byte interleaved model vertices and 44-byte world vertices. Material tables, primary lights, path nodes and links, and the entity text embedded in the collision map are available for inspection. The geometry preview does not reproduce the retail lighting, shaders or external textures.
- Technique sets, models, materials, sound aliases and the supported world and collision variants have range readers. A verified range does not imply that every field is decoded. Complex geometry, glass, collision and vehicle variants can stop the walk.
- In `iw4_credits.ff`, the first script starts at `0x41FF5C`, localization at `0x4200B4`, and the second script at `0x4345FA`. The final empty raw file has a shared name and ends at `0xFBAED6`. These are verification points for this sample only.

### Editing Steam 64-bit raw files

In an unsigned MW2 PC FastFile or a standalone zone, edit the existing text in Raw Files. Switching documents keeps edits pending until Save or Save As. Valid UTF-8 is retained. The editor uses Windows-1252 for legacy text such as the credits script and rejects unrepresentable edits. Binary data, references, the footer and incomplete walks stay read-only.

`Mw2Pc64RawFileEditor` works from the original header offsets. Compressed replacements reuse the old allocation when possible. Growth rounds the extra storage up to a multiple of eight to preserve downstream alignment. Uncompressed replacements must retain alignment unless last. Resizing requires a tracked virtual buffer and supported downstream layouts. Only typed block-3 pointer fields are adjusted. A pointer into a changing payload blocks the edit. Pool restructuring and general compilation from raw files are unsupported.

The editor reparses the prepared bytes, checks asset boundaries and decoded replacements, stages the zone and optional FastFile, and compares the decompressed output before committing. These checks are offline and do not establish in-game compatibility.

The body descriptions below apply to classic PC zones only.

## Classic PC zone layout — 56-byte header

```
struct XFile {            // 40 bytes total (8 blockSize slots)
  int size;               // 0x00
  int externalSize;       // 0x04
  int blockSizeTemp;      // 0x08
  int blockSizePhysical;  // 0x0C
  int blockSizeRuntime;   // 0x10
  int blockSizeVirtual;   // 0x14
  int blockSizeLarge;     // 0x18
  int blockSizeCallback;  // 0x1C
  int blockSizeVertex;    // 0x20
  int blockSizeIndex;     // 0x24 — present on MW2 PC AND Wii (PS3/Xbox 360 don't have this)
};
struct XAssetList {       // 16 bytes, total header = 0x38 (56 bytes)
  int scriptStringCount;  // 0x28
  const char **scriptStringsPtr;  // 0x2C  (placeholder 0xFFFFFFFF in zone file)
  int assetCount;         // 0x30
  XAsset *assetsPtr;      // 0x34  (placeholder 0xFFFFFFFF in zone file)
};
```

All values **little-endian**.

Sample headers (verified from real samples):

| File | AssetCount @0x30 | ScriptStringCount @0x28 |
|---|---|---|
| code_post_gfx.zone | 1,900 | 4 |
| common.zone | 9,288 | 524 |
| patch_mp.zone | 225 | 11 |

This is exactly the same offset table as `Wii_*Offset` in `FastFileConstants` — the
library dispatcher routes both Wii WaW and MW2 PC through `UsesEightBlockSizeLayout`
because the asset-table location is identical.

## Asset entry format

Each XAsset is 8 bytes. MW2 PC uses **`[type LE][ptr]`** (same shape as PC WaW):

```
MW2 PC:  XX 00 00 00 FF FF FF FF
MW2 PS3: FF FF FF FF 00 00 00 XX   (pointer first, type BE)
```

Asset type IDs come from the `MW2AssetTypePC` enum (in `FastFileLib.GameDefinitions`).
The PC enum is shifted by +1 from PS3 for types ≥ `0x09` because PC has both
`vertexshader` (`0x07`) and `vertexdecl` (`0x08`), whereas Xbox 360 has neither and
PS3 has only `vertexshader`.

| Asset Type | MW2 PS3 | MW2 Xbox 360 | **MW2 PC** |
|---|---|---|---|
| rawfile | `0x23` | `0x22` | `0x24` |
| localize | `0x1A` | `0x19` | `0x1B` |
| menufile | `0x19` | `0x18` | `0x19` |
| weapon | `0x1B` | `0x1A` | `0x1C` |
| stringtable | `0x24` | `0x23` | `0x25` |

(See `FastFileLib/GameDefinitions/MW2Definition.cs` for the full enum.)

## Rawfile format — LE size fields

MW2 rawfile structure on PC mirrors the console version but with **little-endian** size
fields:

```
[FF FF FF FF] [compressedLen LE 4B] [len LE 4B] [FF FF FF FF] [name\0] [data]
```

- `compressedLen > 0` → `data` is a complete zlib stream of `compressedLen` bytes
  decompressing to `len` bytes.
- `compressedLen == 0` → `data` is `len` bytes of uncompressed text.

Verified from `patch_mp.zone`:

| Filename | compressedLen (LE) | len (LE) |
|---|---|---|
| maps/mp/mp_afghan.gsc | 340 | 653 |
| maps/mp/_utility.gsc | 13,020 | 60,273 |
| maps/mp/gametypes/_damage.gsc | 15,542 | 71,791 |
| mp/basemaps.arena | 971 | 8,707 |
| vision/mp_vacant.vision | 274 | 646 |

Interpreting the same bytes BE gives nonsense GB-scale values (`compressedLen` shows
up as 1.4 GB etc.) — that's how we caught the original BE-only bug.

The rawfile parser uses the strict `IsValidRawFileName` whitelist
(`RawFileConstants.FileNamePatternStrings`: `.cfg`, `.gsc`, `.atr`, `.csc`, `.rmb`,
`.arena`, `.vision`). `.csv` filenames are stringtables, not rawfiles, and are
correctly rejected.

## Detection and troubleshooting

| Symptom | Check |
|---|---|
| Signed PC file detected as Xbox 360 | [FastFileInfo](../FastFileLib/FastFileInfo.cs) checks little-endian version `0x114` after a big-endian miss. Select the PC enum before testing signed console variants. |
| Invalid compression at the first stream | PC has nine preamble bytes. A 25-byte console read overshoots by 16 bytes. |
| Signed stream fails after 2 MiB of compressed data | Each group adds another metadata chunk. Use [FastFileProcessor](../FastFileLib/FastFileProcessor.cs) for the whole stream. |
| Implausible raw file length | Read both length fields little-endian. Use the declared asset type to distinguish string tables from raw files. |

The reader skips chunk hashes without verifying them. Recompression preserves the nine-byte preamble when available and writes unsigned output. In-game loading remains unverified.


## Reference samples

11 MW2 PC samples were used: `code_post_gfx.ff`, `common.ff`, `so_bridge.ff` (unsigned
single-player); `code_post_gfx_mp.ff`, `common_mp.ff`, `mp_highrise.ff`, `mp_rust.ff`
(signed multiplayer); `mp_highrise_load.ff`, `mp_rust_load.ff` (signed load files);
`patch.ff`, `patch_mp.ff` (signed patches).
