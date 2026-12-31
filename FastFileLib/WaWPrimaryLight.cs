using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWPrimaryLight(int Index, byte Type, Vector3 Color, Vector3 Direction, Vector3 Origin,
    float Radius, float OuterCosine, float InnerCosine, uint DefinitionNamePointer, string? DefinitionName)
{
    internal bool LittleEndian { get; init; }

    internal static WaWPrimaryLight Read(ReadOnlySpan<byte> record, int offset, int index, string? name, bool pc)
    {
        var light = new WaWPrimaryLight(index, record[0], default, default, default, 0, 0, 0,
            Word(record[0x44..], pc), name)
        {
            RecordOffset = offset, LittleEndian = pc, CanUseShadowMap = record[1] != 0,
            Exponent = record[2], Priority = (sbyte)record[3],
            CullDistance = pc ? BinaryPrimitives.ReadInt16LittleEndian(record[4..])
                : BinaryPrimitives.ReadInt16BigEndian(record[4..]),
            RotationLimit = Single(record[0x3C..], pc), TranslationLimit = Single(record[0x40..], pc)
        };
        return WaWPrimaryLightEditor.ReadPatch(record, light);
    }

    private static uint Word(ReadOnlySpan<byte> bytes, bool pc) => pc
        ? BinaryPrimitives.ReadUInt32LittleEndian(bytes)
        : BinaryPrimitives.ReadUInt32BigEndian(bytes);
    internal static float Single(ReadOnlySpan<byte> bytes, bool pc) => BitConverter.UInt32BitsToSingle(Word(bytes, pc));

    public int RecordOffset { get; init; } = -1;
    public bool InferredDefinitionName { get; init; }
    public bool CanUseShadowMap { get; init; }
    public byte Exponent { get; init; }
    public sbyte Priority { get; init; }
    public short CullDistance { get; init; }
    public float ExpandedCosine { get; init; }
    public float RotationLimit { get; init; }
    public float TranslationLimit { get; init; }
    public bool HasPosition => Type is 2 or 3 && float.IsFinite(Radius) && Radius > 0 &&
        float.IsFinite(Origin.X) && float.IsFinite(Origin.Y) && float.IsFinite(Origin.Z);
}

public readonly record struct WaWLightDefinition(uint AttenuationPointer, string? AttenuationName, WaWModelImage? AttenuationImage,
    byte SamplerState, int LightmapLookupStart);

public readonly record struct WaWGridBounds(int MinX, int MinY, int MaxX, int MaxY);
public readonly record struct WaWWaterCell(short Height, sbyte FloorOffset, byte ShoreDistance, uint Color);
public readonly record struct WaWBurnableCell(int X, int Y, uint SamplesPointer, ReadOnlyMemory<byte> Samples);
public sealed record WaWCommonWorld(bool InUse, uint LightCount,
    WaWGridBounds WaterBounds, uint WaterCount, IReadOnlyList<WaWWaterCell> Water,
    WaWGridBounds BurnableBounds, uint BurnableCount, IReadOnlyList<WaWBurnableCell> Burnable);
