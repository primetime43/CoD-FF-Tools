using System.Numerics;
using System.Text;

namespace FastFileLib;

/// <summary>Extra material channels for the PS3 rendered map. DXT5 blocks stay compressed.</summary>
public sealed record WaWBlockTexture(int Width, int Height, ReadOnlyMemory<byte>[] Levels);
public sealed record WaWMapCube(int Size, int Levels, WaWModelTexture[] Faces);
public sealed record WaWMapDetail(WaWBlockTexture? Normal, WaWBlockTexture? Specular, WaWMapCube? Probe,
    WaWAlphaTest AlphaTest = WaWAlphaTest.Unspecified, WaWWaterDetail? Water = null)
{
    public WaWModelTexture? NormalPixels { get; init; }
    public WaWModelTexture? SpecularPixels { get; init; }
    public bool Glass { get; init; }
    public bool ReflectiveWater { get; init; }
}
public sealed record WaWWaterDetail(Vector2 Scroll0, Vector2 Scroll1, Vector2 Scroll2, WaWModelTexture? Foam);
public sealed record WaWSkyMesh(Vector3[] Positions, Vector2[] Coordinates, byte[] Alpha,
    int[] Indices, WaWModelTexture?[] Textures);

public sealed record WaWMapEnvironment
{
    public WaWSkyMesh? Sky { get; private init; }
    public WaWMapCube? SkyCube { get; private init; }
    public WaWPrimaryLight? Sun { get; private init; }
    public WaWMapFog? Fog { get; private init; }
    public int[] ShadowIndices { get; private init; } = [];
    public bool[] ShadowCasters { get; private init; } = [];
    public WaWMapDetail?[] Triangles { get; private init; } = [];
    public WaWMapDetail?[] Water { get; private init; } = [];

    public WaWMapEnvironment WithSun(WaWPrimaryLight light) => this with { Sun = light };

    public static WaWMapEnvironment Read(WaWGraphicsWorld world, WaWMapScene scene, byte[] zone,
        IReadOnlyList<WaWAssetRange> ranges, IReadOnlyList<WaWPrimaryLight> lights, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var blocks = new Dictionary<WaWModelImage, WaWBlockTexture?>();
        var cubes = new Dictionary<WaWModelImage, WaWMapCube?>();
        var skyCube = Cube(world.Data?.SkyImage);
        var materials = new Dictionary<(WaWMaterialDetails, int), WaWMapDetail?>();
        var waterDetails = new Dictionary<WaWMaterialDetails, WaWWaterDetail>();
        var triangles = new WaWMapDetail?[scene.AllIndices.Length / 3];
        foreach (var range in scene.MaterialRanges)
        {
            token.ThrowIfCancellationRequested();
            var detail = Detail(range.Material, range.ReflectionProbeIndex);
            Array.Fill(triangles, detail, range.FirstTriangle, range.TriangleCount);
        }
        var water = scene.Layers?.Water ?? [];
        var sun = lights.FirstOrDefault(light => light.Type == 1);
        var casters = new bool[scene.AllIndices.Length / 3];
        if (sun.Type == 1 && world.Data is { } data && (uint)sun.Index < data.Shadows.Count)
        {
            var shadow = data.Shadows[sun.Index];
            var models = Indices(shadow.Models);
            var surfaces = Indices(shadow.Surfaces);
            foreach (var range in scene.MaterialRanges)
                if (surfaces.Contains(range.WorldSurface))
                    Array.Fill(casters, true, range.FirstTriangle, range.TriangleCount);
            foreach (var prop in scene.Props)
                if (models.Contains(prop.ModelIndex))
                    Array.Fill(casters, true, scene.WorldIndices.Length / 3 + prop.FirstTriangle, prop.TriangleCount);

            HashSet<int> Indices(WaWMapTable<ushort> table)
            {
                var result = new HashSet<int>();
                for (int i = 0; i < table.Count; i++) result.Add(table.Read(zone, i));
                return result;
            }
        }
        string? mapName = ranges.FirstOrDefault(r => r.GraphicsWorld == world).Name;
        return new WaWMapEnvironment
        {
            Fog = WaWMapFog.Read(mapName, zone, ranges),
            ShadowIndices = scene.ShadowIndices,
            ShadowCasters = casters,
            Sky = ReadSky(world.Data?.SkyBoxModel, zone, ranges, token),
            SkyCube = skyCube,
            Sun = sun.Direction.LengthSquared() is > 0.5f and < 1.5f && float.IsFinite(sun.Color.LengthSquared()) ? sun : null,
            Triangles = triangles,
            Water = Array.ConvertAll(water, w => Detail(w.Material, w.ReflectionProbeIndex))
        };

        WaWMapDetail? Detail(WaWMaterialDetails? material, int index)
        {
            if (material == null) return null;
            if (materials.TryGetValue((material, index), out var cached)) return cached;
            var normal = Channel(material, 5);
            var specular = Channel(material, 8);
            var technique = material.TechniqueSetName?.TrimStart(',');
            bool water = technique is "wc_water_dynamic" or "wc_water" or "w_water";
            // The ocean extends far beyond the local probes. Avoid seams at probe boundaries.
            var probe = technique == "wc_water_dynamic" ? skyCube : null;
            if (probe == null && (specular != null || water) && index > 0 && index < world.ReflectionProbes.Count)
                probe = Cube(world.ReflectionProbes[index].Image);
            if (water) probe ??= skyCube;
            // Slot 4 is the base color pass. Depth and shadow passes often have different tests.
            var alpha = material.Settings.StateIndex(4) is int slot && slot < material.States.Entries.Count
                ? material.States.Entries[slot].Words?.AlphaTest ?? WaWAlphaTest.Unspecified : WaWAlphaTest.Unspecified;
            WaWWaterDetail? flow = null;
            if (water && !waterDetails.TryGetValue(material, out flow))
            {
                var foam = technique == "wc_water_dynamic" ? material.Textures.Entries
                    .FirstOrDefault(t => t.Semantic == 2).Image?.DecodeBaseMip(zone) : null;
                waterDetails[material] = flow = new(Scroll("waterScroll0"), Scroll("waterScroll1"), Scroll("waterScroll2"), foam);
            }
            return materials[(material, index)] = new(normal, specular, probe, alpha, flow);

            Vector2 Scroll(string name)
            {
                var value = material.Constants.Entries.FirstOrDefault(c => c.Name == name).Value;
                return float.IsFinite(value.X) && float.IsFinite(value.Y) ? new(value.X, value.Y) : Vector2.Zero;
            }
        }

        WaWBlockTexture? Channel(WaWMaterialDetails material, int semantic)
        {
            var image = material.Textures.Entries.FirstOrDefault(t => t.Semantic == semantic).Image;
            if (image is not { Format: 0x88, IsCubemap: false, FileOffset: >= 0, Depth: 1 } ||
                image.Width % 4 != 0 || image.Height % 4 != 0) return null;
            if (blocks.TryGetValue(image, out var cached)) return cached;
            if (!image.CanDecodeAllLevels(zone)) return blocks[image] = null;

            var levels = new List<ReadOnlyMemory<byte>>();
            foreach (var mip in image.Mips)
            {
                int level = levels.Count;
                if (mip.Width != Math.Max(1, image.Width >> level) || mip.Height != Math.Max(1, image.Height >> level) ||
                    mip.Size != ((mip.Width + 3) / 4) * ((mip.Height + 3) / 4) * 16) break;
                levels.Add(zone.AsMemory(image.GetMipOffset(level), (int)mip.Size));
                if (mip.Width == 1 && mip.Height == 1) break;
            }
            return blocks[image] = levels.Count == 0 ? null : new(image.Width, image.Height, levels.ToArray());
        }

        WaWMapCube? Cube(WaWModelImage? image)
        {
            if (image is not { IsCubemap: true, FileOffset: >= 0 } || image.Width != image.Height) return null;
            if (cubes.TryGetValue(image, out var cached)) return cached;
            return cubes[image] = DecodeCube(image, zone, token);
        }
    }

    public static WaWMapEnvironment FromSky(WaWMapCube sky, int triangles) =>
        new() { SkyCube = sky, Triangles = new WaWMapDetail?[triangles] };

    public static WaWMapEnvironment FromSurfaces(WaWMapCube? sky, WaWPrimaryLight? sun,
        WaWMapDetail?[] triangles, bool[] casters)
    {
        if (triangles.Length != casters.Length) throw new ArgumentException("Shadow and material counts differ.");
        return new() { SkyCube = sky, Sun = sun, Triangles = triangles, ShadowCasters = casters };
    }

    public static WaWMapCube? DecodeCube(WaWModelImage image, byte[] zone, CancellationToken token)
    {
        if (!image.IsCubemap || image.Width != image.Height || image.Mips.Count == 0) return null;
        var faces = new WaWModelTexture[6 * image.Mips.Count];
        for (int face = 0; face < 6; face++)
        for (int level = 0; level < image.Mips.Count; level++)
        {
            token.ThrowIfCancellationRequested();
            int size = Math.Max(1, image.Width >> level);
            if (image.DecodeMip(zone, level, face) is not { } texture || texture.Width != size || texture.Height != size)
                return null;
            faces[face * image.Mips.Count + level] = texture;
        }
        return new(image.Width, image.Mips.Count, faces);
    }

    private static WaWSkyMesh? ReadSky(WaWMenuText? reference, byte[] zone, IReadOnlyList<WaWAssetRange> ranges,
        CancellationToken token)
    {
        if (reference is not { InlineOffset: >= 0, InlineLength: > 0 } text ||
            !WaWModel.Contains(zone, text.InlineOffset, text.InlineLength, 1)) return null;
        string name = Encoding.ASCII.GetString(zone, text.InlineOffset, text.InlineLength).TrimStart(',');
        var model = ranges.Select(r => r.Model).FirstOrDefault(m => m?.Surfaces.Count > 0 &&
            string.Equals(m.AssetName, name, StringComparison.OrdinalIgnoreCase));
        if (model == null) return null;
        var positions = new List<Vector3>();
        var coordinates = new List<Vector2>();
        var alpha = new List<byte>();
        var indices = new List<int>();
        var images = new List<WaWModelTexture?>();
        var lod = model.Lods.Count > 0 ? model.Lods[0] : new WaWModelLod(0, 0, 0, model.Surfaces.Count);
        for (int i = lod.FirstSurface; i < lod.FirstSurface + lod.SurfaceCount &&
            i < model.Materials.Count && i < model.Surfaces.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var surface = model.Surfaces[i];
            var material = model.Materials[i];
            if (!surface.TryReadMesh(zone, out var vertices, out var triangles) ||
                !surface.TryReadTextureCoordinates(zone, out var uv) ||
                material.ColorImage?.DecodeBaseMip(zone) is not { } texture) continue;
            int first = positions.Count;
            positions.AddRange(vertices);
            coordinates.AddRange(uv);
            bool vertexColor = material.Details?.TechniqueSetName?.TrimStart(',').StartsWith("mc_", StringComparison.Ordinal) == true;
            for (int v = 0; v < vertices.Length; v++)
                alpha.Add(vertexColor ? zone[surface.SecondaryVertexOffset + 16 * v + 3] : (byte)255);
            foreach (int index in triangles) indices.Add(first + index);
            images.AddRange(Enumerable.Repeat(texture, triangles.Length / 3));
        }
        return indices.Count == 0 ? null : new(positions.ToArray(), coordinates.ToArray(), alpha.ToArray(),
            indices.ToArray(), images.ToArray());
    }
}
