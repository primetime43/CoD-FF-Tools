# Supported Formats

## FastFile containers

**Read/write** means the tools can unpack the container and recompress a supplied zone. **Read only** means extraction is available. A dash means there is no supported path listed. Asset decoding, editing and in-game compatibility are separate questions.

| Game | PS3 | Xbox 360 | PC | Wii |
|------|-----|----------|-----|-----|
| CoD4 | Read/write | Read/write | Read/write | Read/write |
| World at War | Read/write | Read/write | Read/write | Read/write |
| Modern Warfare 2 | Read/write | Read/write | Read/write | — |
| Modern Warfare 3 | Read only (editor, 0x70 patches) | — | — | — |
| Ghosts | Read only | — | — | — |

This matrix describes implemented paths, including formats covered with synthetic tests. It does not certify every retail variant. Signed inputs may produce unsigned output or retain original metadata that no longer authenticates modified content.

### MW3 PS3 raw files

Open one patch through **File → Open FastFile** or drag it into the editor. Choose asset groups in the standard selection dialog. The Asset Pool lists every slot, including unknown numeric types. Select a file in the Raw Files tree. Switching files keeps pending edits. **Save** (Ctrl+S) prompts for a separate `.mw3.zone` on first save. Reopen it through **Open Zone File**. **Save As** (Ctrl+Shift+S) creates another copy. **Export Content Only** saves the selected UTF-8 text independently, even when it exceeds the compressed allocation.

This offline workflow preserves the original signed FastFile. It does not produce a playable FastFile or edit compiled scripts. See [MW3 zone limits](ZoneFileFormat.md#mw3-ps3-patch-zones).

### Version IDs

| Game | Console | PC | Wii |
|------|---------|-----|-----|
| CoD4 | `0x00000001` | `0x00000005` | `0x000001A2` |
| WaW | `0x00000183` | `0x00000183` | `0x0000019B` |
| MW2 | `0x0000010D` | `0x00000114` | ➖ |
| Ghosts | `0x0000022E` | — | ➖ |

### WaW Notes

- PS3 and Xbox 360 use the [WaW asset scan](ZoneFileFormat.md#waw-ps3-and-xbox-360-asset-scan) for inline script-string lists. The Tags view preserves indexes, and `ffcli report` shows platform-specific asset names. The unsigned console converter validates the asset table before remapping IDs.
- The editor uses [platform capabilities](../Call%20of%20Duty%20FastFile%20Editor/Models/WaWEditorCapabilities.cs) and per-record coverage. Hiding an asset type leaves the structural walk intact. Script navigation and gameplay tools use verified raw files. External script and model providers must match the open platform.

#### WaW editor coverage beyond PS3

The local sample audit counted files whose reader reached every pool slot. Each complete file also passed a staged, unchanged FastFile round-trip with identical decompressed bytes. Multiple Xbox samples are variants of the same patch. These counts measure this collection only.

**Zone Header**, **File Report** and `ffcli zoneheader` use the same allocation checks. All 95 samples matched their payload lengths and block 4 sizes. All 74 Wii samples also matched block 7, including the 26 maps. **Declared only** identifies memory sizes that the reader did not verify. A layout warning can indicate an unsupported reference or a size mismatch. A verified header does not guarantee that the game will run the scripts.

| Platform | Complete walks | What the samples established | Remaining sample limits |
|---|---:|---|---|
| Xbox 360 | 4 / 4 | All 364 records in each multiplayer patch. The editor opened models and saved weapon fields and AI accuracy points. The test patch had 22 models and 55 weapons. | No full map sample tested |
| [PC](PC_WaW_FastFile_Format.md) | 17 / 17 | Includes `patch.ff` (214), `nazi_zombie_factory_patch.ff` (60) and `ui.ff` (2,402). | World samples limited to `credits.ff`, `intro_pac.ff` and `outro.ff` |
| [Wii](Wii_WaW_FastFile_Format.md) | 74 / 74 | Includes `common.ff` (6,028), `common_mp.ff` (6,263), `code_post_gfx.ff` (3,529) and `code_post_gfx_mp.ff` (3,822). | 26 maps with some missing draw data |

**[Graph](ZoneFileFormat.md#waw-dependency-graph)** supports WaW PS3, Xbox 360, PC and Wii. It lists named external references from supported fields and checks same-platform providers. The editor and provider reads agreed on source slots, offsets and links in all 95 samples. Checking each platform's files against one another matched 165 of 419 PC links and 2,626 of 5,088 Wii links. The four Xbox 360 patch variants each had 2,617 links and supplied no definitions for one another's missing assets. A synthetic Xbox 360 pair verified successful resolution and rejection of a mismatched block size. These counts describe the available samples and include repeated targets from different source records.

**[Menus](Menu_Parsing.md)** opens local definitions and searches same-platform companion files for referenced menus, localized strings, materials and fonts when available. Select a local menu to edit its rectangle, full-screen flag or colors. A saved change affects all slots sharing that definition. Item properties and scripts are read-only.

The offline test changed eight fields on each of 899 local menu definitions across 23 FastFiles. It covered 264 definitions in five PC files, 603 in fourteen Wii files and 32 across four Xbox 360 patch variants. Reopening matched the expected zone bytes, and reversing the edits restored each original zone exactly. Counts include repeated assets across files and exclude 58 shared slots and 73 named references. This checks serialization. Runtime menu behavior and rendering fidelity remain unverified.

**Sounds** shows how many variants contain audio in the open zone. Double-click a list to inspect paths, offsets and available clips. PC and Wii can play or export supported embedded sounds as WAV. A filename ending in `-preview.wav` contains only the part stored in the FastFile. Xbox 360 exports XMA1 for an external player. Only PS3 searches MP3 sound packs. On a verified local list, select **Edit variant** to change volume, pitch and distance ranges. PS3, Xbox 360 and PC also expose probability and reverb send. The preview and exported clip use the original audio. Mix settings affect game playback. Changes support undo, redo, review and individual revert before saving.

An offline check edited and reversed 92 Xbox 360, 3,769 PC and 102,269 Wii variants across 40 FastFiles. The check compared all decompressed bytes after writing each set of changes and after restoring the originals. Another 2,037 Wii lists used shared names and stayed read-only.

The audit exported 92 Xbox variants (17 individual buffers per patch), six PC previews, 4,602 Wii clips and 103 Wii previews. Counts include repeated assets. The supplied PC FastFiles contained no full embedded sounds. Wii sound driver tables were available in both `code_post_gfx` files.

**XAnims** shows the animation tracks and event markers on Xbox 360, PC and Wii. Double-click a clip to preview it. For a **Reference**, the viewer searches same-platform FastFiles for a local animation definition and shows the provider path. **Events only** opens a playable marker timeline. Add a same-platform FastFile if the model is missing. A compatible skeleton can play without a mesh. Root motion can be inspected independently. **Edit frame rate** changes playback speed while keeping each event on its original frame.

The offline [pose decoder](../FastFileLib/WaWXAnimDecoder.cs) returned poses for all 12 Xbox 360 and 38 PC clips and 7,630 of 7,644 Wii records. On Wii, the viewer resolved all 12 references in `pel1.ff` and `pel1a.ff` to six definitions in `common.ff`. The two remaining records, `o_spiderhole_idle_lid` in `oki2.ff` and `oki3.ff`, have five frames, an `end` marker and no movement samples. Both timelines played to the endpoint in the editor. An edit, reopen and reversal check covered all 7,245 eligible timings in 26 FastFiles (12 Xbox 360, 37 PC and 7,196 Wii timings). Only the two timing words changed and all reversed zones matched byte for byte. These checks do not establish a model match or correct in-game motion for every clip.

**Physics Presets** shows standalone and embedded settings on PC and Wii. Edit a named local preset or select an active slot in **Physics Constraints** on Wii. The inspector keeps inactive slots and unresolved references read-only. In 27 sample files, edits to 90 presets and eight active constraints survived save and reopen. Reversing those edits restored the original zone bytes. See [physics fields and limits](ZoneFileFormat.md#waw-pc-and-wii-physics).

**Fonts** on Wii shows glyph metrics and normal and glow atlases. For a named external material, choose **Load atlas…** and select a Wii FastFile that defines it. For example, the developer font in `common_mp.ff` uses both layers from `code_post_gfx.ff`. Across 18 fonts, all normal atlases and 17 glow atlases resolved with that companion. The glow layer for `fonts/smallDevFont` in `code_post_gfx_mp.ff` has no confirmed binding. The read-only pack index viewer lists hashes, offsets and sizes from both Wii sound indexes. It does not verify the external archives.

**Destructibles** on Wii shows the pristine model, each piece and its five stage slots. Double-click a definition, choose a piece and use **Apply health** or **Edit threshold…**. The thresholds are fractions of remaining health. A zero or negative threshold stays locked. If reverting one threshold would change the stage order, revert the related thresholds together. In 14 Wii files the editor read 51 definitions with 126 pieces. All 266 nonempty primary stage model links resolved to models with surfaces. Offline checks changed all 126 base health values and 127 eligible thresholds, reopened each saved copy and restored the original zone bytes.

**Effects** on Xbox 360, PC and Wii shows emitter timing, motion, sample curves, trails and visual links. Double-click a local effect and use **Edit emitter** or **Edit curves**. Review pending edits before saving. A comma-prefixed name points to another definition. **Find definition** and **Load materials** accept same-platform FastFiles. Unknown packed addresses stay unresolved. **Impact Effects** on Wii shows surface and flesh slots and opens the referenced effect when its slot is known.

Each Xbox 360 patch variant contained one local effect, `misc/fx_flare_sky_white_10sec_mp`, and 67 named FX references. Across all four variants, [Xbox 360 checks](ZoneFileFormat.md#waw-xbox-360-effects) changed lifetime and one color sample on each of the six emitters, checked every decompressed byte after saving and reversed the changes. These samples cover a single effect definition.

The [effect checks](ZoneFileFormat.md#waw-pc-and-wii-effects) changed timing and wind on all 10,131 local emitters and one color sample on each of 9,919 appearance curves across PC `credits.ff` and 28 Wii FastFiles. Recompression and reopening preserved every unrelated byte. Reversing the edits restored all 29 original zones. The preview approximates playback. In-game rendering remains unverified.

**Images** on PC and Wii lists embedded images as well as standalone records. Double-click to inspect and export a specific mip or cube face as PNG. A reference needs another definition. A header-only row has no usable pixels in this file. The sample audit decoded 20 PC images and 7,595 Wii images across all stored levels and faces. It also found 520 PC definitions without pixels, 61 PC references and 191 Wii references.

**Replace from PNG…** is available for local PC and Wii textures in fully walked zones. Open **Images** or a texture binding under **Materials**, select a cube face if applicable and choose a PNG with the dimensions of mip 0. Check the encoded preview before applying. A shared texture changes everywhere it is used. The editor regenerates the stored mip levels for that face and keeps the dimensions, format and allocation. Use **Review changes** to revert an edit or **Save As** to write a verified copy. Header-only images, external IWI sources and unresolved references remain read-only.

Offline replacement checks used 20 images in seven PC files and 7,595 images in 55 Wii files. Every reopened face matched its encoded base preview. All 49,028 levels decoded, and bytes outside the selected face allocations stayed unchanged. The checks did not run the game. The [PC](PC_WaW_FastFile_Format.md#pc-materials-and-images) and [Wii](Wii_WaW_FastFile_Format.md#wii-materials-and-images) notes distinguish the formats in those files from synthetic tests.

**PC texture sources** can supply pixels for rows marked **Needs IWI**. Choose **Images → Load PC textures** and select the archives or loose images together. After a match, the source appears in the image list and the texture becomes available to material, effect, XModel and map previews and exports. This leaves the zone unchanged. The [PC texture notes](PC_WaW_FastFile_Format.md#external-pc-textures) describe the format checks and the synthetic archive test.

**Materials** on Xbox 360 lists named references. Search by material, owner or offset. Double-click a reference to see the assets that use it, the slot, the pointer field's zone offset and its storage. **Export selected** and **Export shown** write a ZIP with the original records and their assignments in `materials.json`. **TechSets** shows the target names and stored ranges. The four patches contain no local shader or texture definitions for these references. Shader and texture settings stay read-only.

**Materials → Assignments** on Xbox 360 lets you replace an independent weapon icon or menu item background with an earlier reference used for the same purpose. The list limits backgrounds to the same menu item type. The editor preserves icon ratios. Each of the four patches had 94 eligible weapon fields and 72 eligible menu fields. Offline checks changed all 166, saved and reopened each FastFile, then restored the original zone bytes. The editor also passed undo, redo, individual revert and Save As checks for both roles.

Each patch contained 16 TechSet references and 41 material references with 286 uses across 81 menu fields, 5 effect fields, 22 model fields and 178 weapon fields. The [Xbox 360 reference checks](ZoneFileFormat.md#waw-xbox-360-material-and-techset-references) verified the export bytes and the graph's source records. The **Uses** count and owner search also cover PC and Wii assignments in complete catalogs.

**TechSets** on PC and Wii lists definitions and named references. Double-click a row for technique slots, flags and passes. Use **Open TechSet** from a material to see the corresponding state indices. PC shows shader names or pointers and argument counts. Wii shows the pass resource name or pointer. Shared techniques without a resolved body remain marked as unresolved. Native passes are read-only.

The 17 PC and 74 Wii files contained 431 PC TechSets with 3,380 inline passes and 1,233 Wii TechSets with 1,846 inline passes. Every nonempty material state on 8,332 links to local definitions matched a populated technique slot. Another 4,651 links pointed to named TechSet references. A reference alone cannot supply the passes.

**Materials** on PC and Wii shows texture bindings, shader constants, technique slots, decoded render settings and the original state words. Export selected or filtered materials as a ZIP with a JSON manifest, packed records and available 2D base textures. Unavailable bindings remain listed. Double-click a local material and select **Shader constants** to edit X, Y, Z and W. **Apply values** stages the change for every use of that material. Review changes, undo or revert before saving. Use **Textures → Apply sampling** to change texture and mip filters or clamp axes. Under **Render states**, choose **Edit sort key and atlas** to adjust the draw order key and atlas dimensions. These controls apply to eligible local definitions.

**Materials → Assignments** lists the fields that use the selected material in a fully verified PC or Wii zone. Select a packed field, choose a compatible earlier definition and click **Replace assignment**. The inspector closes and the editor reloads previews with the pending change. **Review changes** shows both names and native pointer values. Undo, redo, revert and Save As use the regular change history. Inline definitions, shared pointer slots and font atlases are read-only. The exported `materials.json` includes the verified assignments.

Offline checks replaced and reversed 109 links across 9 PC and 30 Wii FastFiles. The selected fields belonged to 31 XModels, 25 graphics worlds, 24 effects, 18 weapons and 11 menu files. Reopened zones matched the expected pointer changes byte for byte and reversal restored the originals. The checks establish storage compatibility. A matching TechSet and texture layout still allow visually different materials.

Offline [rendering checks](ZoneFileFormat.md#waw-pc-and-wii-materials-and-images) changed 1,550 samplers and 407 material headers in 15 PC files, plus 19,423 samplers and 12,237 headers in 55 Wii files. After recompression and reopening, only the intended fields differed. Reversing them restored all 70 zones byte for byte. These checks establish file integrity. In-game appearance remains unverified.

Offline checks changed one component of every eligible vector, saved and reopened each copy, then reversed the edits. All 38 restored zones matched the original bytes. The PC set included 1,218 vectors in 242 materials across eight files. Wii had 16,571 editable vectors in 10,879 materials across 30 files. One Wii vector belonged to an unnamed material and stayed read-only. These checks cover stored values. The preview does not execute the game's shaders.

**XModels** on PC and Wii preview geometry from verified records. After a complete allocation walk, the viewer can also use earlier vertex, index, bone and skin arrays at verified packed addresses. The viewer and GLB exporter use available color maps on surfaces with decoded UVs. An export needs a complete surface or level of detail. Skinning also requires a complete bind pose and usable weights across the selection. Other exports stay static. Animation playback omits surfaces with unresolved weights.

| Local sample set | Models with geometry | Drawable surfaces with weights | Models exported with a skeleton | Textured surfaces before loading external files |
| --- | ---: | ---: | ---: | ---: |
| 17 PC files | 233 of 233 | 2,961 of 2,961 | 233 | 0 |
| 74 Wii files | 3,661 of 3,689 | 10,628 of 10,636 | 3,657 | 8,010 |

Counts include repeated records across files. The GLB check used the first complete LOD of each drawable model. It also produced skinned exports for all 88 Xbox 360 model records across four variants of the same patch. The [Wii skin program](Wii_WaW_FastFile_Format.md#wii-skin-program) resolves weights for GX positions split by UVs, normals or color. Eight drawable Wii surfaces with multiple rigid groups still lack a verified mapping.

Set `WAW_PC_SAMPLES` to the directory containing the PC FastFiles to run the optional PC round-trip tests. Set `WAW_WII_SAMPLES` to a folder containing `ber1.ff` and `mp_makin.ff` to test destructible, navigation and light edits on temporary Wii copies. Use `ffcli report sample.ff --asset-ranges` for a specific file. A verified range establishes the serialized boundary. Many such records still need field decoding, preview support or an editor. [Boot diagnostics](ZoneFileFormat.md#offline-fastfile-validation) support PS3 and Xbox 360. Signed Xbox 360 containers get partial checks after decompression. PC and Wii use their existing structural readers.

**Map Editor → Scene** automatically chooses model detail on WaW and MW2 based on the number of prop triangles and vertices. Enable **High detail** to prefer the first complete LOD. Clear it to restore automatic selection. WaW scene exports use the selected geometry. **Surface detail** independently controls material effects.

**Map Editor** on PC and Wii previews and exports decoded world surfaces and static props. The status line counts each against the full table. **Layers → Props** controls visibility. GLB includes decoded props even when hidden. Wii **Surface groups** shows how many static surfaces rendered, how many local draws need transforms and how many surfaces lack resolved draw data. The table lists group names, declared bytes and surface indices. World surfaces remain read-only. The preview includes available color textures and omits baked lighting and local brush models. The Wii `mp_makin.ff` GLB used 100 textures on 250,292 of 260,539 triangles after resolving shared arrays and embedded material pointers.

Across 29 graphics worlds, all 85,108 placement records resolved to XModel slots and yielded transforms. The preview drew 84,986 placements. The remaining 122 Wii placements referenced models with no inline display lists. Some Wii meshes extend outside their stored bounds, especially ships in `credits.ff`. These are geometry previews and do not establish exact in-game appearance.

**Navigation** in **Map Editor → Scene** displays the matching single-player or multiplayer path graph. Click a node, choose an outgoing link and use **Remove link** or **Restore link**. The return direction is independent. **Review changes** lets you revert one direction before saving. **Game World** shows node, active link and removed link counts. Double-click the row to open the overlay or the standalone path list when there is no scene. Empty graphs and graphs without verified link storage are read-only.

On Wii, 23 maps with paths contained 34,112 nodes and 302,291 directed links. Offline tests removed and restored 8,792 of those links and recovered the original decompressed bytes in every map. PC `credits.ff` has 26 nodes without links. The two other supplied PC maps have no nodes. PC link changes have synthetic coverage only. In-game behavior remains unverified.

**Primary lights** are available in **Map Editor → Scene → Lights** on eligible PS3, PC and Wii maps. Pick a light in the list or click a marker, then choose **Edit light**. Directional lights have no marker. Double-click a **Common World** row to open the overlay or a separate light list when the scene is unavailable. Changes update the overlay and can be reviewed, undone or reverted before saving. The editor does not rebake the scene.

Offline checks covered all 589 active lights in three PC and 26 Wii maps. There were 29 directional lights, 520 spotlights and 40 point lights. Color changes survived recompression and reopening, and reversing them restored the original zone bytes. The PC samples contained directional lights only. Wii **Light Definitions** shows the linked attenuation image, sampler and lightmap lookup. An image marked as a reference needs an external definition for its pixels.

**Edit props** in **Map Editor → Scene** moves, rotates and uniformly scales individual placements in verified PC and Wii maps. Drag the model or use the handles and numeric fields. **Linked** moves a matched Wii collider with the prop. **Visual only** leaves collision alone. **Edit blocked** means the editor cannot establish a safe match. Use **Review changes** to compare or revert pending edits and **Save As** to test a copy. Removal remains PS3-only. World brushes, lighting and visibility cells stay fixed, so large moves may cause visibility or collision issues in game.

Offline batch saves translated 85,074 placements in the 25 maps with props. A second pass changed position, rotation and scale together. Each pass verified the reopened records, including 39,842 linked Wii colliders, and compared all bytes outside the edited fields. The remaining 34 placements had conflicting scales. These counts cover the underlying records, including some without drawable meshes. Editor checks used PC `credits.ff` and Wii `mp_makin.ff`. Retail behavior remains untested.

**Collision Data** shows the separate collision mesh, materials and brush bounds. On Wii `mp_makin.ff` the scene decoded 506 of 1,847 world surfaces (20,568 triangles) and all 1,735 props (239,971 triangles). Of the remaining surfaces, 1,328 belong to named groups without draw data and 13 need local transforms. Collision contained 42,230 triangles and 5,443 brushes. PC `credits.ff` decoded all 8 surfaces (124 triangles), 33 props (191,970 triangles) and 34 collision brushes. **Entity browser** lists 28 records on that PC map.

**Player clips** is available in **Map Editor → Scene** and **Collision Data → Geometry** for verified PC and Wii maps with eligible barriers. Choose **All player clips** to include mixed-use brushes. Select a brush and use **Let players pass** or **Restore player collision**. Other flags and visible models stay unchanged. **Resizable boxes** lets you drag a face inward or enter smaller bounds. Use **Review changes** to inspect or revert edits before saving.

**First person** on PC and Wii starts in **Fly**. In **Map Editor → Scene**, fly just above open ground and choose **Walk** to test collision, including pending player clip changes. Press **I** after hitting an obstacle to inspect it. Wii also shows the number of decoded prop colliders in the status bar. The XModels viewer has a read-only **Collision** tab for models with decoded collision surfaces.

Offline checks landed and moved the camera on all 29 sample maps. Disabling and restoring 121 clips changed and restored standing positions on 25 maps. Wii matched and decoded 39,444 of 39,876 static model colliders, including all 1,320 in `mp_makin.ff`. Of the remaining 432 colliders, 356 lacked a resolved draw list, 42 had inconsistent surface counts and 34 failed transform matching. These placements can be passable. The three PC maps had no static model collision records or terrain triangles, so PC checks cover brushes only. Moving objects and scripts are outside this preview. These checks do not establish in-game movement behavior.

Offline tests toggled and restored 44,817 brushes across 25 maps. Each restored zone matched its original bytes. Wii tests also shrank and reopened 1,726 boxes. The only PC sample with eligible barriers was `credits.ff`, with three mixed-use brushes. PC box resizing has synthetic coverage only. WinForms checks used PC `credits.ff` and Wii `mp_makin.ff` for selection, undo, redo, revert, Save As and reopen.

**Entity positions** can be edited in a verified inline entity list on PC and Wii. Choose **Move entity** to enter X, Y and Z or drag a selected marker in the scene or collision view. **Review changes** compares the original and pending positions. Moves must fit the existing text allocation. If a drag needs too much space, enter shorter coordinates. This changes the entity origin only. It leaves static props, collision brushes and script-defined positions alone.

Offline checks moved 27 origins in PC `credits.ff` and one each in `intro_pac.ff` and `outro.ff`. The same-length changes were reversed and restored all three original zones byte-for-byte. Longer coordinates were checked with Save As on the first two maps. The 26 sampled Wii maps had no inline entity string, so they have no editable markers. Wii inline editing has synthetic test coverage only. See [native world layouts](ZoneFileFormat.md#waw-pc-and-wii-map-records).

**Weapons** supports up to 389 fixed fields on Xbox 360 and 392 on PC and Wii. These include ammo, damage, timing, fire mode, recoil, spread, hit multipliers and surface bounce. Unknown values stay locked. Changing a weapon type does not supply any extra assets it may need. Open a weapon, change a value, choose **Apply changes**, then use **Review changes** to compare or revert individual fields before saving. **Preview & links** can display embedded models and models from the same platform. Missing names and unresolved providers can limit previews. Animation links use the same XAnim player.

**AI accuracy** lets you adjust individual X/Y points in Xbox 360 and Wii weapons. **Flame tables** lets you edit 106 parameters per resolved Wii table. The editor shows shared users and asks before applying a change to all of them. PC accuracy data is read-only pending a real sample. Neither table tab appears when the corresponding data is absent.

**Bindings** lets you change populated hide tags, notetrack sound keys and sound values. Each list offers names used in that role by a weapon in the same file. Check that the key matches the animation event and that the sound is available in game. Xbox 360 and Wii samples also had editable **Bounce sounds**. Wii flame sounds appear under **Flame tables**. The editor lists other weapons that share the selected table and asks before applying a shared change.

**Reassign links** lists existing weapon references. An editable dropdown reuses an earlier binding of the same asset type in the file. Models and linked weapons also have to match the slot role. These choices can point to external resources. **Preview & links** can look for the definition in another FastFile. Seeing a name in the dropdown does not establish that the resource is available or will work with the current weapon. Material changes use the Materials editor.

Offline checks changed and reversed 281,972 header values on 721 named weapon records across 31 FastFiles and 7,098 distinct accuracy and flame values in 22 of those files. Every reversed zone matched the original bytes. A separate check saved and reopened 103 [weapon link changes](ZoneFileFormat.md#native-weapon-links) across 30 files. The Xbox 360 total includes four variants of the same patch. All 500 Wii weapons resolved, including 33 that reused an earlier name. PC coverage comes from the single `syrette` definition in `patch.ff`. See [fixed-layout saves](ZoneFileFormat.md#waw-fixed-layout-saves) for scope and limits.

**Save and Save As** stage [fixed-layout changes](ZoneFileFormat.md#waw-fixed-layout-saves) for Xbox 360, PC and Wii. These include eligible PC and Wii physics presets, active Wii constraints, Wii destructible health and thresholds, Xbox 360, PC and Wii effect emitters and curves, texture replacements, placements, primary lights, navigation links, player clips, entity positions, shader constants, samplers, sort keys and atlas dimensions, animation timing, local sound mixes, selected weapon fields, raw files within their allocation, eligible inline localized text and table cells. Xbox 360, PC and Wii support [variable-length string table edits](ZoneFileFormat.md#waw-string-tables) and raw file resizing when the loader allocations and packed references are verified. Other PC and Wii files may allow same-length inline cells and resizing a final run of inline raw files. Check **Resizable** or **Fixed size** beside the selected file’s allocation. Unsupported structures stay read-only. Script edits were checked through Save As on copies of Xbox 360 `patch_mp.ff`, Wii `common_level_temp.ff`, `common_mp.ff` and `mp_makin.ff`, and both PC patches named above. The checks covered reload and unrelated bytes. Retail game execution remains unverified for this save path.

**Asset Pool → Edit assets** offers [portable JSON transfer](ZoneFileFormat.md#portable-localized-strings-and-string-tables) and localized string resizing on WaW PS3, Xbox 360, PC and Wii. Compatible localized strings and tables can also transfer to and from MW2 PS3.

**[Asset Pool → Edit assets](ZoneFileFormat.md#changing-the-waw-xbox-360-pc-and-wii-asset-pool)** supports raw files, localized strings and string tables on Xbox 360, PC and Wii after a complete native allocation walk. Add, import, rename, replace and remove operations require a clean standalone document and save immediately after confirmation. Use **Save As** first to work on a copy. Imported bodies must be self-contained. The editor protects the final zone marker and rejects edits that would orphan known packed references. It does not rewrite script references by name.

Offline checks on 17 PC files, 74 Wii files and four Xbox 360 patch variants added a binary raw file, recompressed and reopened it, renamed it and replaced its body. Removing it restored every original decompressed byte. Separate add and remove checks for localized strings and string tables also reversed exactly. The editor refreshed the raw file list after each structural save on copies of PC `patch.ff`, Wii `common_mp.ff` and Xbox 360 `patch_mp.ff`. These tests do not establish in-game loading.

### WaW patch conversion

**FastFile Converter** supports WaW PS3, Xbox 360, PC and Wii. Choose how to build the output based on whether you have the original target FastFile.

#### Import into a target copy

1. Open the source FastFile, for example a modified PS3 `patch_mp.ff`.
2. Under **Target base FastFile**, browse to the corresponding original on the destination platform, for example the Xbox 360 `patch_mp.ff`. The converter detects and locks the target platform. The copy keeps the base's zone name and native assets.
3. Choose a separate output path and click **Review imports…**. **Add** inserts a new record and **Replace** updates the matching target record. Identical assets are counted separately. Check **Excluded source items** for protected data, unsupported types and unresolved references.
4. Uncheck changes you want to leave out. Differences include stock platform settings. For a mod menu, use **Select GSC and CSC only on this tab** and check any additional configuration, localization or table changes needed by the scripts. If zone names differ or are missing, the list starts unchecked.
5. Open **Weapon settings** to see how many weapons matched and compare **Base** and **Source** values. Filter by weapon, group or setting. Check the individual values to transfer. **Select visible** and **Clear visible** affect the filtered list. Hidden selections stay checked. All weapon settings start unchecked, even when zone names match.
6. Open **Menu settings** to compare matched menus. Filter by menu, control, field or value. Select a row to see both full values below the list. Check the settings to transfer. To import only menu changes, first use **Select none** on **Changes**. The menu and weapon tabs start unchecked.
7. Choose **Build copy** to save the selected changes. Cancelling leaves the destination untouched. **Clear** returns to portable patch mode.

The converter can transfer damage, clip size, starting and maximum ammunition, fire interval, recoil and other compatible numeric settings, flags and choices. Both files must define the same weapon by internal name. For example, to import only a damage change, clear the **Changes** list, filter **Weapon settings** by the weapon name and check **Base damage**. Stock platform differences can also appear here.

Menu imports include window rectangles, colors, full-screen flags, item labels, literal text expressions and supported action scripts such as `onOpen`, `onEscape` and button `action`. Shared target strings and ambiguous controls appear under **Excluded source items**. Localization keys and action scripts copy verbatim. Include needed localization records and verify that the target supplies any referenced menus, scripts and controller bindings. See [menu matching and storage](ZoneFileFormat.md#importing-menu-settings).

#### Xbox 360 ↔ PS3 mod menus

Start with a modified patch and a clean copy of the corresponding destination patch, for example `patch_mp.ff` on both platforms. Many mod menus are GSC scripts. The **Menu settings** tab handles native menu definitions separately. Script imports preserve the source bytes, including console checks, button names and calls to other scripts. Review any platform-specific code in the editor.

Choose **Review compatibility…** to inspect the selected scripts and configs before building. In a portable conversion, **Compatibility** opens alongside any excluded items when the checker finds something to review. Filter by category or search for a script, button or asset. Select a row to see the file, line number and suggested action. With a base, return to **Changes** or **Base-only scripts** to adjust the selection and check it again.

Use **Add references…** to select optional WaW FastFiles from the source or target platform. For example, add each platform's `code_post_gfx_mp.ff` if it contains the controller layouts you want to compare. Target companions can also supply script declarations and named asset definitions. These files stay read-only and must still be available to the game if the patch depends on them.

Open **Function evidence** for the first use of each distinct call in each imported script. Select a row to see the declaration, engine research or target example. An observed call only shows that another script uses that name. **Unknown** means there is insufficient evidence. **Incompatible** requires an explicit entry in a [target research profile](ZoneFileFormat.md#target-function-profiles).

| Check | What to look for |
| --- | --- |
| Platform and Function | Platform Dvar reads, unresolved platform calls or a missing declaration in a script that is present. Check the destination API and any includes. |
| Incompatible | A selected research profile flags this exact function and call context. Verify the cited build before changing the script. |
| Binding | Controller names, mouse controls, bind commands and literal player commands. PS3 and Xbox 360 scripts can both use names such as `BUTTON_A`. Check the intended action before changing anything. |
| Script | Includes, qualified calls and function handles whose scripts are absent from the planned copy. A companion may supply them. Also check any source parsing errors. |
| Asset | A script uses a literal asset name defined in the source but absent from the target definitions. Review **Excluded source items** for unsupported records and reasons. |

Findings are advisory. The converter leaves scripts and button names intact. Dynamic calls, constructed names and externally loaded definitions can escape static checks. See [how conversion checks work](ZoneFileFormat.md#porting-mod-menu-scripts).

**Base-only scripts** appears when the converter can safely offer removals. It lists GSC and CSC paths absent from the source. By default the copy keeps them all. If you reuse a base with an older mod, check only the files you want to remove. Each check selects all incoming script changes. Unchecking any incoming script clears the removal selections. The second column identifies an incoming script that includes or calls the file directly, when found. Keep dependencies unless another loaded FastFile supplies them. Static checks can miss dynamic calls, external callers and code that could not be parsed.

The **Changes** tab also lists compatible native data, unchecked by default. Console XAnims can be added or replaced when bone and event names resolve. Matching console XModels can receive vertex data with compatible topology and skinning. Image changes require locally stored pixels and a compatible encoder on the destination (PS3, PC or Wii). The Xbox 360 patches tested here contain no writable local image payloads. The converter leaves target materials, collision, sounds, effects, accuracy curves and references in place. New weapons, new model definitions, new menus and new controls stay excluded.

The output is unsigned even when the Xbox 360 base was signed. Reopening checks the file structure and imported data. It cannot establish whether the game will load the patch, resolve all dependencies or run the menu correctly.

See [how the target copy is built and verified](ZoneFileFormat.md#waw-target-base-conversion) for matching rules, relocation, sample results and tests.

#### Build a portable patch

Leave the target base empty, choose **PS3**, **Xbox 360**, **PC** or **Wii**, then choose **Convert**. Leave the zone name blank to use the source footer when verified or fall back to the filename. Enter an override such as `patch_mp` if the target expects a different name.

| Source asset | What transfers |
|---|---|
| Raw file | Verified name and exact bytes, including binary data. GSC code, platform checks and controller references remain unchanged. |
| Localization | Resolved keys and single-byte values. All four platforms can resolve shared text when the block 4 string map is verified. |
| String table | Dimensions and all resolved cells, including empty strings and null slots. Shared text becomes inline. Unresolved pointers on PC or Wii prevent that table from transferring. |
| Other assets | The review lists omitted records, including weapons, models, menus, shaders and unverified bodies. These may require target-native assets. |

**Build partial patch** explicitly accepts the listed omissions. **Cancel** leaves the destination untouched. The library's `FastFileConverter.ConvertPatch` rejects omissions without a confirmation callback. The separate low-level `Convert` method only patches compatible layouts and cannot translate platform-specific bodies.

Output is unsigned. The converter checks the rebuilt [zone structure](ZoneFileFormat.md#waw-patch-rebuilds) and compares the decompressed output before replacing the destination. These checks do not compile scripts, resolve external providers, sign Xbox 360 files or establish in-game compatibility.

### MW2 PS3 Notes

**Menus** uses the shared 16:9 preview and searches nearby MW2 PS3 FastFiles for material textures and localized labels. Keep `code_post_gfx_mp.ff` beside `patch_mp.ff` to load the selection bar and gradients. **Search Folder…** also accepts named PNGs such as `mw2_main_background.png` and `mw2_main_mp_image.png`. Turn on **Layout guides** to inspect conditional layers and bounds.

The multiplayer main menu uses a static multiplayer state. An **Estimated backdrop** notice means the original base material is unavailable. The preview then shades the background and uses popup fog when available. Missing localization can appear as a readable key. These preview choices do not modify the zone.

**Asset Pool → Edit assets** exports decoded localized strings and string tables as portable JSON. Import, resize and remove them in self-contained data pools. Mixed retail zones support [limited trailing replacements](MW2_PS3_FastFile_Format.md#restructuring-localized-strings-and-string-tables).

**Raw Files** supports pending text edits and immediate binary or text injection. A complete walk is required for saving. Mixed zones retain fixed stored sizes before other asset types. The editor can resize an inline raw file when all following records are also inline raw files. **Inject File** can add a new path in a raw-only zone with a verified footer. See [raw file editing](MW2_PS3_FastFile_Format.md#editing-raw-files).

**Map Editor → Scene** opens the [complete MW2 map](IW4_Zone_Read_Path.md#complete-scene) with static props, initial dynamic models and baked lighting. **High detail** selects more detailed geometry. **First person** uses Direct3D 11 for Fly and approximate Walk with terrain, resolved brush planes and matched static prop collision. Use **Entity browser → Show on map** to choose a starting point. On paired multiplayer maps with complete LARGE replay, [Map Editor tools](IW4_Zone_Read_Path.md#mw2-ps3-map-editor-tools) support origin changes, player clip toggles, shrinking eligible boxes and static prop transforms. Review staged map changes before Save or Save As. **Missing external textures** lists the missing color images referenced in separate archives. When the scene also has missing images with unconfirmed storage, **Missing textures** lists those separately. Map and model previews automatically check beside the FastFile and under its images and textures folders. Use **Texture folder…** to search a different folder recursively for named PNGs or expanded image streams. **Preview colors** estimates missing material colors and sky. Disable it to see only the available lighting and texture data.

**Lights** displays the read-only primary light overlay. Select a marker or use the picker to inspect its position, cone and attenuation. **Common World** and **Light Definitions** use the shared light viewers. The complete Boneyard scene includes intact FX Map glass. Inspect individual panes in **Scene details → Glass**.

**Surface detail** previews layered terrain, foliage cutouts, glass and water. Direct3D 11 adds normal and specular maps, probe reflections and optional **Shadows** from the map sun. **Scene details** shows material channels, missing placements, visibility cells, portals, trees, inferred BSP branches and planes when available. Texture blending and transparency are approximate. Missing external pixels still require matching texture sources.

**Weapons** opens a [searchable PS3 weapon editor](IW4_Zone_Read_Path.md#ps3-gameplay-fields) for variant settings, inline definitions, flags and inline tables. Review **Changed fields**, then **Apply changes** and use **File → Save**. Shared definitions, stored links and unknown bytes remain read-only. **XModels** and **Graphics World** accept [expanded stream data and named PNGs](IW4_Zone_Read_Path.md#ps3-color-map-previews) for preview. Use **Lit color maps** for textured geometry with lighting. The registry covers 37 of 42 IDs. Ten readers, including SP collision, SP game world, vehicles and sound globals, have synthetic coverage only. Retail texture archive compression remains unverified.

The [IW4 reader](IW4_Zone_Read_Path.md#mw2-ps3-coverage-and-limits) reads variable-length console headers, script slots and asset bodies in pool order. It handles PS3 models, surfaces, effects, images, animation track ranges, lights and glass in the tested layouts. All 12 PS3 samples reached their declared payload ends, including Rust and Boneyard.

The [Sounds tab](IW4_Zone_Read_Path.md#ps3-sound-playback) plays and exports embedded MP3s. External stream ranges need a user-selected matching archive and remain unverified. The [XAnims tab](IW4_Zone_Read_Path.md#ps3-animation-playback) plays decoded clips on bone-matched models from the same zone, with local track values when a skeleton is unavailable. Both previews are read-only.

 The map readers follow graphics worlds, collision geometry, entity text and multiplayer glass data. Search and export [Entities](IW4_Zone_Read_Path.md#ps3-map-entities-and-triggers) or use **Show on map** to inspect origins and trigger bounds in the read-only collision viewer. Double-click a [Collision Maps (MP)](IW4_Zone_Read_Path.md#ps3-collision-preview) row to filter collision triangles by material and toggle brush or static model bounds. In Graphics World, select [Static collision LOD](IW4_Zone_Read_Path.md#ps3-static-collision-lod) to inspect paired static model meshes. The viewer can also display [dynamic models](IW4_Zone_Read_Path.md#ps3-dynamic-entities) at their initial placements. Double-click a [Graphics World](IW4_Zone_Read_Path.md#ps3-graphics-world-preview) row to inspect geometry, baked lighting, material UVs and static props with approximate light-grid shading. Filter by [reflection probe](IW4_Zone_Read_Path.md#reflection-probes-and-static-prop-lighting) to inspect its cubemap and assigned geometry. Materials can display shared technique-set names. The assets command reports typed pool aliases separately from inferred world links. The [Images tab](IW4_Zone_Read_Path.md#ps3-images-and-streaming-metadata) previews inline PS3 textures, supports PNG export by face and mip, and shows searchable image roles, material links and streamed resolution entries. The editor labels [inferred shared images](IW4_Zone_Read_Path.md#shared-image-references) separately from confirmed links. External pixels are unavailable in the sampled zones. The [XModels tab](IW4_Zone_Read_Path.md#physical-allocations-and-xmodel-previews) previews standalone and embedded PS3 models in shaded or wireframe mode, with LOD and surface selection, local color maps and a UV checker. The editor and CLI show inferred external image ranges when the original FF table agrees with the zone. Across the samples, 570 of 585 models have at least one drawable surface. The preview labels [inferred shared geometry](IW4_Zone_Read_Path.md#shared-xmodel-geometry-in-large) and skips ambiguous buffers. The surface list marks [inferred material handles](IW4_Zone_Read_Path.md#shared-material-handles-in-large) separately. The zone inspector checks the estimated PHYSICAL size. Other block allocations and structural editing remain unverified.
### MW2 PC Notes
- **Distinct from CoD4/WaW PC.** MW2 PC has:
  - A 9-byte preamble (`allowOnlineUpdate` + `fileCreationTime`) between the standard header and the zlib stream — *shorter* than the 25-byte MW2 PS3/Xbox 360 extended header.
  - Eight block sizes in both PC layouts. Classic zones use a 56-byte header. The 64-bit Steam sample uses a 72-byte header and 16-byte asset records. The editor and CLI support read-only inspection of the header, script strings, pool and [supported 64-bit body ranges](MW2_PC_FastFile_Format.md#steam-64-bit-zone-layout). The editor can [edit and save verified inline text raw files](MW2_PC_FastFile_Format.md#editing-steam-64-bit-raw-files) in unsigned 64-bit PC files. Other assets remain read-only. The shared viewers support sound aliases and embedded PCM playback/export, model and world geometry, materials, primary lights, navigation and map entities for the supported layouts. Shared pointers may remain unresolved.
  - Little-endian rawfile size fields (`compressedLen`, `len`).
  - Its own asset type enum (`MW2AssetTypePC`) — shifted +1 from PS3 for IDs ≥ `0x09` because PC has both `vertexshader` (`0x07`) AND `vertexdecl` (`0x08`).
- **Two FF variants**:
  - **Unsigned** (`IWffu100`): single zlib stream at file offset `0x15`. SP/campaign files.
  - **Signed** (`IWff0100`): "authed chunks" format using `IWffs100` at offset `0x15`, then 8144-byte `DB_AuthHeader` with RSA-2048 signature and 244 SHA-256 master block hashes, then 8KB chunks in groups of 257 (1 hash chunk + 256 data chunks). Multiplayer + patch files.
- **Recompression** (`FastFileProcessor.CompressMW2PC`) writes the unsigned layout: standard header + 9-byte preamble (preserved from the original FF when available) + single zlib stream. Signed inputs are saved as unsigned — re-signing the `DB_AuthHeader` requires Infinity Ward's RSA-2048 private key. Unsigned FFs are a valid loadable variant (used for SP/campaign files in retail).
- See `docs/MW2_PC_FastFile_Format.md` for the full breakdown.

### Ghosts (IW6) Notes
- **Read-only.** Ghosts PS3 FastFiles decompress to an inflated zone. The editor lists declared pool records and decodes the consecutive supported inline bodies at the beginning of the stream. Unsupported structures leave subsequent slots visible with pool information only.
- Both FF variants share the same downstream layout from `IWffS100` onwards:
  - **Patch FF** (e.g. `patch_common_mp.ff`): `IWffS100` immediately after the 36-byte outer header at file offset `0x24`.
  - **Base FF** (e.g. `common.ff`): a 12 KB index table sits between the outer header and `IWffS100` (which lands at `0x3294` for the sample). The index table's record format hasn't been reverse-engineered; it isn't needed for decompression.
- Decompression anchors on `IWffS100`: 8 KB `DB_AuthHeader` + 48 bytes padding + 112 KB "LO" metadata region + raw-deflate block stream at `IWffS100 + 0x20000`. Each block has a 2-byte BE size header and decompresses to exactly 64 KB.
- Inner per-asset zlib streams (used by rawfile + scriptfile bodies) are expanded inline as a second pass — final `.zone` has all asset content readable directly in a hex view (0 residual `78 XX` streams across all tested samples).
- The Ghosts header gives the tag count at `0x28` and asset count at `0x30` as big-endian words. With zero tags, the pool starts at `0x38`. Otherwise the reader consumes the tag pointers and strings and accepts the known optional DLC word `0x00000030`. It validates all declared eight-byte pool entries at that position.
- Two zlib-wrapped header shapes: "long" (24 bytes, 8 trailing FFs, 3 size u32s — scriptfile/MPTYPE/AITYPE) and "short" (16 bytes, 4 trailing FFs, 2 size u32s — rawfile). The first u32 after the leading FFs is always the exact zlib stream byte count.
- **Luafile** uses a different layout: `[FF*4][size BE][unk u32][FF*4]<name>\0<Lua bytecode>`, no zlib wrapping. Bodies are IW6-customized Lua 5.1 bytecode (format byte `0x0D`, signature `\x1B LuaQ`). Original Lua source isn't in the FF; full decompilation is open work (the IW6 chunk format past the 12-byte header isn't fully reverse-engineered, and upstream tools like JariK's `CoDLuaDecompiler` are broken on retail IW6 luafiles — verified). `FastFileLib.LuaBytecodeInspector` produces an extracted-strings summary so the editor's text viewer can show menu / widget / function / identifier names — usable for spelunking but not source recovery. `FastFileLib.IW6LuaBytecodeReader` / `IW6LuaDisassembler` hold partial format work for future investigation and are not wired into the editor (operand decoding isn't trustworthy yet).
- The inner magic `IWffS100` also appears in MW3 PS3 patches. The outer version distinguishes these games.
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

When opening a file, **Asset coverage and selection** shows the results of parsing that file. The checkboxes only control visibility in Asset Explorer. **Parsing** separates named references from other partially parsed records. **Editable** counts records with at least one supported change, including groups where only some records can be edited. Raw file counts include the read-only zone footer when present.

The header totals cover the Asset Pool. Script strings have their own table. When a supported group has no standalone records, the dialog lists any embedded images, materials or physics entries the reader found. Embedded entries have no separate pool coverage rating.

Check **Asset Pool → Coverage** or `ffcli report file.ff` for the open file. **Full**, **Partial** and **Unsupported** count mutually exclusive pool entries. **Verified** means the byte range is established. **Editable** means at least one supported edit is available. See [pool identity and coverage](ZoneFileFormat.md#pool-identity-and-coverage) for how these overlap.

| Reader | What establishes a body range |
|---|---|
| WaW PS3 | The validator walks supported assets in stream order. A verified range can contain a partially understood model, weapon or named reference. |
| WaW Xbox 360 | The console reader follows supported string-bearing assets. |
| MW2 PS3 | The IW4 pointer reader follows inline bodies and children up to a known boundary. |
| CoD4 PS3 | Inline raw files, localized strings and read-only CSV string tables. The editor and CLI can resize raw files in [verified inline patches](ZoneFileFormat.md#cod4-ps3-inline-patches). Retail mixed zones remain unverified. |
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
| physpreset | `0x01` | `0x01` | `0x01` | Edit eligible standalone and embedded presets on PS3, PC and Wii |
| physconstraints | `0x02` | `0x02` | `0x02` | Inspect all slots and edit active local slots on PS3 and Wii |
| destructibledef | `0x03` | `0x03` | `0x03` | Inspect models and edit piece health and break thresholds on PS3 and Wii |
| xanim | `0x04` | `0x04` | `0x04` | Inspect tracks and edit timing. Mesh playback needs a compatible model. |
| xmodel | `0x05` | `0x05` | `0x05` | Preview native geometry on PS3, Xbox 360, PC and Wii. Compatible skeletons support XAnim playback. |
| sound | `0x0B` | `0x0A` | `0x09` | Inspect aliases and edit local mixes on all four platforms. MP3 on PS3, WAV on PC and Wii, XMA export on Xbox 360. |
| com_map | `0x0F` | `0x0E` | `0x0D` | Inspect and edit supported PS3, PC and Wii primary lights |
| map_ents | `0x12` | `0x11` | `0x10` | PS3 editing and verified inline origin moves on PC and Wii |
| game_map_sp | `0x10` | `0x0F` | `0x0E` | Inspect paths and remove or restore eligible directed links on PS3, PC and Wii |
| game_map_mp | `0x11` | `0x10` | `0x0F` | Same navigation tools for multiplayer maps |
| gfx_map | `0x13` | `0x12` | `0x11` | PS3 scene and PC and Wii scenes with available color maps, placement edits and eligible entity moves |
| lightdef | `0x14` | `0x13` | `0x12` | Inspect definitions on PS3 and Wii |
| fx | `0x1C` | `0x1B` | `0x1A` | Inspect effects. Edit local emitters and sample curves on all four platforms. |
| material | `0x06` | `0x06` | `0x06` | Inspect bindings and states. Edit eligible shader constants, samplers, sort keys and atlas dimensions on PS3, PC and Wii. Inspect and export reference records and their assignments on Xbox 360. |
| techset | `0x09` | `0x08` | `0x07` | Inspect slots and passes on PS3, PC and Wii. Xbox 360 patch samples contain named references. |
| image | `0x0A` | `0x09` | `0x08` | View, export and replace eligible local images on PS3, PC and Wii. Inspect and export reference records and their assignments on Xbox 360. |
| col_map_sp | `0x0D` | `0x0C` | `0x0B` | PS3 collision tools and PC and Wii geometry with eligible player clip edits |
| col_map_mp | `0x0E` | `0x0D` | `0x0C` | PS3 collision tools and PC and Wii geometry with eligible player clip edits |
| font | `0x16` | `0x15` | `0x14` | View glyph metrics and atlases on PS3 and Wii |
| menufile | `0x17` | `0x16` | `0x15` | Edit supported fields on PS3 / Xbox 360 / PC |
| localize | `0x19` | `0x18` | `0x17` | Edit on all four platforms |
| weapon | `0x1A` | `0x19` | `0x18` | PS3 editor, 389 fixed fields on Xbox 360, 392 on PC and Wii, Xbox 360 and Wii accuracy, Wii flame parameters, [packed links](ZoneFileFormat.md#native-weapon-links) |
| impactfx | `0x1D` | `0x1C` | `0x1B` | View surface and flesh slots on PS3 and Wii |
| rawfile | `0x22` | `0x21` | `0x20` | Edit on all four platforms |
| stringtable | `0x23` | `0x22` | `0x21` | [Edit resolved cells](ZoneFileFormat.md#waw-string-tables) on all four platforms where verified |
| packindex | `0x24` | `0x23` | `0x22` | View archive entries on PS3 and Wii |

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
| Inject | ✅ | Update an existing path from an external file. WaW also supports adding a new path in zones eligible for pool changes. |
| Resize | 🟡 | WaW PS3 verifies new allocations and can transfer trailing padding. Other editor paths may rebuild the zone. |

For WaW PS3 and Xbox 360, the Raw Files tab and CLI use verified rawfile records, including extensionless entries and empty payloads. Normal editor saves pad shorter content and automatically resize longer content. **Resize Raw File** sets an explicit allocation. **Transfer Space Between Files** moves trailing zero padding between verified rawfiles. Size changes preserve asset order and update known block 4 pointers, including references inside map structures. Resizes require a complete structural read. Xbox 360 also requires verified block allocations and references. On four local Xbox 360 multiplayer patches, expanding all 48 raw files per patch and reversing the operation restored each original zone byte for byte. This test covered both padding and payload replacements. Xbox 360 map files and in-game loading remain untested.

**Asset Pool → Edit assets** supports adding raw files and localized strings, renaming independent inline names, removing unreferenced records and importing self-contained serialized bodies. Structural changes prompt for an immediate save and reload. See [Changing the WaW PS3 asset pool](ZoneFileFormat.md#changing-the-waw-ps3-asset-pool) for pointer, stream and script limitations.

On WaW PS3, **Tools → Raw Files → Inject/Update File…** saves an existing path immediately. Use **Save As** first to keep the original. The [editing walkthrough](WaW_PS3_Editing.md) explains how to add a custom GSC, how the pool and payloads shift, and which edits stay pending.

For WaW PC and Wii, the same controls work across the asset list when the [block 4 layout](ZoneFileFormat.md#waw-fixed-layout-saves) is verified. This includes all 50 raw files in the PC Factory patch, 19 in the Asylum patch and 23 in `patch.ff`. PC `credits.ff` supports 13, and `intro_pac.ff` and `outro.ff` each support one. Wii `code_post_gfx.ff` supports 144, `code_post_gfx_mp.ff` supports 120, `common.ff` supports 59 and `common_mp.ff` supports 160. Wii maps also support growth before world data, including 55 files in `ber1.ff` and 32 in `mp_makin.ff`. **Zone Header** and `ffcli zoneheader` identify the blocks checked for each file. The Wii map walk requires both the asset and collision allocations to match. Without a complete allocation walk only a verified final run of inline raw files can grow or shrink. The editor labels each file **Resizable** or **Fixed size**. The transfer dialog lists only eligible files.

When a raw file shares its name with another record, the editor can change the payload after verifying the name pointer. **Export (With Header)** embeds a copy of the name so the record can be injected independently. For PC `ui.ff` use **Tools → Raw Files → Inject/Update File…** to replace an existing `.bik` with a Bink file of the same byte length. The editor checks the signature and internal length. It does not decode video frames.

**Localize** supports longer and shorter translations on Xbox 360, PC and Wii when the allocation walk is complete. Double-click a row to see the original byte count and whether the text resizes on save. The same rules apply when importing existing keys. Use **Review changes** to compare or revert translations before **Save** or **Save As**. Shared values and keys stay read-only. On PC, `ui.ff` contains 2,297 localized strings, including 1,887 editable entries and 410 shared entries.

Offline checks resized 16,102 entries across 27 FastFiles and restored the original decompressed bytes by reversing the changes. The checks included 532 entries across four Xbox 360 variants of the same patch, 2,922 in three PC files and 12,648 in 20 Wii files. See [localized text relocation](ZoneFileFormat.md#localized-text-relocation) for layout requirements.

PC `mp/zombiemode.csv` and Wii `mp/didyouknow.csv` support longer cell values, including edits before later assets. Changing a shared cell gives it its own text. Use **Revert** before saving to retain the original sharing.

Offline checks covered 142 WaW FastFiles. Of these, 98 contained raw files other than zone footers. The check edited all 3,719 payloads in temporary copies, saved and reopened each FastFile, compared names and bytes, then reversed the edits.

| Platform | FastFiles with payloads | Raw files checked | Operation |
| --- | ---: | ---: | --- |
| PS3 | 33 | 1,030 | Grow and restore |
| Xbox 360 | 4 | 192 | Grow and restore across four patch variants |
| PC | 11 | 153 | Grow and restore 151 files and replace two Bink movies at fixed size |
| Wii | 50 | 2,344 | Grow and restore, including 15 files with shared names |

Restoring the payloads recovered the exact decompressed bytes in 97 zones. In one legacy PS3 raw-only patch, the writer corrected a 700-byte block 4 overcount. All bytes outside that header field matched. These checks cover serialization and offline reopening. In-game execution remains unverified.

Separate editor checks verified the refreshed bytes after growing a GSC on PS3, Xbox 360 and PC, growing the shared-name `mp_makin` payload on Wii and replacing the 39,003,808-byte movie in PC `ui.ff` at its original size.

The editor workflow covered PC `patch_mp (1).ff`, `patch.ff`, `credits.ff` and `nazi_zombie_factory_patch.ff`, Wii `common_level_temp.ff`, `common.ff`, `common_mp.ff`, `ber1.ff` and `mp_makin.ff`, and Xbox 360 `patch_mp.ff`, including undo, redo, Save As, transfer, automatic growth, injection and reload.

`ffcli patch` requests the exact replacement size. On WaW PS3, Xbox 360, PC and Wii, pass `--keep-allocation` to pad a shorter replacement and keep the original size. This is required for shorter replacements in fixed-size records.

### Zombies Gameplay Editor on WaW PS3

Load **Raw Files** and open **World → Zombies Gameplay Editor**. The view uses the gameplay scripts in the current FastFile. Base files and patches can supply different scripts. For example, the tested Der Riese patch contains the mode and weapon scripts, while the base file also supplies perks. A patch can replace a modified base script.

1. Search by variable, setting, category or script. Select a row to see its source and references in loaded GSC and CSC files. Double-click a reference to open a declaration, read or write. **Open source** goes to the selected setting. Repeated declarations have separate rows. Their execution order depends on the game.
2. Edit **New value** using the listed type. Choose true or false from the dropdown, use a decimal point for fractional values, or enter text without quotes. Enter `""` for an empty string. **Clear drafts** drops unreviewed values, including filtered rows. Drafts are excluded from saves until applied.
3. Choose **Review edits…** and inspect each script diff. **Apply all** stages the scripts together. Use **Changes** to review or revert pending raw files and **Save As** to write a test copy.

The editor discovers active `set_zombie_var` calls in custom scripts, including unfamiliar names. **Script fallback** is the argument before a possible table lookup. **Local CSV** shows a matching entry in this file's `mp/zombiemode.csv`. The details explain whether editing changes the argument or sets the result after the lookup. Computed names and expressions are read-only. Runtime-generated names and indirect accesses cannot be reliably linked.

Additional controls for the starting round, health progression, spawn rates, perk prices and mystery box logic require recognized WaW script structures. **Dynamic** box prices come from the map or entity. The starting counter does not simulate earlier rounds. Purchase prompts may retain original prices. Gameplay balance and engine limits still require testing in the game.

### Dvar Explorer on WaW PS3

Load **Raw Files** or **Menus** and open **Inspect → Dvar Explorer**. Search by variable name or source file. Select a name to see its reads, writes, developer blocks, config commands and menu references. Double-click a file reference to open its source. The list reflects pending text edits when you return to the explorer.

**File default** summarizes explicit CFG declarations, direct script fallbacks and menu slider defaults. Ordinary writes appear in the reference list. **Multiple** indicates different values. A dash means the value is unknown or does not apply. The editor does not simulate execution order or read live game state.

For optional **Engine default** information, use **Load catalog…** with `server/dvar_catalogs/sp.json` or `server/dvar_catalogs/mp.json` from WaW Online Research. Select the correct executable for the file. **File + catalog** includes registrations absent from this FastFile. The catalog remains selected for the session until you clear or replace it. Many SP defaults are unknown.

Choose **Editable values**, select a literal assignment, enter a new value without quotes and click **Review edit…**. Applying the diff stages that occurrence in its raw file. Review or revert it in **Changes** and use **Save As** for a test copy. A change inside a disabled developer section leaves the section disabled. Menu references, catalog registrations and computed expressions are read-only here.

### Developer Content and Easter Eggs on WaW PS3

Load **Raw Files** and open **Inspect → Developer Content**. Filter by name, file or type. Double-click a row to jump to its source. The view scans the current GSC and CSC scripts for developer sections, disabled functions and initialization calls, debug settings and command switches. It also lists developer configuration files and DevGui bindings. Inspecting an entry never runs the command.

**Inspect → Easter Eggs** looks for potential sequences in all loaded scripts, including pending edits. Use the evidence filter to distinguish names suggesting secrets, named triggers with responses, and matching event names. These are leads. Ordinary gameplay may appear, and dynamically constructed sequences may be missed. The preview shows the calls and function body. Double-click a target or choose **Show on map** to center its marker when the current file contains matching entity data and a graphics world.

**Developer Content → Solo menu…** offers an experimental script edit when a compatible disabled initialization is present. Select the **Disabled initialization** row if there are several. The script identifies the provider script path. If the definition lives elsewhere, select a WaW PS3 FastFile or zone containing it. A suggested base filename is a convenience inferred from a patch name. The editor verifies the script path and checks the supported functions. Check the provider and actions in the review, especially when multiple maps use the same script path.

1. Open the file that supplies the mode script. A patch can override the base map. Review the proposed change, choose **Apply** to stage it in Changes and use **Save As** to make a separate offline test copy.
2. In solo play, hold Aim and Use together for about 0.6 seconds. Keep aiming and release Use. Tap Use to cycle, hold Use to run, or release Aim to exit. Normal inputs remain active. The available actions depend on the script. Perk triggers still depend on map availability and purchase rules.
3. Revert a pending edit in Changes or choose **Solo menu…** again to review removal. Keep the same provider available. Removal checks that the generated code matches its source. Saving a shorter script can retain unused space.

Menu support is narrower than discovery. Unrecognized commands remain available for inspection. Native DevGui availability and retail gameplay remain unverified. See [script discovery and restoration](ZoneFileFormat.md#script-discovery-and-restoration).

### GSC and CSC editing on WaW

Select a `.gsc` or `.csc` under **Raw Files**. The editor indexes the open FastFile's scripts, including pending changes and scripts hidden by the filename filter. The function list shows parameters and line numbers. Select a function to jump to its declaration.

| Shortcut | Action |
|---|---|
| **Ctrl+Space** | Show completions for the current prefix. Suggestions also appear while typing. Use the arrow keys to select, **Tab** or **Enter** to accept, and **Esc** to dismiss. |
| **F7** | Check the current script. Double-click a diagnostic to go to its location. |
| **F12** | Jump from a function name or callback to its definition, or from an include path to the referenced script. |
| **Shift+F12** | List uses of the selected function or include. Double-click a result to visit it. |
| **Alt+Left** | Return to the previous location in the open FastFile. |

Completion includes parameters, previously declared locals, language keywords, WaW native names, local and included functions, script paths and qualified calls such as `maps\mp\helper::start()`. Server and client scripts use separate file extensions and global bindings. Function references are linked by declaration, so an unrelated function with the same name in another script is excluded.

Use **Sources → Add reference FastFiles…** to index scripts from another WaW FastFile for the same platform. PS3 also accepts a zone. External definitions open read-only. **Sources** also lets you remove individual files. Missing scripts and conflicting versions are marked **Unverified**. Adding a source does not copy any scripts into the open file.

The optional [script assistant](../README.md#optional-script-assistant) defaults to the current script. With pending edits available, **Workspace** allows changes to multiple loaded scripts on PS3, Xbox 360, PC and Wii. Reference sources remain read-only. Each script must fit its explicit resize or fixed allocation. A resizable script with no explicit limit can grow on save. The editor checks the full batch before staging it. An incomplete Xbox 360, PC or Wii walk only allows questions.

Offline editor checks staged two scripts together on copies of PC `nazi_zombie_factory_patch.ff`, Xbox 360 `patch_mp.ff` and Wii `mp_makin.ff`. They verified rejection of a stale second edit, single-step undo and redo, Save As and the reopened script text. The checks used local proposals without a provider request.

Live diagnostics use the offline validator's parser. The editor attempts to continue at the next function after a syntax error. An incomplete declaration or unclosed block can limit navigation until fixed. Extra arguments can be valid in retail scripts and appear as warnings. Indirect calls, the active game mode and native signatures require runtime checks. Saving uses the normal FastFile verification workflow and does not run the game compiler.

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

Verification requires temporary disk space. It does not compile scripts, supply missing dependencies, renew signatures or guarantee an in-game load. Use the [offline validator](ZoneFileFormat.md#offline-fastfile-validation) for additional WaW PS3 and Xbox 360 checks.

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
