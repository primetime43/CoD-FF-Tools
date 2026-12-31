using System.Drawing;
using System.Windows.Forms;
using Call_of_Duty_FastFile_Editor.Models;

namespace Call_of_Duty_FastFile_Editor.UI
{
    /// <summary>Read-only snapshot of parsed IW4 variant and definition fields.</summary>
    public sealed class WeaponDetailForm : Form
    {
        public WeaponDetailForm(WeaponAsset weapon)
        {
            Text = $"Weapon: {weapon.InternalName}";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(640, 600);
            MinimumSize = new Size(420, 320);

            var grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
                ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                BackgroundColor = SystemColors.Window,
            };

            var fieldCol = new DataGridViewTextBoxColumn
            {
                HeaderText = "Field",
                FillWeight = 50,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            var valueCol = new DataGridViewTextBoxColumn
            {
                HeaderText = "Value",
                FillWeight = 50,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            grid.Columns.Add(fieldCol);
            grid.Columns.Add(valueCol);

            var search = new TextBox { Dock = DockStyle.Top, PlaceholderText = "Filter by field, offset or section" };
            var bold = new Font(grid.Font, FontStyle.Bold);
            Disposed += (_, _) => bold.Dispose();
            foreach (var (label, value) in weapon.DetailFields)
            {
                if (string.IsNullOrEmpty(label))
                {
                    // Section header row: bold the value cell holding the section name.
                    int idx = grid.Rows.Add(string.Empty, value);
                    var row = grid.Rows[idx];
                    row.DefaultCellStyle.BackColor = ThemeManager.IsDark ? ThemeManager.InfoBackground : SystemColors.ControlLight;
                    row.DefaultCellStyle.Font = bold;
                }
                else
                {
                    grid.Rows.Add(label, string.IsNullOrEmpty(value) ? "—" : value);
                }
            }

            var header = new Label
            {
                Dock = DockStyle.Top,
                Height = 46,
                Padding = new Padding(10, 8, 10, 8),
                Text = $"{weapon.InternalName}" +
                       (string.IsNullOrEmpty(weapon.DisplayName) ? "" : $"   ({weapon.DisplayName})") +
                       $"\nStart offset: 0x{weapon.StartOffset:X}   —   read-only (IW4 structure)",
                Font = new Font(Font, FontStyle.Regular),
            };

            var closeButton = new Button
            {
                Text = "Close",
                Dock = DockStyle.Bottom,
                Height = 32,
                DialogResult = DialogResult.OK,
            };

            search.TextChanged += (_, _) =>
            {
                string filter = search.Text.Trim();
                grid.CurrentCell = null;
                DataGridViewRow? section = null;
                bool matchSection = false;
                foreach (DataGridViewRow row in grid.Rows)
                {
                    var (label, value) = weapon.DetailFields[row.Index];
                    if (label.Length == 0)
                    {
                        section = row;
                        row.Visible = matchSection = value.Contains(filter, StringComparison.OrdinalIgnoreCase);
                    }
                    else
                    {
                        row.Visible = matchSection || label.Contains(filter, StringComparison.OrdinalIgnoreCase);
                        if (row.Visible && section != null) section.Visible = true;
                    }
                }
            };
            Controls.Add(grid);
            Controls.Add(search);
            Controls.Add(header);
            Controls.Add(closeButton);
            AcceptButton = closeButton;
            CancelButton = closeButton;
        }
    }
}
