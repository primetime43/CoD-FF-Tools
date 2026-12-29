# World at War PS3 asset decoding audit

## Current local content audit

The [audit tool](../tools/WaWPs3Audit/Program.cs) checked 44 distinct PS3 FastFiles after skipping 33 duplicates. All 48,514 records had verified ranges. The [local content checks](ZoneFileFormat.md#waw-ps3-local-content-checks) classified **47,207 local definitions as Full**. No local definition remained in Fields or Range only. The catalog still counts 1,307 named references as Partial. These were 692 FX, 588 technique sets and 27 materials. The number of records with at least one supported edit was 7,663.

| Checks on the 44 files | Result |
|---|---:|
| Sound aliases with resolved text slots | 54,459 / 54,459 |
| Loaded sound tables | 33,148 / 33,148 |
| Menu statements with valid token slots | 23,879 / 23,879 |
| Weapon scalar round trips | 168,952 / 168,952 |
| Weapon accuracy arrays and flame tables | 856 / 856 and 16 / 16 |
| Destructible pieces with finite damage values | 66 / 66 |
| Navigation branches and leaves | 4,759 / 4,759 and 4,776 / 4,776 |
| Collision transforms | 27,425 / 27,425 |
| BSP planes and leaves with finite coordinates | 268,406 / 268,406 and 101,508 / 101,508 |
| Portal planes and vertices with finite coordinates | 4,852 / 4,852 and 19,414 / 19,414 |
| Light region axes and reflection probes | 3,470 / 3,470 and 510 / 510 |

The complete run returned exit 1 for a single existing `block4-whole-zone` issue in a custom patch. Its block 4 allocation includes 700 extra bytes of zone and raw-file headers. Both individual runs below returned exit 0.

| File | Records | Local definitions | Named references |
|---|---:|---:|---:|
| `patch_mp (1).ff` | 381 | 306 | 75 |
| `mp_makin_day.ff` | 862 | 839 | 23 |

The sample exercised 25 of the 32 dispatched types at the top level. Seven impact definitions had resolved empty names. The 271 empty model bone names were single roots. The audit distinguishes these from unknown pointers. It does not check provider availability, prove the meaning of opaque numeric fields, compile scripts or run the game.

## Earlier 47-file baseline

The following figures describe a different sample and the earlier catalog rules. Use the 44-file report above for the current classification.

The reader reached every pool entry in 47 distinct PS3 FastFiles. **Four types met the catalog's full-content criteria** in this sample. A verified range means the reader can locate the next asset. It says little about which fields the editor can display or safely change.

| Classification | Records | Evidence |
|---|---:|---|
| Full | 8,561 | The catalog reports Full and the payload, localized value, complete string table or five sound driver tables are available to a consumer. |
| Fields | 39,066 | The reader returned metadata specific to the root type. Some previews use much more of the data than others. |
| Range only | 0 | No sampled definition was limited to just a byte range and name. |
| Reference | 1,385 | A named top-level reference points outside its own definition. Provider availability was not checked. |
| Unverified | 0 | The reader could not establish a body range. |
| **Total** | **49,012** | Includes serialized zone footers. |

The catalog's 40,451 Partial records split into Fields, Range only and Reference. The 7,906 Editable records overlap those classifications and Full. Editable means the editor exposes at least one edit. This audit did not test saves, script compilation, external providers or in-game loading.

## Findings and follow-up

1. **Block 4 allocation corrected.** In `custom_patch_mp.ff` the declared `0x15D82E` included the 52-byte zone header and 54 temporary rawfile headers of 12 bytes each. The measured allocation was `0x15D572`, exactly 700 bytes smaller. The [rawfile-only repair](ZoneFileFormat.md#waw-ps3-rawfile-only-block-4-repair) changed only the allocation word at `0x18` in the decompressed zone. All 54 records verified after recompression and reopening.
2. **Both sound driver records decoded.** Both are named `singleton` and have identical settings. The [reader](../FastFileLib/WaWSoundDriverGlobals.cs) exposes all 208 slots, including 52 named reverb presets, 23 named buses, 22 named curves, 17 named speaker maps and two named master effects per record. The ranges include the inline string and exclude the end offset.
   - `code_post_gfx_mp.ff` record 81 spans `[0x290FE, 0x2ED0C)`.
   - `code_post_gfx.ff` record 2,656 spans `[0x6446A, 0x6A078)`.
3. **Model UVs and bone names resolved.** [ModelSurface](../FastFileLib/WaWPs3AssetReader.Models.cs) now follows shared block 6 secondary vertex buffers. UV coverage rose from 22,672 to 25,979 of 25,979 surfaces. Mesh and skin reads also succeeded for every surface. Texture display still depends on the material and image. All 54,106 bone-name slots resolved. Of these, 53,834 contained text and 272 contained an empty string. Each empty string belonged to the only bone in a single-root model. The viewer labels these **Unnamed root**.
4. **Zero-bone animations.** The original run returned poses for 3,511 of 3,521 clips. The ten exceptions were `player_mantle_up_*` and `player_mantle_over_*` in `code_post_gfx.ff`. These clips store root motion and events independently of the skeleton. The [follow-up](#xanim-follow-up) covers the corrected reader.
5. **All eight impact table names resolved.** Both `nazi_zombie_factory.ff` samples hold an inline empty string. The four `mp_drum.ff` and `nazi_zombie_sumpf.ff` samples plus `code_post_gfx_mp.ff` point to shared empty strings. Only `code_post_gfx.ff` stores the name `default`. The viewer preserves the empty names and identifies their storage.

## Image follow-up

A separate run over 44 distinct PS3 FastFiles decoded 89,273 of 89,273 ordinary mip levels and 22,134 of 22,134 cubemap face levels. This includes embedded textures. Each check requests the stored pixels for one level and face. [Synthetic tests](../FastFileCLI.Tests/WaWImageTests.cs) separately verify pixel values, small DXT blocks, per-face padding, swizzling, and incomplete streams. The counts below retain the original 47-file sample. The image checks do not establish in-game rendering equivalence or support for editing image data.

## Materials and TechSets follow-up

The 44-file PS3 run checked standalone and embedded assets. All 11,524 material state tables, 62,478 state entries and 256,938 assigned technique indices passed their checks. All 19,426 passes resolved a vertex layout and matched their argument counts. All 3,046 vector literals resolved.

The reader decoded 14,898 vertex and 17,398 pixel Cg program bindings with local payloads. It matched 63,992 vertex arguments and 231,160 pixel arguments to named parameters. Shared shaders count once per use. The [render tests](../FastFileCLI.Tests/WaWRenderTests.cs) cover stage-specific destinations and malformed offsets. These checks establish structural coverage for the sample. They do not verify in-game shader execution. The run still reported a separate block 4 size discrepancy in a custom patch.

## String table editing follow-up

The historical counts below predate WaW PS3 cell editing. The catalog now counts nonempty local string tables with resolved cells as editable. [String table tests](../FastFileCLI.Tests/WaWStringTableTests.cs) cover shared text within and across tables, null and empty cells, pointer relocation, rejected edits and staged FastFile reopen checks. See [the layout and edit limits](ZoneFileFormat.md#waw-string-tables).

## Earlier coverage by top-level type

The sample covers 25 of the 37 IDs in [CoD5AssetTypePS3](../FastFileLib/GameDefinitions/CoD5Definition.cs). The final column describes the evidence checked or the data available. A populated collection can be empty. A successful count check does not verify every field, nested pointer, rendered pixel or audio sample.

| Type | Files | Full | Fields | Range only | References | Editable | Evidence |
|---|---:|---:|---:|---:|---:|---:|---|
| col_map_mp | 11 | 0 | 11 | 0 | 0 | 11 | Collision geometry read |
| col_map_sp | 6 | 0 | 6 | 0 | 0 | 6 | Collision geometry read |
| com_map | 17 | 0 | 17 | 0 | 0 | 17 | Primary light records |
| destructibledef | 4 | 0 | 11 | 0 | 0 | 0 | Pieces and stages |
| font | 2 | 0 | 17 | 0 | 0 | 0 | Glyph counts agree |
| fx | 22 | 0 | 1,972 | 0 | 757 | 0 | Looping, one-shot and emission counts sum to the element count |
| game_map_mp | 11 | 0 | 11 | 0 | 0 | 11 | Navigation graph |
| game_map_sp | 6 | 0 | 6 | 0 | 0 | 6 | Navigation graph |
| gfx_map | 17 | 0 | 17 | 0 | 0 | 0 | World mesh read. Preview skips sky, water and shadowcaster passes |
| image | 2 | 0 | 13 | 0 | 0 | 0 | Base mip decoded |
| impactfx | 8 | 0 | 8 | 0 | 0 | 0 | Impact rows and effect slots |
| lightdef | 19 | 0 | 32 | 0 | 0 | 0 | Attenuation metadata |
| localize | 13 | 7,399 | 0 | 0 | 0 | 6,318 | Localized text available |
| material | 41 | 0 | 719 | 0 | 28 | 0 | Material metadata |
| menufile | 14 | 0 | 21 | 0 | 0 | 21 | Slot counts agree |
| physconstraints | 2 | 0 | 2 | 0 | 0 | 0 | Root constraints and endpoints |
| physpreset | 13 | 0 | 18 | 0 | 0 | 0 | Root preset fields |
| rawfile | 47 | 1,071 | 0 | 0 | 0 | 1,030 | Payload located at verified header offset |
| snddriverglobals | 2 | 2 | 0 | 0 | 0 | 0 | All five fixed tables decoded |
| sound | 22 | 0 | 26,988 | 0 | 0 | 0 | Alias counts agree. All 54,482 non-null file pointers yielded names |
| stringtable | 11 | 89 | 0 | 0 | 0 | 0 | Dimensions agree and no unresolved cells |
| techset | 44 | 0 | 1,643 | 0 | 600 | 0 | All definitions expose 51 slots, including empty slots |
| weapon | 23 | 0 | 486 | 0 | 0 | 486 | [WeaponDef](ZoneFileFormat.md#waw-ps3-weapon-definitions) · 190,512 scalar round trips, 864 accuracy arrays and 16 flame tables. [Same-zone link editing](ZoneFileFormat.md#reassigning-weapon-links) is limited to compatible populated slots. |
| xanim | 13 | 0 | 3,521 | 0 | 0 | 0 | Tracks, events and pose checks |
| xmodel | 22 | 0 | 3,547 | 0 | 0 | 0 | All models had surfaces. Mesh, skin, UV and bone checks above |

### IDs absent from the sample

- Standalone `map_ents` (0x12) and `menu` (0x18) have reader branches but no top-level examples here. Nested entities and menus exercise different entry paths.
- [Standalone readers](ZoneFileFormat.md#waw-ps3-standalone-asset-readers) now cover `xmodelpieces` (0x00), `pixelshader` (0x07), `vertexshader` (0x08), `loaded_sound` (0x0C) and `packindex` (0x24). [Synthetic zones](../FastFileCLI.Tests/WaWStandaloneAssetTests.cs) exercise inline data, shared pointers, record boundaries and truncated payloads. A follow-up run verified all 48,514 ranges across 44 distinct files with the existing block 4 warning. It contained no standalone examples of these five types.
- The retail PS3 SP and MP dispatchers have no standalone loader for `ui_map` (0x15), `aitype` (0x1E), `mptype` (0x1F), `character` (0x20) or `xmodelalias` (0x21). The validator reports these IDs explicitly. All 32 dispatched IDs now have a reader path. Decoding coverage within those paths varies by type.

### FX follow-up

The 44-file PS3 run covered 1,969 top-level FX definitions and 692 named references. The group counts matched for every definition. All 54,710 velocity samples and 87,415 appearance samples passed the finite-value checks. All 44 trail records belonged to type 4. All 496 trail vertices had finite coordinates and all 496 indices were in bounds. The [FX inspector](ZoneFileFormat.md#waw-ps3-effects) was checked on all eight emitters in `maps/zombie/fx_zombie_tesla_electric_bolt` in `nazi_zombie_factory.ff`. Rendering in the game and external reference resolution remain separate checks.

All 44 isolated trail previews produced finite positions, texture coordinates and colors, with nonzero surface area at the midpoint of playback. The WinForms preview rendered both Tesla bolt trails with textures at 512 and 1,024 units per second. These checks use simulated straight travel. They do not verify the in-game trajectory.

### XAnim follow-up

The [decoder](../FastFileLib/WaWXAnimDecoder.cs) returned poses for all 3,507 animations in the 44-file follow-up. All ten motion-only clips yielded a resolved event within the clip and finite samples at all 158 integer frame positions including endpoints. The seven climb clips ended about 16 units forward and 21, 27, 33, 39, 45, 51 or 57 units higher. The three over clips ended 31 units forward and 18 units lower. These observations are checks on the data, never inputs to decoding. The editor played all ten and jumped to their final samples without an XModel.

### XModel follow-up

A separate run on 44 distinct PS3 FastFiles verified all 48,514 asset ranges. The existing `block4-whole-zone` warning on one custom patch (700 extra bytes declared) still causes a nonzero exit. The following [XModel checks](ZoneFileFormat.md#ps3-xmodel) cover 3,519 top-level model definitions in that run.

| Check | Passed / checked |
|---|---:|
| Mesh, skin, UV and near-unit normal and tangent lengths | 25,937 / 25,937 surfaces |
| Bone class and bounds data present | 54,067 / 54,067 bones |
| Composed parent and local rotations agree with bind rotation | 50,528 / 50,528 child bones |
| Composed positions agree within 0.02 units when local translations are populated | 47,407 / 47,407 child bones |
| Collision surface bone index in range | 2,170 / 2,170 |
| Rigid triangle ranges, tree resolution and triangle totals | 15,024 / 15,024 groups |
| Child ranges within the corresponding node or leaf array | 510,631 / 510,631 nodes |
| Leaf triangles within the group's surface interval | 3,148,280 / 3,148,280 leaves |
| Brush references resolved | 1,406 / 1,406 |
| Plane arrays match side counts for brushes with additional sides | 801 / 801 |
| Nonempty adjacency ranges within the edge buffer | 6,422 / 6,422 axial and 2,870 / 2,870 additional sides |

Models with entirely zero local translation arrays retain their serialized values and use the stored bind pose for preview. The fourth position word and color channel ordering remain uninterpreted. These checks measure structural consistency. They do not exercise the game's collision response.

## Reproduce the audit

Run the [read-only audit](../tools/WaWPs3Audit/Program.cs) from the repository root with the .NET 10 SDK or later and the .NET 10 runtime. Pass one or more files or folders.

```powershell
dotnet run --project tools/WaWPs3Audit -c Release -- ".\samples\ps3" ".\samples\patch_mp.ff"
```

The tool scans folders recursively, filters by detected game and platform, and deduplicates by SHA-256 of the entire compressed FastFile. The sample included patch, UI, common and map files in English and French. Of 80 matching copies, 33 were byte-identical duplicates. Different file contents with the same name count separately.

[VerifyStructure](../FastFileLib/WaWPs3Validation.cs) supplies metadata and the [asset catalog](../FastFileLib/ZoneAssetCatalog.cs). The audit checks consecutive offsets starting after the pool, matches type and range to the reader, and uses [ReadVerified](../FastFileLib/RawFileScanner.cs) for raw files. It never searches for another plausible header after a failed read. These checks exercise the shared reader and its consumers. They are not an independent game loader.

Standard output contains the coverage table and preview counts. Diagnostics on standard error include local file paths and one-based record numbers where available. Exit 1 means no matching file, a read failure, an unverified record or a validator issue. Exit 2 means no arguments. Limited preview coverage alone does not change the exit code. The original sample returns 1 for the block 4 warning. Substituting the repaired copy gave exit 0 with the same 49,012 records across 47 files.

For a smaller check, use the individual files listed in the current audit above.
