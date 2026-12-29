# Menu Parsing & Menus Tab

Notes on the editor's **Menus** tab and the WaW (CoD5) menu layout. See [block framing](ZoneFileFormat.md#block-framed-fastfiles) for WaW PS3 UI FastFiles.

## Menus tab

The WaW editor reads menu lists and items from verified asset ranges on PS3, Xbox 360, PC and Wii. PS3 also supports standalone menus. It resolves block 4 pointers to verified menu slots, including links between lists. Menu files expand to their window names. The item selector and the layout preview both open the selected item's read-only properties. The preview approximates screen placement from the stored rectangles and alignment fields.

Comma-prefixed menu names are references. Select one to preview its definition from the open FastFile or a companion file for the same platform. **Referenced by** identifies the file containing the link. **Defined in** identifies the file providing the preview, with its path and zone offset below.

The reference stores only a menu name. **Possible source (unverified)** identifies a candidate inferred from the menu path and game mode. The editor skips files it already loaded. For multiplayer, it suggests `common_mp.ff` first for in-game script menus and `ui_mp.ff` for front-end menus. Use **Search Folder…** to check the folder containing those files. **Defined in** shows a filename only after the editor finds a definition with the same menu name, ignoring case.

PS3 previews use the game's Cross and Circle textures for localized button codes `0x01` and `0x02`. **Layout guides** restores item boxes, initially hidden items, and the 640 × 480 safe area.

With guides off, click an in-game button to follow its saved `open` link when the destination is listed in the Menus tree. Use the in-game Back prompt, the toolbar's **Back** button, or **Esc** in the preview to return. Navigation is preview-only.

Controller presets, Sensitivity, Look Inversion, Target Assist, and Player Name Indicator update the preview's settings. Drag the Game Volume and Brightness sliders to change their preview values. Brightness also changes the preview's texture gamma. PS3 slider items (type 10) read the variable pointer at `+0x160` and the minimum, maximum, and default floats through the edit-field pointer at `+0x190`. **Reset preview** restores the defaults. Preview settings leave game profiles and FastFile bytes untouched.

Shader-backed windows multiply the decoded image by the window's stored foreground color and opacity. The PS3 `G8B8` remap (`0x01AAFE`) uses G for opacity and B for grayscale, including menu bars and highlight gradients.

The PS3 preview uses player one's stored visibility bit (`0x4` at item offset `+0x50`). It reads literals, Boolean settings, and supported variable comparisons in `visibleExp` (`+0x198`), and localizes literal strings from `textExp` (`+0x1A0`). Controller diagrams start at the preset that matches the registered default. Hover previews variable assignments and paired `show` and `hide` commands from the item's focus handlers (`+0x158` and `+0x15C`). Unsupported conditions use stored visibility.

Select a local definition and double-click a supported value in the property grid to edit the rectangle, six colors or full-screen flag. Enter four space-separated numbers for a rectangle or color. The color channels range from 0 to 1. Use 0 or 1 for full screen. The editor stages the changes until **Save** or **Save As**. Item fields, scripts, counts and external definitions remain read-only. Multiple slots can share one local definition. Editing it affects every slot that uses it.

## WaW menu binary layout (CoD5)

The table gives serialized sizes in bytes. The PC and Wii values reflect the loader walks through the available samples. Wii field meanings are inferred from those samples. The preview approximates the stored layout and does not run the game scripts.

| Record | PS3 and Xbox 360 | PC | Wii |
|---|---:|---:|---:|
| Window | 0xA8 | 0x9C | 0x5C |
| Menu including window | 0x138 | 0x120 | 0xC8 |
| Item including window | 0x1D8 | 0x178 | 0x120 |
| Rectangle including alignment | 24 | 24 | 20 |
| List box | 384 | 364 | 160 |
| Multiple choice | 392 | 392 | 100 |
| Edit field | 32 | 32 | 32 |
| Statement | 8 | 8 | 8 |
| Expression entry or key handler | 12 | 12 | 12 |

Offsets below are relative to the start of the specified menu or item. The four rectangle floats start at +4 on every platform. PC uses little-endian words. The consoles use big-endian words. PS3 and Xbox 360 have four dynamic flag and cursor slots, and PC has one of each.

| Field | PS3 and Xbox 360 | PC | Wii |
|---|---:|---:|---:|
| Foreground, background, border, outline | 0x64, 0x74, 0x84, 0x94 | 0x58, 0x68, 0x78, 0x88 | 0x48, 0x4C, 0x50, 0x54 |
| Menu full screen | 0xAC | 0xA0 | 0x60 |
| Menu item count | 0xB0 | 0xA4 | 0x64 |
| Menu focus and disabled colors | 0x104, 0x114 | 0xEC, 0xFC | 0xAC, 0xB0 |
| Menu item array pointer | 0x134 | 0x11C | 0xC4 |
| Item text pointer | 0x134 | 0xE0 | 0x88 |

Wii stores each color as four RGBA bytes. Edits round to the nearest 1/255. The full-screen flag occupies one byte at +0x60. The next three bytes are preserved. The other platforms use four floats per color and a 32-bit full-screen flag.

## Importing menu changes

The standalone **FastFile Converter** offers [Menu settings](SupportedFormats.md#import-into-a-target-copy) when the source and target base define matching WaW menus. It can transfer selected item properties, labels and action scripts, including differently sized inline text. The editor's direct property grid still limits edits to the menu window. See [matching rules and limitations](ZoneFileFormat.md#importing-menu-settings).

## WaW menu pointer validation

[PC and Wii](../FastFileLib/InlineAssetReader.Menus.cs) and [PS3 and Xbox 360](../FastFileLib/WaWPs3AssetReader.cs) follow the declared pointer arrays in loader order. A null slot is empty. Inline menu definitions follow the array. Shared slots resolve by their block 4 addresses. A shared string can name a local definition, as in the Wii `common_mp.ff` scoreboard. A comma-prefixed name still denotes an external definition. The editor keeps unresolved slots in the count and does not search for the next plausible header. See [fixed-layout saves](ZoneFileFormat.md#waw-fixed-layout-saves) for the non-PS3 writer.