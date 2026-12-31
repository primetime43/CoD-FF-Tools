// =============================================================================
// IW4 (MW2 PS3) zone reader — ported from Jacob Schroeder's FastFile
//   https://github.com/jacob-schroeder/FastFile
// Ports: FastFile.Models/Assets/Effects/FxEffectDef.cs and
//        FastFile.Logic/Assets/Readers/FxReader.cs. Self-contained given the ported
//        MaterialReader / XModelReader (a weapon's flash effects are inline Fx).
// =============================================================================

namespace FastFileLib.Iw4;

public class FxEffectDef : BaseAsset
{
    public FxEffectDef() : base(XAssetType.Fx) { }
    public ZonePointer<string>? NamePtr { get; set; }
    public string Name => NamePtr is { IsResolved: true } ? NamePtr.Result ?? string.Empty : string.Empty;
    public int Flags, TotalSize, MsecLoopingLife, ElemDefCountLooping, ElemDefCountOneShot, ElemDefCountEmission;
    public ZonePointer<FxElemDef[]>? ElemDefs { get; set; }
    public override string? GetDisplayName => Name;
}

public sealed class FxIntRange { public int Base, Amplitude; }
public sealed class FxSpawnDef { public int LoopingIntervalMsec, Count; }
public sealed class FxFloatRange { public float Base, Amplitude; }
public sealed class FxElemAtlas { public byte Behavior, Index, Fps, LoopCount, ColIndexBits, RowIndexBits; public short EntryCount; }
public sealed class FxElemVec3Range { public Vec3 Base, Amplitude; }
public sealed class FxElemVelStateInFrame { public FxElemVec3Range? Velocity, TotalDelta; }
public sealed class FxElemVelStateSample { public FxElemVelStateInFrame? Local, World; }
public sealed class FxElemColor { public byte R, G, B, A; }
public sealed class FxElemVisualState { public FxElemColor? Color; public float RotationDelta, RotationTotal, Size0, Size1, Scale; }
public sealed class FxElemVisStateSample { public FxElemVisualState? Base, Amplitude; }
public sealed class FxUnknownVisual { }

public sealed class FxEffectDefRef
{
    public ZonePointer<FxEffectDef>? Handle { get; set; }
    public ZonePointer<string>? Name { get; set; }
}

public sealed class FxElemVisual
{
    public ZonePointer<Material>? Material { get; set; }
    public ZonePointer<XModel>? Model { get; set; }
    public FxEffectDefRef? EffectDef { get; set; }
    public ZonePointer<string>? SoundName { get; set; }
    public ZonePointer<FxUnknownVisual>? Anonymous { get; set; }
    public ZonePointer<Material>? DecalMaterial0 { get; set; }
    public ZonePointer<Material>? DecalMaterial1 { get; set; }
}

public sealed class FxTrailVertex { public float Pos0, Pos1, Normal0, Normal1, TexCoord; public int AlignmentPadding; }

public sealed class FxTrailDef
{
    public int ScrollTimeMsec, RepeatDist;
    public float InvSplitDist, InvSplitArcDist, InvSplitTime;
    public int VertCount;
    public ZonePointer<FxTrailVertex[]>? Verts { get; set; }
    public int IndCount;
    public ZonePointer<ushort[]>? Inds { get; set; }
}

public sealed class FxSparkFountainDef
{
    public float Gravity, BounceFrac, BounceRand, SparkSpacing, SparkLength;
    public int SparkCount;
    public float LoopTime, VelMin, VelMax, VelConeFrac, RestSpeed, BoostTime, BoostFactor;
}

public sealed class FxElemExtendedDef { public FxTrailDef? TrailDef; public FxSparkFountainDef? SparkFountainDef; public byte UnknownDef; }

public sealed class FxElemDef
{
    public int Flags;
    public FxSpawnDef? Spawn;
    public FxFloatRange? SpawnRange, FadeInRange, FadeOutRange;
    public float SpawnFrustumCullRadius;
    public FxIntRange? SpawnDelayMsec, LifeSpanMsec;
    public FxFloatRange[] SpawnOrigin { get; set; } = new FxFloatRange[3];
    public FxFloatRange? SpawnOffsetRadius, SpawnOffsetHeight;
    public FxFloatRange[] SpawnAngles { get; set; } = new FxFloatRange[3];
    public FxFloatRange[] AngularVelocity { get; set; } = new FxFloatRange[3];
    public FxFloatRange? InitialRotation, Gravity, ReflectionFactor;
    public FxElemAtlas? Atlas;
    internal int VisualField;
    public byte ElemType, VisualCount, VelIntervalCount, VisStateIntervalCount;
    public ZonePointer<FxElemVelStateSample[]>? VelSamples { get; set; }
    public ZonePointer<FxElemVisStateSample[]>? VisSamples { get; set; }
    public ZonePointer<FxElemVisual[]>? Visuals { get; set; }
    public Bounds? CollBounds { get; set; }
    public ZonePointer<FxEffectDefRef>? EffectOnImpact { get; set; }
    public ZonePointer<FxEffectDefRef>? EffectOnDeath { get; set; }
    public ZonePointer<FxEffectDefRef>? EffectEmitted { get; set; }
    public FxFloatRange? EmitDist, EmitDistVariance;
    public ZonePointer<FxElemExtendedDef>? Extended { get; set; }
    public byte SortOrder, LightingFrac, UseItemClip, FadeInfo;
}

internal static class FxReader
{
    internal const int FxElemDefSize = 0xFC;
    private const int FxElemVelStateSampleSize = 96;
    private const int FxElemVisStateSampleSize = 48;
    private const int FxTrailVertexSize = 24;
    private const int FxSparkFountainDefSize = 52;

    public static FxEffectDef Read(ref ZoneReadContext context)
    {
        var asset = new FxEffectDef
        {
            Offset = context.Position,
            NamePtr = context.ReadPointer<string>(),
            Flags = context.ReadInt32(),
            TotalSize = context.ReadInt32(),
            MsecLoopingLife = context.ReadInt32(),
            ElemDefCountLooping = context.ReadInt32(),
            ElemDefCountOneShot = context.ReadInt32(),
            ElemDefCountEmission = context.ReadInt32(),
        };

        int elemDefCount = checked(asset.ElemDefCountLooping + asset.ElemDefCountOneShot + asset.ElemDefCountEmission);
        if (asset.ElemDefCountLooping < 0 || asset.ElemDefCountOneShot < 0 || asset.ElemDefCountEmission < 0 ||
            elemDefCount > (context.Span.Length - context.Position) / FxElemDefSize)
            throw new InvalidDataException($"Invalid FX element counts at 0x{asset.Offset:X}.");
        asset.ElemDefs = context.ReadPointer<FxElemDef[]>();
        if (elemDefCount > 0 && asset.ElemDefs.Kind == PointerKind.Null)
            throw new InvalidDataException($"Missing FX element array at 0x{asset.Offset:X}.");
        context.ResolveInlinePointer(asset.ElemDefs, (ref ZoneReadContext pc, ZonePointer<FxElemDef[]> p) =>
            p.SetResult(pc.ReadPointerValue(p, (ref ZoneReadContext v) => ReadFxElemDefs(ref v, elemDefCount))));

        GenericReader.ResolveStringPointerNow(ref context, asset.NamePtr);
        return asset;
    }

    public static ZonePointer<FxEffectDef> ReadFxPointer(ref ZoneReadContext context)
    {
        var pointer = context.ReadAssetAlias<FxEffectDef>();
        context.ResolveInlinePointer(pointer, ReadFxPointerValue);
        return pointer;
    }

    private static void ReadFxPointerValue(ref ZoneReadContext context, ZonePointer<FxEffectDef> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, Read));

    private static FxElemDef[] ReadFxElemDefs(ref ZoneReadContext context, int count)
    {
        if (count <= 0) return Array.Empty<FxElemDef>();
        var values = new FxElemDef[count];
        for (var i = 0; i < values.Length; i++)
            values[i] = ReadFxElemDef(ref context);
        foreach (var value in values)
            ResolveFxElemDefPointers(ref context, value);
        return values;
    }

    private static FxElemDef ReadFxElemDef(ref ZoneReadContext context)
    {
        var start = context.Position;
        var elem = new FxElemDef
        {
            Flags = context.ReadInt32(),
            Spawn = ReadFxSpawnDef(ref context),
            SpawnRange = ReadFxFloatRange(ref context),
            FadeInRange = ReadFxFloatRange(ref context),
            FadeOutRange = ReadFxFloatRange(ref context),
            SpawnFrustumCullRadius = context.ReadFloat(),
            SpawnDelayMsec = ReadFxIntRange(ref context),
            LifeSpanMsec = ReadFxIntRange(ref context),
        };

        for (var i = 0; i < elem.SpawnOrigin.Length; i++) elem.SpawnOrigin[i] = ReadFxFloatRange(ref context);
        elem.SpawnOffsetRadius = ReadFxFloatRange(ref context);
        elem.SpawnOffsetHeight = ReadFxFloatRange(ref context);
        for (var i = 0; i < elem.SpawnAngles.Length; i++) elem.SpawnAngles[i] = ReadFxFloatRange(ref context);
        for (var i = 0; i < elem.AngularVelocity.Length; i++) elem.AngularVelocity[i] = ReadFxFloatRange(ref context);
        elem.InitialRotation = ReadFxFloatRange(ref context);
        elem.Gravity = ReadFxFloatRange(ref context);
        elem.ReflectionFactor = ReadFxFloatRange(ref context);
        elem.Atlas = ReadFxElemAtlas(ref context);
        elem.ElemType = context.ReadByte();
        elem.VisualCount = context.ReadByte();
        elem.VelIntervalCount = context.ReadByte();
        elem.VisStateIntervalCount = context.ReadByte();
        elem.VelSamples = context.ReadPointer<FxElemVelStateSample[]>();
        elem.VisSamples = context.ReadPointer<FxElemVisStateSample[]>();
        elem.VisualField = context.Position;
        elem.Visuals = context.ReadPointer<FxElemVisual[]>();
        elem.CollBounds = ReadBounds(ref context);
        elem.EffectOnImpact = context.ReadPointer<FxEffectDefRef>();
        elem.EffectOnDeath = context.ReadPointer<FxEffectDefRef>();
        elem.EffectEmitted = context.ReadPointer<FxEffectDefRef>();
        elem.EmitDist = ReadFxFloatRange(ref context);
        elem.EmitDistVariance = ReadFxFloatRange(ref context);
        elem.Extended = context.ReadPointer<FxElemExtendedDef>();
        elem.SortOrder = context.ReadByte();
        elem.LightingFrac = context.ReadByte();
        elem.UseItemClip = context.ReadByte();
        elem.FadeInfo = context.ReadByte();

        var bytesRead = context.Position - start;
        if (bytesRead != FxElemDefSize)
            throw new InvalidDataException($"FxElemDef read {bytesRead:N0} bytes; expected {FxElemDefSize:N0}.");
        return elem;
    }

    private static void ResolveFxElemDefPointers(ref ZoneReadContext context, FxElemDef elem)
    {
        ResolveVelSamples(ref context, elem.VelSamples!, elem.VelIntervalCount + 1);
        ResolveVisSamples(ref context, elem.VisSamples!, elem.VisStateIntervalCount + 1);
        var visuals = context.ChildContext();
        ResolveVisuals(ref visuals, elem);
        visuals.ResolveQueued();
        context.Position = visuals.Position;
        ResolveEffectDefRefPointer(ref context, elem.EffectOnImpact!);
        ResolveEffectDefRefPointer(ref context, elem.EffectOnDeath!);
        ResolveEffectDefRefPointer(ref context, elem.EffectEmitted!);
        ResolveExtended(ref context, elem);
    }

    private static void ResolveVisuals(ref ZoneReadContext context, FxElemDef elem)
    {
        // A single visual occupies the union itself. Decals always point to material pairs.
        if (elem.VisualCount == 1 && elem.ElemType != 0xB)
        {
            elem.Visuals!.SetResult([ReadFxElemVisual(ref context, elem.ElemType, elem.Visuals.Raw, elem.VisualField)]);
            return;
        }
        if (elem.Visuals!.Kind != PointerKind.Inline) { elem.Visuals.SetResult(default); return; }

        context.ResolveInlinePointerNow(elem.Visuals, (ref ZoneReadContext pc, ZonePointer<FxElemVisual[]> pointer) =>
            pointer.SetResult(pc.ReadPointerValue(pointer, (ref ZoneReadContext v) =>
            {
                int visualCount = elem.VisualCount;
                var visuals = new FxElemVisual[visualCount];
                if (elem.ElemType == 0xB)
                {
                    for (var i = 0; i < visuals.Length; i++)
                        visuals[i] = new FxElemVisual
                        {
                            DecalMaterial0 = MaterialReader.ReadMaterialPointer(ref v),
                            DecalMaterial1 = MaterialReader.ReadMaterialPointer(ref v),
                        };
                    return visuals;
                }
                for (var i = 0; i < visuals.Length; i++)
                    visuals[i] = ReadFxElemVisual(ref v, elem.ElemType, v.ReadInt32(), v.Position - 4);
                return visuals;
            })));
    }

    private static FxElemVisual ReadFxElemVisual(ref ZoneReadContext context, byte elemType, int raw, int field)
    {
        var visual = new FxElemVisual();
        switch (elemType)
        {
            case 0x7:
                visual.Model = new(raw);
                context.Blocks?.Allocations.BindAlias(visual.Model);
                context.Blocks?.LargeWalk?.Track(field, visual.Model, "Effect model");
                context.Blocks?.LargeWalk?.Alias(field, visual.Model);
                context.ResolveInlinePointer(visual.Model, (ref ZoneReadContext c, ZonePointer<XModel> p) =>
                    p.SetResult(XModelReader.Read(ref c)));
                break;
            case 0x8:
            case 0x9:
                visual.Anonymous = new(raw);
                visual.Anonymous.SetResult(default);
                break;
            case 0xA:
                visual.SoundName = new(raw);
                context.Blocks?.LargeWalk?.Direct(field, visual.SoundName);
                context.ResolveInlinePointer(visual.SoundName, GenericReader.ReadStringPointerValue);
                break;
            case 0xC:
                visual.EffectDef = new() { Name = new(raw), Handle = new(raw) };
                context.Blocks?.LargeWalk?.Direct(field, visual.EffectDef.Name);
                context.ResolveInlinePointer(visual.EffectDef.Name, GenericReader.ReadStringPointerValue);
                break;
            default:
                visual.Material = new(raw);
                context.Blocks?.Allocations.BindAlias(visual.Material);
                context.Blocks?.LargeWalk?.Track(field, visual.Material, "Effect material");
                context.Blocks?.LargeWalk?.Alias(field, visual.Material);
                context.ResolveInlinePointer(visual.Material, (ref ZoneReadContext c, ZonePointer<Material> p) =>
                    p.SetResult(MaterialReader.Read(ref c)));
                break;
        }
        return visual;
    }

    private static void ResolveEffectDefRefPointer(ref ZoneReadContext context, ZonePointer<FxEffectDefRef> pointer)
    {
        if (pointer.Kind != PointerKind.Inline) { pointer.SetResult(default); return; }
        context.ResolveInlinePointerNow(pointer, (ref ZoneReadContext pc, ZonePointer<FxEffectDefRef> p) =>
        {
            var name = new ZonePointer<string>(p.Raw);
            GenericReader.ResolveStringPointerNow(ref pc, name);
            p.SetResult(new FxEffectDefRef { Name = name });
        });
    }

    private static void ResolveExtended(ref ZoneReadContext context, FxElemDef elem)
    {
        if (elem.Extended!.Kind != PointerKind.Inline) { elem.Extended.SetResult(default); return; }
        context.ResolveInlinePointerNow(elem.Extended, (ref ZoneReadContext pc, ZonePointer<FxElemExtendedDef> pointer) =>
            pointer.SetResult(pc.ReadPointerValue(pointer, (ref ZoneReadContext v) => ReadExtendedDef(ref v, elem.ElemType))));
    }

    private static FxElemExtendedDef ReadExtendedDef(ref ZoneReadContext context, byte elemType) => elemType switch
    {
        0x3 => new FxElemExtendedDef { TrailDef = ReadTrailDef(ref context) },
        0x6 => new FxElemExtendedDef { SparkFountainDef = ReadSparkFountainDef(ref context) },
        _ => new FxElemExtendedDef { UnknownDef = context.ReadByte() },
    };

    private static FxTrailDef ReadTrailDef(ref ZoneReadContext context)
    {
        var trail = new FxTrailDef
        {
            ScrollTimeMsec = context.ReadInt32(),
            RepeatDist = context.ReadInt32(),
            InvSplitDist = context.ReadFloat(),
            InvSplitArcDist = context.ReadFloat(),
            InvSplitTime = context.ReadFloat(),
            VertCount = context.ReadInt32(),
        };
        trail.Verts = context.ReadPointer<FxTrailVertex[]>();
        trail.IndCount = context.ReadInt32();
        trail.Inds = context.ReadPointer<ushort[]>();
        if (trail.VertCount < 0 || trail.IndCount < 0 ||
            trail.Verts.Kind == PointerKind.Inline && trail.VertCount > (context.Span.Length - context.Position) / FxTrailVertexSize ||
            trail.Inds.Kind == PointerKind.Inline && trail.IndCount > (context.Span.Length - context.Position) / 2)
            throw new InvalidDataException($"Invalid FX trail counts at 0x{context.Position:X}.");
        ResolveTrailVertices(ref context, trail.Verts, trail.VertCount);
        ResolveInlineUShorts(ref context, trail.Inds, trail.IndCount);
        return trail;
    }

    private static FxSparkFountainDef ReadSparkFountainDef(ref ZoneReadContext context)
    {
        var start = context.Position;
        var spark = new FxSparkFountainDef
        {
            Gravity = context.ReadFloat(), BounceFrac = context.ReadFloat(), BounceRand = context.ReadFloat(),
            SparkSpacing = context.ReadFloat(), SparkLength = context.ReadFloat(), SparkCount = context.ReadInt32(),
            LoopTime = context.ReadFloat(), VelMin = context.ReadFloat(), VelMax = context.ReadFloat(),
            VelConeFrac = context.ReadFloat(), RestSpeed = context.ReadFloat(), BoostTime = context.ReadFloat(),
            BoostFactor = context.ReadFloat(),
        };
        var bytesRead = context.Position - start;
        if (bytesRead != FxSparkFountainDefSize)
            throw new InvalidDataException($"FxSparkFountainDef read {bytesRead:N0} bytes; expected {FxSparkFountainDefSize:N0}.");
        return spark;
    }

    private static void ResolveVelSamples(ref ZoneReadContext context, ZonePointer<FxElemVelStateSample[]> pointer, int count)
    {
        if (count <= 0 || pointer.Kind != PointerKind.Inline) { pointer.SetResult(Array.Empty<FxElemVelStateSample>()); return; }
        context.ResolveInlinePointerNow(pointer, (ref ZoneReadContext pc, ZonePointer<FxElemVelStateSample[]> p) =>
            p.SetResult(pc.ReadPointerValue(p, (ref ZoneReadContext v) =>
            {
                var a = new FxElemVelStateSample[count];
                for (var i = 0; i < a.Length; i++) a[i] = ReadVelStateSample(ref v);
                return a;
            })));
    }

    private static void ResolveVisSamples(ref ZoneReadContext context, ZonePointer<FxElemVisStateSample[]> pointer, int count)
    {
        if (count <= 0 || pointer.Kind != PointerKind.Inline) { pointer.SetResult(Array.Empty<FxElemVisStateSample>()); return; }
        context.ResolveInlinePointerNow(pointer, (ref ZoneReadContext pc, ZonePointer<FxElemVisStateSample[]> p) =>
            p.SetResult(pc.ReadPointerValue(p, (ref ZoneReadContext v) =>
            {
                var a = new FxElemVisStateSample[count];
                for (var i = 0; i < a.Length; i++) a[i] = ReadVisStateSample(ref v);
                return a;
            })));
    }

    private static void ResolveTrailVertices(ref ZoneReadContext context, ZonePointer<FxTrailVertex[]> pointer, int count)
    {
        if (count <= 0 || pointer.Kind != PointerKind.Inline) { pointer.SetResult(Array.Empty<FxTrailVertex>()); return; }
        context.ResolveInlinePointerNow(pointer, (ref ZoneReadContext pc, ZonePointer<FxTrailVertex[]> p) =>
            p.SetResult(pc.ReadPointerValue(p, (ref ZoneReadContext v) =>
            {
                var a = new FxTrailVertex[count];
                for (var i = 0; i < a.Length; i++) a[i] = ReadTrailVertex(ref v);
                return a;
            })));
    }

    private static void ResolveInlineUShorts(ref ZoneReadContext context, ZonePointer<ushort[]> pointer, int count)
    {
        if (count <= 0 || pointer.Kind != PointerKind.Inline) { pointer.SetResult(Array.Empty<ushort>()); return; }
        context.ResolveInlinePointerNow(pointer, (ref ZoneReadContext pc, ZonePointer<ushort[]> p) =>
            p.SetResult(pc.ReadPointerValue(p, (ref ZoneReadContext v) =>
            {
                var a = new ushort[count];
                for (var i = 0; i < a.Length; i++) a[i] = v.ReadUInt16();
                return a;
            })));
    }

    private static FxSpawnDef ReadFxSpawnDef(ref ZoneReadContext context)
        => new() { LoopingIntervalMsec = context.ReadInt32(), Count = context.ReadInt32() };
    private static FxIntRange ReadFxIntRange(ref ZoneReadContext context)
        => new() { Base = context.ReadInt32(), Amplitude = context.ReadInt32() };
    private static FxFloatRange ReadFxFloatRange(ref ZoneReadContext context)
        => new() { Base = context.ReadFloat(), Amplitude = context.ReadFloat() };

    private static FxElemAtlas ReadFxElemAtlas(ref ZoneReadContext context)
        => new()
        {
            Behavior = context.ReadByte(), Index = context.ReadByte(), Fps = context.ReadByte(),
            LoopCount = context.ReadByte(), ColIndexBits = context.ReadByte(), RowIndexBits = context.ReadByte(),
            EntryCount = unchecked((short)context.ReadUInt16()),
        };

    private static FxElemVelStateSample ReadVelStateSample(ref ZoneReadContext context)
    {
        var start = context.Position;
        var value = new FxElemVelStateSample { Local = ReadVelStateInFrame(ref context), World = ReadVelStateInFrame(ref context) };
        var bytesRead = context.Position - start;
        if (bytesRead != FxElemVelStateSampleSize)
            throw new InvalidDataException($"FxElemVelStateSample read {bytesRead:N0} bytes; expected {FxElemVelStateSampleSize:N0}.");
        return value;
    }

    private static FxElemVelStateInFrame ReadVelStateInFrame(ref ZoneReadContext context)
        => new() { Velocity = ReadVec3Range(ref context), TotalDelta = ReadVec3Range(ref context) };

    private static FxElemVec3Range ReadVec3Range(ref ZoneReadContext context)
        => new() { Base = ReadVec3(ref context), Amplitude = ReadVec3(ref context) };

    private static FxElemVisStateSample ReadVisStateSample(ref ZoneReadContext context)
    {
        var start = context.Position;
        var value = new FxElemVisStateSample { Base = ReadVisualState(ref context), Amplitude = ReadVisualState(ref context) };
        var bytesRead = context.Position - start;
        if (bytesRead != FxElemVisStateSampleSize)
            throw new InvalidDataException($"FxElemVisStateSample read {bytesRead:N0} bytes; expected {FxElemVisStateSampleSize:N0}.");
        return value;
    }

    private static FxElemVisualState ReadVisualState(ref ZoneReadContext context)
        => new()
        {
            Color = new FxElemColor { R = context.ReadByte(), G = context.ReadByte(), B = context.ReadByte(), A = context.ReadByte() },
            RotationDelta = context.ReadFloat(), RotationTotal = context.ReadFloat(),
            Size0 = context.ReadFloat(), Size1 = context.ReadFloat(), Scale = context.ReadFloat(),
        };

    private static FxTrailVertex ReadTrailVertex(ref ZoneReadContext context)
    {
        var start = context.Position;
        var value = new FxTrailVertex
        {
            Pos0 = context.ReadFloat(), Pos1 = context.ReadFloat(), Normal0 = context.ReadFloat(),
            Normal1 = context.ReadFloat(), TexCoord = context.ReadFloat(), AlignmentPadding = context.ReadInt32(),
        };
        var bytesRead = context.Position - start;
        if (bytesRead != FxTrailVertexSize)
            throw new InvalidDataException($"FxTrailVertex read {bytesRead:N0} bytes; expected {FxTrailVertexSize:N0}.");
        return value;
    }

    private static Bounds ReadBounds(ref ZoneReadContext context)
        => new() { MidPoint = ReadVec3(ref context), HalfSize = ReadVec3(ref context) };

    private static Vec3 ReadVec3(ref ZoneReadContext context)
        => new() { X = context.ReadFloat(), Y = context.ReadFloat(), Z = context.ReadFloat() };
}
