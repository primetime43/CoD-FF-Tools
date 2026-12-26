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
            if (!IsWaWPs3Open || _openedFastFile?.OpenedFastFileZone?.Data is not byte[] zone) return;
            var selection = rows.Select(row => (row.Tag as MaterialAsset)?.WaWDetails).OfType<WaWMaterialDetails>().ToArray();
            await WaWMaterialExportDialog.ExportAsync(this, zone, selection,
                _openedFastFile.IsFromZoneFile ? _openedFastFile.ZoneFilePath : _openedFastFile.FfFilePath);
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
            using var viewer = new TechSetViewerForm(techSet, local, zone, source);
            viewer.ShowDialog(owner);
        }, editor, allowEdit ? ApplyMaterialEdit : null);
    }

    private void ApplyMaterialEdit(WaWMaterialEdit edit)
    {
        byte[] data = _openedFastFile.OpenedFastFileZone.Data;
        // A weapon or FX edit can cover a previously tracked material edit. Keep both expectations current.
        bool tracked = false;
        foreach (var (start, bytes) in _pendingWaWValues)
        {
            if (start > edit.Offset || edit.Offset + edit.Size > start + bytes.Length) continue;
            data.AsSpan(edit.Offset, edit.Size).CopyTo(bytes.AsSpan(edit.Offset - start));
            tracked = true;
        }
        if (!tracked)
            _pendingWaWValues[edit.Offset] = data.AsSpan(edit.Offset, edit.Size).ToArray();
        _hasUnsavedChanges = true;
        UpdateWaWSaveState();

        var ranges = edit.References.AssetRanges;
        _processResult!.WaWStructure = edit.Structure;
        _processResult.WaWAssetRanges = ranges;
        var materials = ranges.SelectMany(a => a.MaterialDetails ?? []).ToDictionary(m => m.Offset);
        foreach (var asset in _materials)
            if (asset.WaWDetails != null && materials.TryGetValue(asset.WaWDetails.Offset, out var current))
                asset.WaWDetails = current;
        var byPool = ranges.ToDictionary(r => r.PoolOffset);
        foreach (var (_, row) in _allAssetPoolItems)
            if (row.Tag is WaWAssetRange prior && byPool.TryGetValue(prior.PoolOffset, out var current))
                row.Tag = current;

        if (edit.Size != sizeof(uint)) return;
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
        if ((owner.Model != null || owner.GraphicsWorld != null) && mainTabControl.TabPages.Contains(collision_Map_AssetTabPage))
            PopulateCollision_Map_Asset_StringData();
    }
}
