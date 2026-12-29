using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly Button _loadPcImages = new() { AutoSize = true, Text = "Load PC textures…" };
    private readonly Button _clearPcImages = new() { AutoSize = true, Text = "Clear textures" };
    private readonly Label _pcImageStatus = new() { AutoSize = true, Margin = new Padding(8, 8, 3, 3) };
    private FlowLayoutPanel? _pcTextureBar;

    private void ConfigurePcTextures()
    {
        bool enabled = WaWFeatures.Target == Platform.PC && _images.Any(i => i.WaWImage?.CanLoadExternal == true);
        if (enabled && _pcTextureBar == null)
        {
            _pcTextureBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            _pcTextureBar.Controls.AddRange([_loadPcImages, _clearPcImages, _pcImageStatus]);
            _loadPcImages.Click += async (_, _) => await LoadPcTexturesAsync();
            _clearPcImages.Click += (_, _) => SetPcTextures(null);
            imagesTabPage.Controls.Add(_pcTextureBar);
            ThemeManager.ApplyTheme(_pcTextureBar);
        }
        if (_pcTextureBar == null) return;
        _pcTextureBar.Visible = enabled;
        if (!enabled) return;
        int total = _images.Count(i => i.WaWImage?.CanLoadExternal == true);
        int found = _images.Count(i => i.WaWImage?.ExternalSource != null);
        _clearPcImages.Enabled = found > 0;
        _loadPcImages.Text = found == 0 ? "Load PC textures…" : "Change PC textures…";
        _pcImageStatus.Text = $"{found:N0} of {total:N0} external images loaded  ·  Select .iwd archives or .iwi files for preview and export.";
    }

    private async Task LoadPcTexturesAsync()
    {
        using var picker = new OpenFileDialog
        {
            Title = "Select all PC texture sources for this FastFile",
            Filter = "WaW PC textures (*.iwd, *.iwi)|*.iwd;*.iwi",
            Multiselect = true
        };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        var document = _processResult;
        var paths = picker.FileNames;
        var images = _images.Select(i => i.WaWImage).OfType<WaWModelImage>().ToArray();
        Enabled = false;
        UseWaitCursor = true;
        try
        {
            var result = await Task.Run(() => WaWPcTextureSet.Load(paths, images));
            if (IsDisposed || _processResult != document) return;
            if (result.Count > 0) SetPcTextures(result);
            if (result.Count == 0 || result.Issues.Count != 0)
            {
                string message = result.Count == 0
                    ? "No compatible images found. Current previews are unchanged."
                    : $"Loaded {result.Count:N0} textures. Some images could not be used.";
                if (result.Issues.Count > 0)
                    message += "\n\n" + string.Join("\n", result.Issues.Take(6)) +
                        (result.Issues.Count > 6 ? $"\n… and {result.Issues.Count - 6:N0} more." : "");
                MessageBox.Show(this, message, "PC textures", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException)
        {
            if (!IsDisposed) MessageBox.Show(this, error.Message, "Cannot load PC textures",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            if (!IsDisposed)
            {
                Enabled = true;
                UseWaitCursor = false;
            }
        }
    }

    private void SetPcTextures(WaWPcTextureSet? textures)
    {
        var images = _images.Select(i => i.WaWImage).OfType<WaWModelImage>();
        if (textures == null) WaWPcTextureSet.Clear(images);
        else textures.Apply(images);
        _processResult.PcTextures = textures;
        _textureRevision++;
        ConfigurePcTextures();
        PopulateWaWImageRows();
    }
}
