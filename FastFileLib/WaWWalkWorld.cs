using System.Numerics;

namespace FastFileLib;

public enum WaWWalkKind { Terrain, Brush, PlayerClip, XModel }
public enum WaWWalkStop { Obstacle, SteepSlope, Drop }

/// <summary>Index and offset in the original zone, independent of preview filters and spatial buckets.</summary>
public readonly record struct WaWWalkSource(WaWWalkKind Kind, int Index, int Offset, string? Name);
public readonly record struct WaWWalkHit(WaWWalkStop Reason, WaWWalkSource? Source,
    WaWCollisionTriangle? Triangle = null, WaWClipState? Bounds = null);

/// <summary>Grounded editor camera. Positions are eye coordinates in Z-up world units.</summary>
public sealed class WaWWalkWorld
{
    public const float EyeHeight = 60;
    public int DecodedPropCount { get; internal set; }
    public int AngledBrushCount { get; private set; }
    private const float Radius = 15, Height = 70, Step = 18, Walkable = 0.65f;
    private const float CellSize = 128;
    private readonly Dictionary<(int, int), List<int>> _cells = [];
    private readonly List<int> _large = [];
    private readonly List<(WaWCollisionTriangle Triangle, WaWWalkSource Source)> _triangles = [];
    private readonly List<Brush> _brushes = [];
    private sealed record Brush(WaWClipState Bounds, WaWPlane[] Planes, Func<WaWClipState>? Current, WaWWalkSource Source);

    public static WaWWalkWorld Read(byte[] zone, WaWCollisionMap map, WaWPropCollision? props,
        IReadOnlyDictionary<int, WaWPropPose> changes, IReadOnlySet<int> removed, Func<WaWPlayerClip, WaWClipState> current)
    {
        var result = new WaWWalkWorld();
        if (!map.TryReadGeometry(zone, out var points, out var indices, out var bounds)) return result;
        result.AddTerrain(zone, map, map.TriangleOffset, points, indices);

        var clips = WaWPlayerClip.Read(zone, map).ToDictionary(c => c.Index);
        var world = map.InlineWalk?.World ?? WaWPlayerClip.WorldBrushes(zone, map, WaWCollisionTriangle.PlayerMask);
        var sides = map.InlineWalk?.Sides ?? map.Data?.Sides;
        var planesTable = map.InlineWalk?.Planes ?? map.Data?.Planes;
        uint sideAddress = map.InlineWalk?.SideAddress ?? map.SidePointer;
        uint planeAddress = map.InlineWalk?.PlaneAddress ?? map.PlanePointer;
        for (int i = 0; i < world.Length; i++)
        {
            if (!world[i]) continue;
            int offset = map.BrushOffset + i * 0x50;
            bool solid = (Word(offset + 12) & WaWCollisionTriangle.PlayerMask) != 0;
            if (!clips.TryGetValue(i, out var clip) && !solid) continue;
            var box = new WaWClipState(solid, bounds[i].Minimum, bounds[i].Maximum);
            int count = (int)Word(offset + 0x1C);
            WaWPlane[] planes = [];
            if (count != 0)
            {
                if (sides == null || planesTable == null) continue;
                int start = WaWPlayerClip.TableIndex(Word(offset + 0x20), sideAddress, sides, count);
                if (start < 0 || count > 1024) continue;
                planes = new WaWPlane[count];
                for (int j = 0; j < count; j++)
                {
                    var side = sides.Read(zone, start + j);
                    int index = WaWPlayerClip.TableIndex(side.Plane, planeAddress, planesTable, 1);
                    if (index < 0) break;
                    planes[j] = planesTable.Read(zone, index);
                }
                if (planes[^1].Normal == Vector3.Zero) continue;
            }
            var kind = clip == null ? WaWWalkKind.Brush : WaWWalkKind.PlayerClip;
            result.AddBrush(box, planes, clip == null ? null : () => current(clip),
                new(kind, i, offset, clip?.Material));
        }

        if (props != null)
        {
            foreach (int i in props.DrawIndices)
            {
                if (removed.Contains(i)) continue;
                var draw = props.Draw(i);
                var source = new WaWWalkSource(WaWWalkKind.XModel, i, draw.InstanceOffset, draw.Model?.AssetName);
                var mesh = props.ReadMesh(zone, i, changes.TryGetValue(i, out var pose) ? pose : null);
                if (mesh.Length != 0) result.DecodedPropCount++;
                foreach (var triangle in mesh) result.AddTriangle(triangle, source);
            }
        }
        return result;

        uint Word(int field) => map.Word(zone.AsSpan(field));
    }

    internal void AddTerrain(byte[] zone, ICollisionMapPreview map, int triangleOffset, Vector3[] points, ushort[] indices)
    {
        var materials = map.ReadMaterials(zone);
        var assignments = map.ReadTriangleMaterialIndices(zone);
        for (int i = 0; i < assignments.Length && i < indices.Length / 3; i++)
        {
            int id = assignments[i];
            if ((uint)id >= materials.Length) continue;
            int a = indices[i * 3], b = indices[i * 3 + 1], c = indices[i * 3 + 2];
            if (a < points.Length && b < points.Length && c < points.Length)
                AddTriangle(new(points[a], points[b], points[c], materials[id].ContentFlags),
                    new(WaWWalkKind.Terrain, i, triangleOffset + i * 6, materials[id].Name));
        }
    }

    public void AddTriangle(WaWCollisionTriangle triangle, WaWWalkSource? source = null)
    {
        if (!triangle.BlocksPlayer) return;
        var (a, b, c, _) = triangle;
        if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-12f) return;
        Index(Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)), _triangles.Count);
        _triangles.Add((triangle, source ?? new(WaWWalkKind.Terrain, _triangles.Count, -1, null)));
    }

    // Pending player clips can shrink inside their original bounds or switch off.
    public void AddBrush(WaWClipState bounds, WaWPlane[] planes, Func<WaWClipState>? current = null,
        WaWWalkSource? source = null)
    {
        Index(bounds.Minimum, bounds.Maximum, ~_brushes.Count);
        if (planes.Length > 0) AngledBrushCount++;
        _brushes.Add(new(bounds, planes, current, source ?? new(WaWWalkKind.Brush, _brushes.Count, -1, null)));
    }

    private static int Cell(float value) => (int)MathF.Floor(value / CellSize);

    // Expand once by the footprint so a query reads exactly one bucket.
    private void Index(Vector3 low, Vector3 high, int id)
    {
        if (!float.IsFinite(low.LengthSquared()) || !float.IsFinite(high.LengthSquared())) return;
        int left = Cell(low.X - Radius), right = Cell(high.X + Radius);
        int bottom = Cell(low.Y - Radius), top = Cell(high.Y + Radius);
        long width = (long)right - left + 1, height = (long)top - bottom + 1;
        if (width <= 0 || height <= 0 || right == int.MaxValue || top == int.MaxValue) return;
        if (width > 256 || height > 256 || width * height > 256)
        {
            _large.Add(id);
            return;
        }
        for (int x = left; x <= right; x++)
            for (int y = bottom; y <= top; y++)
            {
                if (!_cells.TryGetValue((x, y), out var cell)) _cells.Add((x, y), cell = []);
                cell.Add(id);
            }
    }

    public bool TryLand(Vector3 eye, out Vector3 landed) => TryStand(eye, 1024, out landed, out _);

    public Vector3 Move(Vector3 eye, Vector3 delta) => Move(eye, delta, out _);

    public Vector3 Move(Vector3 eye, Vector3 delta, out WaWWalkHit? hit)
    {
        hit = null;
        delta.Z = 0;
        // Keep each step much shorter than the player width, even at maximum fly speed.
        int steps = Math.Max(1, (int)MathF.Ceiling(delta.Length() / 4));
        delta /= steps;
        for (int i = 0; i < steps; i++)
        {
            // Keep the obstruction that deflected the requested move, even if we can slide past it.
            if (TryStand(eye + delta, Step, out var next, out hit)) eye = next;
            else if (delta.X != 0 && delta.Y != 0 && (TryStand(eye with { X = eye.X + delta.X }, Step, out next, out _) ||
                TryStand(eye with { Y = eye.Y + delta.Y }, Step, out next, out _))) eye = next;
            else break;
        }
        return eye;
    }

    private WaWWalkHit Hit(int id, WaWWalkStop reason)
    {
        if (id >= 0)
        {
            var surface = _triangles[id];
            return new(reason, surface.Source, surface.Triangle);
        }
        var brush = _brushes[~id];
        return new(reason, brush.Source, Bounds: brush.Current?.Invoke() ?? brush.Bounds);
    }

    private bool TryStand(Vector3 eye, float drop, out Vector3 landed, out WaWWalkHit? hit)
    {
        landed = eye;
        float feet = eye.Z - EyeHeight, limit = feet + Step;
        float floor = float.NegativeInfinity, ceiling = float.PositiveInfinity, steep = float.NegativeInfinity;
        int ceilingId = 0, steepId = 0;
        if (_cells.TryGetValue((Cell(eye.X), Cell(eye.Y)), out var cell)) Inspect(cell);
        Inspect(_large);
        hit = null;
        if (ceiling < Math.Max(feet, floor) + Height - 0.01f)
            hit = Hit(ceilingId, WaWWalkStop.Obstacle);
        else if (steep > floor + 0.01f && steep >= feet - drop)
            hit = Hit(steepId, WaWWalkStop.SteepSlope);
        else if (floor < feet - drop)
            hit = new(WaWWalkStop.Drop, null);
        if (hit.HasValue) return false;
        landed.Z = floor + EyeHeight;
        return true;

        void Inspect(List<int> ids)
        {
            foreach (int id in ids)
            {
                float low, high;
                bool canStand;
                if (id >= 0)
                {
                    var t = _triangles[id].Triangle;
                    if (!Slice(t, eye, out low, out high)) continue;
                    var normal = Vector3.Cross(t.B - t.A, t.C - t.A);
                    canStand = Math.Abs(normal.Z) >= Walkable * normal.Length();
                }
                else
                {
                    var brush = _brushes[~id];
                    if (!Slice(brush, eye, out low, out high, out canStand)) continue;
                }
                if (high > limit)
                {
                    if (low < ceiling) (ceiling, ceilingId) = (low, id);
                }
                else if (canStand) floor = Math.Max(high, floor);
                else if (high > steep) (steep, steepId) = (high, id);
            }
        }
    }

    private static bool Slice(Brush brush, Vector3 eye, out float low, out float high, out bool canStand)
    {
        var box = brush.Current?.Invoke() ?? brush.Bounds;
        low = box.Minimum.Z;
        high = box.Maximum.Z;
        canStand = true;
        if (!box.BlocksPlayers || eye.X + Radius <= box.Minimum.X || eye.X - Radius >= box.Maximum.X ||
            eye.Y + Radius <= box.Minimum.Y || eye.Y - Radius >= box.Maximum.Y) return false;
        foreach (var plane in brush.Planes)
        {
            var n = plane.Normal;
            float d = plane.Distance - n.X * eye.X - n.Y * eye.Y + Radius * (Math.Abs(n.X) + Math.Abs(n.Y));
            if (Math.Abs(n.Z) < 1e-6f)
            {
                if (d <= 0) return false;
            }
            else if (n.Z < 0) low = Math.Max(low, d / n.Z);
            else if (d / n.Z < high)
            {
                high = d / n.Z;
                canStand = n.Z >= Walkable;
            }
        }
        return low <= high;
    }

    // Clip the triangle against the four vertical faces of the player's footprint.
    // The remaining polygon gives the occupied height interval, including vertical walls.
    private static bool Slice(WaWCollisionTriangle t, Vector3 eye, out float low, out float high)
    {
        low = float.PositiveInfinity;
        high = float.NegativeInfinity;
        Span<Vector3> polygon = stackalloc Vector3[8];
        Span<Vector3> output = stackalloc Vector3[8];
        polygon[0] = t.A;
        polygon[1] = t.B;
        polygon[2] = t.C;
        int count = 3;
        for (int face = 0; face < 4; face++)
        {
            int axis = face / 2;
            float sign = face % 2 == 0 ? 1 : -1;
            int size = 0;
            var a = polygon[count - 1];
            float da = Radius + sign * (a[axis] - eye[axis]);
            for (int i = 0; i < count; i++)
            {
                var b = polygon[i];
                float db = Radius + sign * (b[axis] - eye[axis]);
                if ((da > 0) != (db > 0)) output[size++] = Vector3.Lerp(a, b, da / (da - db));
                if (db > 0) output[size++] = b;
                a = b;
                da = db;
            }
            if (size == 0) return false;
            count = size;
            var swap = polygon;
            polygon = output;
            output = swap;
        }
        foreach (var p in polygon[..count])
        {
            low = Math.Min(low, p.Z);
            high = Math.Max(high, p.Z);
        }
        return true;
    }
}
