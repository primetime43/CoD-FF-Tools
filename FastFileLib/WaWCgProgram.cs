using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace FastFileLib;

public sealed record WaWCgParameter(string? Name, string? Semantic, uint Type, uint Resource, uint Variability,
    int ResourceIndex, uint Direction, int Number, bool Referenced, bool Shared, Vector4? DefaultValue,
    IReadOnlyList<uint> EmbeddedOffsets);

public sealed record WaWVertexSettings(uint InstructionSlot, uint OutputMask, uint ClipMask);
public sealed record WaWPixelSettings(uint PartialTextureTypes, ushort TexCoordMask, ushort TexCoord2D,
    ushort TexCoordCentroid, bool OutputFromH0, bool DepthReplace, bool PixelKill);

/// <summary>PS3 Cg revision 6. All internal pointers are offsets relative to the program header.</summary>
public sealed record WaWCgProgram(WaWShaderStage Stage, uint InstructionCount, uint RegisterCount,
    uint InputMask, int MicrocodeOffset, int MicrocodeSize, WaWVertexSettings? Vertex, WaWPixelSettings? Pixel,
    IReadOnlyList<WaWCgParameter> Parameters)
{
    public static WaWCgProgram? Read(ReadOnlySpan<byte> zone, WaWShaderProgram shader, WaWShaderStage stage)
    {
        if (shader.ProgramOffset is not int start || start < 0 || shader.ProgramSize < 32 ||
            shader.ProgramSize > zone.Length - start)
            return null;
        var data = zone.Slice(start, (int)shader.ProgramSize);
        bool vertex = stage == WaWShaderStage.Vertex;
        if (Word(data, 0) != (vertex ? 0x1B5Bu : 0x1B5Cu) || Word(data, 4) != 6 || Word(data, 8) != data.Length)
            return null;

        uint count = Word(data, 12), table = Word(data, 16), settings = Word(data, 20);
        uint size = Word(data, 24), code = Word(data, 28);
        const int stride = 48;
        if (count > ushort.MaxValue || (count != 0 && (table < 32 || table + (long)count * stride > data.Length)) ||
            settings < 32 || settings + 24L > data.Length || code < 32 || (long)code + size > data.Length)
            return null;

        var info = data.Slice((int)settings, 24);
        WaWVertexSettings? vs = null;
        WaWPixelSettings? ps = null;
        if (vertex)
            vs = new(Word(info, 4), Word(info, 16), Word(info, 20));
        else
            ps = new(Word(info, 8), Half(info, 12), Half(info, 14), Half(info, 16),
                info[19] != 0, info[20] != 0, info[21] != 0);

        var parameters = new WaWCgParameter[count];
        for (int i = 0; i < parameters.Length; i++)
        {
            var row = data.Slice((int)table + i * stride, stride);
            if (!ReadString(data, Word(row, 16), out string? name) ||
                !ReadString(data, Word(row, 28), out string? semantic))
                return null;
            Vector4? initial = null;
            uint defaults = Word(row, 20), embedded = Word(row, 24);
            if (defaults != 0)
            {
                if (defaults < 32 || defaults + 16L > data.Length)
                    return null;
                var values = data[(int)defaults..];
                initial = new(Float(values, 0), Float(values, 4), Float(values, 8), Float(values, 12));
            }
            uint[] offsets = [];
            if (embedded != 0)
            {
                if (embedded < 32 || embedded + 4L > data.Length)
                    return null;
                uint n = Word(data, (int)embedded);
                if (n > size / 4 || embedded + 4L + n * 4L > data.Length)
                    return null;
                offsets = new uint[n];
                for (int j = 0; j < offsets.Length; j++)
                {
                    offsets[j] = Word(data, (int)embedded + 4 + j * 4);
                    if (offsets[j] >= size)
                        return null;
                }
            }
            parameters[i] = new(name, semantic, Word(row, 0), Word(row, 4), Word(row, 8), (int)Word(row, 12),
                Word(row, 32), (int)Word(row, 36), Word(row, 40) != 0, Word(row, 44) != 0, initial,
                Array.AsReadOnly(offsets));
        }
        return new(stage, Word(info, 0), vertex ? Word(info, 8) : info[18], Word(info, vertex ? 12 : 4),
            start + (int)code, (int)size, vs, ps, Array.AsReadOnly(parameters));
    }

    public string? ParameterName(WaWShaderArgument argument)
    {
        if (argument.Stage != Stage)
            return null;
        // PS3 fragment constants select a parameter row, including constants embedded
        // in the instructions. Their Cg register index can be -1 or entirely different.
        if (argument.Type is 5 or 6 or 7)
            return argument.Destination < Parameters.Count &&
                Parameters[argument.Destination] is { Resource: 0x882 or 0xCB8 } parameter ? parameter.Name : null;
        return Parameters.FirstOrDefault(p => p.Referenced && !string.IsNullOrEmpty(p.Name) &&
            (Stage == WaWShaderStage.Pixel ? argument.Destination < 16 && p.Resource == 0x800 + argument.Destination :
                p.Resource == 0x882 && p.ResourceIndex == argument.Destination))?.Name;
    }

    private static bool ReadString(ReadOnlySpan<byte> data, uint offset, out string? text)
    {
        text = null;
        if (offset == 0) return true;
        if (offset < 32 || offset >= data.Length) return false;
        var tail = data[(int)offset..];
        int end = tail[..Math.Min(16384, tail.Length)].IndexOf((byte)0);
        if (end < 0) return false;
        text = Encoding.Latin1.GetString(tail[..end]);
        return true;
    }

    private static uint Word(ReadOnlySpan<byte> data, int i) => BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
    private static ushort Half(ReadOnlySpan<byte> data, int i) => BinaryPrimitives.ReadUInt16BigEndian(data[i..]);
    private static float Float(ReadOnlySpan<byte> data, int i) => BinaryPrimitives.ReadSingleBigEndian(data[i..]);
}
