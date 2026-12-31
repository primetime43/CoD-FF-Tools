namespace FastFileLib;

// Numeric fields follow the T4 state masks, after reading both words in platform byte order.
// Leave unassigned values numeric so they remain distinguishable in reports.
public enum WaWBlendFactor
{
    Disabled, Zero, One, SourceColor, InverseSourceColor, SourceAlpha, InverseSourceAlpha,
    DestinationAlpha, InverseDestinationAlpha, DestinationColor, InverseDestinationColor
}
public enum WaWBlendOperation { Disabled, Add, Subtract, ReverseSubtract, Minimum, Maximum }
public enum WaWCullMode { Unspecified, None, Back, Front }
public enum WaWAlphaTest { Unspecified, GreaterThanZero, Below128, AtLeast128, Disabled }
public static class WaWAlphaTestExtensions
{
    public static bool Passes(this WaWAlphaTest test, uint alpha) => test switch
    {
        WaWAlphaTest.Disabled => true,
        WaWAlphaTest.Below128 => alpha < 128,
        WaWAlphaTest.GreaterThanZero => alpha > 0,
        _ => alpha >= 128
    };
}

public enum WaWDepthTest { Always, Less, Equal, LessOrEqual, Disabled }
public enum WaWPolygonOffset { None, Offset1, Offset2, ShadowMap }
public enum WaWStencilOperation { Keep, Zero, Replace, IncrementSaturate, DecrementSaturate, Invert, Increment, Decrement }
public enum WaWStencilTest { Never, Less, Equal, LessOrEqual, Greater, NotEqual, GreaterOrEqual, Always }

public readonly record struct WaWBlend(WaWBlendFactor Source, WaWBlendFactor Destination, WaWBlendOperation Operation)
{
    internal static WaWBlend Read(uint bits) =>
        new((WaWBlendFactor)(bits & 15), (WaWBlendFactor)(bits >> 4 & 15), (WaWBlendOperation)(bits >> 8 & 7));
}

public readonly record struct WaWStencil(bool Enabled, WaWStencilTest Test, WaWStencilOperation Pass,
    WaWStencilOperation Fail, WaWStencilOperation DepthFail)
{
    internal static WaWStencil Read(bool enabled, uint bits) => new(enabled, (WaWStencilTest)(bits >> 9 & 7),
        (WaWStencilOperation)(bits & 7), (WaWStencilOperation)(bits >> 3 & 7), (WaWStencilOperation)(bits >> 6 & 7));
}

public readonly record struct WaWMaterialStateWords(uint Word0, uint Word1)
{
    public WaWBlend ColorBlend => WaWBlend.Read(Word0);
    public WaWBlend AlphaBlend => WaWBlend.Read(Word0 >> 16);
    public WaWAlphaTest AlphaTest => (Word0 & 0x800) != 0 ? WaWAlphaTest.Disabled : (WaWAlphaTest)(Word0 >> 12 & 3);
    public WaWCullMode Cull => (WaWCullMode)(Word0 >> 14 & 3);
    public bool WriteColor => (Word0 & 0x08000000) != 0;
    public bool WriteAlpha => (Word0 & 0x10000000) != 0;
    public bool Wireframe => (Word0 & 0x80000000) != 0;
    public bool WriteDepth => (Word1 & 1) != 0;
    public WaWDepthTest DepthTest => (Word1 & 2) != 0 ? WaWDepthTest.Disabled : (WaWDepthTest)(Word1 >> 2 & 3);
    public WaWPolygonOffset PolygonOffset => (WaWPolygonOffset)(Word1 >> 4 & 3);
    public WaWStencil FrontStencil => WaWStencil.Read((Word1 & 0x40) != 0, Word1 >> 8);
    public WaWStencil BackStencil => WaWStencil.Read((Word1 & 0x80) != 0, Word1 >> 20);
}

public enum WaWTextureFilter { Unspecified, Nearest, Linear, Anisotropic2x, Anisotropic4x }
public enum WaWMipFilter { Disabled, Nearest, Linear }

public readonly record struct WaWSamplerState(byte Value)
{
    public static WaWSamplerState Create(WaWTextureFilter filter, WaWMipFilter mip, bool clampU, bool clampV, bool clampW)
    {
        if (!Enum.IsDefined(filter) || !Enum.IsDefined(mip))
            throw new InvalidDataException("Select a supported texture and mip filter.");
        return new((byte)((int)filter | ((int)mip << 3) | (clampU ? 0x20 : 0) |
            (clampV ? 0x40 : 0) | (clampW ? 0x80 : 0)));
    }

    public WaWTextureFilter Filter => (WaWTextureFilter)(Value & 7);
    public WaWMipFilter MipFilter => (WaWMipFilter)(Value >> 3 & 3);
    public bool ClampU => (Value & 0x20) != 0;
    public bool ClampV => (Value & 0x40) != 0;
    public bool ClampW => (Value & 0x80) != 0;
}

[Flags]
public enum WaWMaterialFlags : byte
{
    None = 0, CullBack = 1, CullFront = 2, Decal = 4, WritesDepth = 8, UsesDepthBuffer = 16,
    UsesStencilBuffer = 32, CullBackShadow = 64, CullFrontShadow = 128
}

public enum WaWCameraRegion : byte { Lit, Decal, Emissive, None }

public sealed record WaWMaterialSettings(byte GameFlags, byte SortKey, byte AtlasRows, byte AtlasColumns,
    ulong DrawSurface, uint SurfaceTypeBits, uint SurfaceMetadata, WaWMaterialFlags StateFlags, WaWCameraRegion CameraRegion,
    IReadOnlyList<byte> StateIndices)
{
    public int? StateIndex(int slot) =>
        (uint)slot < StateIndices.Count && StateIndices[slot] != 0xFF ? StateIndices[slot] : null;
}
