using System.Drawing.Drawing2D;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWFontViewerForm : Form
{
    private WaWFontAtlas? _atlas;

    public WaWFontViewerForm(WaWAssetRange asset, WaWFont font, byte[] zone)
    {
        Text = $"Font – {asset.Name?.TrimStart(',') ?? "Unnamed"}";
        Size = new Size(1030, 720);
        MinimumSize = new Size(675, 470);
        StartPosition = FormStartPosition.CenterParent;

        var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(1000, 580), SplitterDistance = 430 };
        var glyphs = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, MultiSelect = false,
            HideSelection = false, AccessibleName = "Glyph metrics", ShowItemToolTips = true
        };
        glyphs.Columns.Add("Character", 75);
        glyphs.Columns.Add("Code", 75);
        glyphs.Columns.Add("X offset", 65);
        glyphs.Columns.Add("Y offset", 65);
        glyphs.Columns.Add("Advance", 65);
        glyphs.Columns.Add("Size", 72);
        foreach (var glyph in font.Glyphs)
        {
            string character = glyph.Code == ' ' ? "Space" :
                char.IsControl((char)glyph.Code) || char.IsSurrogate((char)glyph.Code) ? "—" : ((char)glyph.Code).ToString();
            glyphs.Items.Add(new ListViewItem([character, $"U+{glyph.Code:X4}", glyph.XOffset.ToString(),
                glyph.YOffset.ToString(), glyph.Advance.ToString(), $"{glyph.Width} × {glyph.Height}"])
            {
                Tag = glyph,
                ToolTipText = $"UV ({glyph.S0:0.######}, {glyph.T0:0.######})–({glyph.S1:0.######}, {glyph.T1:0.######})"
            });
        }
        split.Panel1.Controls.Add(glyphs);

        var atlasView = new Canvas { Dock = DockStyle.Fill, AccessibleName = "Glyph atlas" };
        var sampleView = new Canvas { Dock = DockStyle.Bottom, Height = 74, AccessibleName = "Font sample rendering" };
        var sample = new TextBox
        {
            Dock = DockStyle.Bottom, Text = "Quick brown fox 0123456789",
            AccessibleName = "Sample text", MaxLength = 260
        };
        var missing = new Label { Dock = DockStyle.Bottom, Height = 34, AutoEllipsis = true, Padding = new Padding(6, 5, 4, 0) };
        var layers = new ComboBox
        {
            AccessibleName = "Atlas layer", DropDownStyle = ComboBoxStyle.DropDownList, Width = 128
        };
        layers.Items.AddRange(["Main atlas", "Glow atlas"]);
        var atlasStatus = new Label { AutoSize = true, Margin = new Padding(8, 7, 0, 0) };
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        var load = new Button { Text = "Load atlas…", AutoSize = true };
        toolbar.Controls.AddRange([layers, load, atlasStatus]);
        split.Panel2.Controls.Add(atlasView);
        split.Panel2.Controls.Add(sampleView);
        split.Panel2.Controls.Add(missing);
        split.Panel2.Controls.Add(sample);
        split.Panel2.Controls.Add(toolbar);
        Controls.Add(split);
        Controls.Add(new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = $"{font.PixelHeight} px  •  {font.Glyphs.Count:N0} of {font.GlyphCount:N0} glyphs  •  Zone offset 0x{asset.StartOffset:X}"
        });
        var codes = font.Glyphs.Select(glyph => (char)glyph.Code).ToHashSet();

        glyphs.SelectedIndexChanged += (_, _) => atlasView.Invalidate();
        sample.TextChanged += (_, _) => RefreshSample();
        var donors = new Dictionary<int, (WaWModelMaterial Material, byte[] Bytes, string File)>();
        load.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Title = $"Choose a WaW {font.NativePlatform} atlas source",
                Filter = "FastFiles|*.ff" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            string path = picker.FileName;
            int layer = layers.SelectedIndex;
            load.Enabled = false;
            try
            {
                var (bytes, assets) = await Task.Run(() => WaWDependencyFiles.ReadCompanion(path, font.NativePlatform));
                if (IsDisposed) return;
                if (font.FindAtlas(layer == 1, assets) is not { } match)
                    throw new InvalidDataException("The file has no unique matching atlas with local pixels.");
                donors[layer] = (match, bytes, Path.GetFileName(path));
                ShowAtlas();
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                if (!IsDisposed) MessageBox.Show(this, error.Message, "Font atlas", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            finally { if (!IsDisposed) load.Enabled = true; }
        };
        layers.SelectedIndexChanged += (_, _) => ShowAtlas();
        void ShowAtlas()
        {
            _atlas?.Dispose();
            var material = layers.SelectedIndex == 1 ? font.GlowMaterial : font.Material;
            bool external = donors.TryGetValue(layers.SelectedIndex, out var donor);
            if (external) material = donor.Material;
            _atlas = WaWFontAtlas.Load(font, material, external ? donor.Bytes : zone);
            load.Visible = _atlas == null && !string.IsNullOrEmpty(material.Name);
            atlasStatus.Text = _atlas is { } loaded
                ? $"{loaded.Bitmap.Width} × {loaded.Bitmap.Height}  •  {material.Name ?? "Unnamed material"}"
                : material.Name is { } name ? $"Atlas unavailable  •  {name}" : "Atlas unavailable";
            if (external) atlasStatus.Text += $"  •  {donor.File}";
            atlasView.Invalidate();
            RefreshSample();
        }
        atlasView.Paint += (_, e) =>
        {
            if (_atlas is not { } atlas)
                return;

            float scale = Math.Min((atlasView.Width - 16f) / atlas.Bitmap.Width, (atlasView.Height - 16f) / atlas.Bitmap.Height);
            if (scale <= 0)
                return;
            var bounds = new RectangleF((atlasView.Width - atlas.Bitmap.Width * scale) / 2,
                (atlasView.Height - atlas.Bitmap.Height * scale) / 2, atlas.Bitmap.Width * scale, atlas.Bitmap.Height * scale);
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.DrawImage(atlas.Bitmap, bounds);
            if (glyphs.SelectedItems.Count == 1 && glyphs.SelectedItems[0].Tag is WaWFontGlyph glyph &&
                atlas.Bounds(glyph) is { IsEmpty: false } area)
                e.Graphics.DrawRectangle(Pens.Orange, bounds.X + area.X * scale, bounds.Y + area.Y * scale,
                    area.Width * scale, area.Height * scale);
        };
        sampleView.Paint += (_, e) => _atlas?.Draw(e.Graphics, sample.Text, new PointF(8, 12), Math.Clamp(font.PixelHeight, 16, 44));
        Shown += (_, _) =>
        {
            if (glyphs.Items.Count > 0)
                (glyphs.Items.Cast<ListViewItem>().FirstOrDefault(row => row.Tag is WaWFontGlyph { Code: 65 }) ?? glyphs.Items[0])
                    .Selected = true;
        };
        layers.SelectedIndex = 0;
        ThemeManager.ApplyTheme(this);

        void RefreshSample()
        {
            var absent = sample.Text.Where(code => !codes.Contains(code)).Distinct().ToArray();
            missing.Text = absent.Length == 0 ? "Sample glyphs available" :
                $"Glyphs missing in this font: {string.Join(", ", absent.Take(8).Select(code => $"U+{(int)code:X4}"))}" +
                (absent.Length > 8 ? $" and {absent.Length - 8} more" : "");
            sampleView.Invalidate();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _atlas?.Dispose();
            _atlas = null;
        }
        base.Dispose(disposing);
    }

    private sealed class Canvas : Panel
    {
        public Canvas()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(Color.FromArgb(27, 29, 32));
    }
}
