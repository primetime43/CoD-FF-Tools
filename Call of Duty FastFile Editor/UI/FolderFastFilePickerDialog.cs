using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI
{
    /// <summary>
    /// Dialog that displays FastFiles found in a folder and allows the user to select one to open.
    /// </summary>
    public class FolderFastFilePickerDialog : Form
    {
        private readonly ListView _fileListView = new()
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
            HideSelection = false, AccessibleName = "FastFiles"
        };
        private readonly Button _openButton = new() { Text = "Open", Enabled = false };
        private readonly TextBox _folderPathTextBox = new()
        {
            Dock = DockStyle.Fill, AccessibleName = "Folder path", PlaceholderText = "Enter a folder path or drop a folder here"
        };
        private readonly CheckBox _includeSubfoldersCheckBox = new() { Text = "Include subfolders", AutoSize = true };
        private readonly Label _statusLabel = new() { AutoSize = true, ForeColor = SystemColors.GrayText };

        /// <summary>
        /// Gets the selected file path.
        /// </summary>
        public string SelectedFilePath { get; private set; } = string.Empty;

        /// <summary>
        /// Gets or sets the last used folder path.
        /// </summary>
        public static string LastFolderPath { get; set; } = string.Empty;

        public FolderFastFilePickerDialog()
        {
            InitializeComponents();

            // Load last used folder if available
            if (!string.IsNullOrEmpty(LastFolderPath) && Directory.Exists(LastFolderPath))
            {
                _folderPathTextBox.Text = LastFolderPath;
                ScanFolder(LastFolderPath, _includeSubfoldersCheckBox.Checked);
            }
        }

        private void InitializeComponents()
        {
            Text = "Open FastFile from folder";
            ClientSize = LogicalToDeviceUnits(new Size(810, 510));
            MinimumSize = LogicalToDeviceUnits(new Size(595, 365));
            Padding = new Padding(18);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = ShowInTaskbar = false;
            AllowDrop = true;
            DragEnter += Form_DragEnter;
            DragDrop += Form_DragDrop;

            var top = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, RowCount = 2, AutoSize = true };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _folderPathTextBox.Margin = new Padding(0, 5, 10, 0);
            _folderPathTextBox.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                if (Directory.Exists(_folderPathTextBox.Text))
                    ScanFolder(_folderPathTextBox.Text, _includeSubfoldersCheckBox.Checked);
                else _statusLabel.Text = "Enter an existing folder path.";
            };
            var browse = new Button
            {
                Text = "Browse…", AutoSize = true, MinimumSize = LogicalToDeviceUnits(new Size(94, 30)), Margin = Padding.Empty
            };
            browse.Click += BrowseButton_Click;
            _includeSubfoldersCheckBox.CheckedChanged += (_, _) =>
            {
                if (Directory.Exists(_folderPathTextBox.Text))
                    ScanFolder(_folderPathTextBox.Text, _includeSubfoldersCheckBox.Checked);
            };
            var options = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 7, 0, 10) };
            _statusLabel.Text = "Select a folder or drop one here.";
            _statusLabel.Anchor = AnchorStyles.Left;
            _statusLabel.Margin = new Padding(16, 0, 0, 0);
            options.Controls.AddRange([_includeSubfoldersCheckBox, _statusLabel]);
            top.Controls.Add(_folderPathTextBox, 0, 0);
            top.Controls.Add(browse, 1, 0);
            top.Controls.Add(options, 0, 1);
            top.SetColumnSpan(options, 2);

            _fileListView.Columns.Add("File name", 220);
            _fileListView.Columns.Add("Size", LogicalToDeviceUnits(98));
            _fileListView.Columns.Add("Game", LogicalToDeviceUnits(103));
            _fileListView.Columns.Add("Platform", LogicalToDeviceUnits(96));
            _fileListView.Columns.Add("Relative folder", 200);
            _fileListView.Resize += (_, _) =>
            {
                var columns = _fileListView.Columns;
                int available = _fileListView.ClientSize.Width - columns[1].Width - columns[2].Width - columns[3].Width
                    - SystemInformation.VerticalScrollBarWidth - 2;
                columns[0].Width = Math.Max(LogicalToDeviceUnits(175), available * 54 / 100);
                columns[4].Width = Math.Max(LogicalToDeviceUnits(110), available - columns[0].Width);
            };
            _fileListView.DoubleClick += FileListView_DoubleClick;
            _fileListView.SelectedIndexChanged += FileListView_SelectedIndexChanged;
            _openButton.Click += OpenButton_Click;
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            Controls.AddRange([_fileListView, EditorStyle.Actions(_openButton, cancel), top]);
            AcceptButton = _openButton;
            CancelButton = cancel;
            ActiveControl = _folderPathTextBox;
        }

        private void Form_DragEnter(object? sender, DragEventArgs e)
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths?.Length == 1 && Directory.Exists(paths[0]))
                {
                    e.Effect = DragDropEffects.Copy;
                    return;
                }
            }
            e.Effect = DragDropEffects.None;
        }

        private void Form_DragDrop(object? sender, DragEventArgs e)
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            {
                string path = paths[0];
                if (Directory.Exists(path))
                {
                    _folderPathTextBox.Text = path;
                    ScanFolder(path, _includeSubfoldersCheckBox.Checked);
                }
            }
        }

        private void BrowseButton_Click(object? sender, EventArgs e)
        {
            using var folderDialog = new FolderBrowserDialog
            {
                Description = "Select a folder containing FastFiles (.ff)",
                ShowNewFolderButton = false,
                UseDescriptionForTitle = true
            };

            if (!string.IsNullOrEmpty(_folderPathTextBox.Text) && Directory.Exists(_folderPathTextBox.Text))
            {
                folderDialog.InitialDirectory = _folderPathTextBox.Text;
            }

            if (folderDialog.ShowDialog(this) == DialogResult.OK)
            {
                _folderPathTextBox.Text = folderDialog.SelectedPath;
                ScanFolder(folderDialog.SelectedPath, _includeSubfoldersCheckBox.Checked);
            }
        }

        private void ScanFolder(string folderPath, bool includeSubfolders)
        {
            _fileListView.Items.Clear();
            _openButton.Enabled = false;

            try
            {
                var searchOption = includeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                var files = Directory.GetFiles(folderPath, "*.ff", searchOption);

                var fileInfos = new List<(FileInfo info, string game, string platform)>();

                foreach (var file in files)
                {
                    var fileInfo = new FileInfo(file);
                    var (game, platform) = DetectGameAndPlatform(file);
                    fileInfos.Add((fileInfo, game, platform));
                }

                // Sort by name
                fileInfos = fileInfos.OrderBy(f => f.info.Name).ToList();

                foreach (var (info, game, platform) in fileInfos)
                {
                    var item = new ListViewItem(info.Name);
                    item.SubItems.Add(FastFileInfo.FormatFileSize(info.Length));
                    item.SubItems.Add(game);
                    item.SubItems.Add(platform);
                    item.SubItems.Add(GetRelativePath(folderPath, info.DirectoryName ?? ""));
                    item.Tag = info.FullName;

                    // Color code by game
                    item.ForeColor = game switch
                    {
                        "WaW" => Color.DarkGreen,
                        "CoD4" => Color.DarkBlue,
                        "MW2" => Color.DarkRed,
                        _ => Color.Gray
                    };

                    _fileListView.Items.Add(item);
                }

                _statusLabel.Text = files.Length == 1 ? "1 FastFile" : $"{files.Length:N0} FastFiles";
                LastFolderPath = folderPath;
            }
            catch (Exception ex)
            {
                _statusLabel.Text = $"Error: {ex.Message}";
            }
        }

        private (string game, string platform) DetectGameAndPlatform(string filePath)
        {
            try
            {
                var info = FastFileInfo.FromFile(filePath);
                return (info.GameName, info.Platform);
            }
            catch
            {
                return ("?", "?");
            }
        }

        private string GetRelativePath(string basePath, string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || fullPath.Equals(basePath, StringComparison.OrdinalIgnoreCase))
                return ".";

            if (fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
            {
                var relative = fullPath.Substring(basePath.Length).TrimStart(Path.DirectorySeparatorChar);
                return string.IsNullOrEmpty(relative) ? "." : relative;
            }

            return fullPath;
        }

        private void FileListView_DoubleClick(object? sender, EventArgs e)
        {
            if (_fileListView.SelectedItems.Count > 0)
            {
                OpenButton_Click(sender, e);
            }
        }

        private void FileListView_SelectedIndexChanged(object? sender, EventArgs e)
        {
            _openButton.Enabled = _fileListView.SelectedItems.Count > 0;
        }

        private void OpenButton_Click(object? sender, EventArgs e)
        {
            if (_fileListView.SelectedItems.Count > 0)
            {
                SelectedFilePath = _fileListView.SelectedItems[0].Tag as string ?? string.Empty;
                this.DialogResult = DialogResult.OK;
                this.Close();
            }
        }
    }
}
