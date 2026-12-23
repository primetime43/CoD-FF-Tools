using System.Numerics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWXAnimMesh : IDisposable
{
    internal sealed record Part(string Name, WaWModel Model, byte[] Zone, int BoneStart, Matrix4x4 BindTransform);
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
    public IReadOnlyList<string> PartNames { get; }

    private WaWXAnimMesh(Vector3[] vertices, WaWVertexSkin[] weights, int[] indices, ModelTextureMapping? textures,
        int bones, int surfaceCount, int totalSurfaces, string[] partNames)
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
        PartNames = partNames;
    }

    public static WaWXAnimMesh? Create(IReadOnlyList<Part> parts, int boneCount)
    {
        var vertices = new List<Vector3>();
        var weights = new List<WaWVertexSkin>();
        var indices = new List<int>();
        var coordinates = new List<Vector2>();
        var triangleTextures = new List<WaWModelTexture?>();
        var partNames = new List<string>();
        int visible = 0, total = 0;
        foreach (Part part in parts)
        {
            int before = visible;
            Append(part);
            if (visible > before)
                partNames.Add(part.Name);
        }
        if (visible == 0)
            return null;
        var mapping = triangleTextures.Any(texture => texture != null)
            ? new ModelTextureMapping(coordinates.ToArray(), triangleTextures.ToArray()) : null;
        return new WaWXAnimMesh(vertices.ToArray(), weights.ToArray(), indices.ToArray(), mapping,
            boneCount, visible, total, partNames.ToArray());

        void Append(Part part)
        {
            WaWModel model = part.Model;
            byte[] zone = part.Zone;
            int start = part.BoneStart;
            var lod = model.Lods.Count == 0 ? new WaWModelLod(0, 0, 0, model.Surfaces.Count) : model.Lods[0];
            var decoded = new Dictionary<WaWModelImage, WaWModelTexture?>();
            total += lod.SurfaceCount;
            for (int i = lod.FirstSurface; i < lod.FirstSurface + lod.SurfaceCount; i++)
            {
                var surface = model.Surfaces[i];
                if (!surface.TryReadMesh(zone, out var positions, out var triangles) ||
                    !surface.TryReadSkin(zone, model.BoneCount, out var influences))
                    continue;
                int first = vertices.Count;
                foreach (var position in positions)
                    vertices.Add(Vector3.Transform(position, part.BindTransform));
                foreach (var weight in influences)
                    weights.Add(new WaWVertexSkin(weight.Bone0 + start, weight.Bone1 + start,
                        weight.Bone2 + start, weight.Bone3 + start, weight.Weights));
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
        }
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

    public void ExportGlb(string path, string name, WaWXAnim clip, WaWXAnimPose pose, WaWXAnimRig rig, bool rootMotion)
    {
        var data = new WaWXAnimGlbMesh(vertices, weights, indices, textures?.Coordinates, textures?.Triangles, PartNames);
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
                WaWXAnimGlb.Write(output, name, clip, pose, rig, data, rootMotion, EncodePng);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static byte[] EncodePng(WaWModelTexture texture)
    {
        using var bitmap = new Bitmap(texture.Width, texture.Height, PixelFormat.Format32bppArgb);
        var bounds = new Rectangle(0, 0, texture.Width, texture.Height);
        var data = bitmap.LockBits(bounds, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            int[] pixels = texture.Pixels.ToArray();
            for (int row = 0; row < texture.Height; row++)
                Marshal.Copy(pixels, row * texture.Width, data.Scan0 + row * data.Stride, texture.Width);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    public void Draw(Graphics graphics, Size size, Vector2 center, float scale, bool interactive)
    {
        renderer.InvalidateProjection();
        renderer.Draw(graphics, projected, indices, [], size, new Vector2(center.X, center.Y),
            new Vector2(size.Width, size.Height) / 2, scale, textures, null, null, interactive);
    }

    public void Dispose() => renderer.Dispose();
}
