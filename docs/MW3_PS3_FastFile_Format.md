# MW3 PS3 patch layout (IW5)

Observed in 42 BLUS30838 1.21 patches. Big-endian integers, exclusive ends. Other builds and retail loader behavior remain unverified.

## Extract

Use a fresh output path. The CLI overwrites existing files.

```powershell
dotnet run --project FastFileCLI -c Release -- decompress .\patch_mp_radar.ff .\radar.mw3.zone
```

Expect 65,536 bytes. Open the zone in the editor and use **Raw Files → Export Content Only**. In C#, `Mw3Ps3RawFiles.Open(path)` accepts either file. Read `Locations` for decoded bytes, `Files` for UTF-8 text and `Catalog` for pool evidence.

## FastFile offsets

| Offset | Field |
|---|---|
| 0x00 | `IWff0100` |
| 0x08 | Version `0x70` |
| 0x0C | 13 unknown bytes |
| 0x19 | Count N, followed by N apparent 20-byte descriptors |
| A − 8 | Matches physical FF length in all samples |
| A − 4 | Larger than FF length when N > 0. Purpose unknown |
| A = 0x25 + 0x14 × N | `IWffS100` (also used by Ghosts) |
| A + 0x20000 | First block length |

| N (decimal) | Samples | A | First length field |
|---:|---:|---:|---:|
| 0 | 37 | `0x25` | `0x20025` |
| 8 | 2 | `0xC5` | `0x200C5` |
| 12 | 3 | `0x115` | `0x20115` |

[Read blocks](../FastFileLib/FastFileProcessor.cs) until EOF. Each nonzero 16-bit length excludes its own two bytes. Inflate the following bytes as raw DEFLATE. Require exactly 64 KiB per block. Concatenate blocks with padding intact.

## Zone offsets

| Offset | Field |
|---|---|
| 0x00 | Payload size P. Require `0x38 ≤ E = 0x28 + P ≤ zone length` |
| 0x04 | External size |
| 0x08–0x27 | Eight block sizes |
| 0x28 / 0x2C | Script string count S / array pointer |
| 0x30 / 0x34 | Asset count C / array pointer |
| 0x38 | S four-byte string pointers |

[Locate the pool](../FastFileLib/ZoneAssetPool.cs) in order.

1. Require `0xFFFFFFFF` for nonempty arrays. Start strings at `0x38 + 4 × S`. Each zero slot consumes no bytes. Each inline marker consumes one NUL-terminated string. Reject other values.
2. The next byte starts pool T. Do not align it. In `patch_mp.ff`, S is 152 and T is `0x1039`.
3. Each slot holds a 32-bit type and pointer. Bodies start at `T + 8 × C`, bounded by E. Fourteen type `0x19` slots in the UI patches contain stored references such as `0x40000485`. Their targets remain unresolved.

## Body offsets

| Relative offset | RawFile 0x25 | ScriptFile 0x26 |
|---|---|---|
| +0x00 | Inline name pointer | Inline name pointer |
| +0x04 | Compressed allocation L | Compressed length L |
| +0x08 | Decoded size U | Observed inflated size U |
| +0x0C | Inline buffer pointer | Bytecode length B |
| +0x10 | Name starts | Two inline pointers |
| +0x18 | Variable data | Name starts |

D follows the NUL-terminated name. H is the body start.

- **RawFile** — [Decode zlib](../FastFileLib/RawFileScanner.cs) within L bytes. Require U bytes of UTF-8 text without embedded NULs. Advance to D + L.
- **ScriptFile** — Skip L compressed bytes and B bytecode bytes. Advance to D + L + B. Separate inflation checks matched U for all 48 leading scripts. The editor only reads boundaries.
- **Mixed zones** — [Stop the walk](../FastFileLib/Mw3Ps3RawFiles.cs) at the first unsupported type. A complete nonempty walk must end at E. Separately check raw candidates for printable names, inline markers, zlib framing, lengths, non-overlap and matching pool counts. Never infer slot identity from candidate order.

## Worked trace · patch_mp_radar.ff

N = 0, P = 0x69CB, S = 0, C = 3. Pool range `[0x38, 0x50)`.

| Slot offset | Type and name | H | D | L | U | B | Exclusive end |
|---|---|---:|---:|---:|---:|---:|---:|
| `0x38` | ScriptFile `17348` | 0x50 | 0x6E | 0x371 | 0x41DC | 0x4C44 | 0x5023 |
| `0x40` | RawFile `maps/createfx/mp_radar_fx.gsc` | 0x5023 | 0x5051 | 0x1487 | 0xC9E7 | — | 0x64D8 |
| `0x48` | ScriptFile `maps/mp/mp_radar` | 0x64D8 | 0x6501 | 0xFA | 0x1DA | 0x3F8 | 0x69F3 |

The raw file exports to 51,687 bytes. The final script ends at E.

## Offline saves

Only U at H + 8 and the L-byte allocation may change. Zero-fill spare space. Reject overflow, even when the text change is small. Reopen the staged zone and compare bytes, names and text. Keep the original compressed bytes for exact reversal. No relocation or signed FF output.

## Coverage and next work

2,095 slots across 42 patches. The walk linked 48 of 148 scripts and 4 of 19 raw files. The remaining 15 raw texts have unverified pool links.

| Patch | Pool records | Raw texts | Raw bodies linked to slots |
|---|---:|---:|---:|
| `patch_mp.ff` | 652 | 9 | 0 |
| `patch_mp_lambeth.ff` | 2 | 1 | 1 |
| `patch_mp_radar.ff` | 3 | 1 | 1 |
| `patch_mp_village.ff` | 2 | 1 | 1 |
| `patch_specialops.ff` | 21 | 3 | 0 |
| `patch_survival.ff` | 281 | 3 | 0 |
| `patch_ui_mp.ff` | 427 | 1 | 1 |

First blockers by patch count were `0x08` (9), `0x1A` (4), `0x0A` (2) and `0x12` (1). Start with `0x08` in `patch_mp.ff`. Confirm field order and memory alignment against loader evidence. Add [synthetic tests](../FastFileCLI.Tests/Mw3Ps3RawFileTests.cs) for truncation, stored references and the next verified boundary.
