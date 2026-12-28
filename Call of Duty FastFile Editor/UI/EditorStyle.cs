namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Shared sizing and artwork for editor commands. Keep the original controls and keyboard behavior.</summary>
internal static class EditorStyle
{
    private sealed record Icon(string Glyph, Color Color, int Size);

    public static void SetGlyph(this ToolStripItem item, string glyph)
    {
        int size = item.Owner?.ImageScalingSize.Height ?? 16;
        Color color = item is ToolStripButton { Checked: true } ? SystemColors.HighlightText : ThemeManager.Text;
        var icon = new Icon(glyph, color, size);
        var previous = item.Image;
        if (previous?.Tag is Icon old)
        {
            if (old == icon) return;
        }
        else
        {
            if (item is ToolStripButton button) button.CheckedChanged += (_, _) => RefreshGlyph(button);
            item.Disposed += (_, _) => item.Image?.Dispose();
        }
        var image = new Bitmap(size, size) { Tag = icon };
        using (var g = Graphics.FromImage(image))
        using (var font = new Font("Segoe MDL2 Assets", size * .88f, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(color))
        using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.DrawString(glyph, font, brush, new RectangleF(0, 0, size, size), format);
        }
        item.Image = image;
        if (previous?.Tag is Icon) previous.Dispose();
    }

    public static void RefreshGlyph(ToolStripItem item)
    {
        if (item.Image?.Tag is Icon icon) item.SetGlyph(icon.Glyph);
    }

    public static FlowLayoutPanel Actions(Button primary, Button cancel)
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 12, 0, 0), WrapContents = false
        };
        foreach (Button button in new[] { cancel, primary })
        {
            button.Anchor = AnchorStyles.None;
            button.AutoSize = true;
            button.MinimumSize = button.LogicalToDeviceUnits(new Size(92, 32));
            button.Margin = new Padding(8, 0, 0, 0);
            bar.Controls.Add(button);
        }
        return bar;
    }

    public static Panel SearchField(TextBox input)
    {
        int Px(int value) => input.LogicalToDeviceUnits(value);
        var frame = new Panel
        {
            Dock = DockStyle.Top, Padding = new Padding(Px(30), Px(8), Px(8), Px(6)),
            Height = input.Font.Height + Px(16)
        };
        input.BorderStyle = BorderStyle.None;
        input.Dock = DockStyle.Fill;
        frame.Controls.Add(input);
        var icon = new Font("Segoe MDL2 Assets", 10);
        frame.Disposed += (_, _) => icon.Dispose();
        frame.MouseDown += (_, _) => input.Focus();
        frame.Resize += (_, _) => frame.Invalidate();
        input.GotFocus += (_, _) => frame.Invalidate();
        input.LostFocus += (_, _) => frame.Invalidate();
        frame.Paint += (_, e) =>
        {
            var color = input.Focused ? ThemeManager.Accent : ThemeManager.Border;
            e.Graphics.Clear(input.BackColor);
            ControlPaint.DrawBorder(e.Graphics, frame.ClientRectangle, color, ButtonBorderStyle.Solid);
            TextRenderer.DrawText(e.Graphics, "\uE721", icon, new Rectangle(0, 0, frame.Padding.Left, frame.Height),
                input.Focused ? ThemeManager.Accent : ThemeManager.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        };
        return frame;
    }
}
