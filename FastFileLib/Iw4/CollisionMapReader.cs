using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib.Iw4;

public readonly record struct TriggerModel(uint Contents, int FirstHull, int HullCount);
public readonly record struct TriggerHull(Vector3 Center, Vector3 HalfSize, uint Contents, int FirstSlab, int SlabCount);
public readonly record struct TriggerSlab(Vector3 Direction, float Midpoint, float HalfSize);
public readonly record struct MapStage(string? Name, int NamePointer, Vector3 Origin, int TriggerIndex, byte SunIndex);

public sealed class MapEntities(ZonePointer<string> name, XAssetType type = XAssetType.MapEnts) : BaseAsset(type)
{
    public override string? GetDisplayName => name.Result;
    public int EntityHeaderOffset => Offset;
    public IReadOnlyList<TriggerModel> Triggers { get; internal set; } = [];
    public IReadOnlyList<TriggerHull> Hulls { get; internal set; } = [];
    public IReadOnlyList<TriggerSlab> Slabs { get; internal set; } = [];
    public IReadOnlyList<MapStage> Stages { get; internal set; } = [];

    public TriggerModel? FindTrigger(string? model)
    {
        if (model == null || !model.StartsWith('?') ||
            !int.TryParse(model.AsSpan(1), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int index) || (uint)index >= Triggers.Count)
            return null;
        var trigger = Triggers[index];
        return trigger.HullCount > 0 && trigger.FirstHull <= Hulls.Count - trigger.HullCount ? trigger : null;
    }

    public int EntityTextOffset { get; internal set; } = -1;
    public int EntityTextLength { get; internal set; }
}

public sealed class CollisionMap : BaseAsset, ICollisionMapPreview
{
    public CollisionMap() : this(XAssetType.ColMapMp) { }
    internal CollisionMap(XAssetType type) : base(type) { }
    public required ZonePointer<string> NamePtr { get; init; }
    public override string? GetDisplayName => NamePtr.Result;
    public int VertexCount { get; init; }
    public int TriangleCount { get; init; }
    public int BrushCount { get; init; }
    public int VertexOffset { get; internal set; }
    public int IndexOffset { get; internal set; }
    public MapEntities? Entities { get; internal set; }
    public int EntityHeaderOffset => Entities?.Offset ?? -1;
    public int EntityTextOffset => Entities?.EntityTextOffset ?? -1;
    public int EntityTextLength => Entities?.EntityTextLength ?? 0;
    public IReadOnlyList<TriggerModel> Triggers => Entities?.Triggers ?? [];
    public IReadOnlyList<TriggerHull> Hulls => Entities?.Hulls ?? [];
    public IReadOnlyList<TriggerSlab> Slabs => Entities?.Slabs ?? [];
    public IReadOnlyList<MapStage> Stages => Entities?.Stages ?? [];
    public TriggerModel? FindTrigger(string? model) => Entities?.FindTrigger(model);
    public int DynamicModelCount => DynamicEntities.Count;
    public IReadOnlyList<CollisionEntity> DynamicEntities { get; internal set; } = [];
    public IReadOnlyList<CollisionInstance> StaticInstances { get; internal set; } = [];
    public int MatchedStaticCount { get; internal set; }
    public uint StaticModelCount { get; internal set; }
    public bool CompleteReplay { get; internal set; }
    public int BoundsOffset { get; internal set; } = -1;
    internal ZonePointer<string>[] MaterialNames { get; set; } = [];
    internal void ResolveMaterialNames()
    {
        for (int i = 0; i < MaterialNames.Length; i++)
            if (MaterialNames[i].Result is { } name) Materials[i] = Materials[i] with { Name = name };
    }

    internal WaWCollisionMaterial[] Materials { get; set; } = [];
    internal int TreeOffset, TreeCount, PartitionOffset, PartitionCount;

    public WaWCollisionMaterial[] ReadMaterials(ReadOnlySpan<byte> zone) => [.. Materials];

    public int[] ReadTriangleMaterialIndices(ReadOnlySpan<byte> zone) =>
        WaWCollisionMap.ReadAssignments(zone, IndexOffset, TriangleCount, TreeOffset, TreeCount,
            PartitionOffset, PartitionCount, 12, Materials.Length, littleEndian: false);

    // Each PS3 brush has six axial face material indices. The bounds and
    // contents live in separate arrays, unlike the inline WaW brush records.
    public IReadOnlyList<WaWPlayerClip> ReadPlayerClips(ReadOnlySpan<byte> zone)
    {
        if (BrushCount == 0) return [];
        if (BoundsOffset < 36L * BrushCount || BoundsOffset + 28L * BrushCount > zone.Length ||
            !TryReadBounds(zone, out var boxes))
            throw new InvalidDataException("Invalid MW2 brush tables.");
        var clips = new List<WaWPlayerClip>();
        for (int i = 0; i < BrushCount; i++)
        {
            uint contents = BrushContents(zone, i);
            int offset = BrushRecord(i);
            bool verified = true;
            for (int face = 0; face < 6; face++)
            {
                int id = BinaryPrimitives.ReadUInt16BigEndian(zone[(offset + 12 + face * 2)..]);
                if (id >= Materials.Length || Materials[id].ContentFlags != (contents | WaWPlayerClip.Player))
                {
                    verified = false;
                    break;
                }
            }
            // A saved passable clip can be restored only when all six faces confirm its original mask.
            if (!verified && (contents & WaWPlayerClip.Player) == 0) continue;
            clips.Add(WaWPlayerClip.FromIw4(i, offset, BrushMaterial(zone, offset), contents,
                boxes[i].Minimum, boxes[i].Maximum, verified,
                BinaryPrimitives.ReadUInt16BigEndian(zone[offset..]) == 0));
        }
        return clips;
    }

    private string BrushMaterial(ReadOnlySpan<byte> zone, int offset)
    {
        var names = new List<string>();
        for (int face = 0; face < 6; face++)
        {
            int index = BinaryPrimitives.ReadUInt16BigEndian(zone[(offset + 12 + face * 2)..]);
            string name = index < Materials.Length ? Materials[index].Name : $"Material #{index}";
            if (!names.Contains(name)) names.Add(name);
        }
        return string.Join(", ", names);
    }

    private int BrushRecord(int i) => BoundsOffset - (BrushCount - i) * 36;
    private uint BrushContents(ReadOnlySpan<byte> zone, int i) =>
        BinaryPrimitives.ReadUInt32BigEndian(zone[(BoundsOffset + 24 * BrushCount + 4 * i)..]);

    internal int SideOffset, SideCount, PlaneCount;
    internal int SideAddress = -1;
    internal WorldPlane[]? SharedPlanes;

    private WaWPlane[]? ReadBrushPlanes(byte[] zone, int record)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(zone.AsSpan(record));
        if (count == 0) return [];
        if (count > 1024 || SideAddress < 0 || SharedPlanes == null ||
            !WaWModel.Contains(zone, SideOffset, SideCount, 8)) return null;
        var sides = new Pointer(BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(record + 4)));
        var planes = new Pointer(BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(Offset + 12)));
        int delta = sides.Offset - SideAddress;
        if (sides.Kind != PointerKind.Offset || sides.StreamBlockIndex != (int)ZoneStreamBlock.Large ||
            delta < 0 || delta % 8 != 0 || delta / 8 > SideCount - count) return null;
        var result = new WaWPlane[count];
        for (int i = 0; i < count; i++)
        {
            var p = new Pointer(BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(SideOffset + delta + i * 8)));
            int offset = p.Offset - planes.Offset;
            if (p.Kind != PointerKind.Offset || p.StreamBlockIndex != (int)ZoneStreamBlock.Large ||
                offset < 0 || offset % 20 != 0 || offset / 20 >= PlaneCount) return null;
            var (normal, distance, type, signBits) = SharedPlanes[offset / 20];
            if (!(Math.Abs(normal.LengthSquared() - 1) < 0.01f) || !float.IsFinite(distance)) return null;
            result[i] = new(normal, distance, type, signBits);
        }
        return result;
    }

    public WaWWalkWorld ReadWalkWorld(byte[] zone, Func<WaWPlayerClip, WaWClipState>? current = null)
    {
        if (!TryReadGeometry(zone, out var points, out var indices, out var bounds) ||
            BrushCount > 0 && (BoundsOffset < 36L * BrushCount || BoundsOffset + 28L * BrushCount > zone.Length))
            throw new InvalidDataException("Invalid MW2 collision geometry.");
        var edits = current == null ? null : ReadPlayerClips(zone).ToDictionary(c => c.Index, current);
        var walk = new WaWWalkWorld();
        walk.AddTerrain(zone, this, IndexOffset, points, indices);
        for (int i = 0; i < bounds.Length; i++)
        {
            int record = BrushRecord(i);
            uint contents = BrushContents(zone, i);
            if (edits != null && edits.TryGetValue(i, out var state))
            {
                if (!state.BlocksPlayers) continue;
                bounds[i] = (state.Minimum, state.Maximum);
                contents |= WaWPlayerClip.Player;
            }
            if ((contents & WaWCollisionTriangle.PlayerMask) == 0) continue;
            bool clip = (contents & WaWPlayerClip.Player) != 0;
            if (ReadBrushPlanes(zone, record) is not { } planes) continue;
            walk.AddBrush(new(true, bounds[i].Minimum, bounds[i].Maximum), planes,
                source: new(clip ? WaWWalkKind.PlayerClip : WaWWalkKind.Brush, i, record, BrushMaterial(zone, record)));
        }
        return walk;
    }

    public bool TryReadGeometry(ReadOnlySpan<byte> zone, out Vector3[] vertices, out ushort[] indices,
        out (Vector3 Minimum, Vector3 Maximum)[] brushes)
    {
        vertices = [];
        indices = [];
        brushes = [];
        if (VertexCount > 0 && !WaWModel.Contains(zone, VertexOffset, VertexCount, 12) ||
            TriangleCount > 0 && !WaWModel.Contains(zone, IndexOffset, TriangleCount, 6) ||
            BrushCount > 0 && !WaWModel.Contains(zone, BoundsOffset, BrushCount, 24))
            return false;

        var points = new Vector3[VertexCount];
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = WaWCollisionMap.ReadVector(zone[(VertexOffset + i * 12)..], false);
            if (!float.IsFinite(points[i].LengthSquared())) return false;
        }
        var corners = new ushort[TriangleCount * 3];
        for (int i = 0; i < corners.Length; i++)
        {
            corners[i] = BinaryPrimitives.ReadUInt16BigEndian(zone[(IndexOffset + i * 2)..]);
            if (corners[i] >= points.Length) return false;
        }
        if (!TryReadBounds(zone, out brushes)) return false;
        vertices = points;
        indices = corners;
        return true;
    }

    private bool TryReadBounds(ReadOnlySpan<byte> zone, out (Vector3 Minimum, Vector3 Maximum)[] brushes)
    {
        brushes = [];
        var boxes = new (Vector3, Vector3)[BrushCount];
        for (int i = 0; i < boxes.Length; i++)
        {
            var row = zone[(BoundsOffset + i * 24)..];
            var center = WaWCollisionMap.ReadVector(row, false);
            var half = WaWCollisionMap.ReadVector(row[12..], false);
            if (!float.IsFinite(center.LengthSquared()) || !float.IsFinite(half.LengthSquared()) ||
                half.X < 0 || half.Y < 0 || half.Z < 0) return false;
            boxes[i] = (center - half, center + half);
        }
        brushes = boxes;
        return true;
    }
}

internal static partial class CollisionMapReader
{
    public static CollisionMap Read(ref ZoneReadContext c) => Read(ref c, XAssetType.ColMapMp);
    public static CollisionMap ReadSp(ref ZoneReadContext c) => Read(ref c, XAssetType.ColMapSp);

    private static CollisionMap Read(ref ZoneReadContext c, XAssetType type)
    {
        int start = c.Position;
        var name = c.ReadPointer<string>();
        c.Skip(0xFC);
        var root = c.Span.Slice(start, 0x100);
        var map = new CollisionMap(type)
        {
            Offset = start, NamePtr = name, VertexCount = Word(root, 0x58),
            TriangleCount = Word(root, 0x60), BrushCount = U16(root, 0x8C)
        };
        GenericReader.ResolveStringPointerNow(ref c, name);
        ReadArray(ref c, root, 8, 20); // shared world planes
        int models = ReadArray(ref c, root, 0x10, 76);
        var instances = new CollisionInstance[models];
        for (int i = 0; i < models; i++)
        {
            int offset = c.Position - (models - i) * 76;
            int pointer = Word(c.Span, offset);
            if (pointer is -1 or -2) throw new InvalidDataException("Unsupported inline collision model.");
            var row = c.Span[offset..];
            var origin = WaWGraphicsWorld.ReadVector(row[4..]);
            instances[i] = new(offset, pointer, origin, WaWGraphicsWorld.ReadVector(row[52..]),
                WaWGraphicsWorld.ReadVector(row[64..])) { Transform = CollisionInstance.ReadTransform(row, origin) };
        }
        map.StaticInstances = instances;
        int materials = ReadArray(ref c, root, 0x18, 12);
        map.StaticModelCount = (uint)Word(root, 0x10);
        int materialStart = c.Position - materials * 12;
        map.Materials = new WaWCollisionMaterial[materials];
        map.MaterialNames = new ZonePointer<string>[materials];
        for (int i = 0; i < materials; i++)
        {
            int offset = materialStart + i * 12;
            int pointer = Word(c.Span, offset);
            var text = map.MaterialNames[i] = new ZonePointer<string>(pointer);
            c.Blocks?.LargeWalk?.Direct(offset, text, "Collision material name");
            if (text.Kind == PointerKind.Offset) c.Blocks?.LargeWalk?.RecordUse(text, c.Position);
            GenericReader.ResolveStringPointerNow(ref c, text);
            string label = text.Result ?? $"Unresolved 0x{pointer:X8}";
            map.Materials[i] = new(label, (uint)Word(c.Span, offset + 4), (uint)Word(c.Span, offset + 8), offset);
        }
        int sides = ReadArray(ref c, root, 0x20, 8);
        int sideStart = c.Position - sides * 8;
        map.SideOffset = sideStart;
        map.SideCount = sides;
        map.PlaneCount = Word(root, 8);
        for (int i = 0; i < sides; i++)
            if (Word(c.Span, sideStart + i * 8) is -1 or -2) c.SkipLarge(20);
        ReadArray(ref c, root, 0x28, 1); // brush edges
        ReadArray(ref c, root, 0x30, 8); // BSP nodes
        ReadArray(ref c, root, 0x38, 40); // leaves

        // The brush index list precedes the nodes that reference it.
        ReadArray(ref c, root, 0x48, 2);
        int nodes = ReadArray(ref c, root, 0x40, 20);
        int nodeStart = c.Position - nodes * 20;
        for (int i = 0; i < nodes; i++)
        {
            int node = nodeStart + i * 20;
            int count = BinaryPrimitives.ReadInt16BigEndian(c.Span[(node + 2)..]);
            if (count > 0 && Word(c.Span, node + 8) is -1 or -2) c.SkipLarge(count * 2, 2);
        }
        ReadArray(ref c, root, 0x50, 4);
        map.VertexOffset = Word(root, 0x5C) is -1 or -2 ? c.Position : -1;
        ReadArray(ref c, root, 0x58, 12);
        int indexStart = c.Position;
        map.IndexOffset = Word(root, 0x64) is -1 or -2 ? indexStart : -1;
        ReadArray(ref c, root, 0x60, 6);
        for (int i = indexStart; i < c.Position; i += 2)
            if (U16(c.Span, i) >= map.VertexCount)
                throw new InvalidDataException($"Invalid collision vertex at 0x{i:X}.");
        if (Word(root, 0x68) is -1 or -2) c.SkipLarge(checked((map.TriangleCount * 3 + 31) / 32 * 4));
        ReadArray(ref c, root, 0x6C, 28); // borders
        map.PartitionOffset = c.Position;
        map.PartitionCount = ReadArray(ref c, root, 0x74, 12);
        map.TreeOffset = c.Position;
        map.TreeCount = ReadArray(ref c, root, 0x7C, 32);
        ReadArray(ref c, root, 0x84, 68); // brush models
        foreach (int field in new[] { 0x90, 0x94, 0x98 })
        {
            if (Word(root, field) != (map.BrushCount == 0 ? 0 : -1))
                throw new InvalidDataException($"Invalid collision brush array at 0x{start + field:X}.");
        }
        c.SkipLarge(map.BrushCount * 36, 128);
        map.BoundsOffset = c.Position;
        c.SkipLarge(map.BrushCount * (24 + 4), 128); // bounds and contents
        int staticNodes = U16(root, 0xA0);
        int nodePointer = Word(root, 0xA4);
        if (nodePointer < -2 || (nodePointer == 0) != (staticNodes == 0))
            throw new InvalidDataException($"Invalid static collision nodes at 0x{start + 0xA4:X}.");
        if (nodePointer is -1 or -2) c.SkipLarge(staticNodes * 28);
        if (Word(root, 0x9C) is -1 or -2)
        {
            var entities = new ZonePointer<MapEntities>(Word(root, 0x9C));
            c.ResolveInlinePointerNow(entities, (ref ZoneReadContext pc, ZonePointer<MapEntities> p) =>
                p.SetResult(ReadMapEntities(ref pc)));
            map.Entities = entities.Result;
        }
        var dynamicEntities = new List<CollisionEntity>();
        for (int i = 0; i < 2; i++)
        {
            int count = U16(root, 0xA8 + i * 2);
            if (Word(root, 0xAC + i * 4) != (count == 0 ? 0 : -1))
                throw new InvalidDataException("Invalid dynamic entity array.");
            int entities = c.Position;
            c.SkipLarge(count * 92);
            for (int j = 0; j < count; j++)
            {
                int entity = entities + j * 92;
                var row = c.Span.Slice(entity, 92);
                var model = new ZonePointer<XModel>(Word(row, 32));
                c.Blocks?.Allocations.BindAlias(model);
                c.Blocks?.LargeWalk?.Track(entity + 32, model, "Dynamic model");
                c.Blocks?.LargeWalk?.Alias(entity + 32, model);
                if (model.Kind == PointerKind.Offset) c.Blocks?.LargeWalk?.RecordUse(model, c.Position);
                c.ResolveInlinePointerNow(model, (ref ZoneReadContext pc, ZonePointer<XModel> p) =>
                    p.SetResult(XModelReader.Read(ref pc)));
                var rotation = new Quaternion(WaWGraphicsWorld.ReadVector(row[4..]),
                    BinaryPrimitives.ReadSingleBigEndian(row[16..]));
                dynamicEntities.Add(new(entity, i, Word(row, 0), rotation, WaWGraphicsWorld.ReadVector(row[20..]),
                    model.Raw, model.Result?.Offset, Word(row, 48), Word(row, 88)) { ModelLink = model });
                if (Word(c.Span, entity + 40) is -1 or -2 || Word(c.Span, entity + 44) is -1 or -2)
                    throw new InvalidDataException($"Unsupported dynamic entity children at 0x{entity:X}.");
            }
        }
        map.DynamicEntities = dynamicEntities;
        return map;
    }

    public static MapEntities ReadMapEntities(ref ZoneReadContext c) => ReadEntities(ref c, false);
    public static MapEntities ReadAddonEntities(ref ZoneReadContext c) => ReadEntities(ref c, true);

    private static MapEntities ReadEntities(ref ZoneReadContext c, bool addon)
    {
        int start = c.Position;
        var name = c.ReadPointer<string>();
        int size = addon ? 36 : 44;
        c.Skip(size - 4);
        var root = c.Span.Slice(start, size);
        GenericReader.ResolveStringPointerNow(ref c, name);
        int length = Word(root, 8);
        if (addon && (name.Raw != -1 || string.IsNullOrEmpty(name.Result)))
            throw new InvalidDataException($"Invalid addon name at 0x{start:X}.");
        if (addon)
            for (int field = 12; field <= 28; field += 8)
                if (Word(root, field + 4) != (Word(root, field) == 0 ? 0 : -1))
                    throw new InvalidDataException("Invalid addon trigger array.");
        var map = new MapEntities(name, addon ? XAssetType.AddonMapEnts : XAssetType.MapEnts)
            { Offset = start, EntityTextOffset = c.Position };
        if (Word(root, 4) != -1 || length < 1)
            throw new InvalidDataException($"Invalid MapEnts at 0x{start:X}.");
        if (addon) c.Skip(length);
        else c.SkipLarge(length, 1);
        if (c.Span[c.Position - 1] != 0)
            throw new InvalidDataException($"Unterminated entity text at 0x{map.EntityTextOffset:X}.");
        map.EntityTextLength = length - 1;
        int offset = c.Position;
        var triggers = new TriggerModel[ReadArray(ref c, root, 12, 8)];
        for (int i = 0; i < triggers.Length; i++, offset += 8)
        {
            var row = c.Span[offset..];
            int count = U16(row, 4), first = U16(row, 6);
            if (count > 0 && first > Word(root, 20) - (long)count)
                throw new InvalidDataException($"Invalid trigger hull range at 0x{offset:X}.");
            triggers[i] = new((uint)Word(row, 0), first, count);
        }
        map.Triggers = triggers;
        var hulls = new TriggerHull[ReadArray(ref c, root, 20, 32)];
        for (int i = 0; i < hulls.Length; i++, offset += 32)
        {
            var row = c.Span[offset..];
            int count = U16(row, 28), first = U16(row, 30);
            if (count > 0 && first > Word(root, 28) - (long)count)
                throw new InvalidDataException($"Invalid trigger slab range at 0x{offset:X}.");
            hulls[i] = new(WaWGraphicsWorld.ReadVector(row), WaWGraphicsWorld.ReadVector(row[12..]),
                (uint)Word(row, 24), first, count);
        }
        map.Hulls = hulls;
        var slabs = new TriggerSlab[ReadArray(ref c, root, 28, 20)];
        for (int i = 0; i < slabs.Length; i++, offset += 20)
        {
            var row = c.Span[offset..];
            slabs[i] = new(WaWGraphicsWorld.ReadVector(row), BinaryPrimitives.ReadSingleBigEndian(row[12..]),
                BinaryPrimitives.ReadSingleBigEndian(row[16..]));
        }
        map.Slabs = slabs;
        if (addon) return map;
        int stages = root[40];
        if (Word(root, 36) != (stages == 0 ? 0 : -1))
            throw new InvalidDataException($"Invalid MapEnts stages at 0x{start:X}.");
        c.SkipLarge(stages * 20);
        var records = new MapStage[stages];
        for (int i = 0; i < stages; i++, offset += 20)
        {
            var row = c.Span[offset..];
            int pointer = Word(row, 0);
            var stageName = new ZonePointer<string>(pointer);
            GenericReader.ResolveStringPointerNow(ref c, stageName);
            records[i] = new(stageName.Result, pointer,
                WaWGraphicsWorld.ReadVector(row[4..]), U16(row, 16), row[18]);
        }
        map.Stages = records;
        return map;
    }

    private static int ReadArray(ref ZoneReadContext c, ReadOnlySpan<byte> root, int offset, int stride)
    {
        int count = Word(root, offset);
        int ptr = Word(root, offset + 4);
        if (count < 0 || ptr < -2 || (count == 0) != (ptr == 0))
            throw new InvalidDataException($"Invalid collision array at +0x{offset:X}.");
        if (ptr is not (-1 or -2)) return 0;
        if (root.Length == 36) c.Skip(checked(count * stride)); // AddonMapEnts is replayed as a single span.
        else c.SkipLarge(checked(count * stride), stride switch { 1 => 1, 2 or 6 => 2, _ => 4 });
        return count;
    }

    private static int Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data[offset..]);
    private static int U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
}
