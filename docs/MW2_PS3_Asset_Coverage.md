# MW2 PS3 asset coverage

All 12 sampled files reached the declared payload end. Of 13,415 pool records, 7,403 were fully decoded, 6,011 were partial and one had no serialized body. The latter is a stored sound-driver globals pointer in `code_post_gfx_mp.ff`. The pool record remains visible and the reader does not assign it a byte range.

## Reading the results

- **Full** requires a verified range and a content check for the asset type. Shared values can be readable without being editable.
- **Partial** includes named external references, unresolved pointers and partially understood structures. The reader preserves the original zone offsets. Preview inferences do not establish a target.
- **Fields** counts recorded unresolved pointer occurrences. Several fields may target the same address. The count covers typed reads and explicitly recorded fields, including nested records. Opaque bytes and runtime state are outside this count. Zero missing pointers alone does not prove a full decode.

Select a partial record in **Asset Pool** and choose **Unresolved fields** to inspect its recorded links. The dialog shows the serialized field offset, offset relative to the enclosing body, original word and decoded block address. For a text listing, run `dotnet run --project FastFileCLI -- report sample.ff --asset-ranges`. For allocation counts, run `dotnet run --project FastFileCLI -- assets sample.ff`.

## LARGE replay

The two patches and four multiplayer load files reached the declared LARGE end. The other six files have a validated prefix. The exclusive end below is a block offset. Direct and alias counts include later uses of known allocations. Alias counts here exclude pool cells.

| File | Coverage | End in bytes | Direct | Non-pool aliases |
| --- | --- | ---: | ---: | ---: |
| code_post_gfx_mp | Prefix | 438250 | 31960 | 47 |
| mp_boneyard | Prefix | 443047 | 35876 | 218 |
| mp_rust | Prefix | 395017 | 33587 | 120 |
| so_assault_oilrig | Prefix | 40372 | 69 | 36 |
| so_defense_invasion | Prefix | 56638 | 69 | 22 |
| so_forest_contingency | Prefix | 29341 | 76 | 25 |
| patch_mp | Complete | 1391282 | 42059 | 779 |
| Modified patch_mp | Complete | 1367070 | 40469 | 779 |
| mp_checkpoint_load | Complete | 336 | 1 | 0 |
| mp_estate_load | Complete | 328 | 1 | 0 |
| mp_favela_load | Complete | 328 | 1 | 0 |
| mp_invasion_load | Complete | 330 | 1 | 0 |

See the [allocation rules](IW4_Zone_Read_Path.md#typed-large-replay). The sample-derived block assignments and alignments require further checks on other builds.

## All 27 observed pool types

| Type | Records | Full | Named references | Records with missing fields | Fields |
| --- | ---: | ---: | ---: | ---: | ---: |
| addon_map_ents | 3 | 3 | 0 | 0 | 0 |
| col_map_mp | 2 | 0 | 0 | 2 | 239 |
| com_map | 2 | 0 | 0 | 2 | 6 |
| font | 10 | 10 | 0 | 0 | 0 |
| fx | 120 | 0 | 0 | 63 | 313 |
| fx_map | 2 | 0 | 0 | 2 | 26 |
| game_map_mp | 2 | 0 | 0 | 2 | 2 |
| gfx_map | 2 | 0 | 0 | 2 | 8839 |
| image | 5 | 0 | 0 | 0 | 0 |
| impactfx | 3 | 0 | 0 | 3 | 637 |
| leaderboarddef | 11 | 1 | 0 | 10 | 54 |
| lightdef | 3 | 1 | 0 | 2 | 2 |
| localize | 7107 | 7107 | 0 | 0 | 0 |
| material | 1119 | 0 | 0 | 1095 | 2412 |
| menufile | 37 | 20 | 0 | 17 | 8962 |
| physpreset | 1 | 0 | 0 | 1 | 1 |
| rawfile | 194 | 190 | 0 | 4 | 4 |
| sndcurve | 1 | 1 | 0 | 0 | 0 |
| snddriverglobals | 1 | 0 | 0 | 0 | 0 |
| sound | 4027 | 0 | 0 | 4027 | 23547 |
| stringtable | 99 | 24 | 0 | 75 | 19712 |
| structureddatadef | 7 | 3 | 0 | 4 | 1490 |
| techset | 443 | 0 | 167 | 253 | 4107 |
| tracer | 1 | 1 | 0 | 0 | 0 |
| weapon | 15 | 14 | 0 | 1 | 79 |
| xanim | 30 | 28 | 0 | 0 | 0 |
| xmodel | 168 | 0 | 0 | 168 | 3662 |

## Remaining work

The audit recorded 74,094 unresolved fields across 5,733 records. Sound lists account for 23,547 fields, including alias names, curves, speaker maps and sound file links. The next largest group comprises 19,712 string table fields. Continuing the allocation walk through sound, model and effect children requires independent validation of their block assignments and shared targets. Map previews still use inferred links for some materials, geometry and lighting.

The 167 named techset references are external to their containing zones. A companion preview leaves the source coverage unchanged. Other records without missing fields can still contain opaque data, including image header words, shader programs and effect visuals. Two animation records did not pass the shared pose completeness check.

These figures describe this sample set. Only 27 of the 42 known PS3 IDs occurred as pool records. This audit does not verify unobserved inline layouts, retail load order, saves or in-game behavior.
