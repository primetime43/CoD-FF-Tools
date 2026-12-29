using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Size = System.Drawing.Size;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace Call_of_Duty_FastFile_Editor.UI;

internal readonly record struct PreviewCamera(Size Size, Vector2 Center, Vector2 Origin, float Scale,
    Vector3 Right, Vector3 Down, Vector3 Depth, bool Moving, Vector3? Eye = null)
{
    public bool Fog { get; init; } = true;
    public bool Shadows { get; init; } = true;
    public float WaterTime { get; init; }
    public PreviewHighlight Highlight { get; init; }

    public Vector2 Plane(Vector3 vector) => new(Vector3.Dot(vector, Right), Vector3.Dot(vector, Down));

    public bool TryProjectMarker(Vector3 position, out Vector2 point)
    {
        point = default;
        var relative = position - Eye.GetValueOrDefault();
        float depth = Eye.HasValue ? Vector3.Dot(relative, Depth) : 1;
        if (depth < 1) return false;
        point = Origin + (Plane(relative) - Center) * (Scale / depth);
        return point.X >= -10 && point.Y >= -10 && point.X <= Size.Width + 10 && point.Y <= Size.Height + 10;
    }

    // The screen direction of an off-center perspective axis depends on the pivot.
    public Vector2 AxisDirection(Vector3 relative, float depth, Vector3 axis, out float depthRate)
    {
        depthRate = Eye.HasValue ? Vector3.Dot(axis, Depth) / depth : 0;
        return Plane(axis) - Plane(relative) * depthRate;
    }

    public static bool TryAxisDelta(float pixels, float pixelsPerUnit, float depthRate, out float delta)
    {
        // Invert perspective displacement up to the axis' vanishing point.
        float denominator = pixelsPerUnit - pixels * depthRate;
        delta = pixels / denominator;
        return denominator > 0 && float.IsFinite(delta);
    }

    public FastFileLib.WaWMapRay Ray(System.Drawing.Point point)
    {
        var plane = (new Vector2(point.X + 0.5f, point.Y + 0.5f) - Origin) / Scale + Center;
        Vector3 offset = plane.X * Right + plane.Y * Down;
        // Perspective depth starts at the shader's near plane. In an overview, positive Z faces the viewer.
        return Eye is { } eye ? new(eye, Depth + offset, 1) : new(offset, -Depth, float.NegativeInfinity);
    }
}

/// <summary>Offscreen Direct3D rendering. WinForms draws the editor overlays on the cached result.</summary>
internal sealed class GpuPreviewRenderer : IDisposable
{
    // Matches the Camera registers in Preview.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CameraConstants(Matrix4x4 Basis, Vector4 Eye, Vector4 SunDirection, Vector4 SunColor,
        Vector4 Fog, Vector4 FogColor, Matrix4x4 Shadow, Vector4 Highlight);

    private sealed record Shaders(ReadOnlyMemory<byte> Vertex, ReadOnlyMemory<byte> Shade,
        ReadOnlyMemory<byte> FullScreen, ReadOnlyMemory<byte> Resolve, ReadOnlyMemory<byte> SkyBackground, ReadOnlyMemory<byte> Shadow);

    private static readonly Lazy<Shaders> Programs = new(() =>
    {
        using var stream = typeof(GpuPreviewRenderer).Assembly.GetManifestResourceStream("Preview.hlsl")!;
        using var reader = new StreamReader(stream);
        string code = reader.ReadToEnd();
        ReadOnlyMemory<byte> Compile(string entry, string profile) => Compiler.Compile(code, entry, "Preview.hlsl", profile);
        return new(Compile("Vertex", "vs_5_0"), Compile("Shade", "ps_5_0"),
            Compile("FullScreen", "vs_5_0"), Compile("Resolve", "ps_5_0"), Compile("SkyBackground", "ps_5_0"),
            Compile("Shadow", "ps_5_0"));
    });

    private readonly Stack<IDisposable> _resources = new();
    private readonly Stack<IDisposable> _targets = new();
    private ID3D11Device _device = null!;
    private ID3D11DeviceContext _context = null!;
    private ID3D11VertexShader _vertex = null!, _fullScreen = null!;
    private ID3D11PixelShader _shade = null!, _resolve = null!, _skyBackground = null!;
    private ID3D11Buffer _camera = null!;
    private ID3D11PixelShader _shadow = null!;
    private ID3D11BlendState _blend = null!;
    private ID3D11DepthStencilState _readOnlyDepth = null!;
    private ID3D11RenderTargetView _output = null!, _large = null!;
    private ID3D11ShaderResourceView _samples = null!;
    private ID3D11DepthStencilView _depth = null!, _largeDepth = null!;
    private ID3D11Texture2D _color = null!, _staging = null!;
    private int _factor;
    private Bitmap? _image;
    private PreviewCamera? _lastCamera;
    private GpuPreviewScene? _scene;
    private bool _disabled;

    public string? Failure { get; private set; }

    public Bitmap? Render(PreviewMesh mesh, PreviewCamera camera, bool animated = false)
    {
        if (_disabled || camera.Size.Width <= 0 || camera.Size.Height <= 0 || mesh.Indices.Length == 0)
            return null;
        try
        {
            if (_resources.Count == 0) Initialize();
            if (animated && _scene != null && _scene.Mesh.Positions.Length == mesh.Positions.Length &&
                (_scene.Mesh with { Positions = mesh.Positions }) == mesh)
                _scene.UpdatePose(_context, mesh.Positions);
            else if (_scene?.Mesh != mesh)
            {
                _scene?.Dispose();
                _scene = new GpuPreviewScene(mesh);
                _scene.Upload(_device, _context);
            }
            else if (camera == _lastCamera)
                return _image;

            if (_image?.Size != camera.Size) Resize(camera.Size);
            Draw(camera, _scene);
            ReadBack(_image!);
            _lastCamera = camera;
            return _image;
        }
        catch (Exception ex)
        {
            Failure = ex.Message;
            System.Diagnostics.Trace.TraceWarning($"Direct3D preview unavailable. Using software rendering. {ex}");
            Dispose();
            return null;
        }
    }

    private void Initialize()
    {
        var shaders = Programs.Value;
        _device = Own(D3D11.D3D11CreateDevice(DriverType.Hardware, DeviceCreationFlags.BgraSupport, FeatureLevel.Level_11_0));
        _context = Own(_device.ImmediateContext);
        _vertex = Own(_device.CreateVertexShader(shaders.Vertex.Span));
        _shade = Own(_device.CreatePixelShader(shaders.Shade.Span));
        _fullScreen = Own(_device.CreateVertexShader(shaders.FullScreen.Span));
        _resolve = Own(_device.CreatePixelShader(shaders.Resolve.Span));
        _skyBackground = Own(_device.CreatePixelShader(shaders.SkyBackground.Span));
        _shadow = Own(_device.CreatePixelShader(shaders.Shadow.Span));
        _camera = Own(_device.CreateBuffer((uint)Marshal.SizeOf<CameraConstants>(), BindFlags.ConstantBuffer));
        _blend = Own(_device.CreateBlendState(BlendDescription.AlphaBlend));
        _readOnlyDepth = Own(_device.CreateDepthStencilState(DepthStencilDescription.DepthRead));
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.RSSetState(Own(_device.CreateRasterizerState(RasterizerDescription.CullNone)));
        _context.PSSetSampler(0, Own(_device.CreateSamplerState(SamplerDescription.AnisotropicWrap)));
        _context.PSSetSampler(1, Own(_device.CreateSamplerState(SamplerDescription.LinearClamp)));
        _context.VSSetConstantBuffer(0, _camera);
        _context.PSSetConstantBuffer(0, _camera);

        T Own<T>(T resource) where T : IDisposable
        {
            _resources.Push(resource);
            return resource;
        }
    }

    private void Resize(Size size)
    {
        while (_targets.TryPop(out var target)) target.Dispose();
        uint width = (uint)size.Width, height = (uint)size.Height;
        // Keep the extra color and depth surfaces below 160 MiB on large monitors.
        _factor = 3;
        while (_factor > 1 && ((long)width * height * _factor * _factor > 20_000_000 ||
            Math.Max(width, height) * _factor > 16384)) _factor--;
        const Format format = Format.B8G8R8A8_UNorm;
        _color = Own(_device.CreateTexture2D(new Texture2DDescription(format, width, height,
            mipLevels: 1, bindFlags: BindFlags.RenderTarget)));
        _output = Own(_device.CreateRenderTargetView(_color));
        _depth = MakeDepth(width, height);
        _staging = Own(_device.CreateTexture2D(new Texture2DDescription(format, width, height,
            mipLevels: 1, bindFlags: BindFlags.None, usage: ResourceUsage.Staging, cpuAccessFlags: CpuAccessFlags.Read)));
        _image = Own(new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb));
        if (_factor > 1)
        {
            uint w = width * (uint)_factor, h = height * (uint)_factor;
            using var surface = _device.CreateTexture2D(new Texture2DDescription(format, w, h,
                mipLevels: 1, bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource));
            _large = Own(_device.CreateRenderTargetView(surface));
            _samples = Own(_device.CreateShaderResourceView(surface));
            _largeDepth = MakeDepth(w, h);
        }

        ID3D11DepthStencilView MakeDepth(uint w, uint h)
        {
            using var surface = _device.CreateTexture2D(new Texture2DDescription(Format.D32_Float, w, h,
                mipLevels: 1, bindFlags: BindFlags.DepthStencil));
            return Own(_device.CreateDepthStencilView(surface));
        }

        T Own<T>(T resource) where T : IDisposable
        {
            _targets.Push(resource);
            return resource;
        }
    }

    private void Draw(PreviewCamera camera, GpuPreviewScene scene)
    {
        var (size, center, origin, scale, right, down, depth, moving, eye) = camera;
        int factor = moving ? 1 : _factor;
        var target = factor > 1 ? _large : _output;
        var z = factor > 1 ? _largeDepth : _depth;
        var clip = new Vector2(2f / size.Width, -2f / size.Height);
        var shift = origin * clip + new Vector2(-1, 1);
        var basis = new Matrix4x4(right.X, right.Y, right.Z, center.X, down.X, down.Y, down.Z, center.Y,
            depth.X, depth.Y, depth.Z, scene.DepthScale, clip.X * scale, clip.Y * scale, shift.X, shift.Y);
        var environment = scene.Mesh.Textures?.Environment;
        var sun = environment?.Sun;
        var fog = camera.Fog && eye.HasValue ? environment?.Fog : null;
        var shadow = camera.Shadows ? scene.Shadow : null;
        var constants = new CameraConstants(basis, eye.HasValue ? new Vector4(eye.Value, 1) : Vector4.Zero,
            new Vector4(sun?.Direction ?? Vector3.Zero, camera.WaterTime),
            new Vector4(sun?.Color ?? Vector3.Zero, factor),
            fog == null ? default : new(fog.Start, fog.HalfDistance, fog.HalfHeight, fog.BaseHeight),
            new Vector4(fog?.Color ?? Vector3.Zero, 0), shadow?.Projection ?? default,
            new Vector4(camera.Highlight.Start, camera.Highlight.End, 0, 0));
        if (shadow is { Ready: false })
        {
            var pass = constants with { Eye = new Vector4(0, 0, 0, -1) };
            _context.UpdateSubresource(in pass, _camera);
            _context.OMSetRenderTargets(0, Array.Empty<ID3D11RenderTargetView>(), shadow.Depth);
            _context.OMSetDepthStencilState(null);
            _context.OMSetBlendState(null);
            _context.RSSetViewport(0, 0, GpuSunShadow.Resolution, GpuSunShadow.Resolution);
            _context.ClearDepthStencilView(shadow.Depth, DepthStencilClearFlags.Depth, 1, 0);
            _context.VSSetShader(_vertex);
            _context.PSSetShader(_shadow);
            scene.Draw(_context, _blend, _readOnlyDepth, shadows: true);
            shadow.Ready = true;
        }
        _context.UpdateSubresource(in constants, _camera);
        _context.OMSetRenderTargets(target, z);
        if (shadow != null) _context.PSSetShaderResource(9, shadow.View);
        _context.OMSetDepthStencilState(null);
        _context.OMSetBlendState(null);
        _context.RSSetViewport(0, 0, size.Width * factor, size.Height * factor);
        var bg = CollisionSurfaceRenderer.Background;
        _context.ClearRenderTargetView(target, new Color4(bg.R / 255f, bg.G / 255f, bg.B / 255f, 1));
        _context.ClearDepthStencilView(z, DepthStencilClearFlags.Depth, 1, 0);
        if (eye.HasValue && scene.SkyCube is { } sky)
        {
            _context.PSSetShaderResource(8, sky);
            _context.OMSetDepthStencilState(_readOnlyDepth);
            _context.VSSetShader(_fullScreen);
            _context.PSSetShader(_skyBackground);
            _context.Draw(3, 0);
            _context.OMSetDepthStencilState(null);
        }
        _context.VSSetShader(_vertex);
        _context.PSSetShader(_shade);
        if (eye.HasValue && scene.Sky is { } dome)
        {
            dome.Draw(_context, _blend, _readOnlyDepth);
            _context.OMSetDepthStencilState(null);
            _context.OMSetBlendState(null);
        }
        scene.Draw(_context, _blend, _readOnlyDepth);
        if (factor > 1)
        {
            basis.M11 = factor;
            constants = constants with { Basis = basis };
            _context.UpdateSubresource(in constants, _camera);
            _context.OMSetRenderTargets(_output, null);
            _context.OMSetBlendState(null);
            _context.RSSetViewport(0, 0, size.Width, size.Height);
            _context.VSSetShader(_fullScreen);
            _context.PSSetShader(_resolve);
            _context.PSSetShaderResource(3, _samples);
            _context.Draw(3, 0);
        }
        for (uint slot = 3; slot <= 9; slot++) _context.PSUnsetShaderResource(slot);
        _context.UnsetRenderTargets();
    }

    private void ReadBack(Bitmap image)
    {
        _context.CopyResource(_staging, _color);
        var mapped = _context.Map(_staging, 0, MapMode.Read, MapFlags.None);
        try
        {
            if (mapped.DataPointer == IntPtr.Zero || mapped.RowPitch < image.Width * 4)
                throw new InvalidOperationException("The GPU returned an incomplete preview frame.");
            var bits = image.LockBits(new System.Drawing.Rectangle(0, 0, image.Width, image.Height),
                ImageLockMode.WriteOnly, image.PixelFormat);
            try
            {
                for (int y = 0; y < image.Height; y++)
                    CopyMemory(bits.Scan0 + y * bits.Stride, mapped.DataPointer + y * (int)mapped.RowPitch, (nuint)image.Width * 4);
            }
            finally { image.UnlockBits(bits); }
        }
        finally { _context.Unmap(_staging, 0); }
    }

    [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
    private static extern void CopyMemory(IntPtr destination, IntPtr source, nuint bytes);

    public void Dispose()
    {
        _disabled = true;
        _scene?.Dispose();
        _scene = null;
        while (_targets.TryPop(out var target)) target.Dispose();
        while (_resources.TryPop(out var resource)) resource.Dispose();
    }
}
