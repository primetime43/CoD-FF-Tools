using System.Drawing.Drawing2D;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal static class WaWWeaponTableViews
{
    public static TabPage Accuracy(IReadOnlyList<WaWWeaponAccuracyCurve> curves)
    {
        var page = new TabPage("AI accuracy");
        var picker = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        var chart = new AccuracyPlot { Dock = DockStyle.Fill };
        var points = List(("Point", 56), ("X", 92), ("Y", 92), ("Offset", 90));
        points.Dock = DockStyle.Right;
        points.Width = 350;
        var info = new Label { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(5) };
        foreach (var curve in curves)
            picker.Items.Add($"{curve.Target}   ·   {(curve.Original ? "Original" : "Current")}   ·   {curve.Name}");
        picker.SelectedIndexChanged += (_, _) =>
        {
            var curve = curves[picker.SelectedIndex];
            chart.Points = curve.Points;
            chart.Invalidate();
            points.Items.Clear();
            for (int i = 0; i < curve.Points.Count; i++)
            {
                var p = curve.Points[i];
                points.Items.Add(new ListViewItem(new[] { i.ToString(), p.X.ToString("R"), p.Y.ToString("R"),
                    $"0x{curve.FileOffset + i * 8:X}" }));
            }
            info.Text = curve.Resolved
                ? $"{curve.Count} points   ·   {(curve.Pointer == uint.MaxValue ? "Inline" : "Shared")}   ·   Zone 0x{curve.FileOffset:X}"
                : $"Unresolved array 0x{curve.Pointer:X8}   ·   {curve.Count} declared points";
        };
        page.Controls.Add(chart);
        page.Controls.Add(points);
        page.Controls.Add(info);
        page.Controls.Add(picker);
        picker.SelectedIndex = 0;
        return page;
    }

    public static TabPage Flames(IReadOnlyList<WaWFlameTable> tables)
    {
        var page = new TabPage("Flame tables");
        var list = List(("Offset", 105), ("Parameter", 335), ("Value or asset", 420));
        var picker = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var table in tables)
            picker.Items.Add($"{(table.FirstPerson ? "First person" : "Third person")}   ·   {table.Name}   ·   Zone 0x{table.FileOffset:X}");
        picker.SelectedIndexChanged += (_, _) =>
        {
            var table = tables[picker.SelectedIndex];
            list.BeginUpdate();
            list.Items.Clear();
            for (int i = 0; i < table.Values.Count; i++)
                Add(i * 4, WaWFlameTable.Parameters[i], table.Values[i].ToString("R"));
            Add(424, "Name", table.Name);
            for (int i = 0; i < WaWFlameTable.MaterialSlots.Count; i++)
                Add(428 + i * 4, $"Material · {WaWFlameTable.MaterialSlots[i]}", table.Materials.GetValueOrDefault(i).Name);
            for (int i = 0; i < WaWFlameTable.SoundSlots.Count; i++)
                Add(460 + i * 4, $"Sound · {WaWFlameTable.SoundSlots[i]}", table.Sounds.GetValueOrDefault(i));
            list.EndUpdate();

            void Add(int offset, string label, string? value) =>
                list.Items.Add(new ListViewItem(new[] { $"0x{table.FileOffset + offset:X}", label, value ?? "—" }));
        };
        page.Controls.Add(list);
        page.Controls.Add(picker);
        picker.SelectedIndex = 0;
        return page;
    }

    private static ListView List(params (string Name, int Width)[] columns)
    {
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false };
        foreach (var (name, width) in columns) list.Columns.Add(name, width);
        return list;
    }

    private sealed class AccuracyPlot : Control
    {
        public IReadOnlyList<WaWAccuracyPoint> Points { get; set; } = [];

        public AccuracyPlot()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 150 || Height < 100) return;
            if (Points.Count == 0 || Points.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y)))
            {
                TextRenderer.DrawText(e.Graphics, "No plottable points", Font, ClientRectangle, ForeColor);
                return;
            }
            double left = Math.Min(0, Points.Min(p => p.X)), right = Math.Max(1, Points.Max(p => p.X));
            double low = Math.Min(0, Points.Min(p => p.Y)), high = Math.Max(1, Points.Max(p => p.Y));
            int w = Width - 90, h = Height - 64;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var grid = new Pen(Color.FromArgb(55, ForeColor));
            using var pen = new Pen(SystemColors.Highlight, 2);
            for (int i = 0; i <= 5; i++)
            {
                int x = 60 + w * i / 5, y = 24 + h - h * i / 5;
                g.DrawLine(grid, x, 24, x, h + 24);
                g.DrawLine(grid, 60, y, 60 + w, y);
                TextRenderer.DrawText(g, (left + (right - left) * i / 5).ToString("G3"), Font,
                    new Rectangle(x - 30, h + 28, 60, 24), ForeColor, TextFormatFlags.HorizontalCenter);
                TextRenderer.DrawText(g, (low + (high - low) * i / 5).ToString("G3"), Font,
                    new Rectangle(0, y - 11, 55, 22), ForeColor, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
            PointF? previous = null;
            foreach (var point in Points)
            {
                var pt = new PointF(60 + (float)((point.X - left) * w / (right - left)),
                    24 + (float)((high - point.Y) * h / (high - low)));
                if (previous is { } last) g.DrawLine(pen, last, pt);
                g.FillEllipse(SystemBrushes.Highlight, pt.X - 4, pt.Y - 4, 8, 8);
                previous = pt;
            }
        }
    }
}
