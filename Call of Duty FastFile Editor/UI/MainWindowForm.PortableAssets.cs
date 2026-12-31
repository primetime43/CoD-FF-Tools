using System.Text.Json;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private void PopulateDataActions(ContextMenuStrip menu, ZoneAssetEntry? entry)
    {
        var rows = _assetCatalog.Entries;
        bool mw2 = IsMw2Ps3Open;
        bool dataPool = !mw2 || rows.Count > 0 && rows[^1].IsZoneFooter &&
            rows.All(r => r.TypeName is "rawfile" or "localize" or "stringtable" && r.Level == AssetParseLevel.Full);
        if (dataPool)
        {
            menu.Items.Add("Add localized string…", null, (_, _) =>
            {
                using var dialog = new RenameDialog("") { Text = "Enter localization key" };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string key = dialog.NewFileName;
                if (PromptForLocalizeEdit(key, "", false, structural: true) is { } value)
                    ApplyPortableAsset(new(key, value), null);
            });
            menu.Items.Add("Import new localized string or table…", null, (_, _) => ImportPortableAsset(null));
        }
        else menu.Items.Add("Adding or removing slots requires a self-contained data pool").Enabled = false;

        if (entry is not { TypeName: "localize" or "stringtable", IsReference: false, Body: { Verified: true } body } ||
            mw2 && entry.Level != AssetParseLevel.Full)
        {
            if (mw2) menu.Items.Add("Select a decoded localized string or string table").Enabled = false;
            return;
        }
        menu.Items.Add(new ToolStripSeparator());
        PortableDataAsset Read()
        {
            byte[] zone = _openedFastFile.OpenedFastFileZone.Data;
            return mw2 ? Mw2Ps3DataEditor.Export(zone, body.StartOffset) :
                WaWZoneRebuilder.ExportData(zone, WaWFeatures.Target!.Value, _assetCatalog, body.StartOffset);
        }

        menu.Items.Add("Export portable asset…", null, (_, _) =>
        {
            string suffix = mw2 ? ".mw2.json" : ".waw.json";
            using var dialog = new SaveFileDialog
            {
                Filter = $"Portable data asset|*{suffix}",
                FileName = string.Join("_", Path.GetFileName(entry.DisplayName).Split(Path.GetInvalidFileNameChars())) + suffix
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var asset = Read();
                AssetExportFile.Save(dialog.FileName, ".json", stream =>
                {
                    JsonSerializer.Serialize(stream, asset, new JsonSerializerOptions { WriteIndented = true });
                    return true;
                });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Asset export failed"); }
        });
        if (!mw2 && entry.TypeName == "localize" && !entry.Editable)
        {
            menu.Items.Add("Shared or read-only localized string").Enabled = false;
            return;
        }
        var later = rows.Skip(entry.Index + 1);
        if (entry.TypeName == "stringtable") later = later.SkipWhile(r => r.TypeName == "stringtable");
        if (dataPool || later.All(r => r.TypeName is "rawfile" or "localize"))
        {
            menu.Items.Add("Replace from portable asset…", null, (_, _) => ImportPortableAsset(body));
            if (entry.TypeName == "localize")
                menu.Items.Add("Edit and resize localized string…", null, (_, _) =>
                {
                    try
                    {
                        var original = Read();
                        string? value = PromptForLocalizeEdit(original.Name, original.Value!, false, structural: true);
                        if (value != null && value != original.Value)
                            ApplyPortableAsset(original with { Value = value }, body);
                    }
                    catch (Exception ex) { MessageBox.Show(this, ex.Message, "Localized string"); }
                });
        }
        else menu.Items.Add("Later assets prevent safe resizing").Enabled = false;
        if (mw2 && dataPool && rows.Count > 2)
            menu.Items.Add("Remove…", null, (_, _) => ChangeMw2Asset($"Remove '{entry.DisplayName}'",
                zone => Mw2Ps3DataEditor.Remove(zone, body.StartOffset)));
    }

    private void ImportPortableAsset(ZoneAssetBody? target)
    {
        using var dialog = new OpenFileDialog { Filter = "Portable data asset|*.waw.json;*.mw2.json|JSON|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var asset = JsonSerializer.Deserialize<PortableDataAsset>(File.ReadAllBytes(dialog.FileName), new JsonSerializerOptions
            {
                UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
            }) ?? throw new InvalidDataException("Expected a portable data asset.");
            ApplyPortableAsset(asset, target);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Asset import failed"); }
    }

    private void ApplyPortableAsset(PortableDataAsset asset, ZoneAssetBody? target)
    {
        string operation = target == null ? $"Add '{asset.Name}'" : $"Replace '{target.Name}'";
        if (IsMw2Ps3Open)
            ChangeMw2Asset(operation, zone => target == null ? Mw2Ps3DataEditor.Add(zone, asset) :
                Mw2Ps3DataEditor.Replace(zone, target.StartOffset, asset));
        else
            RebuildWaWZone(operation, builder => builder.ImportData(asset, target?.StartOffset),
                target != null ? null : asset.Rows == null ? "localize" : "stringtable");
    }
}
