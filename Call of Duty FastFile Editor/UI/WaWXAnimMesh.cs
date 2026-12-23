using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWXAnimMesh : IDisposable
{
    private readonly Vector3[] vertices;
    private readonly WaWVertexSkin[] weights;
    private readonly Matrix4x4[] skinTransforms;
    private readonly Vector3[] projected;
    private readonly int[] indices;
    private readonly ModelTextureMapping? textures;
    private readonly CollisionSurfaceRenderer renderer;
    public int SurfaceCount { get; }
    public int TotalSurfaces { get; }
    public int TriangleCount => indices.Length / 3;

    private WaWXAnimMesh(Vector3[] vertices, WaWVertexSkin[] weights, int[] indices, ModelTextureMapping? textures,
        int bones, int surfaceCount, int totalSurfaces)
    {
        this.vertices = vertices;
        this.weights = weights;
        this.indices = indices;
        this.textures = textures;
        projected = new Vector3[vertices.Length];
        skinTransforms = new Matrix4x4[bones];
        renderer = new CollisionSurfaceRenderer(vertices.Length);
        SurfaceCount = surfaceCount;
        TotalSurfaces = totalSurfaces;
    }

    public static WaWXAnimMesh? Create(WaWModel model, byte[] zone)
    {
        var lod = model.Lods.Count == 0 ? new WaWModelLod(0, 0, 0, model.Surfaces.Count) : model.Lods[0];
        var vertices = new List<Vector3>();
        var weights = new List<WaWVertexSkin>();
        var indices = new List<int>();
        var coordinates = new List<Vector2>();
        var triangleTextures = new List<WaWModelTexture?>();
        var decoded = new Dictionary<WaWModelImage, WaWModelTexture?>();
        int visible = 0;
        for (int i = lod.FirstSurface; i < lod.FirstSurface + lod.SurfaceCount; i++)
        {
            var surface = model.Surfaces[i];
            if (!surface.TryReadMesh(zone, out var positions, out var triangles) ||
                !surface.TryReadSkin(zone, model.BoneCount, out var influences))
                continue;
            int first = vertices.Count;
            vertices.AddRange(positions);
            weights.AddRange(influences);
            foreach (ushort index in triangles)
                indices.Add(first + index);

            Vector2[] uv = [];
            WaWModelTexture? texture = null;
            if (i < model.Materials.Count && model.Materials[i].ColorImage is { } image &&
                surface.TryReadTextureCoordinates(zone, out uv))
            {
                if (!decoded.TryGetValue(image, out texture))
                    decoded.Add(image, texture = image.DecodeBaseMip(zone));
            }
            coordinates.AddRange(texture == null ? Enumerable.Repeat(Vector2.Zero, positions.Length) : uv);
            triangleTextures.AddRange(Enumerable.Repeat(texture, triangles.Length / 3));
            visible++;
        }
        if (visible == 0)
            return null;
        var mapping = triangleTextures.Any(texture => texture != null)
            ? new ModelTextureMapping(coordinates.ToArray(), triangleTextures.ToArray()) : null;
        return new WaWXAnimMesh(vertices.ToArray(), weights.ToArray(), indices.ToArray(), mapping,
            model.BoneCount, visible, lod.SurfaceCount);
    }

    public void Update(IReadOnlyList<WaWModelBone> bones, ReadOnlySpan<Vector3> positions, ReadOnlySpan<Quaternion> rotations,
        Vector3 origin, Func<Vector3, Vector3> project)
    {
        for (int i = 0; i < bones.Count; i++)
        {
            Quaternion rotation = rotations[i] * Quaternion.Conjugate(bones[i].BindRotation!.Value);
            var matrix = Matrix4x4.CreateFromQuaternion(rotation);
            matrix.Translation = positions[i] - origin - Vector3.Transform(bones[i].Position!.Value, rotation);
            skinTransforms[i] = matrix;
        }
        for (int i = 0; i < vertices.Length; i++)
            projected[i] = project(weights[i].Transform(vertices[i], skinTransforms));
    }

    public ReadOnlySpan<Vector3> Projected => projected;

    public void Draw(Graphics graphics, Size size, Vector2 center, float scale, bool interactive)
    {
        renderer.InvalidateProjection();
        renderer.Draw(graphics, projected, indices, [], size, new Vector2(center.X, center.Y),
            new Vector2(size.Width, size.Height) / 2, scale, textures, null, null, interactive);
    }

    public void Dispose() => renderer.Dispose();
}
