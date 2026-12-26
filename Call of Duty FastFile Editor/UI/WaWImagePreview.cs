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
    private readonly byte[] _zone;
    private WaWModelImage? _image;

    public WaWImagePreview(byte[] zone)
    {
        _zone = zone;
        Dock = DockStyle.Fill;
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2) };
        toolbar.Controls.AddRange([_level, _face, _ignoreAlpha]);
        Controls.AddRange([_picture, _status, toolbar, _export]);
        _level.SelectedIndexChanged += (_, _) => RefreshPreview();
        _face.SelectedIndexChanged += (_, _) => RefreshPreview();
        _ignoreAlpha.CheckedChanged += (_, _) => RefreshPreview();
        _export.Click += (_, _) =>
        {
            if (_picture.Image == null || _image == null || FindForm() is not Form owner)
                return;
            string stem = WaWMaterialExporter.FileStem(_image.Name, _image.FileOffset);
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

    public static Form CreateViewer(WaWModelImage image, byte[] zone)
    {
        var viewer = new Form
        {
            Text = $"Image – {image.Name ?? $"0x{image.HeaderOffset:X}"}",
            StartPosition = FormStartPosition.CenterParent, Size = new Size(800, 640), MinimumSize = new Size(400, 300)
        };
        var preview = new WaWImagePreview(zone);
        viewer.Controls.Add(preview);
        preview.ShowImage(image);
        ThemeManager.ApplyTheme(viewer);
        return viewer;
    }

    public void ShowImage(WaWModelImage? image, string unavailable = "Image data unavailable")
    {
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
        RefreshPreview();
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
        _status.Text = $"{_image.FormatName}  ·  {_image.Mips[level].Size:N0} bytes  ·  Zone offset 0x{offset:X}";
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
