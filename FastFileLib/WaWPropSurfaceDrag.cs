using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWMapRay(Vector3 Origin, Vector3 Direction, float Near);

/// <summary>Slide a single placement over visible geometry while preserving the point grabbed on its mesh.</summary>
public sealed class WaWPropSurfaceDrag
{
    private readonly WaWMapScene _scene;
    private readonly bool _textured;
    private readonly WaWMapEnvironment? _environment;
    private readonly Vector3 _grab;
    private readonly Vector3[] _relative;
    private readonly float _radius;
    private readonly List<Block> _blocks = [];

    public WaWPropSurfaceDrag(WaWMapScene scene, WaWPropPlacement prop, Vector3 grab,
        bool textured = true, WaWMapEnvironment? environment = null)
    {
        _scene = scene;
        _textured = textured;
        _environment = environment;
        _grab = grab;
        int start = scene.WorldIndices.Length + prop.FirstTriangle * 3;
        int end = start + prop.TriangleCount * 3;
        // Snapshot just this prop. The preview vertex array can change in place during a drag.
        _relative = new Vector3[end - start];
        float maxSquared = 0;
        for (int i = start; i < end; i++)
        {
            var offset = scene.Positions[scene.AllIndices[i]] - grab;
            _relative[i - start] = offset;
            maxSquared = Math.Max(maxSquared, offset.LengthSquared());
        }
        _radius = MathF.Sqrt(maxSquared);

        // Group adjacent triangles once per drag to avoid testing the full map on every mouse move.
        // Splitting around the moving prop keeps its own triangles out of all future hits.
        AddBlocks(0, start);
        AddBlocks(end, scene.AllIndices.Length);
    }

    private void AddBlocks(int start, int end)
    {
        const int group = 32 * 3;
        for (int first = start; first < end; first += group)
        {
            int last = Math.Min(first + group, end);
            Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
            for (int i = first; i < last; i++)
            {
                var point = _scene.Positions[_scene.AllIndices[i]];
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
            _blocks.Add(new(first, last, min, max));
        }
    }

    private readonly record struct Block(int Start, int End, Vector3 Min, Vector3 Max)
    {
        public bool Intersects(WaWMapRay ray, float far)
        {
            float near = ray.Near;
            for (int axis = 0; axis < 3; axis++)
            {
                float d = ray.Direction[axis], origin = ray.Origin[axis];
                if (d == 0)
                {
                    if (origin < Min[axis] || origin > Max[axis]) return false;
                    continue;
                }
                float a = (Min[axis] - origin) / d, b = (Max[axis] - origin) / d;
                near = Math.Max(near, Math.Min(a, b));
                far = Math.Min(far, Math.Max(a, b));
                if (near > far) return false;
            }
            return true;
        }
    }

    public WaWPropPose? Move(WaWMapRay ray, WaWPropPose start, bool local, float step)
    {
        int index = -1;
        float distance = float.PositiveInfinity;
        foreach (var block in _blocks)
        {
            if (!block.Intersects(ray, distance)) continue;
            var hit = _scene.Intersect(ray, block.Start, block.End, distance, _textured, _environment);
            if (hit.HasValue) (index, distance) = hit.Value;
        }
        if (index < 0) return null;

        Vector3 Vertex(int i) => _scene.Positions[_scene.AllIndices[i]];
        var a = Vertex(index);
        var normal = Vector3.Normalize(Vector3.Cross(Vertex(index + 1) - a, Vertex(index + 2) - a));
        if (Vector3.Dot(normal, ray.Direction) > 0) normal = -normal;

        // Back the grip up along the camera ray until the lowest point along the face normal touches
        // the surface. This works with off-center pivots, rotation, scale, slopes and vertical faces.
        float approach = -Vector3.Dot(ray.Direction, normal);
        if (!(approach > 1e-4f)) return null;
        float support = 0;
        foreach (var vertex in _relative) support = Math.Min(support, Vector3.Dot(vertex, normal));
        // At grazing angles a tiny surface change could otherwise throw a model across the map.
        // Limit sliding along the ray and apply any remaining clearance along the surface normal.
        float retreat = Math.Min(-support / approach, _radius / ray.Direction.Length());
        float gripDistance = distance - retreat;
        if (gripDistance < ray.Near || !float.IsFinite(gripDistance)) return null;
        var delta = ray.Origin + ray.Direction * gripDistance - _grab + normal * (-support - retreat * approach);
        if (step > 0)
        {
            Vector3 snapped = default, depthAxis = default;
            float alignment = 0;
            // Prefer height correction on a 45-degree slope where two axes are equally aligned.
            for (int i = 2; i >= 0; i--)
            {
                var axis = start.Axis(i, local);
                snapped += axis * WaWPropPose.Snap(Vector3.Dot(delta, axis), step);
                float dot = Vector3.Dot(axis, normal);
                if (MathF.Abs(dot) > MathF.Abs(alignment)) (depthAxis, alignment) = (axis, dot);
            }
            // Adjust just the axis most perpendicular to the face, leaving both sliding axes on grid.
            delta = snapped + depthAxis * (Vector3.Dot(delta - snapped, normal) / alignment);
        }
        return start with { Position = start.Position + delta };
    }
}
