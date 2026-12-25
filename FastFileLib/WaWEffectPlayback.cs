using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWParticle(Vector3 Position, Vector2 Radius, float Rotation, Vector4 Color,
    WaWModelImage? Image, int Columns, int Rows, int Frame, bool Additive);

/// <summary>Deterministic, seekable preview of the serialized sprite curves in an identity emitter frame.</summary>
public sealed class WaWEffectPlayback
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
        foreach (var e in elements)
        {
            if (e.Group == WaWEffectElementGroup.Emission || e.Type > 5 ||
                e.AppearanceOffset < 0 || e.Offset < 0 || e.Offset > zone.Length - 0x100) continue;
            int p = e.Offset;
            if (e.AppearanceOffset > zone.Length - (zone[p + 0xB7] + 1) * 0x30 ||
                e.VelocityOffset > zone.Length - (zone[p + 0xB6] + 1) * 0x60) continue;
            // Screen distortion uses displacement textures, not sprite colors.
            var materials = e.References.Where(r => r.Kind == WaWEffectReferenceKind.Material &&
                r.Material?.Details?.TechniqueSetName?.StartsWith("distortion", StringComparison.OrdinalIgnoreCase) != true)
                .Select(r => r.Material).ToArray();
            if (materials.Length == 0) continue;
            SpriteEmitters++;
            var random = new Random(e.Index + 1);
            float Range(int field) => Float(p + field) + Float(p + field + 4) * random.NextSingle();
            int count = e.RepeatCount ?? (int)Math.Clamp(e.SpawnCount +
                random.NextInt64(Math.Max(0L, e.SpawnVariation) + 1), 0, int.MaxValue);
            if (count > MaxParticles - _spawns.Count) Limited = true;
            for (int i = 0; i < count && _spawns.Count < MaxParticles; i++)
            {
                long start = (long)i * Math.Max(0, e.LoopInterval ?? 0) + Math.Max(0, e.Delay.Base) +
                    random.NextInt64(Math.Max(0L, e.Delay.Amplitude) + 1);
                long life = Math.Max(1, e.Lifetime.Base) + random.NextInt64(Math.Max(0L, e.Lifetime.Amplitude) + 1);
                if (start + life > MaxDuration) Limited = true;
                if (start >= MaxDuration) break;
                Duration = Math.Max(Duration, (int)Math.Min(MaxDuration, start + life));
                _spawns.Add(new(e, (int)start, (int)Math.Min(int.MaxValue, life),
                    new(Range(0x38), Range(0x40), Range(0x48)),
                    new(random.NextSingle(), random.NextSingle(), random.NextSingle()),
                    Range(0x90), Range(0x98), random.Next(65536), materials[random.Next(materials.Length)]));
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
            var e = spawn.Element;
            int p = e.Offset;
            float fraction = age / (float)spawn.Lifetime;
            Vector3 position = spawn.Origin;
            if (e.VelocityOffset >= 0)
            {
                var (a, b, t) = Samples(e.VelocityOffset, _zone[p + 0xB6], 0x60, fraction);
                position += Vector3.Lerp(Delta(a, spawn.Variation), Delta(b, spawn.Variation), t) * spawn.Lifetime;
            }
            position.Z += 400 * spawn.Gravity * (age / 1000f) * (age / 1000f);
            var (first, last, blend) = Samples(e.AppearanceOffset, _zone[p + 0xB7], 0x30, fraction);
            float Curve(int field) => float.Lerp(Float(first + field) + Float(first + 24 + field) * spawn.Variation.X,
                Float(last + field) + Float(last + 24 + field) * spawn.Variation.X, blend);
            var radius = Vector2.Abs(new Vector2(Curve(12), Curve(16)));
            float angle = spawn.Angle + Curve(8) * spawn.Lifetime;
            var color = Vector4.Lerp(Color(first, spawn.Variation.Y), Color(last, spawn.Variation.Y), blend);
            if (!float.IsFinite(angle) || !(position.LengthSquared() < 1e14f) || !(radius.LengthSquared() < 1e12f)) continue;

            int columns = 1 << Math.Min(12, (int)_zone[p + 0xAC]), rows = 1 << Math.Min(12, (int)_zone[p + 0xAD]);
            int entries = Math.Clamp(BinaryPrimitives.ReadUInt16BigEndian(_zone.AsSpan(p + 0xAE)), 1, columns * rows);
            int behavior = _zone[p + 0xA8];
            int start = (behavior & 3) == 1 ? spawn.AtlasStart % entries : _zone[p + 0xA9];
            int step = (behavior & 4) != 0 ? (int)(entries * fraction) : age * _zone[p + 0xAA] / 1000;
            var image = spawn.Material?.ColorImage ?? spawn.Material?.PreviewImage;
            bool additive = spawn.Material?.Details?.TechniqueSetName?.Contains("_add", StringComparison.OrdinalIgnoreCase) == true;
            yield return new(position, radius, angle, color, image, columns, rows, (start + step) % entries, additive);
        }
    }

    private static (int First, int Last, float Blend) Samples(int start, int intervals, int stride, float fraction)
    {
        float sample = fraction * intervals;
        int index = (int)sample;
        return (start + index * stride, start + Math.Min(intervals, index + 1) * stride, sample - index);
    }

    private float Float(int offset) => BinaryPrimitives.ReadSingleBigEndian(_zone.AsSpan(offset));
    private Vector3 Vector(int offset) => new(Float(offset), Float(offset + 4), Float(offset + 8));
    // Each 0x30 frame has velocity followed by its integrated displacement, both base + range.
    private Vector3 Delta(int offset, Vector3 variation) =>
        Vector(offset + 24) + Vector(offset + 72) + (Vector(offset + 36) + Vector(offset + 84)) * variation;
    private Vector4 Color(int offset, float variation) =>
        Vector4.Lerp(Rgba(offset), Rgba(offset + 24), variation);
    private Vector4 Rgba(int p) => new Vector4(_zone[p], _zone[p + 1], _zone[p + 2], _zone[p + 3]) / 255f;
}
