namespace FastFileLib;

/// <summary>One staged image face, including its mip chain and any local GX palette.</summary>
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
        _original = zone.Slice(Offset, image.ReplacementSize).ToArray();
        _encoded = _original.ToArray();
        Preview = image.EncodeFace(argb, _encoded);
    }

    public WaWFixedImageEdit FixedEdit() => new(_image, Face, _original, _encoded);

    /// <summary>Reuse the editor's undo snapshot after Apply has updated the working zone.</summary>
    public WaWFixedImageEdit StagedEdit(byte[] current)
    {
        if (!_encoded.AsSpan().SequenceEqual(current))
            throw new InvalidDataException("The staged texture does not match the replacement.");
        return new(_image, Face, current, current);
    }

    // Verify the selected face against the live zone before changing any bytes.
    public void Apply(byte[] zone)
    {
        if (_image.NativePlatform is Platform.PC or Platform.Wii)
        {
            var ranges = ZoneAssetCatalog.ReadWaWInlinePreviews(zone, _image.NativePlatform, out var catalog);
            if (!WaWFixedLayoutSave.Supports(catalog, _image.NativePlatform))
                throw new InvalidDataException("Image replacement requires a complete asset walk.");
            WaWFixedImageEdit.Check(zone, zone, _image.NativePlatform, ranges, [FixedEdit()]);
            return;
        }
        var current = VerifiedImages(zone).FirstOrDefault(i => i.HeaderOffset == _image.HeaderOffset);
        if (current == null || !FixedEdit().Matches(current, zone, false))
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
