using System.Numerics;

namespace FastFileLib;

/// <summary>One selection of WaW XModel surfaces shared by the preview and GLB export.</summary>
public sealed class WaWModelMesh
{
    private readonly byte[] _zone;
    private readonly WaWModel _model;
    private readonly int _first;
    private readonly int _count;
    private readonly List<WaWGlbSection> _sections = [];

    public Vector3[] Positions { get; }
    public int[] Indices { get; }
    public Vector2[]? TextureCoordinates { get; }
    public WaWModelTexture?[]? TriangleTextures { get; }
    public int SurfaceCount => _sections.Count;
    public int TexturedSurfaces => _sections.Count(section => section.Texture != null);
    public bool CanExport => _count > 0 && SurfaceCount == _count;

    public WaWModelMesh(WaWModel model, byte[] zone, int first, int count,
        Dictionary<WaWModelImage, WaWModelTexture?>? decodedImages = null)
    {
        if (first < 0 || count < 0 || first > model.Surfaces.Count - count)
            throw new InvalidDataException("The requested surface range is outside this XModel.");
        _zone = zone;
        _model = model;
        _first = first;
        _count = count;
        decodedImages ??= [];
        var positions = new List<Vector3>();
        var indices = new List<int>();
        var coordinates = new List<Vector2>();
        bool hasUv = false;
        for (int i = first; i < first + count; i++)
        {
            var surface = model.Surfaces[i];
            Vector3[] vertices;
            ushort[] triangles;
            Vector2[] uv;
            if (surface.WiiDraw is { } draw)
            {
                if (!draw.TryDecode(zone, out vertices, out triangles, out uv)) continue;
            }
            else
            {
                if (!surface.TryReadMesh(zone, out vertices, out triangles)) continue;
                surface.TryReadTextureCoordinates(zone, out uv);
            }
            var material = i < model.Materials.Count ? model.Materials[i] : default;
            WaWModelTexture? texture = null;
            if (uv.Length == vertices.Length)
            {
                hasUv = true;
                coordinates.AddRange(uv);
                if (material.ColorImage is { } image && !decodedImages.TryGetValue(image, out texture))
                    decodedImages.Add(image, texture = image.DecodeBaseMip(zone));
            }
            else
                coordinates.AddRange(Enumerable.Repeat(Vector2.Zero, vertices.Length));

            _sections.Add(new(material.Name?.TrimStart(',') ?? $"Surface {i}", indices.Count / 3, triangles.Length / 3, texture));
            foreach (ushort index in triangles)
                indices.Add(positions.Count + index);
            positions.AddRange(vertices);
        }
        Positions = positions.ToArray();
        Indices = indices.ToArray();
        TextureCoordinates = hasUv ? coordinates.ToArray() : null;
        if (TexturedSurfaces > 0)
            TriangleTextures = _sections.SelectMany(s => Enumerable.Repeat(s.Texture, s.TriangleCount)).ToArray();
    }

    /// <summary>Writes the selected mesh in its bind pose. Returns the number of exported bones, or zero for static geometry.</summary>
    public int WriteGlb(Stream output, string name, Func<WaWModelTexture, byte[]> encodePng)
    {
        if (!CanExport)
            throw new InvalidDataException("Select an XModel or surface with complete vertex and triangle data.");

        var bones = _model.ReadBones(_zone);
        bool skinned = bones.Length > 0 && _model.RootCount > 0 && bones.All(b =>
            b.Position.HasValue && b.BindRotation.HasValue && (b.Index < _model.RootCount || b.Parent.HasValue));
        var skin = skinned ? new WaWVertexSkin[Positions.Length] : [];
        var normals = _model.InlinePlatform is null or Platform.PC ? new Vector3[Positions.Length] : null;
        int start = 0;
        for (int i = _first; (skinned || normals != null) && i < _first + _count; i++)
        {
            var surface = _model.Surfaces[i];
            int count = surface.VertexCount;
            if (skinned)
            {
                if (surface.TryReadSkin(_zone, bones.Length, out var weights) && weights.Length <= skin.Length - start)
                {
                    weights.CopyTo(skin, start);
                    count = weights.Length;
                }
                else
                    skinned = false;
            }
            for (int j = 0; normals != null && j < surface.VertexCount; j++)
                if (surface.TryReadVertex(_zone, j, out var vertex))
                    normals[start + j] = vertex.Normal;
            start += count;
        }
        skinned &= start == skin.Length;

        var mesh = new WaWXAnimGlbMesh(Positions, skinned ? skin : [], Indices, TextureCoordinates, TriangleTextures, [name])
            { Sections = _sections, Normals = normals };
        WaWGlbWriter.Write(output, name, mesh, skinned ? bones : [], encodePng);
        return skinned ? bones.Length : 0;
    }
}
