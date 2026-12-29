using Call_of_Duty_FastFile_Editor.Models;
using System.Drawing.Imaging;

namespace Call_of_Duty_FastFile_Editor.UI
{
    /// <summary>
    /// Modal viewer for raw files whose bytes are a native image format
    /// (JPEG, PNG, BMP, GIF, TIFF, ICO). Unlike <see cref="ImagePreviewForm"/>
    /// — which decodes the IW <c>image</c> asset type and handles DXT etc. —
    /// this viewer just hands the bytes to <see cref="Bitmap"/> which handles
    /// the standard formats natively. Used for the surprisingly common case
    /// of `.jpg`/`.png` etc. shipped as <c>rawfile</c> assets inside FFs
    /// (e.g. Ghosts <c>ui_mp/ingamestore/img_store_*.jpg</c>).
    /// </summary>
    public class RawFileImageViewerForm : Form
    {
        public RawFileImageViewerForm(RawFileNode node)
        {
            Text = node.IsImage ? $"Image Preview — {node.FileName}" : $"Bink video — {node.FileName}";
            Size = new Size(900, 700);
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(400, 300);
            Controls.Add(new RawFileImagePreview(node));
        }
    }

    internal sealed class RawFileImagePreview : UserControl
    {
        private readonly RawFileNode _node;
        private readonly MemoryStream _stream;
        private readonly PictureBox _pictureBox;
        private readonly Label _infoLabel;
        private readonly Label _statusLabel;
        private readonly Button _saveButton;

        public RawFileImagePreview(RawFileNode node)
        {
            _node = node;
            _stream = new MemoryStream(node.RawFileBytes ?? [], writable: false);
            Dock = DockStyle.Fill;
            Padding = new Padding(10);

            _infoLabel = new Label
            {
                Dock = DockStyle.Top,
                Height = Font.Height * 3,
                AutoEllipsis = true,
            };

            var bottomPanel = new Panel { Dock = DockStyle.Bottom, Height = 35 };
            _statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(5),
                TextAlign = ContentAlignment.MiddleLeft,
            };
            _saveButton = new Button
            {
                Text = "Save As…",
                Dock = DockStyle.Right,
                Width = 110,
                Enabled = false,
            };
            _saveButton.Click += SaveButton_Click;
            bottomPanel.Controls.Add(_statusLabel);
            bottomPanel.Controls.Add(_saveButton);

            _pictureBox = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.CenterImage,
                AccessibleName = node.FileName,
            };

            Controls.Add(_pictureBox);
            Controls.Add(bottomPanel);
            Controls.Add(_infoLabel);

            if (node.IsImage)
                LoadImage();
            else
            {
                _infoLabel.Text = $"{node.FileName}   ·   Bink video   ·   {node.RawFileBytes?.Length:N0} bytes";
                _statusLabel.Text = "Use Save As to export the original video.";
                _saveButton.Enabled = true;
            }
        }

        private void LoadImage()
        {
            byte[]? bytes = _node.RawFileBytes;
            if (bytes == null || bytes.Length == 0)
            {
                _infoLabel.Text = $"Name: {_node.FileName}\nSize: 0 bytes";
                _statusLabel.Text = "No bytes available.";
                _statusLabel.ForeColor = Color.Red;
                return;
            }

            try
            {
                var bitmap = new Bitmap(_stream);
                _pictureBox.Image = bitmap;
                _pictureBox.Resize += (_, _) => FitImage();
                FitImage();
                _saveButton.Enabled = true;

                _infoLabel.Text =
                    $"{_node.FileName}\n{bitmap.RawFormat}   ·   {bitmap.Width:N0} × {bitmap.Height:N0} px   ·   {bytes.Length:N0} bytes";
                _statusLabel.Text = "Image stored as a raw file  ·  Read-only preview";
            }
            catch (Exception ex)
            {
                _infoLabel.Text = $"Name: {_node.FileName}\nSize: {bytes.Length:N0} bytes";
                _statusLabel.Text = $"Could not decode as image: {ex.Message}";
                _statusLabel.ForeColor = Color.Red;
            }
        }

        private void FitImage()
        {
            if (_pictureBox.Image is not { } image) return;
            _pictureBox.SizeMode = image.Width > _pictureBox.ClientSize.Width || image.Height > _pictureBox.ClientSize.Height
                ? PictureBoxSizeMode.Zoom : PictureBoxSizeMode.CenterImage;
        }

        /// <summary>
        /// Save As writes the <b>original</b> bytes verbatim (preserves the
        /// FF-shipped format byte-for-byte). If the user picks a different
        /// extension we re-encode through <see cref="Bitmap.Save(string, ImageFormat)"/>.
        /// </summary>
        private void SaveButton_Click(object? sender, EventArgs e)
        {
            using var dlg = new SaveFileDialog
            {
                Title = _node.IsImage ? "Save Image" : "Save Video",
                FileName = Path.GetFileName(_node.FileName),
                Filter = _node.IsImage ? "Original Bytes|*.*|PNG|*.png|JPEG|*.jpg|Bitmap|*.bmp|GIF|*.gif" : "Bink video|*.bik",
                DefaultExt = Path.GetExtension(_node.FileName)?.TrimStart('.') ?? "png",
            };
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;

            try
            {
                string outExt = Path.GetExtension(dlg.FileName).ToLowerInvariant();
                string srcExt = Path.GetExtension(_node.FileName).ToLowerInvariant();
                // If the output extension matches the source, dump bytes verbatim.
                // Otherwise re-encode through the bitmap.
                if (outExt == srcExt || dlg.FilterIndex == 1 /* "Original Bytes" */)
                {
                    File.WriteAllBytes(dlg.FileName, _node.RawFileBytes ?? Array.Empty<byte>());
                }
                else
                {
                    ImageFormat fmt = outExt switch
                    {
                        ".jpg" or ".jpeg" => ImageFormat.Jpeg,
                        ".bmp" => ImageFormat.Bmp,
                        ".gif" => ImageFormat.Gif,
                        _ => ImageFormat.Png,
                    };
                    _pictureBox.Image!.Save(dlg.FileName, fmt);
                }
                _statusLabel.Text = $"Saved to: {dlg.FileName}";
                _statusLabel.ForeColor = Color.DarkGreen;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save file: {ex.Message}", "Save Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                var image = _pictureBox.Image;
                _pictureBox.Image = null;
                image?.Dispose();
                _stream.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
