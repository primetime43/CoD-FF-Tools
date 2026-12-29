using System.Buffers.Binary;
using static FastFileLib.WaWEffectElement;

namespace FastFileLib;

public enum WaWCurveChannel { Red, Green, Blue, Alpha, Width, Height, LocalX, LocalY, LocalZ, WorldX, WorldY, WorldZ }

/// <summary>One emitter's fixed-size velocity and appearance tables, in serialized order.</summary>
public sealed class WaWEffectCurves
{
    private readonly WaWAssetRange _asset;
    private readonly byte[] _original;
    private readonly byte[] _samples;
    private readonly int _offset;
    public WaWEffectElement Preview { get; }
    public bool Changed => !_samples.AsSpan().SequenceEqual(_original);

    public static bool Available(WaWEffectElement element) => element.VelocityCount > 0 || element.AppearanceCount > 0;

    public WaWEffectCurves(byte[] zone, WaWAssetRange asset, int index)
    {
        if (!WaWEffectEditor.CanEdit(asset) || (uint)index >= asset.Effect!.Elements.Count)
            throw new InvalidDataException("Select a local effect emitter.");
        var e = asset.Effect.Elements[index];
        _offset = e.VelocityCount > 0 ? e.VelocityOffset : e.AppearanceOffset;
        int size = e.VelocityCount * VelocityStride + e.AppearanceCount * AppearanceStride;
        if (!Available(e) || e.VelocityCount is < 0 or > 256 || e.AppearanceCount is < 0 or > 256 ||
            _offset < asset.StartOffset || _offset < 0 || _offset > Math.Min(zone.Length, asset.EndOffset) - size ||
            e.AppearanceCount > 0 && e.AppearanceOffset != _offset + e.VelocityCount * VelocityStride)
            throw new InvalidDataException("This emitter has no contiguous local curve samples.");
        _asset = asset;
        _original = zone.AsSpan(_offset, size).ToArray();
        _samples = _original.ToArray();
        Preview = e with { PreviewSamples = _samples };
    }

    public void Reset() => _original.CopyTo(_samples, 0);
    public int Count(WaWCurveChannel channel) => channel < WaWCurveChannel.LocalX ? Preview.AppearanceCount : Preview.VelocityCount;

    private int Position(WaWCurveChannel channel, bool variation, int index)
    {
        if (!Enum.IsDefined(channel) || (uint)index >= Count(channel)) throw new ArgumentOutOfRangeException(nameof(index));
        if (channel >= WaWCurveChannel.LocalX)
        {
            int axis = channel - WaWCurveChannel.LocalX;
            return index * VelocityStride + (axis >= 3 ? 0x30 : 0) + (variation ? 12 : 0) + axis % 3 * 4;
        }
        return Preview.VelocityCount * VelocityStride + index * AppearanceStride + (variation ? 0x18 : 0) +
            (channel <= WaWCurveChannel.Alpha ? (int)channel : channel == WaWCurveChannel.Width ? 12 : 16);
    }

    public float Get(WaWCurveChannel channel, bool variation, int index)
    {
        int pos = Position(channel, variation, index);
        return channel <= WaWCurveChannel.Alpha ? _samples[pos] : Read(_samples, pos);
    }

    public void Set(WaWCurveChannel channel, bool variation, int index, float value)
    {
        int pos = Position(channel, variation, index);
        if (!float.IsFinite(value)) throw new InvalidDataException("Enter a finite sample value.");
        if (channel <= WaWCurveChannel.Alpha)
        {
            if (value is < 0 or > 255 || value != MathF.Truncate(value))
                throw new InvalidDataException("Use a whole number from 0 to 255 for a color or alpha channel.");
            _samples[pos] = (byte)value;
        }
        else if (channel < WaWCurveChannel.LocalX)
        {
            if (!variation && value < 0 || !float.IsFinite(value + Read(_samples, pos + (variation ? -24 : 24))))
                throw new InvalidDataException("Base sizes must be nonnegative and the resulting size must be finite.");
            Write(pos, value);
        }
        else
        {
            // Stored velocities already include the interval scale. Integrate the change with the
            // trapezoid rule, preserving the original displacement and rounding on untouched axes.
            int start = pos - index * VelocityStride;
            Span<float> displacement = stackalloc float[Preview.VelocityCount];
            double previous = 0, delta = 0;
            for (int i = 0; i < displacement.Length; i++)
            {
                int p = start + i * VelocityStride;
                double difference = (double)(i == index ? value : Read(_samples, p)) - Read(_original, p);
                if (i > 0) delta += (previous + difference) * 0.5;
                previous = difference;
                displacement[i] = (float)(Read(_original, p + 24) + delta);
                if (!float.IsFinite(displacement[i])) throw new InvalidDataException("Velocity would overflow displacement.");
            }
            Write(pos, value);
            for (int i = 1; i < displacement.Length; i++)
                Write(start + i * VelocityStride + 24, displacement[i]);
        }
    }

    private float Read(byte[] data, int offset) => Read(data, offset, Preview.LittleEndian);
    private static float Read(byte[] data, int offset, bool pc) => pc ?
        BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset)) : BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(offset));

    private void Write(int offset, float value)
    {
        if (Preview.LittleEndian) BinaryPrimitives.WriteSingleLittleEndian(_samples.AsSpan(offset), value);
        else BinaryPrimitives.WriteSingleBigEndian(_samples.AsSpan(offset), value);
    }

    public static IEnumerable<(string Field, string Before, string After)> Compare(byte[] before, byte[] after, int velocityCount, bool littleEndian = false)
    {
        int length = velocityCount * VelocityStride;
        if (velocityCount is < 0 or > 256 || length > before.Length || before.Length != after.Length ||
            (before.Length - length) % AppearanceStride != 0) yield break;
        for (int i = 0; i < before.Length; i += 4)
        {
            if (before.AsSpan(i, 4).SequenceEqual(after.AsSpan(i, 4))) continue;
            bool velocity = i < length;
            int slot = velocity ? i / VelocityStride : (i - length) / AppearanceStride;
            int field = velocity ? i % VelocityStride : (i - length) % AppearanceStride;
            string label;
            if (velocity)
                label = (field < 48 ? "Local" : "World") + (field % 48 < 24 ? " velocity " : " displacement ") +
                    "XYZ"[field % 12 / 4] + (field % 24 >= 12 ? " variation" : "");
            else
                label = (field < 24 ? "Base " : "Variation ") + ((field % 24) switch
                {
                    0 => "RGBA", 12 => "width", 16 => "height", _ => $"field {field}"
                });
            string Value(byte[] data) => !velocity && field % 24 == 0 ? "#" + Convert.ToHexString(data, i, 4) :
                Read(data, i, littleEndian).ToString("R");
            yield return ($"Sample {slot + 1} · {label}", Value(before), Value(after));
        }
    }

    public WaWFixedCurveEdit FixedEdit() => new(this);

    internal (WaWAssetRange Asset, int Offset, byte[] Original, byte[] Samples) Snapshot() =>
        (_asset, _offset, _original, _samples.ToArray());

    public WaWValueEdit Apply(byte[] zone)
    {
        if (_asset.Effect!.NativePlatform != Platform.PS3)
            throw new InvalidDataException("Use fixed-layout saving for this platform.");
        return WaWValueEditor.ApplyBytes(WaWValueKind.EffectCurves, zone, _offset, _samples, (refs, changed) =>
        {
            var range = refs.AssetRanges.FirstOrDefault(a => a.PoolOffset == _asset.PoolOffset);
            if (!WaWEffectEditor.CanEdit(range) || range.Name != _asset.Name || range.StartOffset != _asset.StartOffset ||
                range.EndOffset != _asset.EndOffset || (uint)Preview.Index >= range.Effect!.Elements.Count) return false;
            var e = range.Effect.Elements[Preview.Index];
            return e.Offset == Preview.Offset && e.Type == Preview.Type && e.Group == Preview.Group &&
                e.AppearanceOffset == Preview.AppearanceOffset && e.AppearanceCount == Preview.AppearanceCount &&
                e.VelocityOffset == Preview.VelocityOffset && e.VelocityCount == Preview.VelocityCount &&
                (changed || zone.AsSpan(_offset, _original.Length).SequenceEqual(_original));
        });
    }
}
