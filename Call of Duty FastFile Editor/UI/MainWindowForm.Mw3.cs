using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private bool IsMw3Open => _openedFastFile?.IsMW3File == true;

    private void SaveMw3Zone(bool saveAs)
    {
        if (_processResult?.Mw3Patch is not { } patch) return;
        var source = _openedFastFile;
        string path = source.ZoneFilePath;
        if (saveAs || !source.IsFromZoneFile)
        {
            using var dialog = new SaveFileDialog
            {
                Title = "Save MW3 PS3 zone copy (signed FastFile stays unchanged)",
                Filter = "MW3 PS3 zone|*.mw3.zone",
                DefaultExt = "mw3.zone",
                FileName = source.IsFromZoneFile ? Path.GetFileName(path)
                    : Path.GetFileNameWithoutExtension(source.FfFilePath) + Mw3Ps3RawFiles.Extension
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            path = dialog.FileName;
        }

        try
        {
            var nodes = _rawFileNodes.ToDictionary(n => n.CodeStartPosition);
            var texts = patch.Files.Select(file =>
            {
                var node = nodes[file.Offset];
                return node.HasUnsavedChanges ? node.RawFileContent : file.Text;
            }).ToArray();
            patch.Save(path, texts);
            var saved = FastFile.FromZoneFile(path, GameVersion.MW3, Platform.PS3);
            _openedFastFile = saved;
            RefreshZoneData();
            EnableUI_Elements();
            UIManager.UpdateLoadedFileNameStatusStrip(loadedFileNameStatusLabel, saved);
            this.SetProgramTitle(path + " (Zone File)");
            RememberOpenedFile(path);
            DeleteWorkingZone(source);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "MW3 zone save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
