using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWXAnimAssembly(string clipName, WaWXAnim clip, IReadOnlyList<WaWXAnimModelSource> sources)
{
    internal sealed record Model(WaWXAnimModelSource Source, WaWXAnimModelSource.Model Item)
    {
        public override string ToString() => Item.Name;
    }

    private IEnumerable<WaWWeaponPreview> ClipWeapons => sources.SelectMany(source => source.Weapons)
        .Where(weapon => weapon.Animations.Contains(clipName, StringComparer.OrdinalIgnoreCase));

    public Model[] HeldWeapons(Model primary)
    {
        if (clipName.StartsWith("viewmodel_", StringComparison.OrdinalIgnoreCase) ||
            !HasBone(primary.Item, "tag_weapon_right") || !HasBone(primary.Item, "j_head"))
            return [];
        return sources.SelectMany(source => source.Weapons).SelectMany(weapon => weapon.WorldModels)
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(name => Find(name, primary.Source))
            .OfType<Model>().OrderBy(model => model.Item.Name).ToArray();
    }

    public bool NeedsHands(Model primary) =>
        IsViewModel && !HasBone(primary.Item, "tag_weapon") &&
        ClipWeapons.Any(weapon => weapon.ViewModels.Contains(primary.Item.Name, StringComparer.OrdinalIgnoreCase)) &&
        FindHands(primary.Source) == null;

    public (WaWXAnimRig Rig, WaWXAnimMesh? Mesh) Build(Model primary, WaWXAnimRig rig, Model? heldWeapon)
    {
        Model? viewWeapon = null;
        if (IsViewModel)
        {
            var weaponNames = ClipWeapons.SelectMany(weapon => weapon.ViewModels).Distinct(StringComparer.OrdinalIgnoreCase);
            if (HasBone(primary.Item, "tag_weapon"))
            {
                var available = weaponNames.Select(name => Find(name, primary.Source)).OfType<Model>()
                    .Where(model => model.Item != primary.Item).Take(2).ToArray();
                if (available.Length == 1)
                    viewWeapon = available[0];
            }
            else if (weaponNames.Contains(primary.Item.Name, StringComparer.OrdinalIgnoreCase) &&
                     FindHands(primary.Source) is { } hands && MatchHands(hands.Item) is { } handsRig)
            {
                viewWeapon = primary;
                primary = hands;
                rig = handsRig;
            }
        }

        var parts = new List<WaWXAnimMesh.Part>
        {
            new(primary.Item.Name, primary.Item.Asset, primary.Source.Zone, 0, Matrix4x4.Identity)
        };
        const string playerBody = "_player_body";
        if (primary.Item.Name.Contains(playerBody, StringComparison.OrdinalIgnoreCase) &&
            Find(primary.Item.Name.Replace(playerBody, "_player_head", StringComparison.OrdinalIgnoreCase),
                primary.Source) is { } head && head.Item.Bones.FirstOrDefault().Name is { } headRoot &&
            HasBone(head.Item, "j_head") && HasBone(primary.Item, "j_head"))
            Attach(head, headRoot, merge: true);
        if (viewWeapon != null)
            Attach(viewWeapon, "tag_weapon", merge: false);
        if (heldWeapon != null)
            Attach(heldWeapon, "tag_weapon_right", merge: false);
        return (rig, WaWXAnimMesh.Create(parts, rig.Bones.Count));

        void Attach(Model child, string tag, bool merge)
        {
            if (rig.Attach(clip, child.Item.Bones, tag, merge) is not { } attachment)
                return;
            parts.Add(new(child.Item.Name, child.Item.Asset, child.Source.Zone, rig.Bones.Count, attachment.BindTransform));
            rig = attachment.Rig;
        }
    }

    private bool IsViewModel => clipName.StartsWith("viewmodel_", StringComparison.OrdinalIgnoreCase);

    private Model? FindHands(WaWXAnimModelSource preferred)
    {
        foreach (string name in ClipWeapons.Select(weapon => weapon.Hands).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            if (Find(name, preferred) is { } hands && MatchHands(hands.Item) != null)
                return hands;
        return OrderedSources(preferred).SelectMany(source => source.Models
                .Where(model => model.Asset.Surfaces.Count > 0 && model.Name.StartsWith("viewmodel_", StringComparison.OrdinalIgnoreCase))
                .Select(model => (source, model, matched: MatchHands(model)?.MatchedTrackCount ?? 0)))
            .Where(candidate => candidate.matched > 0)
            .OrderByDescending(candidate => candidate.matched)
            .ThenBy(candidate => candidate.model.Name, StringComparer.OrdinalIgnoreCase)
            .Select(candidate => new Model(candidate.source, candidate.model)).FirstOrDefault();
    }

    private WaWXAnimRig? MatchHands(WaWXAnimModelSource.Model model) =>
        HasBone(model, "tag_weapon") && WaWXAnimRig.Match(clip, model.Bones) is { } rig &&
        rig.MatchedTrackCount * 2 >= clip.BoneCount ? rig : null;

    private Model? Find(string name, WaWXAnimModelSource preferred)
    {
        foreach (var source in OrderedSources(preferred))
            if (source.Models.FirstOrDefault(model => model.Asset.Surfaces.Count > 0 &&
                string.Equals(model.Name, name, StringComparison.OrdinalIgnoreCase)) is { } model)
                return new Model(source, model);
        return null;
    }

    private IEnumerable<WaWXAnimModelSource> OrderedSources(WaWXAnimModelSource preferred) =>
        sources.Prepend(preferred).Distinct();

    private static bool HasBone(WaWXAnimModelSource.Model model, string name) =>
        model.Bones.Any(bone => string.Equals(bone.Name, name, StringComparison.OrdinalIgnoreCase));
}
