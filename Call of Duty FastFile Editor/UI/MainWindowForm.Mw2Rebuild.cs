using System.Text.Json;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private void PopulateMw2AssetActions(ContextMenuStrip menu, ZoneAssetEntry? entry)
    {
        var rows = _assetCatalog.Entries;
        bool dataPool = rows.Count > 0 && rows[^1].IsZoneFooter &&
            rows.All(r => r.TypeName is "rawfile" or "localize" or "stringtable" && r.Level == AssetParseLevel.Full);
        if (dataPool)
        {
            menu.Items.Add("Add localized string…", null, (_, _) =>
            {
                using var dialog = new RenameDialog("") { Text = "Enter localization key" };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string key = dialog.NewFileName;
                if (PromptForLocalizeEdit(key, "", false) is { } value)
                    ChangeMw2Asset($"Add '{key}'", zone => Mw2Ps3DataEditor.Add(zone, new(key, value)));
            });
            menu.Items.Add("Import new localized string or table…", null, (_, _) => ImportMw2Asset(null));
        }
        else menu.Items.Add("Adding or removing slots requires a self-contained data pool").Enabled = false;

        menu.Items.Add(new ToolStripSeparator());
        if (entry is not { TypeName: "localize" or "stringtable", Level: AssetParseLevel.Full, Body: { } body })
        {
            menu.Items.Add("Select a decoded localized string or string table").Enabled = false;
            return;
        }
        menu.Items.Add("Export portable asset…", null, (_, _) =>
        {
            using var dialog = new SaveFileDialog
            {
                Filter = "MW2 data asset|*.mw2.json",
                FileName = string.Join("_", Path.GetFileName(entry.DisplayName).Split(Path.GetInvalidFileNameChars())) + ".mw2.json"
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var asset = Mw2Ps3DataEditor.Export(_openedFastFile.OpenedFastFileZone.Data, body.StartOffset);
                AssetExportFile.Save(dialog.FileName, ".json", stream =>
                {
                    JsonSerializer.Serialize(stream, asset, new JsonSerializerOptions { WriteIndented = true });
                    return true;
                });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "MW2 export failed"); }
        });
        var later = rows.Skip(entry.Index + 1);
        if (entry.TypeName == "stringtable") later = later.SkipWhile(r => r.TypeName == "stringtable");
        if (dataPool || later.All(r => r.TypeName is "rawfile" or "localize"))
        {
            menu.Items.Add("Replace from portable asset…", null, (_, _) => ImportMw2Asset(body));
            if (entry.TypeName == "localize")
                menu.Items.Add("Edit and resize localized string…", null, (_, _) =>
                    ChangeMw2Asset($"Edit '{body.Name}'", zone =>
                    {
                        var original = Mw2Ps3DataEditor.Export(zone, body.StartOffset);
                        string? value = PromptForLocalizeEdit(original.Name, original.Value!, false);
                        return value == null || value == original.Value ? null :
                            Mw2Ps3DataEditor.Replace(zone, body.StartOffset, original with { Value = value });
                    }));
        }
        else menu.Items.Add("Later assets prevent safe resizing").Enabled = false;
        if (dataPool && rows.Count > 2)
            menu.Items.Add("Remove…", null, (_, _) => ChangeMw2Asset($"Remove '{entry.DisplayName}'",
                zone => Mw2Ps3DataEditor.Remove(zone, body.StartOffset)));
    }

    private void ImportMw2Asset(ZoneAssetBody? target)
    {
        using var dialog = new OpenFileDialog { Filter = "MW2 data asset|*.mw2.json|JSON|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        ChangeMw2Asset(target == null ? $"Add from '{dialog.SafeFileName}'" : $"Replace '{target.Name}'", zone =>
        {
            using var input = File.OpenRead(dialog.FileName);
            var asset = JsonSerializer.Deserialize<Mw2DataAsset>(input, new JsonSerializerOptions
            {
                UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
            }) ?? throw new InvalidDataException("Expected an MW2 data asset.");
            return target == null ? Mw2Ps3DataEditor.Add(zone, asset) :
                Mw2Ps3DataEditor.Replace(zone, target.StartOffset, asset);
        });
    }

    private void ChangeMw2Asset(string operation, Func<byte[], byte[]?> prepare)
    {
        if (!IsMw2Ps3Open || !CanChangeWaWLayout()) return;
        var file = _openedFastFile;
        try
        {
            if (_hasUnsavedChanges || HasPendingMapEdits)
                throw new InvalidOperationException("Save pending changes before changing the asset layout.");
            byte[] source = file.OpenedFastFileZone.Data;
            var result = prepare(source);
            if (result == null) return;
            string target = file.IsFromZoneFile ? file.ZoneFilePath : file.FfFilePath;
            if (MessageBox.Show(this, $"{operation} and save immediately?\n\n{target}\n\n" +
                "References by name in scripts and other assets are left unchanged.", "Rebuild MW2 zone",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Mw2Ps3DataEditor.Save(source, result, file.ZoneFilePath, file.IsFromZoneFile ? null : file.FfFilePath);
            RefreshZoneData();
            _saveState.Text = "MW2 asset changes saved and verified";
            _saveState.Visible = true;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "MW2 asset layout", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
