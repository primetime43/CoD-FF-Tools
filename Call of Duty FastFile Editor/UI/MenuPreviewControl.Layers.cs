using Call_of_Duty_FastFile_Editor.Models;

namespace Call_of_Duty_FastFile_Editor.UI;

public sealed partial class MenuPreviewControl
{
    // A runtime-only menu can have many owner draws sharing a single rectangle.
    // Keep their serialized order and expose each layer separately for selection.
    private void DrawStoredLayers(Graphics g, RectangleF window, List<ItemDef> items)
    {
        _hitBoxes.Clear();
        _navigationHitBoxes.Clear();
        var panel = Rectangle.Round(window);
        panel.Inflate(-12, -10);
        int height = Font.Height + 7;
        if (panel.Width < 80 || panel.Height < height) return;
        int count = Math.Max(0, panel.Height / height - 2);
        int selected = SelectedItem == null ? -1 : items.IndexOf(SelectedItem);
        int first = Math.Clamp(selected - count / 2, 0, Math.Max(0, items.Count - count));
        int end = Math.Min(first + count, items.Count);
        using var background = new SolidBrush(Color.FromArgb(20, 23, 29));
        using var alternate = new SolidBrush(Color.FromArgb(30, 36, 44));
        using var active = new SolidBrush(Color.FromArgb(35, 80, 120));
        g.FillRectangle(background, panel);
        var row = new Rectangle(panel.Left, panel.Top, panel.Width, height);
        string range = count >= items.Count ? $"{items.Count} layers" : $"Layers {first + 1}–{end} of {items.Count}";
        string status = ShowLayers ? "" : "   ·   Static preview unavailable";
        if (items.Any(i => i.HasInferredContent)) status += "   ·   ~ inferred reference";
        Cell(range + status, 0, 100, Color.LightSteelBlue);
        row.Y += height;
        if (count == 0) return;
        Columns("#", "Layer", "Owner draw", "Material", "Client rect", Color.SkyBlue);
        for (int i = first; i < end; i++)
        {
            row.Y += height;
            var item = items[i];
            var w = item.Window;
            var rect = w?.RectClient;
            var material = w?.BackgroundMaterial?.TrimStart(',');
            if (string.IsNullOrEmpty(material) && w is { WaWBackground.Pointer: not 0 })
                material = $"0x{w.WaWBackground.Pointer:X8}";
            string label = !string.IsNullOrEmpty(w?.Name) ? w.Name
                : !string.IsNullOrEmpty(item.Text) ? item.Text
                : item.HasTextExpression ? "Text expression"
                : item.UnresolvedText ? $"0x{item.TextReference:X8}"
                : $"Type {item.Type}";
            if (i == selected || i % 2 == 0) g.FillRectangle(i == selected ? active : alternate, row);
            if (item.Iw4Source is { } source && (source.InferredName != null ||
                string.IsNullOrEmpty(w?.Name) && source.InferredText != null))
                label = "~ " + label;
            Columns(((item.SlotIndex ?? i) + 1).ToString(), EscapeControls(label),
                w is { OwnerDraw: not 0 } ? w.OwnerDraw.ToString() : "—",
                (item.Iw4Source?.InferredBackground != null ? "~ " : "") + (material ?? "—"),
                rect == null ? "—" : $"{rect.X:0.#}  {rect.Y:0.#}  {rect.W:0.#}  {rect.H:0.#}", Color.WhiteSmoke);
            _hitBoxes.Add((item, row));
        }

        void Columns(string number, string label, string owner, string material, string rect, Color color)
        {
            Cell(number, 0, 6, color);
            Cell(label, 6, 33, color);
            Cell(owner, 33, 48, color);
            Cell(material, 48, 76, color);
            Cell(rect, 76, 100, color);
        }

        void Cell(string text, int left, int right, Color color)
        {
            var cell = new Rectangle(row.Left + row.Width * left / 100, row.Top,
                row.Width * (right - left) / 100, height);
            TextRenderer.DrawText(g, text, Font, cell, color, TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
