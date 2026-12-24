# CoD FastFile Tools

Tools for extracting, editing, and building Call of Duty FastFile (.ff) archives.

## Supported Games

The tools cover CoD4, WaW, MW2 and read-only Ghosts PS3 extraction. Editing support varies by game, platform and asset type. See [Supported Formats](docs/SupportedFormats.md) for the current matrix and the [WaW zone map](docs/ZoneFileFormat.md#waw-ps3-and-xbox-360-asset-scan) for console asset scanning and script-string indexes.

## Asset Support

| Support Level | Asset Types | What You Can Do |
|---------------|-------------|-----------------|
| **Full** | `rawfile`, `localize`, `weapon` | Parse, view, edit, and save changes |
| **Partial** | `menufile` (MenuList) | Preview supported menu layouts and edit fixed fields such as rectangles and colors. |
| **View Only** | `stringtable`, `xanim`, `material`, `techset`, `image`, `col_map_sp`, `col_map_mp` | Parse and view content, but cannot edit |
| **Detected** | All others (xmodel, sound, fx, etc.) | Shows in asset pool list, no parsing/editing |

> **Note**: Full asset list per game available in [docs/SupportedFormats.md](docs/SupportedFormats.md)

### What Each Level Means

- **Full**: These assets can be fully modified. RawFiles include GSC scripts, vision files, configs, etc. Localize entries are the in-game text strings.
- **Partial**: The editor parses and displays the asset, exposing select fields for editing, but the asset cannot be reconstructed from scratch on save.
- **View Only**: The editor can parse and display these, but saving changes isn't supported yet.
- **Detected**: The editor recognizes these asset types and shows them in the asset pool, but cannot parse their internal structure.

> When a zone is rebuilt (e.g. after a raw file size change), only `rawfile` and `localize` assets are preserved — all other types are lost. The editor warns before rebuild if unsupported types are present.

## Tools

| Tool | Description |
|------|-------------|
| FastFile Editor | Edit raw files, localized strings, weapons, and menus inside existing FastFiles. Async loader with drag/drop, File Report viewer, and a logging tab. |
| FastFile Compiler | Build new FastFiles from scratch using raw files and localized strings. Platform dropdown for PS3 / Xbox 360 (signed or unsigned) / PC / Wii. |
| FastFile Converter | Patch compatible same-layout zones or rebuild rawfile and localize assets for the target platform |
| FastFile Extractor | Simple extract/repack utility for zone files |
| FastFile CLI (`ffcli`) | Command-line tool for FastFile/zone operations |
| FastFile Validator (`FastFileValidatorGUI` and `ffvalidate`) | Check unsigned WaW PS3 FastFiles and zones, script syntax and external references |

**Choose Asset Tabs** opens with the source file. **Viewer** indicates a dedicated view or inspector, and **Asset list** shows pool entries for that type. Your selection controls the tabs, and the Asset Pool keeps all entries.

### Validate FastFiles

Open **FastFileValidatorGUI.exe** or choose **Tools → Validate FastFile…** in the editor. Select one saved WaW PS3 FastFile or zone and click **Validate**. The editor preselects the open file. Dropping a file onto the standalone executable starts the check immediately.

**Overview** shows errors, warnings, memory blocks checked and checks that remain incomplete. Select **All results** to see how much space each of the seven PS3 memory blocks requires and how much the zone header declares. It also shows how many pointers resolved to earlier asset records, nested definitions and shared data buffers. **Save JSON…** exports the full report.

Choose **Script checks** for GSC and CSC diagnostics or **Errors only** to focus on failures. Each source diagnostic shows the FastFile or zone, script path, line and column, reason, and a caret under the relevant source text. Filtering keeps the message and source together. These offline checks do not run the retail compiler.

To resolve external assets and scripts, choose **Game folder…** or drop a folder into the validator. Each validation searches that folder and its subfolders for compatible WaW PS3 FastFiles. The standalone window and editor remember the same folder until you choose **Clear folder**. **All results** shows which files were used. A partial game folder is fine.

Under **Show optional checks**, add companion files manually to supply missing files or pick between duplicate copies. You can also select the source zone to check a rebuilt FastFile against it. Both checks are optional.

The CLI accepts a folder per run, for example `ffvalidate patch_mp.ff --game-folder "D:\WaW\USRDIR" --json`.

Run `dotnet run --project FastFileValidatorGUI` from source or use `dotnet run --project FastFileValidator -- patch_mp.ff --json` for the CLI. The checks run offline. See [validator coverage and limitations](docs/ZoneFileFormat.md#offline-fastfile-validation) for provider setup, exit codes and script coverage.

### Compare FastFiles

In the editor, open **Tools → Compare FastFiles** and select the original and patch archives. Raw files are matched by path. Select a changed GSC or other text file for a side-by-side line diff, then use **Previous change** and **Next change** to move between change blocks. Binary entries show their byte counts and comparison status. **Base only** means the patch has no matching entry in the scan.

For WaW PS3 pairs, select a menu list to compare its definitions and references by name. Double-click a menu entry to inspect decoded item, layout, text, and action changes. Other packed assets show comparison status and size. A packed-byte difference can include changes to serialized pointers. Both input files stay untouched.

## Screenshots

<details>
  <summary>FastFile Editor v2.0.0</summary>
  <p>Main Window with a loaded file</p>
  <img src="https://github.com/user-attachments/assets/9c476da4-8081-4479-96fe-46ae208b5edf" alt="Main Window with a loaded file">
  <p>String Tables</p>
  <img src="https://github.com/user-attachments/assets/6c14f173-cec4-40d2-892a-c626ccace509" alt="String Tables">
  <p>Localized String Assets</p>
  <img src="https://github.com/user-attachments/assets/4c29c5d4-7fae-4364-a0c4-12a93e0ab05d" alt="Localized String Assets">
  <p>Asset Pool Records</p>
  <img src="https://github.com/user-attachments/assets/866f50ff-dd3e-46c7-834e-984eb28eb81e" alt="Asset Pool Records">
  <p>Zone Header Addresses</p>
  <img src="https://github.com/user-attachments/assets/34e82bdc-37d3-4982-859c-9da1f85ef97" alt="Zone Header Addresses">
  <p>Tags</p>
  <img src="https://github.com/user-attachments/assets/bfef9118-3ef1-4c58-a7a1-109775bbea73" alt="Tags">
</details>

<details>
  <summary>FastFile Editor v1.0.0</summary>
  <p>Main Window with a loaded file</p>
  <img src="https://github.com/primetime43/CoD-FF-Tools/assets/12754111/9ae17ce3-1fb3-4d5d-86a7-f3e3d7ba23d0" alt="Main Window with a loaded file">
  <p>Edit Toolstrip Window</p>
  <img src="https://github.com/primetime43/CoD-FF-Tools/assets/12754111/b22d4af8-f4cf-411e-97ff-b6981d170ec5" alt="Edit Toolstrip Window">
  <p>Tools Toolstrip Window</p>
  <img src="https://github.com/primetime43/CoD-FF-Tools/assets/12754111/b3c3e4c6-a73d-42ea-8bb6-504d542524f6" alt="Tools Toolstrip Window">
  <p>File Structure Info Window</p>
  <img src="https://github.com/primetime43/CoD-FF-Tools/assets/12754111/59a0aaad-3be6-43c5-b6a7-ca67a793d8a0" alt="File Structure Info Window">
</details>

## Requirements

[.NET 8.0 Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)

## Download

Grab the latest build from [Releases](https://github.com/primetime43/CoD-FF-Tools/releases).

## Project Layout

| Project | What it does |
|---------|--------------|
| FastFileLib | Core library - compression, decompression, zone build/patch/save, format detection |
| FastFileLib.WinForms | Shared WinForms helpers used by every GUI |
| Call of Duty FastFile Editor | Main editor GUI |
| FastFileCompilerGUI | FastFile creation GUI |
| FastFileConverterGUI | Platform conversion GUI |
| FastFileExtractor | Extract/repack GUI (FF ⇄ zone) |
| FastFileCLI | Command-line tool (`ffcli`) for FastFile/zone operations |
| FastFileValidator / FastFileValidatorGUI | CLI and Windows entry points for the shared validator |
| FastFileCLI.Tests | xUnit test suite for the CLI |

## Contributing

Found a bug or want to add something? Open an issue or PR.

## Credits

**primetime43** - Author

Thanks to:
- BuC-ShoTz
- aerosoul94
- EliteMossy
- Fixed Username (testing)
