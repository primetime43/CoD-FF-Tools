# MW2 PS3 asset coverage

All 12 sampled files reached the declared payload end. Of 13,415 pool records, 11,597 were fully decoded, 1,817 were partial and one had no serialized body. The latter is a stored sound-driver globals pointer in `code_post_gfx_mp.ff`. The pool record remains visible and the reader does not assign it a byte range.

## Reading the results

- **Full** requires a verified range and a content check for the asset type. Shared values can be readable without being editable.
- **Partial** includes named external references, unresolved pointers and partially understood structures. The reader preserves the original zone offsets. Preview inferences do not establish a target.
- **Fields** counts recorded unresolved pointer occurrences. Several fields may target the same address. The count covers typed reads and explicitly recorded fields, including nested records. Opaque bytes and runtime state are outside this count. Zero missing pointers alone does not prove a full decode.

Select a partial record in **Asset Pool** and choose **Unresolved fields** to inspect its recorded links. The dialog shows the serialized field offset, offset relative to the enclosing body, original word and decoded block address. For a text listing, run `dotnet run --project FastFileCLI -- report sample.ff --asset-ranges`. For allocation counts, run `dotnet run --project FastFileCLI -- assets sample.ff`.

## LARGE replay

All 12 files reached their declared LARGE end. The end is an exclusive block offset in bytes. Direct and alias counts include later uses of known allocations. Alias counts exclude pool cells.

| File | Coverage | End in bytes | Direct | Non-pool aliases |
| --- | --- | ---: | ---: | ---: |
| code_post_gfx_mp | Complete | 1174606 | 54368 | 419 |
| mp_boneyard | Complete | 36019489 | 41339 | 20586 |
| mp_rust | Complete | 31050686 | 37054 | 12005 |
| so_assault_oilrig | Complete | 1467845 | 11174 | 5204 |
| so_defense_invasion | Complete | 1170624 | 4064 | 1525 |
| so_forest_contingency | Complete | 1098663 | 3939 | 1487 |
| patch_mp | Complete | 1391282 | 42059 | 779 |
| Modified patch_mp | Complete | 1367070 | 40469 | 779 |
| mp_checkpoint_load | Complete | 336 | 3 | 0 |
| mp_estate_load | Complete | 328 | 3 | 0 |
| mp_favela_load | Complete | 328 | 3 | 0 |
| mp_invasion_load | Complete | 330 | 3 | 0 |

See the [allocation rules](IW4_Zone_Read_Path.md#typed-large-replay). The sample-derived block assignments and alignments require further checks on other builds.

## All 27 observed pool types

| Type | Records | Full | Named references | Records with missing fields | Fields |
| --- | ---: | ---: | ---: | ---: | ---: |
| addon_map_ents | 3 | 3 | 0 | 0 | 0 |
| col_map_mp | 2 | 0 | 0 | 0 | 0 |
| com_map | 2 | 2 | 0 | 0 | 0 |
| font | 10 | 10 | 0 | 0 | 0 |
| fx | 120 | 0 | 0 | 21 | 31 |
| fx_map | 2 | 0 | 0 | 0 | 0 |
| game_map_mp | 2 | 0 | 0 | 0 | 0 |
| gfx_map | 2 | 0 | 0 | 0 | 0 |
| image | 5 | 0 | 0 | 0 | 0 |
| impactfx | 3 | 1 | 0 | 0 | 0 |
| leaderboarddef | 11 | 11 | 0 | 0 | 0 |
| lightdef | 3 | 3 | 0 | 0 | 0 |
| localize | 7107 | 7107 | 0 | 0 | 0 |
| material | 1119 | 0 | 0 | 0 | 0 |
| menufile | 37 | 28 | 0 | 9 | 341 |
| physpreset | 1 | 1 | 0 | 0 | 0 |
| rawfile | 194 | 190 | 0 | 2 | 2 |
| sndcurve | 1 | 1 | 0 | 0 | 0 |
| snddriverglobals | 1 | 0 | 0 | 0 | 0 |
| sound | 4027 | 4027 | 0 | 0 | 0 |
| stringtable | 99 | 99 | 0 | 0 | 0 |
| structureddatadef | 7 | 7 | 0 | 0 | 0 |
| techset | 443 | 64 | 167 | 0 | 0 |
| tracer | 1 | 1 | 0 | 0 | 0 |
| weapon | 15 | 14 | 0 | 1 | 3 |
| xanim | 30 | 28 | 0 | 0 | 0 |
| xmodel | 168 | 0 | 0 | 0 | 0 |

## Remaining work

The audit recorded 375 unresolved fields across 31 records. Menu lists account for 341, effects for 31 and one weapon for three. Graphics worlds, materials, techsets and XModels have no outstanding tracked pointer fields in these files. Packed material state, some model and world fields and external assets still limit completeness.

Of 443 techsets, 64 passed the local content checks for technique slots, passes, vertex routes, shader programs and arguments. Compiled programs are retained as bytes. The reader does not verify their execution.

Run `./tools/Test-Iw4Maps.ps1 -Path ./mp_boneyard.ff,./mp_rust.ff` in PowerShell after a Release build to check world references, surface buffers and rejection of a modified position address in memory.

The 167 named techset references are external to their containing zones. A companion preview leaves the source coverage unchanged. Other records without missing fields can still contain opaque data, including image header words, shader programs and effect visuals. Two animation records did not pass the shared pose completeness check.

These figures describe this sample set. Only 27 of the 42 known PS3 IDs occurred as pool records. This audit does not verify unobserved inline layouts, retail load order, saves or in-game behavior.
