using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWImagePreview : UserControl
{
    private readonly PictureBox _picture = new()
    {
        Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Texture preview"
    };
    private readonly ComboBox _level = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Mip level", Width = 175
    };
    private readonly ComboBox _face = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Cubemap face", Width = 90
    };
    private readonly Label _status = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(5) };
    private readonly CheckBox _ignoreAlpha = new() { Text = "Ignore alpha", AutoSize = true, Margin = new Padding(4, 6, 0, 0) };
    private readonly Button _export = new() { Text = "Export selected level as PNG…", Dock = DockStyle.Bottom, AutoSize = true };
    private readonly Button _replace = new() { Dock = DockStyle.Bottom, AutoSize = true, Text = "Replace from PNG…" };
    private readonly byte[] _zone;
    private WaWModelImage? _image;

    public WaWImagePreview(byte[] zone, Action<WaWImageReplacement>? apply = null)
    {
        _zone = zone;
        Dock = DockStyle.Fill;
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2) };
        toolbar.Controls.AddRange([_level, _face, _ignoreAlpha]);
        Controls.AddRange([_picture, _status, toolbar, _export]);
        if (apply != null)
        {
            Controls.Add(_replace);
            _replace.Click += (_, _) => ReplaceFromPng(apply);
        }
        _level.SelectedIndexChanged += (_, _) => RefreshPreview();
        _face.SelectedIndexChanged += (_, _) => RefreshPreview();
        _ignoreAlpha.CheckedChanged += (_, _) => RefreshPreview();
        _export.Click += (_, _) =>
        {
            if (_picture.Image == null || _image == null || FindForm() is not Form owner)
                return;
            string stem = WaWMaterialExporter.FileStem(_image.Name, _image.ExternalSource == null ? _image.FileOffset : _image.HeaderOffset);
            if (_image.IsCubemap)
                stem += $"_face{_face.SelectedIndex}";
            if (_level.SelectedIndex > 0 || _image.IsCubemap)
                stem += $"_mip{_level.SelectedIndex}";
            // Cubemap alpha can carry data unrelated to transparency. Preserve it on export.
            using var original = _ignoreAlpha.Checked &&
                _image.DecodeMip(_zone, _level.SelectedIndex, _face.SelectedIndex) is { } decoded
                ? WaWTextureBitmap.Create(decoded) : null;
            WaWMaterialExportDialog.ExportTexture(owner, original ?? _picture.Image, stem + ".png");
        };
        ShowImage(null, "No texture selected");
    }

    public static Form CreateViewer(WaWModelImage image, byte[] zone, Action<WaWImageReplacement>? apply = null)
    {
        var viewer = new Form
        {
            Text = $"Image – {image.Name ?? $"0x{image.HeaderOffset:X}"}",
            StartPosition = FormStartPosition.CenterParent, Size = new Size(800, 640), MinimumSize = new Size(400, 300)
        };
        var preview = new WaWImagePreview(zone, apply);
        viewer.Controls.Add(preview);
        preview.ShowImage(image);
        ThemeManager.ApplyTheme(viewer);
        return viewer;
    }

    public void ShowImage(WaWModelImage? image, string unavailable = "Image data unavailable")
    {
        if (image?.UnavailableReason is { } reason)
        {
            unavailable = reason;
            image = null;
        }
        _image = null;
        _level.Items.Clear();
        _face.Items.Clear();
        _level.Visible = image != null;
        _face.Visible = image?.IsCubemap == true;
        _ignoreAlpha.Visible = image != null;
        _ignoreAlpha.Checked = image?.IsCubemap == true;
        _status.Text = unavailable;
        if (image != null)
        {
            for (int i = 0; i < image.Mips.Count; i++)
            {
                var mip = image.Mips[i];
                _level.Items.Add($"Mip {i}   ·   {mip.Width} × {mip.Height}");
            }
            for (int i = 0; i < image.FaceCount; i++)
                _face.Items.Add($"Face {i}");
            _level.SelectedIndex = _face.SelectedIndex = 0;
            _level.Enabled = image.Mips.Count > 1;
        }
        _image = image;
        _replace.Enabled = image?.CanReplace(_zone) == true;
        _replace.Text = image?.IsCubemap == true ? "Replace selected face from PNG…" : "Replace from PNG…";
        RefreshPreview();
    }

    private void ReplaceFromPng(Action<WaWImageReplacement> apply)
    {
        if (_image is not { } image || FindForm() is not Form owner) return;
        int face = _face.SelectedIndex;
        using var picker = new OpenFileDialog
        {
            Title = $"Choose a {image.Width} × {image.Height} PNG for {image.Name}",
            Filter = "PNG image (*.png)|*.png"
        };
        if (picker.ShowDialog(owner) != DialogResult.OK) return;
        try
        {
            owner.UseWaitCursor = true;
            var pixels = WaWTextureBitmap.ReadPng(picker.FileName, image.Width, image.Height);
            var edit = new WaWImageReplacement(_zone, image, face, image.Width, image.Height, pixels);
            owner.UseWaitCursor = false;
            if (!edit.HasChanges)
            {
                MessageBox.Show(owner, "The encoded mip levels already match this image.", "Replace texture");
                return;
            }
            if (!ConfirmReplacement(owner, image, edit)) return;
            owner.UseWaitCursor = true;
            apply(edit);
            if (_level.SelectedIndex == 0) RefreshPreview();
            else _level.SelectedIndex = 0;
            _status.Text += "\nReplaced in memory. Use File → Save to keep the change.";
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
        {
            MessageBox.Show(owner, error.Message, "Cannot replace texture", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { owner.UseWaitCursor = false; }
    }

    private bool ConfirmReplacement(Form owner, WaWModelImage image, WaWImageReplacement edit)
    {
        string face = image.IsCubemap ? $" · Face {edit.Face} only" : "";
        string conversion = image.Format switch
        {
            0 => "4-bit grayscale, no alpha",
            1 or 50 or 0x81 => "Grayscale, no alpha",
            5 => "RGB5A3, reduced color precision and up to 3 bits of alpha",
            9 => "Up to 256 RGB5A3 colors shared across all mip levels",
            3 or 51 or 0x8B => "Grayscale with alpha",
            22 or 0x9E => "RGB, no alpha",
            14 or 0x31545844 or 0x86 => "Lossy color, alpha below 128 becomes transparent",
            0x33545844 or 0x87 => "Lossy color, 4-bit alpha",
            0x35545844 or 0x88 => "Lossy color and alpha",
            _ => "Full color and alpha"
        };
        using var dialog = new Form
        {
            Text = $"Replace texture – {image.Name}", StartPosition = FormStartPosition.CenterParent,
            Size = new Size(620, 540), MinimumSize = new Size(520, 340)
        };
        var summary = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = $"{image.Width} × {image.Height} · {image.FormatName}{face} · {image.Mips.Count} mip levels\n" +
                $"{conversion}\nReplaces the base image and all its mip levels for every use of this texture." };
        using var bitmap = WaWTextureBitmap.Create(edit.Preview, ignoreAlpha: _ignoreAlpha.Checked);
        var preview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Image = bitmap,
            AccessibleName = "Encoded texture preview" };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var replace = new Button { Text = "Replace texture", AutoSize = true, DialogResult = DialogResult.OK };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, replace]);
        dialog.CancelButton = cancel;
        dialog.Controls.AddRange([preview, summary, buttons]);
        ThemeManager.ApplyTheme(dialog);
        return dialog.ShowDialog(owner) == DialogResult.OK;
    }

    private void RefreshPreview()
    {
        _picture.Image?.Dispose();
        _picture.Image = null;
        _export.Enabled = false;
        if (_image == null)
            return;

        int level = _level.SelectedIndex, face = _face.SelectedIndex;
        int offset = _image.GetMipOffset(level, face);
        if (_image.DecodeMip(_zone, level, face) is not { } texture)
        {
            _status.Text = offset < 0 ? "The image stream offset could not be verified." :
                "The texture layout is unsupported or the level is incomplete.";
            return;
        }
        _picture.Image = WaWTextureBitmap.Create(texture, ignoreAlpha: _ignoreAlpha.Checked);
        _export.Enabled = true;
        string location = _image.ExternalSource is { } source ? $"External (read-only) · {source}" : $"Zone offset 0x{offset:X}";
        _status.Text = $"{_image.FormatName}  ·  {_image.Mips[level].Size:N0} bytes  ·  {location}";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _picture.Image?.Dispose();
            _picture.Image = null;
        }
        base.Dispose(disposing);
    }
}
