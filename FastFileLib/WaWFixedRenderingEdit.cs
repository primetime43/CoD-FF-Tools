namespace FastFileLib;

/// <summary>Fixed-width edits to the PC and Wii material header or an inline texture binding.</summary>
public sealed class WaWFixedRenderingEdit
{
    public int Pool { get; }
    public int Header { get; }
    public int Offset { get; }
    public int Length => _value.Length;
    private readonly Platform _platform;
    private readonly string? _name;
    private readonly int _index;
    private readonly WaWMaterialTexture _binding;
    private readonly byte[] _expected, _value;

    private WaWFixedRenderingEdit(int pool, WaWMaterialDetails material, int index, byte[] value)
    {
        Pool = pool;
        Header = material.Offset;
        _platform = material.NativePlatform;
        _name = material.Name;
        _index = index;
        _value = value;
        if (index >= 0)
        {
            // A fresh walk creates new image objects. Compare the serialized binding without the preview.
            _binding = material.Textures.Entries[index] with { Image = null };
            Offset = _binding.SamplerOffset;
            _expected = [_binding.Sampler];
        }
        else
        {
            Offset = Header + 5;
            var s = material.Settings;
            _expected = [s.SortKey, s.AtlasRows, s.AtlasColumns];
        }
    }

    private static bool Local(WaWMaterialDetails m) => m.NativePlatform is Platform.PC or Platform.Wii &&
        m.Name is { Length: > 0 } name && name[0] != ',';

    public static bool SupportsSamplers(ZoneAssetCatalog catalog, Platform platform) =>
        platform is Platform.PC or Platform.Wii && WaWFixedLayoutSave.Supports(catalog, platform) &&
        !catalog.Entries.Any(e => e.Body?.HasPackedTextures == true);

    public static bool ValidSampler(WaWSamplerState s) => s.Filter != WaWTextureFilter.Unspecified &&
        Enum.IsDefined(s.Filter) && Enum.IsDefined(s.MipFilter);

    public static bool CanEditSampler(WaWMaterialDetails m, WaWMaterialTexture t) =>
        Local(m) && m.Textures is { Pointer: uint.MaxValue, DeclaredCount: > 0 } table &&
        table.Entries.Count == table.DeclaredCount && !t.IsWater && ValidSampler(t.Sampling);

    internal static bool ValidSettings(int key, int rows, int columns) =>
        key is >= 0 and <= 63 && rows is >= 0 and <= 255 && columns is >= 0 and <= 255 && (rows == 0) == (columns == 0);

    public static bool CanEditSettings(WaWMaterialDetails m) => Local(m) &&
        m.States is { Pointer: uint.MaxValue, DeclaredCount: > 0 } table && table.Entries.Count == table.DeclaredCount &&
        ValidSettings(m.Settings.SortKey, m.Settings.AtlasRows, m.Settings.AtlasColumns);

    public static WaWFixedRenderingEdit Sampler(int pool, WaWMaterialDetails m, int index, WaWSamplerState sampler)
    {
        if ((uint)index >= m.Textures.Entries.Count || !CanEditSampler(m, m.Textures.Entries[index]) || !ValidSampler(sampler))
            throw new InvalidDataException("Choose a private binding with a known texture and mip filter.");
        return new(pool, m, index, [sampler.Value]);
    }

    public static WaWFixedRenderingEdit Settings(int pool, WaWMaterialDetails m, int key, int rows, int columns)
    {
        if (!CanEditSettings(m) || !ValidSettings(key, rows, columns))
            throw new InvalidDataException("Use a local material, a sort key from 0 to 63 and atlas dimensions from 1 to 255 or both zero.");
        return new(pool, m, -1, [(byte)key, (byte)rows, (byte)columns]);
    }

    internal bool IsSampler => _index >= 0;

    internal void Check(byte[] zone, Platform platform, WaWMaterialDetails m, bool reopened)
    {
        var expected = reopened ? _value : _expected;
        if (_platform != platform || m.NativePlatform != platform || m.Offset != Header || m.Name != _name ||
            Offset < Header || Offset > m.EndOffset - Length || m.EndOffset > zone.Length ||
            !zone.AsSpan(Offset, Length).SequenceEqual(expected))
            throw new InvalidDataException($"Invalid or stale material at 0x{Header:X}.");
        if (IsSampler)
        {
            bool pc = platform == Platform.PC;
            if ((uint)_index >= m.Textures.Entries.Count || !CanEditSampler(m, m.Textures.Entries[_index]) ||
                Offset < Header + 6 || Offset > m.EndOffset - 10 ||
                FastFileConstants.ReadUInt32(zone, Offset - 6, pc) != _binding.NameHash ||
                FastFileConstants.ReadUInt32(zone, Offset + 6, pc) != _binding.ResourcePointer ||
                zone[Offset + 1] != _binding.Semantic ||
                (m.Textures.Entries[_index] with { Image = null }) != (_binding with { Sampler = expected[0] }))
                throw new InvalidDataException($"Texture binding {_index} changed at 0x{Header:X}.");
        }
        else if (!CanEditSettings(m) || m.Settings.SortKey != expected[0] ||
            m.Settings.AtlasRows != expected[1] || m.Settings.AtlasColumns != expected[2])
            throw new InvalidDataException($"Rendering settings changed at 0x{Header:X}.");
    }

    internal void Write(byte[] zone) => _value.CopyTo(zone, Offset);

    // Return an edit whose precondition matches the editor's updated in-memory zone.
    public WaWFixedRenderingEdit Apply(byte[] zone, Platform platform, ZoneAssetCatalog catalog,
        WaWAssetRange owner, WaWMaterialDetails material)
    {
        if (!WaWFixedLayoutSave.Supports(catalog, platform) || IsSampler && !SupportsSamplers(catalog, platform) ||
            owner.PoolOffset != Pool || owner.MaterialDetails?.Contains(material) != true ||
            !catalog.Entries.Any(e => e.PoolOffset == owner.PoolOffset && e.Body?.StartOffset == owner.StartOffset &&
                e.Body.EndOffset == owner.EndOffset))
            throw new InvalidDataException("The material is read-only or its asset has changed.");
        Check(zone, platform, material, false);
        if (IsSampler)
        {
            var entries = material.Textures.Entries.ToArray();
            entries[_index] = entries[_index] with { Sampler = _value[0] };
            material.Textures = material.Textures with { Entries = Array.AsReadOnly(entries) };
        }
        else
            material.Settings = material.Settings with { SortKey = _value[0], AtlasRows = _value[1], AtlasColumns = _value[2] };
        Write(zone);
        return new(Pool, material, _index, _value);
    }
}
