# WaW menu parsing

The editor reads verified menu lists on PS3, Xbox 360, PC and Wii. PS3 also supports standalone menus and verified block 4 links between lists. See [PS3 UI block framing](ZoneFileFormat.md#block-framed-fastfiles).

## Menus tab

- **Find a definition.** A leading comma marks a reference. **Referenced by** names the owner. **Defined in** requires a case-insensitive name match in a same-platform provider. **Possible source** is a hint. Use **Search Folder** with `common_mp.ff` for in-game menus or `ui_mp.ff` for front-end menus.
- **Preview.** With guides off, follow listed `open` links and return with **Back** or Esc. **Layout guides** reveals hidden items and the 640 × 480 safe area. Controller settings, volume and brightness affect the preview only. **Reset preview** restores defaults.
- **Edit.** Double-click a local rectangle, one of six colors or the full-screen flag. Enter four space-separated numbers for a rectangle or color (channels 0–1), or 0/1 for full screen. Save applies to every slot sharing the definition. Items, scripts, counts and external definitions stay read-only.

### PS3 preview fields

| Item offset | Use |
|---|---|
| `+0x50` | Player-one visibility bit `0x4`. Fallback for unsupported conditions |
| `+0x158`, `+0x15C` | Focus handlers for variable assignments and paired show/hide commands |
| `+0x160`, `+0x190` | Type 10 slider variable and edit field with minimum, maximum and default floats |
| `+0x198` | Visibility literals, Boolean settings and supported comparisons |
| `+0x1A0` | Localized text literals |

Cross and Circle use localized codes `0x01` and `0x02`. Shader windows multiply foreground color and opacity into the image. The `G8B8` remap `0x01AAFE` uses G for opacity and B for grayscale.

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
