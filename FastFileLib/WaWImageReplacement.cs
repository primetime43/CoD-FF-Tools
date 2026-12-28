namespace FastFileLib;

/// <summary>One staged PS3 image face, excluding alignment padding.</summary>
public sealed class WaWImageReplacement
{
    private readonly byte[] _original;
    private readonly byte[] _encoded;
    private readonly WaWModelImage _image;
    public int Face { get; }
    public string? Name => _image.Name;
    public int Offset => _image.GetMipOffset(0, Face);
    public int Size => _encoded.Length;
    public WaWModelTexture Preview { get; }
    public bool HasChanges => !_encoded.AsSpan().SequenceEqual(_original);

    public WaWImageReplacement(ReadOnlySpan<byte> zone, WaWModelImage image, int face,
        int width, int height, ReadOnlySpan<int> argb)
    {
        if (!image.CanReplace(zone) || (uint)face >= image.FaceCount)
            throw new InvalidDataException("Select a local image with a complete, supported mip chain.");
        if (width != image.Width || height != image.Height || argb.Length != width * height)
            throw new InvalidDataException($"This texture requires a {image.Width} × {image.Height} image.");
        _image = image;
        Face = face;
        _original = zone.Slice(Offset, image.ChainSize).ToArray();
        _encoded = _original.ToArray();
        Preview = image.EncodeFace(argb, _encoded);
    }

    // Verify the selected face against the live zone before changing any bytes.
    public void Apply(byte[] zone)
    {
        var current = VerifiedImages(zone).FirstOrDefault(i => i.HeaderOffset == _image.HeaderOffset);
        if (current == null || !current.CanReplace(zone) || current.Name != _image.Name ||
            current.Format != _image.Format || current.Pitch != _image.Pitch ||
            current.FaceCount != _image.FaceCount || current.IsStreamed != _image.IsStreamed ||
            current.GetMipOffset(0, Face) != Offset || !current.Mips.SequenceEqual(_image.Mips) ||
            !zone.AsSpan(Offset, Size).SequenceEqual(_original))
            throw new InvalidDataException("The image or its layout has changed. Reopen the texture before replacing it.");
        _encoded.CopyTo(zone, Offset);
    }

    internal static IEnumerable<WaWModelImage> VerifiedImages(byte[] zone)
    {
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        if (structure.Issues.FirstOrDefault(i => i.Severity != WaWValidationSeverity.Warning) is { } issue)
            throw new InvalidDataException(issue.Message);
        if (references == null) throw new InvalidDataException("A verified WaW PS3 zone is required.");
        return references.AssetRanges.SelectMany(a => a.Images ?? []);
    }
}
