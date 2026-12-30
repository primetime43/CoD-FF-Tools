using Call_of_Duty_FastFile_Editor.Services;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.Models;

/// <summary>Selection follows the same per-record evidence as Asset Pool. References are split out of Partial.</summary>
internal sealed record AssetGroupCoverage(string[] Types, int Total, int Full, int Partial, int References,
    int Unparsed, int Editable, bool Embedded = false, bool HasFooter = false)
{
    internal static readonly string[] GhostsRawFileTypes = ["rawfile", "scriptfile", "luafile"];

    internal static IEnumerable<AssetGroupCoverage> Read(AssetRecordCollection records, FastFile file)
    {
        var catalog = records.Catalog;
        string Group(string type) => file.IsGhostsFile && GhostsRawFileTypes.Contains(type, StringComparer.OrdinalIgnoreCase)
            ? "rawfile" : type.ToLowerInvariant();
        string[] Types(string type) => file.IsGhostsFile && type == "rawfile" ? GhostsRawFileTypes : [type];
        foreach (var group in catalog.Entries.GroupBy(e => Group(e.TypeName)))
        {
            int full = group.Count(e => e.Level == AssetParseLevel.Full);
            int refs = group.Count(e => e.IsReference);
            int unparsed = group.Count(e => e.Level == AssetParseLevel.Unsupported);
            yield return new(Types(group.Key), group.Count(), full, group.Count() - full - refs - unparsed,
                refs, unparsed, group.Count(e => e.Editable), HasFooter: group.Any(e => e.IsZoneFooter));
        }
        // A failed table walk may still leave type IDs available for selection.
        if (catalog.Entries.Count == 0)
        {
            foreach (var group in records.UpdatedRecords.GroupBy(record => Group(ZoneAssetCatalog.TypeName(
                (uint)AssetRecordProcessor.GetAssetTypeValue(file, record), file.GameVersionEnum,
                file.IsXbox360, file.IsPC, file.IsWii))))
                yield return new(Types(group.Key), group.Count(), 0, 0, 0, group.Count(), 0);
        }

        var zone = file.OpenedFastFileZone;
        int slots = file.IsGhostsFile ? 0 : TagOperations.GetTagCount(zone);
        if (slots > 0)
        {
            int read = TagOperations.FindTags(zone)?.TagEntries.Count ?? 0;
            yield return new(["tags"], slots, read, 0, 0, slots - read, 0);
        }

        // Embedded assets have no independent pool slot or full-parse rating. Only include
        // groups actually discovered, and keep standalone counts consistent with Asset Pool.
        if (records.Images.Any(i => i.IsIw4) && !catalog.ByType.Any(c => c.TypeName == "image"))
            yield return EmbeddedGroup("image", records.Images, image => image.Name, _ => false);
        if (records.Iw4Models.Count > 0 && !catalog.ByType.Any(c => c.TypeName == "xmodel"))
            yield return EmbeddedGroup("xmodel", records.Iw4Models.Values, model => model.Name, _ => false);
        var features = WaWEditorCapabilities.For(file);
        if (features.Target is not { } target) yield break;
        bool Separate(string type) => features.HasViewer(type) && !catalog.ByType.Any(c => c.TypeName == type);
        bool writable = features.Ps3Layout || WaWFixedLayoutSave.Supports(catalog, target);
        if (Separate("image") && records.Images.Count > 0)
            yield return EmbeddedGroup("image", records.Images, i => i.Name,
                i => writable && i.WaWImage?.CanReplace(zone.Data) == true);
        if (Separate("material") && records.Materials.Count > 0)
        {
            bool ps3 = records.WaWStructure?.Issues.All(i => i.Severity == WaWValidationSeverity.Warning) == true;
            bool constants = WaWFixedMaterialEdit.Supports(catalog, target);
            bool samplers = WaWFixedRenderingEdit.SupportsSamplers(catalog, target);
            yield return EmbeddedGroup("material", records.Materials, m => m.Name,
                m => writable && m.WaWDetails is { } details && (features.Ps3Layout
                    ? ps3 && WaWMaterialEditor.CanEditSettings(details)
                    : WaWFixedRenderingEdit.CanEditSettings(details) ||
                      constants && WaWFixedMaterialEdit.Local(details) ||
                      samplers && details.Textures.Entries.Any(t => WaWFixedRenderingEdit.CanEditSampler(details, t))));
        }
        var physics = records.WaWAssetRanges.SelectMany(r => r.PhysicsAssets ?? []).ToArray();
        if (Separate("physpreset") && physics.OfType<WaWPhysicsPreset>().ToArray() is { Length: > 0 } presets)
            yield return EmbeddedGroup("physpreset", presets, p => p.Name.Value,
                p => writable && p.NativePlatform == target && WaWValueEditor.CanEdit(p));
        if (Separate("physconstraints") && physics.OfType<WaWPhysicsConstraints>().ToArray() is { Length: > 0 } constraints)
            yield return EmbeddedGroup("physconstraints", constraints, p => p.Name.Value,
                p => writable && p.NativePlatform == target && WaWValueEditor.CanEditConstraints(p));
    }

    private static AssetGroupCoverage EmbeddedGroup<T>(string type, IReadOnlyCollection<T> items,
        Func<T, string?> name, Func<T, bool> editable)
    {
        int refs = 0, edits = 0;
        foreach (var item in items)
            if (name(item)?.StartsWith(',') == true) refs++;
            else if (editable(item)) edits++;
        return new([type], items.Count, 0, 0, refs, 0, edits, Embedded: true);
    }
}
