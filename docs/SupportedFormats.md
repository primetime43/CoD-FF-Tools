# Supported Formats

## FastFile containers

**Read/write** means the tools can unpack the container and recompress a supplied zone. **Read only** means extraction is available. A dash means there is no supported path listed. Asset decoding, editing and in-game compatibility are separate questions.

| Game | PS3 | Xbox 360 | PC | Wii |
|------|-----|----------|-----|-----|
| CoD4 | Read/write | Read/write | Read/write | Read/write |
| World at War | Read/write | Read/write | Read/write | Read/write |
| Modern Warfare 2 | Read/write | Read/write | Read/write | — |
| Ghosts | Read only | — | — | — |

This matrix describes implemented paths, including formats covered with synthetic tests. It does not certify every retail variant. Signed inputs may produce unsigned output or retain original metadata that no longer authenticates modified content.

### Version IDs

| Game | Console | PC | Wii |
|------|---------|-----|-----|
| CoD4 | `0x00000001` | `0x00000005` | `0x000001A2` |
| WaW | `0x00000183` | `0x00000183` | `0x0000019B` |
| MW2 | `0x0000010D` | `0x00000114` | ➖ |
| Ghosts | `0x0000022E` | — | ➖ |

### WaW Notes

- PS3 and Xbox 360 use the [WaW asset scan](ZoneFileFormat.md#waw-ps3-and-xbox-360-asset-scan) for inline script-string lists. The Tags view preserves indexes, and `ffcli report` shows platform-specific asset names. The unsigned console converter validates the asset table before remapping IDs.
- [PC](PC_WaW_FastFile_Format.md) supports rawfile and localize editing plus supported fields in parsed menus. [Wii](Wii_WaW_FastFile_Format.md) supports rawfile and localize editing, with in-game testing of edited rawfiles.

### MW2 PC Notes
- **Distinct from CoD4/WaW PC.** MW2 PC has:
  - A 9-byte preamble (`allowOnlineUpdate` + `fileCreationTime`) between the standard header and the zlib stream — *shorter* than the 25-byte MW2 PS3/Xbox 360 extended header.
  - A 56-byte zone header (8 blockSize slots, same as Wii WaW) instead of WaW PC's 52-byte layout.
  - Little-endian rawfile size fields (`compressedLen`, `len`).
  - Its own asset type enum (`MW2AssetTypePC`) — shifted +1 from PS3 for IDs ≥ `0x09` because PC has both `vertexshader` (`0x07`) AND `vertexdecl` (`0x08`).
- **Two FF variants**:
  - **Unsigned** (`IWffu100`): single zlib stream at file offset `0x15`. SP/campaign files.
  - **Signed** (`IWff0100`): "authed chunks" format using `IWffs100` at offset `0x15`, then 8144-byte `DB_AuthHeader` with RSA-2048 signature and 244 SHA-256 master block hashes, then 8KB chunks in groups of 257 (1 hash chunk + 256 data chunks). Multiplayer + patch files.
- **Recompression** (`FastFileProcessor.CompressMW2PC`) writes the unsigned layout: standard header + 9-byte preamble (preserved from the original FF when available) + single zlib stream. Signed inputs are saved as unsigned — re-signing the `DB_AuthHeader` requires Infinity Ward's RSA-2048 private key. Unsigned FFs are a valid loadable variant (used for SP/campaign files in retail).
- See `docs/MW2_PC_FastFile_Format.md` for the full breakdown.

### Ghosts (IW6) Notes
- **Read-only.** PS3 retail `.ff` files decompress + inflate to a fully-expanded `.zone`, the asset pool walks across all sample zone types (patch / DLC / base — header-counts-driven via `FastFileLib.GhostsZoneLayout`), and content parsers exist for **rawfile** (zlib-wrapped short header), **scriptfile** (zlib-wrapped long header), and **luafile** (flat 16-byte header, Lua 5.1 bytecode body). Flat-binary types (xmodel/image/sound/techset/weapon/material/…) are listed in the asset pool with type names but their bodies aren't parsed — each would need its own struct reverse-engineering.
- Both FF variants share the same downstream layout from `IWffS100` onwards:
  - **Patch FF** (e.g. `patch_common_mp.ff`): `IWffS100` immediately after the 36-byte outer header at file offset `0x24`.
  - **Base FF** (e.g. `common.ff`): a 12 KB index table sits between the outer header and `IWffS100` (which lands at `0x3294` for the sample). The index table's record format hasn't been reverse-engineered; it isn't needed for decompression.
- Decompression anchors on `IWffS100`: 8 KB `DB_AuthHeader` + 48 bytes padding + 112 KB "LO" metadata region + raw-deflate block stream at `IWffS100 + 0x20000`. Each block has a 2-byte BE size header and decompresses to exactly 64 KB.
- Inner per-asset zlib streams (used by rawfile + scriptfile bodies) are expanded inline as a second pass — final `.zone` has all asset content readable directly in a hex view (0 residual `78 XX` streams across all tested samples).
- Zone layout (same shape as CoD4/WaW/MW2): fixed XFile header with **`tagCount` @ `0x28`** and **`assetCount` @ `0x30`** (both BE u32) drive navigation. Pool location: tagCount=0 → pool at `0x38`; tagCount>0 → skip tag placeholders + tag strings then probe forward 32 bytes for the first valid pool entry. Each pool entry is 8 bytes `[ptr][type BE u32 ≤ 0x35]`; pointer accepts four conventions including the IW6-specific `0x40`-flagged form (not just the WaW `0x80`-flagged form).
- Two zlib-wrapped header shapes: "long" (24 bytes, 8 trailing FFs, 3 size u32s — scriptfile/MPTYPE/AITYPE) and "short" (16 bytes, 4 trailing FFs, 2 size u32s — rawfile). The first u32 after the leading FFs is always the exact zlib stream byte count.
- **Luafile** uses a different layout: `[FF*4][size BE][unk u32][FF*4]<name>\0<Lua bytecode>`, no zlib wrapping. Bodies are IW6-customized Lua 5.1 bytecode (format byte `0x0D`, signature `\x1B LuaQ`). Original Lua source isn't in the FF; full decompilation is open work (the IW6 chunk format past the 12-byte header isn't fully reverse-engineered, and upstream tools like JariK's `CoDLuaDecompiler` are broken on retail IW6 luafiles — verified). `FastFileLib.LuaBytecodeInspector` produces an extracted-strings summary so the editor's text viewer can show menu / widget / function / identifier names — usable for spelunking but not source recovery. `FastFileLib.IW6LuaBytecodeReader` / `IW6LuaDisassembler` hold partial format work for future investigation and are not wired into the editor (operand decoding isn't trustworthy yet).
- Auth header is the same shape as MW3's `DB_AuthHeader` but with SHA-1 hashes (20 bytes + 12 zero pad in 32-byte slots) instead of SHA-256, and uses `IWffS100` (capital S) inner magic vs MW3's lowercase `IWffs100`.
- No encryption anywhere — outer is raw deflate, inner is standard zlib.
- No save support: re-signing the `DB_AuthHeader` requires Infinity Ward's RSA-2048 private key.
- Only PS3 verified. Xbox 360 / Wii-U / PC variants use shifted asset type IDs and aren't wired up.
- See `docs/Ghosts_FastFile_Format.md` for the format reference and `docs/Ghosts_Extraction_Howto.md` for the extraction algorithm.

### Xbox 360 Notes

CoD4 and WaW can preserve original streaming metadata on the signed save path. Recompression does not produce a new signature. Standard unsigned saves use blocks, while a WaW single-stream update retains its framing when the original file is supplied.

### MW2 Xbox 360 Notes
- Shares the same `MW2GameDefinition` as MW2 PS3 — rawfile / localize / weapon / partial menu support all wired up.
- **Decompress**: handles both formats — unsigned (single zlib stream after 25-byte `DB_Header`) and signed (IW4 authed-chunks at `0x25`, same format as MW2 PC signed but with the full 25-byte `DB_Header` instead of the 9-byte PC preamble).
- **Save**: writes the unsigned single-zlib variant. Signed input → unsigned output (no IW RSA-2048 private key).
- **Zone layout**: 48-byte zone header (drops `BlockSizeVertex`), `MW2AssetTypeXbox360` enum (no `vertexshader`, IDs ≥ `0x07` shift −1 from PS3).
- The unsigned stream has an automated compression and reopening test. Hardware loading remains unverified.

---

## Platform Compression Formats

| Game | PS3 | Xbox 360 | PC | Wii |
|------|-----|----------|-----|-----|
| CoD4 | Block (raw deflate) | Block (raw deflate) | Single stream (zlib) ¹ | Single stream (zlib) ¹ |
| WaW | Block (raw deflate) | Block (standard unsigned output) | Single stream (zlib) | Single stream (zlib) |
| MW2 | Block (raw deflate) | Single stream (zlib) | Single stream (unsigned) / **Authed chunks (signed)** ² | ➖ |

¹ Verified directly for WaW PC, WaW Wii, and CoD4 Wii (Reflex Edition) against retail samples and in-game loads. CoD4 PC presumed same shape but no samples available to confirm.

² MW2 PC ships in two flavors: unsigned SP files use a plain single zlib stream at file offset `0x15`; signed multiplayer/patch files use Infinity Ward's "authed chunks" format with 8KB chunks in groups of 257 (1 hash chunk skipped + 256 data chunks fed to one zlib stream).

### Block vs Single Stream vs Authed Chunks
- **Block compression**: Data split into 64KB chunks, each compressed separately with 2-byte length prefix.
- **Single stream**: Entire zone compressed as one continuous zlib stream.
- **Authed chunks** (signed MW2 PC only): Same logical zlib stream as "single stream", but split into 8KB chunks for incremental SHA-256 authentication. Every 257th chunk holds the hash table for the next 256 data chunks.

### Header Formats
| Format | Magic | Description |
|--------|-------|-------------|
| Unsigned | `IWffu100` | Standard format for PS3, CoD4/WaW PC, unsigned Xbox 360, MW2 PC SP files |
| Signed | `IWff0100` | Xbox 360 signed format (RSA signature) **and** MW2 PC retail (LE version `0x114`) |
| Streaming | `IWffs100` | Inner magic for signed-streaming layouts. At offset `0x0C` for Xbox 360 CoD4/WaW. At offset `0x15` for MW2 PC (after the 9-byte preamble). |

---

## Asset coverage

Check **Asset Pool → Coverage** or `ffcli report file.ff` for the open file. **Full**, **Partial** and **Unsupported** count mutually exclusive pool entries. **Verified** means the byte range is established. **Editable** means at least one supported edit is available. See [pool identity and coverage](ZoneFileFormat.md#pool-identity-and-coverage) for how these overlap.

| Reader | What establishes a body range |
|---|---|
| WaW PS3 | The validator walks supported assets in stream order. A verified range can contain a partially understood model, weapon or named reference. |
| WaW Xbox 360 | The console reader follows supported string-bearing assets. |
| MW2 PS3 | The IW4 pointer reader follows inline bodies and children up to a known boundary. |
| Other CoD4, WaW and MW2 layouts | The catalog follows consecutive supported inline raw files and localized strings until a boundary is unknown. |
| Ghosts PS3 | Pool entries and separately recovered files are available. The catalog does not infer body ownership from their order. |

A dedicated tab may show recovered content even if its pool entry is unsupported. Hiding a tab does not remove its pool records. External references can require another FastFile for previews.

## Selected asset type IDs

These tables identify pool records. A type ID alone cannot establish whether a particular entry can be viewed or edited. See the [game definitions](../FastFileLib/GameDefinitions/) for additional types.

### Call of Duty 4

| Asset type | PS3 | Xbox 360 | PC |
|---|---|---|---|
| xanim | `0x02` | `0x02` | `0x02` |
| material | `0x04` | `0x04` | `0x04` |
| techset | `0x07` | `0x06` | `0x05` |
| image | `0x08` | `0x07` | `0x06` |
| col_map_sp | `0x0C` | `0x0B` | `0x0A` |
| col_map_mp | `0x0D` | `0x0C` | `0x0B` |
| menufile | `0x16` | `0x15` | `0x14` |
| menu | `0x17` | `0x16` | `0x15` |
| localize | `0x18` | `0x17` | `0x16` |
| weapon | `0x19` | `0x18` | `0x17` |
| rawfile | `0x21` | `0x20` | `0x1F` |
| stringtable | `0x22` | `0x21` | `0x20` |

### Call of Duty: World at War

| Asset type | PS3 | Xbox 360 | PC / Wii | Editor support |
|------------|-----|----------|----------|----------------|
| physpreset | `0x01` | `0x01` | `0x01` | View top-level and inline settings on PS3 |
| physconstraints | `0x02` | `0x02` | `0x02` | View top-level and inline constraint slots on PS3 |
| destructibledef | `0x03` | `0x03` | `0x03` | View pieces and stages on PS3 |
| xanim | `0x04` | `0x04` | `0x04` | Inspect tracks. PS3 playback needs a compatible model. |
| xmodel | `0x05` | `0x05` | `0x05` | Preview supported PS3 meshes, bones and textures |
| sound | `0x0B` | `0x0A` | `0x09` | Inspect aliases and preview or export available audio on PS3 |
| com_map | `0x0F` | `0x0E` | `0x0D` | Inspect and edit supported PS3 primary lights |
| game_map_mp | `0x11` | `0x10` | `0x0F` | Inspect supported PS3 navigation links and remove or restore paths |
| gfx_map | `0x13` | `0x12` | `0x11` | Preview supported PS3 world geometry |
| fx | `0x1C` | `0x1B` | `0x1A` | Inspect supported PS3 effects |
| material | `0x06` | `0x06` | `0x06` | Inspect texture bindings, constants, and states on PS3. List support on Xbox 360. |
| techset | `0x09` | `0x08` | `0x07` | View on PS3 / Xbox 360 |
| image | `0x0A` | `0x09` | `0x08` | View on PS3 / Xbox 360 |
| col_map_sp | `0x0D` | `0x0C` | `0x0B` | View on PS3 / Xbox 360 |
| col_map_mp | `0x0E` | `0x0D` | `0x0C` | View on PS3 / Xbox 360 |
| font | `0x16` | `0x15` | `0x14` | View glyph metrics and atlases on PS3 |
| menufile | `0x17` | `0x16` | `0x15` | Edit supported fields on PS3 / Xbox 360 / PC |
| localize | `0x19` | `0x18` | `0x17` | Edit on all four platforms |
| weapon | `0x1A` | `0x19` | `0x18` | Edit on PS3 / Xbox 360 |
| impactfx | `0x1D` | `0x1C` | `0x1B` | View surface and flesh slots on PS3 |
| rawfile | `0x22` | `0x21` | `0x20` | Edit on all four platforms |
| stringtable | `0x23` | `0x22` | `0x21` | View on PS3 / Xbox 360 |

### Modern Warfare 2

The PS3 reader exposes selected weapon fields and supported menu values. PC has limited asset readers. Console viewers that require big-endian data cannot interpret those little-endian bodies. MW2 PC and Xbox 360 saves produce unsigned FastFiles.

| Asset type | PS3 | Xbox 360 | PC |
|---|---|---|---|
| xanim | `0x02` | `0x02` | `0x02` |
| material | `0x05` | `0x05` | `0x05` |
| techset | `0x08` | `0x07` | `0x09` |
| image | `0x09` | `0x08` | `0x0A` |
| col_map_sp | `0x0D` | `0x0C` | `0x0E` |
| col_map_mp | `0x0E` | `0x0D` | `0x0F` |
| menufile | `0x18` | `0x17` | `0x19` |
| menu | `0x19` | `0x18` | `0x1A` |
| localize | `0x1A` | `0x19` | `0x1B` |
| weapon | `0x1B` | `0x1A` | `0x1C` |
| rawfile | `0x23` | `0x22` | `0x24` |
| stringtable | `0x24` | `0x23` | `0x25` |

## Feature Capabilities

### RawFile Operations
| Feature | Status | Description |
|---------|--------|-------------|
| View | ✅ | Display raw file content in text editor |
| Edit | ✅ | Modify text content directly |
| Extract | ✅ | Save raw file to disk |
| Inject | ✅ | Replace raw file content from external file |
| Resize | 🟡 | WaW PS3 verifies new allocations and can transfer trailing padding. Other editor paths may rebuild the zone. |

For WaW PS3, the Raw Files tab and CLI use verified rawfile records, including extensionless entries and empty payloads. Normal editor saves keep the allocation and pad shorter content. **Resize Raw File** changes the allocation when the reader can verify the resulting asset ranges. **Transfer Space Between Files** moves trailing zero padding between verified rawfiles. A size change that would move a referenced address or another asset's block 4 data is rejected.

`ffcli patch` requests the exact replacement size. On WaW PS3, pass `--keep-allocation` to pad a shorter replacement and keep the original size.

### Menus (menufile) Operations

The **Menus** tab lists menu files and their named windows. Supported readers expose item layouts and properties. Supported menu fields such as rectangles and colors can be edited in place. See [Menu Parsing](Menu_Parsing.md) for platform coverage and edit limits.

### Localize operations

Inline text can be edited where the reader knows its allocation. WaW PS3 requires Latin-1 text that fits the current allocation. Shared strings and known sources of shared strings can be read-only. Imports can skip entries. Other editor paths can require a rebuild for longer text.

## Save verification and rebuild limits

| Operation | What is checked |
|---|---|
| Shared FastFile save, including `ffcli compress` | The staged output reopens and its entire decompressed zone matches the supplied input. Failure leaves the destination FastFile unchanged. |
| [WaW PS3 editor Save and Save As](ZoneFileFormat.md#saving-waw-ps3-edits-in-the-editor) | The editor also checks the structure, original pool entries, planned edits and unrelated bytes. |
| New zone built from selected sources | Only supplied assets are included. A rawfile/localize rebuild can drop other asset types before compression. The input-zone check cannot detect those omissions. |

Verification requires temporary disk space. It does not compile scripts, supply missing dependencies, renew signatures or guarantee an in-game load. Use the [offline validator](ZoneFileFormat.md#offline-fastfile-validation) for additional WaW PS3 checks.

### Known Limitations
- Model, texture and sound previews do not provide general asset replacement.
- CoD4 PC: rawfile and localize editing supported
- **MW2 PC**: rawfile and localize editing supported. Saves always produce the unsigned variant — signed retail files (multiplayer, patch) round-trip to unsigned outputs since RSA re-signing requires Infinity Ward's private key. See `docs/MW2_PC_FastFile_Format.md`.
- Some edge cases in localize parsing for unusual character encodings

---

## File Format Reference

- [Zone layouts, block framing and the WaW console scan](ZoneFileFormat.md)
- [WaW PC](PC_WaW_FastFile_Format.md) and [WaW / CoD4 Wii](Wii_WaW_FastFile_Format.md)
- [MW2 PS3](MW2_PS3_FastFile_Format.md) and [MW2 PC](MW2_PC_FastFile_Format.md)

## References

- [ZoneTool](https://github.com/ZoneTool/zonetool) - Reference for compression formats
- [COD Research Wiki](https://codresearch.dev/)
