# Editing a World at War PS3 FastFile

A new raw file goes at the end of the asset list, just before the final empty marker if one exists. Replacing a raw file keeps its place in the list. Both operations can move bytes elsewhere in the zone.

This guide follows an existing WaW PS3 `.ff` or decompressed `.zone` through the editor. See [other WaW platforms](ZoneFileFormat.md#changing-the-waw-xbox-360-pc-and-wii-asset-pool) for their own layout rules.

## Choose the operation

**Work on a copy first.** For an open FastFile, use **File → Save As** and check the active file in the title bar. For a protected project member, build a copy and open it outside the project. Save or discard pending changes before any immediate operation.

| Goal | Editor command | When it writes |
|---|---|---|
| Add a new GSC, CFG or binary payload | **Asset Pool → Edit assets → Add raw file…** | Asks for confirmation, then rebuilds and saves immediately. Rejects duplicate paths. |
| Load an external file by game path | **Tools → Raw Files → Inject/Update File…** | **An existing path saves immediately.** A new path opens the rebuild confirmation. |
| Edit script text | **Raw Files** | Pending until **Save** or **Save As**. Review or revert individual lines first. |
| Reserve space or reclaim padding | Select the file and choose **Tools → Raw Files → Resize Raw File** | Pending until save. |
| Give unused space to another file | **Tools → Raw Files → Transfer Space Between Files…** | Saves when you accept the transfer. |
| Rename, remove or import an asset body | **Asset Pool → Edit assets** | Asks for confirmation, then rebuilds and saves immediately. |

## Add a custom script

1. Choose **Add raw file…** and select the plain script on disk. Enter its path inside the game, for example `maps/mp/custom.gsc`. Use the same spelling and separators when updating it later. This command treats every selected byte as content.
2. Check the path and destination in the rebuild prompt. Confirm to save. The editor reloads the asset list and includes raw files even if they were previously hidden.
3. Find the new path in **Raw Files**. Check the content and confirm the **Zone Header** asset count increased by one.
4. To run a new script, call its function from a script the game already runs. For example, if the new file defines `init()`, a caller could use `maps\mp\custom::init();` inside an existing function. Review and save this separate edit. Adding the file alone creates no call site.

**Inject/Update File…** also accepts a complete serialized raw file record. When the reader recognizes exactly one record covering the input, the editor takes its path and payload from the record. Otherwise it asks for the game path. For an exported `.type.asset` body, use **Import new asset body…** or **Replace asset body…** instead. Those commands check the serialized structure and its dependencies.

## Where the bytes move

The diagram shows a zone with two assets and a final empty raw file marker. The pool is a table of eight-byte records. The loader consumes inline bodies in that same order. All file offsets below refer to the decompressed zone.

```text
Before
  Header | Script strings | Pool [A, B, marker]
  Body A | Body B | Marker body | Delayed images | Padding

After adding C
  Header | Script strings | Pool [A, B, C, marker]
  Body A | Body B | Body C | Marker body | Delayed images | Padding
```

1. [Read the original layout](../FastFileLib/WaWStringReferences.cs). The reader walks script strings, pool records and asset bodies, recording where each object loads and which fields contain pointers. Asset filters affect the view only.
2. [Choose the insertion point](../FastFileLib/WaWZoneRebuilder.cs). The rebuilder recognizes a final zero-length raw file with a nonempty, extensionless name that does not start with a comma. Without this marker it inserts at the verified end of the asset bodies, ahead of any trailing data.
3. Insert the pool record for PS3 type `0x22` and an inline pointer marker. The larger table shifts the start of every existing body by eight bytes before accounting for the new body.
4. Insert the [raw file body](ZoneFileFormat.md#cod4--waw-inline-rawfile-12-byte-header). The 12-byte big-endian header holds the inline name marker, content length and inline data marker. The name and payload each have a trailing zero. The length excludes the final terminator. Binary payloads can contain zero bytes.
5. [Recalculate block 4](../FastFileLib/WaWBlock4Relocation.cs). Replay allocations and alignment in loader order. Translate packed pointers at recorded fields only. The stored file offset and the address the loader assigns in memory can move by different amounts.
6. Update the payload size at `0x00`, block 4 size at `0x18` and asset count at `0x2C`. The PS3 payload size includes delayed images and excludes the first `0x24` bytes and trailing padding. The rebuilder rereads the result and compares the retained bodies after expected pointer changes, plus the entire trailing stream.

### Worked example

For `maps/mp/custom.gsc` containing exactly the ASCII text `init() {}` with no newline or byte order mark, the name takes 18 bytes and the content takes 9.

| Part | Added zone bytes |
|---|---:|
| Pool record | 8 |
| Raw file header | 12 |
| Game path and terminator | 19 |
| Content and terminator | 10 |
| **Total** | **49** |

In the diagram, A and B move forward by 8 bytes. The marker body, images and padding move forward by 49 bytes. The raw file header uses temporary memory in block 0. The pool entry, name and content consume 37 bytes in block 4 before any alignment effects. The compressed FastFile size depends on recompression.

## Replace, resize or transfer

[WaWPs3RawFileEditor](../FastFileLib/WaWPs3RawFileEditor.cs) keeps the pool count and order fixed. It changes the payload at the point where the loader reads it. Moving only the payload to the end would cause the loader to consume the next asset as file content.

| Operation | Effect on the decompressed zone |
|---|---|
| Replace 100 allocated bytes with 80 bytes through the editor | Keep 100 bytes, fill the remaining 20 with zeros. Later file offsets stay fixed. |
| Grow 100 bytes to 125 | Update the length. Later bodies move forward 25 bytes. Block 4 alignment can absorb part of that growth. |
| Explicitly shrink 100 bytes to 80 | The content must fit. Later bodies move back 20 bytes. |
| Transfer 20 bytes between two files | Remove 20 trailing zero bytes from the donor and add 20 to the recipient. Intervening bodies move. The total zone length stays the same. |

The editor batches pending resizes against the same original offsets. The CLI `patch` command uses the supplied length by default. Use `--keep-allocation` to pad a shorter replacement. See [pending edits and undo](ZoneFileFormat.md#saving-waw-ps3-edits-in-the-editor).

## What a verified save checks

- **Before writing**, a structural edit requires a complete walk and a consistent allocation layout. Duplicate names, unresolved pointer targets and changes that would discard required streams can stop the rebuild. The editor checks the working zone on disk before changing the pool.
- **During staging**, [VerifiedZoneSave](../FastFileLib/VerifiedZoneSave.cs) writes a temporary zone. For a FastFile it also compresses and reopens a temporary container. For a standalone zone it rereads the staged zone directly. Every reopened byte must match the prepared zone.
- **Before replacement**, [WaWPs3VerifiedSave](../FastFileLib/WaWPs3VerifiedSave.cs) checks the reopened structure. For edits to existing records, the [save plan](../FastFileLib/WaWPs3SavePlan.cs) also checks the requested changes and unrelated data. Pool changes use the rebuilder's comparison because the table itself changes.
- **After success**, the editor refreshes its views. Look up asset offsets again before the next change. If verification fails, the staged output does not replace the destination. If the working zone changed on disk, reopen it before retrying.

These checks establish what was saved. Use [offline validation](ZoneFileFormat.md#offline-fastfile-validation) for additional script and dependency diagnostics. Confirm startup, script execution and gameplay in the target game or emulator.

## Related operations and tests

| Process | Where to follow it |
|---|---|
| Rename, remove, add localized text or import a serialized body | [Pool changes and reference limits](ZoneFileFormat.md#changing-the-waw-ps3-asset-pool). Named references in scripts stay unchanged. |
| Build a fresh raw file and localization zone | [ZoneBuilder layout](ZoneFileFormat.md#rawfile-and-localize-zones-built-by-zonebuilder). Rebuilding a mixed zone from these inputs drops other asset types. |
| Convert a patch to another platform | [Patch conversion](SupportedFormats.md#waw-patch-conversion) and [patch layout](ZoneFileFormat.md#waw-patch-rebuilds). Review omitted assets before conversion. |
| Check other editing workflows | [Image replacement](ZoneFileFormat.md#replacing-a-texture-from-a-png), [weapon links](ZoneFileFormat.md#reassigning-weapon-links), [player clips](ZoneFileFormat.md#ps3-player-collision-brushes) and [gameplay scripts](ZoneFileFormat.md#zombies-gameplay-script-edits). |

Run the following from the repository root to exercise [pool changes](../FastFileCLI.Tests/WaWZoneRebuilderTests.cs), [resizing and transfers](../FastFileCLI.Tests/PatchCommandTests.cs) and [save failures](../FastFileCLI.Tests/SaveVerificationTests.cs).

```powershell
dotnet test FastFileCLI.Tests -c Release --filter "FullyQualifiedName~WaWZoneRebuilderTests|FullyQualifiedName~PatchCommandTests|FullyQualifiedName~SaveVerificationTests"
```

The binary round-trip test adds and renames a file, saves a FastFile, decompresses it, checks the content and final marker, then removes the added file and compares the result with the original zone byte for byte.
