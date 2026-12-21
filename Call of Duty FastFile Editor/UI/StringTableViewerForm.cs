using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using System;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace Call_of_Duty_FastFile_Editor.UI
{
    /// <summary>
    /// Form for viewing StringTable data in a grid format.
    /// Displays the CSV-like data with proper columns and rows.
    /// </summary>
    public class StringTableViewerForm : Form
    {
        private readonly StringTable _stringTable;
        private DataGridView dataGridView;
        private Label infoLabel;
        private Button exportButton;
        private Button closeButton;
        private CheckBox headerRowOption;
        private Button columnHeadersButton;
        private string[]? legacyCsvHeaders;
        private int firstVisibleWaWRow;

        public StringTableViewerForm(StringTable stringTable)
        {
            _stringTable = stringTable ?? throw new ArgumentNullException(nameof(stringTable));
            InitializeComponent();
            PopulateData();
        }

        private void InitializeComponent()
        {
            this.Text = $"StringTable Viewer - {_stringTable.TableName}";
            this.Size = _stringTable.WaWTable == null ? new Size(900, 600) : new Size(1080, 650);
            this.MinimumSize = new Size(600, 400);
            this.StartPosition = FormStartPosition.CenterParent;

            // Info label at top
            infoLabel = new Label
            {
                Dock = DockStyle.Top,
                Height = 40,
                Padding = new Padding(5),
                BackColor = Color.FromArgb(240, 240, 240)
            };

            // DataGridView for the table data
            dataGridView = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                ReadOnly = true,
                AutoSizeColumnsMode = _stringTable.WaWTable == null
                    ? DataGridViewAutoSizeColumnsMode.AllCells
                    : DataGridViewAutoSizeColumnsMode.None,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
                ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
                RowHeadersWidth = 50
            };

            // Button panel at bottom
            var buttonPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 40,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(5)
            };

            closeButton = new Button
            {
                Text = "Close",
                Width = 80
            };
            closeButton.Click += (s, e) => this.Close();

            exportButton = new Button
            {
                Text = "Export CSV",
                Width = 100,
                Margin = new Padding(5, 0, 0, 0)
            };
            exportButton.Click += ExportButton_Click;

            headerRowOption = new CheckBox
            {
                AutoSize = true,
                Visible = false,
                Margin = new Padding(9, 5, 9, 0)
            };
            columnHeadersButton = new Button { Text = "Column headers…", AutoSize = true, Enabled = false };
            buttonPanel.Controls.Add(closeButton);
            buttonPanel.Controls.Add(exportButton);
            buttonPanel.Controls.Add(columnHeadersButton);
            buttonPanel.Controls.Add(headerRowOption);

            this.Controls.Add(dataGridView);
            this.Controls.Add(infoLabel);
            this.Controls.Add(buttonPanel);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ResizeWaWColumns();
        }

        private void ResizeWaWColumns()
        {
            if (_stringTable.WaWTable == null || dataGridView.ColumnCount == 0)
                return;

            dataGridView.AutoResizeColumns(DataGridViewAutoSizeColumnsMode.DisplayedCells);
            foreach (DataGridViewColumn column in dataGridView.Columns)
                column.Width = Math.Clamp(column.Width, 55, 280);

            int columnWidths = dataGridView.Columns.GetColumnsWidth(DataGridViewElementStates.Visible);
            int spareWidth = dataGridView.ClientSize.Width - dataGridView.RowHeadersWidth -
                SystemInformation.VerticalScrollBarWidth - columnWidths;
            int extraPerColumn = Math.Clamp(spareWidth / dataGridView.ColumnCount, 0, 36);
            foreach (DataGridViewColumn column in dataGridView.Columns)
                column.Width = Math.Min(column.Width + extraPerColumn, 280);
        }

        private void PopulateData()
        {
            // Update info label
            int totalCells = _stringTable.RowCount * _stringTable.ColumnCount;
            int parsedCells = _stringTable.CellCount;
            infoLabel.Text = $"Table: {_stringTable.TableName}\n" +
                            $"Size: {_stringTable.RowCount} rows x {_stringTable.ColumnCount} columns = {totalCells} cells | " +
                            $"Parsed: {parsedCells} cells | " +
                            $"Offset: 0x{_stringTable.StartOfFileHeader:X}";

            // Clear existing data
            dataGridView.Columns.Clear();
            dataGridView.Rows.Clear();

            if (parsedCells == 0 || _stringTable.ColumnCount <= 0)
            {
                infoLabel.Text += " | No cell data available";
                return;
            }

            int columnCount = _stringTable.ColumnCount;
            int rowCount = _stringTable.RowCount;

            // Add columns (Column 0, Column 1, etc. or use first row as headers)
            for (int col = 0; col < columnCount; col++)
            {
                var column = new DataGridViewTextBoxColumn
                {
                    HeaderText = $"Col {col}",
                    Name = $"Column{col}",
                    SortMode = DataGridViewColumnSortMode.NotSortable
                };
                dataGridView.Columns.Add(column);
            }

            if (_stringTable.WaWTable is { } wawTable)
            {
                int unresolved = wawTable.Cells.Count(cell => cell.IsUnresolved);
                dataGridView.VirtualMode = true;
                dataGridView.BackgroundColor = SystemColors.Window;
                dataGridView.AlternatingRowsDefaultCellStyle.BackColor = SystemColors.Control;
                dataGridView.Columns[0].Frozen = true;
                WaWStringTableCell CellAt(int row, int col) =>
                    wawTable.Cells[(row + firstVisibleWaWRow) * columnCount + col];

                dataGridView.CellValueNeeded += (_, e) =>
                    e.Value = CellAt(e.RowIndex, e.ColumnIndex).DisplayText;
                dataGridView.CellFormatting += (_, e) =>
                {
                    if (!CellAt(e.RowIndex, e.ColumnIndex).IsUnresolved)
                        return;

                    e.Value = "Ref";
                    e.CellStyle.ForeColor = SystemColors.GrayText;
                    e.FormattingApplied = true;
                };
                dataGridView.CellToolTipTextNeeded += (_, e) =>
                {
                    if (e.RowIndex < 0 || e.ColumnIndex < 0)
                        return;

                    var cell = CellAt(e.RowIndex, e.ColumnIndex);
                    if (cell.IsUnresolved)
                        e.ToolTipText = $"Unresolved shared reference 0x{cell.Pointer:X8}";
                };
                dataGridView.RowPostPaint += DrawWaWRowNumber;
                ConfigureHeaders(wawTable.Cells.Take(columnCount).Select(cell => cell.Value).ToArray(), rowCount, unresolved);
                return;
            }

            var cells = _stringTable.Cells!;
            // Populate rows
            int cellIndex = 0;
            for (int row = 0; row < rowCount && cellIndex < cells.Count; row++)
            {
                var rowData = new string[columnCount];
                for (int col = 0; col < columnCount && cellIndex < cells.Count; col++)
                {
                    rowData[col] = cells[cellIndex].Text;
                    cellIndex++;
                }
                int rowIndex = dataGridView.Rows.Add(rowData);
                dataGridView.Rows[rowIndex].HeaderCell.Value = row.ToString();
            }

            // If we have more cells than expected, add them as additional rows
            if (cellIndex < cells.Count)
            {
                while (cellIndex < cells.Count)
                {
                    var rowData = new string[columnCount];
                    for (int col = 0; col < columnCount && cellIndex < cells.Count; col++)
                    {
                        rowData[col] = cells[cellIndex].Text;
                        cellIndex++;
                    }
                    dataGridView.Rows.Add(rowData);
                }
            }

            // Try to use first row as headers if it looks like a header row
            if (dataGridView.Rows.Count > 0 && LooksLikeHeaderRow(0))
            {
                for (int col = 0; col < columnCount && col < dataGridView.Columns.Count; col++)
                {
                    var cellValue = dataGridView.Rows[0].Cells[col].Value?.ToString();
                    if (!string.IsNullOrEmpty(cellValue))
                    {
                        dataGridView.Columns[col].HeaderText = cellValue;
                    }
                }
            }
            legacyCsvHeaders = dataGridView.Columns.Cast<DataGridViewColumn>().Select(column => column.HeaderText).ToArray();
            string?[] rowZero = dataGridView.Rows[0].Cells.Cast<DataGridViewCell>()
                .Select(cell => cell.Value as string).ToArray();
            ConfigureHeaders(rowZero, dataGridView.Rows.Count, unresolved: 0);
        }

        private void ConfigureHeaders(string?[] rowZero, int rowCount, int unresolved)
        {
            bool virtualRows = _stringTable.WaWTable != null;
            bool placeholderRow = rowCount > 1 && IsPlaceholderHeader(rowZero);

            headerRowOption.Text = placeholderRow ? "Show row 0" : "Use row 0 as headers";
            headerRowOption.Visible = rowCount > 1 && rowZero.Any(value => !string.IsNullOrWhiteSpace(value));
            headerRowOption.CheckedChanged += (_, _) => ApplyHeaders(resizeColumns: true);
            columnHeadersButton.Enabled = true;
            columnHeadersButton.Click += (_, _) =>
            {
                if (EditColumnHeaders())
                    ApplyHeaders(resizeColumns: true);
            };
            ApplyHeaders(resizeColumns: false);

            void ApplyHeaders(bool resizeColumns)
            {
                bool useSourceHeaders = !placeholderRow && headerRowOption.Checked;
                bool hideRowZero = (placeholderRow && !headerRowOption.Checked) || useSourceHeaders;
                if (virtualRows)
                {
                    dataGridView.RowCount = 0;
                    firstVisibleWaWRow = hideRowZero ? 1 : 0;
                }
                else if (dataGridView.Rows[0].Visible == hideRowZero)
                {
                    dataGridView.CurrentCell = null;
                    dataGridView.Rows[0].Visible = !hideRowZero;
                }

                for (int col = 0; col < dataGridView.ColumnCount; col++)
                {
                    string? sourceHeader = useSourceHeaders && !string.IsNullOrWhiteSpace(rowZero[col])
                        ? rowZero[col]
                        : placeholderRow ? null : legacyCsvHeaders?[col];
                    dataGridView.Columns[col].HeaderText = _stringTable.ViewerHeaders?[col] ?? sourceHeader ?? $"Col {col}";
                }

                int visibleRows = rowCount - (hideRowZero ? 1 : 0);
                infoLabel.Text = $"{visibleRows:N0} rows × {dataGridView.ColumnCount:N0} columns  •  Offset 0x{_stringTable.StartOfFileHeader:X}";
                if (placeholderRow)
                    infoLabel.Text += "  •  Row 0 contains placeholder labels.";
                if (unresolved > 0)
                    infoLabel.Text += $"  •  {unresolved:N0} unresolved cells. Hover over Ref for the address.";

                if (virtualRows)
                    dataGridView.RowCount = visibleRows;
                if (resizeColumns && virtualRows)
                    ResizeWaWColumns();
            }
        }

        private static bool IsPlaceholderHeader(string?[] cells)
        {
            if (cells.Length < 3)
                return false;

            int firstNumber = 0;
            for (int col = 0; col < cells.Length; col++)
            {
                string? cell = cells[col];
                if (cell == null || cell.Length < 2 || !char.IsAsciiLetter(cell[0]) ||
                    !int.TryParse(cell.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                    return false;

                if (col == 0)
                {
                    if (number is not (0 or 1))
                        return false;
                    firstNumber = number;
                }
                if (number != firstNumber + col)
                    return false;
            }
            return true;
        }

        private bool EditColumnHeaders()
        {
            using var dialog = new Form
            {
                Text = "Column headers",
                Size = new Size(460, 450),
                MinimumSize = new Size(360, 260),
                StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = false
            };
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                BackgroundColor = SystemColors.Window
            };
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "Column", Width = 85, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "Display name", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            for (int i = 0; i < dataGridView.ColumnCount; i++)
                grid.Rows.Add(i.ToString(CultureInfo.InvariantCulture), _stringTable.ViewerHeaders?[i]);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            var apply = new Button { Text = "Apply", DialogResult = DialogResult.OK };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(apply);
            dialog.Controls.Add(grid);
            dialog.Controls.Add(buttons);
            dialog.AcceptButton = apply;
            dialog.CancelButton = cancel;

            if (dialog.ShowDialog(this) != DialogResult.OK)
                return false;

            grid.EndEdit();
            _stringTable.ViewerHeaders = grid.Rows.Cast<DataGridViewRow>()
                .Select(row => row.Cells[1].Value?.ToString()?.Trim())
                .Select(value => string.IsNullOrEmpty(value) ? null : value).ToArray();
            return true;
        }

        private void DrawWaWRowNumber(object? sender, DataGridViewRowPostPaintEventArgs e)
        {
            var bounds = new Rectangle(e.RowBounds.Left + 17, e.RowBounds.Top,
                dataGridView.RowHeadersWidth - 21, e.RowBounds.Height);
            TextRenderer.DrawText(e.Graphics, (e.RowIndex + firstVisibleWaWRow).ToString(), dataGridView.Font, bounds,
                SystemColors.ControlText, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }

        /// <summary>
        /// Checks if the first row looks like a header row (non-numeric, short strings).
        /// </summary>
        private bool LooksLikeHeaderRow(int rowIndex)
        {
            if (rowIndex >= dataGridView.Rows.Count) return false;

            var row = dataGridView.Rows[rowIndex];
            int nonNumericCount = 0;

            for (int col = 0; col < row.Cells.Count; col++)
            {
                var value = row.Cells[col].Value?.ToString() ?? "";
                // Header cells are typically short and non-numeric
                if (!string.IsNullOrEmpty(value) && value.Length < 50 && !double.TryParse(value, out _))
                {
                    nonNumericCount++;
                }
            }

            // If most cells are non-numeric short strings, it's likely a header
            return nonNumericCount > row.Cells.Count / 2;
        }

        private void ExportButton_Click(object? sender, EventArgs e)
        {
            using var saveDialog = new SaveFileDialog
            {
                Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                DefaultExt = "csv",
                FileName = System.IO.Path.GetFileNameWithoutExtension(_stringTable.TableName) + "_export.csv"
            };

            if (saveDialog.ShowDialog() == DialogResult.OK)
            {
                try
                {
                    ExportToCsv(saveDialog.FileName);
                    MessageBox.Show($"Exported to {saveDialog.FileName}", "Export Successful",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Export failed: {ex.Message}", "Export Error",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void ExportToCsv(string filePath)
        {
            if (_stringTable.WaWTable is { } wawTable)
            {
                using var writer = new StreamWriter(filePath);
                wawTable.WriteCsv(writer);
                return;
            }

            var sb = new StringBuilder();

            // Export headers
            var headers = new string[dataGridView.Columns.Count];
            for (int col = 0; col < dataGridView.Columns.Count; col++)
            {
                headers[col] = EscapeCsvField(legacyCsvHeaders?[col] ?? dataGridView.Columns[col].HeaderText);
            }
            sb.AppendLine(string.Join(",", headers));

            // Export data rows
            foreach (DataGridViewRow row in dataGridView.Rows)
            {
                var cells = new string[dataGridView.Columns.Count];
                for (int col = 0; col < dataGridView.Columns.Count; col++)
                {
                    cells[col] = EscapeCsvField(row.Cells[col].Value?.ToString() ?? "");
                }
                sb.AppendLine(string.Join(",", cells));
            }

            System.IO.File.WriteAllText(filePath, sb.ToString());
        }

        private string EscapeCsvField(string field)
        {
            if (field.Contains(",") || field.Contains("\"") || field.Contains("\n") || field.Contains("\r"))
            {
                return "\"" + field.Replace("\"", "\"\"") + "\"";
            }
            return field;
        }
    }
}
