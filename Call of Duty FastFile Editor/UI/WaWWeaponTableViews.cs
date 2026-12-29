using System.ComponentModel;
using System.Drawing.Drawing2D;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal static class WaWWeaponTableViews
{
    public static void AddTabs(TabControl tabs, WaWWeaponPreview preview, WaWWeaponTableEditor editor, Action changed, Action dirty)
    {
        if (preview.Accuracy.Count > 0)
            Add("AI accuracy", preview.Accuracy.Select(c => (c.HeaderOffset,
                $"{c.Target}   ·   {(c.Original ? "Original" : "Current")}   ·   {c.Name}   ·   " +
                (c.Resolved ? $"{c.Count} points" : $"Unresolved array 0x{c.Pointer:X8}"))).ToArray(), true);
        if (preview.FlameTables.Count > 0)
            Add("Flame tables", preview.FlameTables.Select(t => (t.FirstPerson ? 0x99C : 0x9A0,
                $"{(t.FirstPerson ? "First person" : "Third person")}   ·   {t.Name}   ·   Zone 0x{t.FileOffset:X}")).ToArray());
        var bindings = editor.Fields.Where(f => f.Group is "Script strings" or "Materials" or "Bounce sounds")
            .Select(f => f.Group).Distinct().Select(group => (-1, group)).ToArray();
        if (bindings.Length > 0) Add("Bindings", bindings);

        void Add(string title, (int Parent, string Label)[] sections, bool accuracy = false)
        {
            var page = new TabPage(title) { Padding = new Padding(6) };
            var picker = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
            var grid = new DataGridView
            {
                Dock = accuracy ? DockStyle.Right : DockStyle.Fill, Width = 465, RowHeadersVisible = false,
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, MultiSelect = false,
                EditMode = DataGridViewEditMode.EditOnEnter, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };
            var chart = accuracy ? new AccuracyPlot { Dock = DockStyle.Fill } : null;
            var info = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            var reset = new Button { Text = "Reset value", Dock = DockStyle.Right, Width = 100 };
            var bar = new Panel { Dock = DockStyle.Bottom, Height = 34, Padding = new Padding(0, 4, 0, 0) };
            bar.Controls.Add(info);
            bar.Controls.Add(reset);
            if (chart != null) page.Controls.Add(chart);
            page.Controls.Add(grid);
            page.Controls.Add(picker);
            page.Controls.Add(bar);
            tabs.TabPages.Add(page);
            foreach (string label in new[] { "Field", "Value", "Original", "Zone offset" })
            {
                int index = grid.Columns.Add(label, label);
                var column = grid.Columns[index];
                column.SortMode = DataGridViewColumnSortMode.NotSortable;
                column.ReadOnly = index != 1;
                column.FillWeight = index == 3 ? 80 : index == 0 && !accuracy ? 200 : 110;
            }
            bool loading = false;
            var rows = Array.Empty<WaWWeaponTableField>();
            void ShowInfo()
            {
                if (loading) return;
                var field = grid.CurrentRow?.Tag as WaWWeaponTableField;
                reset.Enabled = field != null && editor.Value(field.Offset) != field.Value;
                info.Text = field switch
                {
                    null => "No resolved values.",
                    { Editable: false, Numeric: true } => "Read only. This value or its ownership could not be verified for editing.",
                    { Editable: false } => "Read only. No compatible replacement for this slot.",
                    { Numeric: true } => "Enter a number using a decimal point.",
                    { Kind: WaWWeaponTableKind.ScriptId } => "Reuse a script string from the same role. Check the animation and sound pairing.",
                    { Kind: WaWWeaponTableKind.Material } => "Choose an earlier material with the same TechSet and texture layout.",
                    { Kind: WaWWeaponTableKind.Sound } when field.WriteOffset != field.Offset =>
                        "Choose a sound with the same name length. The game may need a companion file.",
                    _ => "Choose an earlier sound from this table family. The game may need a companion file."
                };
                if (field?.Uses.Count > 1) info.Text += "   Shared by " + string.Join(", ", field.Uses);
                if (chart == null) return;
                chart.Selected = grid.CurrentRow == null ? -1 : grid.CurrentRow.Index / 2;
                chart.Invalidate();
            }
            void Plot()
            {
                if (chart == null) return;
                float Coordinate(int index) => float.Parse(editor.Value(rows[index].Offset), System.Globalization.CultureInfo.InvariantCulture);
                chart.Points = Enumerable.Range(0, rows.Length / 2)
                    .Select(i => new WaWAccuracyPoint(Coordinate(i * 2), Coordinate(i * 2 + 1))).ToArray();
                chart.Invalidate();
            }
            void Populate()
            {
                if (!grid.EndEdit() || picker.SelectedIndex < 0) return;
                loading = true;
                grid.Rows.Clear();
                var section = sections[picker.SelectedIndex];
                rows = editor.Fields.Where(f => section.Parent == -1 ? f.Group == section.Label : f.Parent == section.Parent).ToArray();
                foreach (var field in rows)
                {
                    var row = new DataGridViewRow { Tag = field };
                    row.CreateCells(grid);
                    if (field.Choices.Count > 0)
                        row.Cells[1] = new DataGridViewComboBoxCell { FlatStyle = FlatStyle.Flat, DropDownWidth = 450,
                            DataSource = field.Choices.Prepend(field.Value).ToArray() };
                    string value = editor.Value(field.Offset);
                    row.SetValues(field.Name, value, field.Value, $"0x{field.Offset:X}");
                    row.Cells[1].ReadOnly = !field.Editable;
                    row.Cells[1].ToolTipText = string.Join(Environment.NewLine, field.Uses);
                    if (!field.Editable) row.Cells[1].Style.ForeColor = ThemeManager.Muted;
                    if (value != field.Value) row.Cells[1].Style.BackColor = ThemeManager.WarningBackground;
                    grid.Rows.Add(row);
                }
                loading = false;
                ShowInfo();
                Plot();
            }
            picker.Items.AddRange(sections.Select(section => section.Label).ToArray());
            picker.SelectedIndexChanged += (_, _) => Populate();
            grid.CurrentCellChanged += (_, _) => ShowInfo();
            grid.CurrentCellDirtyStateChanged += (_, _) =>
            {
                if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewComboBoxCell)
                    grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
                else if (grid.IsCurrentCellDirty) dirty();
            };
            grid.CellValueChanged += (_, e) =>
            {
                if (loading || e.ColumnIndex != 1 || e.RowIndex < 0 || grid.Rows[e.RowIndex].Tag is not WaWWeaponTableField field) return;
                var cell = grid.Rows[e.RowIndex].Cells[1];
                try { editor.Set(field.Offset, cell.Value?.ToString() ?? ""); }
                catch (InvalidDataException ex) { MessageBox.Show(page, ex.Message, "Weapon"); }
                loading = true;
                cell.Value = editor.Value(field.Offset);
                cell.Style.BackColor = editor.Value(field.Offset) == field.Value ? Color.Empty : ThemeManager.WarningBackground;
                loading = false;
                ShowInfo();
                Plot();
                changed();
            };
            reset.Click += (_, _) =>
            {
                if (grid.CurrentRow?.Tag is not WaWWeaponTableField field) return;
                grid.CancelEdit();
                grid.CurrentRow.Cells[1].Value = field.Value;
            };
            picker.SelectedIndex = 0;
        }
    }

    private sealed class AccuracyPlot : Control
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int Selected { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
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
            int index = 0;
            foreach (var point in Points)
            {
                var pt = new PointF(60 + (float)((point.X - left) * w / (right - left)),
                    24 + (float)((high - point.Y) * h / (high - low)));
                if (previous is { } last) g.DrawLine(pen, last, pt);
                g.FillEllipse(SystemBrushes.Highlight, pt.X - 4, pt.Y - 4, 8, 8);
                if (index++ == Selected) g.DrawEllipse(pen, pt.X - 7, pt.Y - 7, 14, 14);
                previous = pt;
            }
        }
    }
}
