using System.Numerics;
using System.Text.Json;

namespace FastFileLib;

public sealed record WaWXAnimGlbMesh(Vector3[] Positions, WaWVertexSkin[] Skin, int[] Indices,
    Vector2[]? TextureCoordinates, WaWModelTexture?[]? TriangleTextures, IReadOnlyList<string> PartNames)
{
    internal IReadOnlyList<WaWGlbSection>? Sections { get; init; }
    internal Vector3[]? Normals { get; init; }
}

internal readonly record struct WaWGlbSection(string Name, int FirstTriangle, int TriangleCount, WaWModelTexture? Texture);

public static class WaWXAnimGlb
{
    public static void Write(Stream destination, string name, WaWXAnim clip, WaWXAnimPose pose, WaWXAnimRig rig,
        WaWXAnimGlbMesh mesh, bool bakeRootMotion, Func<WaWModelTexture, byte[]> encodePng)
    {
        if (clip.Duration is not double duration || !float.IsFinite((float)duration) ||
            mesh.Positions.Length == 0 || mesh.Indices.Length == 0 || rig.Bones.Count == 0)
            throw new InvalidDataException("The export needs a mesh, a skeleton, and a valid frame rate.");

        WaWGlbWriter.Write(destination, name, mesh, rig.Bones, encodePng, new(clip, pose, rig, bakeRootMotion, (float)duration));
    }
}

internal static class WaWGlbWriter
{
    private const int Float = 5126;
    private const int UnsignedShort = 5123;
    private const int UnsignedInt = 5125;
    private const float MetersPerUnit = 0.0254f;
    private static readonly Quaternion YUp = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);

    internal sealed record Animation(WaWXAnim Clip, WaWXAnimPose Pose, WaWXAnimRig Rig, bool BakeRootMotion, float Duration);

    internal static void Write(Stream destination, string name, WaWXAnimGlbMesh mesh, IReadOnlyList<WaWModelBone> bones,
        Func<WaWModelTexture, byte[]> encodePng, Animation? animation = null)
    {
        int boneCount = bones.Count;
        using var binary = new MemoryStream();
        using var writer = new BinaryWriter(binary);
        var views = new List<object>();
        var accessors = new List<object>();
        var images = new List<object>();
        var textures = new List<object>();
        var materials = new List<object>();
        var primitives = new List<object>();
        var nodes = new List<object>();
        var imageIndices = new Dictionary<WaWModelTexture, int>();

        var positions = mesh.Positions.Select(ConvertPosition).ToArray();
        var normals = new Vector3[positions.Length];
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
            Vector3 normal = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            normals[a] += normal;
            normals[b] += normal;
            normals[c] += normal;
        }
        if (mesh.Normals is { } sourceNormals)
            for (int i = 0; i < normals.Length; i++)
                if (sourceNormals[i].LengthSquared() > 0)
                    normals[i] = new Vector3(sourceNormals[i].X, sourceNormals[i].Z, -sourceNormals[i].Y);
        Vector3 min = positions.Aggregate(Vector3.Min), max = positions.Aggregate(Vector3.Max);
        var attributes = new Dictionary<string, int>
        {
            ["POSITION"] = Accessor(positions.Length, "VEC3", Float, () => WriteVectors(positions), Values(min), Values(max), 34962),
            ["NORMAL"] = Accessor(normals.Length, "VEC3", Float, () => WriteVectors(normals.Select(normal =>
                normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : Vector3.UnitY)), target: 34962)
        };
        if (boneCount > 0)
        {
            attributes["JOINTS_0"] = Accessor(positions.Length, "VEC4", UnsignedShort, () =>
            {
                foreach (var influence in mesh.Skin)
                {
                    writer.Write((ushort)influence.Bone0);
                    writer.Write((ushort)(influence.Weights.Y > 0 ? influence.Bone1 : 0));
                    writer.Write((ushort)(influence.Weights.Z > 0 ? influence.Bone2 : 0));
                    writer.Write((ushort)(influence.Weights.W > 0 ? influence.Bone3 : 0));
                }
            }, target: 34962);
            attributes["WEIGHTS_0"] = Accessor(positions.Length, "VEC4", Float, () =>
            {
                foreach (var influence in mesh.Skin)
                {
                    Vector4 weights = influence.Weights / Vector4.Dot(influence.Weights, Vector4.One);
                    writer.Write(weights.X);
                    writer.Write(weights.Y);
                    writer.Write(weights.Z);
                    writer.Write(weights.W);
                }
            }, target: 34962);
        }
        if (mesh.TextureCoordinates is { } coordinates)
            attributes["TEXCOORD_0"] = Accessor(coordinates.Length, "VEC2", Float, () =>
            {
                foreach (Vector2 uv in coordinates)
                {
                    writer.Write(uv.X);
                    writer.Write(uv.Y);
                }
            }, target: 34962);

        if (mesh.Sections is { } sections)
        {
            foreach (var part in sections)
                AddPrimitive(Enumerable.Range(part.FirstTriangle, part.TriangleCount), part.Texture, part.Name);
        }
        else
        {
            foreach (var group in Enumerable.Range(0, mesh.Indices.Length / 3).GroupBy(i => mesh.TriangleTextures?[i]))
                AddPrimitive(group, group.Key, null);
        }

        void AddPrimitive(IEnumerable<int> triangles, WaWModelTexture? texture, string? materialName)
        {
            int indexAccessor = Accessor(triangles.Count() * 3, "SCALAR", UnsignedInt, () =>
            {
                foreach (int triangle in triangles)
                {
                    int index = triangle * 3;
                    writer.Write((uint)mesh.Indices[index]);
                    writer.Write((uint)mesh.Indices[index + 1]);
                    writer.Write((uint)mesh.Indices[index + 2]);
                }
            }, target: 34963);
            var material = new Dictionary<string, object> { ["doubleSided"] = true };
            var pbr = new Dictionary<string, object> { ["metallicFactor"] = 0, ["roughnessFactor"] = 1 };
            if (!string.IsNullOrWhiteSpace(materialName))
                material["name"] = materialName;
            if (texture != null)
            {
                if (!imageIndices.TryGetValue(texture, out int index))
                {
                    index = textures.Count;
                    imageIndices.Add(texture, index);
                    int imageView = BufferView(() => writer.Write(encodePng(texture)));
                    textures.Add(new { source = images.Count });
                    images.Add(new { bufferView = imageView, mimeType = "image/png" });
                }
                pbr["baseColorTexture"] = new { index };
                if (HasCutout(texture))
                    material["alphaMode"] = "MASK";
            }
            material["pbrMetallicRoughness"] = pbr;
            primitives.Add(new { attributes, indices = indexAccessor, material = materials.Count });
            materials.Add(material);
        }

        int inverseBind = -1;
        if (boneCount == 0)
            nodes.Add(new { name, mesh = 0 });
        else
        {
            var bindPositions = bones.Select(bone => ConvertPosition(bone.Position!.Value)).ToArray();
            var bindRotations = bones.Select(bone => ConvertRotation(bone.BindRotation!.Value)).ToArray();
            inverseBind = Accessor(boneCount, "MAT4", Float, () =>
            {
                for (int i = 0; i < boneCount; i++)
                {
                    var inverse = Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(bindRotations[i]));
                    inverse.Translation = Vector3.Transform(-bindPositions[i], inverse);
                    // Numerics uses row vectors. Writing the rows as glTF columns transposes the matrix.
                    foreach (float value in new[] { inverse.M11, inverse.M12, inverse.M13, inverse.M14,
                        inverse.M21, inverse.M22, inverse.M23, inverse.M24, inverse.M31, inverse.M32, inverse.M33, inverse.M34,
                        inverse.M41, inverse.M42, inverse.M43, inverse.M44 })
                        writer.Write(value);
                }
            });
            for (int i = 0; i < boneCount; i++)
            {
                var (translation, rotation) = Local(i, bindPositions, bindRotations);
                int[] children = bones.Where(bone => bone.Parent == i).Select(bone => bone.Index).ToArray();
                var node = new Dictionary<string, object>
                {
                    ["name"] = bones[i].Name ?? $"Bone {i}", ["translation"] = Values(translation),
                    ["rotation"] = Values(rotation)
                };
                if (children.Length != 0)
                    node["children"] = children;
                nodes.Add(node);
            }
            nodes.Add(new { name = "Skeleton", children = bones.Where(bone => bone.Parent == null).Select(bone => bone.Index) });
            nodes.Add(new { name, mesh = 0, skin = 0 });
        }

        var samplers = new List<object>();
        var channels = new List<object>();
        if (animation != null)
            AddAnimation(animation);

        var document = new Dictionary<string, object>
        {
            ["asset"] = new { version = "2.0", generator = "CoD FastFile Editor" },
            ["scene"] = 0, ["scenes"] = new[] { new { nodes = boneCount == 0 ? new[] { 0 } : new[] { boneCount, boneCount + 1 } } },
            ["nodes"] = nodes,
            ["meshes"] = new[] { new { name, primitives, extras = new { parts = mesh.PartNames } } },
            ["materials"] = materials, ["accessors"] = accessors, ["bufferViews"] = views,
            ["buffers"] = new[] { new { byteLength = binary.Length } }
        };
        if (boneCount > 0)
            document["skins"] = new[] { new { inverseBindMatrices = inverseBind, skeleton = boneCount, joints = Enumerable.Range(0, boneCount) } };
        if (animation != null)
        {
            var (clip, pose, _, bakeRootMotion, _) = animation;
            document["animations"] = new[] { new { name, samplers, channels, extras = new
            {
                loops = clip.Loops, frameRate = clip.FrameRate, rootMotionBaked = bakeRootMotion && pose.HasRootMotion,
                notetracks = clip.Notifies.Select(notify => new
                {
                    name = notify.Name, scriptString = notify.ScriptString,
                    normalizedTime = float.IsFinite(notify.NormalizedTime) ? (float?)notify.NormalizedTime : null,
                    frame = notify.Frame(clip.FrameCount),
                    timeSeconds = notify.Frame(clip.FrameCount) / clip.FrameRate
                })
            } } };
        }
        if (images.Count != 0)
        {
            document["images"] = images;
            document["textures"] = textures;
        }
        WriteContainer(destination, document, binary);

        void AddAnimation(Animation data)
        {
            var (clip, pose, rig, bakeRootMotion, duration) = data;
            int sampleCount = clip.FrameCount + 1;
            float lastTime = duration;
            int times = Accessor(sampleCount, "SCALAR", Float, () =>
            {
                for (int frame = 0; frame < sampleCount; frame++)
                    writer.Write(frame / clip.FrameRate);
            }, [0], [lastTime]);
            var framePositions = new Vector3[boneCount];
            var frameRotations = new Quaternion[boneCount];
            var translations = new Vector3[boneCount, sampleCount];
            var rotations = new Quaternion[boneCount, sampleCount];
            for (int frame = 0; frame < sampleCount; frame++)
            {
                rig.Sample(pose, frame, bakeRootMotion, framePositions, frameRotations);
                for (int i = 0; i < boneCount; i++)
                {
                    framePositions[i] = ConvertPosition(framePositions[i]);
                    frameRotations[i] = ConvertRotation(frameRotations[i]);
                }
                for (int i = 0; i < boneCount; i++)
                {
                    var (translation, rotation) = Local(i, framePositions, frameRotations);
                    translations[i, frame] = translation;
                    rotations[i, frame] = frame > 0 && Quaternion.Dot(rotations[i, frame - 1], rotation) < 0
                        ? Quaternion.Negate(rotation) : rotation;
                }
            }
            for (int i = 0; i < boneCount; i++)
            {
                Channel(i, "translation", "VEC3", () =>
                {
                    for (int frame = 0; frame < sampleCount; frame++)
                        WriteVector(translations[i, frame]);
                });
                Channel(i, "rotation", "VEC4", () =>
                {
                    for (int frame = 0; frame < sampleCount; frame++)
                    {
                        Quaternion rotation = rotations[i, frame];
                        writer.Write(rotation.X);
                        writer.Write(rotation.Y);
                        writer.Write(rotation.Z);
                        writer.Write(rotation.W);
                    }
                });
            }

            void Channel(int joint, string path, string type, Action write)
            {
                channels.Add(new { sampler = samplers.Count, target = new { node = joint, path } });
                samplers.Add(new { input = times, output = Accessor(sampleCount, type, Float, write), interpolation = "LINEAR" });
            }
        }

        (Vector3, Quaternion) Local(int bone, Vector3[] worldPositions, Quaternion[] worldRotations)
        {
            if (bones[bone].Parent is not int parent)
                return (worldPositions[bone], worldRotations[bone]);
            var inverse = Quaternion.Conjugate(worldRotations[parent]);
            return (Vector3.Transform(worldPositions[bone] - worldPositions[parent], inverse),
                Quaternion.Normalize(inverse * worldRotations[bone]));
        }

        int Accessor(int count, string type, int componentType, Action write, float[]? min = null, float[]? max = null, int? target = null)
        {
            var accessor = new Dictionary<string, object>
            {
                ["bufferView"] = BufferView(write, target), ["componentType"] = componentType, ["count"] = count, ["type"] = type
            };
            if (min != null && max != null)
            {
                accessor["min"] = min;
                accessor["max"] = max;
            }
            accessors.Add(accessor);
            return accessors.Count - 1;
        }

        int BufferView(Action write, int? target = null)
        {
            int padding = Padding(binary.Position);
            for (int i = 0; i < padding; i++)
                writer.Write((byte)0);
            long start = binary.Position;
            write();
            var view = new Dictionary<string, object>
            {
                ["buffer"] = 0, ["byteOffset"] = start, ["byteLength"] = binary.Position - start
            };
            if (target.HasValue)
                view["target"] = target.Value;
            views.Add(view);
            return views.Count - 1;
        }

        void WriteVector(Vector3 value)
        {
            writer.Write(value.X);
            writer.Write(value.Y);
            writer.Write(value.Z);
        }

        void WriteVectors(IEnumerable<Vector3> values)
        {
            foreach (Vector3 value in values)
                WriteVector(value);
        }
    }

    internal static void WriteContainer(Stream destination, Dictionary<string, object> document, MemoryStream binary)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(document);
        int jsonPadding = Padding(json.Length);
        int binaryPadding = Padding(binary.Length);
        using var glb = new BinaryWriter(destination, System.Text.Encoding.UTF8, leaveOpen: true);
        glb.Write(0x46546C67u);
        glb.Write(2u);
        glb.Write(checked((uint)(28L + json.Length + jsonPadding + binary.Length + binaryPadding)));
        glb.Write(json.Length + jsonPadding);
        glb.Write(0x4E4F534Au);
        glb.Write(json);
        for (int i = 0; i < jsonPadding; i++)
            glb.Write((byte)0x20);
        glb.Write(checked((uint)(binary.Length + binaryPadding)));
        glb.Write(0x004E4942u);
        binary.WriteTo(destination);
        for (int i = 0; i < binaryPadding; i++)
            glb.Write((byte)0);
    }

    internal static bool HasCutout(WaWModelTexture texture)
    {
        foreach (int color in texture.Pixels.Span)
            if ((uint)color >> 24 < 128)
                return true;
        return false;
    }

    private static int Padding(long length) => (int)(-length & 3);
    internal static Vector3 ConvertPosition(Vector3 position) => new Vector3(position.X, position.Z, -position.Y) * MetersPerUnit;
    private static Quaternion ConvertRotation(Quaternion rotation) => Quaternion.Normalize(YUp * rotation * Quaternion.Conjugate(YUp));
    private static float[] Values(Vector3 value) => [value.X, value.Y, value.Z];
    private static float[] Values(Quaternion value) => [value.X, value.Y, value.Z, value.W];
}
