# Extract Ghosts PS3 FastFiles

Read-only extraction uses raw DEFLATE for the container and zlib for wrapped assets. The checks below cover three patches and one base file. See the [format reference](Ghosts_FastFile_Format.md).

```powershell
dotnet run --project FastFileCLI -- decompress patch_homecoming.ff patch_homecoming.zone
```

## The anchor

Check `IWff0100` at offset zero and big-endian version `0x22E` at `0x08`. Locate `IWffS100` in the first 64 KiB.

| Variant | `IWffS100` location | Example |
|---|---|---|
| Patch FF | file offset `0x24` (immediately after the 36-byte outer header) | `patch_common_mp.ff`, `patch_homecoming.ff` |
| Base FF | further in, after a 12 KB index table between the outer header and `IWffS100` | `common.ff` (location: `0x3294`) |

Let **A** = the file offset of `IWffS100`. The compressed deflate-block
stream always starts at **A + 0x20000**. The intervening 128 KB is the
`DB_AuthHeader` (8 KB) + 48 bytes padding + a 112 KB metadata region; none
of it is needed for decompression.

## Algorithm

### Pass 1 — outer raw deflate

```
search file for "IWffS100"           → call its offset A
seek to file offset A + 0x20000
while not EOF:
    src_size = read 2 bytes, big-endian
    block    = read src_size bytes
    chunk    = raw-deflate-decompress(block)        # produces exactly 65 536 bytes
    append chunk to raw_zone buffer
```

"Raw deflate" means deflate without the 2-byte zlib header — in .NET
`DeflateStream`, in Go `compress/flate`, in browser JS
`DecompressionStream("deflate-raw")`. The block stream has no end marker;
read until EOF.

### Pass 2 — inner per-asset zlib

Each asset's content sits behind a small header in the raw zone, and some
asset types wrap their content in a standard zlib stream (`0x78 DA` etc.).
Expand every such stream inline.

```
i ← 0x40    # skip XFile header territory
while i < len(raw_zone) - 2:
    if raw_zone[i] is zlib magic (78 01 | 78 5E | 78 9C | 78 DA):
        comp_len ← parse_asset_header(raw_zone, i)  # see below
        if comp_len is valid:
            decompressed ← zlib_decompress(raw_zone[i : i + comp_len])
            record (i, comp_len, decompressed)
            i ← i + comp_len
            continue
    i ← i + 1

output ← copy of raw_zone, with each recorded (i, comp_len) range
         replaced by its decompressed bytes
write output to .zone file
```

`parse_asset_header(raw_zone, i)` walks back from the zlib-magic offset to
recognise one of two header shapes and returns the declared
`compressedLen`:

```
p ← i - 1
require raw_zone[p] == 0x00      # name terminator
walk back over printable-ASCII name (1..127 chars)
name_start ← p + 1

# Try "long" shape first (verified for scriptfile, type 0x29):
if raw_zone[name_start - 8 .. name_start - 1] are all 0xFF:
    size_fields_start ← name_start - 8 - 12      # 8 trailing FFs + 3 u32 fields
    if raw_zone[size_fields_start - 4 .. size_fields_start - 1] are all 0xFF:
        comp_len ← BE_u32(raw_zone[size_fields_start..])
        return comp_len if 0 < comp_len < 0x4000000 else INVALID

# Else "short" shape (verified for rawfile, type 0x28):
if raw_zone[name_start - 4 .. name_start - 1] are all 0xFF:
    size_fields_start ← name_start - 4 - 8       # 4 trailing FFs + 2 u32 fields
    if raw_zone[size_fields_start - 4 .. size_fields_start - 1] are all 0xFF:
        comp_len ← BE_u32(raw_zone[size_fields_start..])
        return comp_len if 0 < comp_len < 0x4000000 else INVALID

return INVALID
```

Try long before short — long is more specific (it requires 8 trailing FFs,
which short-shaped headers won't satisfy when bit-7-clear bytes happen to
sit in the middle of the size fields).

The first u32 after the leading-FF block is **always** the byte length of
the zlib stream that follows; the second u32 is the decompressed length.
The long shape has a third u32 whose meaning isn't reverse-engineered (it
isn't a size).

## Verification

Read the big-endian tag and asset counts at `0x28` and `0x30`. With zero tags the pool begins at `0x38`. Otherwise follow the [tag records](Ghosts_FastFile_Format.md#xfile-header-counts). Validate all eight-byte slots in pointer-first order. Inner inflation changes zone length, so the original size word cannot verify the final output.

Spot-check recovered strings against the sample.

| Zone | Sample strings to expect |
|---|---|
| `patch_common_mp.zone` | `allies`, `axis`, `death`, `returned`, `timeout` |
| `patch_mp_dome_ns.zone` | `maps/mp/mp_dome_ns`, `compass_map_mp_dome_ns`, `give_alien_weapon` |
| `common.zone` (base) | `j_mainroot`, `tag_sync`, `j_hip_le`, `animscripts/animset`, `maps/mp/mp_*` |

## Reference output sizes

| Input FF | Variant | Inflated .zone |
|---|---|---|
| `patch_mp_dome_ns.ff` (145 KB) | patch | 153,118 bytes |
| `patch_homecoming.ff` (195 KB) | patch | 179,579 bytes |
| `ghosts_patch_common_mp.ff` (525 KB) | patch | 799,277 bytes |
| `ghosts ps3 common.ff` (29.8 MB) | base | 47,689,203 bytes |

The four samples had no residual wrapped streams identified by the scanner. This check establishes neither full asset decoding nor compatibility with other platforms.
