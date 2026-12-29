using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

public sealed record WaWEffect(int LoopingCount, int OneShotCount, int EmissionCount,
    IReadOnlyList<WaWEffectElement> Elements)
{
    public Platform NativePlatform { get; init; } = Platform.PS3;
    public uint Flags { get; init; }
    public uint TotalSize { get; init; }
    public int LoopingLife { get; init; }
    public byte Priority { get; init; }
}

public readonly record struct WaWEffectRange(float Base, float Amplitude);
public readonly record struct WaWEffectAxes(WaWEffectRange X, WaWEffectRange Y, WaWEffectRange Z);
public readonly record struct WaWEffectAtlas(byte Behavior, byte Index, byte Fps, byte LoopCount,
    byte ColumnBits, byte RowBits, ushort EntryCount);

public readonly record struct WaWEffectVelocity(Vector3 Velocity, Vector3 VelocityVariation,
    Vector3 Displacement, Vector3 DisplacementVariation)
{
    internal static WaWEffectVelocity Read(ReadOnlySpan<byte> data, bool pc)
    {
        var fields = new WaWNativeFields(data, pc);
        return new(fields.Vector(0), fields.Vector(12), fields.Vector(24), fields.Vector(36));
    }
}

public readonly record struct WaWEffectAppearance(uint Rgba, float RotationDelta, float RotationTotal,
    Vector2 Size, float Scale)
{
    public Vector4 Color => new Vector4(Rgba >> 24, (Rgba >> 16) & 255, (Rgba >> 8) & 255, Rgba & 255) / 255f;
    internal static WaWEffectAppearance Read(ReadOnlySpan<byte> data, bool pc)
    {
        // Color is a byte array in RGBA order even when the adjacent floats are little-endian.
        var fields = new WaWNativeFields(data, pc);
        return new(BinaryPrimitives.ReadUInt32BigEndian(data), fields.Single(4), fields.Single(8),
            new(fields.Single(12), fields.Single(16)), fields.Single(20));
    }
}

public readonly record struct WaWTrailVertex(Vector2 Position, Vector2 Normal, float TexCoord);
public sealed record WaWEffectTrail(int Offset, int ScrollMilliseconds, int RepeatDistance, int SplitDistance,
    int VertexOffset, int VertexCount, int IndexOffset, int IndexCount)
{
    internal bool LittleEndian { get; init; }
    internal const int VertexStride = 0x14;
    public WaWTrailVertex ReadVertex(ReadOnlySpan<byte> zone, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, VertexCount);
        var data = zone.Slice(VertexOffset + index * VertexStride, VertexStride);
        var fields = new WaWNativeFields(data, LittleEndian);
        return new(new(fields.Single(0), fields.Single(4)), new(fields.Single(8), fields.Single(12)), fields.Single(16));
    }

    public ushort ReadIndex(ReadOnlySpan<byte> zone, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, IndexCount);
        var field = zone[(IndexOffset + index * 2)..];
        return LittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(field) : BinaryPrimitives.ReadUInt16BigEndian(field);
    }
}

public enum WaWEffectElementGroup { Looping, OneShot, Emission }

public readonly record struct WaWEffectTimeRange(int Base, int Amplitude)
{
    public long End => (long)Base + Amplitude;
}

public sealed record WaWEffectElement(int Index, int Offset, WaWEffectElementGroup Group, byte Type,
    byte VisualCount, uint Flags, WaWEffectTimeRange Delay, WaWEffectTimeRange Lifetime,
    int? LoopInterval, int? RepeatCount, IReadOnlyList<WaWEffectReference> References)
{
    internal bool LittleEndian { get; init; }
    public int VisualSlotCount { get; init; }
    public int VelocityOffset { get; init; } = -1;
    public int AppearanceOffset { get; init; } = -1;
    public int SpawnCount { get; init; }
    public int SpawnVariation { get; init; }
    public WaWEffectRange SpawnRange { get; init; }
    public WaWEffectRange FadeIn { get; init; }
    public WaWEffectRange FadeOut { get; init; }
    public float CullRadius { get; init; }
    public WaWEffectAxes Origin { get; init; }
    public WaWEffectRange OffsetRadius { get; init; }
    public WaWEffectRange OffsetHeight { get; init; }
    public WaWEffectAxes Angles { get; init; }
    public WaWEffectAxes AngularVelocity { get; init; }
    public WaWEffectRange InitialRotation { get; init; }
    public WaWEffectRange Gravity { get; init; }
    public WaWEffectRange Reflection { get; init; }
    public WaWEffectAtlas Atlas { get; init; }
    public float WindInfluence { get; init; }
    public Vector3 CollisionMin { get; init; }
    public Vector3 CollisionMax { get; init; }
    public WaWEffectRange EmissionDistance { get; init; }
    public WaWEffectRange EmissionVariance { get; init; }
    public WaWEffectTrail? Trail { get; init; }
    public byte SortOrder { get; init; }
    public byte LightingFraction { get; init; }
    public byte UseItemClip { get; init; }

    internal const int VelocityStride = 0x60, AppearanceStride = 0x30;
    public int VelocityCount { get; init; }
    public int AppearanceCount { get; init; }
    // The curve editor previews only the two sample tables. Texture and trail offsets still refer to the zone.
    internal byte[]? PreviewSamples { get; init; }

    public (WaWEffectVelocity Local, WaWEffectVelocity World) ReadVelocity(ReadOnlySpan<byte> zone, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, VelocityCount);
        if (PreviewSamples != null) zone = PreviewSamples;
        var data = zone.Slice((PreviewSamples == null ? VelocityOffset : 0) + index * VelocityStride, VelocityStride);
        return (WaWEffectVelocity.Read(data, LittleEndian), WaWEffectVelocity.Read(data[0x30..], LittleEndian));
    }

    public (WaWEffectAppearance Base, WaWEffectAppearance Variation) ReadAppearance(ReadOnlySpan<byte> zone, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, AppearanceCount);
        if (PreviewSamples != null) zone = PreviewSamples;
        int start = PreviewSamples == null ? AppearanceOffset : VelocityCount * VelocityStride;
        var data = zone.Slice(start + index * AppearanceStride, AppearanceStride);
        return (WaWEffectAppearance.Read(data, LittleEndian), WaWEffectAppearance.Read(data[0x18..], LittleEndian));
    }
}

public enum WaWEffectReferenceKind { Material, Model, SoundAlias, Effect }

public readonly record struct WaWEffectReference(string Slot, int Offset, WaWEffectReferenceKind Kind,
    uint Pointer, string? Name)
{
    internal uint NamePointer { get; init; }
    public WaWModelMaterial? Material { get; init; }
    public WaWModel? Model { get; init; }
}
