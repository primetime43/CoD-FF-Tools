# Menu Parsing & Menus Tab

Notes on the editor's **Menus** tab and the WaW (CoD5) menu layout. See [block framing](ZoneFileFormat.md#block-framed-fastfiles) for WaW PS3 UI FastFiles.

## Menus tab

On WaW PS3, the editor reads menu lists, standalone menus, and items from verified asset ranges. It resolves block 4 pointers to verified menu slots, including links between lists. Menu files expand to their window names. The item selector and the layout preview both open the selected item's read-only properties. The preview approximates screen placement from the stored rectangles and alignment fields.

Comma-prefixed menu names are references. The tree shows the target name and marks the entry as a reference. Selection previews a matching definition within the open FastFile when available. The static preview keeps authored item dimensions and does not evaluate scripts or runtime visibility.

The menu properties grid exposes supported fixed fields, including rectangles and colors, for in-place edits. Counts, item fields, and menu references are read-only. PS3 menu candidates found beyond the verified asset ranges are view-only. Xbox 360 and PC WaW use the existing layout-specific scanner. MW2 uses its own menu reader.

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
