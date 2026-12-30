using FastFileLib;

namespace FastFileConverterGUI;

public partial class Form1 : Form
{
    private TextBox _inputPathTextBox = null!;
    private TextBox _outputPathTextBox = null!;
    private TextBox _zoneNameTextBox = null!;
    private ComboBox _targetPlatformCombo = null!;
    private Button _browseInputButton = null!;
    private Button _browseOutputButton = null!;
    private Button _convertButton = null!;
    private Button _analyzeButton = null!;
    private RichTextBox _logTextBox = null!;
    private ProgressBar _progressBar = null!;
    private GroupBox _sourceInfoGroup = null!;
    private Label _sourceGameLabel = null!;
    private Label _sourcePlatformLabel = null!;
    private Label _sourceSignedLabel = null!;
    private Label _sourceSizeLabel = null!;

    private FastFileAnalysis? _currentAnalysis;

    public Form1()
    {
        InitializeComponent();
        SetupUI();
    }

    private void SetupUI()
    {
        this.Text = "FastFile Platform Converter v4.0.0";
        this.Size = new Size(780, 710);
        this.MinimumSize = new Size(640, 610);
        this.StartPosition = FormStartPosition.CenterScreen;

        var mainPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(10),
            RowCount = 7,
            ColumnCount = 1
        };
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Input
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Source info
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Target base
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Zone name
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Output
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Buttons
        mainPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // Log

        // Input section
        var inputGroup = new GroupBox
        {
            Text = "Input FastFile",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(10)
        };

        var inputPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            AutoSize = true
        };
        inputPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inputPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inputPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _inputPathTextBox = new TextBox { Dock = DockStyle.Fill, ReadOnly = true };
        _browseInputButton = new Button { Text = "Browse...", Width = 80 };
        _analyzeButton = new Button { Text = "Analyze", Width = 80, Enabled = false };

        _browseInputButton.Click += BrowseInputButton_Click;
        _analyzeButton.Click += AnalyzeButton_Click;

        inputPanel.Controls.Add(_inputPathTextBox, 0, 0);
        inputPanel.Controls.Add(_browseInputButton, 1, 0);
        inputPanel.Controls.Add(_analyzeButton, 2, 0);
        inputGroup.Controls.Add(inputPanel);

        // Source info section
        _sourceInfoGroup = new GroupBox
        {
            Text = "Source File Information",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(10),
            Visible = false
        };

        var infoPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 2,
            AutoSize = true
        };
        infoPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        infoPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        infoPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        infoPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        _sourceGameLabel = new Label { Text = "Game: -", AutoSize = true };
        _sourcePlatformLabel = new Label { Text = "Platform: -", AutoSize = true };
        _sourceSignedLabel = new Label { Text = "Signed: -", AutoSize = true };
        _sourceSizeLabel = new Label { Text = "Size: -", AutoSize = true };

        infoPanel.Controls.Add(_sourceGameLabel, 0, 0);
        infoPanel.Controls.Add(_sourcePlatformLabel, 1, 0);
        infoPanel.Controls.Add(_sourceSignedLabel, 2, 0);
        infoPanel.Controls.Add(_sourceSizeLabel, 3, 0);
        _sourceInfoGroup.Controls.Add(infoPanel);

        // Zone name section
        var zoneNameGroup = new GroupBox
        {
            Text = "Zone Name (must match what the game expects)",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(10)
        };

        var zoneNamePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            AutoSize = true
        };
        zoneNamePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _zoneNameTextBox = new TextBox { Dock = DockStyle.Fill };
        var zoneNameNote = new Label
        {
            Text = "Leave blank to use the WaW zone footer or filename. To override, enter a name such as patch_mp.",
            AutoSize = true,
            ForeColor = Color.Gray,
            Font = new Font(this.Font.FontFamily, 8)
        };

        zoneNamePanel.Controls.Add(_zoneNameTextBox, 0, 0);
        zoneNamePanel.Controls.Add(zoneNameNote, 0, 1);
        zoneNameGroup.Controls.Add(zoneNamePanel);

        // Output section
        var outputGroup = new GroupBox
        {
            Text = "Output",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(10)
        };

        var outputPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            AutoSize = true
        };
        outputPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        outputPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        outputPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        outputPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _outputPathTextBox = new TextBox { Dock = DockStyle.Fill, ReadOnly = true };
        _browseOutputButton = new Button { Text = "Browse...", Width = 80 };

        var platformLabel = new Label { Text = "Target:", AutoSize = true, TextAlign = ContentAlignment.MiddleRight };
        _targetPlatformCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 100
        };
        _targetPlatformCombo.Items.AddRange(new object[] { "PS3", "Xbox 360", "PC", "Wii" });
        _targetPlatformCombo.SelectedIndex = 0;
        _targetPlatformCombo.SelectedIndexChanged += TargetPlatformCombo_SelectedIndexChanged;

        _browseOutputButton.Click += BrowseOutputButton_Click;

        outputPanel.Controls.Add(_outputPathTextBox, 0, 0);
        outputPanel.Controls.Add(_browseOutputButton, 1, 0);
        outputPanel.Controls.Add(platformLabel, 2, 0);
        outputPanel.Controls.Add(_targetPlatformCombo, 3, 0);
        outputGroup.Controls.Add(outputPanel);

        // Convert button and progress
        var buttonPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight
        };

        _convertButton = new Button
        {
            Text = "Convert",
            Width = 120,
            Height = 35,
            Enabled = false
        };
        _convertButton.Click += ConvertButton_Click;

        _progressBar = new ProgressBar
        {
            Width = 200,
            Height = 25,
            Style = ProgressBarStyle.Marquee,
            MarqueeAnimationSpeed = 30,
            Visible = false
        };

        var viewLogsButton = new Button
        {
            Text = "View Logs...",
            Width = 100,
            Height = 35
        };
        viewLogsButton.Click += (_, _) => new FastFileLib.WinForms.LogViewerForm().Show(this);

        buttonPanel.Controls.Add(_convertButton);
        buttonPanel.Controls.Add(viewLogsButton);
        buttonPanel.Controls.Add(_progressBar);

        // Log section
        var logGroup = new GroupBox
        {
            Text = "Log",
            Dock = DockStyle.Fill,
            Padding = new Padding(10)
        };

        _logTextBox = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BackColor = Color.FromArgb(30, 30, 30),
            ForeColor = Color.White,
            Font = new Font("Consolas", 9)
        };
        logGroup.Controls.Add(_logTextBox);

        // Add all to main panel
        mainPanel.Controls.Add(inputGroup, 0, 0);
        mainPanel.Controls.Add(_sourceInfoGroup, 0, 1);
        mainPanel.Controls.Add(CreateBasePanel(), 0, 2);
        mainPanel.Controls.Add(zoneNameGroup, 0, 3);
        mainPanel.Controls.Add(outputGroup, 0, 4);
        mainPanel.Controls.Add(buttonPanel, 0, 5);
        mainPanel.Controls.Add(logGroup, 0, 6);
        _basePath.TextChanged += (_, _) =>
        {
            zoneNameGroup.Visible = _basePath.TextLength == 0;
            _convertButton.Text = _basePath.TextLength == 0 ? "Convert" : "Review imports…";
        };

        this.Controls.Add(mainPanel);

        // Enable drag and drop
        this.AllowDrop = true;
        this.DragEnter += Form1_DragEnter;
        this.DragDrop += Form1_DragDrop;

        Log("FastFile Platform Converter ready.");
        Log("World at War and CoD4 · PS3, Xbox 360, PC and Wii");
        Log("Modern Warfare 2 · PS3, Xbox 360 and PC");
        Log("");
        Log("WaW patches carry raw files, localized text and resolved string tables.");
        Log("Choose a target base to keep native assets, or leave it blank to build a portable patch.");
        Log("Scripts are copied unchanged. Platform-specific calls may need editing.");
        Log("");
        Log("Drag and drop a .ff file or click Browse to begin.");
    }

    private void UpdateConvertButtonState()
    {
        bool hasInput = !string.IsNullOrEmpty(_inputPathTextBox.Text);
        bool hasOutput = !string.IsNullOrEmpty(_outputPathTextBox.Text);
        bool hasAnalysis = _currentAnalysis?.IsValid == true;

        bool supported = _targetPlatformCombo.SelectedItem as string != "Wii" || _currentAnalysis?.CanConvertToWii == true;
        _convertButton.Enabled = hasInput && hasOutput && hasAnalysis && supported;
    }

    private void Form1_DragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files?.Length == 1 && files[0].EndsWith(".ff", StringComparison.OrdinalIgnoreCase))
            {
                e.Effect = DragDropEffects.Copy;
                return;
            }
        }
        e.Effect = DragDropEffects.None;
    }

    private void Form1_DragDrop(object? sender, DragEventArgs e)
    {
        var files = (string[]?)e.Data?.GetData(DataFormats.FileDrop);
        if (files?.Length == 1)
        {
            LoadFile(files[0]);
        }
    }

    private void BrowseInputButton_Click(object? sender, EventArgs e)
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Select FastFile",
            Filter = "FastFiles (*.ff;*.ffm)|*.ff;*.ffm|All Files (*.*)|*.*",
            FilterIndex = 1
        };

        if (dialog.ShowDialog() == DialogResult.OK)
        {
            LoadFile(dialog.FileName);
        }
    }

    private void LoadFile(string path)
    {
        _referencePaths.Clear();
        _basePath.Clear();
        _baseGroup.Visible = false;
        _inputPathTextBox.Text = path;
        _analyzeButton.Enabled = true;

        // Set default output path before analysis so UpdateConvertButtonState has it
        string dir = Path.GetDirectoryName(path) ?? "";
        string name = Path.GetFileNameWithoutExtension(path);
        string targetPlatform = _targetPlatformCombo.SelectedItem?.ToString()?.Replace(" ", "") ?? "PS3";
        _outputPathTextBox.Text = Path.Combine(dir, $"{name}_converted_{targetPlatform}.ff");

        // Auto-detect zone name from filename
        _zoneNameTextBox.Clear();
        _zoneNameTextBox.PlaceholderText = $"Automatic · filename suggests {FastFileInfo.GetZoneNameFromPath(path)}";

        // Auto-analyze (calls UpdateConvertButtonState which needs output path)
        AnalyzeFile(path);
    }

    private void AnalyzeButton_Click(object? sender, EventArgs e)
    {
        if (!string.IsNullOrEmpty(_inputPathTextBox.Text))
        {
            AnalyzeFile(_inputPathTextBox.Text);
        }
    }

    private void AnalyzeFile(string path)
    {
        Log("");
        Log($"Analyzing: {Path.GetFileName(path)}");

        try
        {
            _currentAnalysis = FastFileConverter.Analyze(path);

            if (_currentAnalysis.IsValid)
            {
                _sourceGameLabel.Text = $"Game: {_currentAnalysis.GameName}";
                _sourcePlatformLabel.Text = $"Platform: {_currentAnalysis.DetectedPlatform}";
                _sourceSignedLabel.Text = $"Signed: {(_currentAnalysis.IsSigned ? "Yes" : "No")}";
                _sourceSizeLabel.Text = $"Size: {FastFileInfo.FormatFileSize(_currentAnalysis.FileSize)}";
                _sourceInfoGroup.Visible = true;
                _baseGroup.Visible = _currentAnalysis.GameVersion == GameVersion.WaW;

                Log($"  Game: {_currentAnalysis.GameName}");
                Log($"  Platform: {_currentAnalysis.DetectedPlatform}");
                Log($"  Signed: {(_currentAnalysis.IsSigned ? "Yes (Xbox 360 MP)" : "No")}");
                Log($"  Size: {FastFileInfo.FormatFileSize(_currentAnalysis.FileSize)}");

                foreach (var note in _currentAnalysis.Notes)
                {
                    LogWarning($"  Note: {note}");
                }

                UpdateConvertButtonState();
                LogSuccess("  Header recognized. Conversion checks the asset data.");
            }
            else
            {
                _sourceInfoGroup.Visible = false;
                _convertButton.Enabled = false;

                LogError("  File analysis failed:");
                foreach (var note in _currentAnalysis.Notes)
                {
                    LogError($"    {note}");
                }
            }
        }
        catch (Exception ex)
        {
            LogError($"  Error analyzing file: {ex.Message}");
            _convertButton.Enabled = false;
        }
    }

    private void TargetPlatformCombo_SelectedIndexChanged(object? sender, EventArgs e)
    {
        // Update output filename when target platform changes
        if (!string.IsNullOrEmpty(_inputPathTextBox.Text))
        {
            string dir = Path.GetDirectoryName(_inputPathTextBox.Text) ?? "";
            string name = Path.GetFileNameWithoutExtension(_inputPathTextBox.Text);
            string targetPlatform = _targetPlatformCombo.SelectedItem?.ToString()?.Replace(" ", "") ?? "PS3";
            _outputPathTextBox.Text = Path.Combine(dir, $"{name}_converted_{targetPlatform}.ff");
            UpdateConvertButtonState();
            if (_currentAnalysis?.CanConvertToWii == false && targetPlatform == "Wii")
                LogWarning("Wii output is available for WaW and CoD4.");
        }
    }

    private void BrowseOutputButton_Click(object? sender, EventArgs e)
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Save Converted FastFile",
            Filter = "FastFiles (*.ff;*.ffm)|*.ff;*.ffm|All Files (*.*)|*.*",
            FilterIndex = 1,
            FileName = Path.GetFileName(_outputPathTextBox.Text)
        };

        if (!string.IsNullOrEmpty(_outputPathTextBox.Text))
        {
            dialog.InitialDirectory = Path.GetDirectoryName(_outputPathTextBox.Text);
        }

        if (dialog.ShowDialog() == DialogResult.OK)
        {
            _outputPathTextBox.Text = dialog.FileName;
        }
    }

    private async void ConvertButton_Click(object? sender, EventArgs e)
    {
        if (string.IsNullOrEmpty(_inputPathTextBox.Text) ||
            string.IsNullOrEmpty(_outputPathTextBox.Text))
        {
            MessageBox.Show("Please select input and output files.", "Missing Information",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (_inputPathTextBox.Text.Equals(_outputPathTextBox.Text, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Input and output files cannot be the same.", "Invalid Output",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string targetPlatformStr = _targetPlatformCombo.SelectedItem?.ToString() ?? "PS3";
        Platform targetPlatform = targetPlatformStr switch
        {
            "Xbox 360" => Platform.Xbox360,
            "PC" => Platform.PC,
            "Wii" => Platform.Wii,
            _ => Platform.PS3
        };

        string input = _inputPathTextBox.Text;
        string output = _outputPathTextBox.Text;
        string zoneName = _zoneNameTextBox.Text.Trim();
        string basePath = _basePath.Text;
        bool useBase = _currentAnalysis?.GameVersion == GameVersion.WaW && basePath.Length > 0;
        if (File.Exists(output) && MessageBox.Show(this, $"Replace {output}?", "Confirm replacement",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        SetUIEnabled(false);
        _progressBar.Visible = true;

        Log("");
        Log($"Converting to {targetPlatformStr}...");
        Log($"  Source: {Path.GetFileName(_inputPathTextBox.Text)}");

        try
        {
            ConversionResult result;
            var references = _referenceFiles;
            foreach (var reference in references) Log($"  Read-only reference · {reference}");

            if (useBase)
            {
                Log($"Reading target base {basePath}…");
                result = await Task.Run(() => FastFileConverter.ConvertWithBase(input, basePath, output, targetPlatform,
                    preview => (bool)Invoke(() => ReviewImports(preview)), references));
            }
            else if (_currentAnalysis?.GameVersion == GameVersion.WaW)
            {
                Log("Building a portable WaW patch and checking each converted asset…");
                result = await Task.Run(() => FastFileConverter.ConvertPatch(input, output, targetPlatform, zoneName,
                    preview => (bool)Invoke(() => ReviewPatch(preview)), references));
            }
            else if (targetPlatform != Platform.Xbox360 || _currentAnalysis?.DetectedPlatform is "PC" or "Wii")
            {
                Log("Rebuilding raw files and localization only.");
                result = await Task.Run(() => FastFileConverter.ConvertUsingBaseZone(input, "", output, zoneName, targetPlatform));
            }
            else
            {
                Log("Patching the zone header and asset IDs.");
                result = await Task.Run(() => FastFileConverter.Convert(input, output, targetPlatform));
            }

            if (result.Cancelled)
            {
                LogWarning(result.Message);
                return;
            }
            if (result.Success)
            {
                bool partial = !useBase && result.SkippedFiles.Count > 0;
                string title = useBase ? "Converted copy created" :
                    partial ? "Partial patch created" : "Conversion complete";
                if (useBase)
                {
                    LogSuccess(result.Message);
                    _logTextBox.AppendText(string.Join(Environment.NewLine, result.ReplacedFiles) + Environment.NewLine);
                    Log("Excluded source items");
                    _logTextBox.AppendText(string.Join(Environment.NewLine, result.SkippedFiles) + Environment.NewLine);
                }
                if (partial) LogWarning(title);
                else LogSuccess(title);
                Log($"  Source: {result.SourcePlatform}");
                Log($"  Target: {result.TargetPlatform}");
                Log($"  Game: {result.GameVersion}");
                Log($"  Blocks processed: {result.BlocksProcessed}");
                Log($"  Original size: {FastFileInfo.FormatFileSize(result.OriginalSize)}");
                Log($"  Converted size: {FastFileInfo.FormatFileSize(result.ConvertedSize)}");

                if (result.ReplacedFiles.Count > 0) LogSuccess(Included(result));
                if (result.CompatibilityReport.Functions.Count > 0)
                    Log($"Function evidence · {result.CompatibilityReport.Functions.Count:N0} entries");
                if (result.Compatibility.Count > 0)
                {
                    LogWarning($"Compatibility · {result.Compatibility.Count:N0} findings");
                    _logTextBox.AppendText(string.Join(Environment.NewLine, result.Compatibility) + Environment.NewLine);
                }

                foreach (var warning in result.Warnings)
                {
                    Log($"  {warning}");
                }

                Log($"  Output: {output}");

                string? boot = null;
                bool review = false;
                string? baseline = useBase ? basePath : null;
                if (result.GameVersion == GameVersion.WaW && targetPlatform is Platform.PS3 or Platform.Xbox360)
                {
                    Log("Checking the saved patch for startup issues…");
                    try
                    {
                        var check = await Task.Run(() => WaWBootDiagnostics.Validate(output, original: baseline, target: targetPlatform));
                        boot = check.Boot!.Brief();
                        review = check.Status == WaWValidationStatus.Failed ||
                            check.Boot.Findings.FirstOrDefault()?.Evidence == WaWBootEvidence.LikelyCause;
                    }
                    catch (Exception ex)
                    {
                        boot = $"Output saved. Boot check unavailable. {ex.Message}";
                    }
                    if (review) LogWarning(boot);
                    else Log(boot);
                }

                var answer = MessageBox.Show(
                    $"{title}\n\n" +
                    $"Source: {result.SourcePlatform}\n" +
                    $"Target: {result.TargetPlatform}\n" +
                    (result.ReplacedFiles.Count > 0 ? Included(result) + "\n" : "") +
                    (partial ? $"{result.SkippedFiles.Count} records omitted. See the conversion log.\n" : "") +
                    (useBase ? $"{result.SkippedFiles.Count} source items excluded. See the conversion log.\n" : "") +
                    (result.GameVersion == GameVersion.WaW ? "Unsigned output. In-game loading is untested.\n" : "") +
                    $"Size: {FastFileInfo.FormatFileSize(result.OriginalSize)} -> {FastFileInfo.FormatFileSize(result.ConvertedSize)}" +
                    (boot == null ? "" : $"\n\n{boot}\n\nOpen boot diagnostics?"),
                    title,
                    boot == null ? MessageBoxButtons.OK : MessageBoxButtons.YesNo,
                    partial || review ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                if (answer == DialogResult.Yes)
                {
                    using var diagnostics = new FastFileLib.WinForms.FastFileValidationForm(output, baseline, targetPlatform);
                    diagnostics.Shown += (_, _) => diagnostics.AcceptButton?.PerformClick();
                    diagnostics.ShowDialog(this);
                }
            }
            else
            {
                LogError($"Conversion failed: {result.Message}");
                MessageBox.Show(result.Message, "Conversion Failed",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        catch (Exception ex)
        {
            LogError($"Error: {ex.Message}");
            MessageBox.Show($"Conversion error: {ex.Message}", "Error",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _progressBar.Visible = false;
            SetUIEnabled(true);
        }
    }

    private static string Included(ConversionResult result) =>
        $"{result.RawFileCount:N0} raw files · {result.LocalizedCount:N0} localized strings · {result.StringTableCount:N0} string tables" +
        (result.WeaponFieldCount > 0 ? $" · {result.WeaponFieldCount:N0} settings on {result.WeaponCount:N0} weapons" : "") +
        (result.ImageCount > 0 ? $" · {result.ImageCount:N0} images" : "") +
        (result.ModelCount > 0 ? $" · {result.ModelCount:N0} meshes" : "") +
        (result.AnimationCount > 0 ? $" · {result.AnimationCount:N0} animations" : "") +
        (result.RemovedScriptCount > 0 ? $" · {result.RemovedScriptCount:N0} base scripts removed" : "") +
        (result.MenuFieldCount > 0 ? $" · {result.MenuFieldCount:N0} settings on {result.MenuCount:N0} menus" : "");

    private bool ReviewPatch(ConversionResult preview)
    {
        var omitted = preview.SkippedFiles;
        if (omitted.Count > 0)
        {
            LogWarning($"Omitted from this build · {omitted.Count:N0} records");
            _logTextBox.AppendText(string.Join(Environment.NewLine, omitted) + Environment.NewLine);
        }
        using var dialog = new Form
        {
            Text = $"Review WaW patch · {preview.SourcePlatform} → {preview.TargetPlatform}", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(820, 530), MinimumSize = new Size(640, 420),
            Padding = new Padding(14), MinimizeBox = false, ShowInTaskbar = false
        };
        var summary = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 8),
            Text = $"Included · {Included(preview)}" + (omitted.Count == 0 ? "" :
                $"\n{omitted.Count:N0} records will be left out. Check excluded items before building.")
        };
        var tabs = new TabControl { Dock = DockStyle.Fill };
        if (preview.Compatibility.Count > 0)
        {
            var compatibility = new CompatibilityPage();
            tabs.TabPages.Add(compatibility);
            compatibility.ShowFindings(preview.Compatibility);
        }
        if (preview.CompatibilityReport.Functions.Count > 0)
        {
            var functions = new CompatibilityPage(functions: true);
            tabs.TabPages.Add(functions);
            functions.ShowFindings(preview.CompatibilityReport.Functions);
        }
        if (omitted.Count > 0)
        {
            var excluded = new TabPage($"Excluded source items ({omitted.Count:N0})");
            var list = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, IntegralHeight = false };
            list.Items.AddRange(omitted.ToArray());
            excluded.Controls.Add(list);
            tabs.TabPages.Add(excluded);
        }
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom,
            Height = 42, Padding = new Padding(0, 8, 0, 0) };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var build = new Button { Text = omitted.Count == 0 ? "Build patch" : "Build partial patch", AutoSize = true, DialogResult = DialogResult.OK };
        buttons.Controls.AddRange([cancel, build]);
        dialog.Controls.AddRange([tabs, summary, buttons]);
        dialog.CancelButton = cancel;
        dialog.AcceptButton = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK;
    }

    private void SetUIEnabled(bool enabled)
    {
        _browseInputButton.Enabled = enabled;
        _browseOutputButton.Enabled = enabled;
        _convertButton.Enabled = enabled;
        _analyzeButton.Enabled = enabled;
        _baseGroup.Enabled = enabled;
        _targetPlatformCombo.Enabled = enabled && _basePath.TextLength == 0;
        _zoneNameTextBox.Enabled = enabled;
        AllowDrop = enabled;
        if (enabled) UpdateConvertButtonState();
    }

    private void Log(string message)
    {
        _logTextBox.SelectionStart = _logTextBox.TextLength;
        _logTextBox.SelectionColor = Color.White;
        _logTextBox.AppendText(message + Environment.NewLine);
        _logTextBox.ScrollToCaret();
    }

    private void LogSuccess(string message)
    {
        _logTextBox.SelectionStart = _logTextBox.TextLength;
        _logTextBox.SelectionColor = Color.LightGreen;
        _logTextBox.AppendText(message + Environment.NewLine);
        _logTextBox.ScrollToCaret();
    }

    private void LogWarning(string message)
    {
        _logTextBox.SelectionStart = _logTextBox.TextLength;
        _logTextBox.SelectionColor = Color.Yellow;
        _logTextBox.AppendText(message + Environment.NewLine);
        _logTextBox.ScrollToCaret();
    }

    private void LogError(string message)
    {
        _logTextBox.SelectionStart = _logTextBox.TextLength;
        _logTextBox.SelectionColor = Color.Salmon;
        _logTextBox.AppendText(message + Environment.NewLine);
        _logTextBox.ScrollToCaret();
    }

}
