# Menu Parsing & Menus Tab

Notes on the editor's **Menus** tab and the WaW (CoD5) menu layout. See [block framing](ZoneFileFormat.md#block-framed-fastfiles) for WaW PS3 UI FastFiles.

## Menus tab

On WaW PS3, the editor reads menu lists, standalone menus, and items from verified asset ranges. It resolves block 4 pointers to verified menu slots, including links between lists. Menu files expand to their window names. The item selector and the layout preview both open the selected item's read-only properties. The preview approximates screen placement from the stored rectangles and alignment fields.

Comma-prefixed menu names are references. Select one to preview its definition from the open FastFile or a companion file. **Referenced by** identifies the file containing the link. **Defined in** identifies the file providing the preview, with its path and zone offset below.

The reference stores only a menu name. **Possible source (unverified)** identifies a candidate inferred from the menu path and game mode. The editor skips files it already loaded. For multiplayer, it suggests `common_mp.ff` first for in-game script menus and `ui_mp.ff` for front-end menus. Use **Search Folder…** to check the folder containing those files. **Defined in** shows a filename only after the editor finds a definition with the same menu name, ignoring case.

PS3 previews use the game's Cross and Circle textures for localized button codes `0x01` and `0x02`. **Layout guides** restores item boxes, initially hidden items, and the 640 × 480 safe area.

With guides off, click an in-game button to follow its saved `open` link when the destination is listed in the Menus tree. Use the in-game Back prompt, the toolbar's **Back** button, or **Esc** in the preview to return. Navigation is preview-only.

Controller presets, Sensitivity, Look Inversion, Target Assist, and Player Name Indicator update the preview's settings. Drag the Game Volume and Brightness sliders to change their preview values. Brightness also changes the preview's texture gamma. PS3 slider items (type 10) read the variable pointer at `+0x160` and the minimum, maximum, and default floats through the edit-field pointer at `+0x190`. **Reset preview** restores the defaults. Preview settings leave game profiles and FastFile bytes untouched.

Shader-backed windows multiply the decoded image by the window's stored foreground color and opacity. The PS3 `G8B8` remap (`0x01AAFE`) uses G for opacity and B for grayscale, including menu bars and highlight gradients.

The PS3 preview uses player one's stored visibility bit (`0x4` at item offset `+0x50`). It reads literals, Boolean settings, and supported variable comparisons in `visibleExp` (`+0x198`), and localizes literal strings from `textExp` (`+0x1A0`). Controller diagrams start at the preset that matches the registered default. Hover previews variable assignments and paired `show` and `hide` commands from the item's focus handlers (`+0x158` and `+0x15C`). Unsupported conditions use stored visibility.

The menu properties grid exposes supported fixed fields, including rectangles and colors, for in-place edits. Counts, item fields, and menu references are read-only. The PS3 viewer gets menu definitions from verified asset ranges. Xbox 360 and PC WaW use the existing layout-specific scanner. MW2 uses its own menu reader.

## WaW menu binary layout (CoD5)

Authoritative source: `Menu Asset (WaW)` and `MenuFile Asset` pages on codresearch.dev. Key sizes (PS3/Xbox 360 console first, PC in parentheses when different):

| Struct | Console | PC | Diff |
|---|---|---|---|
| `windowDef_t` | 168 bytes (0xA8) | 156 bytes (0x9C) | `dynamicFlags[4]` vs `[1]` |
| `menuDef_t`   | 312 bytes (0x138) | 288 bytes (0x120) | windowDef diff + `cursorItem[4]` vs `[1]` |
| `itemDef_s`   | 472 bytes (0x1D8) | (unverified — IW4 PC has different `textRect`/`cursorPos` slot counts) | — |
| `rectDef_s`   | 24 bytes (4 floats + 2 ints) | same | identical |
| `statement_s` | 8 bytes (count + entries ptr) | same | identical |
| `ItemKeyHandler` | 12 bytes | same | identical |
| `listBoxDef_s` | 384 bytes | unverified | — |
| `multiDef_s`   | 392 bytes (32+32 string ptrs, 32 floats, count, strDef) | same | identical |
| `editFieldDef_s` | 32 bytes | same | identical |
| `expressionEntry` | 12 bytes (type + 8-byte union) | same | identical |

PC menuDef field offsets diverge from console after `staticFlags` (0x4C):
- Console nextTime at 0x60, PC at 0x54 (−12)
- Console fadeCycle at 0xC8, PC at 0xB0 (−24)
- Console items at 0x134, PC at 0x11C (−24)

`Cod5MenuDeserializer.Offsets` (nested struct) computes all field offsets from the `isPC` flag using two shift constants (−12 after windowDef, −24 after cursorItem).

## WaW menu pointer validation

The menu scanner accepts `0` as null and `0xFFFFFFFF` as inline. It also accepts plausible high-bit-set values during its struct-fit check. That check only screens candidates. The high-bit-set value needs field-specific loader evidence before it can be used to resolve a serialized reference.
