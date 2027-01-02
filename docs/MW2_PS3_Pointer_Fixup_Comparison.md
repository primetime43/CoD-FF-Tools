# MW2 PS3 pointer fixup history

Use the [EBOOT model](MW2_PS3_EBOOT_Zone_Load_Model.md) for field rules and the [IW4 reader](IW4_Zone_Read_Path.md#block-4-and-shared-assets) for current replay coverage. This comparison records earlier assumptions and the samples that ruled them out.

## Corrections

| Earlier assumption | Evidence |
|---|---|
| Decode the stored offset directly | Both PS3 helpers subtract one first. Direct at `0x0011DC00` targets data. Alias at `0x0011DBD0` targets a pointer cell. |
| Split at bit 29 or clear only the sign bit | After subtracting one, use four block bits and 28 offset bits. The WaW menu validation mask cannot decode IW4 fields. |
| Treat −1 and −2 alike | Both load inline. Only −2 reserves a four-byte alias cell in block 4. |
| LARGE equals the whole payload plus 36 bytes | LARGE is block 4 and can be smaller than the payload. Builder-specific formulas cannot locate retail data. |
| Add a block base to find serialized bytes | Interleaved reads and memory-only alignment require a loader walk. |

## Two different patch samples

The `patch_mp - Elite Mossy v1 1.14` fixture has XFile size 1,439,165, LARGE 1,367,070, TEMP 948 and VERTEX 4,096. Other block sizes are zero.

For that fixture, [ZoneBlockLayout](../FastFileLib/ZoneBlockLayout.cs) places LARGE last at `1,439,165 − 1,367,070 = 72,095`. This checks the layout calculation in [ZonePointerTests](../FastFileCLI.Tests/ZonePointerTests.cs).

The separate retail `patch_mp.ff` sample had 431 records.

```
0x00          XFile header (52 bytes): ZoneSize, ExternalSize, blockSize[7], XAssetList
0x34 – 0x128  script strings (10): pointer array + inline C strings
0x128 – 0xEA0 asset pool: 431 × 8-byte [type][ptr=FFFFFFFF] entries
0xEA0 – ~0x12000  text region: inline struct/name data + DEDUP KEY CLUSTER (@MPUI_*, PATCH_*) ~0x8EB0+
~0x6C41B+     binary rawfile compressed payloads
```

Its nonzero blocks were TEMP `0x3B4`, LARGE `0x153AB2` and VERTEX `0x1000`. Trial bases of 72,107 and `0x128` produced incorrect keys. Adding `0x355` to offsets `0x9025`, `0x9031` and `0x8FED` reached `PATCH_STORM`, `PATCH_DESC_MAP_STORM` and `PATCH_COMPACT`. That apparent base lies inside the pool. Do not generalize it to other fields or files.

## References

[Jacob Schroeder's FastFile](https://github.com/jacob-schroeder/FastFile) supplied the reference trace and implementation.

- `EBOOT_ZONE_LOAD_MODEL.md` + "EBOOT.ELF Fastfile / XFile Loader Summary" — **the PS3 EBOOT authority**
- `FastFile.Models/Data/Pointer.cs`, `PointerKind.cs` — pointer decode
- `FastFile.Models/Zone/XFILE_BLOCK.cs` — block enum
- `FastFile.Logic/Zone/ZonePointerRebaser.cs` — `GetBlockBases`, rebase math
- `FastFile.Logic/Zone/ZoneReadContext.cs` — inline-vs-offset read behavior

The editor uses the [IW4 reader](../FastFileLib/Iw4/Iw4ZoneReader.cs) and verified raw file records. See [reader tests](../FastFileCLI.Tests/Iw4ZoneReaderTests.cs) and [sample results](MW2_PS3_Asset_Coverage.md).
