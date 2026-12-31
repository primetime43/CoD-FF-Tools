using System.Buffers.Binary;

namespace FastFileLib.Iw4;

internal static class XSurfaceReader
{
    internal const int SurfaceSize = 0x54;

    // Replay only the inline LARGE streams already consumed by ReadSurface.
    // The caller must independently verify the end against a stored address.
    internal static long LargeEnd(byte[] zone, XSurface[] surfaces, long block, LargeSurfaceBuffers.Replay streams)
    {
        block += SurfaceSize * (long)surfaces.Length;
        foreach (var surface in surfaces)
        {
            var skin = surface.Skin;
            if (skin.BlendOffset >= 0)
                block = ((block + 1) & ~1L) + 2L * (skin.One + 3 * skin.Two + 5 * skin.Three + 7 * skin.Four);
            bool rigid = zone[surface.Offset + 1] == 0;
            bool physical = rigid && zone[surface.Offset + 2] == 0x10;
            if (!physical) block = streams.Positions(zone, surface, block);
            if (!rigid) block = streams.Attributes(zone, surface, block);
            if (surface.RigidLists.Length > 0)
            {
                block = ((block + 3) & ~3L) + 12L * surface.RigidLists.Length;
                foreach (var list in surface.RigidLists)
                    if (list.Tree is { } tree)
                    {
                        block = ((block + 3) & ~3L) + 40;
                        block = ((block + 15) & ~15L) + 16L * tree.Nodes.Length + 2L * tree.FirstTriangles.Length;
                    }
            }
            if (!physical) block = streams.Indices(zone, surface, block);
        }
        return block;
    }

    public static void ReadLods(ref ZoneReadContext context, XModel model)
    {
        foreach (var lod in model.LodInfo)
        {
            if (lod.SurfIndex + lod.NumSurfs > model.NumSurfs)
                throw new InvalidDataException($"XModel LOD exceeds surface count at 0x{model.Offset:X}.");
            if (lod.ModelSurfs?.Result is { } shared && shared.Count != lod.NumSurfs)
                throw new InvalidDataException($"Shared XModelSurfs count mismatch at 0x{model.Offset:X}.");
            context.ResolveInlinePointerNow(lod.ModelSurfs!, (ref ZoneReadContext c, ZonePointer<XModelSurfs> p) =>
                p.SetResult(ReadGroup(ref c, lod.NumSurfs)));
        }
    }

    public static XModelSurfs Read(ref ZoneReadContext c) => ReadGroup(ref c, null);

    private static XModelSurfs ReadGroup(ref ZoneReadContext c, int? expected)
    {
        int start = c.Position;
        var name = c.ReadPointer<string>();
        var surfaces = c.ReadPointer<XSurface[]>();
        ushort count = c.ReadUInt16();
        c.Skip(2);
        var masks = new uint[6];
        for (int i = 0; i < masks.Length; i++) masks[i] = c.ReadUInt32();
        GenericReader.ResolveStringPointerNow(ref c, name);
        bool external = count == 0 && surfaces.Kind == PointerKind.Null && name.Result?.StartsWith(',') == true;
        if (!external && (expected.HasValue && count != expected.Value || surfaces.Kind != PointerKind.Inline))
            throw new InvalidDataException($"Invalid XModelSurfs at 0x{start:X}, expected {expected?.ToString() ?? "inline array"}, found {count}.");
        c.ResolveInlinePointerNow(surfaces, (ref ZoneReadContext s, ZonePointer<XSurface[]> array) =>
        {
            int roots = s.Position;
            s.Skip(count * SurfaceSize);
            var values = new XSurface[count];
            for (int i = 0; i < count; i++)
                values[i] = ReadSurface(ref s, roots + i * SurfaceSize);
            array.SetResult(values);
        });
        return new XModelSurfs { Offset = start, NamePtr = name, Count = count, Surfaces = surfaces, PartMasks = masks };
    }

    private static XSurface ReadSurface(ref ZoneReadContext c, int offset)
    {
        var root = c.Span.Slice(offset, SurfaceSize);
        int vertices = U16(root, 4), triangles = U16(root, 6);
        // Each extra bone contributes a bone offset and a weight to the blend stream.
        int one = U16(root, 12), two = U16(root, 14), three = U16(root, 16), four = U16(root, 18);
        int blend = one + two + three + four;
        int rigid = I32(root, 48);
        if ((blend != 0 && blend != vertices) || rigid < 0 || rigid > vertices)
            throw new InvalidDataException($"Unsupported XSurface at 0x{offset:X}, {vertices} vertices, {triangles} triangles, blend {blend}, rigid {rigid}.");

        int blendOffset = Inline(root, 20, blend) ? c.Position : -1;
        if (blendOffset >= 0) c.Skip(2 * (one + 3 * two + 5 * three + 7 * four));
        int vertexOffset = Inline(root, 24, vertices) ? c.Position : -1;
        // The sampled 0x10 weapon surfaces place all three streams in PHYSICAL.
        // Other sampled layouts share positions and indices through LARGE.
        bool physicalGeometry = root[1] == 0 && root[2] == 0x10;
        if (vertexOffset >= 0)
        {
            if (physicalGeometry) c.SkipPhysical(vertices * 16, 16);
            else c.Skip(vertices * 16);
        }
        int attributes = Inline(root, 36, vertices) ? c.Position : -1;
        // Rigid surface attributes use PHYSICAL. Skinned surfaces keep both streams in LARGE.
        int physical = -1;
        if (attributes >= 0)
        {
            if (root[1] == 0) physical = c.SkipPhysical(vertices * 16, 16);
            else c.Skip(vertices * 16);
        }
        if (!Inline(root, 52, rigid)) rigid = 0;
        int lists = c.Position;
        c.Skip(rigid * 12);
        var rigidLists = new RigidVertices[rigid];
        for (int i = 0; i < rigid; i++)
        {
            var row = c.Span[(lists + i * 12)..];
            int tree = I32(row, 8);
            if (tree is not (0 or -1))
                throw new InvalidDataException($"Unsupported collision tree at 0x{c.Position:X}.");
            rigidLists[i] = new(U16(row, 0), U16(row, 2), U16(row, 4), U16(row, 6),
                tree == 0 ? null : ReadTree(ref c));
        }
        int indices = Inline(root, 8, triangles) ? c.Position : -1;
        if (indices >= 0)
        {
            if (physicalGeometry) c.SkipPhysical(triangles * 6, 16);
            else c.Skip(triangles * 6);
            for (int i = indices; i < c.Position; i += 2)
                if (U16(c.Span, i) >= vertices)
                    throw new InvalidDataException($"Invalid XSurface index at 0x{i:X} (root 0x{offset:X}).");
        }
        var surface = new XSurface {
            RigidLists = rigidLists,
            Skin = new(blendOffset, (ushort)one, (ushort)two, (ushort)three, (ushort)four, lists, rigid),
            TileMode = root[0], Offset = offset, VertexCount = (ushort)vertices,
            TriangleCount = (ushort)triangles, VertexOffset = vertexOffset, AttributeOffset = attributes, IndexOffset = indices, EndOffset = c.Position };
        if (root[1] == 0 && vertices > 0)
            c.Blocks?.RecordAttributes(surface, physical, new Pointer(I32(root, 36)));
        if (c.Blocks?.LargeWalk is { } walk)
        {
            if (vertexOffset < 0 && vertices != 0) walk.Track(offset + 24, new StreamReference(I32(root, 24), surface, 24), "Surface positions");
            if (attributes < 0 && vertices != 0) walk.Track(offset + 36, new StreamReference(I32(root, 36), surface, 36), "Surface attributes");
            if (indices < 0 && triangles != 0) walk.Track(offset + 8, new StreamReference(I32(root, 8), surface, 8), "Surface indices");
        }
        return surface;
    }

    // Preview inference never satisfies a serialized stream reference.
    private sealed class StreamReference(int raw, XSurface surface, int fieldOffset) : Pointer(raw)
    {
        internal override bool HasTarget => fieldOffset switch
        {
            24 => surface.SharedVertexOffset >= 0,
            36 => surface.SharedAttributeOffset >= 0,
            8 => surface.SharedIndexOffset >= 0,
            _ => false
        };
    }

    private static SurfaceTree ReadTree(ref ZoneReadContext c)
    {
        int start = c.Position;
        var translation = XModelReader.ReadVec3(ref c);
        var scale = XModelReader.ReadVec3(ref c);
        int nodes = c.ReadInt32(), nodePtr = c.ReadInt32();
        int leaves = c.ReadInt32(), leafPtr = c.ReadInt32();
        if (nodePtr != -1 || leafPtr != -1 || nodes < 0 || leaves < 0 ||
            nodes * 16L + leaves * 2L > c.Span.Length - c.Position)
            throw new InvalidDataException($"Invalid XSurface tree at 0x{start:X}.");
        var bounds = new SurfaceNode[nodes];
        for (int i = 0; i < nodes; i++)
            bounds[i] = new(c.ReadUInt16(), c.ReadUInt16(), c.ReadUInt16(), c.ReadUInt16(),
                c.ReadUInt16(), c.ReadUInt16(), c.ReadUInt16(), c.ReadUInt16());
        var triangles = new ushort[leaves];
        for (int i = 0; i < leaves; i++) triangles[i] = c.ReadUInt16();
        return new(start, translation, scale, bounds, triangles);
    }

    private static bool Inline(ReadOnlySpan<byte> root, int field, int count)
    {
        var pointer = new Pointer(I32(root, field));
        if ((count == 0) != (pointer.Kind == PointerKind.Null) ||
            pointer.Kind == PointerKind.Offset && pointer.StreamBlockIndex is not (1 or 4))
            throw new InvalidDataException($"Invalid XSurface pointer at +0x{field:X}: 0x{pointer.Raw:X8}.");
        return pointer.Kind == PointerKind.Inline;
    }

    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
    private static int I32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data[offset..]);
}
