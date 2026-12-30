using System.Buffers.Binary;

namespace FastFileLib.Iw4;

/// <summary>
/// Read-only inference for PS3 XSurface buffers. LARGE addresses increase in allocation order.
/// Other allocations between buffers can increase the distance, never decrease it.
/// </summary>
internal static class LargeSurfaceBuffers
{
    private enum StreamKind { Position, Attributes, Indices, LodCell, MaterialCell }

    private readonly record struct Shape(StreamKind Kind, int Count, int Vertices = 0)
    {
        public int Bytes => Kind switch
        {
            StreamKind.LodCell or StreamKind.MaterialCell => 4,
            StreamKind.Indices => Count * 6,
            _ => Count * 16
        };
    }

    private readonly record struct Source(int FileOffset, long MinimumAddress, Iw4ModelLod? Lod,
        Iw4SurfaceMaterial? Material = null, long TableStart = -1, bool Unknown = false);

    private sealed class Target(int address, Shape shape, long firstUse)
    {
        public int Address { get; } = address;
        public Shape Shape { get; } = shape;
        public long FirstUse { get; } = firstUse;
        public List<Action<Source>> Users { get; } = [];
        public List<Source> Candidates { get; } = [];
    }

    internal static void Infer(byte[] zone, ZoneReadStreamBlocks blocks)
    {
        Infer(zone, blocks, materials: false);
        if (blocks.Models.Any(m => m.Handles.Any(h => h.Pointer > 0 && !h.DefinitionOffset.HasValue)))
            Infer(zone, blocks, materials: true);
    }

    // Material constraints may fail independently. Never use tentative material links to bind geometry.
    private static void Infer(byte[] zone, ZoneReadStreamBlocks blocks, bool materials)
    {
        var allocations = blocks.Allocations;
        if (allocations.PoolBlockOffset is not int pool) return;
        var sources = new Dictionary<Shape, List<Source>>();
        var targets = new SortedDictionary<int, Target>();
        long minimum = pool + allocations.PoolBytes;
        var materialCell = new Shape(StreamKind.MaterialCell, 1);
        var outside = materials ? OtherMaterials(blocks) : new Queue<int>();
        foreach (var model in blocks.Models.OrderBy(m => m.Offset))
        {
            if (materials && !RecordHandles(model)) return;
            foreach (var lod in model.Lods)
            {
                // An insert reserves a four-byte cell before its group. A plain inline group
                // consumes its children without creating an addressable alias cell.
                var cell = new Shape(StreamKind.LodCell, lod.SurfaceCount);
                var pointer = new Pointer(lod.RawPointer);
                if (pointer.IsInsert)
                    AddSource(cell, -1, lod);
                else if (pointer.Kind == PointerKind.Offset &&
                    !Reference(cell, pointer, source =>
                    {
                        if (source.Lod is not { Surfaces.Length: > 0 } provider) return;
                        lod.InferredProvider = provider;
                        allocations.InferredLodGroups++;
                    })) return;

                minimum += (long)lod.Surfaces.Length * XSurfaceReader.SurfaceSize;
                foreach (var surface in lod.Surfaces)
                {
                    var root = zone.AsSpan(surface.Offset, XSurfaceReader.SurfaceSize);
                    if (root[2] == 0x10 && root[1] == 0) continue; // all streams in PHYSICAL
                    if (root[2] is not (5 or 7 or 13 or 15 or 21 or 23)) return;
                    if (!Record(StreamKind.Position, surface, 24, surface.VertexOffset) ||
                        root[1] != 0 && !Record(StreamKind.Attributes, surface, 36, surface.AttributeOffset) ||
                        !Record(StreamKind.Indices, surface, 8, surface.IndexOffset))
                        return;
                }
            }
        }
        if (targets.Count == 0 || minimum > blocks.LargeSize) return;

        // Limit candidate storage for malformed or highly repetitive inputs. A partial set of
        // constraints could give misleading results, so publish nothing until both passes succeed.
        int remaining = 1_000_000;
        var ordered = targets.Values.ToArray();
        foreach (var target in ordered)
        {
            if (!sources.TryGetValue(target.Shape, out var buffers)) return;
            foreach (var source in buffers)
            {
                if (source.MinimumAddress > target.Address || source.MinimumAddress > target.FirstUse ||
                    source.MinimumAddress == target.FirstUse && !source.Unknown) break;
                if (--remaining < 0) return;
                // Leave room for every known subsequent stream, allowing up to three bytes
                // of final alignment that need not be present at the end of the block.
                if (target.Address + minimum - source.MinimumAddress <= blocks.LargeSize + 3L)
                    target.Candidates.Add(source);
            }
            if (target.Candidates.Count == 0) return;
        }
        for (int i = 1; i < ordered.Length; i++)
            if (!Narrow(ordered[i], ordered[i - 1])) return;
        for (int i = ordered.Length - 2; i >= 0; i--)
            if (!Narrow(ordered[i], ordered[i + 1])) return;

        if (materials && !ConsistentTables(ordered)) return;
        foreach (var target in ordered)
        {
            if (materials != (target.Shape.Kind == StreamKind.MaterialCell)) continue;
            if (target.Candidates is not [var source] || source.Unknown) continue;
            foreach (var bind in target.Users) bind(source);
        }

        bool RecordHandles(Iw4ModelGeometry model)
        {
            if (!sources.TryGetValue(materialCell, out var cells)) sources.Add(materialCell, cells = []);
            // Other asset types may have defined addressable cells in this gap. Allow any
            // number of them without assigning a provider or charging bytes.
            if (outside.TryPeek(out int next) && next < model.Offset)
            {
                cells.Add(new(-1, minimum, null, Unknown: true));
                while (outside.TryPeek(out next) && next < model.Offset) outside.Dequeue();
            }
            long start = minimum;
            foreach (var handle in model.Handles)
            {
                var pointer = new Pointer(handle.Pointer);
                if (pointer.IsInsert) return false;
                if (pointer.Kind == PointerKind.Inline && handle.DefinitionOffset.HasValue)
                    cells.Add(new(-1, minimum, null, handle, start));
                else if (pointer.Kind == PointerKind.Offset && !handle.DefinitionOffset.HasValue &&
                    !Reference(materialCell, pointer, source =>
                    {
                        handle.InferredProvider = source.Material;
                        allocations.InferredMaterialHandles++;
                    })) return false;
                minimum += 4;
            }
            return true;
        }

        void AddSource(Shape shape, int offset, Iw4ModelLod? lod = null)
        {
            if (!sources.TryGetValue(shape, out var list)) sources.Add(shape, list = []);
            list.Add(new(offset, minimum, lod));
            // Count only guaranteed bytes. Each following stream is at least four-byte aligned.
            minimum += (shape.Bytes + 3) & ~3;
        }

        bool Record(StreamKind kind, XSurface surface, int field, int fileOffset)
        {
            var shape = kind == StreamKind.Indices
                ? new Shape(kind, surface.TriangleCount, surface.VertexCount)
                : new Shape(kind, surface.VertexCount);
            if (shape.Bytes == 0) return true;
            if (fileOffset >= 0)
            {
                AddSource(shape, fileOffset);
                return true;
            }
            var pointer = new Pointer(BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(surface.Offset + field)));
            return Reference(shape, pointer, source =>
            {
                switch (kind)
                {
                    case StreamKind.Position: surface.InferredVertexOffset = source.FileOffset; break;
                    case StreamKind.Attributes: surface.InferredAttributeOffset = source.FileOffset; break;
                    case StreamKind.Indices: surface.InferredIndexOffset = source.FileOffset; break;
                }
                allocations.InferredLargeBuffers++;
            });
        }

        bool Reference(Shape shape, Pointer pointer, Action<Source> bind)
        {
            int address = pointer.Offset;
            int alignment = shape.Kind is StreamKind.LodCell or StreamKind.MaterialCell ? 4 : 16;
            if (pointer.StreamBlockIndex != (int)ZoneStreamBlock.Large || address % alignment != 0 ||
                address < pool + allocations.PoolBytes || address > blocks.LargeSize - shape.Bytes)
                return false;
            if (!targets.TryGetValue(address, out var target))
                targets.Add(address, target = new(address, shape, minimum));
            if (target.Shape != shape) return false;
            target.Users.Add(bind);
            return true;
        }
    }

    private static bool ConsistentTables(Target[] targets)
    {
        var bases = new Dictionary<long, long>();
        foreach (var target in targets)
        {
            if (target.Candidates is not [{ Material: not null } source]) continue;
            long address = target.Address - (source.MinimumAddress - source.TableStart);
            if (!bases.TryAdd(source.TableStart, address) && bases[source.TableStart] != address)
                return false;
        }
        return true;
    }

    private static Queue<int> OtherMaterials(ZoneReadStreamBlocks blocks)
    {
        var inline = blocks.Models.SelectMany(m => m.Handles)
            .Where(h => h.Pointer == -1).Select(h => h.DefinitionOffset).ToHashSet();
        return new(blocks.Materials.Select(m => m.Offset).Where(o => !inline.Contains(o)).Order());
    }

    // In each direction retain only candidates that can extend a consistent chain of
    // earlier/later buffers. Sorted candidate lists let the valid window move in one pass.
    private static bool Narrow(Target current, Target neighbor)
    {
        int gap = neighbor.Address - current.Address;
        int index = 0;
        current.Candidates.RemoveAll(source =>
        {
            long low = source.MinimumAddress + (gap < 0 ? gap : 0);
            long high = source.MinimumAddress + (gap < 0 ? 0 : gap);
            while (index < neighbor.Candidates.Count && neighbor.Candidates[index].MinimumAddress < low)
                index++;
            for (int i = index; i < neighbor.Candidates.Count; i++)
            {
                var other = neighbor.Candidates[i];
                if (other.MinimumAddress > high) break;
                if (other.MinimumAddress == source.MinimumAddress && !source.Unknown && !other.Unknown) continue;
                // Within an array the distance is exact, including intervening non-inline cells.
                if (source.Material != null && other.TableStart == source.TableStart &&
                    other.MinimumAddress - source.MinimumAddress != gap) continue;
                return false;
            }
            return true;
        });
        return current.Candidates.Count != 0;
    }
}
