# Supported Formats

## FastFile containers

[WaW editor coverage](#waw-editor-coverage-beyond-ps3) · [Patch conversion](#waw-patch-conversion) · [MW2 PS3](#mw2-ps3-notes) · [MW2 PC](#mw2-pc-notes) · [Compression](#platform-compression-formats) · [Asset IDs](#selected-asset-type-ids) · [Save limits](#save-verification-and-rebuild-limits)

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

Open one patch and select **Raw Files**. **Save** writes an offline `.mw3.zone` copy. Reopen it with **Open Zone File**. Edits must fit the original compressed allocation. **Export Content Only** works even when an edit exceeds it.

Compiled scripts are read-only. Signed FF output is unsupported. See [MW3 PS3 layout and extraction](MW3_PS3_FastFile_Format.md).

### Version IDs

| Game | Console | PC | Wii |
|------|---------|-----|-----|
| CoD4 | `0x00000001` | `0x00000005` | `0x000001A2` |
| WaW | `0x00000183` | `0x00000183` | `0x0000019B` |
| MW2 | `0x0000010D` | `0x00000114` | ➖ |
| MW3 | `0x00000070` (PS3 patches) | — | — |
| Ghosts | `0x0000022E` | — | ➖ |

### WaW Notes

- PS3 and Xbox 360 use the [WaW asset scan](ZoneFileFormat.md#waw-ps3-and-xbox-360-asset-scan) for inline script-string lists. The Tags view preserves indexes, and `ffcli report` shows platform-specific asset names. The unsigned console converter validates the asset table before remapping IDs.
- The editor uses [platform capabilities](../Call%20of%20Duty%20FastFile%20Editor/Models/WaWEditorCapabilities.cs) and per-record coverage. Hiding an asset type leaves the structural walk intact. Script navigation and gameplay tools use verified raw files. External script and model providers must match the open platform.

### WaW editor coverage beyond PS3

The local sample audit counted files whose reader reached every pool slot. Each complete file also passed a staged, unchanged FastFile round-trip with identical decompressed bytes. Multiple Xbox samples are variants of the same patch. These counts measure this collection only.

**Zone Header**, **File Report** and `ffcli zoneheader` use the same allocation checks. All 95 samples matched their payload lengths and block 4 sizes. All 74 Wii samples also matched block 7, including the 26 maps. **Declared only** identifies memory sizes that the reader did not verify. A layout warning can indicate an unsupported reference or a size mismatch. A verified header does not guarantee that the game will run the scripts.

| Platform | Complete walks | What the samples established | Remaining sample limits |
|---|---:|---|---|
| Xbox 360 | 4 / 4 | All 364 records in each multiplayer patch. The editor opened models and saved weapon fields and AI accuracy points. The test patch had 22 models and 55 weapons. | No full map sample tested |
| [PC](PC_WaW_FastFile_Format.md) | 17 / 17 | Includes `patch.ff` (214), `nazi_zombie_factory_patch.ff` (60) and `ui.ff` (2,402). | World samples limited to `credits.ff`, `intro_pac.ff` and `outro.ff` |
| [Wii](Wii_WaW_FastFile_Format.md) | 74 / 74 | Includes `common.ff` (6,028), `common_mp.ff` (6,263), `code_post_gfx.ff` (3,529) and `code_post_gfx_mp.ff` (3,822). | 26 maps with some missing draw data |

#### References, menus and playback

Counts include repeated assets. Reversal means the original decompressed bytes were restored. Offline checks establish storage behavior only.

| View | Supported operations | Sample evidence |
|---|---|---|
| [Graph](ZoneFileFormat.md#waw-dependency-graph) | Match named links against same-platform providers. | Editor and provider reads agreed across 95 files. PC resolved 165/419 links and Wii 2,626/5,088. Each Xbox patch had 2,617 links but no missing definitions supplied by the others. Synthetic tests cover a match and a block-size mismatch. |
| [Menus](Menu_Parsing.md) | Edit local rectangles, full-screen flags and colors. Shared slots change together. Items and scripts stay read-only. | Eight fields reversed on 899 definitions across 23 files (264 PC, 603 Wii, 32 Xbox). Excludes 58 shared slots and 73 references. |
| [Physics](ZoneFileFormat.md#waw-pc-and-wii-physics) | Edit named PC/Wii presets and active Wii constraint slots. | 90 presets and eight constraints reversed across 27 files. |
| Wii destructibles | Edit piece health and positive stage thresholds. Revert related thresholds together to preserve order. | 51 definitions in 14 files. All 266 nonempty primary stage links resolved. Reversed 126 health values and 127 thresholds. |

**Sounds** edits volume, pitch and distance on verified local variants. PS3, Xbox 360 and PC also expose probability and reverb send. Mix edits leave preview and export audio unchanged. Only PS3 searches MP3 packs.

| Platform | Variants reversed across 40 files | Audio exports |
|---|---:|---|
| Xbox 360 | 92 | 92 XMA1 variants, 17 distinct buffers per patch. Use an external player. |
| PC | 3,769 | Six WAV previews. No complete embedded clips found. |
| Wii | 102,269 | 4,602 WAV clips and 103 previews. Both `code_post_gfx` files contained driver tables. |

A `-preview.wav` contains only the embedded portion. The 2,037 Wii lists with shared names stayed read-only. Wii pack indexes expose hashes, offsets and sizes without verifying external archives.

**XAnims** searches same-platform providers. A compatible skeleton works without a mesh. **Events only** plays markers and **Edit frame rate** preserves event frames. The [pose decoder](../FastFileLib/WaWXAnimDecoder.cs) returned poses for 12/12 Xbox, 38/38 PC and 7,630/7,644 Wii clips. On Wii, 12 references in `pel1.ff` and `pel1a.ff` resolved to six definitions in `common.ff`. The five-frame `o_spiderhole_idle_lid` in `oki2.ff` and `oki3.ff` had only an end marker. Timing edits changed two words and reversed across 26 files (12 Xbox, 37 PC, 7,196 Wii).

#### Effects, images and materials

**Effects** edits local emitters and curves. For comma-prefixed references use **Find definition** or **Load materials** with same-platform files. Unknown pointers remain unresolved. Wii **Impact Effects** opens known surface and flesh slots.

- [Xbox 360](ZoneFileFormat.md#waw-xbox-360-effects) had one local effect per patch, `misc/fx_flare_sky_white_10sec_mp`, plus 67 references. Lifetime and color edits reversed on all six emitters in four variants.
- [PC and Wii](ZoneFileFormat.md#waw-pc-and-wii-effects) reversed timing and wind on 10,131 emitters and color edits on 9,919 curves across PC `credits.ff` and 28 Wii files.

**Images → Replace from PNG** requires a complete walk, local pixels and mip-0 dimensions. Select a cube face when applicable. Review the encoded preview. Saving regenerates that face's mips within its allocation and affects every use. Export individual faces or mips as PNG.

| Image checks | [PC](PC_WaW_FastFile_Format.md#pc-materials-and-images) | [Wii](Wii_WaW_FastFile_Format.md#wii-materials-and-images) |
|---|---:|---:|
| Images replaced / files | 20 / 7 | 7,595 / 55 |
| Named references | 61 | 191 |

All 49,028 levels decoded. Reopened faces matched their previews and unrelated bytes stayed unchanged. PC had 520 definitions without pixels. **Images → Load PC textures** supplies [external IWI pixels](PC_WaW_FastFile_Format.md#external-pc-textures) for previews and exports only.

**Wii fonts** use **Load atlas** for external materials. With `code_post_gfx.ff`, 18 normal and 17 glow atlases resolved. The glow binding for `fonts/smallDevFont` in `code_post_gfx_mp.ff` remains unknown.

**Materials** exports a ZIP with packed records, assignments in `materials.json` and available 2D base textures. Search by owner, name or offset. **Assignments** requires a compatible earlier target. Storage compatibility does not guarantee a visual match.

- [Xbox 360](ZoneFileFormat.md#waw-xbox-360-material-and-techset-references) has references only in these samples. Each patch had 16 TechSets and 41 materials with 286 uses (81 menu, 5 effect, 22 model, 178 weapon). Reversed 94 weapon icon and 72 menu background assignments per patch. Icons keep ratios. Backgrounds require the same item type.
- [PC and Wii](ZoneFileFormat.md#waw-pc-and-wii-materials-and-images) support packed assignments, shader constants, filter and clamp settings, sort key and atlas dimensions. Edits to a definition affect all uses. Inline assignments, shared slots and font atlases stay read-only. The preview does not execute game shaders.

| PC and Wii checks | PC | Wii |
|---|---:|---:|
| Read-only TechSets / inline passes | 431 / 3,380 | 1,233 / 1,846 |
| Samplers / headers reversed | 1,550 / 407 in 15 files | 19,423 / 12,237 in 55 files |
| Vectors tested / materials | 1,218 / 242 in 8 files | 16,571 / 10,879 in 30 files |

**Open TechSet** shows technique slots, passes and state indices. All 8,332 local links matched populated slots for nonempty states. Another 4,651 linked to named references. One unnamed Wii vector stayed read-only. Reversing 109 assignments across 9 PC and 30 Wii files restored the original bytes (31 XModels, 25 worlds, 24 effects, 18 weapons, 11 menus).

#### Models and maps

**XModels** on PC and Wii preview geometry from verified records. After a complete allocation walk, the viewer can also use earlier vertex, index, bone and skin arrays at verified packed addresses. The viewer and GLB exporter use available color maps on surfaces with decoded UVs. An export needs a complete surface or level of detail. Skinning also requires a complete bind pose and usable weights across the selection. Other exports stay static. Animation playback omits surfaces with unresolved weights.

| Local sample set | Models with geometry | Drawable surfaces with weights | Models exported with a skeleton | Textured surfaces before loading external files |
| --- | ---: | ---: | ---: | ---: |
| 17 PC files | 233 of 233 | 2,961 of 2,961 | 233 | 0 |
| 74 Wii files | 3,661 of 3,689 | 10,628 of 10,636 | 3,657 | 8,010 |

Counts include repeated records across files. The GLB check used the first complete LOD of each drawable model. It also produced skinned exports for all 88 Xbox 360 model records across four variants of the same patch. The [Wii skin program](Wii_WaW_FastFile_Format.md#wii-skin-program) resolves weights for GX positions split by UVs, normals or color. Eight drawable Wii surfaces with multiple rigid groups still lack a verified mapping.

Set `WAW_PC_SAMPLES` to the directory containing the PC FastFiles to run the optional PC round-trip tests. Set `WAW_WII_SAMPLES` to a folder containing `ber1.ff` and `mp_makin.ff` to test destructible, navigation and light edits on temporary Wii copies. Use `ffcli report sample.ff --asset-ranges` for a specific file. A verified range establishes the serialized boundary. Many such records still need field decoding, preview support or an editor. [Boot diagnostics](ZoneFileFormat.md#offline-fastfile-validation) support PS3 and Xbox 360. Signed Xbox 360 containers get partial checks after decompression. PC and Wii use their existing structural readers.

**Map Editor → Scene** automatically selects geometry on WaW and MW2. **High detail** prefers the first complete LOD. **Surface detail** controls material effects. WaW GLB exports use the selected geometry and include hidden props.

| [PC and Wii map tools](ZoneFileFormat.md#waw-pc-and-wii-map-records) | Action and limit |
|---|---|
| Navigation | Remove or restore one outgoing link. The reverse direction is independent. Unverified graphs stay read-only. |
| Lights | Select a marker or list entry. Directional lights have no marker. Edits do not rebake lighting. Also available on PS3. |
| Edit props | Move, rotate or uniformly scale. **Linked** moves a matching Wii collider. **Visual only** leaves collision unchanged. Ambiguous matches block editing. Removal requires PS3. World brushes and visibility cells stay fixed. |
| Player clips | Toggle player collision without changing other flags. **All player clips** includes mixed-use brushes. Resizable boxes can shrink. |
| First person | Fly above open ground, then choose **Walk**. Press **I** to inspect an obstruction. Pending clips count. Moving objects and scripts are excluded. |
| Move entity | Drag a marker or enter coordinates that fit the existing text. Only the stored origin changes. |

**Map evidence** covers three PC and 26 Wii maps. World meshes are read-only. Previews omit baked lighting and local brush models. Some Wii meshes exceed stored bounds, especially ships in `credits.ff`.

| Check | Result |
|---|---|
| Geometry | 85,108 transforms resolved, 84,986 drawn. The remaining 122 Wii placements lacked inline display lists. |
| Wii `mp_makin.ff` | 506/1,847 world surfaces (20,568 triangles), 1,735 props (239,971 triangles). 1,328 grouped surfaces lacked draws and 13 needed transforms. GLB used 100 textures on 250,292 triangles. Collision had 42,230 triangles and 5,443 brushes. |
| PC `credits.ff` | Eight surfaces (124 triangles), 33 props (191,970 triangles), 34 brushes and 28 entities. |
| Navigation | 23 Wii maps, 34,112 nodes, 302,291 directed links, 8,792 reversed. PC `credits.ff` had 26 nodes without links. PC edits have synthetic coverage only. |
| Lights | Color edits reversed on 589 lights (29 directional, 520 spot, 40 point). PC had directional lights only. Wii attenuation references need external pixels. |
| Placements | Tested translation then combined transforms on 85,074 placements in 25 maps, including 39,842 linked Wii colliders. Excluded 34 conflicting scales. |
| Walk | Movement checked on 29 maps. Toggling 121 clips changed standing positions on 25 maps. PC covered brushes only. Wii decoded 39,444/39,876 static colliders, including all 1,320 on Makin. Missing draws (356), inconsistent counts (42) and transform mismatches (34) can leave passable props. |
| Clips | 44,817 brushes reversed on 25 maps. Wii reopened 1,726 smaller boxes. PC `credits.ff` had three mixed-use brushes. PC resizing has synthetic coverage only. |
| Origins | Reversed 27 moves on PC `credits.ff` and one each on `intro_pac.ff` and `outro.ff`. Longer coordinates tested on the first two. No Wii sample had inline entity text. Wii edits have synthetic coverage only. |

#### Weapons and saves

**Weapons** supports up to 389 fixed fields on Xbox 360 and 392 on PC and Wii. These include ammo, damage, timing, fire mode, recoil, spread, hit multipliers and surface bounce. Unknown values stay locked. Changing a weapon type does not supply any extra assets it may need. Open a weapon, change a value, choose **Apply changes**, then use **Review changes** to compare or revert individual fields before saving. **Preview & links** can display embedded models and models from the same platform. Missing names and unresolved providers can limit previews. Animation links use the same XAnim player.

**AI accuracy** lets you adjust individual X/Y points in Xbox 360 and Wii weapons. **Flame tables** lets you edit 106 parameters per resolved Wii table. The editor shows shared users and asks before applying a change to all of them. PC accuracy data is read-only pending a real sample. Neither table tab appears when the corresponding data is absent.

**Bindings** lets you change populated hide tags, notetrack sound keys and sound values. Each list offers names used in that role by a weapon in the same file. Check that the key matches the animation event and that the sound is available in game. Xbox 360 and Wii samples also had editable **Bounce sounds**. Wii flame sounds appear under **Flame tables**. The editor lists other weapons that share the selected table and asks before applying a shared change.

**Reassign links** lists existing weapon references. An editable dropdown reuses an earlier binding of the same asset type in the file. Models and linked weapons also have to match the slot role. These choices can point to external resources. **Preview & links** can look for the definition in another FastFile. Seeing a name in the dropdown does not establish that the resource is available or will work with the current weapon. Material changes use the Materials editor.

Offline checks changed and reversed 281,972 header values on 721 named weapon records across 31 FastFiles and 7,098 distinct accuracy and flame values in 22 of those files. Every reversed zone matched the original bytes. A separate check saved and reopened 103 [weapon link changes](ZoneFileFormat.md#native-weapon-links) across 30 files. The Xbox 360 total includes four variants of the same patch. All 500 Wii weapons resolved, including 33 that reused an earlier name. PC coverage comes from the single `syrette` definition in `patch.ff`. See [fixed-layout saves](ZoneFileFormat.md#waw-fixed-layout-saves) for scope and limits.

**Save** and **Save As** verify [fixed-layout changes](ZoneFileFormat.md#waw-fixed-layout-saves). Check **Resizable** or **Fixed size** before editing. Variable-length [table cells](ZoneFileFormat.md#waw-string-tables) and raw files require verified allocations and references. Some PC and Wii files allow only same-length cells or resizing a final inline raw file run.

Script Save As checks covered Xbox 360 `patch_mp.ff`, Wii `common_level_temp.ff`, `common_mp.ff`, `mp_makin.ff` and the PC patches. Checks covered reload and unrelated bytes.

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

The [IW4 reader](IW4_Zone_Read_Path.md#mw2-ps3-coverage-and-limits) reached payload end on [12 samples](MW2_PS3_Asset_Coverage.md), including Rust and Boneyard. The registry covers 37 of 42 IDs. Ten readers have synthetic coverage only.

| View | Operations and limits |
|---|---|
| [Raw Files](MW2_PS3_FastFile_Format.md#editing-raw-files) | Text edits stay pending. Injection saves immediately. Saving requires a complete walk. Resize only a trailing inline raw run. Add paths only in raw-only zones with a verified footer. |
| [Asset Pool](MW2_PS3_FastFile_Format.md#restructuring-localized-strings-and-string-tables) | Export localized strings and string tables as JSON. Self-contained pools allow structural edits. Mixed zones allow limited trailing replacements. |
| [Weapons](IW4_Zone_Read_Path.md#ps3-gameplay-fields) | Review **Changed fields**, apply and save. Shared definitions, stored links and unknown bytes stay locked. |
| [Menus](IW4_Zone_Read_Path.md#ps3-menu-backgrounds) | Keep `code_post_gfx_mp.ff` beside `patch_mp.ff`. **Search Folder** accepts named PNGs. Multiplayer state is static. Estimated backgrounds and untranslated keys affect previews only. |
| [Map Editor](IW4_Zone_Read_Path.md#mw2-ps3-map-editor-tools) | Paired multiplayer maps with complete LARGE replay support entity moves, player clip toggles, box shrinking and static prop transforms. **Entity browser → Show on map** sets the starting point. |
| [Scene](IW4_Zone_Read_Path.md#complete-scene) | Direct3D 11 supports Fly and approximate Walk. **High detail** controls geometry. **Surface detail** controls materials. Lights are read-only. Boneyard glass appears under **Scene details**. |
| [Textures](IW4_Zone_Read_Path.md#ps3-color-map-previews) | Search beside the FF or in `images` and `textures`. **Texture folder** searches recursively for named PNGs or expanded streams. Disable **Preview colors** to hide estimates. Retail archive compression remains unverified. |
| [Sounds](IW4_Zone_Read_Path.md#ps3-sound-playback) and [XAnims](IW4_Zone_Read_Path.md#ps3-animation-playback) | Play or export embedded MP3s. External ranges need a matching archive. Animation uses a matching local skeleton or shows track values. Both views are read-only. |
| [Entities](IW4_Zone_Read_Path.md#ps3-map-entities-and-triggers) and [collision](IW4_Zone_Read_Path.md#ps3-collision-preview) | Inspect trigger bounds, brush materials, [static collision LOD](IW4_Zone_Read_Path.md#ps3-static-collision-lod) and [initial dynamic placements](IW4_Zone_Read_Path.md#ps3-dynamic-entities). |
| [Graphics World](IW4_Zone_Read_Path.md#ps3-graphics-world-preview) | Inspect baked lighting, UVs and [reflection probes](IW4_Zone_Read_Path.md#reflection-probes-and-static-prop-lighting). Prop lighting is approximate. |
| [Images](IW4_Zone_Read_Path.md#ps3-images-and-streaming-metadata) | Export inline faces and mips as PNG. Search roles, material links and stream entries. [Shared image hints](IW4_Zone_Read_Path.md#shared-image-references) remain distinct from verified links. |
| [XModels](IW4_Zone_Read_Path.md#physical-allocations-and-xmodel-previews) | 570/585 sampled models had drawable surfaces. Inspect LODs, UVs and [material handles](IW4_Zone_Read_Path.md#shared-material-handles-in-large). The viewer labels [inferred geometry](IW4_Zone_Read_Path.md#shared-xmodel-geometry-in-large) and skips ambiguous buffers. |

The CLI separates typed aliases from inferred links. External image ranges require a matching original FF table. The PHYSICAL estimate does not establish the other block sizes.

### MW2 PC Notes

[MW2 PC](MW2_PC_FastFile_Format.md) uses little-endian fields and a nine-byte preamble. At `0x15`, unsigned files contain zlib and signed files contain authenticated chunks. Saves produce unsigned files.

| Layout | Header | Pool slot | Editing |
|---|---:|---:|---|
| Classic | 56 bytes | 8 bytes | Raw files and localized strings |
| [Steam 64-bit](MW2_PC_FastFile_Format.md#steam-64-bit-zone-layout) | 72 bytes | 16 bytes | [Verified inline raw text](MW2_PC_FastFile_Format.md#editing-steam-64-bit-raw-files) in unsigned files only |

The 64-bit viewer supports selected sound, geometry, material, light, navigation and entity records. Shared pointers may remain unresolved.

### Ghosts (IW6) Notes

[PS3 extraction](Ghosts_Extraction_Howto.md) supports patch and base FFs. The editor lists pool records and recovered raw, compiled script and Lua files. [Ghosts layouts](Ghosts_FastFile_Format.md) differ from MW3 despite the shared `IWffS100` marker. No save support or other platforms verified.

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
| MW2 | Block (raw deflate) | Unsigned zlib / signed chunks | Single stream (unsigned) / **Authed chunks (signed)** ² | ➖ |
| MW3 patches / Ghosts | Raw DEFLATE blocks, read only | — | — | — |

¹ Verified directly for WaW PC, WaW Wii, and CoD4 Wii (Reflex Edition) against retail samples and in-game loads. CoD4 PC presumed same shape but no samples available to confirm.

² MW2 PC ships in two flavors: unsigned SP files use a plain single zlib stream at file offset `0x15`; signed multiplayer/patch files use Infinity Ward's "authed chunks" format with 8KB chunks in groups of 257 (1 hash chunk skipped + 256 data chunks fed to one zlib stream).

### Block vs Single Stream vs Authed Chunks

- **Block compression**: Data split into 64KB chunks, each compressed separately with 2-byte length prefix.
- **Single stream**: Entire zone compressed as one continuous zlib stream.
- **Authed chunks** (signed MW2 PC and Xbox 360): Same logical zlib stream as "single stream", but split into 8KB chunks for incremental SHA-256 authentication. Every 257th chunk holds the hash table for the next 256 data chunks.

### Header Formats

| Format | Magic | Description |
|--------|-------|-------------|
| Unsigned | `IWffu100` | Standard format for PS3, CoD4/WaW PC, unsigned Xbox 360, MW2 PC SP files |
| Signed | `IWff0100` | Xbox 360, MW2 PC, MW3 PS3 and Ghosts PS3. Check version and byte order. |
| PS3 inner marker | `IWffS100` | MW3 patches and Ghosts. Uppercase S. |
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
| Other layouts | Check the [reader table](ZoneFileFormat.md#pool-identity-and-coverage) for platform-specific coverage. An unsupported body stops the sequential walk. |
| MW3 PS3 | [Leading raw and compiled scripts](MW3_PS3_FastFile_Format.md). Additional raw text candidates have unverified pool links. |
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

**WaW PS3 and Xbox 360** support verified extensionless and empty raw files. Save pads shorter text and resizes larger edits. **Resize Raw File** sets an explicit allocation. **Transfer Space Between Files** moves trailing zero padding. Resizing preserves record order and updates known block 4 pointers. Require a complete walk and, on Xbox 360, verified allocations and references. Xbox map files remain untested.

**Save As first.** [PS3 injection](WaW_PS3_Editing.md) saves an existing path immediately. [Asset Pool changes](ZoneFileFormat.md#changing-the-waw-ps3-asset-pool) prompt before saving and reloading.

**WaW PC and Wii** support resizing across the pool with a verified [block 4 layout](ZoneFileFormat.md#waw-fixed-layout-saves). Wii maps also require matching collision allocations. Otherwise only a verified final run of inline raw files can resize. Check **Resizable** or **Fixed size** and the block checks in **Zone Header**.

| Samples | Resizable raw files |
|---|---|
| PC | Factory 50, Asylum 19, `patch.ff` 23, `credits.ff` 13, `intro_pac.ff` and `outro.ff` one each |
| Wii | `code_post_gfx.ff` 144, `code_post_gfx_mp.ff` 120, `common.ff` 59, `common_mp.ff` 160, `ber1.ff` 55, `mp_makin.ff` 32 |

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
- Classic PC editing differs from [Steam 64-bit](#mw2-pc-notes). Verify the layout before saving.
- Unusual localized string encodings may parse incorrectly.

---

## File Format Reference

- [Zone layouts, block framing and the WaW console scan](ZoneFileFormat.md)
- [WaW PC](PC_WaW_FastFile_Format.md) and [WaW / CoD4 Wii](Wii_WaW_FastFile_Format.md)
- [MW2 PS3](MW2_PS3_FastFile_Format.md) and [MW2 PC](MW2_PC_FastFile_Format.md)

## References

- [ZoneTool](https://github.com/ZoneTool/zonetool) - Reference for compression formats
- [COD Research Wiki](https://codresearch.dev/)
