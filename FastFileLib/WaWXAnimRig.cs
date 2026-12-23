using System.Numerics;

namespace FastFileLib;

public sealed class WaWXAnimRig
{
    private readonly int[] tracks;
    private readonly Vector3[] localPositions;
    private readonly Quaternion[] localRotations;
    private readonly int attachmentTrack;
    public IReadOnlyList<WaWModelBone> Bones { get; }
    public int MatchedTrackCount { get; }

    private WaWXAnimRig(WaWModelBone[] bones, int[] tracks, Vector3[] localPositions, Quaternion[] localRotations,
        int matchedTrackCount, int attachmentTrack)
    {
        Bones = Array.AsReadOnly(bones);
        this.tracks = tracks;
        this.localPositions = localPositions;
        this.localRotations = localRotations;
        MatchedTrackCount = matchedTrackCount;
        this.attachmentTrack = attachmentTrack;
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
        return new WaWXAnimRig(bones, map, translations, rotations, matched, attachment);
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
            WaWXAnimTransform transform = tracks[i] >= 0 ? pose.SampleBone(tracks[i], frame) : default;
            int? parent = Bones[i].Parent;
            Vector3 localPosition = parent.HasValue
                ? localPositions[i] + (transform.Translation ?? Vector3.Zero)
                : transform.Translation ?? localPositions[i];
            Quaternion localRotation = transform.Rotation ?? localRotations[i];
            Quaternion parentRotation = parent is int index ? rotations[index] : rootRotation;
            Vector3 parentPosition = parent is int parentIndex ? positions[parentIndex] : rootPosition;
            rotations[i] = Quaternion.Normalize(parentRotation * localRotation);
            positions[i] = parentPosition + Vector3.Transform(localPosition, parentRotation);
        }
    }
}
