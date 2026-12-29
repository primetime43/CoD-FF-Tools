using Call_of_Duty_FastFile_Editor.GameDefinitions;
using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly Button _exportSelectedMaterials = new() { Text = "Export selected…", AutoSize = true, Enabled = false };
    private readonly Button _exportShownMaterials = new() { Text = "Export shown…", AutoSize = true };

    private Control CreateMaterialsToolbar(ListView list, TextBox search)
    {
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, RowCount = 1 };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.Controls.Add(search, 0, 0);
        toolbar.Controls.Add(_exportSelectedMaterials, 1, 0);
        toolbar.Controls.Add(_exportShownMaterials, 2, 0);
        list.HideSelection = false;
        list.SelectedIndexChanged += (_, _) => _exportSelectedMaterials.Enabled = list.SelectedItems.Count > 0;
        _exportSelectedMaterials.Click += async (_, _) => await Export(list.SelectedItems.Cast<ListViewItem>());
        _exportShownMaterials.Click += async (_, _) => await Export(list.Items.Cast<ListViewItem>());
        return toolbar;

        async Task Export(IEnumerable<ListViewItem> rows)
        {
            if (!WaWFeatures.HasViewer("material") || _openedFastFile?.OpenedFastFileZone?.Data is not byte[] zone) return;
            var selection = rows.Select(row => (row.Tag as MaterialAsset)?.WaWDetails).OfType<WaWMaterialDetails>().ToArray();
            await WaWMaterialExportDialog.ExportAsync(this, zone, selection,
                _openedFastFile.IsFromZoneFile ? _openedFastFile.ZoneFilePath : _openedFastFile.FfFilePath, _processResult?.PcTextures);
        }
    }

    private void OpenWaWMaterialInspector(WaWMaterialDetails material, IWin32Window owner)
    {
        if (_openedFastFile?.OpenedFastFileZone?.Data is not byte[] zone)
            return;
        using var viewer = MakeWaWMaterialInspector(material, zone, owner == this);
        viewer.ShowDialog(owner);
    }

    private WaWMaterialViewerForm MakeWaWMaterialInspector(WaWMaterialDetails material, byte[] zone, bool allowEdit = true)
    {
        WaWMaterialDetails? definition = null;
        if (material.Name is { Length: > 1 } name && name[0] == ',')
        {
            var matches = _materials.Where(asset => asset.WaWDetails != null &&
                string.Equals(asset.Name, name[1..], StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length == 1)
                definition = matches[0].WaWDetails;
        }
        var structure = _processResult?.WaWStructure;
        var editor = IsWaWPs3Open && structure != null && structure.Issues.All(i => i.Severity == WaWValidationSeverity.Warning)
            ? new WaWMaterialEditor(structure, _processResult!.WaWAssetRanges) : null;
        var owner = allowEdit && definition == null && material.NativePlatform is Platform.PC or Platform.Wii or Platform.Xbox360 &&
            WaWFeatures.Target == material.NativePlatform &&
            WaWFixedLayoutSave.Supports(_assetCatalog, material.NativePlatform)
            ? _processResult!.WaWAssetRanges.FirstOrDefault(r => r.MaterialDetails?.Contains(material) == true) : default;
        var assignments = (owner.MaterialDetails != null || material.NativePlatform == Platform.Xbox360) &&
            _assetCatalog.MaterialLinks.Count > 0
            ? new WaWMaterialEditor(_assetCatalog, _processResult!.WaWAssetRanges) : null;
        bool fixedConstants = owner.MaterialDetails != null && WaWFixedMaterialEdit.Local(material) &&
            WaWFixedMaterialEdit.Supports(_assetCatalog, material.NativePlatform);
        bool fixedSamplers = owner.MaterialDetails != null && WaWFixedRenderingEdit.SupportsSamplers(_assetCatalog, material.NativePlatform) &&
            material.Textures.Entries.Any(t => WaWFixedRenderingEdit.CanEditSampler(material, t));
        bool fixedSettings = owner.MaterialDetails != null && WaWFixedRenderingEdit.CanEditSettings(material);
        return new WaWMaterialViewerForm(material, definition, zone, (source, owner) =>
        {
            if (source.TechniqueSet is not { } set)
                return;
            var techSet = CoD5GameDefinition.CreateTechSetAsset(zone, set, _processResult?.WaWTechniques);
            if (source.TechniqueSetName is { Length: > 0 } resolvedName)
            {
                techSet.Name = resolvedName;
                techSet.ReferencedName = resolvedName[0] == ',' ? resolvedName[1..] : null;
            }
            var local = techSet.ReferencedName is { } target
                ? _techSets.FirstOrDefault(candidate => string.Equals(candidate.Name, target, StringComparison.OrdinalIgnoreCase))
                : null;
            using var viewer = new TechSetViewerForm(techSet, local, zone, source,
                allowEdit && editor != null ? RecordWaWEdit : null);
            viewer.ShowDialog(owner);
        }, editor ?? assignments, allowEdit && editor != null ? ApplyMaterialEdit : null,
            allowEdit && (editor != null || WaWFeatures.FixedLayout && CanEditWaWImages) ? ApplyWaWImageEdit : null,
            _processResult?.PcTextures, fixedConstants ? (index, constant, value) =>
                ApplyFixedConstant(material, index, constant, value) : null,
            fixedSamplers ? (index, value) => ApplyRendering(
                WaWFixedRenderingEdit.Sampler(owner.PoolOffset, material, index, value), $"Texture {index}") : null,
            fixedSettings ? (key, rows, columns) => ApplyRendering(
                WaWFixedRenderingEdit.Settings(owner.PoolOffset, material, key, rows, columns), "Sort key and atlas") : null,
            assignments != null && owner.MaterialDetails != null ? ApplyAssignment : null);

        void ApplyAssignment(WaWFixedMaterialAssignment edit)
        {
            if (!ReferenceEquals(_openedFastFile.OpenedFastFileZone.Data, zone) ||
                !_processResult!.WaWAssetRanges.Contains(owner))
                throw new InvalidDataException("The zone has changed. Reopen the material.");
            var original = zone.AsSpan(edit.Offset, 4).ToArray();
            if (_pendingWaWValues.TryGetValue(edit.Offset, out var prior) && !original.AsSpan().SequenceEqual(prior.Current))
                throw new InvalidDataException("The material assignment has changed. Reopen the material.");

            AssetRecordCollection parsed;
            try
            {
                edit.Apply(zone);
                parsed = ParseAssetRecords(_openedFastFile);
                if (!parsed.WaWAssetRanges.Select(ZoneRangeBounds).SequenceEqual(_processResult.WaWAssetRanges.Select(ZoneRangeBounds)) ||
                    !parsed.Catalog.MaterialLinks.Any(l => l.FieldOffset == edit.Offset))
                    throw new InvalidDataException("The new material assignment could not be read back.");
            }
            catch
            {
                original.CopyTo(zone, edit.Offset);
                throw;
            }
            TrackWaWBytes(edit.Offset, original, "Material", $"Assignment at 0x{edit.Offset:X}", "Material",
                edit.OriginalName, edit.TargetName, assignment: edit);
            RefreshEditedAssets(parsed, [ChangeArea.Value]);
        }

        void ApplyRendering(WaWFixedRenderingEdit edit, string label)
        {
            if (!ReferenceEquals(_openedFastFile.OpenedFastFileZone.Data, zone) || WaWFeatures.Target != material.NativePlatform ||
                !_processResult!.WaWAssetRanges.Contains(owner) || edit.Offset < 0 || edit.Offset > zone.Length - edit.Length)
                throw new InvalidDataException("The material has changed. Reopen the material.");
            var original = zone.AsSpan(edit.Offset, edit.Length).ToArray();
            if (_pendingWaWValues.TryGetValue(edit.Offset, out var prior) && !original.AsSpan().SequenceEqual(prior.Current))
                throw new InvalidDataException("The rendering settings have changed. Reopen the material.");
            var staged = edit.Apply(zone, material.NativePlatform, _assetCatalog, owner, material);
            TrackWaWBytes(edit.Offset, original, "Material", $"{material.Name} · {label}", "Material", rendering: staged);
        }
    }

    private void ApplyFixedConstant(WaWMaterialDetails material, int index, WaWMaterialConstant constant,
        System.Numerics.Vector4 value)
    {
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        var owner = _processResult!.WaWAssetRanges.FirstOrDefault(r => r.MaterialDetails?.Contains(material) == true);
        int offset = constant.ValueOffset;
        if (owner.MaterialDetails == null || offset < 0 || offset > zone.Length - 16 ||
            WaWFeatures.Target != material.NativePlatform)
            throw new InvalidDataException("The material has changed. Reopen the material.");
        var original = zone.AsSpan(offset, 16).ToArray();
        if (_pendingWaWValues.TryGetValue(offset, out var prior) && !original.AsSpan().SequenceEqual(prior.Current))
            throw new InvalidDataException("The constant has changed. Reopen the material.");
        var edit = new WaWFixedMaterialEdit(owner.PoolOffset, material.Offset, index, constant, value);
        edit.Apply(zone, material.NativePlatform, _assetCatalog, owner, material);
        // The working zone already contains the pending vector. Validate that exact value at save time.
        TrackWaWBytes(offset, original, "Material", $"{material.Name} · {constant.Name}",
            material.NativePlatform == Platform.PC ? "PC material" : "Material",
            material: edit with { Expected = material.Constants.Entries[index] });
    }

    private void RefreshWaWMaterialDetails(IReadOnlyList<WaWAssetRange> ranges)
    {
        var materials = ranges.SelectMany(a => a.MaterialDetails ?? []).ToDictionary(m => m.Offset);
        foreach (var asset in _materials)
            if (asset.WaWDetails != null && materials.TryGetValue(asset.WaWDetails.Offset, out var current))
                asset.WaWDetails = current;
    }

    private void ApplyMaterialEdit(WaWMaterialEdit edit)
    {
        string? name = edit.MaterialName ?? edit.References.AssetRanges.FirstOrDefault(r =>
            edit.Offset >= r.StartOffset && edit.Offset < r.EndOffset).Name;
        if (edit.ConstantName != null) name += $" · {edit.ConstantName}";
        TrackWaWBytes(edit.Offset, edit.OriginalBytes, "Material", name ?? $"0x{edit.Offset:X}", "Material",
            edit.OriginalTarget, edit.NewTarget);
        RefreshValueReferences(edit.References.AssetRanges, edit.Structure);
        if (edit.Size != sizeof(uint)) return;
        var ranges = edit.References.AssetRanges;
        var selected = _materialsListView?.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.Tag;
        RefreshMaterialsList();
        if (selected != null && _materialsListView!.Items.Cast<ListViewItem>().FirstOrDefault(row => row.Tag == selected) is { } restored)
        {
            restored.Selected = true;
            restored.EnsureVisible();
        }
        var owner = ranges.First(r => r.StartOffset <= edit.Offset && edit.Offset < r.EndOffset);
        if (owner.MenuList != null)
        {
            var menus = owner.MenuList.Slots.Select(s => s.Menu).OfType<WaWMenu>();
            foreach (var menu in menus)
            {
                var displayed = _menuLists.SelectMany(l => l.Menus).FirstOrDefault(m => m.StartOffset == menu.StartOffset);
                if (displayed == null) continue;
                displayed.Window.WaWBackground = menu.Background;
                foreach (var item in menu.Items)
                    if (displayed.Items.FirstOrDefault(i => i.StartOffset == item.Offset) is { } view)
                        view.Window.WaWBackground = item.Background;
            }
            _menuPreview?.Invalidate();
        }
        if (owner.Model != null)
            PopulateAssetTabs();
        if (owner.Model != null || owner.GraphicsWorld != null)
            PrepareMapTabs();
    }
}
