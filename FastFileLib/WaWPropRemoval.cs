using System.Numerics;
using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileLib;

/// <summary>Remove matched PS3 static placements from a private save candidate in loader order.</summary>
public sealed class WaWPropRemoval
{
    private readonly byte[] _zone;
    private readonly WaWAssetRange _world, _clip;
    private readonly int[] _draws, _colliders, _remap;
    private readonly WaWBlock4Relocation _trace;
    private readonly List<(int File, int Length)> _cuts = [];
    private readonly Dictionary<int, int> _indexFiles = [];
    private readonly Dictionary<int, ushort> _shorts = [];
    private readonly Dictionary<int, uint> _words = [];
    private readonly Dictionary<int, int> _views = [];
    private int _records;

    /// <summary>Null when this placement has one unambiguous static collision partner.</summary>
    public static string? BlockReason(byte[] zone, IReadOnlyList<WaWAssetRange> ranges, WaWGraphicsWorld world, int index,
        IEnumerable<int>? pending = null)
    {
        try
        {
            _ = new WaWPropRemoval(zone, ranges, world, (pending ?? []).Append(index));
            return null;
        }
        catch (InvalidDataException error) { return error.Message; }
    }

    internal WaWPropRemoval(byte[] zone, IReadOnlyList<WaWAssetRange> ranges, WaWGraphicsWorld world, IEnumerable<int> indices)
    {
        _zone = zone;
        _trace = new WaWBlock4Relocation(new Dictionary<int, byte[]>()) { Removal = this };
        var worlds = ranges.Where(r => r.GraphicsWorld != null).ToArray();
        var clips = ranges.Where(r => r.CollisionMap.HasValue).ToArray();
        if (worlds.Length != 1 || worlds[0].GraphicsWorld != world || clips.Length != 1 ||
            string.IsNullOrEmpty(worlds[0].Name) || !string.Equals(MapName(worlds[0]), MapName(clips[0]), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Removal requires one matching graphics world and collision map.");
        _world = worlds[0];
        _clip = clips[0];
        var models = world.Models;
        var collision = _clip.CollisionMap!.Value.StaticModels;
        int draw = _world.StartOffset + 0x26C;
        _draws = indices.Order().ToArray();
        if (_draws.Length == 0 || _draws.Distinct().Count() != _draws.Length ||
            _draws[0] < 0 || _draws[^1] >= models.Count)
            throw new InvalidDataException("Select distinct, valid XModel placements.");
        if (Word(draw) != models.Count || Word(draw + 0x48) != uint.MaxValue || Word(draw + 0x54) != uint.MaxValue ||
            Word(_clip.StartOffset + 0x10) != collision.Count || Word(_clip.StartOffset + 0x14) != uint.MaxValue ||
            collision.Any(c => c.NextInSector != 0))
            throw new InvalidDataException("Missing placement arrays or linked collision sectors prevent safe removal.");

        _colliders = _draws.Select(Match).Order().ToArray();
        int remaining = models.Count - _draws.Length;
        if (remaining == 0 || collision.Count == _colliders.Length)
            throw new InvalidDataException("Removing the last placement or static collider is unsupported.");
        if ((models.Count + 127) / 128 != (remaining + 127) / 128)
            throw new InvalidDataException("Removal would change the runtime visibility allocation.");
        _words[draw] = (uint)remaining;
        _words[_clip.StartOffset + 0x10] = (uint)(collision.Count - _colliders.Length);
        _remap = new int[models.Count];
        int next = 0;
        for (int i = 0; i < models.Count; i++)
            _remap[i] = Array.BinarySearch(_draws, i) >= 0 ? -1 : next++;

        int Match(int index)
        {
            var model = models[index];
            if (!model.TryReadTransform(zone, out var transform))
                throw new InvalidDataException("The placement transform is invalid.");
            uint pointer = Word(model.InstanceOffset + 0x20);
            if (pointer is < 0x80000001 or > 0xA0000000)
                throw new InvalidDataException("Removal requires a shared XModel pointer.");
            int match = -1;
            for (int i = 0; i < collision.Count; i++)
            {
                var c = collision[i];
                if (c.ModelPointer != pointer || !Matches(c, transform)) continue;
                if (match >= 0) throw new InvalidDataException("Multiple static colliders match this placement.");
                match = i;
            }
            if (match < 0) throw new InvalidDataException("No matching static collider. Removal is disabled.");
            for (int i = 0; i < models.Count; i++)
                if (i != index && Word(models[i].InstanceOffset + 0x20) == pointer &&
                    models[i].TryReadTransform(zone, out var other) && Matches(collision[match], other))
                    throw new InvalidDataException("Multiple placements match this static collider.");
            return match;
        }

        static string? MapName(WaWAssetRange r) => Path.GetFileNameWithoutExtension(r.Name?.Replace('\\', '/'));
    }

    private static bool Matches(WaWCollisionInstance c, Matrix4x4 transform)
    {
        // The draw axes are quantized. The collision record stores a float inverse.
        const float tolerance = 0.003f;
        return c.Origin == transform.Translation &&
            Vector3.Distance(Vector3.TransformNormal(c.InverseAxisX, transform), Vector3.UnitX) <= tolerance &&
            Vector3.Distance(Vector3.TransformNormal(c.InverseAxisY, transform), Vector3.UnitY) <= tolerance &&
            Vector3.Distance(Vector3.TransformNormal(c.InverseAxisZ, transform), Vector3.UnitZ) <= tolerance;
    }

    private uint Word(int field) => ReadUInt32BigEndian(_zone.AsSpan(field));

    internal void CollisionRecords(int map, int file, int block)
    {
        if (map != _clip.StartOffset) return;
        foreach (int i in _colliders) Cut(file + 80 * i, block + 80 * i, 80);
        _records++;
    }

    internal void DrawRecords(int world, int file, int blockEnd, int stride)
    {
        if (world != _world.StartOffset) return;
        int block = blockEnd - _remap.Length * stride;
        foreach (int i in _draws) Cut(file + stride * i, block + stride * i, stride);
        _records++;
    }

    private void Cut(int file, int block, int size)
    {
        _cuts.Add((file, size));
        _trace.Delete(block, size);
    }

    // A tree may reference a slice of another tree's list. Compact each owner
    // once and recompute each view's length and first surviving element.
    internal void Indices(int countField, int field, int fileEnd, int blockEnd, bool shadow = false)
    {
        if (field < _world.StartOffset || field >= _world.EndOffset) return;
        int count = ReadUInt16BigEndian(_zone.AsSpan(countField));
        uint pointer = Word(field);
        if (count == 0 && pointer == 0) return;
        bool inline = pointer == uint.MaxValue;
        if (count == 0 || !inline && (shadow || pointer is < 0x80000001 or > 0xA0000000))
            throw new InvalidDataException($"Unsupported static model list at 0x{field:X}.");
        int block = inline ? blockEnd - 2 * count : (int)(pointer - 0x80000001);
        int kept = 0;
        for (int i = 0; i < count; i++, block += 2)
        {
            int file = fileEnd - (count - i) * 2;
            if (inline) _indexFiles.Add(block, file);
            else if (!_indexFiles.TryGetValue(block, out file))
                throw new InvalidDataException($"Unknown static model list target at 0x{field:X}.");
            int old = ReadUInt16BigEndian(_zone.AsSpan(file));
            if (old >= _remap.Length)
                throw new InvalidDataException($"Invalid static model index {old} at 0x{file:X}.");
            int mapped = _remap[old];
            if (mapped < 0)
            {
                if (inline) Cut(file, block, 2);
                continue;
            }
            if (inline && mapped != old) _shorts[file] = (ushort)mapped;
            if (!inline && kept == 0) _views[field] = block;
            kept++;
        }
        if (!inline) _trace.ForgetReference(field);
        if (kept != count) _shorts[countField] = (ushort)kept;
        if (kept == 0) _words[field] = 0;
    }

    internal byte[] Rebuild()
    {
        var before = WaWPs3Validator.InspectForResize(_zone, _trace);
        if (_records != 3) throw new InvalidDataException("The loader could not verify all three placement arrays.");
        var adjusted = _trace.Apply(_zone, before);
        if (ReferenceEquals(adjusted, _zone)) adjusted = (byte[])_zone.Clone();
        foreach (var (field, target) in _views)
            _words[field] = WaWModelReadContext.Block4Pointer(_trace.Translate(target));
        foreach (var (field, value) in _shorts) WriteUInt16BigEndian(adjusted.AsSpan(field), value);
        foreach (var (field, value) in _words) WriteUInt32BigEndian(adjusted.AsSpan(field), value);

        int size = _cuts.Sum(c => c.Length);
        byte[] result = new byte[_zone.Length - size];
        int from = 0, to = 0;
        foreach (var (file, length) in _cuts)
        {
            adjusted.AsSpan(from, file - from).CopyTo(result.AsSpan(to));
            to += file - from;
            from = file + length;
        }
        adjusted.AsSpan(from).CopyTo(result.AsSpan(to));
        WriteUInt32BigEndian(result, checked(Word(0) - (uint)size));
        WriteUInt32BigEndian(result.AsSpan(FastFileConstants.BlockSizeLargeOffset), (uint)_trace.RequiredSize);
        _trace.VerifyResult(before, result);
        return result;
    }
}
