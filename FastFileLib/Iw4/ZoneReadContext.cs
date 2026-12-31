// =============================================================================
// IW4 (MW2 PS3) zone reader — ported from Jacob Schroeder's FastFile
//   https://github.com/jacob-schroeder/FastFile
// Ports: FastFile.Logic/Zone/ZoneReadContext.cs — the stream reader + the
// inline-pointer deferred-resolution queue (ResolveQueued) that walks asset
// bodies in the engine's order. This is what makes nested types (e.g. stringtable)
// read correctly, unlike a naive linear reader.
//
// Adaptations (only): ReadVec4 dropped (unused by the ported readers); the catch
// `when` filters additionally let Iw4UnsupportedTypeException propagate unwrapped,
// so the top level can stop cleanly at the first asset type without a body reader.
// =============================================================================

using System.Buffers.Binary;

namespace FastFileLib.Iw4;

internal delegate T ZoneValueReader<T>(ref ZoneReadContext context);

internal delegate void ZonePointerResolver<T>(ref ZoneReadContext context, ZonePointer<T> pointer);

internal interface IQueuedZonePointerResolver
{
    string Name { get; }
    void Resolve(ref ZoneReadContext context);
}

// Observe when an alias would be dereferenced, after preceding inline
// children have been read. This marker consumes no bytes in either stream.
internal sealed class AliasUse(Pointer pointer, LargeAllocationWalk walk) : IQueuedZonePointerResolver
{
    public string Name => "Alias";
    public void Resolve(ref ZoneReadContext context) => walk.RecordUse(pointer, context.Position);
}

internal sealed class QueuedZonePointerResolver<T>(
    ZonePointer<T> pointer,
    ZonePointerResolver<T> resolver,
    ZoneStreamBlock? block = null,
    int alignment = 0) : IQueuedZonePointerResolver
{
    public string Name => typeof(T).Name;

    public void Resolve(ref ZoneReadContext context)
    {
        // Block-scoped resolvers re-establish their stream block (so alignment + inserts use the
        // right per-block cursor) for the duration of the inline read, exactly like the reference's
        // ResolvePointerInBlock / ResolvePointerAlignedInBlock.
        if (block is { } streamBlock)
        {
            context.PushStreamBlock(streamBlock);
            try { ResolveCore(ref context); }
            finally { context.PopStreamBlock(); }
        }
        else
        {
            ResolveCore(ref context);
        }
    }

    private void ResolveCore(ref ZoneReadContext context)
    {
        if (alignment > 0)
            context.AlignStreamAndPosition(alignment);

        var start = context.Position;
        context.Blocks?.LargeWalk?.Begin(pointer, block);
        Memory.ResolvePointer(pointer, context.Position);

        try
        {
            resolver(ref context, pointer);
            pointer.SetSourceSpan(start, context.Position - start);
            context.Trace?.Invoke(Name, start, context.Position);
        }
        catch (Exception ex) when (ex is not Iw4UnsupportedTypeException && ex is not InvalidDataException { InnerException: not null })
        {
            throw new InvalidDataException(
                $"Failed to resolve inline pointer for {typeof(T).Name}; raw=0x{pointer.Raw:X8}, offset=0x{pointer.Offset:X8}, current zone offset=0x{context.Position:X8} ({context.Position:N0}).",
                ex);
        }
    }
}

internal ref struct ZoneReadContext
{
    private readonly ReadOnlySpan<byte> _span;
    private readonly ZoneReadStreamBlocks? _streamBlocks;
    private readonly List<IQueuedZonePointerResolver> _inlineResolvers = new();
    private readonly List<IQueuedZonePointerResolver> _deferredResolvers = new();
    private bool _deferInlinePointers;
    public Action<string, int, int>? Trace { get; set; }

    public ZoneReadContext(ReadOnlySpan<byte> span, int position, ZoneReadStreamBlocks? streamBlocks = null, bool pc = false)
    {
        IsPC = pc;
        _span = span;
        _streamBlocks = streamBlocks;
        Position = position;
    }

    internal ZoneReadStreamBlocks? Blocks => _streamBlocks;
    public bool IsPC { get; }
    public int Position;

    public ReadOnlySpan<byte> Span => _span;

    public bool PushInlinePointerDeferral(bool deferInlinePointers = true)
    {
        var previous = _deferInlinePointers;
        _deferInlinePointers = deferInlinePointers;
        return previous;
    }

    public void RestoreInlinePointerDeferral(bool deferInlinePointers)
    {
        _deferInlinePointers = deferInlinePointers;
    }

    public int ReadInt32()
    {
        EnsureAvailable(4, "Int32");
        var value = _span.ReadInt32(ref Position);
        if (IsPC) value = BinaryPrimitives.ReverseEndianness(value);
        AdvanceStream(4);
        return value;
    }

    public ushort ReadUInt16()
    {
        EnsureAvailable(2, "UInt16");
        var value = _span.ReadUInt16(ref Position);
        if (IsPC) value = BinaryPrimitives.ReverseEndianness(value);
        AdvanceStream(2);
        return value;
    }

    public uint ReadUInt32()
    {
        EnsureAvailable(4, "UInt32");
        var value = _span.ReadUInt32(ref Position);
        if (IsPC) value = BinaryPrimitives.ReverseEndianness(value);
        AdvanceStream(4);
        return value;
    }

    public ulong ReadUInt64()
    {
        EnsureAvailable(8, "UInt64");
        var value = _span.ReadUInt64(ref Position);
        if (IsPC) value = BinaryPrimitives.ReverseEndianness(value);
        AdvanceStream(8);
        return value;
    }

    public float ReadFloat()
    {
        EnsureAvailable(4, "Float");
        if (IsPC) return BitConverter.Int32BitsToSingle(ReadInt32());
        var value = _span.ReadFloat(ref Position);
        AdvanceStream(4);
        return value;
    }

    public byte ReadByte()
    {
        EnsureAvailable(1, "Byte");
        var value = _span.ReadByte(ref Position);
        AdvanceStream(1);
        return value;
    }

    public Vec4 ReadVec4()
    {
        EnsureAvailable(16, "Vec4");
        if (IsPC) return new Vec4 { A = ReadFloat(), R = ReadFloat(), G = ReadFloat(), B = ReadFloat() };
        var value = _span.ReadVec4(ref Position);
        AdvanceStream(16);
        return value;
    }

    public bool ReadBool()
    {
        var start = Position;
        try
        {
            EnsureAvailable(1, "Boolean");
            var value = _span.ReadBool(ref Position);
            AdvanceStream(Position - start);
            return value;
        }
        catch (Exception ex) when (ex is not Iw4UnsupportedTypeException && ex is not InvalidDataException { InnerException: not null })
        {
            throw ReadFailure("Boolean", start, ex);
        }
    }

    public string ReadCString()
    {
        var start = Position;
        try
        {
            var value = _span.ReadCStringAt(ref Position);
            AdvanceStream(Position - start);
            return value;
        }
        catch (Exception ex) when (ex is not Iw4UnsupportedTypeException && ex is not InvalidDataException { InnerException: not null })
        {
            throw ReadFailure("CString", start, ex);
        }
    }

    public string ReadAlignedCString(int alignment = 4)
    {
        var value = ReadCString();
        AlignPosition(alignment);
        return value;
    }

    public string ReadString(int length)
    {
        EnsureAvailable(length, $"String[{length}]");
        var value = _span.ReadString(ref Position, length);
        AdvanceStream(length);
        return value;
    }

    // Alignment belongs to PHYSICAL memory. The serialized stream contains only the payload.
    internal int SkipPhysical(int length, int alignment)
    {
        PushStreamBlock(ZoneStreamBlock.Physical);
        try
        {
            AlignStreamOnly(alignment);
            int start = _streamBlocks?.ActivePosition ?? -1;
            Skip(length);
            return start;
        }
        finally { PopStreamBlock(); }
    }

    public void SkipLarge(int length, int alignment = 4)
    {
        int start = Position;
        Skip(length);
        Blocks?.LargeWalk?.ArrayBytes(start, length, alignment);
    }

    public void Skip(int length)
    {
        if (length < 0 || length > _span.Length - Position)
            throw new InvalidDataException($"Invalid serialized length {length} at 0x{Position:X}.");
        Position += length;
        AdvanceStream(length);
    }

    public byte[] ReadBytes(int length)
    {
        EnsureAvailable(length, $"Byte[{length}]");
        var value = _span.Read(ref Position, length);
        AdvanceStream(length);
        return value;
    }

    public ZonePointer<T> ReadAssetAlias<T>() where T : BaseAsset
    {
        var pointer = ReadPointer<T>();
        _streamBlocks?.Allocations.BindAlias(pointer);
        Blocks?.LargeWalk?.Alias(Position - 4, pointer);
        return pointer;
    }

    public ZonePointer<T> ReadPointer<T>(string? label = null)
    {
        EnsureAvailable(4, $"Pointer<{typeof(T).Name}>");
        if (IsPC) return new ZonePointer<T>(ReadInt32());
        var value = Memory.ReadPointer<T>(_span, ref Position);
        Blocks?.LargeWalk?.Direct(Position - 4, value, label);
        AdvanceStream(4);
        return value;
    }

    public ZonePointer<T> ReadPointer<T>(ZoneValueReader<T> reader)
    {
        return ReadPointer<T>((ref ZoneReadContext context, ZonePointer<T> pointer) =>
        {
            var value = context.ReadPointerValue(pointer, reader);
            pointer.SetResult(value);
        });
    }

    public ZonePointer<T> ReadPointer<T>(ZonePointerResolver<T> resolver)
    {
        var pointer = ReadPointer<T>();
        ResolvePointer(pointer, resolver);
        return pointer;
    }

    public ZonePointer<T> ReadInlinePointer<T>(ZonePointerResolver<T> resolver)
    {
        var pointer = ReadPointer<T>();
        ResolveInlinePointer(pointer, resolver);
        return pointer;
    }

    public void ResolvePointer<T>(ZonePointer<T> pointer, ZonePointerResolver<T> resolver)
    {
        if (pointer.IsResolved)
            return;

        try
        {
            switch (pointer.Kind)
            {
                case PointerKind.Null:
                    pointer.SetResult(default);
                    break;
                case PointerKind.Inline:
                    AddInlineResolver(pointer, resolver);
                    break;
                case PointerKind.Offset:
                    pointer.SetResult(default);
                    break;
            }
        }
        catch (Exception ex) when (ex is not Iw4UnsupportedTypeException && ex is not InvalidDataException { InnerException: not null })
        {
            throw PointerFailure(pointer, typeof(T).Name, ex);
        }
    }

    // A packed field can precede the inline sibling it uses. Record loader order
    // through the same queue as inline children, without consuming any bytes.
    internal void QueuePointerUse(Pointer pointer)
    {
        if (pointer.Kind == PointerKind.Offset && Blocks?.LargeWalk is { } walk)
            (_deferInlinePointers ? _deferredResolvers : _inlineResolvers).Add(new AliasUse(pointer, walk));
    }

    public void ResolveInlinePointer<T>(ZonePointer<T> pointer, ZonePointerResolver<T> resolver)
    {
        if (pointer.IsResolved)
            return;

        try
        {
            switch (pointer.Kind)
            {
                case PointerKind.Null:
                    pointer.SetResult(default);
                    break;
                case PointerKind.Offset:
                    if (pointer is ZonePointer<Material> or ZonePointer<MenuDef> or ZonePointer<FxEffectDef> or ZonePointer<XModel>
                        or ZonePointer<ExpressionString> or ZonePointer<Statement> or ZonePointer<ushort[]> or ZonePointer<float[]>
                        or ZonePointer<ZonePointer<string>[]> or ZonePointer<ZonePointer<XModel>[]>)
                        QueuePointerUse(pointer);
                    pointer.SetResult(default);
                    break;
                case PointerKind.Inline:
                    AddInlineResolver(pointer, resolver);
                    break;
            }
        }
        catch (Exception ex) when (ex is not Iw4UnsupportedTypeException && ex is not InvalidDataException { InnerException: not null })
        {
            throw PointerFailure(pointer, typeof(T).Name, ex);
        }
    }

    public void ResolveInlinePointerDeferred<T>(ZonePointer<T> pointer, ZonePointerResolver<T> resolver)
    {
        if (pointer.IsResolved)
            return;

        try
        {
            switch (pointer.Kind)
            {
                case PointerKind.Null:
                case PointerKind.Offset:
                    pointer.SetResult(default);
                    break;
                case PointerKind.Inline:
                    _deferredResolvers.Add(new QueuedZonePointerResolver<T>(pointer, resolver));
                    break;
            }
        }
        catch (Exception ex) when (ex is not Iw4UnsupportedTypeException && ex is not InvalidDataException { InnerException: not null })
        {
            throw PointerFailure(pointer, typeof(T).Name, ex);
        }
    }

    public void ResolvePointerDeferred<T>(ZonePointer<T> pointer, ZonePointerResolver<T> resolver)
    {
        if (pointer.IsResolved)
            return;

        try
        {
            switch (pointer.Kind)
            {
                case PointerKind.Null:
                    pointer.SetResult(default);
                    break;
                case PointerKind.Inline:
                    _deferredResolvers.Add(new QueuedZonePointerResolver<T>(pointer, resolver));
                    break;
                case PointerKind.Offset:
                    pointer.SetResult(default);
                    break;
            }
        }
        catch (Exception ex) when (ex is not Iw4UnsupportedTypeException && ex is not InvalidDataException { InnerException: not null })
        {
            throw PointerFailure(pointer, typeof(T).Name, ex);
        }
    }

    internal void ResolveInlinePointerNow<T>(ZonePointer<T> pointer, ZonePointerResolver<T> resolver)
    {
        if (pointer.IsResolved)
            return;

        switch (pointer.Kind)
        {
            case PointerKind.Null:
                pointer.SetResult(default);
                return;
            case PointerKind.Offset:
                pointer.SetResult(default);
                return;
            case PointerKind.Inline:
                break;
        }

        var start = Position;
        Blocks?.LargeWalk?.Begin(pointer);
        Memory.ResolvePointer(pointer, Position);

        try
        {
            resolver(ref this, pointer);
            pointer.SetSourceSpan(start, Position - start);
            Trace?.Invoke(typeof(T).Name, start, Position);
        }
        catch (Exception ex) when (ex is not Iw4UnsupportedTypeException && ex is not InvalidDataException { InnerException: not null })
        {
            throw PointerFailure(pointer, typeof(T).Name, ex);
        }
    }

    public T ReadPointerValue<T>(ZonePointer<T> pointer, ZoneValueReader<T> reader)
    {
        var start = Position;
        Memory.ResolvePointer(pointer, Position);

        if (pointer.Kind != PointerKind.Offset)
        {
            try
            {
                var value = reader(ref this);
                pointer.SetSourceSpan(start, Position - start);
                return value;
            }
            catch (Exception ex) when (ex is not Iw4UnsupportedTypeException && ex is not InvalidDataException { InnerException: not null })
            {
                throw PointerFailure(pointer, typeof(T).Name, ex);
            }
        }

        return default!;
    }

    // Share block positions but keep local fixups separate from the parent queue.
    public ZoneReadContext ChildContext() => new(_span, Position, _streamBlocks, IsPC) { Trace = Trace };

    public void ResolveQueued()
    {
        var resolvedCount = 0;

        while (_inlineResolvers.Count > 0 || _deferredResolvers.Count > 0)
        {
            if (++resolvedCount > 1_000_000)
            {
                throw new InvalidDataException(
                    $"Stopped resolving inline zone pointers after {resolvedCount:N0} entries at zone offset 0x{Position:X8} ({Position:N0}); remaining queued pointers: {_inlineResolvers.Count:N0}, deferred pointers: {_deferredResolvers.Count:N0}.");
            }

            if (_inlineResolvers.Count == 0)
            {
                _inlineResolvers.AddRange(_deferredResolvers);
                _deferredResolvers.Clear();
            }

            var resolver = _inlineResolvers[0];
            _inlineResolvers.RemoveAt(0);

            var olderSiblingCount = _inlineResolvers.Count;
            var olderDeferredCount = _deferredResolvers.Count;
            resolver.Resolve(ref this);

            var nestedCount = _inlineResolvers.Count - olderSiblingCount;
            var nestedDeferredCount = _deferredResolvers.Count - olderDeferredCount;
            var deferredInsertIndex = 0;
            if (nestedCount > 0 && olderSiblingCount > 0)
            {
                var nestedResolvers = _inlineResolvers.GetRange(olderSiblingCount, nestedCount);
                _inlineResolvers.RemoveRange(olderSiblingCount, nestedCount);

                _inlineResolvers.InsertRange(0, nestedResolvers);
                deferredInsertIndex = nestedResolvers.Count;
            }

            if (nestedDeferredCount > 0)
            {
                var nestedDeferredResolvers = _deferredResolvers.GetRange(olderDeferredCount, nestedDeferredCount);
                _deferredResolvers.RemoveRange(olderDeferredCount, nestedDeferredCount);

                _inlineResolvers.InsertRange(deferredInsertIndex, nestedDeferredResolvers);
            }
        }
    }

    public void PromoteDeferredPointers()
    {
        if (_deferredResolvers.Count == 0)
            return;

        _inlineResolvers.InsertRange(0, _deferredResolvers);
        _deferredResolvers.Clear();
    }

    private void AddInlineResolver<T>(
        ZonePointer<T> pointer,
        ZonePointerResolver<T> resolver,
        ZoneStreamBlock? block = null,
        int alignment = 0)
    {
        var queuedResolver = new QueuedZonePointerResolver<T>(pointer, resolver, block, alignment);
        if (_deferInlinePointers)
            _deferredResolvers.Add(queuedResolver);
        else
            _inlineResolvers.Add(queuedResolver);
    }

    /// <summary>Resolve an inline/insert pointer with its data read while <paramref name="block"/>
    /// is the active stream block (so per-block alignment is correct). Offset/Null → default.</summary>
    public void ResolvePointerInBlock<T>(ZonePointer<T> pointer, ZoneStreamBlock block, ZonePointerResolver<T> resolver)
        => ResolvePointerInBlockCore(pointer, block, alignment: 0, resolver);

    /// <summary>As <see cref="ResolvePointerInBlock{T}"/>, but aligns the block's cursor to
    /// <paramref name="alignment"/> before reading (e.g. shader bytecode is 4-byte aligned in TEMP).</summary>
    public void ResolvePointerAlignedInBlock<T>(ZonePointer<T> pointer, ZoneStreamBlock block, int alignment, ZonePointerResolver<T> resolver)
        => ResolvePointerInBlockCore(pointer, block, alignment, resolver);

    private void ResolvePointerInBlockCore<T>(ZonePointer<T> pointer, ZoneStreamBlock block, int alignment, ZonePointerResolver<T> resolver)
    {
        if (pointer.IsResolved)
            return;

        try
        {
            switch (pointer.Kind)
            {
                case PointerKind.Null:
                case PointerKind.Offset:
                    if (pointer.Kind == PointerKind.Offset) QueuePointerUse(pointer);
                    pointer.SetResult(default);
                    break;
                case PointerKind.Inline:
                    AddInlineResolver(pointer, resolver, block, alignment);
                    break;
            }
        }
        catch (Exception ex) when (ex is not Iw4UnsupportedTypeException && ex is not InvalidDataException { InnerException: not null })
        {
            throw PointerFailure(pointer, typeof(T).Name, ex);
        }
    }

    public void AlignPosition(int alignment)
    {
        if (alignment <= 0)
            throw new InvalidDataException($"Cannot align zone position with invalid alignment {alignment:N0}.");

        var remainder = Position % alignment;
        if (remainder == 0)
            return;

        var padding = alignment - remainder;
        Position += padding;
        AdvanceStream(padding);
    }

    // ---- Multi-block stream bookkeeping (IW4 XFILE_BLOCK model) ----
    //
    // Reads advance both the sequential Position and the active block's position (AdvanceStream).
    // Alignment / insert reservation operate on the active block (whose position differs from
    // Position by a per-block constant), so block-targeted data (e.g. shader bytecode in TEMP)
    // aligns to its own block cursor — see ZoneReadStreamBlocks.

    private void AdvanceStream(int byteCount) => _streamBlocks?.Advance(byteCount);

    public void PushStreamBlock(ZoneStreamBlock block) => _streamBlocks?.PushStreamBlock(block);

    public void PopStreamBlock() => _streamBlocks?.PopStreamBlock();

    /// <summary>Aligns the active block's position, then advances the sequential Position by the
    /// same padding (so the two stay in lockstep). This is the alignment standalone shaders need.</summary>
    public void AlignStreamAndPosition(int alignment)
    {
        if (_streamBlocks is null)
        {
            AlignPosition(alignment);
            return;
        }

        var padding = _streamBlocks.AlignAndGetPadding(alignment);
        if (padding == 0)
            return;

        EnsureAvailable(padding, $"Stream alignment padding ({alignment})");
        Position += padding;
    }

    /// <summary>Aligns ONLY the active block's position — the sequential Position (the file byte
    /// cursor) is left alone. Used for image pixel data, which is 128-aligned in block memory but
    /// stored contiguously in the file (no on-disk padding), unlike shader bytecode.</summary>
    public void AlignStreamOnly(int alignment) => _streamBlocks?.Align(alignment);

    private void EnsureAvailable(int length, string operation)
    {
        if (length < 0)
            throw new InvalidDataException($"Cannot read {operation} with negative length {length:N0} at zone offset 0x{Position:X8} ({Position:N0}).");

        if (Position < 0 || Position + length > _span.Length)
            throw new InvalidDataException($"Cannot read {operation} ({length:N0} byte(s)) at zone offset 0x{Position:X8} ({Position:N0}); zone length is 0x{_span.Length:X8} ({_span.Length:N0}).");
    }

    private static InvalidDataException ReadFailure(string operation, int position, Exception innerException)
    {
        return new InvalidDataException($"Failed to read {operation} at zone offset 0x{position:X8} ({position:N0}).", innerException);
    }

    private InvalidDataException PointerFailure<T>(ZonePointer<T> pointer, string typeName, Exception innerException)
    {
        return new InvalidDataException(
            $"Failed to resolve {pointer.Kind} pointer for {typeName}; raw=0x{pointer.Raw:X8}, offset=0x{pointer.Offset:X8}, current zone offset=0x{Position:X8} ({Position:N0}).",
            innerException);
    }
}
