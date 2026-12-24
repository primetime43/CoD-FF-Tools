using System.Text;

namespace FastFileLib.WinForms;

public sealed class FastFileValidationForm : Form
{
    private enum View { All, Errors, Scripts, References }

    private readonly ToolTip _tips = new() { AutoPopDelay = 12_000 };
    private readonly TextBox _input = new() { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "Input file" };
    private readonly Label _summary = new() { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 5, 0, 8) };
    private readonly TextBox _report = new()
    {
        ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false,
        Dock = DockStyle.Fill, AccessibleName = "Validation report"
    };
    private readonly CheckBox _complete = new()
    {
        AutoSize = true, Text = "My provider list is complete", Enabled = false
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
        var providers = new Button { AutoSize = true, Text = "Add provider files…" };
        var clear = new Button { AutoSize = true, Text = "Clear providers", Enabled = false };
        var count = new Label { AutoSize = true, Text = "0 providers", Margin = new Padding(8, 7, 4, 0) };
        var validate = new Button { AutoSize = true, Text = "Validate", Enabled = _input.TextLength > 0 };
        var expected = new Button { AutoSize = true, Text = "Compare to zone…" };
        var clearExpected = new Button { AutoSize = true, Text = "Clear comparison", Enabled = false };
        var expectedName = new Label { AutoSize = true, Margin = new Padding(8, 7, 4, 0) };

        var inputRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4 };
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inputRow.Controls.Add(new Label { Text = "Input", AutoSize = true, Margin = new Padding(4, 7, 8, 0) });
        inputRow.Controls.Add(_input);
        inputRow.Controls.Add(browse);
        inputRow.Controls.Add(validate);

        var options = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        options.Controls.AddRange([providers, clear, count, _complete]);
        var comparison = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        comparison.Controls.AddRange([expected, clearExpected, expectedName]);
        WaWPs3ValidationReport? report = null;
        var view = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Results to show", Width = 166 };
        view.Items.AddRange(["All results", "Errors only", "Script checks", "Asset references"]);
        view.SelectedIndex = 0;
        var search = new TextBox { Width = 245, PlaceholderText = "Filter by name, message or offset", AccessibleName = "Filter results" };
        var export = new Button { AutoSize = true, Text = "Save JSON…" };
        var results = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Enabled = false };
        results.Controls.AddRange([view, search, export]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 1, RowCount = 6 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(inputRow);
        layout.Controls.Add(options);
        layout.Controls.Add(comparison);
        layout.Controls.Add(_summary);
        layout.Controls.Add(results);
        layout.Controls.Add(_report);
        Controls.Add(layout);
        AcceptButton = validate;
        layout.SizeChanged += (_, _) => _summary.MaximumSize = new Size(Math.Max(1, layout.ClientSize.Width - 24), 0);

        Describe(_input, "Browse or drop a saved World at War PS3 FastFile (.ff) or decompressed zone (.zone) here.");
        Describe(browse, "Choose a different FastFile or zone to validate.");
        Describe(providers, "Add base or patch FastFiles the game loads alongside this file. The validator looks for assets they supply.");
        Describe(clear, "Remove all provider files from this check.");
        Describe(_complete, "Check this only when you supplied every companion FastFile for this build and mode. " +
            "Then an unresolved reference is reported as missing from the supplied set.");
        Describe(validate, "Read the zone in asset order and check allocations and pointers. Check GSC and CSC syntax, local variables, arguments, includes and function references. The retail compiler is unavailable offline.");
        Describe(expected, "Choose the exact .zone file used to compile this FastFile. The validator compares every decompressed byte.");
        Describe(clearExpected, "Run the checks without comparing the input to another zone.");
        Describe(_report, "Details for each check. Dependency rows show the asset being looked up, the asset that uses it, and its zone offset.");
        Describe(view, "Isolate failures, script diagnostics or asset references. The references view includes resolved providers.");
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
        UpdateProviders();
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
            using var dialog = FilePicker("Choose FastFiles loaded alongside the input");
            dialog.Multiselect = true;
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                _providers = _providers.Concat(dialog.FileNames)
                    .Where(path => !string.Equals(path, _input.Text, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                _complete.Checked = false;
                UpdateProviders();
                ResetReport();
            }
        };
        clear.Click += (_, _) =>
        {
            _providers = [];
            _complete.Checked = false;
            UpdateProviders();
            ResetReport();
        };
        expected.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Choose the zone used to compile the FastFile", Filter = "Zone files (*.zone)|*.zone"
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                SetComparison(dialog.FileName);
        };
        clearExpected.Click += (_, _) => SetComparison(null);
        validate.Click += async (_, _) =>
        {
            inputRow.Enabled = options.Enabled = comparison.Enabled = false;
            ResetReport();
            _summary.Text = "Validating the saved file…";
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
                    results.Enabled = true;
                    Render();
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    _summary.Text = "Validation could not finish. See the details below.";
                    _report.Text = ex.Message;
                }
            }
            finally
            {
                if (!IsDisposed)
                    inputRow.Enabled = options.Enabled = comparison.Enabled = true;
            }
        };

        void SelectInput(string path)
        {
            if (!string.Equals(path, _input.Text, StringComparison.OrdinalIgnoreCase))
                SetComparison(null);
            _input.Text = path;
            _providers = _providers.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToArray();
            _complete.Checked = false;
            UpdateProviders();
            validate.Enabled = true;
            ResetReport();
        }

        void SetComparison(string? path)
        {
            _expected = path;
            expectedName.Text = Path.GetFileName(path) ?? "";
            Describe(expectedName, path ?? "");
            clearExpected.Enabled = path != null;
            ResetReport();
        }

        void Render()
        {
            if (report == null) return;
            string text = FormatReport(report, (View)view.SelectedIndex);
            if (!string.IsNullOrWhiteSpace(search.Text))
                text = string.Join(Environment.NewLine, text.Split(Environment.NewLine)
                    .Where(line => line.Contains(search.Text, StringComparison.OrdinalIgnoreCase)));
            _report.Text = text.Length == 0 ? "No matching results." : text;
        }

        void UpdateProviders()
        {
            count.Text = _providers.Length == 1 ? "1 provider file" : $"{_providers.Length:N0} provider files";
            clear.Enabled = _complete.Enabled = _providers.Length > 0;
            Describe(count, _providers.Length == 0
                ? "Without provider files, external references remain unverified."
                : string.Join(Environment.NewLine, _providers.Take(8).Select(Path.GetFileName)) +
                  (_providers.Length > 8 ? $"{Environment.NewLine}and {_providers.Length - 8:N0} more" : ""));
        }

        void ResetReport()
        {
            report = null;
            results.Enabled = false;
            view.SelectedIndex = 0;
            search.Clear();
            _report.Clear();
            _summary.Text = _input.TextLength == 0
                ? "Browse or drop a WaW PS3 FastFile or zone here, then select Validate."
                : "Select Validate to check zone reads and script syntax. Add companion files to resolve references. Comparing bytes is optional.";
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
            return "Validation found a failure. Check the details below for the failed check or missing reference.";
        if (result.Status == WaWValidationStatus.Passed)
            return "The offline checks passed. Script compilation and in-game behavior remain unchecked.";
        if (result.Issues.All(issue => issue.Severity == WaWValidationSeverity.Warning ||
                issue.Code is "script-dependency" or "script-function-unverified" or "script-compile-unverified") &&
            (result.Dependencies.Any(dependency => dependency.Status == WaWDependencyStatus.Unverified) ||
             result.Issues.Any(issue => issue.Code == "script-dependency")))
        {
            return result.Providers.Count == 0
                ? "File structure verified. Add the FastFiles loaded alongside this file to check its external references."
                : "File structure verified. Some external references remain unverified. Add any other FastFiles loaded alongside this file.";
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
        if (view == View.All)
            AppendSummary(output, result);
        else if (view == View.Scripts && result.Structure != null)
            AppendScripts(output, result);

        foreach (var issue in result.Issues)
        {
            if (view == View.References || view == View.Errors && issue.Severity != WaWValidationSeverity.Error ||
                view == View.Scripts && !issue.Code.StartsWith("script-", StringComparison.Ordinal))
                continue;
            output.AppendLine($"{issue.Severity} · {issue.Code} · {issue.Message}" +
                (issue.ZoneOffset is int offset ? $" Zone offset 0x{offset:X}." : ""));
        }

        if (view != View.Scripts)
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
            {
                output.AppendLine($"XFile size: 0x{header.ZoneSize:X} · XAssetList script strings: {header.ScriptStringCount:N0}");
                output.AppendLine($"Declared block sizes (0–6): {string.Join(", ", header.BlockSizes.Select(size => $"0x{size:X}"))}");
            }
            output.AppendLine($"Asset records read: {structure.VerifiedAssets:N0}/{structure.DeclaredAssets:N0}");
            if (structure.StreamedImages is { } images)
                output.AppendLine($"Image data accounted for in blocks 2 and 3: 0x{images.Block2:X} and 0x{images.Block3:X} bytes");
            output.AppendLine($"Block 4: 0x{structure.VerifiedBlock4:X}/0x{structure.DeclaredBlock4:X}");
            output.AppendLine($"Verified packed pointers: {result.VerifiedPackedPointers:N0}");
            AppendScripts(output, result);
        }
        output.AppendLine($"Providers checked: {result.Providers.Count:N0}");
        if (result.MatchesExpectedZone is bool matches)
            output.AppendLine($"Expected zone bytes: {(matches ? "match" : "differ")}");
        foreach (var provider in result.Providers)
            output.AppendLine($"  {Path.GetFileName(provider.Path)} · {(provider.StructureVerified ? "Verified" : "Excluded")}");
        foreach (var group in result.Dependencies.GroupBy(dependency => dependency.Status).OrderBy(group => group.Key))
            output.AppendLine($"{group.Key} dependencies: {group.Count():N0}");
        output.AppendLine();
    }
}
