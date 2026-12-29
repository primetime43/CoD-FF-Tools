using static System.Buffers.Binary.BinaryPrimitives;

namespace FastFileLib;

/// <summary>Values represented by the editable portion of a single sound alias.</summary>
public readonly record struct WaWSoundMix(float VolumeMin, float VolumeMax, float PitchMin, float PitchMax,
    float DistanceMin, float DistanceMax, float Probability, float ReverbSend)
{
    internal static int Start(Platform platform) => platform == Platform.Wii ? 0x1A : 0x1C;
    public static int Size(Platform platform) => platform == Platform.Wii ? 18 : 76;

    public static WaWSoundMix Read(ReadOnlySpan<byte> fields, Platform platform)
    {
        if (fields.Length < Size(platform)) throw new InvalidDataException("Incomplete sound mix.");
        if (platform == Platform.Wii)
            return new(ReadUInt16BigEndian(fields) / 32768f, ReadUInt16BigEndian(fields[2..]) / 32768f,
                ReadUInt16BigEndian(fields[4..]) / 4096f, ReadUInt16BigEndian(fields[6..]) / 4096f,
                ReadSingleBigEndian(fields[10..]), ReadSingleBigEndian(fields[14..]), 0, 0);

        float Value(ReadOnlySpan<byte> bytes) => platform == Platform.PC
            ? ReadSingleLittleEndian(bytes) : ReadSingleBigEndian(bytes);
        return new(Value(fields), Value(fields[4..]), Value(fields[8..]), Value(fields[12..]),
            Value(fields[16..]), Value(fields[20..]), Value(fields[32..]), Value(fields[72..]));
    }

    internal void Write(Span<byte> fields, Platform platform)
    {
        if (platform == Platform.Wii)
        {
            if (Probability != 0 || ReverbSend != 0)
                throw new InvalidDataException("Wii probability and reverb fields have not been verified.");
            if (PitchMin < 1 / 4096f || PitchMax > ushort.MaxValue / 4096f)
                throw new InvalidDataException("Wii pitch must fit its unsigned fixed-point field (1/4096 through 65535/4096).");
            // The observed encoder truncates fractional units. Leave +0x22 and the rest of the row intact.
            WriteUInt16BigEndian(fields, (ushort)(VolumeMin * 32768));
            WriteUInt16BigEndian(fields[2..], (ushort)(VolumeMax * 32768));
            WriteUInt16BigEndian(fields[4..], (ushort)(PitchMin * 4096));
            WriteUInt16BigEndian(fields[6..], (ushort)(PitchMax * 4096));
            WriteSingleBigEndian(fields[10..], DistanceMin);
            WriteSingleBigEndian(fields[14..], DistanceMax);
            return;
        }

        void Put(Span<byte> bytes, float value)
        {
            if (platform == Platform.PC) WriteSingleLittleEndian(bytes, value);
            else WriteSingleBigEndian(bytes, value);
        }
        Put(fields, VolumeMin);
        Put(fields[4..], VolumeMax);
        Put(fields[8..], PitchMin);
        Put(fields[12..], PitchMax);
        Put(fields[16..], DistanceMin);
        Put(fields[20..], DistanceMax);
        Put(fields[32..], Probability);
        Put(fields[72..], ReverbSend);
    }
}

/// <summary>Identifies one variant by its verified list, ordinal and original serialized row.</summary>
public readonly record struct WaWFixedSoundEdit(int Pool, int Header, int Variant, int AliasOffset, WaWSoundMix Mix)
{
    public int FieldOffset(Platform platform) => AliasOffset + WaWSoundMix.Start(platform);

    internal static bool TryLocate(byte[] zone, ZoneAssetBody body, Platform platform, int variant, out int offset)
    {
        offset = -1;
        int start = body.StartOffset;
        if (platform is not (Platform.PC or Platform.Wii or Platform.Xbox360) ||
            platform == Platform.Xbox360 && (zone.Length < FastFileConstants.BlockSizeLargeOffset + 4 ||
                FastFileConstants.ReadUInt32BigEndian(zone, FastFileConstants.BlockSizeLargeOffset) == 0) ||
            body.Name is not { Length: > 0 } name || name[0] == ',' || start < 0 || body.EndOffset > zone.Length ||
            body.EndOffset - start < 13 || name.Length > body.EndOffset - start - 13 ||
            zone.AsSpan(start, 8).ContainsAnyExcept((byte)0xFF) || zone[start + 12 + name.Length] != 0)
            return false;
        uint count = FastFileConstants.ReadUInt32(zone, start + 8, platform == Platform.PC);
        int first = start + 12 + name.Length + 1;
        int stride = platform == Platform.Wii ? 0x74 : 0xB8;
        if ((uint)variant >= count || count > (body.EndOffset - first) / stride) return false;
        offset = first + variant * stride;
        return true;
    }

    public WaWSoundMix Apply(byte[] zone, Platform platform, ZoneAssetEntry entry)
    {
        if (!entry.Editable || entry.PoolOffset != Pool || entry.TypeName != "sound" ||
            entry.Body is not { } body || body.StartOffset != Header ||
            !TryLocate(zone, body, platform, Variant, out int offset) || offset != AliasOffset)
            throw new InvalidDataException("The sound variant is shared, read-only or no longer belongs to this list.");
        WaWValueEditor.ValidateMix(Mix);
        var fields = zone.AsSpan(FieldOffset(platform), WaWSoundMix.Size(platform));
        Mix.Write(fields, platform);
        return WaWSoundMix.Read(fields, platform);
    }
}
