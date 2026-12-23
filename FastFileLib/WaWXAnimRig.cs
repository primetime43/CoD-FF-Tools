using System.Numerics;

namespace FastFileLib;

public sealed class WaWXAnimRig
{
    private readonly int[] tracks;
    private readonly Vector3[] localPositions;
    private readonly Quaternion[] localRotations;
    private readonly int attachmentTrack;
    private readonly int[] poseSources;
    private readonly bool usesBindTranslationOffsets;
    public IReadOnlyList<WaWModelBone> Bones { get; }
    public int MatchedTrackCount { get; }

    private WaWXAnimRig(WaWModelBone[] bones, int[] tracks, Vector3[] localPositions, Quaternion[] localRotations,
        int matchedTrackCount, int attachmentTrack, bool usesBindTranslationOffsets, int[]? poseSources = null)
    {
        Bones = Array.AsReadOnly(bones);
        this.tracks = tracks;
        this.localPositions = localPositions;
        this.localRotations = localRotations;
        MatchedTrackCount = matchedTrackCount;
        this.attachmentTrack = attachmentTrack;
        this.poseSources = poseSources ?? Enumerable.Repeat(-1, bones.Length).ToArray();
        this.usesBindTranslationOffsets = usesBindTranslationOffsets;
    }

    public static WaWXAnimRig? Match(WaWXAnim clip, WaWModelBone[] bones)
    {
        if (bones.Length == 0 || clip.Bones.Count == 0)
            return null;

        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var map = new int[bones.Length];
        Array.Fill(map, -1);
        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i].Name is { Length: > 0 } name)
                names.TryAdd(name, i);
            if (bones[i].Position == null || bones[i].BindRotation == null ||
                bones[i].Parent is int parent && (parent < 0 || parent >= i))
                return null;
        }
        int matched = 0;
        int weaponTag = -1;
        for (int i = 0; i < clip.Bones.Count; i++)
        {
            if (clip.Bones[i].Name is not { Length: > 0 } name)
                continue;
            if (name.Equals("tag_weapon", StringComparison.OrdinalIgnoreCase))
                weaponTag = i;
            if (names.TryGetValue(name, out int bone) && map[bone] == -1)
            {
                map[bone] = i;
                matched++;
            }
        }
        bool partial = matched < clip.Bones.Count;
        if (matched == 0 || partial && (matched < 2 || matched * 2 < bones.Length))
            return null;

        // A separate weapon model has a j_gun root. When tag_weapon lives on the
        // animation's missing hands rig, use that track to place the weapon part.
        int attachment = partial && names.TryGetValue("j_gun", out int gun) && bones[gun].Parent == null &&
            bones.Count(bone => bone.Parent == null) == 1 && !names.ContainsKey("tag_weapon") ? weaponTag : -1;

        var translations = new Vector3[bones.Length];
        var rotations = new Quaternion[bones.Length];
        for (int i = 0; i < bones.Length; i++)
        {
            Vector3 position = bones[i].Position!.Value;
            Quaternion rotation = bones[i].BindRotation!.Value;
            if (bones[i].Parent is int parent)
            {
                Quaternion inverse = Quaternion.Conjugate(bones[parent].BindRotation!.Value);
                rotations[i] = inverse * rotation;
                translations[i] = Vector3.Transform(position - bones[parent].Position!.Value, inverse);
            }
            else
            {
                rotations[i] = rotation;
                translations[i] = position;
            }
        }
        return new WaWXAnimRig(bones, map, translations, rotations, matched, attachment, clip.UsesBindTranslationOffsets);
    }

    public (WaWXAnimRig Rig, Matrix4x4 BindTransform)? Attach(WaWXAnim clip, WaWModelBone[] model, string tag,
        bool mergeSharedBones)
    {
        int anchor = -1;
        for (int i = 0; i < Bones.Count; i++)
        {
            if (string.Equals(Bones[i].Name, tag, StringComparison.OrdinalIgnoreCase))
            {
                anchor = i;
                break;
            }
        }
        if (anchor < 0 || model.Length == 0 || model[0].Parent.HasValue)
            return null;
        for (int i = 0; i < model.Length; i++)
        {
            if (model[i].Position == null || model[i].BindRotation == null ||
                i > 0 && (model[i].Parent is not int parent || parent < 0 || parent >= i))
                return null;
        }

        Quaternion align = Bones[anchor].BindRotation!.Value * Quaternion.Conjugate(model[0].BindRotation!.Value);
        var transform = Matrix4x4.CreateFromQuaternion(align);
        transform.Translation = Bones[anchor].Position!.Value - Vector3.Transform(model[0].Position!.Value, align);
        int start = Bones.Count;
        WaWModelBone[] bones = [.. Bones, .. model];
        int[] map = [.. tracks, .. Enumerable.Repeat(-1, model.Length)];
        Vector3[] positions = [.. localPositions, .. new Vector3[model.Length]];
        Quaternion[] rotations = [.. localRotations, .. new Quaternion[model.Length]];
        int[] shared = [.. poseSources, .. Enumerable.Repeat(-1, model.Length)];
        var primaryNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < start; i++)
            if (Bones[i].Name is { } name)
                primaryNames.TryAdd(name, i);
        var trackNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < clip.Bones.Count; i++)
            if (clip.Bones[i].Name is { } name)
                trackNames.TryAdd(name, i);

        for (int i = 0; i < model.Length; i++)
        {
            var bone = model[i];
            int index = start + i;
            int parent = bone.Parent is int localParent ? start + localParent : anchor;
            bones[index] = bone with
            {
                Index = index, Parent = parent,
                Position = Vector3.Transform(bone.Position!.Value, transform),
                BindRotation = Quaternion.Normalize(align * bone.BindRotation!.Value)
            };
            Quaternion inverse = Quaternion.Conjugate(bones[parent].BindRotation!.Value);
            rotations[index] = inverse * bones[index].BindRotation!.Value;
            positions[index] = Vector3.Transform(bones[index].Position!.Value - bones[parent].Position!.Value, inverse);
            if (i == 0 || bone.Name is not { } name)
                continue;
            if (mergeSharedBones && primaryNames.TryGetValue(name, out int source))
                shared[index] = source;
            else if (trackNames.TryGetValue(name, out int track))
                map[index] = track;
        }
        return (new WaWXAnimRig(bones, map, positions, rotations,
            map.Where(track => track >= 0).Distinct().Count(), attachmentTrack, usesBindTranslationOffsets, shared), transform);
    }

    public Vector3[] Sample(WaWXAnimPose pose, float frame, bool rootMotion)
    {
        var positions = new Vector3[Bones.Count];
        Sample(pose, frame, rootMotion, positions, new Quaternion[Bones.Count]);
        return positions;
    }

    public void Sample(WaWXAnimPose pose, float frame, bool rootMotion, Span<Vector3> positions, Span<Quaternion> rotations)
    {
        var root = rootMotion ? pose.SampleRoot(frame) : default;
        var rootRotation = root.Rotation ?? Quaternion.Identity;
        var rootPosition = root.Translation ?? Vector3.Zero;
        if (attachmentTrack >= 0)
        {
            var attachment = pose.SampleBone(attachmentTrack, frame);
            rootPosition += Vector3.Transform(attachment.Translation ?? Vector3.Zero, rootRotation);
            rootRotation *= attachment.Rotation ?? Quaternion.Identity;
        }
        for (int i = 0; i < Bones.Count; i++)
        {
            if (poseSources[i] is >= 0 and var source)
            {
                positions[i] = positions[source];
                rotations[i] = rotations[source];
                continue;
            }
            WaWXAnimTransform transform = tracks[i] >= 0 ? pose.SampleBone(tracks[i], frame) : default;
            int? parent = Bones[i].Parent;
            Vector3 localPosition = transform.Translation ?? localPositions[i];
            if (usesBindTranslationOffsets && parent.HasValue && transform.Translation.HasValue)
                localPosition += localPositions[i];
            Quaternion localRotation = transform.Rotation ?? localRotations[i];
            Quaternion parentRotation = parent is int index ? rotations[index] : rootRotation;
            Vector3 parentPosition = parent is int parentIndex ? positions[parentIndex] : rootPosition;
            rotations[i] = Quaternion.Normalize(parentRotation * localRotation);
            positions[i] = parentPosition + Vector3.Transform(localPosition, parentRotation);
        }
    }
}
