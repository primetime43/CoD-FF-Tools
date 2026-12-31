// =============================================================================
// IW4 (MW2 PS3) zone reader — ported from Jacob Schroeder's FastFile
//   https://github.com/jacob-schroeder/FastFile
// Ports: FastFile.Logic/Zone/ZoneReader.cs (ParseHeader / ParseXAssetList / ReadAsset).
//
// Adaptation: the reference reader assumes every asset type has a body reader. Here only
// a subset is ported (see XAssetReaderRegistry), so ReadAsset throws
// Iw4UnsupportedTypeException at the first un-ported type; we catch it, stop, and return
// the header + script strings + full asset-type list + the bodies resolved so far.
// =============================================================================

namespace FastFileLib.Iw4;

/// <summary>Outcome of an <see cref="Iw4ZoneReader"/> walk.</summary>
public sealed class Iw4ZoneReadResult
{
    public XFile Header { get; init; } = new();
    public int EndOffset { get; init; }
    public long PayloadEnd => Iw4ZoneReader.XFileSize + (long)Header.Size;
    public bool ReachedPayloadEnd => Error == null && StoppedAtType == null && EndOffset == PayloadEnd;
    public XAssetList AssetList { get; init; } = new();
    public IReadOnlyList<Material> Materials { get; init; } = [];
    public IReadOnlyList<GfxImage> Images { get; init; } = [];
    public IReadOnlyList<Iw4ModelGeometry> Models { get; init; } = [];
    public Iw4Allocations Allocations { get; init; } = new();
    public ZoneBlockLayout? Layout { get; init; }
    /// <summary>First asset type that halted the body walk (no body reader ported); null if the walk completed.</summary>
    public XAssetType? StoppedAtType { get; init; }
    public int StoppedAtIndex { get; init; } = -1;
    /// <summary>Set if the walk failed for a reason other than an un-ported type (e.g. a genuine desync/parse error).</summary>
    public string? Error { get; init; }
}

/// <summary>
/// Reads an inflated IW4 (MW2 PS3) zone the engine's way, via the ported
/// <see cref="ZoneReadContext"/> deferred-resolution engine. The XFile header, script
/// strings, and asset-pool type list are always complete; asset bodies are read in pool
/// order until the first type without a ported reader.
/// </summary>
public sealed class Iw4ZoneReader
{
    internal const int XFileSize = 0x24;
    private readonly byte[] _buffer;
    private int _position;
    private ZoneReadStreamBlocks? _streamBlocks;

    public Iw4ZoneReader(byte[] buffer)
    {
        _buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
    }

    public Iw4ZoneReadResult Read()
    {
        _position = 0;
        var header = ParseHeader();
        // Per-block stream positions (IW4 XFILE_BLOCK model) — created from the header block sizes.
        _streamBlocks = new ZoneReadStreamBlocks(header.BlockSize);
        var (assetList, stoppedType, stoppedIndex, error) = ParseXAssetList(header.Size);

        bool complete = error == null && stoppedType == null && _position == XFileSize + (long)header.Size;
        if (complete)
        {
            if (_streamBlocks.LargeWalk is { } replay)
                replay.Finish(assetList, _buffer, _position, _streamBlocks.LargeSize, _streamBlocks.Allocations);
            if (_streamBlocks.Allocations.ReplayedLargeBytes == null && _streamBlocks.Allocations.LargePrefixEnd == null)
                LargeAllocationWalk.ResolveLeadingTables(assetList, _buffer, _streamBlocks.LargeSize, _streamBlocks.Allocations);
            _streamBlocks.LargeWalk?.ResolveWorldPrefix(assetList, _buffer, _streamBlocks.LargeSize, _streamBlocks.Allocations);
            var assets = assetList.Assets.Select(a => a.XAssetPtr?.Result).ToArray();
            var lists = assets.OfType<MenuList>().ToArray();

            if (assets.OfType<FxWorld>().ToArray() is [var fx] && assets.OfType<GfxWorld>().ToArray() is [var map] &&
                fx.NamePtr.Kind == PointerKind.Offset && fx.NamePtr.Raw == map.Header.Name.Raw)
                map.Header.GlassWorld = fx;
            if (assets.OfType<CommonWorld>().ToArray() is [var common] &&
                assets.OfType<GfxWorld>().ToArray() is [var graphics] &&
                common.Lights.Length == graphics.Header.PrimaryLightCount && common.GetDisplayName is { Length: > 0 } name &&
                (name == graphics.Header.Name.Result || Path.GetFileNameWithoutExtension(name) == graphics.Header.BaseName.Result))
            {
                common.MatchDefinitions(graphics.Header, assets.OfType<LightDefinition>(), _streamBlocks.LargeSize,
                    _streamBlocks.Allocations, _streamBlocks.LargeWalk);
                graphics.Header.Lights = common.Lights;
            }
            if (_streamBlocks.LargeWalk is { } regions)
            {
                SoundAllocations.Resolve(assetList, _buffer, _position, _streamBlocks.LargeSize, _streamBlocks.Allocations, regions);
                regions.ResolveTableSuffix(assetList, _position, _streamBlocks.LargeSize, _streamBlocks.Allocations);
            }
            foreach (var collision in assets.OfType<CollisionMap>())
            {
                collision.ResolveMaterialNames();
                collision.CompleteReplay = _streamBlocks.Allocations.ReplayedLargeBytes.HasValue;
            }
            CollisionEntity.MatchWorld(assetList, _streamBlocks.LargeSize);
            if (_streamBlocks.Allocations.ReplayedLargeBytes == null)
            {
                MenufileReader.MatchHudLists(lists, _streamBlocks.LargeSize);
                MenuPreviewReferences.Match(lists, _streamBlocks.LargeSize);
            }
        }
        _streamBlocks.FinishPhysical(complete);
        _streamBlocks.LargeWalk?.RecordMissingFields(assetList, _position);
        Iw4ImagePreview.Populate(_streamBlocks, _position);
        _streamBlocks.Models.AddRange(_streamBlocks.ModelDefinitions.Select(m => Iw4ModelGeometry.FromModel(m, assetList.ScriptStrings)));
        if (complete && _streamBlocks.Allocations.PhysicalBytes == header.BlockSize[(int)ZoneStreamBlock.Physical])
            LargeSurfaceBuffers.Infer(_buffer, _streamBlocks, assetList.ScriptStrings);
        return new Iw4ZoneReadResult
        {
            Header = header,
            AssetList = assetList,
            EndOffset = _position,
            Materials = _streamBlocks.Materials,
            Images = _streamBlocks.Images,
            Models = _streamBlocks.Models,
            Allocations = _streamBlocks.Allocations,
            Layout = new ZoneBlockLayout(header.Size, header.BlockSize),
            StoppedAtType = stoppedType,
            StoppedAtIndex = stoppedIndex,
            Error = error,
        };
    }

    private XFile ParseHeader()
    {
        var context = new ZoneReadContext(_buffer, _position);

        int headerSize = FastFileConstants.GetZoneHeaderSize(GameVersion.MW2, isXbox360: false, isPC: false, isWii: false);
        int blockCount = (headerSize - 8 - 16) / 4;

        var header = new XFile
        {
            Size = context.ReadInt32(),
            ExternalSize = context.ReadInt32(),
            BlockSize = new int[blockCount],
        };
        for (int i = 0; i < blockCount; i++)
            header.BlockSize[i] = context.ReadInt32();

        _position = context.Position;
        return header;
    }

    private (XAssetList list, XAssetType? stoppedType, int stoppedIndex, string? error) ParseXAssetList(int payloadSize)
    {
        // Never allow a short payload to borrow bytes from block padding.
        // Table-only callers can supply a buffer with an unset size. The inspector still flags it.
        int limit = payloadSize == 0 ? _buffer.Length : (int)Math.Min(_buffer.Length, XFileSize + (long)payloadSize);
        if (limit < XFileSize + 16)
            return (new(), null, -1, "MW2 XFile payload is too short for the asset list.");
        var context = new ZoneReadContext(_buffer.AsSpan(0, limit), _position, _streamBlocks);
        var assetList = ReadXAssetList(ref context);

        XAssetType? stoppedType = null;
        int stoppedIndex = -1;
        string? error = null;

        // Asset bodies are allocated from the LARGE block (the primary serialized asset-data block);
        // resolve them with LARGE active so block-targeted inline data (e.g. shader bytecode that a
        // pass reads from TEMP) aligns against the correct per-block cursor. The XAssetList header
        // (counts + the two array pointers) was already read above with TEMP active, matching the
        // reference — that 16-byte TEMP advance is what later TEMP-block alignment is relative to.
        context.PushStreamBlock(ZoneStreamBlock.Large);
        try
        {
            if (assetList.ScriptStringCount < 0 || assetList.AssetCount < 0 ||
                assetList.ScriptStringCount > 0 && assetList.ScriptStringsPtr!.Kind != PointerKind.Inline ||
                assetList.AssetCount > 0 && assetList.AssetsPtr!.Kind != PointerKind.Inline)
                throw new InvalidDataException("Invalid MW2 asset list counts or pointers.");
            context.ResolveQueued();
        }
        catch (Exception ex)
        {
            var unsupported = FindUnsupported(ex);
            if (unsupported != null)
            {
                stoppedType = unsupported.AssetType;
                stoppedIndex = unsupported.AssetIndex;
            }
            else
            {
                // surface the innermost cause (the engine wraps each resolver failure)
                var inner = ex;
                while (inner.InnerException != null) inner = inner.InnerException;
                error = inner.Message;
            }
        }
        finally
        {
            context.PopStreamBlock();
        }

        _position = context.Position;
        return (assetList, stoppedType, stoppedIndex, error);
    }

    private static XAssetList ReadXAssetList(ref ZoneReadContext context)
    {
        var scriptStringCount = context.ReadInt32();
        var scriptStringsPtr = context.ReadPointer<ZonePointer<string?>[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<ZonePointer<string?>[]> pointer) =>
            {
                var pointers = ReadScriptStringPointers(ref pointerContext, scriptStringCount);
                pointer.SetResult(pointers);

                foreach (var scriptStringPointer in pointers)
                {
                    if (scriptStringPointer.Kind == PointerKind.Inline)
                    {
                        var scriptString = pointerContext.ReadPointerValue(
                            scriptStringPointer,
                            (ref ZoneReadContext c) => (string?)c.ReadCString());
                        scriptStringPointer.SetResult(scriptString);
                        continue;
                    }

                    scriptStringPointer.SetResult(default);
                }
            });

        var assetCount = context.ReadInt32();
        var assetsPtr = context.ReadPointer<XAsset[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<XAsset[]> pointer) =>
            {
                // Align the LARGE allocation without skipping any serialized bytes.
                pointerContext.AlignStreamOnly(sizeof(int));
                int start = pointerContext.Blocks!.ActivePosition;
                var assets = ReadAssets(ref pointerContext, assetCount);
                // Insert cells in the prefix would move the table. None occur in the sampled zones.
                if (!pointer.IsInsert && !scriptStringsPtr.IsInsert &&
                    scriptStringsPtr.Result?.Any(p => p.IsInsert) != true)
                    pointerContext.Blocks.RegisterPool(assets, start);
                pointer.SetResult(assets);
            });

        return new XAssetList
        {
            ScriptStringCount = scriptStringCount,
            ScriptStringsPtr = scriptStringsPtr,
            AssetCount = assetCount,
            AssetsPtr = assetsPtr,
        };
    }

    private static ZonePointer<string?>[] ReadScriptStringPointers(ref ZoneReadContext context, int count)
    {
        if (count < 0 || count > (context.Span.Length - context.Position) / sizeof(uint))
            throw new InvalidDataException("Script string table exceeds the zone.");
        var pointers = new ZonePointer<string?>[count];
        for (var i = 0; i < pointers.Length; i++)
            pointers[i] = context.ReadPointer<string?>();
        return pointers;
    }

    private static XAsset[] ReadAssets(ref ZoneReadContext context, int count)
    {
        if (count < 0 || count > (context.Span.Length - context.Position) / ZoneAssetPool.RecordSize)
            throw new InvalidDataException("Asset table exceeds the zone.");
        var assets = new XAsset[count];
        for (var i = 0; i < assets.Length; i++)
            assets[i] = ReadAsset(ref context, i);
        return assets;
    }

    private static XAsset ReadAsset(ref ZoneReadContext context, int index)
    {
        int poolOffset = context.Position;
        var type = (XAssetType)context.ReadInt32();
        var asset = new XAsset { Type = type, PoolOffset = poolOffset };

        asset.XAssetPtr = context.ReadPointer<BaseAsset>(
            (ref ZoneReadContext pointerContext, ZonePointer<BaseAsset> pointer) =>
            {
                if (type == XAssetType.XAnim && !XAnimReader.Supports(pointerContext.Span[pointerContext.Position..]))
                    throw new Iw4UnsupportedTypeException(type, index, pointerContext.Position);
                if (!XAssetReaderRegistry.TryGetReader(type, out var reader))
                    throw new Iw4UnsupportedTypeException(type, index, pointerContext.Position);

                var value = reader(ref pointerContext);
                if (value is XModel { NumLods: 0 } model)
                {
                    asset.PartialModel = model;
                    throw new Iw4UnsupportedTypeException(type, index, model.Offset);
                }
                pointer.SetResult(value);
            });

        return asset;
    }

    private static Iw4UnsupportedTypeException? FindUnsupported(Exception ex)
    {
        for (Exception? e = ex; e != null; e = e.InnerException)
            if (e is Iw4UnsupportedTypeException u)
                return u;
        return null;
    }
}
