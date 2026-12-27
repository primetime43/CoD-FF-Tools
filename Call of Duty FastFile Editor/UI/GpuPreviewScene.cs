using System.Numerics;
using System.Runtime.InteropServices;
using FastFileLib;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Call_of_Duty_FastFile_Editor.UI;

internal readonly record struct PreviewMesh(Vector3[] Positions, int[] Indices, int[] Colors,
    ModelTextureMapping? Textures, ModelTextureMapping? Lightmaps, ModelBakedLighting? Lighting);

/// <summary>GPU resources for one mesh and its current material bindings.</summary>
internal sealed class GpuPreviewScene : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Attributes(Vector2 Uv, Vector2 LightUv, float Alpha);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Face(int A, int B, int C, int Color, int Light, int Flags);

    private readonly record struct Material(WaWModelTexture? Diffuse, WaWModelTexture? Light);
    private readonly record struct Batch(int First, int Count, Material Material, bool Blend);

    private readonly List<Batch> _batches = [];
    private readonly Dictionary<WaWModelTexture, ID3D11ShaderResourceView> _images = [];
    private readonly List<ID3D11ShaderResourceView> _streams = [];
    private readonly List<ID3D11ShaderResourceView> _faceViews = [];
    private ID3D11Buffer? _positions;

    public PreviewMesh Mesh { get; }
    public float DepthScale { get; private set; }

    public GpuPreviewScene(PreviewMesh mesh)
    {
        Mesh = mesh;
    }

    public void Upload(ID3D11Device device, ID3D11DeviceContext context)
    {
        var (positions, indices, colors, textures, lightmaps, lighting) = Mesh;
        var layers = textures?.Layers;
        var attributes = new Attributes[positions.Length];
        for (int i = 0; i < attributes.Length; i++)
        {
            var uv = textures == null ? default : textures.Coordinates[i];
            var lightUv = lightmaps != null && i < lightmaps.Coordinates.Length ? lightmaps.Coordinates[i] : default;
            float alpha = layers != null && i < layers.VertexAlpha.Length ? layers.VertexAlpha[i] / 255f : 1;
            attributes[i] = new(uv, lightUv, alpha);
        }

        _positions = CreateStream(device, positions.AsSpan());
        using var attributeBuffer = CreateStream(device, attributes.AsSpan());
        UpdateDepthScale();

        // Reduce texture switches for opaque triangles. Keep the original layer order for blending.
        var opaque = new Dictionary<Material, List<Face>>();
        var faces = new List<Face>(indices.Length / 3 + (layers?.Water.Length ?? 0));
        int nextBlend = 0;
        for (int triangle = 0; triangle < indices.Length / 3; triangle++)
        {
            if (layers != null && nextBlend < layers.BlendTriangles.Length && layers.BlendTriangles[nextBlend] == triangle)
            {
                nextBlend++;
                continue;
            }
            Append(triangle, false);
        }
        foreach (var (material, group) in opaque)
        {
            _batches.Add(new(faces.Count, group.Count, material, false));
            faces.AddRange(group);
        }
        if (layers != null)
        {
            foreach (int triangle in layers.BlendTriangles)
                Append(triangle, true);
            if (layers.Water.Length > 0)
            {
                _batches.Add(new(faces.Count, layers.Water.Length, default, true));
                foreach (var water in layers.Water)
                    faces.Add(new(water.A, water.B, water.C, water.Argb, 0, 8));
            }
        }
        // SV_VertexID starts at zero on each non-indexed draw. Give each
        // material a view of its own range within the shared triangle buffer.
        using var faceBuffer = device.CreateBuffer(CollectionsMarshal.AsSpan(faces), BindFlags.ShaderResource,
            miscFlags: ResourceOptionFlags.BufferStructured, structureByteStride: (uint)Marshal.SizeOf<Face>());
        foreach (var batch in _batches)
        {
            var view = new ShaderResourceViewDescription(faceBuffer, Format.Unknown, (uint)batch.First, (uint)batch.Count);
            _faceViews.Add(device.CreateShaderResourceView(faceBuffer, view));
            UploadTexture(batch.Material.Diffuse);
            UploadTexture(batch.Material.Light);
        }

        void Append(int triangle, bool blend)
        {
            int index = triangle * 3;
            int a = indices[index], b = indices[index + 1], c = indices[index + 2];
            if ((uint)a >= positions.Length || (uint)b >= positions.Length || (uint)c >= positions.Length)
                return;
            int offset = triangle - (lighting?.FirstTriangle ?? 0);
            int light = lighting != null && (uint)offset < lighting.Colors.Length ? lighting.Colors[offset] : 0;
            var diffuse = textures?.Triangles[triangle];
            var atlas = lightmaps != null && triangle < lightmaps.Triangles.Length ? lightmaps.Triangles[triangle] : null;
            var material = new Material(diffuse, atlas);
            int flags = (diffuse != null ? 1 : 0) | (atlas != null ? 2 : 0) | (blend ? 4 : 0);
            var face = new Face(a, b, c, colors.Length > 0 ? colors[triangle] : 0, light, flags);
            if (!blend)
            {
                if (!opaque.TryGetValue(material, out var group)) opaque.Add(material, group = []);
                group.Add(face);
                return;
            }
            if (_batches.Count > 0 && _batches[^1] is { Blend: true } previous && previous.Material == material)
                _batches[^1] = previous with { Count = previous.Count + 1 };
            else
                _batches.Add(new(faces.Count, 1, material, true));
            faces.Add(face);
        }

        void UploadTexture(WaWModelTexture? image)
        {
            if (image == null || _images.ContainsKey(image)) return;
            var levels = image.MipLevels;
            // D3D rounds odd dimensions down. Only submit compatible game mip levels.
            int count = 1;
            while (count < levels.Length && levels[count].Width == Math.Max(1, image.Width >> count) &&
                levels[count].Height == Math.Max(1, image.Height >> count)) count++;
            using var texture = device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm,
                (uint)image.Width, (uint)image.Height, mipLevels: (uint)count));
            for (int i = 0; i < count; i++)
                context.UpdateSubresource(levels[i].Pixels.Span, texture, (uint)i, (uint)levels[i].Width * 4);
            _images.Add(image, device.CreateShaderResourceView(texture));
        }
    }

    private ID3D11Buffer CreateStream<T>(ID3D11Device device, Span<T> data) where T : unmanaged
    {
        var buffer = device.CreateBuffer(data, BindFlags.ShaderResource, miscFlags: ResourceOptionFlags.BufferStructured,
            structureByteStride: (uint)Marshal.SizeOf<T>());
        try
        {
            _streams.Add(device.CreateShaderResourceView(buffer));
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    private void UpdateDepthScale()
    {
        float maxSquared = 1;
        foreach (var position in Mesh.Positions)
        {
            float squared = position.LengthSquared();
            if (float.IsFinite(squared)) maxSquared = Math.Max(maxSquared, squared);
        }
        DepthScale = 0.49f / MathF.Sqrt(maxSquared);
    }

    public void UpdatePose(ID3D11DeviceContext context)
    {
        context.UpdateSubresource(Mesh.Positions, _positions!);
        UpdateDepthScale();
    }

    public void Draw(ID3D11DeviceContext context, ID3D11BlendState blend, ID3D11DepthStencilState readOnlyDepth)
    {
        for (int i = 0; i < _streams.Count; i++) context.VSSetShaderResource((uint)i, _streams[i]);
        bool blending = false;
        for (int i = 0; i < _batches.Count; i++)
        {
            var batch = _batches[i];
            if (batch.Blend && !blending)
            {
                context.OMSetBlendState(blend);
                context.OMSetDepthStencilState(readOnlyDepth);
                blending = true;
            }
            if (batch.Material.Diffuse is { } diffuse) context.PSSetShaderResource(3, _images[diffuse]);
            if (batch.Material.Light is { } light) context.PSSetShaderResource(4, _images[light]);
            context.VSSetShaderResource(2, _faceViews[i]);
            context.Draw((uint)batch.Count * 3, 0);
        }
    }

    public void Dispose()
    {
        foreach (var texture in _images.Values) texture.Dispose();
        foreach (var view in _faceViews) view.Dispose();
        foreach (var stream in _streams) stream.Dispose();
        _positions?.Dispose();
    }
}
