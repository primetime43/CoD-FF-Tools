using System.Numerics;
using static FastFileLib.WaWGlbWriter;

namespace FastFileLib;

public readonly record struct WaWMapExportResult(int Triangles, int Props, int Textures, int Lightmaps,
    int TexturedTriangles, int LitTriangles);

/// <summary>Exports the rendered map in meters, Y up, with the original game light records in scene extras.</summary>
public static class WaWMapGlb
{
    private readonly record struct Material(WaWModelTexture? Color, WaWModelTexture? Atlas, bool Lit, string? Missing);
    private readonly record struct Vertex(int Index, int Light);

    public static WaWMapExportResult Write(Stream destination, string name, WaWMapScene scene,
        IReadOnlyList<WaWPrimaryLight> lights, Func<WaWModelTexture, byte[]> encodePng,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        int worldCount = scene.WorldIndices.Length / 3;
        int total = scene.AllIndices.Length / 3;
        if (worldCount == 0 || scene.AllIndices.Length % 3 != 0 || scene.WorldIndices.Length % 3 != 0 ||
            worldCount > total || scene.Textures.Length != total || scene.Coordinates.Length != scene.Positions.Length ||
            (scene.Lightmaps.Length != 0 && scene.Lightmaps.Length != worldCount) ||
            (scene.PropLighting.Length != 0 && scene.PropLighting.Length != total - worldCount))
            throw new InvalidDataException("Inconsistent rendered map geometry or texture counts.");

        using var binary = new MemoryStream();
        using var writer = new BinaryWriter(binary);
        var views = new List<object>();
        var accessors = new List<object>();
        var meshes = new List<object>();
        var nodes = new List<object>();
        var materials = new List<object>();
        var images = new List<object>();
        var textures = new List<object>();
        var materialIds = new Dictionary<Material, int>();
        var textureIds = new Dictionary<WaWModelTexture, (int Id, bool Cutout)>();
        int atlasCount = 0, textured = 0, lit = 0;
        var missing = new string?[scene.MissingTextures.Count > 0 ? total : 0];
        foreach (var entry in scene.MissingTextures)
            Array.Fill(missing, entry.Name, entry.FirstTriangle, entry.TriangleCount);

        AddMesh("World", Vector3.Zero, 0, worldCount);
        int next = worldCount;
        foreach (var prop in scene.Props)
        {
            if (prop.FirstTriangle != next - worldCount || prop.TriangleCount <= 0 || prop.TriangleCount > total - next)
                throw new InvalidDataException("Invalid placed model triangle range.");
            AddMesh(prop.Name ?? $"Prop {nodes.Count}", prop.Origin, next, prop.TriangleCount);
            next += prop.TriangleCount;
        }
        if (next != total) throw new InvalidDataException("Some prop triangles have no placement.");

        var primaryLights = lights.Select(light => new
        {
            index = light.Index, type = light.Type, definition = light.DefinitionName,
            origin = Components(light.Origin), direction = Components(light.Direction), color = Components(light.Color),
            radius = light.Radius, innerCosine = light.InnerCosine, outerCosine = light.OuterCosine
        });
        var document = new Dictionary<string, object>
        {
            ["asset"] = new { version = "2.0", generator = "CoD FastFile Editor" },
            ["scene"] = 0,
            ["scenes"] = new[] { new { name, nodes = Enumerable.Range(0, nodes.Count),
                extras = new { primaryLights, lightSpace = "WaW Z-up game units" } } },
            ["nodes"] = nodes, ["meshes"] = meshes, ["materials"] = materials,
            ["accessors"] = accessors, ["bufferViews"] = views,
            ["buffers"] = new[] { new { byteLength = binary.Length } }
        };
        if (lit > 0) document["extensionsUsed"] = new[] { "KHR_materials_unlit" };
        if (images.Count != 0)
        {
            document["images"] = images;
            document["textures"] = textures;
        }
        token.ThrowIfCancellationRequested();
        WriteContainer(destination, document, binary);
        return new(total, scene.Props.Count, images.Count - atlasCount, atlasCount, textured, lit);

        Material TriangleMaterial(int triangle)
        {
            var atlas = triangle < scene.Lightmaps.Length ? scene.Lightmaps[triangle] : null;
            bool hasGrid = triangle >= worldCount && scene.PropLighting.Length > 0 && scene.PropLighting[triangle - worldCount] != 0;
            return new(scene.Textures[triangle], atlas, atlas != null || hasGrid, missing.Length == 0 ? null : missing[triangle]);
        }

        void AddMesh(string meshName, Vector3 origin, int start, int count)
        {
            token.ThrowIfCancellationRequested();
            var primitives = new List<object>();
            foreach (var group in Enumerable.Range(start, count).GroupBy(TriangleMaterial))
            {
                token.ThrowIfCancellationRequested();
                var material = group.Key;
                if (material.Color != null) textured += group.Count();
                if (material.Lit) lit += group.Count();
                var vertices = new Dictionary<Vertex, int>();
                var indices = new int[group.Count() * 3];
                int cursor = 0;
                foreach (int triangle in group)
                {
                    for (int corner = 0; corner < 3; corner++)
                    {
                        int index = scene.AllIndices[triangle * 3 + corner];
                        if ((uint)index >= scene.Positions.Length)
                            throw new InvalidDataException($"Invalid vertex in triangle {triangle}.");
                        // A prop can have different light-grid samples on faces sharing a vertex.
                        int light = material.Atlas is { } atlas ? atlas.SampleClamped(scene.LightmapCoordinates[index]) :
                            material.Lit ? scene.PropLighting[triangle - worldCount] : -1;
                        var vertex = new Vertex(index, light);
                        if (!vertices.TryGetValue(vertex, out int local))
                            vertices.Add(vertex, local = vertices.Count);
                        indices[cursor++] = local;
                    }
                }

                Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
                int stride = 20 + (material.Lit ? 4 : 0) + (material.Atlas != null ? 8 : 0);
                long offset = binary.Position;
                foreach (var vertex in vertices.Keys)
                {
                    Vector3 position = ConvertPosition(scene.Positions[vertex.Index] - origin);
                    if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                        throw new InvalidDataException($"Invalid vertex position in {meshName}.");
                    min = Vector3.Min(min, position);
                    max = Vector3.Max(max, position);
                    writer.Write(position.X);
                    writer.Write(position.Y);
                    writer.Write(position.Z);
                    WriteUv(scene.Coordinates[vertex.Index]);
                    if (material.Lit)
                    {
                        writer.Write((byte)(vertex.Light >> 16));
                        writer.Write((byte)(vertex.Light >> 8));
                        writer.Write((byte)vertex.Light);
                        writer.Write((byte)255);
                    }
                    if (material.Atlas != null) WriteUv(scene.LightmapCoordinates[vertex.Index]);
                }
                int view = views.Count;
                views.Add(new { buffer = 0, byteOffset = offset, byteLength = binary.Position - offset, byteStride = stride, target = 34962 });
                var attributes = new Dictionary<string, int> { ["POSITION"] = accessors.Count };
                accessors.Add(new { bufferView = view, componentType = 5126, type = "VEC3", count = vertices.Count,
                    min = Components(min), max = Components(max) });
                attributes["TEXCOORD_0"] = accessors.Count;
                accessors.Add(new { bufferView = view, byteOffset = 12, componentType = 5126, type = "VEC2", count = vertices.Count });
                if (material.Lit)
                {
                    attributes["COLOR_0"] = accessors.Count;
                    accessors.Add(new { bufferView = view, byteOffset = 20, componentType = 5121, normalized = true,
                        type = "VEC4", count = vertices.Count });
                }
                if (material.Atlas != null)
                {
                    attributes["TEXCOORD_1"] = accessors.Count;
                    accessors.Add(new { bufferView = view, byteOffset = 24, componentType = 5126, type = "VEC2", count = vertices.Count });
                }
                int indexAccessor = accessors.Count;
                accessors.Add(new { bufferView = views.Count, componentType = 5125, type = "SCALAR", count = indices.Length });
                views.Add(new { buffer = 0, byteOffset = binary.Position, byteLength = indices.Length * 4, target = 34963 });
                foreach (int index in indices) writer.Write(index);
                primitives.Add(new { attributes, indices = indexAccessor, material = MaterialId(material) });
            }
            nodes.Add(new { name = meshName, mesh = meshes.Count, translation = Components(ConvertPosition(origin)) });
            meshes.Add(new { name = meshName, primitives });
        }

        void WriteUv(Vector2 uv)
        {
            if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y))
                throw new InvalidDataException("Invalid map texture coordinates.");
            writer.Write(uv.X);
            writer.Write(uv.Y);
        }

        int MaterialId(Material material)
        {
            if (materialIds.TryGetValue(material, out int id)) return id;
            var pbr = new Dictionary<string, object> { ["metallicFactor"] = 0, ["roughnessFactor"] = 1 };
            var entry = new Dictionary<string, object> { ["doubleSided"] = true, ["pbrMetallicRoughness"] = pbr };
            if (material.Color is { } color)
            {
                var texture = Texture(color, false);
                pbr["baseColorTexture"] = new { index = texture.Id };
                entry["name"] = scene.TextureNames.GetValueOrDefault(color) ?? $"Texture {texture.Id}";
                if (texture.Cutout) entry["alphaMode"] = "MASK";
            }
            if (material.Missing != null) entry["name"] = material.Missing;
            if (material.Lit) entry["extensions"] = new { KHR_materials_unlit = new { } };
            // Core glTF displays the sampled linear vertex colors. Preserve the full lightmap
            // and second UV set for tools that can multiply two textures per pixel.
            if (material.Atlas is { } atlas)
                entry["extras"] = new { lightmapTexture = Texture(atlas, true).Id, lightmapTexCoord = 1 };
            materialIds.Add(material, materials.Count);
            materials.Add(entry);
            return materials.Count - 1;
        }

        (int Id, bool Cutout) Texture(WaWModelTexture texture, bool lightmap)
        {
            if (textureIds.TryGetValue(texture, out var existing)) return existing;
            token.ThrowIfCancellationRequested();
            byte[] png = encodePng(texture);
            if (png.Length == 0) throw new InvalidDataException("Could not encode a map texture.");
            string label = lightmap ? $"Lightmap {atlasCount++}" :
                scene.TextureNames.GetValueOrDefault(texture) ?? $"Texture {images.Count}";
            textures.Add(new { source = images.Count, name = label });
            images.Add(new { bufferView = views.Count, mimeType = "image/png", name = label });
            views.Add(new { buffer = 0, byteOffset = binary.Position, byteLength = png.Length });
            writer.Write(png);
            while ((binary.Position & 3) != 0) writer.Write((byte)0);
            var result = (images.Count - 1, !lightmap && HasCutout(texture));
            textureIds.Add(texture, result);
            return result;
        }
    }

    private static float[] Components(Vector3 v) => [v.X, v.Y, v.Z];
}
