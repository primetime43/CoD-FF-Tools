using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace FastFileLib;

/// <summary>PS3 and Wii WaW sound driver settings in serialized slot order, including unnamed presets.</summary>
public sealed record WaWSoundDriverGlobals(
    IReadOnlyList<WaWReverbPatch> ReverbPatches,
    IReadOnlyList<WaWSoundBus> Buses,
    IReadOnlyList<WaWSoundCurve> Curves,
    IReadOnlyList<WaWSpeakerMapSet> SpeakerMaps,
    IReadOnlyList<WaWMasterEffect> MasterEffects)
{
    internal const int HeaderSize = 0x5C04;

    // The caller has already consumed the fixed header. Only its leading XString
    // can consume additional bytes. All other names are fixed-width char arrays.
    internal static WaWSoundDriverGlobals? Read(ReadOnlySpan<byte> zone, int header, out WaWReadFailure? failure)
    {
        failure = null;
        int offset = header + 4;
        var reverb = new WaWReverbPatch[64];
        for (int i = 0; i < reverb.Length; i++, offset += 0x50)
        {
            var row = zone.Slice(offset, 0x50);
            reverb[i] = new(offset, Name(row), Float(row, 32), Float(row, 36), Float(row, 40), Float(row, 44),
                Float(row, 48), Float(row, 52), Float(row, 56), Float(row, 60), Float(row, 64), Float(row, 68),
                Float(row, 72), Float(row, 76));
        }

        var buses = new WaWSoundBus[64];
        for (int i = 0; i < buses.Length; i++, offset += 0x40)
        {
            var row = zone.Slice(offset, 0x40);
            buses[i] = new(offset, Name(row), Float(row, 32), Int(row, 36), Int(row, 40), Int(row, 44),
                Int(row, 48), Int(row, 52), Int(row, 56), Int(row, 60));
        }

        var curves = new WaWSoundCurve[32];
        for (int i = 0; i < curves.Length; i++, offset += 0x64)
        {
            var row = zone.Slice(offset, 0x64);
            int count = Int(row, 32);
            if (count is < 0 or > 8)
            {
                failure = new(offset + 32, $"Sound curve {i} declares {count} points. Each curve holds up to 8.");
                return null;
            }
            var points = new Vector2[count];
            for (int j = 0; j < count; j++)
                points[j] = new(Float(row, 36 + j * 8), Float(row, 40 + j * 8));
            curves[i] = new(offset, Name(row), Array.AsReadOnly(points));
        }

        var speakers = new WaWSpeakerMapSet[32];
        for (int i = 0; i < speakers.Length; i++, offset += 0x140)
        {
            var maps = new WaWSpeakerMap[4];
            for (int j = 0; j < maps.Length; j++)
            {
                int start = offset + 32 + j * 0x48;
                var map = zone.Slice(start, 0x48);
                int inputs = Int(map, 0), outputs = Int(map, 4);
                if (inputs is < 0 or > 16 || outputs is < 0 or > 16 || inputs * outputs > 16)
                {
                    failure = new(start, $"Speaker map {i}, route {j} has invalid dimensions {inputs} × {outputs} for 16 gains.");
                    return null;
                }
                var gains = new float[16];
                for (int k = 0; k < gains.Length; k++)
                    gains[k] = Float(map, 8 + k * 4);
                maps[j] = new(inputs, outputs, Array.AsReadOnly(gains));
            }
            speakers[i] = new(offset, Name(zone[offset..]), Array.AsReadOnly(maps));
        }

        var masters = new WaWMasterEffect[16];
        for (int i = 0; i < masters.Length; i++, offset += 0x38)
        {
            var row = zone.Slice(offset, 0x38);
            masters[i] = new(offset, Name(row), Float(row, 32), Float(row, 36), Float(row, 40),
                Float(row, 44), Float(row, 48), Float(row, 52));
        }
        return new(Array.AsReadOnly(reverb), Array.AsReadOnly(buses), Array.AsReadOnly(curves),
            Array.AsReadOnly(speakers), Array.AsReadOnly(masters));
    }

    private static string Name(ReadOnlySpan<byte> row)
    {
        var name = row[..32];
        int end = name.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? name : name[..end]);
    }

    private static int Int(ReadOnlySpan<byte> row, int offset) => BinaryPrimitives.ReadInt32BigEndian(row[offset..]);
    private static float Float(ReadOnlySpan<byte> row, int offset) => BinaryPrimitives.ReadSingleBigEndian(row[offset..]);
}

public abstract record WaWSoundSetting(int Offset, string Name);
public sealed record WaWReverbPatch(int Offset, string Name, float Room, float RoomHF, float RoomRolloff,
    float DecayTime, float DecayHFRatio, float Reflections, float ReflectionsDelay, float Reverb, float ReverbDelay,
    float Diffusion, float Density, float HFReference) : WaWSoundSetting(Offset, Name);
public sealed record WaWSoundBus(int Offset, string Name, float VolumeModifier, int MaxVoices, int Restricted,
    int Pausable, int StopOnDeath, int IsMusic, int Category, int VoiceLimitType) : WaWSoundSetting(Offset, Name);
public sealed record WaWSoundCurve(int Offset, string Name, IReadOnlyList<Vector2> Points) : WaWSoundSetting(Offset, Name);
public sealed record WaWSpeakerMapSet(int Offset, string Name, IReadOnlyList<WaWSpeakerMap> Maps) : WaWSoundSetting(Offset, Name);
public sealed record WaWSpeakerMap(int Inputs, int Outputs, IReadOnlyList<float> Gains);
public sealed record WaWMasterEffect(int Offset, string Name, float MasterRingMod, float ReverbRingMod,
    float LowPassRatio, float LowPassDb, float HighPassRatio, float HighPassDb) : WaWSoundSetting(Offset, Name);
