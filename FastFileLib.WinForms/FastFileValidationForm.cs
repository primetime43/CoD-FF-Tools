using System.Text;

namespace FastFileLib.WinForms;

public sealed class FastFileValidationForm : Form
{
    private enum View { Boot, Overview, All, Errors, Scripts, References }

    private readonly ToolTip _tips = new() { AutoPopDelay = 12_000 };
    private readonly Font _reportFont = new(FontFamily.GenericMonospace, 9f);
    private readonly TextBox _input = new()
    {
        ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "File to check",
        PlaceholderText = "Browse or drop a saved .ff, .ffm or .zone file here"
    };
    private readonly Label _summary = new() { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 5, 0, 8) };
    private readonly TextBox _report = new()
    {
        ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false,
        Dock = DockStyle.Fill, AccessibleName = "Validation report"
    };
    private readonly CheckBox _complete = new()
    {
        AutoSize = true, Text = "Fail on missing references (complete load set)", Enabled = false
    };
    private string[] _providers = [];
    private string? _expected;
    private static readonly string FolderPreference = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CoD-FF-Tools", "validator-game-folder.txt");
    private string? _gameFolder = ReadGameFolder();

    public FastFileValidationForm(string? input = null, string? baseline = null, Platform? intendedConsole = null)
    {
        Text = "WaW boot diagnostics · PS3 and Xbox 360";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(700, 440);
        Size = new Size(940, 650);
        _report.Font = _reportFont;
        _input.Text = string.IsNullOrWhiteSpace(input) ? "" : Path.GetFullPath(input);
        AllowDrop = true;

        var browse = new Button { AutoSize = true, Text = "Browse…" };
        var toggle = new Button { AutoSize = true, Text = "Show optional checks", Enabled = _input.TextLength > 0 };
        var folder = new Button { AutoSize = true, Text = "Game folder…" };
        var clearFolder = new Button { AutoSize = true, Text = "Clear folder" };
        var selection = new Label { AutoSize = true, Margin = new Padding(8, 7, 4, 0) };
        var providers = new Button { AutoSize = true, Text = "Add companion files…" };
        var clear = new Button { AutoSize = true, Text = "Clear files", Enabled = false };
        var validate = new Button { AutoSize = true, Text = "Validate", Enabled = _input.TextLength > 0 };
        var expected = new Button { AutoSize = true, Text = "Choose source zone…" };
        var clearExpected = new Button { AutoSize = true, Text = "Clear comparison", Enabled = false };

        var inputRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4 };
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inputRow.Controls.Add(new Label { Text = "File to check", AutoSize = true, Margin = new Padding(4, 7, 8, 0) });
        inputRow.Controls.Add(_input);
        inputRow.Controls.Add(browse);
        inputRow.Controls.Add(validate);

        var optionalRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        optionalRow.Controls.AddRange([folder, clearFolder, toggle, selection]);
        var options = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Visible = false,
            Padding = new Padding(8, 0, 8, 0)
        };
        var companions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        companions.Controls.AddRange([providers, clear, _complete]);
        var compareHelp = new Label { AutoSize = true };
        var comparison = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        comparison.Controls.AddRange([expected, clearExpected]);
        options.Controls.Add(new Label
        {
            AutoSize = true, Text = "Add files manually to supplement the game folder or choose a specific copy."
        });
        options.Controls.Add(companions);
        options.Controls.Add(compareHelp);
        options.Controls.Add(comparison);
        string? original = baseline, log = null;
        var target = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, AccessibleName = "Intended console" };
        target.Items.AddRange(["Auto-detect", "PS3", "Xbox 360"]);
        target.SelectedIndex = intendedConsole switch { Platform.PS3 => 1, Platform.Xbox360 => 2, _ => 0 };
        var chooseOriginal = new Button { Text = "Working original…", AutoSize = true };
        var chooseLog = new Button { Text = "Emulator log…", AutoSize = true };
        var clearBoot = new Button { Text = "Clear both", AutoSize = true, Enabled = false };
        var bootOptions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        bootOptions.Controls.AddRange([new Label { Text = "Intended console", AutoSize = true, Padding = new Padding(0, 6, 0, 0) },
            target, chooseOriginal, chooseLog, clearBoot]);
        options.Controls.Add(bootOptions);
        Describe(target, "Check that the input matches the console you intend to run it on.");
        Describe(chooseOriginal, "Compare with an unmodified FastFile or zone for this console. Normal edits can change bytes.");
        Describe(chooseLog, "Check recent RPCS3 or Xenia text log entries. Matching excerpts will be included in exported JSON.");
        toggle.Click += (_, _) =>
        {
            options.Visible = !options.Visible;
            toggle.Text = options.Visible ? "Hide optional checks" : "Show optional checks";
        };
        WaWPs3ValidationReport? report = null;
        var view = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Results to show", Width = 166 };
        view.Items.AddRange(["Boot diagnostics", "Overview", "All results", "Errors only", "Script checks", "Asset references"]);
        view.SelectedIndex = 0;
        var search = new TextBox { Width = 245, PlaceholderText = "Filter by name, message or offset", AccessibleName = "Filter results" };
        var export = new Button { AutoSize = true, Text = "Save JSON…" };
        var results = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Visible = false };
        results.Controls.AddRange([view, search, export]);
        var prompt = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, BorderStyle = BorderStyle.FixedSingle
        };
        var content = new Panel { Dock = DockStyle.Fill };
        content.Controls.AddRange([prompt, _report]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 1, RowCount = 6 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(inputRow, 0, 0);
        layout.Controls.Add(optionalRow, 0, 1);
        layout.Controls.Add(options, 0, 2);
        layout.Controls.Add(_summary, 0, 3);
        layout.Controls.Add(results, 0, 4);
        layout.Controls.Add(content, 0, 5);
        Controls.Add(layout);
        AcceptButton = validate;
        layout.SizeChanged += (_, _) => _summary.MaximumSize = new Size(Math.Max(1, layout.ClientSize.Width - 24), 0);

        Describe(_input, "Browse or drop a saved World at War PS3 or Xbox 360 FastFile (.ff) or decompressed zone (.zone) here.");
        Describe(browse, "Choose a different FastFile or zone to validate.");
        Describe(folder, "Choose or drop a WaW folder once. Each validation searches its subfolders for matching console FastFiles. The editor and standalone validator share this setting.");
        Describe(clearFolder, "Forget the folder and stop automatic searches. Manually added files stay selected.");
        Describe(toggle, "Choose the intended console, a working original, a source zone, a log or companion files. Only the input is required.");
        Describe(providers, "Add base or patch FastFiles the game loads alongside this file to look up referenced assets and scripts.");
        Describe(clear, "Remove manually added files. The game folder will still be searched.");
        Describe(_complete, "Check this only when you supplied every companion FastFile for this build and mode. " +
            "Then an unresolved reference is reported as missing from the supplied set.");
        Describe(validate, "Read assets in load order and check all seven memory blocks, pointers and scripts. Select All results for the memory breakdown. The retail compiler is unavailable offline.");
        Describe(clearExpected, "Run the checks without comparing the input to another zone.");
        Describe(_report, "Details for each check. Dependency rows show the asset being looked up, the asset that uses it, and its zone offset.");
        Describe(view, "Overview groups unverified references. All results lists individual issues. Asset references also shows resolved references.");
        Describe(export, "Save the complete report in the same JSON format as ffvalidate --json. Filters only affect the display.");
        view.SelectedIndexChanged += (_, _) => Render();
        search.TextChanged += (_, _) => Render();
        export.Click += (_, _) =>
        {
            if (report == null) return;
            using var dialog = new SaveFileDialog
            {
                Filter = "JSON reports (*.json)|*.json", DefaultExt = "json",
                FileName = Path.GetFileName(report.Input) + ".validation.json"
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (!Path.GetExtension(dialog.FileName).Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "Choose a filename ending in .json.", "Save report");
                return;
            }
            try
            {
                File.WriteAllText(dialog.FileName, report.ToJson());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex.Message, "Could not save report", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        _complete.CheckedChanged += (_, _) => ResetReport();
        ResetReport();

        folder.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Choose a WaW game folder or a folder of console FastFiles. Subfolders are included.",
                UseDescriptionForTitle = true, ShowNewFolderButton = false,
                InitialDirectory = _gameFolder ?? Path.GetDirectoryName(_input.Text) ?? ""
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                SetGameFolder(dialog.SelectedPath);
        };
        clearFolder.Click += (_, _) => SetGameFolder(null);

        DragEnter += (_, e) =>
        {
            if (inputRow.Enabled && e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files &&
                (Path.GetExtension(files[0]).ToLowerInvariant() is ".ff" or ".ffm" or ".zone" || Directory.Exists(files[0])))
                e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (!inputRow.Enabled || e.Data?.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } files)
                return;
            if (Directory.Exists(files[0]))
                SetGameFolder(files[0]);
            else
                SelectInput(files[0]);
        };
        browse.Click += (_, _) =>
        {
            using var dialog = FilePicker("Choose a WaW PS3 or Xbox 360 FastFile or zone");
            if (dialog.ShowDialog(this) == DialogResult.OK)
                SelectInput(dialog.FileName);
        };
        providers.Click += (_, _) =>
        {
            using var dialog = FilePicker("Choose other FastFiles or zones loaded with this file");
            dialog.Multiselect = true;
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                _providers = _providers.Concat(dialog.FileNames)
                    .Where(path => !string.Equals(path, _input.Text, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                _complete.Checked = false;
                ResetReport();
            }
        };
        clear.Click += (_, _) =>
        {
            _providers = [];
            _complete.Checked = false;
            ResetReport();
        };
        expected.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Title = expected.Text.TrimEnd('…'), Filter = "Zone files (*.zone)|*.zone"
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (string.Equals(dialog.FileName, _input.Text, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "Choose a different zone for comparison.", "Compare zones");
                return;
            }
            SetComparison(dialog.FileName);
        };
        clearExpected.Click += (_, _) => SetComparison(null);
        chooseOriginal.Click += (_, _) =>
        {
            using var picker = FilePicker("Choose a working copy of the same patch");
            picker.Filter = "FastFiles and zones|*.ff;*.ffm;*.zone;*.ff.bak|All files|*.*";
            if (picker.ShowDialog(this) == DialogResult.OK) { original = picker.FileName; ResetReport(); }
        };
        chooseLog.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog { Title = "Choose a plain text RPCS3 or Xenia log", Filter = "Text logs|*.log;*.txt|All files|*.*" };
            if (picker.ShowDialog(this) == DialogResult.OK) { log = picker.FileName; ResetReport(); }
        };
        clearBoot.Click += (_, _) => { original = log = null; ResetReport(); };
        target.SelectedIndexChanged += (_, _) => ResetReport();
        validate.Click += async (_, _) =>
        {
            inputRow.Enabled = options.Enabled = optionalRow.Enabled = false;
            ResetReport();
            string? gameFolder = _gameFolder;
            _summary.Text = gameFolder == null ? "Validating the saved file…" : "Validating and checking companion FastFiles…";
            prompt.Text = $"Checking {Path.GetFileName(_input.Text)}…";
            string path = _input.Text;
            string[] sources = _providers;
            string? expectedZone = _expected;
            bool complete = _complete.Checked;
            try
            {
                Platform? intended = target.SelectedIndex switch { 1 => Platform.PS3, 2 => Platform.Xbox360, _ => null };
                var result = await Task.Run(() => WaWBootDiagnostics.Validate(path, sources, expectedZone, complete,
                    gameFolder, original, log, intended));
                if (!IsDisposed)
                {
                    _summary.Text = $"{result.Platform?.ToString() ?? "Unknown platform"}  ·  {Summarize(result)}";
                    report = result;
                    prompt.Visible = false;
                    _report.Visible = true;
                    results.Visible = true;
                    Render();
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    _summary.Text = "Validation could not finish. See the details below.";
                    prompt.Visible = false;
                    _report.Visible = true;
                    _report.Text = ex.Message;
                }
            }
            finally
            {
                if (!IsDisposed)
                    inputRow.Enabled = options.Enabled = optionalRow.Enabled = true;
            }
        };

        void SetGameFolder(string? path)
        {
            _gameFolder = path;
            _complete.Checked = false;
            ResetReport();
            try
            {
                if (path == null)
                    File.Delete(FolderPreference);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FolderPreference)!);
                    File.WriteAllText(FolderPreference, path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"This folder choice applies only to this window. {ex.Message}",
                    "Could not save folder preference", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void SelectInput(string path)
        {
            if (!string.Equals(path, _input.Text, StringComparison.OrdinalIgnoreCase))
            {
                _expected = null;
                original = log = null;
                target.SelectedIndex = 0;
                _providers = [];
                _complete.Checked = false;
            }
            _input.Text = path;
            toggle.Enabled = validate.Enabled = true;
            ResetReport();
        }

        void SetComparison(string? path)
        {
            _expected = path;
            ResetReport();
        }

        void Render()
        {
            if (report == null) return;
            string text = FormatReport(report, (View)view.SelectedIndex, search.Text);
            _report.Text = text.Length > 0 ? text : !string.IsNullOrWhiteSpace(search.Text)
                ? "No matching results." : (View)view.SelectedIndex switch
                {
                    View.Errors => "No errors found.",
                    View.References => "No external asset references were reported.",
                    _ => "No matching results."
                };
        }

        void UpdateOptions()
        {
            bool zone = Path.GetExtension(_input.Text).Equals(".zone", StringComparison.OrdinalIgnoreCase);
            expected.Text = zone ? "Choose comparison zone…" : "Choose source zone…";
            compareHelp.Text = zone
                ? "Compare this zone byte for byte with another saved zone."
                : "If you rebuilt this FastFile, compare its decompressed bytes with the exact .zone you built it from.";
            Describe(expected, compareHelp.Text);
            clearExpected.Enabled = _expected != null;
            clear.Enabled = _providers.Length > 0;
            _complete.Enabled = _providers.Length > 0 || _gameFolder != null;
            clearFolder.Visible = _gameFolder != null;
            clearBoot.Enabled = original != null || log != null;
            var active = new List<string>();
            if (original != null) active.Add($"Original {Path.GetFileName(original)}");
            if (log != null) active.Add($"Log {Path.GetFileName(log)}");
            if (target.SelectedIndex != 0) active.Add($"Target {target.Text}");
            if (_gameFolder != null)
                active.Add($"Search {new DirectoryInfo(_gameFolder).Name}");
            if (_providers.Length > 0)
                active.Add(_providers.Length == 1 ? "1 manual file" : $"{_providers.Length:N0} manual files");
            if (_complete.Checked) active.Add("Complete set");
            if (_expected != null)
                active.Add($"Compare with {Path.GetFileName(_expected)}");
            selection.Text = active.Count == 0 ? "Only one file is required." : string.Join("  ·  ", active);
            Describe(selection, (original == null ? "" : $"Original {original}\n") +
                (log == null ? "" : $"Emulator log {log}\n") + (_gameFolder == null ? "" : $"Search {_gameFolder} and subfolders\n") +
                string.Join(Environment.NewLine, _providers.Take(8)) +
                (_providers.Length > 8 ? $"{Environment.NewLine}and {_providers.Length - 8:N0} more" : "") +
                (_expected == null ? "" : $"{Environment.NewLine}Compare with {_expected}"));
        }

        void ResetReport()
        {
            report = null;
            UpdateOptions();
            results.Visible = false;
            _report.Visible = false;
            prompt.Visible = true;
            prompt.Text = _input.TextLength == 0
                ? "Drop one WaW PS3 or Xbox 360 FastFile or zone here\n\n.ff   ·   .ffm   ·   .zone"
                : $"Ready to check {Path.GetFileName(_input.Text)}\n\nSelect Validate or press Enter.";
            view.SelectedIndex = 0;
            search.Clear();
            _report.Clear();
            _summary.Text = _input.TextLength == 0
                ? "Select Browse or drop a file below, then select Validate."
                : "Validation checks the saved file’s structure, asset reads and scripts.";
        }
    }

    private static string? ReadGameFolder()
    {
        try
        {
            if (!File.Exists(FolderPreference)) return null;
            string path = File.ReadAllText(FolderPreference).Trim();
            return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
            _reportFont.Dispose();
        }
        base.Dispose(disposing);
    }

    private void Describe(Control control, string text)
    {
        control.AccessibleDescription = text;
        _tips.SetToolTip(control, text);
    }

    private static string Summarize(WaWPs3ValidationReport result)
    {
        if (result.Issues.FirstOrDefault(issue => issue.Severity == WaWValidationSeverity.Error) is { } error)
            return (error.ScriptName != null ? "Script error — " : "Validation error — ") + error.Message;
        if (result.Status == WaWValidationStatus.Failed)
            return "The supplied companion files are missing required assets. Select Errors only to see them.";
        if (result.Boot?.Findings.FirstOrDefault()?.Evidence is WaWBootEvidence.LikelyCause or WaWBootEvidence.RuntimeClue)
            return result.Boot.Summary;
        if (result.Status == WaWValidationStatus.Passed)
            return "The offline checks passed. Script compilation and in-game behavior remain unchecked.";
        if (result.Issues.All(issue => issue.Severity == WaWValidationSeverity.Warning ||
                issue.Code is "script-dependency" or "script-function-unverified" or "script-compile-unverified") &&
            (result.Dependencies.Any(dependency => dependency.Status == WaWDependencyStatus.Unverified) ||
             result.Issues.Any(issue => issue.Code == "script-dependency")))
        {
            return "File structure verified. Some references need other game files to check. Unverified references do not count as errors.";
        }
        if (result.ScriptAssets > 0 && result.Issues.All(issue => issue.Severity == WaWValidationSeverity.Warning ||
            issue.Code == "script-compile-unverified"))
            return "Zone reads and static script checks passed. Retail compilation and execution remain unverified.";
        return "Some checks could not be completed. See the details below.";
    }

    private static OpenFileDialog FilePicker(string title) => new()
    {
        Title = title, Filter = "FastFiles and zones (*.ff;*.ffm;*.zone)|*.ff;*.ffm;*.zone|All files (*.*)|*.*"
    };

    private static string FormatReport(WaWPs3ValidationReport result, View view, string filter)
    {
        if (view == View.Boot) return result.Boot?.Format(filter.Trim()) ?? "";
        var output = new StringBuilder();
        bool Matches(string text) => string.IsNullOrWhiteSpace(filter) ||
            text.Contains(filter, StringComparison.OrdinalIgnoreCase);
        if (view == View.Overview)
            AppendOverview(output, result);
        else if (view == View.All)
            AppendSummary(output, result);
        else if (view == View.Scripts && result.Structure != null)
            AppendScripts(output, result);
        if (!string.IsNullOrWhiteSpace(filter))
        {
            var lines = output.ToString().Split(Environment.NewLine);
            output.Clear();
            foreach (var line in lines.Where(Matches)) output.AppendLine(line);
        }

        foreach (var issue in result.Issues)
        {
            if (view == View.Overview && issue.Severity == WaWValidationSeverity.Incomplete &&
                issue.Code is "script-dependency" or "script-function-unverified" or "script-compile-unverified")
                continue;
            if (view == View.References || view == View.Errors && issue.Severity != WaWValidationSeverity.Error ||
                view == View.Scripts && !issue.Code.StartsWith("script-", StringComparison.Ordinal))
                continue;
            string diagnostic = issue.FormatDiagnostic();
            if (Matches(diagnostic)) output.AppendLine(diagnostic);
        }

        if (view is not (View.Scripts or View.Overview))
        {
            foreach (var dependency in result.Dependencies)
            {
                if (view == View.Errors && dependency.Status != WaWDependencyStatus.Missing ||
                    view == View.All && dependency.Status == WaWDependencyStatus.Resolved)
                    continue;
                var reference = dependency.Reference;
                string providers = dependency.Providers.Count == 0 ? "" :
                    $" · {string.Join(", ", dependency.Providers.Select(Path.GetFileName))}";
                string row = $"{dependency.Status} · {reference.Target.Type} {reference.Target.Name}" +
                    $" · {reference.SourceName} · 0x{reference.SourceOffset:X}{providers}";
                if (Matches(row)) output.AppendLine(row);
            }
        }
        return output.ToString();
    }

    private static void AppendOverview(StringBuilder output, WaWPs3ValidationReport result)
    {
        int missing = result.Dependencies.Count(d => d.Status == WaWDependencyStatus.Missing);
        int errors = result.Issues.Count(i => i.Severity == WaWValidationSeverity.Error) + missing;
        int warnings = result.Issues.Count(i => i.Severity == WaWValidationSeverity.Warning);
        output.AppendLine($"{Path.GetFileName(result.Input)}  ·  {result.Status}  ·  Errors: {errors:N0}  ·  Warnings: {warnings:N0}");
        output.AppendLine();
        if (result.VerifiedFastFileBlocks is int blocks)
            output.AppendLine($"FastFile header and {blocks:N0} data blocks verified.");
        if (result.Structure is { } structure)
        {
            output.AppendLine($"Asset records read: {structure.VerifiedAssets:N0}/{structure.DeclaredAssets:N0}");
            if (structure.Coverage is { Total: > 0 } coverage)
                output.AppendLine($"Editor coverage  ·  {coverage.Full:N0} fully parsed  ·  {coverage.Partial:N0} partial  ·  {coverage.Unsupported:N0} pool only  ·  {coverage.Editable:N0} editable");
            if (structure.Blocks.Count != 0)
            {
                int overflows = structure.Blocks.Count(b => b.RequiredBytes > b.DeclaredBytes &&
                    (b.Index != 4 || !structure.UsesLegacyAllocation));
                output.AppendLine(overflows > 0
                    ? $"Memory limits exceeded in {overflows} of 7 blocks. See All results."
                    : $"Memory blocks checked: {structure.Blocks.Count(b => b.Complete)}/7. See All results for sizes.");
            }
        }
        if (result.ScriptAssets > 0)
            output.AppendLine($"Script sources parsed: {result.ParsedScripts:N0}/{result.ScriptAssets:N0}. The game compiler was not run.");
        if (result.MatchesExpectedZone is bool matches)
            output.AppendLine(matches ? "Source zone comparison passed. All bytes match." : "Source zone comparison failed. The bytes differ.");
        if (result.CompanionSearch is { } search)
        {
            output.AppendLine($"Game folder · {search.Folder}");
            if (search.Profile != null)
                output.AppendLine($"{search.Profile} · {search.Selected.Count} selected automatically" +
                    (search.Incompatible.Count == 0 ? "" : $" · {search.Incompatible.Count} incompatible files skipped"));
            if (search.NotFound.Count > 0)
                output.AppendLine($"No compatible copy found for {string.Join(", ", search.NotFound)}.");
        }
        if (result.Providers.Count > 0)
        {
            output.AppendLine($"Companion files verified: {result.Providers.Count(p => p.StructureVerified)}/{result.Providers.Count}");
            output.AppendLine($"External asset references resolved: {result.Dependencies.Count(d => d.Status == WaWDependencyStatus.Resolved):N0}/{result.Dependencies.Count:N0}  ·  Companion scripts read: {result.ProviderScripts:N0}");
        }
        if (missing > 0)
            output.AppendLine($"Missing assets: {missing:N0}. Select Errors only for the list.");
        int unverified = result.Dependencies.Count(d => d.Status == WaWDependencyStatus.Unverified);
        int scripts = result.Issues.Count(i => i.Code == "script-dependency" && i.Severity == WaWValidationSeverity.Incomplete);
        if (unverified > 0 || scripts > 0)
        {
            output.AppendLine();
            output.AppendLine($"Unverified references to other files  ·  Assets: {unverified:N0}  ·  Scripts: {scripts:N0}");
            output.AppendLine(result.CompanionSearch == null
                ? "Choose Game folder to search for companion FastFiles, or add files under Optional checks."
                : "See All results for file paths. Add more files under Optional checks if available.");
        }
        if (result.ScriptLinks is { Unresolved: > 0 } links)
            output.AppendLine($"Unresolved function references: {links.Unresolved:N0}. See Script checks for details.");
        output.AppendLine();
    }

    private static void AppendScripts(StringBuilder output, WaWPs3ValidationReport result)
    {
        output.AppendLine($"Script sources parsed: {result.ParsedScripts:N0}/{result.ScriptAssets:N0} · Provider scripts visited: {result.ProviderScripts:N0}");
        if (result.ScriptLinks is { } links)
        {
            output.AppendLine($"Script targets linked: {links.ScriptTargets:N0} · Native names matched: {links.NativeNames:N0} · Unresolved: {links.Unresolved:N0} · Indirect calls: {links.IndirectCalls:N0}");
            output.AppendLine("Retail script compiler: not run");
        }
    }

    private static void AppendSummary(StringBuilder output, WaWPs3ValidationReport result)
    {
        output.AppendLine($"Overall result — {result.Status}");
        if (result.VerifiedFastFileBlocks is int blocks)
            output.AppendLine($"FastFile header and framing verified · {blocks:N0} blocks");
        if (result.Structure is { } structure)
        {
            if (structure.Header is { } header)
                output.AppendLine($"XFile size: 0x{header.ZoneSize:X} · XAssetList script strings: {header.ScriptStringCount:N0}");
            output.AppendLine($"Asset records read: {structure.VerifiedAssets:N0}/{structure.DeclaredAssets:N0}");
            if (structure.Coverage is { Total: > 0 } coverage)
                output.AppendLine($"Editor coverage  ·  {coverage.Full:N0} fully parsed  ·  {coverage.Partial:N0} partial  ·  {coverage.Unsupported:N0} pool only  ·  {coverage.Editable:N0} editable");
            foreach (var block in structure.Blocks)
                output.AppendLine($"Block {block.Index} · {block.Purpose} · 0x{block.RequiredBytes:X} required / 0x{block.DeclaredBytes:X} declared" +
                    (block.Complete ? "" : " · partial read"));
            output.AppendLine($"Verified packed pointers: {result.VerifiedPackedPointers:N0}");
            output.AppendLine($"Asset table aliases: {structure.VerifiedAssetAliases:N0} · Nested aliases: {structure.VerifiedNestedAliases:N0} · Direct data pointers: {structure.VerifiedDirectPointers:N0}");
            AppendScripts(output, result);
        }
        output.AppendLine($"Companion files checked: {result.Providers.Count:N0}");
        if (result.CompanionSearch is { } search)
        {
            output.AppendLine($"Game folder · {search.Folder} · {search.Profile ?? "Unknown mode"}");
            foreach (string name in search.NotFound)
                output.AppendLine($"  No compatible copy found · {name}");
            foreach (string path in search.Incompatible)
                output.AppendLine($"  Skipped incompatible file · {path}");
        }
        if (result.MatchesExpectedZone is bool matches)
            output.AppendLine($"Expected zone bytes: {(matches ? "match" : "differ")}");
        foreach (var provider in result.Providers)
            output.AppendLine($"  {(provider.StructureVerified ? "Verified" : "Excluded")} · " +
                $"{(result.CompanionSearch?.Selected.Contains(provider.Path) == true ? "Automatic" : "Manual")} · {provider.Path}");
        foreach (var group in result.Dependencies.GroupBy(dependency => dependency.Status).OrderBy(group => group.Key))
            output.AppendLine($"{group.Key} dependencies: {group.Count():N0}");
        output.AppendLine();
    }
}
