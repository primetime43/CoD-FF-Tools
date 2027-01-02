# CoD FastFile Tools

Inspect, extract and edit Call of Duty FastFiles (`.ff`) and decompressed zones. Supports CoD4, World at War, MW2, MW3 PS3 patches and read-only Ghosts PS3 extraction. Check [supported operations by game and platform](docs/SupportedFormats.md) before editing.

## Download

[Download a release](https://github.com/primetime43/CoD-FF-Tools/releases). Windows apps require the [x64 .NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). The CLI only needs the .NET 10 Runtime.

## Requirements

Build on Windows with the .NET 10 SDK or later. Tests require the .NET 10 runtime.

```powershell
dotnet build "Call of Duty FastFile Editor.sln" -c Release
dotnet test FastFileCLI.Tests -c Release
dotnet run --project "Call of Duty FastFile Editor"
```

## Supported Games

| Task | Guide |
|---|---|
| Identify a file or inspect a zone | [Container matrix](docs/SupportedFormats.md) · [Headers and asset pools](docs/ZoneFileFormat.md) |
| Edit WaW scripts | [PS3 edits](docs/WaW_PS3_Editing.md) · [Patch conversion](docs/SupportedFormats.md#waw-patch-conversion) |
| Inspect WaW assets | [PS3 audit](docs/WaW_PS3_Asset_Decoding_Audit.md) · [PC](docs/PC_WaW_FastFile_Format.md) · [Wii](docs/Wii_WaW_FastFile_Format.md) · [Menus](docs/Menu_Parsing.md) |
| Read MW2 zones | [PS3](docs/MW2_PS3_FastFile_Format.md) · [PC](docs/MW2_PC_FastFile_Format.md) · [IW4 reader](docs/IW4_Zone_Read_Path.md) |
| Extract patches | [MW3 PS3](docs/MW3_PS3_FastFile_Format.md) · [Ghosts PS3](docs/Ghosts_Extraction_Howto.md) |

## Asset support and saving

1. Open a copy in the editor. Asset selection filters views. **Asset Pool** keeps every record.
2. Check **Asset Pool → Coverage** or run `ffcli report file.ff`. [Verified, decoded and editable](docs/ZoneFileFormat.md#pool-identity-and-coverage) measure different things.
3. Review pending changes and save a copy. **Rebuilding a mixed zone from raw files and localized strings discards other assets.** [Save verification](FastFileLib/FastFileSaveService.cs) checks the prepared bytes. It cannot recover assets omitted before compression or confirm in-game behavior.

## Mod projects for World at War PS3

Open several files together or choose **Project → Start project with current FastFile**. Use **Graph** to find named dependencies across members. Runtime lookups may still need external files.

| Command | Result |
|---|---|
| **Project → Add FastFiles** | Adds editable files and checks them for references. Each file needs a distinct name. |
| **Ctrl+S** in a project | Saves all members' edits together in a portable `.ffmod` file. The original FastFiles stay unchanged. |
| **Project → Open mod project** | Locates the originals and checks each decompressed zone's SHA-256 fingerprint before restoring edits. |
| **Project → Build active FastFile** | Writes a verified copy of the selected FastFile. |
| **Project → Build changed FastFiles** | Builds only modified files and publishes a new output folder once all files pass verification. |

**Before sharing** review the project. It contains filenames, fingerprints and edits, including full changed text files. Recipients supply matching originals and any weapon providers. Reopened changes can be reverted. Undo history lasts one session.

Each member keeps its zone and assets in memory. Open a separate copy for immediate structural edits such as adding or renaming a raw file.

## Tools

### Editor workspace

| Action | Control |
|---|---|
| Switch or close documents | **Ctrl+Tab**, **Ctrl+Shift+Tab**, **Ctrl+W**. Closing a view keeps pending edits. |
| Inspect maps | **World → Map Editor** for props, player clips and layers. **Inspect → Collision Data** for underlying geometry. |
| Compare or revert staged edits | **Changes → Review changes** |
| Restore hidden panes | **View**. Close a floating pane to dock it. |

### Validate FastFiles

Choose **Tools → Validate FastFile** or drop one saved WaW PS3 or Xbox 360 file onto **FastFileValidatorGUI.exe**. Check **Boot diagnostics** first. Use **Game folder** for dependencies or supply companions manually.

```powershell
ffvalidate patch_mp.ff --game-folder ".\USRDIR" --json
```

[Offline checks](docs/ZoneFileFormat.md#offline-fastfile-validation) cover script diagnostics, memory usage and references. Emulator log excerpts in JSON may contain local paths.

### Editor settings

**Settings** controls the theme and whether to keep the uncompressed zone after closing.

### Optional script assistant

Enable **Settings → AI Assistant**, choose a provider and save. Open a GSC or CSC under **Raw Files**. Right-click selected text for **Explain**, **Fix**, **Refactor** or **Modify**. Only **Send** or **Ctrl+Enter** submits a request.

| Provider | Setup |
|---|---|
| [Ollama](https://docs.ollama.com/api/openai-compatibility) | Run Ollama 0.13.3 or later with a downloaded model on this PC. The default port is `11434`. |
| [LM Studio](https://lmstudio.ai/docs/developer/openai-compat) | Load a downloaded model and start the server under **Developer**. The default port is `1234`. Use a version with Responses API support. |
| OpenAI or Anthropic (Claude) | Enter your API key and click **Test key and list models**. Windows protects the key for the current user. Disabling the feature and saving removes the key and the assistant controls. |

Local servers use `127.0.0.1` without keys, proxies, redirects or cloud fallback. **List local models** calls `/v1/models`. Streaming uses `/v1/responses`. Choose a tool-capable model for search, longer scripts and edits. A local server can route requests remotely. Check [Ollama local-only mode](https://docs.ollama.com/faq#how-do-i-disable-ollamas-cloud-features).

| Scope or mode | Access |
|---|---|
| **Current script** (default) / **Selection only** | Active script or highlighted text. Changing selection starts a separate context. |
| **Workspace** | All loaded scripts in this FastFile, including unsaved edits. WaW can include read-only **Sources**. |
| **Ask only** / **Review first** | Ask about read-only text or review a diff before editing CoD4, WaW or MW2. Fixed allocations still apply. |
| **Automatic** on supported WaW files | Stages checked workspace edits. Diagnostics trigger review. Inspect or undo the batch in **Review changes**. |

**Data sent** includes your prompt, game, platform, in-scope script names, initial script or selection text and up to six matching exchanges (16,000 history characters). The model may request more in-scope text. Charges and provider policies apply. **Stop**, switching scripts or closing the panel cancels further work. Partial replies cannot apply edits.

**Local history** keeps up to 24 completed exchanges per path and provider, separated by local port and protected with Windows DPAPI. Prompts and replies may include code. Raw tool responses are excluded. **New chat** clears that conversation. Disabling the assistant or switching to a local provider and saving removes the cloud key. Chats remain.

### Compare FastFiles

**Tools → Compare FastFiles** matches raw files by path and shows text diffs or binary sizes. **Base only** means no patch match was found. For WaW PS3, double-click a menu entry to compare definitions and actions. Packed differences can include pointer changes. Both inputs stay untouched.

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

## Project Layout

| Project | Purpose |
|---|---|
| Call of Duty FastFile Editor | Browse and edit existing FastFiles |
| FastFileCompilerGUI | Build new files from raw files and localized strings |
| FastFileConverterGUI | Convert compatible patches across platforms |
| FastFileExtractor | Extract or repack zones |
| FastFileCLI | Command-line operations (`ffcli`) |
| FastFileValidator / FastFileValidatorGUI | Offline validation (`ffvalidate` and Windows app) |
| FastFileLib / FastFileLib.WinForms / FastFileLib.AI | Shared format logic, controls and script assistance |
| FastFileCLI.Tests | Library and CLI regression tests |

## Contributing

Found a bug or want to add something? Open an issue or PR.

## Credits

**primetime43** - Author

Contributors and testers

- BuC-ShoTz
- aerosoul94
- EliteMossy
- Fixed Username (testing)
