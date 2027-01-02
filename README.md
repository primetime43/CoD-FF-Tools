# CoD FastFile Tools

Tools for extracting, editing, and building Call of Duty FastFile (.ff) archives.

## Supported Games

The tools cover CoD4, WaW, MW2, MW3 PS3 patches and read-only Ghosts PS3 extraction. Editing support varies by game, platform and asset type. See [Supported Formats](docs/SupportedFormats.md) for the current matrix and the [WaW zone map](docs/ZoneFileFormat.md#waw-ps3-and-xbox-360-asset-scan) for console asset scanning and script-string indexes.

[MW3 PS3 layout and extraction](docs/MW3_PS3_FastFile_Format.md) covers patch offsets, raw files and compiled scripts.

## Mod projects for World at War PS3

Select multiple FastFiles in **File → Open** or use **Project → Start project with current FastFile** to keep a single file's staged edits in a project. Use the file picker above the workspace to switch files. Each FastFile keeps its own pending changes and undo history during the session.

| Command | Result |
|---|---|
| **Project → Add FastFiles** | Adds editable files and checks them for references. Each file needs a distinct name. |
| **Ctrl+S** in a project | Saves all members' edits together in a portable `.ffmod` file. The original FastFiles stay unchanged. |
| **Project → Open mod project** | Locates the originals and checks each decompressed zone's SHA-256 fingerprint before restoring edits. |
| **Project → Build active FastFile** | Writes a verified copy of the selected FastFile. |
| **Project → Build changed FastFiles** | Builds only modified files and publishes a new output folder once all files pass verification. |

For example, open `patch_ui_mp.ff`, `ui_mp.ff` and `code_post_gfx_mp.ff` together. **Graph** shows which project files define the patch's named dependencies. Menu previews, script navigation, map texture lookup, weapon browsing and animation previews can use other members automatically. The graph covers references the parser can identify. Runtime script lookups and assets outside the project can still require additional files.

The project stores filenames, fingerprints and staged edits, including changed script and menu text, raw file allocations, localized text, asset values and map edits. Changed text files are stored in full. Review project contents before sharing. The recipient supplies matching originals, and any additional weapon providers, beside the project or through the file picker. The editor also checks recent files. Undo history is session-only. Reopened edits can be reviewed in **Changes** and reverted.

Each open member uses memory for its decompressed zone and parsed assets. Commands that immediately rebuild the asset layout, such as renaming or adding a raw file, require opening a separate copy outside the project. Build verification checks the serialized output. Test runtime behavior in the game.

## Asset support and saving

See [Editing a World at War PS3 FastFile](docs/WaW_PS3_Editing.md) for adding custom scripts, replacing content, resizing raw files and transferring space. The guide shows which commands save immediately, where bytes move and how the editor verifies the result.

Check **Asset Pool → Coverage** or run `ffcli report file.ff` to see what the reader decoded for a particular file. The [coverage definitions](docs/ZoneFileFormat.md#pool-identity-and-coverage) apply per pool entry.

| Coverage | Meaning |
|---|---|
| Full | The reader verified the range and decoded the content. |
| Partial | A body is known, but some data is unresolved or the entry is a reference. Models and weapons can have detailed previews here. |
| Unsupported | Only the table record is associated with the entry. |

**Verified** counts established byte ranges. **Editable** counts entries with at least one supported edit. Both overlap the coverage categories. A weapon may expose editable values while its body remains partially decoded. A fully decoded string table may be read-only.

The [shared save service](FastFileLib/FastFileSaveService.cs) reopens the staged FastFile and compares every decompressed byte with the supplied zone before replacing the destination. [WaW PS3 editor saves](docs/ZoneFileFormat.md#saving-waw-ps3-edits-in-the-editor) also check requested edits and unrelated assets against the original working zone. Other rebuilds can omit assets before compression, especially when creating a new zone from raw files and localized strings. Keep the original when rebuilding.

## Tools

| Tool | Description |
|------|-------------|
| FastFile Editor | Edit raw files, localized strings, weapons, and menus inside existing FastFiles. Includes drag and drop, File Report and live logs. |
| FastFile Compiler | Build new FastFiles from scratch using raw files and localized strings. Platform dropdown for PS3 / Xbox 360 (signed or unsigned) / PC / Wii. |
| FastFile Converter | [Convert WaW patches](docs/SupportedFormats.md#waw-patch-conversion) between PS3, Xbox 360, PC and Wii. Port mod menu scripts between Xbox 360 and PS3, review base-only scripts, and import compatible settings, animations, vertices and textures into a target copy. Portable patches are also supported. Also supports CoD4 and MW2 conversions. |
| FastFile Extractor | Simple extract/repack utility for zone files |
| FastFile CLI (`ffcli`) | Command-line tool for FastFile/zone operations |
| FastFile Validator (`FastFileValidatorGUI` and `ffvalidate`) | Diagnose startup issues in WaW PS3 and Xbox 360 patches, including script and asset references |

**Choose Asset Tabs** opens with the source file. **Viewer** indicates a dedicated view or inspector, and **Asset list** shows pool entries for that type. Your selection controls the tabs, and the Asset Pool keeps all entries.

### Editor workspace

Use **Asset Explorer** to filter the views available in the loaded file. Select a view or a raw file to open a document. **Ctrl+Tab** and **Ctrl+Shift+Tab** switch documents. **Ctrl+W** or the × on a tab closes the view. Staged edits stay pending until you save or revert them.

Use **World → Map Editor** for first-person navigation and collision overlays on the rendered map. Enable **Edit props** or **Player clips** to edit the selection in **Properties**. **Layers** controls textures, lighting and other display options. Use **Inspect → Collision Data** to examine the underlying geometry, materials and collision summary.

Drag the pane dividers to resize them. Use the header arrows to collapse or float either side pane. Close a floating pane to dock it again. The **View** menu restores hidden panes.

Use **Changes** to see staged WaW PS3 edits and **Review changes** to compare or revert them. **Validation** summarizes the loaded zone header and opens the validator for the saved file. **Logs** shows editor activity. Select the active panel again to collapse it.

### Validate FastFiles

Open **FastFileValidatorGUI.exe** or choose **Tools → Validate FastFile…** in the editor. Select one saved WaW PS3 or Xbox 360 FastFile or zone and click **Validate**. The editor preselects the open file. Dropping a file onto the standalone executable starts the check immediately.

**Boot diagnostics** opens first. It lists failures, possible causes, runtime clues and incomplete checks with suggested fixes. The editor runs this check in the background after a supported console save. See **Validation** for the result. The Windows converter checks the saved console output and offers to open the validator.

Use **Show optional checks** to select the intended console, a **Working original…** or an **Emulator log…**. For example, run `ffvalidate patch_mp.ff --target xbox360 --original clean/patch_mp.ff --log xenia.log`. A working original helps identify changed assets and removed scripts. The source zone option checks exact bytes separately. Log excerpts may include local paths and appear in exported JSON.

**Overview** shows errors, warnings, memory blocks checked and checks that remain incomplete. Select **All results** to see how much space each of the seven console memory blocks requires and how much the zone header declares. It also shows how many pointers resolved to earlier asset records, nested definitions and shared data buffers. **Save JSON…** exports the full report.

Choose **Script checks** for GSC and CSC diagnostics or **Errors only** to focus on failures. Each source diagnostic shows the FastFile or zone, script path, line and column, reason, and a caret under the relevant source text. Filtering keeps the message and source together. These offline checks do not run the retail compiler.

To resolve external assets and scripts, choose **Game folder…** or drop a folder into the validator. Each validation searches that folder and its subfolders for compatible WaW console FastFiles. The standalone window and editor remember the same folder until you choose **Clear folder**. **All results** shows which files were used. A partial game folder is fine.

Under **Show optional checks**, add companion files manually to supply missing files or pick between duplicate copies. You can also select the source zone to check a rebuilt FastFile against it. Both checks are optional.

The CLI accepts a folder per run, for example `ffvalidate patch_mp.ff --game-folder "D:\WaW\USRDIR" --json`.

Run `dotnet run --project FastFileValidatorGUI` from source or use `dotnet run --project FastFileValidator -- patch_mp.ff --json` for the CLI. The checks run offline. See [validator coverage and limitations](docs/ZoneFileFormat.md#offline-fastfile-validation) for provider setup, exit codes and script coverage.

### Editor settings

Choose **Settings → Theme** to switch between Light and Dark. Enable **Settings → Keep Uncompressed Zone File** to retain the extracted zone when closing a FastFile. Both preferences are saved immediately.

### Optional script assistant

Open **Settings → AI Assistant** and check **Enable AI assistant**. Choose a provider and select or enter a model ID. The editor saves one provider configuration at a time. Switching to a local provider and saving removes the saved cloud key.

| Provider | Setup |
|---|---|
| [Ollama](https://docs.ollama.com/api/openai-compatibility) | Run Ollama 0.13.3 or later with a downloaded model on this PC. The default port is `11434`. |
| [LM Studio](https://lmstudio.ai/docs/developer/openai-compat) | Load a downloaded model and start the server under **Developer**. The default port is `1234`. Use a version with Responses API support. |
| OpenAI or Anthropic (Claude) | Enter your API key and click **Test key and list models**. Windows protects the key for the current user. Disabling the feature and saving removes the key and the assistant controls. |

For Ollama or LM Studio, confirm the port, click **List local models**, select a model and click **Save**. The editor sends no API key to either server. Model discovery only requests `/v1/models`. Streaming and edits use `/v1/responses`. Choose a model with tool calling for editing, workspace search and reading longer files. To try a model without tool support, use **Ask only** with a short selection.

Local requests go to `127.0.0.1` with proxies and redirects disabled. The editor never falls back to a cloud provider. The server controls where the model runs. The editor excludes known Ollama cloud tags, but cannot detect every remote alias. To ensure local inference in Ollama, follow its [local-only mode instructions](https://docs.ollama.com/faq#how-do-i-disable-ollamas-cloud-features).

Open a `.gsc` or `.csc` under **Raw Files** and select **Assistant**. To work on highlighted code, right-click the selection and choose **Assistant → Explain**, **Fix**, **Refactor** or **Modify**. Explain uses Ask only. The other actions prepare a review request. Edit the prompt and press **Send** or **Ctrl+Enter**. Selecting an action alone sends nothing.

Replies stream into the sidebar. Click an underlined script reference to jump to its line in the current copy. Line numbers can move after edits. The editor resolves links only against loaded scripts and reference sources.

**Send** shares your prompt, the detected game and platform, in-scope script names, the beginning of the active script or selection and up to six recent exchanges with matching script access (16,000 characters total for chat history). Selecting different text starts a separate follow-up context. The model can search and read more text within that scope over multiple requests. Provider charges may apply.

The editor stores up to 24 completed exchanges per FastFile path and provider under the current Windows account, protected with Windows DPAPI. Local servers also have separate histories by port. Chat history includes prompts and replies, which may contain code. It excludes raw tool responses. **New chat** clears that local conversation. Disabling the assistant removes the saved key and leaves protected chats on this PC.

- **Current script** is the default. **Selection only** restricts access to highlighted text. **Workspace** permits access to all loaded scripts in the current FastFile, including unsaved changes.
- **Ask only** is available for script text, including read-only files. **Review first** opens a side-by-side diff before changing the active script in CoD4, WaW or MW2. Edits must fit the available space on formats that use fixed allocations.
- WaW on PS3, Xbox 360, PC and Wii supports multi-file edits when the editor can stage pending changes. Choose **Workspace** to allow edits across loaded scripts and optionally include read-only scripts from **Sources**. **Automatic** stages checked edits immediately and asks for review if the changed files have diagnostics. Use **Review changes** to inspect the batch or undo it in one step.
- **Stop** cancels further work. Switching scripts or closing the panel also cancels a running request. Partial streamed replies cannot apply edits. Data already sent stays subject to the provider's policies.

The separate `FastFileLib.AI` project handles provider calls, script search and proposed edits. It checks exact matches, scope and explicit size limits. WaW scripts also get syntax and reference checks. These offline checks cannot guarantee in-game behavior. Applied changes remain pending until you save.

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

Install the [x64 .NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) on Windows to run the editor and graphical tools. The command-line tools also work with the .NET 10 Runtime alone.

To build from source, use the .NET 10 SDK or later. Running the tests requires the .NET 10 runtime.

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
