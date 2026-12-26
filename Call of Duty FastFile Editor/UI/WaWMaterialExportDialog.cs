using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal static class WaWMaterialExportDialog
{
    public static async Task ExportAsync(Form owner, byte[] zone, WaWMaterialDetails[] selection, string? source = null)
    {
        if (selection.Length == 0) return;
        string stem = selection.Length == 1
            ? WaWMaterialExporter.FileStem(selection[0].Name, selection[0].Offset)
            : $"{Path.GetFileNameWithoutExtension(source)}-materials";
        using var dialog = new SaveFileDialog
        {
            Title = "Export materials with settings, packed data and available textures",
            Filter = "Material archive (*.zip)|*.zip", DefaultExt = "zip", FileName = stem + ".zip"
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;
        var path = dialog.FileName;
        var offsets = selection.Select(m => m.Offset).ToArray();
        string message;
        bool success = false;
        owner.UseWaitCursor = true;
        owner.Enabled = false;
        try
        {
            var result = await Task.Run(() => SaveArchive(path, zone, offsets));
            message = $"Exported {result.Materials:N0} material records and {result.Pngs:N0} PNGs to {path}.";
            if (result.UnresolvedReferences > 0)
                message += $"\nReferences without a unique local definition: {result.UnresolvedReferences:N0}.";
            if (result.UnavailableTextureSlots > 0)
                message += $"\nTexture slots without a PNG: {result.UnavailableTextureSlots:N0}.";
            message += "\n\nSee materials.json in the archive for details.";
            success = true;
        }
        catch (Exception ex) when (IsExportError(ex))
        {
            message = ex.Message;
        }
        finally
        {
            if (!owner.IsDisposed)
            {
                owner.Enabled = true;
                owner.UseWaitCursor = false;
            }
        }
        if (!owner.IsDisposed)
            MessageBox.Show(owner, message, "Export materials", MessageBoxButtons.OK,
                success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    internal static WaWMaterialExporter.Result SaveArchive(string path, byte[] zone, int[] offsets) =>
        Save(path, ".zip", stream => WaWMaterialExporter.Write(stream, zone, offsets, WaWTextureBitmap.EncodePng));

    public static void ExportTexture(Form owner, Image preview, string fileName)
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Export selected texture level with alpha", Filter = "PNG image (*.png)|*.png", DefaultExt = "png",
            FileName = fileName
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;
        try
        {
            Save(dialog.FileName, ".png", stream =>
            {
                preview.Save(stream, ImageFormat.Png);
                return true;
            });
        }
        catch (Exception ex) when (IsExportError(ex))
        {
            MessageBox.Show(owner, ex.Message, "Export texture", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static bool IsExportError(Exception ex) => ex is IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or ExternalException or NotSupportedException;

    // Publish only complete exports, preserving any existing file on encoder or I/O failure.
    private static T Save<T>(string path, string extension, Func<Stream, T> write)
    {
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Choose a file with the {extension} extension.");
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            T result;
            using (output) result = write(output);
            File.Move(temp, path, overwrite: true);
            return result;
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
