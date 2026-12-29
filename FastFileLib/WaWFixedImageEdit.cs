namespace FastFileLib;

/// <summary>Encoded face bytes bound to one local image descriptor and the expected working bytes.</summary>
public sealed class WaWFixedImageEdit
{
    private readonly WaWModelImage _image;
    private readonly int _face;
    private readonly byte[] _expected;
    private readonly byte[] _encoded;

    internal WaWFixedImageEdit(WaWModelImage image, int face, byte[] expected, byte[] encoded)
    {
        _image = image;
        _face = face;
        _expected = expected;
        _encoded = encoded;
    }

    internal static void Check(byte[] zone, byte[]? destination, Platform platform,
        IReadOnlyList<WaWAssetRange>? ranges, IReadOnlyCollection<WaWFixedImageEdit>? edits)
    {
        if (edits is not { Count: > 0 }) return;
        if (platform is not (Platform.PC or Platform.Wii) || ranges == null)
            throw new InvalidDataException("Image replacement needs a verified PC or Wii layout.");
        var images = ranges.SelectMany(r => (r.Images ?? []).Select(i => (Asset: r, Image: i)))
            .ToDictionary(pair => pair.Image.HeaderOffset);
        var seen = new HashSet<int>();
        foreach (var edit in edits)
        {
            var image = edit._image;
            int offset = image.GetMipOffset(0, edit._face);
            if (image.NativePlatform != platform || !seen.Add(offset) ||
                !images.TryGetValue(image.HeaderOffset, out var pair) ||
                image.HeaderOffset < pair.Asset.StartOffset || image.EndOffset > pair.Asset.EndOffset ||
                offset < image.HeaderOffset || offset > image.EndOffset - edit._encoded.Length ||
                !edit.Matches(pair.Image, zone, destination == null))
                throw new InvalidDataException($"Missing, changed or duplicate image face at 0x{offset:X}. Reopen the texture.");
            if (destination != null) edit._encoded.CopyTo(destination, offset);
        }
    }

    internal bool Matches(WaWModelImage current, byte[] zone, bool reopened)
    {
        int offset = _image.GetMipOffset(0, _face);
        return current.NativePlatform == _image.NativePlatform && current.HeaderOffset == _image.HeaderOffset &&
            current.EndOffset == _image.EndOffset && current.Name == _image.Name && current.NamePointer == _image.NamePointer &&
            current.Format == _image.Format && current.Pitch == _image.Pitch && current.FaceStride == _image.FaceStride &&
            current.FaceCount == _image.FaceCount && current.IsStreamed == _image.IsStreamed &&
            current.GetMipOffset(0, _face) == offset && current.Mips.SequenceEqual(_image.Mips) &&
            current.CanReplace(zone) && current.ReplacementSize == _encoded.Length &&
            zone.AsSpan(offset, _encoded.Length).SequenceEqual(reopened ? _encoded : _expected);
    }
}
