using System.Numerics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Static depth from the sun, fitted to the map's shadow casters and reused across camera moves.</summary>
internal sealed class GpuSunShadow : IDisposable
{
    public const int Resolution = 2048;
    public Matrix4x4 Projection { get; }
    public ID3D11ShaderResourceView View { get; }
    public ID3D11DepthStencilView Depth { get; }
    public bool Ready { get; set; }

    private GpuSunShadow(ID3D11Device device, Matrix4x4 projection)
    {
        Projection = projection;
        using var map = device.CreateTexture2D(new Texture2DDescription(Format.R32_Typeless, Resolution, Resolution,
            mipLevels: 1, bindFlags: BindFlags.DepthStencil | BindFlags.ShaderResource));
        Depth = device.CreateDepthStencilView(map, new DepthStencilViewDescription(DepthStencilViewDimension.Texture2D, Format.D32_Float));
        try
        {
            View = device.CreateShaderResourceView(map,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32_Float, 0, 1));
        }
        catch { Depth.Dispose(); throw; }
    }

    public static GpuSunShadow? Create(ID3D11Device device, PreviewMesh mesh)
    {
        if (mesh.Textures?.Environment is not { Sun: { } sun } env) return null;
        Vector3 z = -Vector3.Normalize(sun.Direction);
        Vector3 x = Vector3.Normalize(Vector3.Cross(z, Math.Abs(z.Z) > 0.99f ? Vector3.UnitY : Vector3.UnitZ));
        Vector3 y = Vector3.Cross(z, x);
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            if (!env.ShadowCasters[i / 3]) continue;
            Include(mesh.Indices[i]);
            Include(mesh.Indices[i + 1]);
            Include(mesh.Indices[i + 2]);
        }
        foreach (int index in env.ShadowIndices) Include(index);
        if (!float.IsFinite(min.X)) return null;
        min -= new Vector3(8, 8, 64);
        max += new Vector3(8, 8, 2048);
        Vector3 scale = Vector3.One / (max - min);
        Vector3 offset = -min * scale;
        x *= scale.X;
        y *= scale.Y;
        z *= scale.Z;
        return new(device, new Matrix4x4(x.X, x.Y, x.Z, offset.X, y.X, y.Y, y.Z, offset.Y,
            z.X, z.Y, z.Z, offset.Z, 1f / Resolution, scale.Z, 0, 0));

        void Include(int index)
        {
            Vector3 p = mesh.Positions[index];
            Vector3 q = new(Vector3.Dot(x, p), Vector3.Dot(y, p), Vector3.Dot(z, p));
            min = Vector3.Min(min, q);
            max = Vector3.Max(max, q);
        }
    }

    public void Dispose()
    {
        Depth.Dispose();
        View.Dispose();
    }
}
