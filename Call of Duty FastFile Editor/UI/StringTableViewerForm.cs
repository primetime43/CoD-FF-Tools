using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using System;
using System.Drawing;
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
        private CheckBox wawHeaderOption;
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

            wawHeaderOption = new CheckBox
            {
                AutoSize = true,
                Visible = false,
                Margin = new Padding(9, 5, 9, 0)
            };
            buttonPanel.Controls.Add(closeButton);
            buttonPanel.Controls.Add(exportButton);
            buttonPanel.Controls.Add(wawHeaderOption);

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

            if (parsedCells == 0)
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
                ConfigureWaWHeaders(wawTable, unresolved);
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
                // Optionally remove the header row from data
                // dataGridView.Rows.RemoveAt(0);
            }
        }

        private void ConfigureWaWHeaders(WaWStringTable table, int unresolved)
        {
            string?[] rowZero = table.Cells.Take(table.ColumnCount).Select(cell => cell.Value).ToArray();
            bool isLeaderboardLookup = table.RowCount > 1 &&
                table.Name.Equals("mp/leaderboardlookup1.csv", StringComparison.OrdinalIgnoreCase) &&
                rowZero.SequenceEqual(new[] { "a1", "b2", "c3", "d4", "e5", "f6", "g7", "g8", "g9" });
            string[]? knownHeaders = isLeaderboardLookup
                ? ["Board ID", "Lookup key", "Selector 2", "Selector 3", "Selector 4",
                    "Stat label 1", "Stat label 2", "Stat label 3", "Stat label 4"]
                : null;

            wawHeaderOption.Text = isLeaderboardLookup ? "Show row 0" : "Use row 0 as headers";
            wawHeaderOption.Visible = table.RowCount > 1 && rowZero.Any(value => !string.IsNullOrWhiteSpace(value));
            wawHeaderOption.CheckedChanged += (_, _) => ApplyHeaders(resizeColumns: true);
            ApplyHeaders(resizeColumns: false);

            void ApplyHeaders(bool resizeColumns)
            {
                dataGridView.RowCount = 0;
                bool useSourceHeaders = !isLeaderboardLookup && wawHeaderOption.Checked;
                firstVisibleWaWRow = (isLeaderboardLookup && !wawHeaderOption.Checked) || useSourceHeaders ? 1 : 0;
                for (int col = 0; col < table.ColumnCount; col++)
                {
                    dataGridView.Columns[col].HeaderText = knownHeaders?[col] ??
                        (useSourceHeaders && !string.IsNullOrWhiteSpace(rowZero[col]) ? rowZero[col]! : $"Col {col}");
                }

                int visibleRows = table.RowCount - firstVisibleWaWRow;
                infoLabel.Text = $"{visibleRows:N0} rows × {table.ColumnCount:N0} columns  •  Offset 0x{table.HeaderOffset:X}";
                if (isLeaderboardLookup)
                    infoLabel.Text += "  •  Row 0 contains placeholder labels.";
                if (unresolved > 0)
                    infoLabel.Text += $"  •  {unresolved:N0} unresolved cells. Hover over Ref for the address.";

                dataGridView.RowCount = visibleRows;
                if (resizeColumns)
                    ResizeWaWColumns();
            }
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
                headers[col] = EscapeCsvField(dataGridView.Columns[col].HeaderText);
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
