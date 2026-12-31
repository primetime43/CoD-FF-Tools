using System.Numerics;
using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileLib;

public readonly record struct WaWClipState(bool BlocksPlayers, Vector3 Minimum, Vector3 Maximum);

/// <summary>One static world brush whose original material mask includes player clipping.</summary>
public sealed class WaWPlayerClip
{
    internal const uint Player = 0x10000;
    private const int Stride = 0x50;
    private readonly uint _contents;
    private readonly bool _pc;
    private readonly int _vertexOffset;
    private readonly Vector3[] _points;
    public int Index { get; }
    public int Offset { get; }
    public string Material { get; }
    public WaWClipState Original { get; }
    public bool PlayerOnly => (_contents & ~0x08000000u) == Player;
    public bool CanResize { get; private init; }
    private bool Iw4 { get; init; }
    public bool IsReadOnly { get; private init; }

    internal static WaWPlayerClip FromIw4(int index, int offset, string material, uint contents,
        Vector3 minimum, Vector3 maximum, bool verified, bool axial)
    {
        uint authored = contents | Player;
        bool editable = verified && (contents & 1) == 0 && ValidBox(minimum, maximum);
        return new(index, offset, material, authored, new((contents & Player) != 0, minimum, maximum), [], -1, false, false)
        {
            Iw4 = true, IsReadOnly = !editable,
            CanResize = editable && axial && (authored & ~0x08000000u) == Player
        };
    }
    public bool BoundsOnly => _points.Length == 0;

    private WaWPlayerClip(int index, int offset, string material, uint contents, WaWClipState state,
        Vector3[] points, int vertexOffset, bool exclusiveBox, bool pc)
    {
        Index = index;
        Offset = offset;
        Material = material;
        Original = state;
        _pc = pc;
        _contents = contents;
        _points = points;
        _vertexOffset = vertexOffset;
        CanResize = PlayerOnly && exclusiveBox && HasEightCorners();
    }

    public static IReadOnlyList<WaWPlayerClip> Read(byte[] zone, WaWCollisionMap map) =>
        Read(zone, map, firstOnly: false);

    internal static bool HasClips(byte[] zone, WaWCollisionMap map) =>
        Read(zone, map, firstOnly: true).Count != 0;

    private static IReadOnlyList<WaWPlayerClip> Read(byte[] zone, WaWCollisionMap map, bool firstOnly)
    {
        if (map.BrushOffset < 0 || map.BrushCount <= 0 ||
            map.BrushCount > (zone.Length - map.BrushOffset) / Stride) return [];
        if (map.InlineBrushes is { } tables)
        {
            var indices = tables.WorldBrushes(zone, map, Player, out uint address, out _);
            if (indices.Length == 0) return [];
            var points = new WaWMapTable<Vector3>(tables.Vertices, (uint)tables.VertexCount, 12, map.ReadVector);
            return ReadClips(zone, map, points, address, indices, firstOnly);
        }
        if (map.Data == null || map.LeafBrushPointer == 0) return [];
        var world = WorldBrushes(zone, map, Player);
        return ReadClips(zone, map, map.Data.BrushVertices, map.BrushVertexPointer, world, firstOnly);
    }

    internal static bool[] WorldBrushes(byte[] zone, WaWCollisionMap map, uint mask)
    {
        if (map.Data is not { } data) return [];
        var world = new bool[map.BrushCount];
        var local = new bool[map.BrushCount];
        int inline = data.BrushNodes.Offset + data.BrushNodes.Count * data.BrushNodes.Stride;
        // World leaves refer into the packed leaf-brush table. Inline lists also
        // occur for movable submodels, whose vertices are in local coordinates.
        for (int i = 0; i < data.BrushNodes.Count; i++)
        {
            var node = data.BrushNodes.Read(zone, i);
            if (node.BrushCount <= 0) continue;
            if (node.Brushes == uint.MaxValue)
            {
                if (inline < 0 || inline > zone.Length - 2 * node.BrushCount) return [];
                for (int j = 0; j < node.BrushCount; j++, inline += 2)
                {
                    int brush = ReadUInt16BigEndian(zone.AsSpan(inline));
                    if (brush < local.Length) local[brush] = true;
                }
                continue;
            }
            if ((node.Contents & mask) == 0) continue;
            int start = TableIndex(node.Brushes, map.LeafBrushPointer, data.LeafBrushes, node.BrushCount);
            if (start < 0) continue;
            for (int j = 0; j < node.BrushCount; j++)
            {
                int brush = data.LeafBrushes.Read(zone, start + j);
                if (brush < world.Length) world[brush] = true;
            }
        }

        for (int i = 0; i < world.Length; i++) world[i] &= !local[i];
        return world;
    }

    private static IReadOnlyList<WaWPlayerClip> ReadClips(byte[] zone, WaWCollisionMap map,
        WaWMapTable<Vector3> vertices, uint address, bool[] world, bool firstOnly)
    {
        var materials = map.ReadMaterials(zone);
        var clips = new List<WaWPlayerClip>();
        uint Word(int field) => map.Word(zone.AsSpan(field));
        var uses = new byte[vertices.Count];
        for (int i = 0; i < map.BrushCount; i++)
        {
            int offset = map.BrushOffset + i * Stride;
            int count = (int)Word(offset + 0x48);
            int start = TableIndex(Word(offset + 0x4C), address, vertices, count);
            if (start < 0) continue;
            for (int j = start; j < start + count; j++)
                if (uses[j] < 2) uses[j]++;
        }

        for (int index = 0; index < world.Length; index++)
        {
            if (!world[index]) continue;
            int offset = map.BrushOffset + index * Stride;
            uint current = Word(offset + 12);
            uint contents = current | Player;
            // Six axial material slots independently identify the authored mask.
            // This also permits restoring a previously saved, disabled player bit.
            if ((contents & 1) != 0) continue;
            string? name = null;
            for (int face = 0; face < 6; face++)
            {
                int id = map.Half(zone.AsSpan(offset + 0x24 + face * 2));
                if (id >= materials.Length || materials[id].ContentFlags != contents)
                {
                    name = null;
                    break;
                }
                name ??= materials[id].Name;
            }
            if (name == null) continue;
            var low = map.ReadVector(zone.AsSpan(offset));
            var high = map.ReadVector(zone.AsSpan(offset + 16));
            if (!ValidBox(low, high)) continue;
            int count = (int)Word(offset + 0x48);
            int start = TableIndex(Word(offset + 0x4C), address, vertices, count);
            int vertexOffset = -1;
            Vector3[] points = [];
            bool box = Word(offset + 0x1C) == 0 && Word(offset + 0x20) == 0;
            if (start >= 0 && count is >= 4 and <= 256)
            {
                points = new Vector3[count];
                vertexOffset = vertices.Offset + start * 12;
                for (int j = 0; j < count; j++)
                {
                    if (uses[start + j] != 1) box = false;
                    var p = vertices.Read(zone, start + j);
                    if (!float.IsFinite(p.LengthSquared()))
                    {
                        points = [];
                        break;
                    }
                    points[j] = p;
                }
            }
            if (map.InlineBrushes.HasValue && points.Length == 0) continue;
            clips.Add(new(index, offset, name, contents, new((current & Player) != 0, low, high), points, vertexOffset, box, map.LittleEndian));
            if (firstOnly) break;
        }
        return clips;
    }

    internal static int TableIndex<T>(uint pointer, uint address, WaWMapTable<T> table, int count)
    {
        if (address == 0 || pointer < address || count <= 0 || count > table.Count) return -1;
        long delta = pointer - address;
        return delta % table.Stride == 0 && delta / table.Stride <= table.Count - count ? (int)(delta / table.Stride) : -1;
    }

    internal bool Matches(WaWPlayerClip brush, WaWClipState expected) =>
        Index == brush.Index && Offset == brush.Offset && _pc == brush._pc &&
        _contents == brush._contents && Material == brush.Material && Original == expected &&
        _vertexOffset == brush._vertexOffset && CanResize == brush.CanResize &&
        (expected.Minimum != brush.Original.Minimum || expected.Maximum != brush.Original.Maximum ||
            _points.AsSpan().SequenceEqual(brush._points));

    private bool HasEightCorners()
    {
        if (_points.Length != 8) return false;
        int mask = 0;
        foreach (var point in _points)
        {
            int corner = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                if (point[axis] == Original.Maximum[axis]) corner |= 1 << axis;
                else if (point[axis] != Original.Minimum[axis]) return false;
            }
            mask |= 1 << corner;
        }
        return mask == 255;
    }

    private static bool ValidBox(Vector3 low, Vector3 high) =>
        float.IsFinite(low.LengthSquared() + high.LengthSquared()) &&
        low.X < high.X && low.Y < high.Y && low.Z < high.Z;

    public void Validate(WaWClipState state)
    {
        if (IsReadOnly && state != Original) throw new InvalidDataException("The brush materials do not confirm this clip.");
        if (state.Minimum == Original.Minimum && state.Maximum == Original.Maximum) return;
        if (!CanResize) throw new InvalidDataException("This brush only supports changing player collision.");
        if (!ValidBox(state.Minimum, state.Maximum))
            throw new InvalidDataException("Each minimum must be smaller than its maximum.");
        if (Vector3.Min(state.Minimum, Original.Minimum) != Original.Minimum ||
            Vector3.Max(state.Maximum, Original.Maximum) != Original.Maximum)
            throw new InvalidDataException("Keep the brush inside its loaded bounds. Expanding it requires rebuilding the spatial tree.");
    }

    // Dragging is relative to the mouse-down bounds. Keep a small positive
    // thickness even when the pointer passes through the opposite face.
    public WaWClipState ResizeFace(WaWClipState start, int axis, bool maximum, float delta)
    {
        if (!CanResize) throw new InvalidDataException("This brush only supports changing player collision.");
        if ((uint)axis >= 3) throw new ArgumentOutOfRangeException(nameof(axis));
        if (!float.IsFinite(delta)) throw new ArgumentOutOfRangeException(nameof(delta));
        Validate(start);
        var low = start.Minimum;
        var high = start.Maximum;
        const float thickness = 0.125f;
        if (maximum)
        {
            float limit = Math.Max(MathF.BitIncrement(low[axis]), low[axis] + thickness);
            high[axis] = Math.Clamp(high[axis] + delta, Math.Min(high[axis], limit), Original.Maximum[axis]);
        }
        else
        {
            float limit = Math.Min(MathF.BitDecrement(high[axis]), high[axis] - thickness);
            low[axis] = Math.Clamp(low[axis] + delta, Original.Minimum[axis], Math.Max(low[axis], limit));
        }
        return start with { Minimum = low, Maximum = high };
    }

    public IReadOnlyList<Vector3> OutlinePoints(WaWClipState state)
    {
        Validate(state);
        if (!BoundsOnly && !CanResize) return _points;
        var corners = new Vector3[8];
        for (int i = 0; i < 8; i++)
            for (int axis = 0; axis < 3; axis++)
                corners[i][axis] = (i & (1 << axis)) == 0 ? state.Minimum[axis] : state.Maximum[axis];
        return corners;
    }

    public IEnumerable<(int Offset, byte[] Bytes)> Patches(byte[] zone, WaWClipState state)
    {
        if (Iw4) throw new InvalidDataException("MW2 brushes require the IW4 map writer.");
        Validate(state);
        uint saved = Original.BlocksPlayers ? _contents : _contents & ~Player;
        Vector3 ReadVector(ReadOnlySpan<byte> bytes) => WaWCollisionMap.ReadVector(bytes, _pc);
        if (FastFileConstants.ReadUInt32(zone, Offset + 12, _pc) != saved ||
            ReadVector(zone.AsSpan(Offset)) != Original.Minimum || ReadVector(zone.AsSpan(Offset + 16)) != Original.Maximum)
            throw new InvalidDataException($"Brush #{Index} changed since loading. Reopen the map.");
        var changes = new List<(int, byte[])>();
        if (state.BlocksPlayers != Original.BlocksPlayers)
        {
            var bytes = new byte[4];
            if (_pc) WriteUInt32LittleEndian(bytes, saved ^ Player);
            else WriteUInt32BigEndian(bytes, saved ^ Player);
            changes.Add((Offset + 12, bytes));
        }
        if (IsReadOnly && state != Original) throw new InvalidDataException("The brush materials do not confirm this clip.");
        if (state.Minimum == Original.Minimum && state.Maximum == Original.Maximum) return changes;

        // Keep vertex order and all adjacency indices intact. The old BSP is a
        // conservative broad phase for any subset of the original box.
        changes.Add((Offset, Encode(state.Minimum)));
        changes.Add((Offset + 16, Encode(state.Maximum)));
        for (int i = 0; i < _points.Length; i++)
        {
            int field = _vertexOffset + i * 12;
            if (ReadVector(zone.AsSpan(field)) != _points[i])
                throw new InvalidDataException($"Brush #{Index} has changed vertices. Reopen the map.");
            var p = _points[i];
            for (int axis = 0; axis < 3; axis++)
                p[axis] = p[axis] == Original.Minimum[axis] ? state.Minimum[axis] : state.Maximum[axis];
            changes.Add((field, Encode(p)));
        }
        return changes;

        byte[] Encode(Vector3 vector)
        {
            var bytes = new byte[12];
            for (int axis = 0; axis < 3; axis++)
                if (_pc) WriteSingleLittleEndian(bytes.AsSpan(axis * 4), vector[axis]);
                else WriteSingleBigEndian(bytes.AsSpan(axis * 4), vector[axis]);
            return bytes;
        }
    }
}
