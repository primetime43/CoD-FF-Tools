using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace FastFileLib;

/// <summary>File ranges for a WaW model surface, including platform-specific draw streams when present.</summary>
public readonly record struct WaWModelSurface(int VertexCount, int TriangleCount, int PositionOffset, int IndexOffset,
    int SecondaryVertexOffset)
{
    internal bool LittleEndian { get; init; }
    internal WaWWiiDraw? WiiDraw { get; init; }
    public bool HasMeshData => WiiDraw?.HasArrays ??
        (VertexCount > 0 && TriangleCount > 0 && PositionOffset >= 0 && IndexOffset >= 0);
    public int? DisplayListOffset => WiiDraw?.Offset;
    public int DisplayTriangleCount => WiiDraw?.TriangleCount ?? TriangleCount;
    internal bool Interleaved { get; init; }
    internal int VertexStride => Interleaved ? 32 : 16;
    private bool HasAttributes(ReadOnlySpan<byte> zone) => Interleaved
        ? WaWModel.Contains(zone, PositionOffset, VertexCount, 32) && SecondaryVertexOffset == PositionOffset + 16
        : WaWModel.Contains(zone, SecondaryVertexOffset, VertexCount, 16);
    internal WaWModelSkin? Skin { get; init; }
    public byte TileMode { get; init; }
    public byte Flags { get; init; }
    public ushort Word06 { get; init; }
    public IReadOnlyList<WaWRigidGroup> RigidGroups { get; init; } = [];

    public bool TryReadVertex(ReadOnlySpan<byte> zone, int index, out WaWModelVertex vertex)
    {
        vertex = default;
        if ((uint)index >= (uint)VertexCount || !WaWModel.Contains(zone, PositionOffset, VertexCount, VertexStride) ||
            !HasAttributes(zone))
            return false;
        var pos = zone[(PositionOffset + VertexStride * index)..];
        var attributes = zone[(SecondaryVertexOffset + VertexStride * index)..];
        if (LittleEndian)
        {
            var point = new Vector3(ReadFloat(pos), ReadFloat(pos[4..]), ReadFloat(pos[8..]));
            var uv = ReadUv(attributes);
            if (!float.IsFinite(point.LengthSquared()) || !float.IsFinite(uv.LengthSquared())) return false;
            vertex = new(point, BinaryPrimitives.ReadUInt32LittleEndian(pos[12..]),
                BinaryPrimitives.ReadUInt32LittleEndian(attributes), uv,
                PcDirection(attributes[8..]), PcDirection(attributes[12..]));
            return true;
        }
        vertex = new(WaWGraphicsWorld.ReadVector(pos), BinaryPrimitives.ReadUInt32BigEndian(pos[12..]),
            BinaryPrimitives.ReadUInt32BigEndian(attributes), ReadUv(attributes),
            WaWGraphicsWorld.ReadPackedDirection(attributes[8..]), WaWGraphicsWorld.ReadPackedDirection(attributes[12..]));
        return true;
    }

    private static Vector3 PcDirection(ReadOnlySpan<byte> bytes) =>
        new Vector3(bytes[0] - 127, bytes[1] - 127, bytes[2] - 127) * ((bytes[3] + 192) / 32385f);

    // U occupies the high half of the packed word on both platforms.
    private Vector2 ReadUv(ReadOnlySpan<byte> attributes) => LittleEndian
        ? new((float)BinaryPrimitives.ReadHalfLittleEndian(attributes[6..]), (float)BinaryPrimitives.ReadHalfLittleEndian(attributes[4..]))
        : new((float)BinaryPrimitives.ReadHalfBigEndian(attributes[4..]), (float)BinaryPrimitives.ReadHalfBigEndian(attributes[6..]));

    public bool TryReadSkin(ReadOnlySpan<byte> zone, int boneCount, out WaWVertexSkin[] weights)
    {
        weights = [];
        WaWVertexSkin[] source;
        if (WiiDraw is { Skin: { } program } draw)
        {
            if (!program.TryRead(zone, draw.Position.Count, boneCount, out source)) return false;
        }
        else if (Skin is not { } skin || !skin.TryRead(zone, VertexCount, boneCount, out source))
            return false;
        if (WiiDraw == null)
        {
            weights = source;
            return true;
        }

        // GX commands can split or reorder positions at normal, color and UV seams.
        var order = new List<int>();
        if (!WiiDraw.TryDecode(zone, out _, out _, out _, order)) return false;
        if (WiiDraw.Position.Count == source.Length)
        {
            if (WiiDraw.Skin != null && order.Any(i => source[i].Weights.X == 0)) return false;
            weights = order.Select(index => source[index]).ToArray();
        }
        else if (source.All(weight => weight == source[0]))
            weights = Enumerable.Repeat(source[0], order.Count).ToArray();
        else
            return false;
        return true;
    }

    public bool TryReadMesh(ReadOnlySpan<byte> zone, out Vector3[] vertices, out ushort[] indices)
    {
        vertices = [];
        indices = [];
        if (WiiDraw != null) return WiiDraw.TryDecode(zone, out vertices, out indices, out _);
        if (VertexCount <= 0 || TriangleCount <= 0 || !WaWModel.Contains(zone, PositionOffset, VertexCount, VertexStride) ||
            !WaWModel.Contains(zone, IndexOffset, TriangleCount, 6))
            return false;

        var positions = new Vector3[VertexCount];
        for (int i = 0; i < positions.Length; i++)
        {
            var vertex = zone[(PositionOffset + VertexStride * i)..];
            float x = ReadFloat(vertex);
            float y = ReadFloat(vertex[4..]);
            float z = ReadFloat(vertex[8..]);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                return false;
            positions[i] = new Vector3(x, y, z);
        }

        var triangles = new ushort[3 * TriangleCount];
        for (int i = 0; i < triangles.Length; i++)
        {
            var field = zone[(IndexOffset + 2 * i)..];
            ushort index = LittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(field) : BinaryPrimitives.ReadUInt16BigEndian(field);
            if (index >= VertexCount)
                return false;
            triangles[i] = index;
        }

        vertices = positions;
        indices = triangles;
        return true;
    }

    private float ReadFloat(ReadOnlySpan<byte> bytes) => LittleEndian
        ? BinaryPrimitives.ReadSingleLittleEndian(bytes) : BinaryPrimitives.ReadSingleBigEndian(bytes);

    public bool TryReadTextureCoordinates(ReadOnlySpan<byte> zone, out Vector2[] coordinates)
    {
        coordinates = [];
        if (WiiDraw != null) return WiiDraw.TryDecode(zone, out _, out _, out coordinates);
        if (!HasAttributes(zone))
            return false;
        var result = new Vector2[VertexCount];
        for (int i = 0; i < result.Length; i++)
        {
            var uv = ReadUv(zone[(SecondaryVertexOffset + VertexStride * i)..]);
            if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y))
                return false;
            result[i] = uv;
        }
        coordinates = result;
        return true;
    }
}

public readonly record struct WaWModelVertex(Vector3 Position, uint PositionWord0C, uint Color, Vector2 UV,
    Vector3 Normal, Vector3 Tangent);

public readonly record struct WaWModelMaterial(uint Pointer, string? Name, WaWModelImage? ColorImage = null)
{
    internal uint NamePointer { get; init; }
    public WaWModelImage? PreviewImage { get; init; }
    public WaWMaterialDetails? Details { get; init; }
}
public readonly record struct WaWModelLod(int Index, float Distance, int FirstSurface, int SurfaceCount)
{
    public (uint Word0, uint Word1, uint Word2, uint Word3) PartBits { get; init; }
}
public readonly record struct WaWModelBone(int Index, int? Parent, ushort? ScriptStringId, string? Name, Vector3? Position)
{
    public Quaternion? BindRotation { get; init; }
    public Quaternion? LocalRotation { get; init; }
    public Vector3? LocalTranslation { get; init; }
    public byte? Classification { get; init; }
    public WaWBoneInfo? Info { get; init; }
    public string GetDisplayName(int rootCount) => Name switch
    {
        null => "Unavailable",
        "" when Index < rootCount => "Unnamed root",
        "" => "Unnamed bone",
        _ => Name
    };
}

/// <summary>Preview metadata captured while reading a WaW XModel in asset-pool order.</summary>
public sealed class WaWModel
{
    internal WaWModel(int boneCount, int rootCount, int boneNames, int parents, int bonePose, WaWModelSurface[] surfaces,
        WaWModelMaterial[] materials, List<WaWModelLod> lods)
    {
        BoneCount = boneCount;
        RootCount = rootCount;
        BoneNameOffset = boneNames;
        ParentOffset = parents;
        BonePoseOffset = bonePose;
        Surfaces = Array.AsReadOnly(surfaces);
        Materials = Array.AsReadOnly(materials);
        Lods = lods.AsReadOnly();
    }

    public Platform? InlinePlatform { get; internal init; }
    internal bool IsXbox360 { get; init; }
    public int BoneCount { get; }
    public int RootCount { get; }
    public byte LodRampType { get; internal init; }
    public ushort DeclaredLods { get; internal init; }
    public byte DeclaredSurfaces { get; internal init; }
    public uint DeclaredCollisionSurfaces { get; internal init; }
    public int MemoryUsage { get; internal init; }
    public byte Flags { get; internal init; }
    public bool Bad { get; internal init; }
    public uint PhysicsPresetPointer { get; internal init; }
    public uint ConstraintsPointer { get; internal init; }
    public string? AssetName { get; internal set; }
    internal uint AssetNamePointer { get; init; }
    internal int BoneNameOffset { get; set; }
    internal int ParentOffset { get; set; }
    internal int BonePoseOffset { get; set; }
    internal int RotationOffset { get; init; } = -1;
    internal int TranslationOffset { get; init; } = -1;
    internal int ClassificationOffset { get; set; } = -1;
    internal int BoneInfoOffset { get; init; } = -1;
    public WaWModelBounds Bounds { get; internal init; }
    public float Radius { get; internal init; }
    public int CollisionLod { get; internal init; }
    internal WaWModelLod? DedicatedCollisionLod { get; init; }
    public uint Contents { get; internal init; }
    public IReadOnlyList<WaWModelCollisionSurface> CollisionSurfaces { get; internal init; } = [];
    public WaWGeometryList? PhysicsGeometry { get; internal init; }
    public WaWGeometryList? CollisionGeometry { get; internal init; }
    public IReadOnlyList<WaWModelSurface> Surfaces { get; }
    public IReadOnlyList<WaWModelMaterial> Materials { get; internal set; }
    public int MaterialTableOffset { get; internal init; } = -1;
    public IReadOnlyList<WaWModelLod> Lods { get; }

    internal GameVersion ScriptGame { get; init; } = GameVersion.WaW;

    public WaWModelBone[] ReadBones(byte[] zone)
    {
        ZoneAssetPool.TryReadScriptStrings(zone, ScriptGame, IsXbox360, InlinePlatform == Platform.PC,
            InlinePlatform == Platform.Wii, out _, out _, out var scriptStrings);
        return ReadBones(zone, scriptStrings);
    }

    public WaWModelBone[] ReadBones(byte[] zone, IReadOnlyList<WaWScriptString> scriptStrings)
    {
        bool pc = InlinePlatform == Platform.PC;
        float Scalar(ReadOnlySpan<byte> bytes) => pc ? BinaryPrimitives.ReadSingleLittleEndian(bytes)
            : BinaryPrimitives.ReadSingleBigEndian(bytes);
        bool hasNames = Contains(zone, BoneNameOffset, BoneCount, 2);
        bool hasParents = Contains(zone, ParentOffset, BoneCount - RootCount, 1);
        bool hasPose = Contains(zone, BonePoseOffset, BoneCount, 0x20);
        bool hasRotations = Contains(zone, RotationOffset, BoneCount - RootCount, 8);
        bool hasTranslations = Contains(zone, TranslationOffset, BoneCount - RootCount, 16);
        bool hasClasses = Contains(zone, ClassificationOffset, BoneCount, 1);
        bool hasInfo = Contains(zone, BoneInfoOffset, BoneCount, 0x28);
        var bones = new WaWModelBone[BoneCount];
        for (int i = 0; i < BoneCount; i++)
        {
            ushort? id = !hasNames ? null : pc ? BinaryPrimitives.ReadUInt16LittleEndian(zone.AsSpan(BoneNameOffset + 2 * i))
                : BinaryPrimitives.ReadUInt16BigEndian(zone.AsSpan(BoneNameOffset + 2 * i));
            string? name = null;
            if (id is ushort slot && slot < scriptStrings.Count && scriptStrings[slot] is { Offset: int offset } text)
                name = Encoding.Latin1.GetString(zone, offset, text.Length);

            int? parent = null;
            if (hasParents && i >= RootCount)
            {
                int distance = zone[ParentOffset + i - RootCount];
                if (distance > 0 && distance <= i)
                    parent = i - distance;
            }
            Vector3? position = null;
            Quaternion? orientation = null;
            if (hasPose)
            {
                var pose = zone.AsSpan(BonePoseOffset + i * 0x20, 0x20);
                var q = new Quaternion(Scalar(pose), Scalar(pose[4..]),
                    Scalar(pose[8..]), Scalar(pose[12..]));
                float magnitude = q.LengthSquared();
                if (float.IsFinite(magnitude) && magnitude > 0)
                    orientation = Quaternion.Normalize(q);
                var translation = pose[0x10..];
                float x = Scalar(translation);
                float y = Scalar(translation[4..]);
                float z = Scalar(translation[8..]);
                if (float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z))
                    position = new Vector3(x, y, z);
            }
            int child = i - RootCount;
            Quaternion? rotation = null;
            if (child >= 0 && hasRotations)
            {
                var q = zone.AsSpan(RotationOffset + child * 8, 8);
                var local = new Quaternion(BinaryPrimitives.ReadInt16BigEndian(q), BinaryPrimitives.ReadInt16BigEndian(q[2..]),
                    BinaryPrimitives.ReadInt16BigEndian(q[4..]), BinaryPrimitives.ReadInt16BigEndian(q[6..]));
                if (local.LengthSquared() > 0) rotation = Quaternion.Normalize(local);
            }
            bones[i] = new WaWModelBone(i, parent, id, name, position)
            {
                BindRotation = orientation, LocalRotation = rotation,
                // The PS3 allocation holds four floats per child, but the XYZ triples are contiguous.
                LocalTranslation = child >= 0 && hasTranslations
                    ? WaWGraphicsWorld.ReadVector(zone.AsSpan(TranslationOffset + child * 12)) : null,
                Classification = hasClasses ? zone[ClassificationOffset + i] : null,
                Info = hasInfo ? WaWBoneInfo.Read(zone.AsSpan(BoneInfoOffset + i * 0x28)) : null
            };
        }
        return bones;
    }

    internal static bool Contains(ReadOnlySpan<byte> zone, int offset, int count, int stride) =>
        offset >= 0 && offset <= zone.Length && count >= 0 && stride > 0 && count <= (zone.Length - offset) / stride;
}

internal enum WaWModelBufferKind
{
    BoneNames, Parents, BonePose, Rotations, Translations, Classifications,
    Positions, SecondaryVertices, Indices, Blend, Rigid, WeaponKnots, BrushVertices, BrushPlanes, WorldPlanes
}

public sealed record WaWStreamedImageSizes(long Block2, long Block3, int? UnknownDescriptorOffset);
internal sealed record WaWReadFailure(int Offset, string Message);

internal sealed class WaWModelReadContext
{
    internal WaWZoneStreams? Streams { get; init; }
    private readonly Dictionary<(WaWModelBufferKind Kind, uint Pointer), (int Offset, int Count)> _buffers = new();
    public readonly Dictionary<uint, WaWModelMaterial> Materials = new();
    public readonly Dictionary<uint, WaWModelImage> Images = new();
    public readonly Dictionary<uint, WaWModel> ModelAliases = new();
    public readonly Dictionary<int, IReadOnlyList<WaWRigidGroup>> RigidGroups = new();
    public readonly Dictionary<uint, WaWSurfaceTree> SurfaceTrees = new();
    public readonly Dictionary<uint, WaWGeometryList> GeometryLists = new();
    public readonly Dictionary<uint, WaWModelBrush> ModelBrushes = new();
    public readonly Dictionary<uint, WaWEffectReference> EffectVisualSlots = new();
    public readonly Dictionary<uint, WaWEffectIdentity> EffectAliases = new();
    public readonly Dictionary<uint, IReadOnlyList<WaWFontGlyph>> FontGlyphs = new();
    private readonly List<(int Stream, int Offset, WaWModelImage Image)> _streamedImages = new();
    private readonly long[] _streamSizes = new long[2];
    public int? UnknownDescriptorOffset { get; set; }
    public WaWReadFailure? ReadFailure { get; set; }
    public WaWStreamedImageSizes StreamSizes => new(_streamSizes[0], _streamSizes[1], UnknownDescriptorOffset);
    public WaWModelImage? Image { get; set; }
    public Dictionary<uint, (uint Pointer, string? Text)> ImageNames { get; } = [];
    public List<WaWModelImage> ImageRecords { get; } = [];
    public WaWModelMaterial Material { get; set; }
    public readonly Dictionary<uint, WaWTechSet> MaterialTechSets = new();
    public WaWPassData PassData { get; } = new();
    public readonly Dictionary<uint, IReadOnlyList<WaWMaterialTexture>> MaterialTextures = new();
    public readonly Dictionary<uint, IReadOnlyList<WaWMaterialConstant>> MaterialConstants = new();
    public readonly Dictionary<uint, IReadOnlyList<WaWMaterialState>> MaterialStates = new();
    public readonly Dictionary<uint, WaWMaterialStateWords> MaterialStateAliases = new();
    public WaWModel? Model { get; set; }
    public WaWModelPieces? ModelPieces { get; set; }
    public WaWPackIndex? PackIndex { get; set; }
    public WaWLoadedSound? LoadedSound { get; set; }
    public WaWGraphicsWorld? GraphicsWorld { get; set; }
    public WaWNavigationGraph? Navigation { get; set; }
    public WaWPrimaryLight[]? PrimaryLights { get; set; }
    public WaWCommonWorld? CommonWorld { get; set; }
    public WaWLightDefinition? LightDefinition { get; set; }
    public WaWDestructibleDefinition? Destructible { get; set; }
    public WaWEffect? Effect { get; set; }
    public WaWImpactEffects? ImpactEffects { get; set; }
    public WaWFont? Font { get; set; }
    public WaWXAnim? Animation { get; set; }
    public WaWWeaponPreviewReferences? WeaponPreview { get; set; }
    public readonly Dictionary<(uint Pointer, bool Flame), WaWWeaponPreviewReferences> WeaponTables = new();
    public readonly Dictionary<uint, WaWMenuText> SoundWrappers = new();
    public WaWSoundAliasList? Sound { get; set; }
    public WaWSoundDriverGlobals? SoundDriverGlobals { get; set; }
    public readonly Dictionary<uint, IReadOnlyList<WaWSoundAlias>> SoundAliasArrays = new();
    public readonly Dictionary<uint, WaWPrimedSound> PrimedSounds = new();
    public readonly Dictionary<uint, WaWSoundFile> SoundFiles = new();
    public readonly Dictionary<uint, WaWLoadedSound> LoadedSounds = new();
    public readonly Dictionary<uint, uint> LoadedSoundSlots = new();

    // Preview-only walks have no validator. All block 6 allocations, including
    // audio and images, still advance the addresses used by shared vertex data.
    private long _bufferEnd;
    public long AllocateBuffer(int block, long bytes, int alignment, int fileOffset)
    {
        if (Streams != null) return Streams.Allocate(block, bytes, alignment, fileOffset);
        if (block != 6) return -1;
        long start = WaWZoneStreams.Align(_bufferEnd, alignment);
        _bufferEnd = checked(start + bytes);
        return start;
    }

    public void Register(WaWModelBufferKind kind, long blockOffset, int fileOffset, int count, int block = 4)
    {
        if (count > 0 && blockOffset is >= 0 and < 0x20000000)
            _buffers[(kind, PackedPointer(block, (int)blockOffset))] = (fileOffset, count);
    }

    public int Resolve(WaWModelBufferKind kind, uint pointer, int count, int block = 4)
    {
        if ((pointer - 1) >> 29 != block || !_buffers.TryGetValue((kind, pointer), out var buffer) ||
            count > buffer.Count) return -1;
        if (kind is WaWModelBufferKind.Positions or WaWModelBufferKind.SecondaryVertices)
            Streams?.Relocation?.SharedVertices.Add(buffer.Offset);
        return buffer.Offset;
    }

    private static uint PackedPointer(int block, int offset) => ((uint)block << 29) + (uint)offset + 1;
    public static uint Block4Pointer(int offset) => PackedPointer(4, offset);

    public void AddStreamedImage(int stream, long size, WaWModelImage image)
    {
        long offset = (_streamSizes[stream] + 127) & ~127L;
        if (offset <= int.MaxValue)
            _streamedImages.Add((stream, (int)offset, image));
        _streamSizes[stream] = offset + size;
    }

    public void ResolveStreamedImages(int assetEnd, uint zoneSize, uint stream2Size, uint stream3Size, int fileLength)
    {
        long end = (long)assetEnd + stream2Size + stream3Size;
        if (UnknownDescriptorOffset != null || _streamSizes[0] != stream2Size || _streamSizes[1] != stream3Size ||
            end != zoneSize + 0x24L || end > fileLength)
            return;
        foreach (var (stream, offset, image) in _streamedImages)
            image.FileOffset = (int)(assetEnd + (stream == 0 ? 0L : stream2Size) + offset);
    }
}
