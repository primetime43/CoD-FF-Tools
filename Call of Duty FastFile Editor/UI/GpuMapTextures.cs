using FastFileLib;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>One shader resource per distinct material image, independent of the number of placements.</summary>
internal sealed class GpuMapTextures : IDisposable
{
    private readonly Dictionary<WaWBlockTexture, ID3D11ShaderResourceView> _blocks = [];
    private readonly Dictionary<WaWMapCube, ID3D11ShaderResourceView> _cubes = [];

    public void Upload(ID3D11Device device, ID3D11DeviceContext context, WaWMapDetail? detail)
    {
        if (detail == null) return;
        UploadBlocks(detail.Normal);
        UploadBlocks(detail.Specular);
        UploadCube(device, context, detail.Probe);

        void UploadBlocks(WaWBlockTexture? map)
        {
            if (map == null || _blocks.ContainsKey(map)) return;
            using var texture = device.CreateTexture2D(new Texture2DDescription(Format.BC3_UNorm,
                (uint)map.Width, (uint)map.Height, mipLevels: (uint)map.Levels.Length));
            for (int i = 0; i < map.Levels.Length; i++)
            {
                int width = Math.Max(1, map.Width >> i);
                context.UpdateSubresource(map.Levels[i].Span, texture, (uint)i, (uint)((width + 3) / 4 * 16));
            }
            _blocks.Add(map, device.CreateShaderResourceView(texture));
        }
    }

    public ID3D11ShaderResourceView? UploadCube(ID3D11Device device, ID3D11DeviceContext context, WaWMapCube? cube)
    {
        if (cube == null) return null;
        if (_cubes.TryGetValue(cube, out var cached)) return cached;
        const Format format = Format.B8G8R8A8_UNorm;
        using var texture = device.CreateTexture2D(new Texture2DDescription(format, (uint)cube.Size,
            (uint)cube.Size, arraySize: 6, mipLevels: (uint)cube.Levels, miscFlags: ResourceOptionFlags.TextureCube));
        for (int i = 0; i < cube.Faces.Length; i++)
        {
            var face = cube.Faces[i];
            context.UpdateSubresource(face.Pixels.Span, texture, (uint)i, (uint)face.Width * 4);
        }
        return _cubes[cube] = device.CreateShaderResourceView(texture,
            new ShaderResourceViewDescription(ShaderResourceViewDimension.TextureCube, format, 0, (uint)cube.Levels));
    }

    public void Bind(ID3D11DeviceContext context, WaWMapDetail? detail)
    {
        if (detail?.Normal is { } normal) context.PSSetShaderResource(5, _blocks[normal]);
        if (detail?.Specular is { } specular) context.PSSetShaderResource(6, _blocks[specular]);
        if (detail?.Probe is { } probe) context.PSSetShaderResource(7, _cubes[probe]);
    }

    public void Dispose()
    {
        foreach (var view in _blocks.Values) view.Dispose();
        foreach (var view in _cubes.Values) view.Dispose();
    }
}
