using System.Buffers.Binary;

namespace FastFileLib.Iw4;

/// <summary>
/// Resolve shared PS3 XSurface buffers by replay. When replay is incomplete,
/// allocation order supplies a separate, read-only preview fallback.
/// </summary>
internal static class LargeSurfaceBuffers
{
    // Store only the typed streams encountered by the loader. Apply links
    // after the enclosing interval has passed its file and block end checks.
    internal sealed class Replay
    {
        private readonly Dictionary<(long Address, Shape Layout), int> _providers = [];
        private readonly List<(XSurface Surface, StreamKind Kind, long Address, Shape Layout, int File)> _rows = [];

        public long Positions(byte[] zone, XSurface surface, long block) =>
            Record(zone, surface, block, StreamKind.Position, 24, surface.VertexOffset);

        public long Attributes(byte[] zone, XSurface surface, long block) =>
            Record(zone, surface, block, StreamKind.Attributes, 36, surface.AttributeOffset);

        public long Indices(byte[] zone, XSurface surface, long block) =>
            Record(zone, surface, block, StreamKind.Indices, 8, surface.IndexOffset);

        private long Record(byte[] zone, XSurface surface, long block, StreamKind kind, int field, int file)
        {
            var layout = kind == StreamKind.Indices
                ? new Shape(kind, surface.TriangleCount, surface.VertexCount)
                : new Shape(kind, surface.VertexCount);
            if (layout.Bytes == 0) return block;
            if (file >= 0)
            {
                block = (block + 15) & ~15L;
                _rows.Add((surface, kind, block, layout, file));
                return block + layout.Bytes;
            }
            var pointer = new Pointer(BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(surface.Offset + field)));
            if (pointer.StreamBlockIndex == (int)ZoneStreamBlock.Large)
                _rows.Add((surface, kind, pointer.Offset, layout, -1));
            return block;
        }

        public void Commit(Iw4Allocations stats)
        {
            foreach (var (surface, kind, address, layout, file) in _rows)
            {
                if (file >= 0)
                {
                    _providers.Add((address, layout), file);
                    continue;
                }
                if (!_providers.TryGetValue((address, layout), out int offset)) continue;
                switch (kind)
                {
                    case StreamKind.Position: surface.SharedVertexOffset = offset; break;
                    case StreamKind.Attributes: surface.SharedAttributeOffset = offset; break;
                    case StreamKind.Indices: surface.SharedIndexOffset = offset; break;
                }
                stats.ResolvedLargeBuffers++;
                stats.ResolvedLargeDirect++;
            }
            _rows.Clear();
        }

        public void BeginInterval() => _rows.Clear();
    }

    private enum Pass { Geometry, Materials, Images }
    private enum StreamKind { Position, Attributes, Indices, LodCell, MaterialCell, ImageCell, WorldTable }

    private readonly record struct Shape(StreamKind Kind, int Count, int Vertices = 0)
    {
        public int Bytes => Kind switch
        {
            StreamKind.LodCell or StreamKind.MaterialCell or StreamKind.ImageCell => 4,
            StreamKind.Indices => Count * 6,
            _ => Count * 16
        };
    }

    private readonly record struct Source(int FileOffset, long MinimumAddress, Iw4ModelLod? Lod,
        Iw4SurfaceMaterial? Material = null, long TableStart = -1, bool Unknown = false, GfxImage? Image = null);

    private sealed class Target(int address, Shape shape, long firstUse)
    {
        public int Address { get; } = address;
        public Shape Shape { get; } = shape;
        public long FirstUse { get; } = firstUse;
        public MaterialTextureSemantic? Semantic { get; set; }
        public List<Action<Source>> Users { get; } = [];
        public List<Source> Candidates { get; } = [];
    }

    internal static void Infer(byte[] zone, ZoneReadStreamBlocks blocks, IReadOnlyList<string?> strings)
    {
        if (blocks.Allocations.ReplayedLargeBytes != null) return;
        if (blocks.Materials.Any(m => m.TextureTable?.Result?.Any(t =>
            t.Semantic != MaterialTextureSemantic.TS_WATER_MAP && t.Info?.Image is { Kind: PointerKind.Offset, Result: null }) == true))
        {
            Infer(zone, blocks, Pass.Images);
            // Refresh lightweight snapshots before binding shared LODs and material handles.
            if (blocks.Allocations.InferredImageLinks > 0)
            {
                blocks.Models.Clear();
                blocks.Models.AddRange(blocks.ModelDefinitions.Select(m => Iw4ModelGeometry.FromModel(m, strings)));
            }
        }
        var ambiguousLods = new Dictionary<int, HashSet<Iw4ModelLod>>();
        Infer(zone, blocks, Pass.Geometry, ambiguousLods);
        if (blocks.Models.Any(m => m.Handles.Any(h => h.Pointer > 0 && !h.DefinitionOffset.HasValue)))
            Infer(zone, blocks, Pass.Materials, ambiguousLods);
    }

    // Keep geometry independent if the longer material chain fails.
    private static void Infer(byte[] zone, ZoneReadStreamBlocks blocks, Pass pass,
        Dictionary<int, HashSet<Iw4ModelLod>>? ambiguousLods = null)
    {
        bool materials = pass != Pass.Geometry;
        // Reuse the image-table constraints on refreshed handles only after that chain succeeded.
        bool images = pass == Pass.Images || (pass == Pass.Materials && blocks.Allocations.InferredImageLinks > 0);
        var allocations = blocks.Allocations;
        if (allocations.PoolBlockOffset is not int pool) return;
        var sources = new Dictionary<Shape, List<Source>>();
        var targets = new SortedDictionary<int, Target>();
        long minimum = pool + allocations.PoolBytes;
        var materialCell = new Shape(StreamKind.MaterialCell, 1);
        var imageCell = new Shape(StreamKind.ImageCell, 1);
        var tables = images ? new Queue<Material>(blocks.Materials.OrderBy(m => m.Offset)) : new Queue<Material>();
        var otherImages = images ? OtherImages(blocks) : new Queue<GfxImage>();
        var outside = materials ? OtherMaterials(blocks) : new Queue<int>();
        var anchors = new Queue<(int FileOffset, int Address, int Size)>();
        foreach (var asset in allocations.PoolDefinitions<GfxWorld>())
        {
            var world = asset.Header;
            if (materials && world.InferredMaterialBlockOffset is int first && world.InferredPlacementBlockOffset is int second)
            {
                anchors.Enqueue((world.MaterialOffset, first, world.Materials.Length * 8));
                anchors.Enqueue((world.StaticModelOffset, second, world.Placements.Length * 44));
            }
        }
        var definitions = blocks.ModelDefinitions.ToDictionary(m => m.Offset);
        foreach (var model in blocks.Models.OrderBy(m => m.Offset))
        {
            if (!RecordWorldTables(model.Offset)) return;
            if (images && !RecordTextures(model.Offset)) return;
            // These inline children precede the handle array in LARGE. Count their
            // actual serialized spans, never the TEMP model root or shared arrays.
            var def = definitions[model.Offset];
            minimum += InlineLength(def.NamePtr) + InlineLength(def.BoneNames) + InlineLength(def.ParentList)
                + InlineLength(def.Quats) + InlineLength(def.Trans) + InlineLength(def.PartClassification)
                + InlineLength(def.BaseMat);
            if (model.Handles.Length > 0) minimum = (minimum + 3) & ~3L;
            if (materials && !RecordHandles(model)) return;
            if (images && !RecordTextures(model.Handles.Where(h => h.Pointer == -1)
                .Max(h => h.DefinitionOffset) ?? model.Offset)) return;
            for (int level = 0; level < model.Lods.Length; level++)
            {
                var lod = model.Lods[level];
                // An insert reserves a four-byte cell before its group. A plain inline group
                // consumes its children without creating an addressable alias cell.
                var cell = new Shape(StreamKind.LodCell, lod.SurfaceCount);
                var pointer = new Pointer(lod.RawPointer);
                if (pointer.Kind == PointerKind.Offset && lod.GroupOffset.HasValue) continue;
                if (pointer.IsInsert)
                    AddSource(cell, -1, lod);
                else if (pointer.Kind == PointerKind.Offset &&
                    !Reference(cell, pointer, source =>
                    {
                        if (source.Lod is not { Surfaces.Length: > 0 } provider) return;
                        lod.InferredProvider = provider;
                        allocations.InferredLodGroups++;
                    })) return;

                minimum += InlineLength(def.LodInfo[level].ModelSurfs?.Result?.NamePtr);
                if (lod.Surfaces.Length > 0) minimum = (minimum + 3) & ~3L;
                minimum += (long)lod.Surfaces.Length * XSurfaceReader.SurfaceSize;
                foreach (var surface in lod.Surfaces)
                {
                    var root = zone.AsSpan(surface.Offset, XSurfaceReader.SurfaceSize);
                    if (root[2] == 0x10 && root[1] == 0) continue; // all streams in PHYSICAL
                    if (root[2] is not (5 or 7 or 13 or 15 or 21 or 23)) return;
                    var skin = surface.Skin;
                    if (skin.BlendOffset >= 0)
                        minimum += 2 * (skin.One + 3 * skin.Two + 5 * skin.Three + 7 * skin.Four);
                    if (!Record(StreamKind.Position, surface, 24, surface.VertexOffset) ||
                        root[1] != 0 && !Record(StreamKind.Attributes, surface, 36, surface.AttributeOffset)) return;
                    // Rigid lists and trees are serialized between the attributes and indices.
                    int end = surface.IndexOffset >= 0 ? surface.IndexOffset : surface.EndOffset;
                    minimum += end - skin.RigidOffset;
                    if (!Record(StreamKind.Indices, surface, 8, surface.IndexOffset))
                        return;
                }
            }
            minimum += InlineLength(def.CollSurfs) + InlineLength(def.BoneInfo) + InlineLength(def.SurfaceValues);
        }
        if (!RecordWorldTables(int.MaxValue)) return;
        if (images && !RecordTextures(int.MaxValue)) return;
        if (targets.Count == 0 || minimum > blocks.LargeSize) return;

        // Limit candidate storage for malformed or highly repetitive inputs. A partial set of
        // constraints could give misleading results, so publish nothing until both passes succeed.
        int remaining = 1_000_000;
        var ordered = targets.Values.ToArray();
        foreach (var target in ordered)
        {
            if (target.Shape.Kind == StreamKind.WorldTable)
            {
                if (target.Address + minimum - target.FirstUse > blocks.LargeSize + 3L) return;
                continue;
            }
            if (!sources.TryGetValue(target.Shape, out var buffers)) return;
            foreach (var source in buffers)
            {
                if (source.MinimumAddress > target.Address || source.MinimumAddress > target.FirstUse ||
                    source.MinimumAddress == target.FirstUse && !source.Unknown) break;
                if (--remaining < 0) return;
                // Default images and external references can have a zero semantic.
                if ((target.Semantic is MaterialTextureSemantic.TS_COLOR_MAP or
                    MaterialTextureSemantic.TS_NORMAL_MAP or MaterialTextureSemantic.TS_SPECULAR_MAP) &&
                    source.Image is { Semantic: > 0 } image && image.Semantic != (byte)target.Semantic)
                    continue;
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
            // A complete material chain can eliminate earlier LOD candidates by accounting for
            // intervening allocations. Never replace a unique result or introduce a new candidate.
            if (target.Shape.Kind == StreamKind.LodCell && ambiguousLods != null)
            {
                if (pass == Pass.Geometry && target.Candidates.Count > 1)
                    ambiguousLods[target.Address] = new(target.Candidates.Select(c => c.Lod!), ReferenceEqualityComparer.Instance);
                if (pass == Pass.Materials && target.Candidates is [{ Lod: { } lod } candidate] &&
                    ambiguousLods.TryGetValue(target.Address, out var options) && options.Contains(lod))
                    foreach (var bind in target.Users) bind(candidate);
            }
            var owner = target.Shape.Kind switch
            {
                StreamKind.ImageCell => Pass.Images,
                StreamKind.MaterialCell => Pass.Materials,
                _ => Pass.Geometry
            };
            if (owner != pass || target.Shape.Kind == StreamKind.WorldTable) continue;
            if (target.Candidates is not [var source] || source.Unknown) continue;
            foreach (var bind in target.Users) bind(source);
        }

        // These tables have independently inferred LARGE origins. Keep the physical file
        // offsets only for ordering the allocations, never as pointer destinations.
        bool RecordWorldTables(int through)
        {
            while (anchors.TryPeek(out var table) && table.FileOffset < through)
            {
                anchors.Dequeue();
                if (images && !RecordTextures(table.FileOffset)) return false;
                if (materials) RecordOtherMaterials(table.FileOffset);
                if (table.Address < minimum || table.Address > blocks.LargeSize - table.Size)
                    return false;
                var anchor = new Target(table.Address, new(StreamKind.WorldTable, table.Size), minimum);
                anchor.Candidates.Add(new(-1, minimum, null));
                if (!targets.TryAdd(table.Address, anchor)) return false;
                minimum += table.Size;
            }
            return true;
        }

        bool RecordTextures(int through)
        {
            if (!sources.TryGetValue(imageCell, out var cells)) sources.Add(imageCell, cells = []);
            while (tables.TryPeek(out var nextMaterial) && nextMaterial.Offset <= through)
            {
                var material = tables.Dequeue();
                var textures = material.TextureTable?.Result ?? [];
                RecordOtherImages(material.Offset);
                // The image field is at +8 of each 12-byte entry. Inline image names follow
                // the entire table. Pointer and word arrays require four-byte alignment.
                minimum += InlineLength(material.Info?.NamePtr);
                if (textures.Length > 0) minimum = (minimum + 3) & ~3L;
                long start = minimum;
                foreach (var texture in textures)
                {
                    minimum += 8;
                    if (texture.Semantic != MaterialTextureSemantic.TS_WATER_MAP &&
                        texture.Info?.Image is { } pointer)
                    {
                        if (pointer.IsInsert) return false;
                        if (pointer.Kind == PointerKind.Inline && pointer.Result != null)
                            cells.Add(new(-1, minimum, null, TableStart: start, Image: pointer.Result));
                        else if (pointer.Kind == PointerKind.Offset && pointer.Result == null &&
                            !Reference(imageCell, pointer, source =>
                            {
                                allocations.InferredImageLinks++;
                                texture.InferredImage = source.Image;
                                source.Image!.MaterialUses.Add(new(material.Offset, material.GetDisplayName ?? "",
                                    texture.Semantic, Inferred: true));
                            }, texture.Semantic)) return false;
                    }
                    minimum += 4;
                }
                foreach (var texture in textures)
                    if (texture.Semantic != MaterialTextureSemantic.TS_WATER_MAP &&
                        texture.Info?.Image is { Kind: PointerKind.Inline, Result: { } image })
                        minimum += InlineLength(image.NamePtr);
                if (material.ConstantTable?.Kind == PointerKind.Inline || material.StateBitTable?.Kind == PointerKind.Inline)
                    minimum = (minimum + 3) & ~3L;
                if (material.ConstantTable?.Kind == PointerKind.Inline) minimum += 32 * material.ConstantCount;
                if (material.StateBitTable?.Kind == PointerKind.Inline) minimum += 8 * material.StateBitsCount;
                if (material.UnknownXStringArray?.Result is { Length: > 0 } names)
                {
                    minimum = ((minimum + 3) & ~3L) + 4L * names.Length;
                    foreach (var name in names) minimum += InlineLength(name);
                }
            }
            RecordOtherImages(through);
            return true;

            void RecordOtherImages(int limit)
            {
                while (otherImages.TryPeek(out var next) && next.Offset < limit)
                    cells.Add(new(-1, minimum, null, Unknown: true, Image: otherImages.Dequeue()));
            }
        }

        static int InlineLength(Pointer? pointer) =>
            pointer is { Kind: PointerKind.Inline, SourceLength: > 0 } ? pointer.SourceLength : 0;

        List<Source> RecordOtherMaterials(int through)
        {
            if (!sources.TryGetValue(materialCell, out var cells)) sources.Add(materialCell, cells = []);
            // Other asset types may have defined addressable cells in this gap. Allow any
            // number of them without assigning a provider or charging bytes.
            if (outside.TryPeek(out int next) && next < through)
            {
                cells.Add(new(-1, minimum, null, Unknown: true));
                while (outside.TryPeek(out next) && next < through) outside.Dequeue();
            }
            return cells;
        }

        bool RecordHandles(Iw4ModelGeometry model)
        {
            var cells = RecordOtherMaterials(model.Offset);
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

        bool Reference(Shape shape, Pointer pointer, Action<Source> bind, MaterialTextureSemantic? semantic = null)
        {
            int address = pointer.Offset;
            int alignment = shape.Kind is StreamKind.LodCell or StreamKind.MaterialCell or StreamKind.ImageCell ? 4 : 16;
            if (pointer.StreamBlockIndex != (int)ZoneStreamBlock.Large || address % alignment != 0 ||
                address < pool + allocations.PoolBytes || address > blocks.LargeSize - shape.Bytes)
                return false;
            if (!targets.TryGetValue(address, out var target))
                targets.Add(address, target = new(address, shape, minimum));
            if (target.Shape != shape) return false;
            // Mixed uses have no reliable semantic constraint.
            if (target.Users.Count == 0) target.Semantic = semantic;
            else if (target.Semantic != semantic) target.Semantic = null;
            target.Users.Add(bind);
            return true;
        }
    }

    private static bool ConsistentTables(Target[] targets)
    {
        var bases = new Dictionary<long, long>();
        foreach (var target in targets)
        {
            if (target.Candidates is not [{ TableStart: >= 0 } source]) continue;
            long address = target.Address - (source.MinimumAddress - source.TableStart);
            if (!bases.TryAdd(source.TableStart, address) && bases[source.TableStart] != address)
                return false;
        }
        return true;
    }

    private static Queue<GfxImage> OtherImages(ZoneReadStreamBlocks blocks)
    {
        var inline = blocks.Materials.SelectMany(m => m.TextureTable?.Result ?? [])
            .Where(t => t.Semantic != MaterialTextureSemantic.TS_WATER_MAP && t.Info?.Image?.Kind == PointerKind.Inline)
            .Select(t => t.Info?.Image?.Result?.Offset).ToHashSet();
        foreach (var image in blocks.Allocations.PoolDefinitions<GfxImage>()) inline.Add(image.Offset);
        return new(blocks.Images.Where(i => !inline.Contains(i.Offset)).OrderBy(i => i.Offset));
    }

    private static Queue<int> OtherMaterials(ZoneReadStreamBlocks blocks)
    {
        var inline = blocks.Models.SelectMany(m => m.Handles)
            .Where(h => h.Pointer == -1).Select(h => h.DefinitionOffset).ToHashSet();
        foreach (var material in blocks.Allocations.PoolDefinitions<Material>()) inline.Add(material.Offset);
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
                if (other.MinimumAddress == source.MinimumAddress)
                {
                    if (!source.Unknown && !other.Unknown) continue;
                    // A single inline image definition supplies only one pointer cell.
                    if (source.Image != null && other.Image != null &&
                        (gap > 0 ? source.Image.Offset >= other.Image.Offset : source.Image.Offset <= other.Image.Offset))
                        continue;
                    // A zero-cost gap recorded just before a world table cannot supply
                    // an alias on the far side of that table.
                    if (gap < 0 && neighbor.Shape.Kind == StreamKind.WorldTable ||
                        gap > 0 && current.Shape.Kind == StreamKind.WorldTable) continue;
                }
                // Within an array the distance is exact, including intervening non-inline cells.
                if (source.TableStart >= 0 && other.TableStart == source.TableStart &&
                    other.MinimumAddress - source.MinimumAddress != gap) continue;
                return false;
            }
            return true;
        });
        return current.Candidates.Count != 0;
    }
}
