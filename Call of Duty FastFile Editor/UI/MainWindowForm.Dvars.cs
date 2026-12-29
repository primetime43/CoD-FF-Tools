using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;
using FastFileLib.AI;
using System.Globalization;
using System.Text;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private TabPage? _dvarPage;
    private WaWDvarCatalog? _dvarCatalog;

    private void PopulateDvars()
    {
        RawFileNode[] files = ShowAssetType("rawfile")
            ? (_rawFileNodes ?? []).Where(n => WaWDvars.Supports(n.FileName)).ToArray() : [];
        var menus = mainTabControl.TabPages.Contains(menuFilesTabPage) ? MenuDvars().ToArray() : [];
        if (files.Length == 0 && menus.Length == 0) return;
        var view = new WaWDvarView(files, menus, (node, use) =>
        {
            OpenWorkspacePage(rawFilesPage);
            SelectScript(node, use.Offset, use.Name.Length);
        }, ReviewDvar, _dvarCatalog, catalog => _dvarCatalog = catalog);
        _dvarPage = new TabPage("Dvar Explorer") { Name = "dvarExplorer" };
        _dvarPage.Controls.Add(view);
        mainTabControl.TabPages.Insert(mainTabControl.TabPages.IndexOf(assetPoolTabPage), _dvarPage);
        ThemeManager.ApplyTheme(_dvarPage);
    }

    private IEnumerable<(WaWDvarUse Use, Action Open)> MenuDvars()
    {
        foreach (var list in _menuLists ?? [])
        foreach (var menu in list.Menus.Where(m => m.ReferenceTarget == null))
        foreach (var item in menu.Items)
        {
            string context = $"{menu.Name}  ·  Item {item.SlotIndex}  ·  {item.Window?.Name}";
            void Open()
            {
                if (FindTreeNodeByTag(menuFilesTreeView.Nodes, menu) is not { } node) return;
                OpenWorkspacePage(menuFilesTabPage);
                node.EnsureVisible();
                menuFilesTreeView.SelectedNode = node;
                int index = menu.Items.IndexOf(item) + 1;
                if (_menuItemSelector != null && index > 0 && index < _menuItemSelector.Items.Count)
                    _menuItemSelector.SelectedIndex = index;
            }
            static string Display(float n) => n.ToString("R", CultureInfo.InvariantCulture);
            WaWDvarUse Reference(string name, string kind, string? value = null) =>
                new(name, kind, list.Name, 0, item.StartOffset ?? -1, context, value);
            if (item.WaWSlider is { } slider)
                yield return (Reference(slider.Name, "Slider default", Display(slider.Default)) with
                    { Minimum = Display(slider.Minimum), Maximum = Display(slider.Maximum) }, Open);
            else if (!string.IsNullOrWhiteSpace(item.Dvar))
                yield return (Reference(item.Dvar, "Menu binding"), Open);
            if (!string.IsNullOrWhiteSpace(item.DvarTest))
                yield return (Reference(item.DvarTest, "Menu test"), Open);
            foreach (var setting in item.WaWDvarActions ?? [])
                yield return (Reference(setting.Name, "Menu action", setting.Value), Open);
            foreach (var condition in item.WaWVisibilityConditions ?? [])
                if (condition.Variable is WaWMenuVariable.DvarBool or WaWMenuVariable.DvarFloat or WaWMenuVariable.DvarString)
                    yield return (Reference(condition.Name, "Visibility test"), Open);
        }
    }

    private bool ReviewDvar(RawFileNode node, WaWDvarUse use, string value)
    {
        if (!UsesWaWPendingEdits || !_rawFileNodes.Contains(node)) throw new InvalidOperationException("Reopen the current assignment.");
        string text = node.RawFileContent;
        string pending = WaWDvars.Replace(text, use, value);
        if (_pendingWaWRawSizes.TryGetValue(node, out int size) && Encoding.UTF8.GetByteCount(pending.TrimEnd('\0')) > size)
            throw new InvalidDataException($"The new value exceeds the requested size for {node.FileName}. Revert the resize first.");
        if (Encoding.UTF8.GetString(node.RawFileBytes).TrimEnd('\0') == pending.TrimEnd('\0'))
            pending = Encoding.UTF8.GetString(node.RawFileBytes);
        ScriptUpdate[] edits = [new(0, node.FileName, text, pending)];
        using var review = new ScriptReviewForm(edits, $"{use.Name}  ·  {use.Kind}  ·  {node.FileName}  ·  Line {use.Line}\r\n" +
            "Only this assignment will change. Apply stages the edit in Changes. Use Save As to create a test copy.");
        if (review.ShowDialog(this) != DialogResult.OK) return false;
        if (!UsesWaWPendingEdits || !_rawFileNodes.Contains(node)) throw new InvalidOperationException("The open file changed.");
        ApplyScriptUpdates([node], edits);
        return true;
    }
}
