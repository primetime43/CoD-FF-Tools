using Call_of_Duty_FastFile_Editor.UI;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using FastFileLib.GameDefinitions;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly Button _assetActionsButton = new() { Text = "Edit assets ▾", AutoSize = true, Anchor = AnchorStyles.Left };

    private bool CanRebuildWaWPool => IsWaWPs3Open ||
        WaWFeatures.FixedLayout && _assetCatalog.HasNativeLayout && UsesWaWPendingEdits;

    private void ShowWaWAssetActions()
    {
        var selection = assetPoolListView.SelectedItems;
        var entry = selection.Count == 1 ? _allAssetPoolItems.FirstOrDefault(x => x.Row == selection[0]).Entry : null;
        var menu = new ContextMenuStrip();
        menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
        if (IsMw2Ps3Open)
        {
            PopulateMw2AssetActions(menu, entry);
            menu.Show(_assetActionsButton, 0, _assetActionsButton.Height);
            return;
        }
        menu.Items.Add("Add raw file…", null, (_, _) =>
        {
            using var file = new OpenFileDialog { Title = "Select raw content", Filter = "All files|*.*" };
            if (file.ShowDialog(this) != DialogResult.OK) return;
            string path = PromptForGamePath(Path.GetFileName(file.FileName));
            if (!string.IsNullOrWhiteSpace(path))
                RebuildWaWZone($"Add raw file '{path}'", b => b.AddRawFile(path, File.ReadAllBytes(file.FileName)), "rawfile");
        });
        menu.Items.Add("Add localized string…", null, (_, _) =>
        {
            using var dialog = new RenameDialog("") { Text = "Enter localization key" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            string key = dialog.NewFileName;
            if (PromptForLocalizeEdit(key, "", false) is { } value)
                RebuildWaWZone($"Add localized string '{key}'", b => b.AddLocalized(key, value), "localize");
        });
        menu.Items.Add("Import new asset body…", null, (_, _) => ImportWaWBody(null));
        menu.Items.Add(new ToolStripSeparator());
        if (entry is { IsZoneFooter: false, Body: { Verified: true } body })
        {
            string type = IsWaWPs3Open ? ((CoD5AssetTypePS3)body.TypeId).ToString() : entry.TypeName;
            menu.Items.Add("Export asset body…", null, (_, _) => ExportWaWBody(body, type));
            if (IsWaWPs3Open || WaWZoneRebuilder.SupportsNativeBody(type, body.Name))
            {
                menu.Items.Add("Replace asset body…", null, (_, _) => ImportWaWBody(body, type));
                if (type == "rawfile" &&
                    _rawFileNodes?.FirstOrDefault(node => node.StartOfFileHeader == body.StartOffset) is { } raw &&
                    CanResizeWaWRawFile(raw))
                    menu.Items.Add("Resize raw file…", null, (_, _) => PromptWaWRawSize(raw));
                if (body.Name is { } name)
                    menu.Items.Add("Rename…", null, (_, _) => RenameWaWAsset(body.StartOffset, name));
                menu.Items.Add("Remove…", null, (_, _) => RemoveWaWAsset(body.StartOffset, entry.DisplayName));
            }
        }
        else
            menu.Items.Add("Select one verified asset to edit").Enabled = false;
        menu.Show(_assetActionsButton, 0, _assetActionsButton.Height);
    }

    private void PromptWaWRawSize(RawFileNode node)
    {
        using var dialog = new RawFileSizeAdjust { CurrentFileSize = WaWRawAllocation(node), AllowShrink = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            StageWaWRawSize(node, dialog.NewFileSize);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Raw File Resize", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ExportWaWBody(ZoneAssetBody body, string type)
    {
        string name = Path.GetFileName(body.Name)?.TrimStart(',') ?? $"asset_{body.StartOffset:X}";
        using var dialog = new SaveFileDialog
        {
            Title = $"Export serialized {WaWFeatures.Target} body", Filter = "Serialized asset|*.asset",
            FileName = $"{string.Join("_", name.Split(Path.GetInvalidFileNameChars()))}.{type}.asset"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            AssetExportFile.Save(dialog.FileName, ".asset", stream =>
            {
                stream.Write(_openedFastFile.OpenedFastFileZone.Data, body.StartOffset, body.EndOffset - body.StartOffset);
                return true;
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Asset export failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ImportWaWBody(ZoneAssetBody? selected, string? selectedType = null)
    {
        using var dialog = new OpenFileDialog
        {
            Title = $"Select a self-contained {WaWFeatures.Target} body (name.type.asset)",
            Filter = selectedType != null ? $"{selectedType} body|*.{selectedType}.asset" :
                IsWaWPs3Open ? "Serialized asset|*.asset" :
                "Supported assets|*.rawfile.asset;*.localize.asset;*.stringtable.asset"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string suffix = Path.GetExtension(Path.GetFileNameWithoutExtension(dialog.FileName)).TrimStart('.');
        if (!dialog.FileName.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) ||
            !Enum.TryParse<CoD5AssetTypePS3>(suffix, true, out var type) ||
            !string.Equals(type.ToString(), suffix, StringComparison.OrdinalIgnoreCase) || !Enum.IsDefined(type) ||
            (selected != null && selectedType != type.ToString()) ||
            (!IsWaWPs3Open && !WaWZoneRebuilder.SupportsNativeBody(type.ToString(), null)))
        {
            string expected = selectedType != null ? $"a .{selectedType}.asset file" :
                IsWaWPs3Open ? "an exported body named name.type.asset" :
                "a .rawfile.asset, .localize.asset or .stringtable.asset file";
            MessageBox.Show(this, $"Choose {expected}.", "Asset type required");
            return;
        }

        string operation = selected == null ? $"Add {type}" : $"Replace '{selected.Name}'";
        RebuildWaWZone($"{operation} using '{dialog.SafeFileName}' (including its stored name)",
            b => selected == null ? b.Add(type, File.ReadAllBytes(dialog.FileName)) :
                b.Replace(selected.StartOffset, File.ReadAllBytes(dialog.FileName)), selected == null ? type.ToString() : null);
    }

    private void RenameWaWAsset(int offset, string name)
    {
        using var dialog = new RenameDialog(name) { Text = "Rename asset" };
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.NewFileName != name)
            RebuildWaWZone($"Rename '{name}' to '{dialog.NewFileName}'", b => b.Rename(offset, dialog.NewFileName));
    }

    private void RemoveWaWAsset(int offset, string name) =>
        RebuildWaWZone($"Remove '{name}'", b => b.Remove(offset));

    private void RebuildWaWZone(string operation, Func<WaWZoneRebuilder, byte[]> rebuild, string? addedType = null)
    {
        if (!CanRebuildWaWPool || !CanChangeWaWLayout()) return;
        var file = _openedFastFile;
        string target = file.IsFromZoneFile ? file.ZoneFilePath : file.FfFilePath;
        if (MessageBox.Show(this, $"{operation} and save immediately?\n\n{target}\n\n" +
            "The editor checks packed pointers. References by name in scripts and other assets are left unchanged.",
            "Rebuild zone", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        try
        {
            UseWaitCursor = true;
            byte[] zone = file.OpenedFastFileZone.Data;
            if (!File.ReadAllBytes(file.ZoneFilePath).AsSpan().SequenceEqual(zone))
                throw new InvalidDataException("The zone has changed on disk. Reopen it before editing the asset pool.");
            SaveWaWZoneChange(rebuild(new WaWZoneRebuilder(zone, WaWFeatures.Target!.Value)), addedType: addedType);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Zone rebuild", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            UseWaitCursor = false;
        }
    }
}
