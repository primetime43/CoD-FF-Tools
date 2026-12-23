using Call_of_Duty_FastFile_Editor.GameDefinitions;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private void OpenWaWMaterialInspector(WaWMaterialDetails material, IWin32Window owner)
    {
        if (_openedFastFile?.OpenedFastFileZone?.Data is not byte[] zone)
            return;
        using var viewer = MakeWaWMaterialInspector(material, zone);
        viewer.ShowDialog(owner);
    }

    private WaWMaterialViewerForm MakeWaWMaterialInspector(WaWMaterialDetails material, byte[] zone)
    {
        WaWMaterialDetails? definition = null;
        if (material.Name is { Length: > 1 } name && name[0] == ',')
        {
            var matches = _materials.Where(asset => asset.WaWDetails != null &&
                string.Equals(asset.Name, name[1..], StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length == 1)
                definition = matches[0].WaWDetails;
        }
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
            using var viewer = new TechSetViewerForm(techSet, local);
            viewer.ShowDialog(owner);
        });
    }
}
