using System.Text;

namespace FastFileLib.WinForms;

public sealed class FastFileValidationForm : Form
{
    private enum View { Overview, All, Errors, Scripts, References }

    private readonly ToolTip _tips = new() { AutoPopDelay = 12_000 };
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
        AutoSize = true, Text = "Fail on missing references (I added every companion file)", Enabled = false
    };
    private string[] _providers = [];
    private string? _expected;

    public FastFileValidationForm(string? input = null)
    {
        Text = "Validate WaW PS3 FastFile";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(700, 440);
        Size = new Size(940, 650);
        _input.Text = string.IsNullOrWhiteSpace(input) ? "" : Path.GetFullPath(input);
        AllowDrop = true;

        var browse = new Button { AutoSize = true, Text = "Browse…" };
        var toggle = new Button { AutoSize = true, Text = "Show optional checks", Enabled = _input.TextLength > 0 };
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
        optionalRow.Controls.AddRange([toggle, selection]);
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
            AutoSize = true, Text = "Check external references using other FastFiles or zones the game loads with this file."
        });
        options.Controls.Add(companions);
        options.Controls.Add(compareHelp);
        options.Controls.Add(comparison);
        toggle.Click += (_, _) =>
        {
            options.Visible = !options.Visible;
            toggle.Text = options.Visible ? "Hide optional checks" : "Show optional checks";
        };
        WaWPs3ValidationReport? report = null;
        var view = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Results to show", Width = 166 };
        view.Items.AddRange(["Overview", "All results", "Errors only", "Script checks", "Asset references"]);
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

        Describe(_input, "Browse or drop a saved World at War PS3 FastFile (.ff) or decompressed zone (.zone) here.");
        Describe(browse, "Choose a different FastFile or zone to validate.");
        Describe(toggle, "Only one file is required. Expand to check external references or compare a build with its source zone.");
        Describe(providers, "Add base or patch FastFiles the game loads alongside this file to look up referenced assets and scripts.");
        Describe(clear, "Remove all companion files from this check.");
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

        DragEnter += (_, e) =>
        {
            if (inputRow.Enabled && e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files &&
                Path.GetExtension(files[0]).ToLowerInvariant() is ".ff" or ".ffm" or ".zone")
                e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (inputRow.Enabled && e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files)
                SelectInput(files[0]);
        };
        browse.Click += (_, _) =>
        {
            using var dialog = FilePicker("Choose a WaW PS3 FastFile or zone");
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
        validate.Click += async (_, _) =>
        {
            inputRow.Enabled = options.Enabled = optionalRow.Enabled = false;
            ResetReport();
            _summary.Text = "Validating the saved file…";
            prompt.Text = $"Checking {Path.GetFileName(_input.Text)}…";
            string path = _input.Text;
            string[] sources = _providers;
            string? expectedZone = _expected;
            bool complete = _complete.Checked;
            try
            {
                var result = await Task.Run(() => WaWPs3Validator.Validate(path, sources, expectedZone, complete));
                if (!IsDisposed)
                {
                    _summary.Text = Summarize(result);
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

        void SelectInput(string path)
        {
            if (!string.Equals(path, _input.Text, StringComparison.OrdinalIgnoreCase))
            {
                _expected = null;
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
            string text = FormatReport(report, (View)view.SelectedIndex);
            if (!string.IsNullOrWhiteSpace(search.Text))
                text = string.Join(Environment.NewLine, text.Split(Environment.NewLine)
                    .Where(line => line.Contains(search.Text, StringComparison.OrdinalIgnoreCase)));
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
            clear.Enabled = _complete.Enabled = _providers.Length > 0;
            var active = new List<string>();
            if (_providers.Length > 0)
                active.Add((_providers.Length == 1 ? "1 companion file" : $"{_providers.Length:N0} companion files") +
                    (_complete.Checked ? " (complete set)" : ""));
            if (_expected != null)
                active.Add($"Compare with {Path.GetFileName(_expected)}");
            selection.Text = active.Count == 0 ? "Only one file is required." : string.Join("  ·  ", active);
            Describe(selection, string.Join(Environment.NewLine, _providers.Take(8)) +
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
                ? "Drop one WaW PS3 FastFile or zone here\n\n.ff   ·   .ffm   ·   .zone"
                : $"Ready to check {Path.GetFileName(_input.Text)}\n\nSelect Validate or press Enter.";
            view.SelectedIndex = 0;
            search.Clear();
            _report.Clear();
            _summary.Text = _input.TextLength == 0
                ? "Select Browse or drop a file below, then select Validate."
                : "Validation checks the saved file’s structure, asset reads and scripts.";
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _tips.Dispose();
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

    private static string FormatReport(WaWPs3ValidationReport result, View view)
    {
        var output = new StringBuilder();
        if (view == View.Overview)
            AppendOverview(output, result);
        else if (view == View.All)
            AppendSummary(output, result);
        else if (view == View.Scripts && result.Structure != null)
            AppendScripts(output, result);

        foreach (var issue in result.Issues)
        {
            if (view == View.Overview && issue.Severity == WaWValidationSeverity.Incomplete &&
                issue.Code is "script-dependency" or "script-function-unverified" or "script-compile-unverified")
                continue;
            if (view == View.References || view == View.Errors && issue.Severity != WaWValidationSeverity.Error ||
                view == View.Scripts && !issue.Code.StartsWith("script-", StringComparison.Ordinal))
                continue;
            output.AppendLine($"{issue.Severity} · {issue.Code} · {issue.Message}" +
                (issue.ZoneOffset is int offset ? $" Zone offset 0x{offset:X}." : ""));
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
                output.AppendLine($"{dependency.Status} · {reference.Target.Type} {reference.Target.Name}" +
                    $" · {reference.SourceName} · 0x{reference.SourceOffset:X}{providers}");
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
        if (result.Providers.Count > 0)
            output.AppendLine($"Companion files checked: {result.Providers.Count:N0}");
        if (missing > 0)
            output.AppendLine($"Missing assets: {missing:N0}. Select Errors only for the list.");
        int unverified = result.Dependencies.Count(d => d.Status == WaWDependencyStatus.Unverified);
        int scripts = result.Issues.Count(i => i.Code == "script-dependency" && i.Severity == WaWValidationSeverity.Incomplete);
        if (unverified > 0 || scripts > 0)
        {
            output.AppendLine();
            output.AppendLine($"Unverified references to other files  ·  Assets: {unverified:N0}  ·  Scripts: {scripts:N0}");
            output.AppendLine("Use Optional checks to add companion files if you have them.");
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
            foreach (var block in structure.Blocks)
                output.AppendLine($"Block {block.Index} · {block.Purpose} · 0x{block.RequiredBytes:X} required / 0x{block.DeclaredBytes:X} declared" +
                    (block.Complete ? "" : " · partial read"));
            output.AppendLine($"Verified packed pointers: {result.VerifiedPackedPointers:N0}");
            output.AppendLine($"Of these, asset table aliases: {structure.VerifiedAssetAliases:N0}");
            AppendScripts(output, result);
        }
        output.AppendLine($"Companion files checked: {result.Providers.Count:N0}");
        if (result.MatchesExpectedZone is bool matches)
            output.AppendLine($"Expected zone bytes: {(matches ? "match" : "differ")}");
        foreach (var provider in result.Providers)
            output.AppendLine($"  {Path.GetFileName(provider.Path)} · {(provider.StructureVerified ? "Verified" : "Excluded")}");
        foreach (var group in result.Dependencies.GroupBy(dependency => dependency.Status).OrderBy(group => group.Key))
            output.AppendLine($"{group.Key} dependencies: {group.Count():N0}");
        output.AppendLine();
    }
}
