using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWParticle(Vector3 Position, Vector2 Radius, float Rotation, Vector4 Color,
    WaWModelImage? Image, int Columns, int Rows, int Frame, bool Additive);

/// <summary>Deterministic, seekable preview of the serialized sprite and trail curves in an identity emitter frame.</summary>
public sealed partial class WaWEffectPlayback
{
    public const int MaxDuration = 60_000;
    private const int MaxParticles = 2048;
    private readonly byte[] _zone;
    private readonly List<Spawn> _spawns = [];
    private readonly record struct Spawn(WaWEffectElement Element, int Start, int Lifetime, Vector3 Origin,
        Vector3 Variation, float Angle, float Gravity, int AtlasStart, WaWModelMaterial? Material);
    public int Duration { get; private set; } = 1;
    public bool Limited { get; private set; }
    public int SpriteEmitters { get; private set; }

    public WaWEffectPlayback(byte[] zone, IEnumerable<WaWEffectElement> elements)
    {
        _zone = zone;
        var emitters = elements.ToArray();
        // A short travel demo keeps fast looping companion sprites within the preview budget.
        bool continuousTrail = emitters.Any(e => e is { Type: 4, Trail: not null, Group: WaWEffectElementGroup.Looping,
            RepeatCount: int.MaxValue });
        int limit = continuousTrail
            ? (int)Math.Clamp(emitters.Max(e => e.Delay.End) + 5000, 5000, MaxDuration)
            : MaxDuration;
        foreach (var e in emitters)
        {
            if (e.Group == WaWEffectElementGroup.Emission || e.Type > 5 ||
                e.AppearanceCount <= 0 || !WaWModel.Contains(zone, e.AppearanceOffset, e.AppearanceCount, WaWEffectElement.AppearanceStride) ||
                e.VelocityCount > 0 && !WaWModel.Contains(zone, e.VelocityOffset, e.VelocityCount, WaWEffectElement.VelocityStride)) continue;
            // Screen distortion uses displacement textures, not sprite colors.
            var materials = e.References.Where(r => r.Kind == WaWEffectReferenceKind.Material &&
                r.Material?.Details?.TechniqueSetName?.StartsWith("distortion", StringComparison.OrdinalIgnoreCase) != true)
                .Select(r => r.Material).ToArray();
            if (materials.Length == 0) continue;

            var random = new Random(e.Index + 1);
            float Range(WaWEffectRange range) => range.Base + range.Amplitude * random.NextSingle();
            int count = e.RepeatCount ?? (int)Math.Clamp(e.SpawnCount +
                random.NextInt64(Math.Max(0L, e.SpawnVariation) + 1), 0, int.MaxValue);
            bool trail = e.Type == 4;
            if (count <= 0) continue;
            if (!trail)
            {
                SpriteEmitters++;
                if (count > MaxParticles - _spawns.Count) Limited = true;
            }
            for (int i = 0; i < count && (trail || _spawns.Count < MaxParticles); i++)
            {
                long start = (long)i * Math.Max(0, e.LoopInterval ?? 0) + Math.Max(0, e.Delay.Base) +
                    random.NextInt64(Math.Max(0L, e.Delay.Amplitude) + 1);
                long life = Math.Max(1, e.Lifetime.Base) + random.NextInt64(Math.Max(0L, e.Lifetime.Amplitude) + 1);
                if (start + life > limit) Limited = true;
                if (start >= limit) break;
                var spawn = new Spawn(e, (int)start, (int)Math.Min(int.MaxValue, life),
                    new(Range(e.Origin.X), Range(e.Origin.Y), Range(e.Origin.Z)),
                    new(random.NextSingle(), random.NextSingle(), random.NextSingle()),
                    Range(e.InitialRotation), Range(e.Gravity), random.Next(65536), materials[random.Next(materials.Length)]);
                if (trail)
                {
                    AddTrail(spawn, count, limit);
                    break;
                }
                Duration = Math.Max(Duration, (int)Math.Min(limit, start + life));
                _spawns.Add(spawn);
            }
        }
    }

    public IEnumerable<WaWParticle> Sample(int milliseconds)
    {
        if (milliseconds < 0 || milliseconds >= Duration) yield break;
        foreach (var spawn in _spawns)
        {
            int age = milliseconds - spawn.Start;
            if (age < 0 || age >= spawn.Lifetime) continue;
            if (SampleParticle(spawn, age) is { } particle) yield return particle;
        }
    }

    private WaWParticle? SampleParticle(Spawn spawn, float age)
    {
        var e = spawn.Element;
        float fraction = age / (float)spawn.Lifetime;
        Vector3 position = spawn.Origin;
        if (e.VelocityCount > 0)
        {
            var (a, b, t) = Samples(e.VelocityCount, fraction);
            position += Vector3.Lerp(Delta(e.ReadVelocity(_zone, a), spawn.Variation),
                Delta(e.ReadVelocity(_zone, b), spawn.Variation), t) * spawn.Lifetime;
        }
        position.Z += 400 * spawn.Gravity * (age / 1000f) * (age / 1000f);
        var (first, last, blend) = Samples(e.AppearanceCount, fraction);
        var (startState, startVariation) = e.ReadAppearance(_zone, first);
        var (endState, endVariation) = e.ReadAppearance(_zone, last);
        var radius = Vector2.Abs(Vector2.Lerp(startState.Size + startVariation.Size * spawn.Variation.X,
            endState.Size + endVariation.Size * spawn.Variation.X, blend));
        float angle = spawn.Angle + float.Lerp(startState.RotationTotal + startVariation.RotationTotal * spawn.Variation.X,
            endState.RotationTotal + endVariation.RotationTotal * spawn.Variation.X, blend) * spawn.Lifetime;
        var color = Vector4.Lerp(Vector4.Lerp(startState.Color, startVariation.Color, spawn.Variation.Y),
            Vector4.Lerp(endState.Color, endVariation.Color, spawn.Variation.Y), blend);
        if (!float.IsFinite(angle) || !(position.LengthSquared() < 1e14f) || !(radius.LengthSquared() < 1e12f)) return null;

        var atlas = e.Atlas;
        int columns = 1 << Math.Min(12, (int)atlas.ColumnBits), rows = 1 << Math.Min(12, (int)atlas.RowBits);
        int entries = Math.Clamp(atlas.EntryCount, 1, columns * rows);
        int start = (atlas.Behavior & 3) == 1 ? spawn.AtlasStart % entries : atlas.Index;
        int step = (atlas.Behavior & 4) != 0 ? (int)(entries * fraction) : (int)(age * atlas.Fps / 1000);
        var image = spawn.Material?.ColorImage ?? spawn.Material?.PreviewImage;
        bool additive = spawn.Material?.Details?.TechniqueSetName?.Contains("_add", StringComparison.OrdinalIgnoreCase) == true;
        return new(position, radius, angle, color, image, columns, rows, (start + step) % entries, additive);
    }

    private static (int First, int Last, float Blend) Samples(int count, float fraction)
    {
        float sample = fraction * (count - 1);
        int index = (int)sample;
        return (index, Math.Min(count - 1, index + 1), sample - index);
    }

    private static Vector3 Delta((WaWEffectVelocity Local, WaWEffectVelocity World) sample, Vector3 variation) =>
        sample.Local.Displacement + sample.World.Displacement +
        (sample.Local.DisplacementVariation + sample.World.DisplacementVariation) * variation;
}
