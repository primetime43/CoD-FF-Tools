using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib.Iw4;

/// <summary>Preview metadata for standalone and nested models. Does not retain the material or image graph.</summary>
public sealed record Iw4ModelGeometry(int Offset, string Name, int Bones, int SurfaceCount, Iw4ModelLod[] Lods)
{
    public WaWModelBone[] Skeleton { get; init; } = [];

    private static WaWModelBone[] ReadSkeleton(XModel model, IReadOnlyList<string?> strings)
    {
        int roots = model.NumRootBones, count = model.NumBones;
        if (roots == 0 || roots > count || model.BoneNames?.Result is not { } ids || ids.Length != count ||
            model.BaseMat?.Result is not { } bind || bind.Length != count ||
            model.ParentList?.Result is not { } parents || parents.Length != count - roots) return [];
        var bones = new WaWModelBone[count];
        for (int i = 0; i < count; i++)
        {
            int? parent = i < roots ? null : i - parents[i - roots].BoneIndex;
            if (parent < 0 || parent >= i) return [];
            var q = bind[i].Quat;
            var rotation = new Quaternion(q.A, q.R, q.G, q.B);
            var p = bind[i].Trans;
            var position = new Vector3(p.X, p.Y, p.Z);
            if (!float.IsFinite(position.LengthSquared()) || !(MathF.Abs(rotation.LengthSquared() - 1) < 0.01f))
                return [];
            bones[i] = new(i, parent, ids[i], ids[i] < strings.Count ? strings[ids[i]] : null, position)
                { BindRotation = Quaternion.Normalize(rotation) };
        }
        return bones;
    }

    public int? CollisionLod { get; init; }
    internal uint[] CollisionContents { get; init; } = [];
    internal Iw4SurfaceMaterial[] Handles { get; init; } = [];

    internal static Iw4ModelGeometry FromModel(XModel model, IReadOnlyList<string?> strings)
    {
        var handles = model.MaterialHandles?.Result?.Select(Iw4SurfaceMaterial.FromHandle).ToArray() ?? [];
        var lods = model.LodInfo.Take(model.NumLods).Select(lod =>
        {
            var group = lod.ModelSurfs?.Result;
            return new Iw4ModelLod(group?.Name ?? "", lod.NumSurfs, group?.Surfaces?.Result ?? [])
            {
                Materials = handles.Skip(lod.SurfIndex).Take(lod.NumSurfs).ToArray(),
                RawPointer = lod.ModelSurfs?.Raw ?? 0,
                GroupOffset = group?.Offset
            };
        }).ToArray();
        int collision = model.CollLod;
        int count = model.CollSurfs?.Result?.Length ?? 0;
        return new(model.Offset, model.Name, model.NumBones, model.NumSurfs, lods)
        {
            Handles = handles, Skeleton = ReadSkeleton(model, strings),
            CollisionContents = model.CollSurfs?.Result?.Select(s => (uint)s.Contents).ToArray() ?? [],
            CollisionLod = collision < lods.Length && count > 0 && lods[collision].SurfaceCount == count ? collision : null
        };
    }

    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name :
        Lods.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.Name))?.Name ?? $"XModel 0x{Offset:X}";
}

public sealed record Iw4SurfaceMaterial(int Pointer, string? Name, string? ColorName,
    ImageStreamLevel? StreamLevel, WaWModelImage? ColorImage)
{
    public string? Technique { get; init; }
    public Iw4SurfaceMaterial? Normal { get; init; }
    public Iw4SurfaceMaterial? Specular { get; init; }
    public Iw4SurfaceMaterial?[] Layers { get; init; } = [];
    public Iw4StreamTexture? StreamTexture { get; init; }
    public bool InferredColorMap { get; init; }
    public int? DefinitionOffset { get; init; }
    public Iw4SurfaceMaterial? InferredProvider { get; internal set; }
    public Iw4SurfaceMaterial GetPreviewMaterial() => InferredProvider ?? this;

    internal static Iw4SurfaceMaterial FromHandle(ZonePointer<Material> handle)
        => FromMaterial(handle.Raw, handle.Result);

    public static Iw4SurfaceMaterial FromMenuBackground(int pointer, Material? material) =>
        FromMaterial(pointer, material, menu: true);

    internal static Iw4SurfaceMaterial FromMaterial(int pointer, Material? material, bool menu = false)
    {
        var table = material?.TextureTable?.Result ?? [];
        var colors = table
            .Where(t => t.Semantic == MaterialTextureSemantic.TS_COLOR_MAP ||
                menu && t.Semantic == MaterialTextureSemantic.TS_2D).ToArray();
        // Layered materials may also have colorMap1, colorMap2, etc. Only colorMap uses the base UVs.
        var primary = colors.Where(t => t.NameHash == 0xA0AB1041).ToArray();
        var color = primary is { Length: 1 } ? primary[0] :
            colors is { Length: 1 } && colors[0].NameEnd is not (>= 48 and <= 57) ? colors[0] : null;
        Iw4SurfaceMaterial? Channel(uint hash, MaterialTextureSemantic role)
        {
            if (table.Where(t => t.NameHash == hash && t.Semantic == role).ToArray() is not [var entry]) return null;
            var source = entry.Info?.Image?.Result ?? entry.InferredImage;
            if (source == null) return null;
            return new(pointer, material?.GetDisplayName, source.DisplayName,
                source.StreamLevels.MaxBy(l => l.ByteCount), source.Preview)
            {
                StreamTexture = source.StreamTexture, InferredColorMap = entry.InferredImage != null
            };
        }
        var image = color?.Info?.Image?.Result ?? color?.InferredImage;
        return new(pointer, material?.GetDisplayName, image?.DisplayName,
            image?.StreamLevels.MaxBy(l => l.ByteCount), image?.Preview)
        {
            Technique = material?.TechniqueSet?.Result?.GetDisplayName,
            Normal = Channel(0x59D30D0F, MaterialTextureSemantic.TS_NORMAL_MAP),
            Specular = Channel(0x34ECCCB3, MaterialTextureSemantic.TS_SPECULAR_MAP),
            Layers = colors.Length > 1 ? [
                Channel(0xB60D1850, MaterialTextureSemantic.TS_COLOR_MAP),
                Channel(0xB60D1853, MaterialTextureSemantic.TS_COLOR_MAP),
                Channel(0xB60D1852, MaterialTextureSemantic.TS_COLOR_MAP),
                Channel(0xB60D1855, MaterialTextureSemantic.TS_COLOR_MAP)] : [],
            StreamTexture = image?.StreamTexture,
            DefinitionOffset = material?.Offset,
            InferredColorMap = color?.InferredImage != null
        };
    }
}

public sealed record Iw4ModelLod(string Name, int SurfaceCount, XSurface[] Surfaces)
{
    public Iw4SurfaceMaterial[] Materials { get; init; } = [];
    public int RawPointer { get; init; }
    public int? GroupOffset { get; init; }
    public Iw4ModelLod? InferredProvider { get; internal set; }
    public XSurface[] PreviewSurfaces => InferredProvider?.Surfaces ?? Surfaces;
    public int AvailableSurfaces => PreviewSurfaces.Count(s => s.HasGeometry);
    public int InferredSurfaces => InferredProvider != null ? AvailableSurfaces : Surfaces.Count(s => s.UsesInferredGeometry);

    public Iw4Mesh ReadMesh(ReadOnlySpan<byte> zone, int surfaceIndex = -1)
    {
        if (surfaceIndex < -1 || surfaceIndex >= PreviewSurfaces.Length)
            throw new ArgumentOutOfRangeException(nameof(surfaceIndex));
        var selected = surfaceIndex < 0 ? PreviewSurfaces : PreviewSurfaces[surfaceIndex..(surfaceIndex + 1)];
        var positions = new List<Vector3>();
        var indices = new List<int>();
        int decoded = 0;
        var coordinates = new List<Vector2>();
        var mapped = new List<Iw4UvRange>();
        for (int part = 0; part < selected.Length; part++)
        {
            var surface = selected[part];
            if (!surface.HasGeometry) continue;
            int start = positions.Count;
            int attributes = surface.AttributeDataOffset >= 0 ? surface.AttributeDataOffset : surface.InferredAttributeOffset;
            var layout = new WaWModelSurface(surface.VertexCount, surface.TriangleCount,
                surface.PreviewVertexOffset, surface.PreviewIndexOffset, attributes);
            if (layout.TryReadTextureCoordinates(zone, out var uv))
            {
                coordinates.AddRange(uv);
                int index = surfaceIndex < 0 ? part : surfaceIndex;
                mapped.Add(new(indices.Count / 3, surface.TriangleCount, Materials.ElementAtOrDefault(index),
                    surface.AttributeDataOffset < 0 || InferredProvider != null));
            }
            else
                coordinates.AddRange(new Vector2[surface.VertexCount]);
            var vertices = Buffer(zone, surface.PreviewVertexOffset, surface.VertexCount * 16);
            var triangles = Buffer(zone, surface.PreviewIndexOffset, surface.TriangleCount * 6);
            for (int i = 0; i < vertices.Length; i += 16)
            {
                var v = new Vector3(BinaryPrimitives.ReadSingleBigEndian(vertices[i..]),
                    BinaryPrimitives.ReadSingleBigEndian(vertices[(i + 4)..]),
                    BinaryPrimitives.ReadSingleBigEndian(vertices[(i + 8)..]));
                if (!float.IsFinite(v.LengthSquared()))
                    throw new InvalidDataException($"Invalid model position at 0x{surface.PreviewVertexOffset + i:X}.");
                positions.Add(v);
            }
            for (int i = 0; i < triangles.Length; i += 2)
            {
                int index = BinaryPrimitives.ReadUInt16BigEndian(triangles[i..]);
                if (index >= surface.VertexCount)
                    throw new InvalidDataException($"Invalid model index at 0x{surface.PreviewIndexOffset + i:X}.");
                indices.Add(start + index);
            }
            decoded++;
        }
        return new(positions.ToArray(), indices.ToArray(), decoded)
        {
            TextureCoordinates = coordinates.ToArray(),
            UvRanges = mapped.ToArray(),
            InferredSurfaces = InferredProvider != null ? decoded : selected.Count(s => s.UsesInferredGeometry)
        };
    }

    private static ReadOnlySpan<byte> Buffer(ReadOnlySpan<byte> zone, int offset, int length)
    {
        if (offset < 0 || offset > zone.Length - length)
            throw new InvalidDataException($"Model buffer at 0x{offset:X} exceeds the zone.");
        return zone.Slice(offset, length);
    }
}

public sealed record Iw4UvRange(int FirstTriangle, int TriangleCount, Iw4SurfaceMaterial? Material, bool Inferred)
{
    public int Probe { get; init; }
    public bool CastsShadow { get; init; }
    public bool GlassPane { get; init; }
    public int ExtraLayers { get; init; }
}

public sealed record Iw4Mesh(Vector3[] Positions, int[] Indices, int DecodedSurfaces)
{
    public int InferredSurfaces { get; init; }
    public Vector2[] TextureCoordinates { get; init; } = [];
    public Iw4UvRange[] UvRanges { get; init; } = [];
}
