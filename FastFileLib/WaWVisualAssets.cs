using System.Numerics;

namespace FastFileLib;

/// <summary>Only replace data streams owned by a verified, matching target definition.</summary>
internal sealed class WaWVisualAssets
{
    private readonly byte[] _zone;
    private readonly ILookup<string, WaWModelImage> _images;
    private readonly ILookup<string, WaWAssetRange> _models;

    internal WaWVisualAssets(byte[] zone, Platform platform, IReadOnlyList<WaWAssetRange> ranges)
    {
        _zone = zone;
        _images = ranges.SelectMany(r => r.Images ?? []).Where(i => !string.IsNullOrEmpty(i.Name) &&
                i.CanReplace(zone)).DistinctBy(i => i.HeaderOffset)
            .ToLookup(i => i.Name!, StringComparer.OrdinalIgnoreCase);
        _models = ranges.Where(r => platform is Platform.PS3 or Platform.Xbox360 &&
                r.Model != null && r.Name is { Length: > 0 } name && !name.StartsWith(','))
            .ToLookup(r => r.Name!, StringComparer.OrdinalIgnoreCase);
    }

    internal bool Includes(string type, string name) =>
        type == "image" && _images.Contains(name) || type == "xmodel" && _models.Contains(name);

    internal sealed record Transfer(WaWImportItem Item, Action Apply, Func<WaWVisualAssets, bool> Verify);

    internal List<Transfer> Compare(WaWVisualAssets? target, WaWBlock4Relocation trace, List<string> skipped, ref int identical)
    {
        var transfers = new List<Transfer>();
        foreach (var source in _images)
        {
            string name = source.Key;
            var matches = target?._images[name].ToArray();
            if (target == null || matches is not [var destination] || source.Count() != 1)
            {
                skipped.Add($"image · requires one local, writable image on each platform · {name}");
                continue;
            }
            var image = source.First();
            if (image.Width != destination.Width || image.Height != destination.Height ||
                image.FaceCount != destination.FaceCount)
            {
                skipped.Add($"image · different dimensions or face count · {name}");
                continue;
            }
            var faces = new List<(int Face, byte[] Data)>();
            bool complete = true;
            for (int face = 0; face < image.FaceCount; face++)
            {
                var before = target._zone.AsSpan(destination.GetMipOffset(0, face), destination.ReplacementSize);
                byte[] data;
                if (image.NativePlatform == destination.NativePlatform && image.Format == destination.Format &&
                    image.Pitch == destination.Pitch && image.Mips.SequenceEqual(destination.Mips))
                    data = _zone.AsSpan(image.GetMipOffset(0, face), image.ReplacementSize).ToArray();
                else
                {
                    if (image.DecodeMip(_zone, 0, face) is not { } pixels ||
                        destination.DecodeMip(target._zone, 0, face) is not { } original)
                    {
                        complete = false;
                        break;
                    }
                    if (pixels.Pixels.Span.SequenceEqual(original.Pixels.Span))
                        continue;
                    data = before.ToArray();
                    destination.EncodeFace(pixels.Pixels.Span, data);
                }
                if (!before.SequenceEqual(data)) faces.Add((face, data));
            }
            if (!complete)
            {
                skipped.Add($"image · incomplete face data · {name}");
                continue;
            }
            if (faces.Count == 0) { identical++; continue; }
            transfers.Add(new(new("image", name, false) { Selected = false },
                () =>
                {
                    foreach (var (face, data) in faces)
                        data.CopyTo(target._zone, destination.GetMipOffset(0, face));
                },
                saved => saved._images[name].ToArray() is [var current] && current.Format == destination.Format &&
                    current.Mips.SequenceEqual(destination.Mips) && current.FaceCount == destination.FaceCount &&
                    faces.All(f => saved._zone.AsSpan(current.GetMipOffset(0, f.Face), current.ReplacementSize).SequenceEqual(f.Data))));
        }
        foreach (var source in _models)
        {
            string name = source.Key;
            var matches = target?._models[name].ToArray();
            if (target == null || matches is not [var destination] || source.Count() != 1)
            {
                skipped.Add($"xmodel · requires one matching console model · {name}");
                continue;
            }
            var streams = new List<(int Relative, byte[] Data)>();
            var reason = CompareMesh(source.First().Model!, target._zone, destination, trace, streams);
            if (reason != null) skipped.Add($"xmodel · {reason} · {name}");
            else if (streams.Count == 0) identical++;
            else transfers.Add(new(new("xmodel", name, false) { Selected = false },
                () =>
                {
                    foreach (var (relative, data) in streams)
                        data.CopyTo(target._zone, destination.StartOffset + relative);
                },
                saved => saved._models[name].ToArray() is [var current] &&
                    streams.All(s => saved._zone.AsSpan(current.StartOffset + s.Relative, s.Data.Length).SequenceEqual(s.Data))));
        }
        return transfers;
    }

    // Xbox interleaves the two big-endian vertex streams. PS3 stores them separately.
    // Leave the fourth position word, indices, skinning, materials and collision with the target.
    private string? CompareMesh(WaWModel source, byte[] zone, WaWAssetRange range, WaWBlock4Relocation trace,
        List<(int Relative, byte[] Data)> streams)
    {
        var target = range.Model!;
        if (source.Surfaces.Count == 0 || target.Surfaces.Count != source.Surfaces.Count ||
            source.BoneCount != target.BoneCount || source.RootCount != target.RootCount ||
            !source.Lods.Select(l => (l.FirstSurface, l.SurfaceCount))
                .SequenceEqual(target.Lods.Select(l => (l.FirstSurface, l.SurfaceCount))))
            return "different LOD or skeleton layout";
        var bones = source.ReadBones(_zone);
        var other = target.ReadBones(zone);
        if (bones.Length != source.BoneCount || other.Length != bones.Length ||
            bones.Where((b, i) => b.Name == null || b.Name != other[i].Name || b.Parent != other[i].Parent ||
                i >= source.RootCount && (b.Parent == null || b.Position == null || b.BindRotation == null) ||
                b.Position != other[i].Position || b.BindRotation != other[i].BindRotation).Any())
            return "different or unresolved bind pose";

        for (int i = 0; i < source.Surfaces.Count; i++)
        {
            var a = source.Surfaces[i];
            var b = target.Surfaces[i];
            if (a.VertexCount != b.VertexCount || !a.TryReadMesh(_zone, out _, out var indices) ||
                !b.TryReadMesh(zone, out _, out var existing) || !indices.AsSpan().SequenceEqual(existing) ||
                !a.TryReadSkin(_zone, bones.Length, out var skin) || !b.TryReadSkin(zone, bones.Length, out var weights) ||
                !skin.AsSpan().SequenceEqual(weights)) return "incompatible topology or skin weights";

            int length = b.VertexCount * b.VertexStride;
            if (!Local(b.PositionOffset) || !b.Interleaved && !Local(b.SecondaryVertexOffset))
                return "nonlocal or shared vertex data";
            byte[] positions = zone.AsSpan(b.PositionOffset, length).ToArray();
            byte[] attributes = b.Interleaved ? positions : zone.AsSpan(b.SecondaryVertexOffset, length).ToArray();
            for (int j = 0; j < b.VertexCount; j++)
            {
                if (!a.TryReadVertex(_zone, j, out var vertex) || !float.IsFinite(vertex.UV.LengthSquared()) ||
                    !b.TryReadVertex(zone, j, out var prior)) return "invalid vertex attributes";
                var p = vertex.Position;
                if (p != prior.Position && (Vector3.Clamp(p, target.Bounds.Min, target.Bounds.Max) != p ||
                    !float.IsFinite(target.Radius) || p.Length() > target.Radius)) return "outside target bounds";
                _zone.AsSpan(a.PositionOffset + j * a.VertexStride, 12).CopyTo(positions.AsSpan(j * b.VertexStride));
                _zone.AsSpan(a.SecondaryVertexOffset + j * a.VertexStride, 16)
                    .CopyTo(attributes.AsSpan(j * b.VertexStride + (b.Interleaved ? 16 : 0)));
            }
            Add(b.PositionOffset, positions);
            if (!b.Interleaved) Add(b.SecondaryVertexOffset, attributes);

            bool Local(int offset) => offset >= range.StartOffset && offset <= range.EndOffset - length &&
                !trace.SharedVertices.Contains(offset);
            void Add(int offset, byte[] data)
            {
                if (!zone.AsSpan(offset, length).SequenceEqual(data))
                    streams.Add((offset - range.StartOffset, data));
            }
        }
        return null;
    }
}
