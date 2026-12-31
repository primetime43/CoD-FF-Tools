# IW4 (MW2) Zone Read Path & Pointer Model

Detailed notes on the IW4 pointer-following zone reader (`FastFileLib/Iw4/*`), the `ZonePointer`/`ZoneBlockLayout`/`ZonePointerResolution` model, and how they are wired into the editor for MW2 PS3. See also `docs/MW2_PS3_EBOOT_Zone_Load_Model.md` (authoritative EBOOT trace) and `docs/MW2_PS3_Pointer_Fixup_Comparison.md`.

## `ZonePointer` / `ZoneBlockLayout` / `ZonePointerResolution`

**IW4 (IW-lineage) zone-serialized pointer model**, ported from Jacob Schroeder's FastFile (https://github.com/jacob-schroeder/FastFile) and his PS3 `EBOOT.ELF` trace (`docs/MW2_PS3_EBOOT_Zone_Load_Model.md`), verified against the official `patch_mp_case_1`/`patch_mp_case_2` zones.

`ZonePointer` decodes a stored 32-bit field to `Null` (0) / `Inline` (`-1`, data follows in stream) / `Insert` (`-2`, inline data **plus** a reserved 4-byte alias cell in block 4) / `Offset`. **The encoding carries a `+1` null-avoidance bias** the loader strips first: `raw = stored − 1`, then block index = top nibble (`>>28`), byte offset = low 28 bits (`& 0x0FFFFFFF`); encode is `((block<<28)|offset)+1`. (This corrects the earlier "no `+1` bias" / "`<<29`" guesses.)

`ZoneBlockLayout` lays the XFILE stream blocks out (LARGE is index 4 and placed **last**, so `base[LARGE] = XFile.Size − blockSize[LARGE]`) and `TryResolve`s an Offset pointer to a physical zone position; `FromZoneHeader(...)` builds it from zone bytes.

`ZonePointerResolution` is the EBOOT-proofed **Direct vs Alias** per-field-path table: an Offset pointer resolves via `OffsetDirect` (offset → data) or `OffsetAlias` (offset → a 4-byte cell holding the data pointer) depending on the field's loader path, **not** its C# type — root asset header pointers are Alias, XStrings/rawfile buffers are Direct. It's **proof-gated**: any field path without traced EBOOT evidence stays `Unknown` and must not be relocated by a writer (encoding an Alias field as Direct, or moving an Unknown field, is the suspected PS3 black-screen cause). This is the **correct** IW4 fixup — distinct from `Cod5MenuDeserializer.IsValidZonePointer`'s loose `& 0x7FFFFFFF` WaW *validation* heuristic (which is not a real dereference and may use a different T5 encoding).

The IW4 **reader** (`Iw4/Pointer.cs`) never dereferences Offset pointers (real data is read by following inline `-1`/`-2` markers), so the `+1` correction doesn't change the 431/431 read; the Direct/Alias table is for the not-yet-built writer/validator.

## `Iw4/*` — Real IW4 (MW2 PS3) zone read path

Ported from Jacob Schroeder's FastFile (https://github.com/jacob-schroeder/FastFile): `Pointer`/`ZonePointer<T>`/`PointerKind` (`Pointer.cs`), big-endian span reads (`BinarySpanExtensions.cs`), `Memory`, the **`ZoneReadContext` deferred-resolution engine** (`ResolveQueued` — walks asset bodies in the engine's breadth-first inline-pointer order, so nested types read correctly), the asset/zone models (`Models.cs`: `XAssetType`/`XFile`/`XAssetList`/`XAsset`/`BaseAsset`/per-asset), the body readers + registry (`Readers.cs`), and the top-level `Iw4ZoneReader` (`ParseHeader`/`ParseXAssetList`/`ReadAsset`).

Walks an inflated zone the engine's way — following the IW pointer conventions, **not** pattern-scanning. The XFile header, script strings, and asset-pool type list are **always complete**; asset **body** reading is registry-dispatched (`XAssetReaderRegistry` in `Readers.cs`).

Ported body readers (per file under `Iw4/`): `rawfile`/`localize`/`techset`/`stringtable` (`Readers.cs`), `menufile` (full `MenuReader` — windows/items/statements/event-handlers, `MenuReader.cs`+`MenuModels.cs`), `material`+`image` (`MaterialReader.cs`+`MaterialModels.cs`), `font` (`Font.cs`, registered top-level), `structureddatadef` (`StructuredData.cs`), `weapon` (`Weapon.cs`), `xmodel` (`XModel.cs`), `fx` (`Fx.cs`), `tracer` (`Tracer.cs`).

### Font reader (`Font.cs`) — registered so localize zones walk

`FontReader` is a faithful port of the reference `FontReader.cs` + `FontAsset.cs`. `Font_s` is a 24-byte root (`RootSize = 0x18`: name + pixelHeight + glyphCount + material + glowMaterial + glyphs pointers); the name, glyph table (`FontGlyph` = `0x18` bytes each), and materials are all in other (LARGE/shared) blocks, i.e. Offset pointers the local inline engine resolves to `default`. So a font's inline footprint is just the 24-byte root, which is exactly enough to **advance the walk past the fonts**. This matters because in the language zone `code_post_gfx_mp.ff` the pool order is `… Techset → Font×10 → Localize×6354 → Sound …` — the 10 fonts are the *only* thing between the walk and the 6359 localize entries. The current walk also passes Sound and reaches the declared end.

### Material reader (`MaterialReader.cs` / `MaterialModels.cs`)

Faithful port of the reference `MaterialReader.cs` + `Material.cs` **PS3 branch** (`#if PS3`), now **block-aware** (TechniqueSet / `GfxStateBits.LoadBits` / texture image → TEMP, tables → LARGE) and registered as a top-level reader — standalone materials read correctly via the multi-block engine. Key PS3 layout facts (all verified against the reference, kept identical to it):

- `Material.TECHNIQUE_COUNT = 37` (reference: `#elif XBOX` 33, `#else` 48). `StateBitsEntry` and `Ushorts` are both `[37]`.
- The material **root after `MaterialInfo` is 144 bytes**: `StateBitsEntry[37]` + 6 count bytes (`TextureCount`/`ConstantCount`/`StateBitsCount`/`StateFlags`/`CameraRegion`/`UnknownXStringCount`) + `MaterialPadding[1]` + `Ushorts[37]` (74) + `UshortPadding[2]` + `UshortArray` ptr (4) + `TechniqueSet`/`TextureTable`/`ConstantTable`/`StateBitTable` ptrs (16) + `UnknownXStringArray` ptr (4).
- `MaterialInfo` is `NamePtr` + 4 bytes + packed `u64` (`GfxDrawSurf`) + `SurfaceTypeBits` `i32` + PS3 `Padding` `i32`.
- `UshortArray` lives in an EBOOT-pushed block, so it can't be followed with the inline cursor — the pointer field is read and the table left **empty** (matches the reference, which `SetResult([])`). On real PS3 zones it's an Offset (block) pointer, so the inline engine never consumes bytes for it.
- `MaterialTextureDef` is **12 bytes** on disk: `NameHash u32` + `NameStart`/`NameEnd`/`SampleState`/`Semantic` (4) + the 4-byte `Info` union (`GfxImage` vs `Water`, keyed by `Semantic == TS_WATER_MAP`). The reference model's `IsMatureContent`/`Pad[3]` are **not** on disk and are not read.
- `GfxStateBits` (PS3) is a `LoadBits` pointer (`int[2]`) + an `Unknown i32`.
- The reader consumes inline children in loader order. Selected asset aliases can reuse earlier pool entries without consuming bytes. Direct shared arrays still require independent block mappings.

The walk **stops cleanly at the first asset type without a ported reader** (an adaptation via `Iw4UnsupportedTypeException` — an unread body would otherwise leave the stream position wrong) and returns partial results. On a real `patch_mp.ff` (a fat patch zone that bundles weapon sub-assets — xmodel/fx/tracer/material — **inline**) this reads the **entire zone: 431/431 bodies** with correct names (weapons `model1887_mp`, menus `ui_mp/main.menu`, localize `PATCH_CRASH`, etc.); per-type `EnsureFixedSize` checks (WeaponDef 0x684, FxElemDef 0xFC, …) validate the layout. Some nested pointer readers still reject unsupported inline variants. Add a reader to `XAssetReaderRegistry` to walk further. CLI: `ffcli assets <file>`.

## Editor wiring (MW2 PS3)

`AssetRecordProcessor.ProcessAssetRecords` walks the MW2 PS3 pool once and passes the result to `ZoneAssetCatalog.FromTable` and `Iw4AssetBridge.Populate`. The bridge matches both the pool offset and the body start. Raw files come from `RawFileScanner.ReadVerified`. Localized text, string tables, weapons, techniques, materials, menus and structured data are available up to the first unsupported body. A root alone does not establish the end of a body.
**The multi-block stream engine — built and complete (Phases 1–4).** `ZoneReadContext` carries `ZoneReadStreamBlocks` (port of `XFileReadStreamBlocks`): a sequential read cursor (`Position`) **plus a position per `ZoneStreamBlock`**, both advanced on every read. Two alignment modes: `AlignStreamAndPosition` aligns the active block's cursor and bumps `Position` by the same padding (on-disk-padded data, e.g. shader bytecode = 4-byte); `AlignStreamOnly` aligns the block cursor only, leaving `Position` (image pixel data = 128-byte block alignment with no on-disk padding). `PushStreamBlock`/`PopStreamBlock` switch the active block (TEMP is scratch — restored on pop; LARGE is the asset-body block). Deferred resolvers capture their `(block, alignment)` and re-establish it on execution via `ResolvePointerInBlock` / `ResolvePointerAlignedInBlock`. The top-level reader pushes LARGE for the asset bodies (`Iw4ZoneReader.ParseXAssetList`). Transparent to single-block assets (patch_mp still 431/431); only block-targeted data reads differently.

Ported with it: `Techset.cs` (techniques → passes → vertex decl / vertex+pixel shaders incl. bytecode / shader args), the block-aware `MaterialReader` (TechniqueSet / `GfxStateBits.LoadBits` / texture image → TEMP; tables → LARGE) and `ImageReader` (the 0x50 EBOOT `GfxImage` root + pixel payload from PHYSICAL/RUNTIME, 128-aligned block-only). **Result: standalone materials/techsets/shaders read end-to-end** — `mp_favela_load.ff` and `mp_estate_load.ff` now walk **5/5** with correct names (`2d`, `$victorybackdrop`/`$defeatbackdrop`/`$levelbriefing`, `mp_favela_load`), vs the old `255/255/255` garbage. `material` is registered top-level again and `Iw4AssetBridge` maps it to the Materials tab (counts/techset/texture+constant detail) when the walk reads it fully.

`MW2GameDefinition.IsMaterialType` (id `0x05` on all platforms) is overridden so the Asset Pool labels materials as a known view-only type rather than "Not parsed (unsupported type)", and the scanner (`MaterialParser`) recovers their names. `MW2GameDefinition.IsTechSetType` is overridden (techset id PS3 `0x08`/Xbox360 `0x07`/PC `0x09`) so the pool view recognises techset records.

The **asset selector** (`AssetSelectionDialog`) exposes per-type load toggles — `rawfile`/`localize`/`menufile`/`stringtable`/`weapon`/`image`/`techset`/`tags` — each threaded through `LoadAssetRecordsData`'s `load*` params and honored when assigning the typed lists.

## Structure-based UI surfaces

**StringTables** open a rows×cols cell grid (`StringTableViewerForm`, from `RowCount`/`ColumnCount`/`Cells`).

**Weapons** opens the PS3 IW4 editor from either edit command. The reader validates a 0x74-byte variant and, when present inline, a 0x684-byte definition. The WaW editor uses a different layout. See [PS3 gameplay fields](#ps3-gameplay-fields) for editing and verification.

The grid's **Type/Class/Fire Type/Penetrate/Impact/Inventory** columns are decoded from the WeaponDef enum cluster — the reader stores it as the 8-int `PlayerAnimTypeThroughStance` block whose OpenAssetTools IW4 order is `[0]`=playerAnimType, `[1]`=weapType, `[2]`=weapClass, `[3]`=penetrateType, `[4]`=inventoryType, `[5]`=fireType, `[6]`=offhandClass, `[7]`=stance (there is **no** impactType in the block — Impact uses the per-variant `impactType`), mapped through the **authoritative IW4 enum value lists** (per OAT — note IW4's values differ from WaW's, e.g. `WEAPCLASS_SPREAD=4`).

**Damage + Max Ammo** (and shotCount/startAmmo/playerDamage/meleeDamage in the detail view) are read big-endian straight from the zone at fixed `WeaponDef` byte offsets (`damage`=+0x230, `iMaxAmmo`=+0x21C, `iStartAmmo`=+0x208, `shotCount`=+0x220, `iMeleeDamage`=+0x238 — from the OAT IW4 `WeaponDef`; PC/PS3 share this layout, the size delta is the bool-flag tail). The detail view also shows the **damage falloff** (`minDamage`=+0x598, `minPlayerDamage`=+0x59C, `fMaxDamageRange`=+0x5A0, `fMinDamageRange`=+0x5A4 — these later offsets require *typed* struct sizing, since shorts/bools shift the region; computed offsets validate as model1887 minDamage 20, maxDamageRange 200, minDamageRange 600).

Note many WeaponDef scalars the reader exposes (accuracy/aiSpread/playerSpread/maxRange/turret arcs/turn-speeds) are **genuinely 0** for most player weapons — MW2 drives accuracy via the accuracy-graph and arcs are turret-only — so a 0 there is correct, not a misread (confirmed: the byte-faithful reader and direct typed offsets agree). All validated against `patch_mp.ff`: model1887 → bullet / spread-shotgun, 8-pellet shotCount, damage 35→20/pellet falloff, melee 135, reserve 56 (akimbo doubles to 112); airdrop_marker → grenade / grenade / item, 1 ammo.

**Menus** list each parsed item (type/text/dvar) as collapsed child nodes under each menu in the tree (from `MenuDef.Items`).

**TechSets** fill the technique-list column with the canonical IW4 technique-type slot name for each non-null technique slot (the shared technique bodies aren't dereferenced, so the name comes from the slot index).

**StructuredDataDef** assets get a dedicated code-built **Struct Data** tab (`PopulateStructuredDataDefs`, lazily added) listing each DefSet, with a double-click `StructuredDataDefViewerForm` showing the read-only layout dump — enums (entry name = value), structs (`+offset  name : type`), indexed/enumed arrays, and root type — rendered by `Iw4AssetBridge` from the fully-parsed `StructuredDataReader` output. `MW2GameDefinition.IsStructuredDataDefType` (id PS3 `0x26`/Xbox360 `0x25`/PC `0x27`) makes the pool view name them. The original `raw/mp/*.def` source format isn't shipped, so this is a view/dump, not an editor.

### PS3 menu backgrounds

The IW4 bridge passes menu and item windows, alignment, material handles and shader tint to the shared menu preview. `Iw4SurfaceMaterial.FromMenuBackground` accepts the 2D material semantic as well as color maps. World and model texture selection keep their existing semantic checks. Companion lookup uses the owning FastFile's zone when decoding a mip. Unresolved packed material addresses stay unresolved.

In both examined PS3 patch variants, `ui_mp/hud_720.menu` contains 13 inline bodies and five LARGE aliases in slots 1–3 and 9–10 (one-based). The LARGE replay resolves those five slots to earlier cells in `ui_mp/hud_480.menu` and the two shared slots of `ui_mp/patch_mp_menus.txt` to `settings_map` and `settings_bonus_map`. Shared previews remain read-only. The original source owns the byte range.

The following preview hints apply only when a full LARGE replay is unavailable. For paired HUD definitions with equal item counts the preview also infers shared LARGE text and material references from inline SD items at matching indices, checking type, alignment mode, style, owner-draw ID and name. These display hints do not bind the pointers. The preview approximates alignments 8–10 using the virtual safe area. The list matcher requires one compatible earlier array, two or more aligned aliases and at least one matching SD/HD name pair. It does not require specific filenames. Missing translations retain the localization key. PS3 control codes require a supplied glyph texture. The properties retain the escaped codes.

The editor includes standalone menu definitions and preserves original item slot indices. Only the standard 176-byte PS3 window layout enables the IW4 rectangle and color offsets. Direct unconditional open and close commands use the existing preview navigation. The editor never executes the scripts.

`MenuPreviewReferences` derives display hints on complete walks. The observed two-entry text expression with operation 16 and a string operand supplies candidate LARGE addresses. A single packed UI string table must agree on one translation with at least four distinct matches and a strict majority. Repeated label candidates use earlier inline controls, layout and font properties, relative spacing and allocation order. Popup button matching also checks the name, group and background fields. These are sample-based inferences, not confirmed loader bindings. They never replace raw pointers or authorize writes. Complex expressions, absent localization and missing external art can still leave a preview incomplete.

On a complete PS3 walk, `MenuLayerReferences` tests a sample-based LARGE allocation hypothesis for repeated rectangle expressions. Two reused statement addresses must agree with contiguous 24-byte statements and 12-byte entries. The reader follows adjacent 460-byte items, checking names, external material roots, expression arrays and statement spans in file order. It requires at least two independently referenced background cells at item offset 172. Unsupported spans stop the match. Conflicting matches supply no hint. These inferred names never bind an address or supply an image. For comparison, the fallback found seven candidate names for the nine referenced minimap materials in `patch_mp.ff`. The complete replay resolves all nine, including `white` and `ac130_overlay_grain`. This does not supply external pixels.

The shared preview shows a selectable layer list when it cannot draw static content. Use **Layers** to inspect partially rendered menus too. It preserves item slots, owner-draw IDs, material references and client rectangles. Properties expose expression references and targets. Layout guides show stored geometry. Neither view simulates map state, weapons, ammunition, button assignments or runtime expressions.

### PS3 menu regression check

After a Release build, run `pwsh -File tools/Test-Iw4Menus.ps1 -Path 'sample-folder/patch_mp*.ff'` on Windows with PowerShell 7.6 or later. The script expects menu-bearing PS3 MW2 files, opens temporary copies, refreshes dependencies from the input directory, renders both preview modes, selects items and checks the stored field offsets. It exercises invalid input, a rectangle edit, a temporary FastFile save and reopen, and an in-memory reversal. Multiplayer patch checks cover shared labels, simple expression text, minimap layers and popup layout. The counts separate unresolved direct text references from expressions without a static label. Passing these checks does not establish in-game fidelity.

The sampled `patch_mp.ff` main menu references external artwork. The companion `code_post_gfx_mp.ff` supplies `menu_button_selection_bar`, `gradient_fadein` and `mw2_popup_bg_fogstencil`. Only resolved materials are available to the preview. The static popup composite uses the stored strip rectangle to constrain oversized scrolling layers. The prestige samples suggest that window flag 0x100000 marks non-interactive decoration and 0x800000 marks wrapped text. The preview fits that text above the next action. Layout guides retain the original item rectangles. Named image files can supply missing layers.

### PS3 gameplay fields

**Weapons** displays the original and edited values, type, offset within the variant, definition or table, and absolute zone offset. Search by field, section, resolved name or offset. **Changed fields** limits the view to pending values. **Reset selected** restores one value. **Apply changes** checks every changed field against a fresh walk, edits a copy and reopens it before updating the working zone. **File → Save** and **Save As** stage and reopen the output. Cancel discards the dialog edits.

The editor accounts for every byte of both fixed roots. It exposes 19 variant values, up to 322 additional inline definition values, and the available inline damage multipliers, bounce coefficients and accuracy graph coordinates. A graph edit preserves the number of points. Unresolved definitions leave variant settings available. Links, indices, packed counts, padding, two PS3 tail bytes and unsupported encodings are read-only. Editing an inline definition or table can affect any variants sharing it.

The field order and enum labels use the [IW4x reference](https://github.com/iw4x/iw4x-client/blob/develop/src/Game/Structs.hpp#L5010-L5474) alongside PS3 reader and sample evidence. These names are inferred. The 47 sound slots retain their original pointer words. Inline alias labels omit the nested XString marker. The impact list uses the IW4 ordering, including shotgun explosion at 6 and projectile dud at 10.

Offline validation covered 15 weapon records across the two patch samples and so_defense_invasion. Eleven definitions were inline. Four variants used shared definitions. Changing and restoring 4,185 editable values reproduced the original decompressed bytes. Separate sample saves reopened at the declared end. These checks do not establish gameplay behavior.

The following 148 fields come from the original WeaponGameplay groups. Their big-endian values are checked against the parsed definition when the editor opens.

| Start | Words | Interpretation |
| --- | ---: | --- |
| +0x240 | 40 | Timing in milliseconds |
| +0x2E0 | 10 | Aim and movement |
| +0x330 | 38 | Bob, spread, idle and sway |
| +0x3D4 | 5 | Ammo |
| +0x3E8 | 7 | Explosion |
| +0x404 | 7 | Projectile motion |
| +0x438 | 3 | Stickiness, low ammo warning and ricochet |
| +0x474 | 3 | ADS pitch and crosshair |
| +0x480 | 17 | ADS recoil and spread |
| +0x4C4 | 16 | Hip recoil |
| +0x504 | 2 | AI distances |

All 1,628 raw values matched the corresponding zone bytes across 11 inline definitions, including both patch copies. Model 1887 had 850 at +0x26C (reload) and AT4 had 2500 at +0x404 (projectile speed). Byte agreement checks offsets. The field meanings still need runtime confirmation.

## MW2 PS3 coverage and limits

The registry covers 37 of 42 PS3 IDs. Standalone PhysCollmap, XModelSurfs, PixelShader, VertexShader, Menu and MapEnts reuse the nested readers. Synthetic zones check their boundaries with a following asset and exercise malformed inputs. None of the 12 sampled files contains these six as standalone bodies.
Four more layouts have synthetic coverage only. The 12 original FastFiles and three additional modified patches reached their declared payload ends. None exercises these four layouts. The [IW4 loader dispatch](https://github.com/Laupetin/OpenAssetTools/blob/dfe83f84e0526df6387dc5ee145f0ffb7dd306ae/src/ZoneLoading/Game/IW4/ContentLoaderIW4.cpp) and [IW4x structures](https://github.com/iw4x/iw4x-client/blob/develop/src/Game/Structs.hpp) serve as references for the following inferences.

- ColMapSp uses the same 0x100-byte collision root as ColMapMp and retains its SP pool type.
- GameMapSp uses a 56-byte root. The [path and track rules](https://github.com/Laupetin/OpenAssetTools/blob/dfe83f84e0526df6387dc5ee145f0ffb7dd306ae/src/ZoneCode/Game/IW4/XAssets/GameWorldSp.txt) describe nodes, links, visibility data, trees and vehicle tracks. Base nodes use runtime storage. The reader accepts inline arrays, limits tree depth and stops on embedded branch targets or unsupported glass layouts.
- Vehicle uses a 0x2D0-byte root with a 0xB4-byte physics definition at +0xA8. The [vehicle rules](https://github.com/Laupetin/OpenAssetTools/blob/dfe83f84e0526df6387dc5ee145f0ffb7dd306ae/src/ZoneCode/Game/IW4/XAssets/VehicleDef.txt) identify strings and trophy tags. PS3 sound fields are assumed to follow the weapon sound layout.
- SndDriverGlobals requires one inline nonempty name based on [IW4x](https://github.com/iw4x/iw4x-client/blob/develop/src/Game/Structs.hpp#L5476-L5479). OpenAssetTools omits this reader.

UiMap, AiType, MpType, Character and XModelAlias have enum values but no corresponding body dispatch in the reference loader. The PS3 reader stops on inline bodies for those IDs. A missing reader does not imply a zero-byte body.

Use `ffcli assets mp_rust.zone --mw2-ps3` or `ffcli zoneheader mp_rust.zone --mw2-ps3` when the game is known and detection reports Unknown. The switch applies to undetected non-PC zone files. The header report compares the body cursor to the exclusive payload end and checks trailing block padding independently. Block allocations and external dependencies remain unverified.

### PS3 color map previews

XModels and Graphics World share a preview resolver. Try embedded pixels first. The viewer checks the FastFile directory and descendants of its images and textures folders. **Texture folder…** replaces this search with the selected directory and its descendants. Reparse points are skipped. Duplicate PNG basenames or duplicate logical archive names are left unresolved. Match the image name without a leading comma to a unique PNG basename, ignoring case. For example, Rust can use me_metal_rusty02_col.png. Missing or ambiguous matches leave the surface untextured. The shared cache allows 32 megapixels of base levels with a maximum PNG side of 8192. The preview divides that budget among candidate base images on the first textured mesh and can retain smaller mip levels to cover more surfaces. No pixels are imported into the zone.

When the original FF table matches the complete zone walk, the folder may also contain expanded logical archives named imagefile1.raw through imagefile4.raw. These filenames are a tool convention. Each file starts at logical byte zero for its archive ID. The viewer tries embedded data, expanded blocks and then named PNGs. The stream preview assumes each resolution contribution begins with its largest mip. It decodes a 2D BC1, BC2 or BC3 mip up to 512 pixels per side, using the PS3 remap and regenerating smaller preview mips. Wrong archive content of sufficient size cannot be detected from the table. No corresponding retail archive was available to verify packing or compression. Generated expanded bytes exercised the logical offsets in both map previews.

Boneyard supplied color names for 3,559 world surfaces and Rust for 1,364. Both maps require external pixels. With two generated PNGs named for common world and prop images per map, the preview mapped 875 ranges in Boneyard and 1,027 in Rust. This checks the lookup and drawing path without validating original retail textures or shader blending.

### Block 4 and shared assets

The script pointer array starts at offset zero in LARGE. Each slot takes four bytes. Append the actual inline string bytes including NULs, then align the memory cursor to four bytes. The file cursor stays put. This places the pool at 0x18B4 on Rust and 0x2DD4 on Boneyard. Each eight-byte record has a type at +0 and an asset header cell at +4. The entire pool must fit in block 4. Insert markers in the prefix disable this mapping.

After removing the stored +1 bias, a known asset alias must target exactly the header cell of an already loaded slot of the expected type. The reader keeps the raw pointer and records the target slot in `PoolIndex`. All 1,119 top-level material technique-set aliases in the 12 samples met these checks. The [IW4x material serializer](https://github.com/iw4x/iw4x-client/blob/main/src/Components/Modules/AssetInterfaces/IMaterial.cpp) also treats technique sets and images as asset dependencies. The PS3 block numbers and offsets come from the console samples and [PS3 loader notes](MW2_PS3_EBOOT_Zone_Load_Model.md).

#### Typed LARGE replay

`LargeAllocationWalk` starts after the aligned asset pool. The supported patch layout includes technique sets, menu lists and definitions, weapons, string tables, structured data, localized strings and raw files. The walk records typed inline reads in resolver order. TEMP asset roots consume file bytes only. LARGE strings pack bytewise, 16-bit arrays align to two, other supported records and sound wrappers align to four, and insert markers reserve a separate aligned cell. Immediate children of pointer arrays are counted once. These are sample-derived rules.

Direct pointers require an allocation start with compatible type and, for weapon numeric arrays, matching element count. Alias pointers require an earlier typed asset cell or insert cell. A queued marker records when the loader reaches a reference after preceding children. The reader preserves raw values, never assigns shared data an inline file span and leaves shared weapon definitions read-only through their variants. An incomplete file walk, unsupported child layout, discontinuous span or mismatched LARGE end disables the full replay. Size agreement alone cannot establish retail behavior.

Both tested multiplayer patches resolve 779 of 779 tracked asset aliases. The original resolves 42,059 direct references and the modified copy 40,469. These counts cover selected pointer types. The editor and CLI report replay counts separately from asset pool coverage.

Mixed zones can supply a contiguous prefix of typed allocations before an unsupported root. The reader requires a complete file walk, continuous serialized spans, an in-bounds memory cursor and exact matches to earlier string starts for the prefix's recorded shared strings. Later references can target these known allocations. No allocation after the boundary is established by this replay. A separate leading-table check can still recover the initial map tables when the wider replay fails.

For mixed PS3 zones the following additional checks come from the sampled files.

- `SoundAllocations` checks at least two inline list names per run. Every alias in each such list must point to the calculated LARGE name start. The 100-byte rows align to four. Offsets +20 and +80 supply file and curve alias cells. Speaker maps are direct 408-byte allocations, followed by their name if inline. Loaded sound insert cells and seek arrays align to four. Audio bytes use PHYSICAL. Shared fields retain their packed addresses. Sound coverage describes metadata only and does not verify an external archive.
- A run starting at the end of the verified prefix can extend it through following leaderboard columns and curve names. Elsewhere a run establishes a separate range. The reader can replay supported sections between independently known boundaries only when both the serialized and LARGE cursors match. The three sampled Spec Ops model sections match when LARGE position, attribute and index streams align to 16 and surface rows to four. Rigid PHYSICAL streams are excluded. Effect element rows occupy 252 bytes before their children. Material constant arrays and collision-tree node arrays also align to 16. Animation arrays align by element width. An empty inline delta consumes three aligned pointer words. Nonempty delta tracks prevent interval replay. Any unchecked interval prevents whole-block coverage.
- A packed pool reference consumes no inline body. In `code_post_gfx_mp` the sound-driver globals slot remains unresolved, while the following assets replay through the declared end. The reader accounts for physics geometry, brush sides, effect visuals, leaderboard columns and impact rows before their children. The packed globals pointer supplies no allocation or editable offset.
- A contiguous suffix of schemas, tables and raw files can be measured from its first four-aligned array through the declared end. The complete file walk must match its serialized spans. At least two distinct packed cell targets must agree with earlier inline cell starts and stored hashes. A conflicting in-range cell rejects the suffix. Hashes never supply text. References outside the measured range need a separate provider.

The following rules are derived from the PS3 samples. Shader literal float4 arrays align to 16 bytes in LARGE. Shader programs and material load bits occupy TEMP. The 24-byte font glyph rows occupy LARGE, while embedded image data uses PHYSICAL or RUNTIME. The 36-byte add-on entity root includes immediately read children in the reader's serialized span. Count the name and entity text once and align the following trigger arrays to four bytes in memory. These rules reproduce all 596 shared localized values in the common file and four across the Spec Ops files. Shared values remain read-only.

See the [PS3 coverage audit](MW2_PS3_Asset_Coverage.md) for per-type counts, boundaries and limitations.

The two multiplayer maps replay through the world, glass, collision and entity sections between independently measured boundaries. The file cursor and LARGE cursor must both match. The samples require 16-byte alignment for world tree nodes and cells and 128-byte alignment for collision brushes and bounds. Each material row is eight bytes and each placement is 44 bytes with the model cell at +28. When available, the independently inferred table origins must agree with replay. Successful links supersede the preview indexes. These alignments are sample-derived.

| Map | Resolved surface materials | Resolved static models | Shared LARGE buffers |
| --- | ---: | ---: | ---: |
| Rust | 5,332 | 3,356 | 467 |
| Boneyard | 5,891 | 5,507 | 963 |

Material texture, constant and state tables require the exact allocation start, element type and declared count. Technique slots can use earlier queued definitions in the same set. The 28-byte PS3 vertex declaration uses the shared route reader with space for 13 source/destination pairs. Code constants, material hashes, samplers and literals use the shared shader argument representation.

### PHYSICAL allocations and XModel previews

The PS3 reader advances block 1 separately from the file cursor. Alignment affects only the block. These rules are inferred from sample layouts.

| Inline payload | Memory alignment | Length |
| --- | ---: | --- |
| Ordinary image pixels | 128 | Image resource size |
| World layer data | 128 | Byte count at GfxWorld +0x88 |
| Loaded sound data | 64 | Byte count at +4, excluding the seek table |
| Rigid XSurface attributes | 16 | 16 bytes per vertex |
| Rigid XSurface positions and indices with flag byte 0x10 at +2 | 16 each | 16 bytes per vertex and 6 per triangle |

Three 0x10 surfaces in the Defense Invasion weapon account for the last 48,256 bytes including changes to subsequent alignment. This is the only example of that variant in the sample set. The computed block size matches the header in all 12 files. The image-only estimate remains available separately. Only bind a shared attribute pointer to the exact start of an earlier block-1 attribute array with matching vertex count after both the payload end and PHYSICAL size match. All 350 sampled block-1 attribute references passed. Block-4 position, attribute and index offsets use the separate preview inference described below.

### PS3 images and streaming metadata

`Iw4ZoneReadResult.Images` contains image roots in loader order, including those embedded in materials and worlds. The reader records each material use only after its image pointer resolves. The Images tab lists the material name when available, the material offset and the texture semantic. It preserves comma-prefixed references and displays the root offset when the name pointer remains unresolved.

The following interpretation comes from the 12 local PS3 FastFiles. All multibyte header fields are big-endian.

| GfxImage offset | Field |
| --- | --- |
| +0x00 to +0x03 | GCM format, mip count, dimension and cubemap flag |
| +0x04 | Channel remap in the low 24 bits |
| +0x08 to +0x0D | Width, height and depth as three 16-bit values |
| +0x10 | Pitch |
| +0x18 | Map type. Observed 3 for 2D and 5 for cubemaps |
| +0x19 | Texture semantic. Observed 2 for color, 5 for normal and 8 for specular |
| +0x1A | Inferred category. Observed 1 on generated images, 2 on lightmaps and 3 on ordinary textures |
| +0x1B | Reserved or unknown. Zero in the samples |
| +0x1C | Inline resource size |
| +0x27 | Observed storage flag. Inline data uses zero. Streamed examples use 1 or 2. |
| +0x28 | Load definition pointer |
| +0x2C to +0x4B | Four eight-byte streaming entries |
| +0x4C | Name pointer |

An inline image requires a complete pixel range of the declared size. Pack the mip levels of each face together, then round that face up to 128 bytes. A cubemap has six such faces. The decoder supports the observed B8, G8B8, A8R8G8B8, D8R8G8B8, DXT1, DXT3 and DXT5 layouts. The extra IW4 channel remaps are inferred from the GCM fields. In-game shader output remains unverified.

For a streamed image with a null load definition, each nonempty entry gives a 16-bit width and height followed by a 32-bit packed word. Its upper six bits give the mip count and its lower 26 bits give the full byte count at that resolution. Check the byte count against the same per-face calculation. The largest validated entry supplies the dimensions shown in the list. The editor displays the levels on double-click. These entries provide no local pixel offsets. With the original FF, the reader checks the [external ranges](MW2_PS3_FastFile_Format.md#image-stream-table) against every slot before attaching any. All 7,318 active slots agreed across six files.

| Offline observation | Count |
| --- | ---: |
| Image roots | 2,781 |
| Inline previews | 124 |
| Decoded face and mip combinations | 1,033 |
| Streamed images | 2,627 |
| Validated resolution entries | 7,318 |
| Named references without pixels | 30 |
| Confirmed material uses linked to an image | 2,759 |
| Inferred material uses linked to an image | 710 |

These counts include embedded objects and repeated uses across files. They do not change the XAsset pool count. Inline previews share the PS3 pixel decoder with WaW and are read-only. PNG export is available for the selected face and mip.

#### Shared image references

Each 12-byte material texture entry has a pointer at +8. The PS3 reader tests whether unresolved LARGE aliases address earlier inline image cells. Within one table the distance is exact. The lower bound between tables includes the array, inline names, 32-byte constants and 8-byte state entries. Image names follow the entire array. Water uses a different union member and is excluded. Texture semantics alone cannot establish identity.

All 1,843 confirmed material uses with a nonzero image semantic agreed with the byte at +0x19. The reader excludes incompatible nonzero candidates only for an address used consistently as color, normal or specular. Zero is common on default images and comma-prefixed references. Mixed uses stay unconstrained. The Images tab shows the role from the image header independently of the material use list. Neither the track nor an sRGB flag has been established from these bytes.

The reader retains possible gaps for image definitions outside these tables. When multiple definitions share the same lower bound, distinct image addresses must still follow the serialized definition order. One untracked definition cannot supply multiple distinct pointer cells. Repeated uses of the same address share a single candidate set. Plain inline pool entries already have known alias cells and do not introduce another candidate. Insert markers require separate allocation handling. A conflicting chain leaves the links unresolved. Inferred uses are labeled in the editor and CLI and preserve the original pointer and confirmed pool counts.

Offline checks yielded 1,951 inferred image uses in Boneyard and 1,081 in Rust. Across the two maps, 532 model slots have inferred color maps including repeated uses. These figures describe references, not additional image payloads.

### XModel material previews

The sampled attribute stream uses two big-endian half floats at +4 and +6 of each 16-byte record. In the earlier preview audit, all 3,397 drawable surface occurrences yielded finite coordinates, including 503 with inferred attribute or LOD providers. The UV checker is a generated test pattern. Missing or nonfinite UVs leave the geometry visible.

For surface i, use the owning model's material handle at LOD SurfIndex + i even when another model supplies the geometry. Prefer a unique colorMap slot (name hash 0xA0AB1041). Otherwise accept a single color semantic without a numeric suffix. The preview uses the base layer only. The sample set yielded one drawable surface with a local color map (fx10). Rust and Boneyard have external textures. Unresolved material aliases stay untextured.

#### Shared material handles in LARGE

Complete replay uses the recorded material cells. The following spacing checks apply only to the preview fallback for incomplete replay.

Surface groups, physics assets and vertex and pixel shaders can bind to an earlier pool header of the expected type. A bound surface group must match the LOD count and contributes no second allocation. For inference the LARGE lower bound includes inline skeleton data, LOD names, blend records, rigid lists, trees, collision surfaces and bone metadata. A shared array contributes no inline bytes. Word arrays round the lower bound up to four. This is a spacing constraint, not an exact allocation trace.

Each inline XModel material array reserves four bytes per slot before the LOD allocations. The reader tests the hypothesis that a shared handle names an earlier inline slot, possibly within this same array. It orders typed LARGE targets by decoded address and checks both directions against the geometry and array allocation order. Two slots in one array must have the exact serialized spacing. Material definitions outside model arrays leave a gap where other providers could exist. A gap can keep a handle ambiguous but can never provide a preview.

When both world table origins can be inferred, the material and image passes reserve the eight-byte material rows and 44-byte placement rows in loader order. Their known addresses separate earlier providers from later ones. If either origin remains ambiguous, both boundaries are omitted.

The material pass uses the extra texture-table constraints when the image pass succeeds. It requires a complete walk and matching PHYSICAL size. It publishes only unique candidates with consistent array bases, preserving raw pointers and confirmed alias counts. If the geometry pass found multiple possible LOD providers, a successful material pass can select a unique provider from that same set. A failed or ambiguous chain leaves the group unresolved. This recovered one LOD for Rust's orange lightstick and three additional Boneyard LODs. The editor labels inferred materials in the surface list and shows the original pointer and candidate definition offset in the tooltip. The CLI counts slots across LODs separately from distinct material definitions.

| Sample | Named material slots across LODs | Slots with a color name |
| --- | ---: | ---: |
| Boneyard | 2,283 / 2,283 | 2,247 |
| Rust | 1,037 / 1,037 | 1,014 |
| Three Special Ops files | 162 / 162 | 0 |
| code_post_gfx_mp | 1 / 1 | 1 |

A named link can still require an external material or image.

### Shared XModel geometry in LARGE

The reader uses only typed fields of supported XSurface records and XModel LODs. A position reference at +24 or skinned attribute reference at +36 needs an earlier stream with the same vertex count. An index reference at +8 also needs the same triangle count. These buffers were 16-byte aligned in the samples. For a whole LOD, the candidate must have an insert marker, a four-byte alias cell and a matching surface count.

Replay stages each typed stream and publishes shared offsets only after the interval checks succeed. A packed reference requires an exact earlier address, stream type and matching dimensions. Inline and shared offsets stay separate. A named external surface group with zero local surfaces supplies no geometry.

When replay is incomplete, `LargeSurfaceBuffers` records a lower bound on allocation distance from known cells, surface roots and inline streams. It orders references by decoded block address, then checks possible providers in both directions. A candidate must leave enough room for intervening allocations. Multiple references to the same address must agree on the layout. Both the serialized walk and the PHYSICAL estimate must match the header before inference runs. An inconsistent chain disables inference for that zone. Ambiguous addresses stay unresolved.

This identifies a unique provider under the observed ordering and alignment assumptions. It does not reconstruct every allocation or establish a safe target for edits. Original file offsets and pointers stay intact. The CLI reports inferred buffers and groups separately. The viewer marks inferred geometry in the selectors and counts. Some vertices extend beyond the stored model bounds in both local and inferred groups, so these bounds alone cannot establish a match.

The XModels tab lists standalone and nested models. Each preview uses three big-endian floats per 16-byte position record and three local big-endian 16-bit indices per triangle. Joining surfaces rebases indices by the preceding vertex count. The viewer reports drawn surfaces versus the declared count for each LOD. Missing vertex or index buffers exclude the affected surface. This is static geometry with optional local color maps and a UV checker. Skinning and export are unavailable.

| Input | Models with drawable geometry | Drawable surfaces across LODs |
| --- | ---: | ---: |
| code_post_gfx_mp | 1 / 1 | 1 / 1 |
| mp_boneyard | 446 / 450 | 2,275 / 2,283 |
| mp_rust | 122 / 126 | 1,029 / 1,037 |
| so_assault_oilrig | 1 / 2 | 29 / 45 |
| so_defense_invasion | 3 / 4 | 39 / 67 |
| so_forest_contingency | 1 / 2 | 28 / 50 |
| Total | 574 / 585 | 3,401 / 3,483 |

Counts include repeated uses of shared LODs. The two maps together contain 2,992 distinct decoded surface records with geometry and attributes. Missing LOD bodies are excluded from the drawable count.

### MW2 PS3 Map Editor tools

**Spawns** lists entities with a valid origin and an `mp_` class containing a separate `spawn` token, plus `info_player_start`. **Entities** includes every class with an origin. Filter by class in Properties, pick a marker on the map or select a row to center on its position. **Open in Entities** selects the same record in the browser. Enter first person from a selected marker to explore that location.

**Player clips** uses the shared clip inspector. **Player only** checks for contents bit `0x10000` alone after excluding `0x08000000`. **All player clips** includes combined contents. These are brush counts, including ladders and other surfaces with the flag. They do not count distinct invisible walls. Search by brush number or material and double-click a row to focus. **Brush bounds** includes all brushes. **Collision mesh** blends the material-colored collision triangles over the scene.

The reader uses the six big-endian axial material indices at +12 of each 36-byte brush and resolves shared material names through LARGE. It reads contents from the separate four-byte array following the bounds. The outlines are axis-aligned bounds, so bevelled brushes may occupy less space. **Let players pass** toggles only the player bit. All six axial face materials must confirm the authored mask, including when restoring a disabled clip. Resize handles are available for player-only boxes with no additional sides. The new bounds must remain inside the loaded box. The first-person walk preview uses staged flags and any eligible bounds changes.

**Edit props** uses the shared selection, drag, rotation and scale tools. The picker preserves each static draw index across LOD changes. The writer updates the 44-byte placement, paired 36-byte instance bounds and reference point, and a uniquely matched 76-byte collision instance when present. Ambiguous collision matches are blocked. Moving keeps the original packed axes. Rotation conservatively encloses the transformed old box and can increase its size. Keep edits local because this does not rebuild spatial trees, lighting, visibility or script references. Initial dynamic models are display-only.

**Move entity** and marker dragging change stored origins using the shared fixed-size entity text editor. **Entity links** draws directed connections from `target` to matching `targetname` values with known positions. **Follow target** is available for one positioned destination. These links describe scripted entities. The sampled multiplayer Game World contains glass data and provides no verified AI path nodes or editable AI route table.

**Review changes** lists staged MW2 map edits and supports individual reverts. **Save** and **Save As** apply them to a copy, reparse the zone and verify asset ranges, clip states and static collision pairing. This path requires one matching multiplayer collision and graphics world and complete LARGE replay. The staged FastFile must decompress to the prepared bytes.

| Map | Spawns | Player only | All player clips | Resizable boxes | Entity links |
| --- | ---: | ---: | ---: | ---: | ---: |
| Boneyard | 316 | 77 | 2,079 | 44 | 83 |
| Rust | 213 | 4 | 339 | 3 | 66 |

Run `./tools/Test-Iw4MapEditor.ps1 -Path ./mp_boneyard.ff,./mp_rust.ff` after a Release build to check editor controls, reversible flag changes and a combined spawn, clip and prop save on temporary copies. The checks are offline.

### PS3 graphics world preview

The rendering and lighting counts below were measured before complete map replay. For the current link and buffer counts see [typed LARGE replay](#typed-large-replay). A resolved model link does not guarantee a drawable LOD.

Open **Graphics World** and double-click the map, or select it and press Enter. The read-only viewer offers the world, world with props, or props alone. Selecting one material filters world surfaces. A named material can be shared by multiple surfaces. Inferred links are labeled. The default view omits the sky enclosure. Turn off **Focus props** to fit the distant scenery too. This focus uses the spread of prop origins as a camera heuristic, not game bounds.

The following fields are inferred from Rust and Boneyard. Offsets in the first column are relative to the GfxMap root. The tables themselves are inline children.

| Pointer | Layout |
| --- | --- |
| +0x21C | Surface order, a big-endian 16-bit index per surface. Sky indices address this array first. |
| +0x220 | 36-byte instance records with apparent bounds center, half-size and a third point of uncertain purpose. |
| +0x224 | 28-byte surface records. Group base vertex at +4, first vertex within group at +8, vertex and triangle counts at +12 and +14, first index at +16 and material pointer at +20. |
| +0x22C | 44-byte placements. Origin at +0, three packed directions at +12/16/20, scale at +24 and model pointer at +28. |

All 747,321 stored 16-bit indices fall in their respective group-relative surface ranges. Add the group base exactly once. Each position occupies the first three big-endian floats in a 16-byte record. Both surface order tables contain each surface exactly once. The sky slots 2,830 and 2,743 select surfaces 5,704 and 5,229 in Boneyard and Rust respectively.

The placement basis uses the same signed 11/11/10-bit directions as WaW PS3. All 8,863 bases passed the unit-length and handedness checks. The viewer applies scale, rotation and translation to the selected LOD. Automatic selection starts at the finest level and steps down across visible placements until props fit within 300,000 triangles and 450,000 vertices or all levels have been tried. Counts include repeated instances and initial dynamic models when shown. High detail prefers the first complete drawable LOD and falls back to the first partial one. It skips missing models and invalid transforms. Some transformed model centers differ from the instance bounds, so the third instance point and exact placement fidelity remain unverified. Prop counts include partial LODs. An inferred prop uses an inferred placement link or inferred geometry.

| Map | Non-sky triangles | Props drawn | Inferred props | Total triangles with props |
| --- | ---: | ---: | ---: | ---: |
| Boneyard | 120,550 | 5,502 / 5,507 | 5,312 | 658,366 |
| Rust | 128,535 | 3,356 / 3,356 | 3,293 | 332,659 |

The display mesh uses the full collision transform only when the model reference, unique origin, orientation and scale agree with the graphics placement. This refines 3,703 Boneyard and 2,251 Rust placements. Dynamic models use their initial quaternion and origin. Five static placements and one dynamic placement remain unresolved on Boneyard.

#### Complete scene

The shared **Map Editor → Scene** workspace opens a single MW2 graphics world. Double-clicking its Graphics World row opens the same scene. **Complete map** draws the world, static placements and initial dynamic models in one pass. UVs, material ranges and grid lighting follow the appended vertices and triangles. The collision LOD remains a separate diagnostic layer. Filtering by reflection probe omits dynamic objects because the reader has no probe assignment for them. Focus map uses multiplayer spawn extents when available and falls back to placement density. It changes the camera framing only.

| Map | Static placements | Initial dynamic models | Automatic triangles | High detail triangles |
| --- | ---: | ---: | ---: | ---: |
| Boneyard | 5,502 / 5,507 | 272 / 273 | 676,108 | 2,781,000 |
| Rust | 3,356 / 3,356 | 0 / 0 | 332,659 | 856,345 |

The viewer skips missing geometry. It caps expansion at four million positions and four million triangles. It does not simulate runtime visibility, animation or destruction.

**Missing external textures** lists distinct missing base color images with validated stream levels for the current selection. Their pixels live in separate archives. If other named images are also missing, **Missing textures** separates external references from images with unconfirmed storage. Copy these names to match PNGs in **Texture folder…**. Anonymous images and unresolved material slots have no usable filename and are excluded. With automatic detail and matching synthetic PNGs, Rust mapped 8,744 of 8,943 ranges from 100 names and Boneyard mapped 12,363 of 13,357 from 327 names. This checks preview binding only. Retail pixel content and layered blending remain unverified.

**Surface detail** enables a preview of up to four additional color maps on world surfaces. Their hashes in layer order are 0xB60D1850, 0xB60D1853, 0xB60D1852 and 0xB60D1855. The preview reads consecutive big-endian UV pairs starting at +28 within a validated vertex group. It uses vertex bytes 1, 2, 3 and 0 as approximate weights. UV pairs must be finite and fit the stride. The viewer draws overlays in order with their own UVs and the base lightmap. This is an inference from material slots and varying vertex channels. Packed tangents and the exact blend equations remain unverified.

The shared Direct3D renderer uses base normal and specular slots with hashes 0x59D30D0F and 0x34ECCCB3 and matching semantics. The preview assumes red and green normal components and specular alpha for gloss. It selects the surface or placement cubemap for reflections, falling back to the sky when available. The technique fragments `_t0c0`, `_r0c0` and `_b0c0` suggest cutout, opaque and blended passes. The preview also treats the `_atest` suffix as a cutout. Textured blended surfaces use diffuse alpha. Glass and water additionally require matching material names and use estimated opacity. Retail shader equivalence, sorting of overlapping transparent objects and water motion remain unverified.

**Lights** reuses the WaW light picker and read-only overlay. Common World shows individual records with their file offsets. Within a 68-byte primary light, +1 and +2 appear to be the shadow flag and exponent. The origin is at +28, radius at +40, outer and inner cone cosines at +44 and +48 and the apparent expanded cosine, rotation and translation limits at +52, +56 and +60. The definition name pointer is at +64. The 16-byte LightDef contains a name, attenuation image pointer, sampler byte at +8 and signed lookup start at +12.

In both maps the inferred address of the first inline definition string equals the end of the aligned map name plus 68 bytes per light. The preview requires a matching Common World and Graphics World, a unique matching LightDef pointer and a repeated pointer in a later light. Four Boneyard and two Rust references match `light_point_linear`. The reader binds these pointers when the contiguous LARGE prefix also ends at the Common World name address and the FX and graphics world paths agree. A match without a verified prefix remains a preview inference. Both definitions reference `,falloff_linear`. A matching image is embedded in `code_post_gfx_mp.ff`. No cross-file binding is assumed.

**Shadows** uses the type-1 sun from a single matching Common World with the same primary light count. Its 68-byte records have color at +4 and direction at +16. The 12-byte shadow records at world +0x1CC contain counts and lists of surface and static placement indices. Both sampled sun lists contain only models, with 3,968 entries in Boneyard and 570 in Rust. The shared depth pass supplements baked lighting.

**Complete map** also draws intact glass when a unique FX Map and Graphics World share the same name pointer and the selection has no material or probe filter. On Boneyard, 576 pieces each have a 52-byte state and four geometry entries. The inferred fields are quaternion at +0, position at +16, bounding radius at +28, texture origin at +32, twice the area at +44, definition at +48 and corner count at +49. Each geometry entry contains two big-endian signed shorts in units of 1/32. The preview checks clockwise convexity, area, radius and pose before placing the pane. Unsupported geometry layouts retain their original byte ranges. Four definitions reference a matching triplet of preset and material slots in the first definition. The reader verifies these links if the aligned end of the Common World data puts the triplet at offsets +24, +28 and +32 of the first glass definition. Otherwise they remain inferred. The UV axes at definition +4 and the half-thickness at +0 are inferred. **Scene details → Glass** lists the panes. The viewer does not simulate breakage.

**Scene details** shows selected material channels and placement coverage alongside map-wide visibility data. The reader keeps 20-byte planes, 40-byte tree records with model lists, 40-byte cells, probe indices and 60-byte portals with vertex polygons. Boneyard has four cells and 26 directed portals. Rust has one cell and no portals. The inferred BSP layout uses a 16-bit plane selector followed by a relative back-child word offset. Zero and one-based cell IDs terminate branches. A complete traversal covers 5,116 words on Boneyard and 1,978 on Rust. Inconsistent trees retain raw words. This inspection does not enable runtime visibility culling.

**Lit color maps** uses baked lightmaps and prop lighting with local or expanded texture sources. **Preview colors** supplies flat colors based on material names where pixels are missing. The texture counter excludes these estimates. The sampled skies are single-level 1024-square BC1 cubemaps. The decoder accepts one complete six-face contribution, including per-face 128-byte alignment. Both retail skies require external data. When no sky pixels are available, Preview colors can draw a first-person gradient based on a repeated upward texel in at least three local reflection probes. Turn off Preview colors to suppress both estimates.

**First person** requires Direct3D 11. Select a marker or start at a player spawn. The camera uses the WaW Z-up controls. Click to capture the mouse, move with WASD, use Q/E for altitude in Fly and Shift for speed. Escape releases capture and then exits. A single collision map with the same shared name pointer enables Walk and navigation between the entity browser and scene. Walk includes terrain, brushes and matched static model collision. The 36-byte brush records have a side count at +0 and a LARGE pointer at +4. For nonzero counts, require a verified 8-byte side array and a shared Graphics World plane array matching the collision header at +12. Each side must point to an aligned 20-byte plane with a unit normal and finite distance. Unresolved brushes are skipped. The contents words follow the 24-byte bounds array.

The editor uses the paired collision LOD and each corresponding surface's contents at +28, applying pending transforms. It approximates the player with the shared WaW footprint and does not simulate dynamic objects or separate movable brush entities. Offline probes starting 60 units above each raw spawn landed at 315/316 positions in Boneyard and 210/213 in Rust. These checks measure preview behavior only.

#### PS3 world layers and baked lighting

The layer stream at root +0x8C has the byte count at +0x88. Each 28-byte surface names its layer byte offset at +0, lightmap slot at +24 and apparent reflection probe index at +25. Group by base vertex and layer offset before applying any material filter. The next group or stream end bounds both ranges. Require an exact vertex span and integral four-byte-aligned stride of at least 28 bytes. All 380 Boneyard and 177 Rust groups passed, with sampled strides from 28 to 60 bytes.

The shared PS3 reader takes big-endian float pairs at +4 for material UVs and +12 for lightmap UVs. The checker uses material UVs. Lightmap slot 31 means no atlas. Missing pairs, out-of-range coordinates and unsupported layouts fall back to shaded geometry.

Root +0x64 holds two image pointers per lightmap. The preview uses WaW's approximate combination of the two stacked RGB planes from the secondary image after checking the primary and secondary layout. Boneyard rendered 5,777 lightmapped surfaces from one pair and Rust rendered 5,330 from three pairs. These counts exclude the sky. Appended props receive no world lightmap. Exact retail lighting and the primary channel contribution remain unverified.

#### Reflection probes and static prop lighting

The probe count at +0x50 covers both the image pointer table at +0x54 and the array of 12-byte origins at +0x58. The viewer pairs these arrays by slot. It uses the stored indices at surface +25 and placement +36 to filter geometry. Probe zero is a valid slot. Select a probe and choose **Cubemap** to inspect its faces and mip levels in the shared image viewer. The filter selects geometry independently of the reflection preview.

The light grid uses the WaW PS3 sampler. Bounds start at +0xAC and +0xB2, followed by the row and column axes at +0xB8 and +0xBC. The row table at +0xC0 holds 16-bit offsets in four-byte units. The count and pointer pairs at +0xC4, +0xCC and +0xD4 describe run bytes, four-byte entries and 168-byte palette records. Offline checks of both maps accounted for every entry from the row runs and found no out-of-range palette indices.

In **Baked lighting** mode the preview samples the grid at each drawable placement origin and shades transformed triangles from the six directional colors. This is an approximation. Missing samples keep the ordinary geometry shading. Surface lightmaps remain separate. The lighting meaning of the placement bytes at +38 through +43 is unconfirmed.

| Map | Cubemaps | Grid entries | Palette records | Props with a sample |
| --- | ---: | ---: | ---: | ---: |
| Boneyard | 8 | 56,934 | 44,095 | 5,258 / 5,502 |
| Rust | 9 | 147,253 | 65,536 | 3,258 / 3,356 |

### Sample results

The following observations come from offline PS3 sample walks. They have not been confirmed against the executable. A matching end establishes aggregate byte consumption. Individual fields, shared references and editability require separate evidence.

| Input | Walk result |
| --- | --- |
| Original and modified patch_mp | 431 and 428 slots, both at the declared end |
| Checkpoint, Estate, Favela and Invasion load files | 5 slots each, all at the declared end |
| code_post_gfx_mp | 6,750 slots at the declared end, including one non-inline sound driver slot |
| Spec Ops Oilrig, Defense Invasion and Forest Contingency | 2,933, 464 and 406 slots at the declared end |
| mp_rust | 819 bodies at the declared end (0x43903F7), including 6 raw files |
| mp_boneyard | 1,164 bodies at the declared end (0x41D1FC3), including 15 raw files |

### Inferred PS3 layouts

- **XModel** has a 0x120-byte root. Resolve the skeleton and base pose, then the material handles and their children before the four LOD pointers. Each inline XModelSurfs has a 36-byte root and an optional array of 84-byte surface records. A comma-prefixed name can reference another zone. Preserve the marker. The PS3 collision record is 36 bytes. Bone bounds take 28 bytes per bone. The word at +0x110 points to one 16-bit value per surface in the sampled models. Its semantics remain uncertain.
- **XSurface** stores four blend counts for one through four influences. Their 16-bit stream widths are 1, 3, 5 and 7. The two vertex streams each use 16 bytes per vertex. Shared buffers consume no file bytes. Rigid lists have 12-byte entries with optional trees containing a 40-byte header, 16-byte nodes and 2-byte leaves. Each inline triangle has three 16-bit indices checked against the surface vertex count.
- **Physics** uses 44-byte presets and 72-byte collision map roots with 68-byte geometry entries. Inline brushes can include side records, edges and 20-byte planes.
- **XAnim** has an 88-byte root. Frame count is at +0x0E, flags at +0x10, bone count at +0x1C and notification count at +0x1D. Bone IDs precede the eight-byte notifications. See the packed track and delta limits below.
- **Fx** stores 252-byte element definitions. Each inline sample array has one more sample than intervals. A single non-decal visual uses the union word directly. Resolve its dependencies before the next element. The code_post_gfx_mp impact table consumes 525 effect slots, consistent with 15 rows of 35 slots.
- **ComMap** uses a 16-byte root and 68-byte primary light records. LightDef uses a 16-byte root and can own an image. **FxMap** has a 116-byte root. Boneyard has five 44-byte glass definitions and 576 initial pieces. Read all definitions before dependencies, then two bytes per piece, 52 bytes per initial state and four bytes per geometry entry. Runtime allocations add no serialized bytes.
- **GfxMap** has a 0x288-byte root. The surface count agrees at +0x10 and +0x1D8. Vertex and index counts are at +0x78 and +0x98. Follow names, skies, visibility trees, cells, lighting, geometry, light grid, brush models, materials, shadows and draw tables in that order. Check each 28-byte surface against the vertex and index counts. Static model placements have a 44-byte stride with the model pointer at +28.
- **ColMapMp** has a 0x100-byte root. The brush index array precedes the leaf brush nodes. Inline triangles reference 12-byte vertices by 16-bit index. Read the static nodes before following the MapEnts pointer at +0x9C. The 44-byte MapEnts root gives the text length including its final NUL, followed by trigger arrays and 20-byte stages with optional names. Dynamic entity records have a 92-byte stride.
- **GameMapMp** has an eight-byte root with a name and an optional glass pointer. The sampled inline glass data has a 128-byte root followed by 12-byte pieces.

| Map | GfxMap range (exclusive end) | Surfaces | Collision triangles | Entity text bytes excluding NUL |
| --- | --- | ---: | ---: | ---: |
| Rust | 0x349777 to 0x35FF098 | 5,332 | 68,408 | 42,409 |
| Boneyard | 0x792A1D to 0x2D1863B | 5,891 | 32,148 | 131,853 |

These readers retain counts and selected file offsets. They skip bounded arrays where only the serialized stride is known. Matching the next record and the payload end does not verify rendering, runtime allocations, shared pointer targets or save safety.

### PS3 collision preview

The read-only Collision Maps (MP) view shares the WaW collision renderer. In the two sampled MW2 maps, the 0x100-byte root has 12-byte material records at the array described by +0x18. Each contains a name pointer and two flag words. Inline names follow the array. The viewer shows unresolved references by pointer and keeps the material index available for filtering.

The 32-byte AABB records (+0x7C array) store a material index at +12 and child count at +14. With zero children, the word at +28 indexes a 12-byte partition (+0x74 array). Its first byte gives the triangle count and the word at +4 gives the first triangle. WaW uses a 20-byte partition with the same two fields. Out-of-range or conflicting assignments stay unassigned.

The +0x94 array follows the 36-byte brushes and holds a center and half-size as two big-endian float triples per brush. The overlay shows axis-aligned bounds only. These interpretations are based on the files. Boneyard yielded 6,384 valid boxes and 53 distinct material indices across 32,148 triangles. Rust yielded 2,668 boxes and 33 indices across 68,408 triangles. Every triangle in both maps received an assignment. Static model counts come from +0x10. The Static bounds toggle uses the 76-byte records from this array. Each has a model pointer at +0, origin at +4, center at +52 and half-size at +64. The preview shows 3,712 boxes on Boneyard and 2,315 on Rust.

### PS3 map entities and triggers

The collision root at +0x9C can own a 44-byte MapEnts header. The +4 inline pointer and +8 length include the final NUL in the stored text range. The read-only Entities browser excludes that terminator, preserves zone offsets and uses the shared Latin-1 parser.

The next three count/pointer pairs begin at +12, +20 and +28. Each 8-byte trigger has a contents word, a 16-bit hull count and a first hull index. Each 32-byte hull contains a center, half-size, contents word and a 16-bit slab count and first index. Each 20-byte slab appears to contain a direction, midpoint and half-size. Nonempty ranges must fit the declared tables. The stage pointer at +36 and byte count at +40 describe 20-byte records followed by inline names. The stage fields at +4, +16 and +18 appear to be an origin, trigger index and sun index. These interpretations are sample-based.

| Map | Entities | Trigger references | Hulls | Slabs | Stages |
| --- | ---: | ---: | ---: | ---: | ---: |
| Boneyard | 705 | 20 | 20 | 20 | 1 |
| Rust | 351 | 26 | 30 | 13 | 10 |

All sampled model values of the form `?N` index the trigger table. The collision preview translates hull bounds by the entity origin for entities without angle fields. It omits slab clipping and rotated boxes. Brush references such as `*1` are separate. The preview does not determine whether gameplay triggers fire.

### PS3 static collision LOD

In both samples the nine big-endian floats at +16 in a 76-byte static collision record behave as a row-major inverse rotation and scale matrix. Invert it and apply the +4 origin. Comparing each component to the graphics draw after normalizing by scale gave a maximum difference below 0.000979. The viewer allows half a signed 10-bit step plus 0.00001 for rounding.

Pairing requires a complete walk, one collision map and one graphics world sharing a name pointer, unique matching origins on both sides, a compatible transform and the same model reference. For an inline graphics definition the collision pointer must target the model field at +28 of its inferred 44-byte LARGE placement. The viewer requires a valid XModel collision LOD (+0xE2), one decoded 36-byte collision record per LOD surface and complete drawable buffers. It skips missing meshes. The graphics viewer uses the collision pose and retains the graphics probe index for filtering.

| Map | Static records | Unique pairs | Rendered | Triangles |
| --- | ---: | ---: | ---: | ---: |
| Boneyard | 3,712 | 3,708 | 3,693 | 1,258,986 |
| Rust | 2,315 | 2,251 | 2,236 | 305,952 |

All rendered pairs in these samples depend on inferred references or buffers. The collision LOD view shows the complete selected meshes. Walk uses only surfaces whose contents include solid or player clip, covering 3,642 Boneyard placements and 2,138 Rust placements. Runtime collision handling and player blocking remain unverified.

### PS3 dynamic entities

The two counts at +0xA8 and +0xAA correspond to pointers at +0xAC and +0xB0. Each group stores its 92-byte records before inline XModels. The sampled layout suggests type at +0, XYZW quaternion at +4, origin at +20, model pointer at +32, health at +48 and contents at +88. The last two interpretations are provisional. The Graphics World viewer uses the initial transforms only when a complete walk has one world and one collision map sharing a name pointer. It skips nonfinite origins and rotations outside a 0.01 tolerance on squared quaternion length.

Boneyard has 273 group-zero records. Each 92-byte row has a model cell at +32. All 273 now have resolved model offsets after replay, including references to models loaded outside the dynamic array. The viewer retains the separate inference path for incomplete walks. Rust has no dynamic records. The previews do not simulate physics or verify runtime behavior.

### PS3 sound playback

The 12-byte list root precedes 100-byte aliases. Read the five string fields in order, then the file pointer at +20, curve at +80 and speaker map at +96. The sampled ranges suggest volume at +28/+32, pitch at +36/+40, distance at +44/+48, flags at +56 and probability at +64. These values are for inspection only.

A type-1 file can embed a 28-byte loaded sound through +4. Its byte length is at +4. The pairs of big-endian shorts at +8 and +12 appear to contain milliseconds, channels, sample rate and a reserved value. A count at +16 and pointer at +20 describe 32-bit seek offsets. The +24 pointer selects the audio buffer. Keep its packed file offset before aligning the PHYSICAL cursor to 64. Across 4,027 top-level lists there were 7,246 aliases. All 221 nonempty inline buffers passed the player’s MP3 header check and all 34,427 seek entries pointed to MP3 frame headers.

For 5,600 type-2 records the three words at +4, +8 and +12 are interpreted provisionally as archive selector, absolute offset and byte length. The selector was 1 throughout. The reader checks the selected local archive extent and a 64 MiB preview limit, then the player checks the MP3 header. No matching archive was supplied. A playable interval alone cannot verify its identity. Shared file pointers without a verified provider stay unresolved.

### PS3 animation playback

The 0x58-byte root uses eleven track group counts at +0x11 and two 32-bit sample counts at +0x20. The bone and notification script IDs index the original script table directly. The shared PS3 decoder reads packed rotations, translations and key indices from seven bounded sample streams. A pose requires exact stream consumption, valid frame order and full bone coverage. The optional delta header contains separate translation, planar rotation and full quaternion pointers. The layout follows the [IW4 XAnim reference](https://github.com/Laupetin/OpenAssetTools/blob/main/src/ZoneCode/Game/IW4/XAssets/XAnimParts.txt). The reader preserves both rotation tracks and the shared preview prefers the full quaternion when both exist. Nonempty deltas have synthetic coverage only. The sampled PS3 files do not establish that layout or precedence.

## PS3 patch coverage in the Asset Pool

Full coverage applies to the serialized record in this zone. A comma-prefixed reference remains partial even when another file contains a matching definition. Coverage does not imply that an asset is editable or that the preview can simulate runtime state.

- A string table needs a resolved name and every declared cell string. A structured data set needs its definitions, enum entries, property names and arrays, with valid type indices. The readers bound the declared counts before allocating inline arrays.
- Menu and weapon coverage requires complete LARGE replay, resolved non-null loader fields and consistent root and child counts. The reader records the point at which queued children are processed. A later field can use an earlier sibling's allocation even when both fields precede the data. Direct references require an exact allocation start. Asset aliases require a recorded pointer cell.
- Menu expression strings can supply ordinary string pointers and other expression literals. PS3 text items use the same 32-byte edit field layout as the [IW4 text union](https://github.com/Laupetin/OpenAssetTools/blob/main/src/ZoneCode/Game/IW4/XAssets/menuDef_t.txt). The item parent word is preserved as a runtime back-pointer. Preview guesses do not qualify as resolved fields.
- Weapon variants can share animation and model arrays with matching sizes. The +0x50 variant word matches [IW4 fireAnimLength](https://github.com/iw4x/iw4x-client/blob/main/src/Game/Structs.hpp). In the sampled patch a 16-slot world model array points to a 64-byte all-zero tag allocation. This is an inferred storage reuse. The reader accepts this interpretation only for an exact whole allocation of matching length with every tag zero. It grants no additional edit rights.

The sampled 431-record patch has 413 decoded records and 18 external techset references. These counts are observations, not conditions used by the parser.

### External techset previews

Opening Asset Pool or TechSets starts a background search of adjacent FastFiles for referenced MW2 PS3 techsets. **Search folder** in TechSets adds a recursive search of the selected folder. Only matching game and platform files with a complete zone walk supply previews. The search checks top-level techsets and definitions reached through materials. It ignores comma references and sets without any decoded passes. Names match case-insensitively. When several definitions match, the viewer uses the one with the most decoded slots, keeping the first on a tie. This selects a preview candidate without establishing the game's load order.

The Asset Pool retains the original patch byte ranges and partial coverage. Double-click a match to see the source file's 37 slots, packed links, decoded passes and shader fields. Pass and technique offsets refer to the source zone. Shared slots without a decoded target remain unresolved. Previews are read-only.

## Additional decoded records

- Impact tables retain 15 rows of 35 effect pointers each. Boneyard and Rust each resolve 151 slots to definitions. The shared viewer uses numbered slots and opens resolved effects. A missing target stays unresolved.
- Game worlds retain glass damage thresholds, piece states and named groups. Boneyard contains 576 pieces. The 36-byte add-on entity header and the 44-byte MapEnts header share entity text and trigger parsing. The three Spec Ops files contain 15 add-on trigger models in total.
- Leaderboards retain columns and their strings. Sound aliases expose curve knots, speaker channels and levels. Sound driver globals retain their name pointer.
- Physics presets, collision geometry, brushes, surface collision trees and vehicle tuning arrays are available as typed data. The editor uses a read-only tree for records without dedicated previews. Vehicle tuning sequences retain serialized order where individual meanings are uncertain.

Field interpretations draw on [IW4x structures](https://github.com/iw4x/iw4x-client/blob/develop/src/Game/Structs.hpp). Reference layouts and synthetic tests alone cannot confirm PS3 semantics. Walking 13,415 slots across 12 files to the payload ends verifies boundaries for those files. It does not verify all fields, resolve external resources or establish editing support.

The preview builds skeletons from parent distances and absolute bind transforms. The shared skin reader checks 12-byte rigid records and blend groups of one to four influences with 64-byte bone offsets. The viewer ranks same-zone candidates by bone-name matches. Partial rigs can display only part of a clip. Multiple models may use the same names, so a match does not establish the intended model. Invalid or unavailable skin data can leave a skeleton-only preview.

All 28 sampled motion clips decoded. Boneyard had 11 complete bone-name matches. Defense Invasion had 14 partial weapon matches and three clips with local track playback only. The other two XAnims in code_post_gfx_mp were an event-only clip and a zero-frame placeholder. No retail animation comparison or editing was performed.
