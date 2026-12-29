using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileLib;

/// <summary>Changes only the two timing words of an existing local XAnim.</summary>
public readonly record struct WaWFixedAnimationEdit(int Pool, int Header, float Rate)
{
    public int FieldOffset(Platform platform) => Header + (platform == Platform.PC ? 0x28 : 0x2C);

    internal static bool TryRead(byte[] zone, ZoneAssetBody body, Platform platform,
        out (ushort Frames, float Rate, float Frequency) timing)
    {
        timing = default;
        bool pc = platform == Platform.PC;
        int start = body.StartOffset;
        if (platform is not (Platform.PC or Platform.Wii or Platform.Xbox360) ||
            !body.Verified || string.IsNullOrEmpty(body.Name) || body.Name[0] == ',' ||
            start < 0 || body.EndOffset > zone.Length || body.EndOffset - start < (pc ? 0x58 : 0x5C))
            return false;
        var h = zone.AsSpan(start);
        ushort frames = pc ? ReadUInt16LittleEndian(h[14..]) : ReadUInt16BigEndian(h[14..]);
        float rate = pc ? ReadSingleLittleEndian(h[0x28..]) : ReadSingleBigEndian(h[0x2C..]);
        float frequency = pc ? ReadSingleLittleEndian(h[0x2C..]) : ReadSingleBigEndian(h[0x30..]);
        timing = (frames, rate, frequency);
        return WaWXAnim.ValidTiming(frames, rate, frequency);
    }

    public float Apply(byte[] zone, Platform platform, ZoneAssetEntry entry, WaWXAnim? expected = null)
    {
        if (!entry.Editable || entry.TypeName != "xanim" || entry.PoolOffset != Pool ||
            entry.Body is not { } body || body.StartOffset != Header ||
            !TryRead(zone, body, platform, out var timing) ||
            expected != null && timing != (expected.FrameCount, expected.FrameRate, expected.Frequency))
            throw new InvalidDataException($"Stale or read-only animation at 0x{Header:X}.");
        float frequency = Rate / timing.Frames;
        if (!WaWXAnim.ValidTiming(timing.Frames, Rate, frequency) || !float.IsFinite(timing.Frames / Rate))
            throw new InvalidDataException("Enter a positive frame rate with a finite duration.");
        var fields = zone.AsSpan(FieldOffset(platform), 8);
        if (platform == Platform.PC)
        {
            WriteSingleLittleEndian(fields, Rate);
            WriteSingleLittleEndian(fields[4..], frequency);
        }
        else
        {
            WriteSingleBigEndian(fields, Rate);
            WriteSingleBigEndian(fields[4..], frequency);
        }
        return frequency;
    }
}
