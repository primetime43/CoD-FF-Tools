using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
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
