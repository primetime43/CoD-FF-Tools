using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWTrailPoint(Vector3 Position, Vector2 UV, Vector4 Color);
public readonly record struct WaWTrailQuad(WaWTrailPoint A, WaWTrailPoint B, WaWTrailPoint C,
    WaWTrailPoint D, WaWModelImage? Image, bool Additive);

public sealed partial class WaWEffectPlayback
{
    public const int MaxTrailQuads = 4096;
    private readonly record struct Edge(WaWTrailVertex A, WaWTrailVertex B);
    private sealed record TrailRun(Spawn Spawn, WaWEffectTrail Profile, List<Edge> Edges, long LastBirth);
    private readonly List<TrailRun> _trails = [];
    public int TrailEmitters => _trails.Count;
    public bool HasPreview => SpriteEmitters > 0 || TrailEmitters > 0;

    private void AddTrail(Spawn spawn, int count, int limit)
    {
        if (spawn.Element.Trail is not { SplitDistance: > 0, RepeatDistance: > 0, IndexCount: > 0 } profile ||
            profile.IndexCount % 2 != 0 || profile.IndexCount > MaxTrailQuads * 2 ||
            !WaWModel.Contains(_zone, profile.VertexOffset, profile.VertexCount, WaWEffectTrail.VertexStride) ||
            !WaWModel.Contains(_zone, profile.IndexOffset, profile.IndexCount, 2)) return;

        var edges = new List<Edge>();
        var seen = new HashSet<(Vector2, float, Vector2, float)>();
        for (int i = 0; i < profile.IndexCount; i += 2)
        {
            int first = profile.ReadIndex(_zone, i), second = profile.ReadIndex(_zone, i + 1);
            if (first >= profile.VertexCount || second >= profile.VertexCount) return;
            var a = profile.ReadVertex(_zone, first);
            var b = profile.ReadVertex(_zone, second);
            if (!Valid(a) || !Valid(b)) return;
            // The preview draws both sides. A reversed edge with identical UVs is the back face.
            if (a.Position == b.Position || seen.Contains((b.Position, b.TexCoord, a.Position, a.TexCoord))) continue;
            if (seen.Add((a.Position, a.TexCoord, b.Position, b.TexCoord))) edges.Add(new(a, b));
        }
        if (edges.Count == 0) return;
        long lastBirth = (long)Math.Max(0, spawn.Element.LoopInterval ?? 0) * (count - 1);
        long end = spawn.Start + lastBirth + spawn.Lifetime;
        if (end > limit) Limited = true;
        Duration = Math.Max(Duration, (int)Math.Min(limit, end));
        _trails.Add(new(spawn, profile, edges, lastBirth));

        static bool Valid(WaWTrailVertex vertex) =>
            vertex.Position.LengthSquared() < 1e12f && float.IsFinite(vertex.TexCoord);
    }

    /// <summary>Preview a straight +X path in the moving emitter's frame. The game supplies the actual path.</summary>
    public IEnumerable<WaWTrailQuad> SampleTrails(int milliseconds, int unitsPerSecond = 512)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(unitsPerSecond);
        if (milliseconds < 0 || milliseconds >= Duration) yield break;
        int remaining = MaxTrailQuads;
        foreach (var run in _trails)
        {
            var spawn = run.Spawn;
            int elapsed = milliseconds - spawn.Start;
            if (elapsed <= 0 || elapsed >= run.LastBirth + spawn.Lifetime) continue;
            var profile = run.Profile;
            float scroll = profile.ScrollMilliseconds == 0 ? 0 : elapsed / (float)profile.ScrollMilliseconds;
            // Keep sections anchored to distance travelled, even when seeking or changing frame rate.
            double speed = unitsPerSecond / 1000d;
            double age = run.LastBirth == 0 ? 0 : Math.Max(0, elapsed - run.LastBirth);
            double oldest = Math.Min(elapsed, spawn.Lifetime);
            long split = (long)Math.Ceiling((elapsed - age) * speed / profile.SplitDistance) - 1;
            // Include curve keys even on short paths with zero width at both endpoints.
            double step = (double)spawn.Lifetime / Math.Max(1, spawn.Element.AppearanceCount - 1);
            int key = (int)(age / step) + 1;
            var head = Section(age);
            while (age < oldest && head is { } front)
            {
                double distanceAge = elapsed - split * (double)profile.SplitDistance / speed;
                double keyAge = key * step;
                double next = Math.Min(oldest, Math.Min(distanceAge, keyAge));
                if (distanceAge <= next) split--;
                if (keyAge <= next) key++;
                if (next <= age) continue;
                if (Section(next) is not { } back) break;
                foreach (var edge in run.Edges)
                {
                    yield return new(front.Point(edge.A), front.Point(edge.B), back.Point(edge.B),
                        back.Point(edge.A), front.State.Image, front.State.Additive);
                    if (--remaining == 0) yield break;
                }
                age = next;
                head = back;
            }

            TrailSection? Section(double sampleAge)
            {
                if (SampleParticle(spawn, (float)sampleAge) is not { } state) return null;
                var center = state.Position - Vector3.UnitX * (float)(sampleAge * speed);
                float u = (float)((elapsed - sampleAge) * speed / profile.RepeatDistance) + scroll;
                return new(state, center, Matrix3x2.CreateRotation(state.Rotation), u);
            }
        }
    }

    private readonly record struct TrailSection(WaWParticle State, Vector3 Center, Matrix3x2 Rotation, float U)
    {
        public WaWTrailPoint Point(WaWTrailVertex vertex)
        {
            var offset = Vector2.Transform(vertex.Position * State.Radius, Rotation);
            return new(Center + new Vector3(0, offset.X, offset.Y), new(U, vertex.TexCoord), State.Color);
        }
    }
}
