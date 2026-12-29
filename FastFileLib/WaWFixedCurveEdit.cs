namespace FastFileLib;

/// <summary>Snapshot of one local emitter's samples. Only the curve editor can produce the replacement.</summary>
public sealed class WaWFixedCurveEdit
{
    private readonly byte[] _original, _samples;
    private readonly WaWAssetRange _asset;
    public int Pool => _asset.PoolOffset;
    public int Index { get; }
    public int Offset { get; }
    public int Size => _samples.Length;

    internal WaWFixedCurveEdit(WaWEffectCurves curves)
    {
        (_asset, Offset, _original, _samples) = curves.Snapshot();
        Index = curves.Preview.Index;
        if (!curves.Changed || _asset.Effect!.NativePlatform is not (Platform.PC or Platform.Wii or Platform.Xbox360))
            throw new InvalidDataException("Select a changed Xbox 360, PC or Wii curve.");
    }

    private void Verify(byte[] zone, WaWAssetRange asset, bool staged)
    {
        if (asset.PoolOffset != Pool || asset.Name != _asset.Name || asset.StartOffset != _asset.StartOffset ||
            asset.EndOffset != _asset.EndOffset || !WaWEffectEditor.CanEdit(asset) ||
            asset.Effect!.NativePlatform != _asset.Effect!.NativePlatform || (uint)Index >= asset.Effect.Elements.Count)
            throw new InvalidDataException($"Missing effect for curve at 0x{Offset:X}.");
        var e = asset.Effect.Elements[Index];
        var original = _asset.Effect.Elements[Index];
        if (e.Offset != original.Offset || e.Type != original.Type || e.Group != original.Group ||
            e.AppearanceOffset != original.AppearanceOffset || e.AppearanceCount != original.AppearanceCount ||
            e.VelocityOffset != original.VelocityOffset || e.VelocityCount != original.VelocityCount ||
            Offset > zone.Length - Size || !zone.AsSpan(Offset, Size).SequenceEqual(staged ? _samples : _original))
            throw new InvalidDataException($"The curve at 0x{Offset:X} changed. Reopen the effect.");
    }

    public void Apply(byte[] zone, WaWAssetRange asset)
    {
        Verify(zone, asset, false);
        _samples.CopyTo(zone, Offset);
    }

    internal static void Check(byte[] zone, Platform platform, IReadOnlyList<WaWAssetRange>? previews,
        IReadOnlyCollection<WaWFixedCurveEdit>? edits, bool reopened)
    {
        if (edits is not { Count: > 0 }) return;
        if (previews == null || platform is not (Platform.PC or Platform.Wii or Platform.Xbox360))
            throw new InvalidDataException("This platform does not support curve edits.");
        var effects = previews.Where(r => r.Effect != null).ToDictionary(r => r.PoolOffset);
        var seen = new HashSet<int>();
        foreach (var edit in edits)
        {
            if (!seen.Add(edit.Offset) || !effects.TryGetValue(edit.Pool, out var asset) ||
                asset.Effect!.NativePlatform != platform)
                throw new InvalidDataException($"Missing or duplicate emitter curve at 0x{edit.Offset:X}.");
            // Editor changes are already present in the working zone. Library callers may pass the original.
            if (reopened || edit.Offset <= zone.Length - edit.Size && zone.AsSpan(edit.Offset, edit.Size).SequenceEqual(edit._samples))
                edit.Verify(zone, asset, true);
            else edit.Apply(zone, asset);
        }
    }
}
