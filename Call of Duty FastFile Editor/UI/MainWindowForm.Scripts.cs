using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;
using ICSharpCode.TextEditor;
using ICSharpCode.TextEditor.Document;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private enum ScriptCommand { Refresh, Check, Complete, Suggest, Definition, References }

    private readonly ToolStrip _scriptBar = new() { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden, Visible = false };
    private readonly ToolStripComboBox _functions = new() { AutoSize = false, Width = 235, DropDownWidth = 440,
        DropDownStyle = ComboBoxStyle.DropDownList, MaxDropDownItems = 20 };
    private readonly ToolStripButton _scriptBack = new("Back") { Enabled = false, ToolTipText = "Previous location (Alt+Left)" };
    private readonly ToolStripButton _scriptStatus = new();
    private readonly ToolStripDropDownButton _sources = new("Sources");
    private readonly Panel _scriptPanel = new() { Dock = DockStyle.Bottom, Height = 158, Visible = false };
    private readonly ListView _scriptResults = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true };
    private readonly Label _resultTitle = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ListBox _suggestions = new() { Visible = false, IntegralHeight = false, TabStop = false };
    private readonly System.Windows.Forms.Timer _scriptDelay = new() { Interval = 220 };
    private readonly List<TextMarker> _scriptMarks = [];
    private readonly Stack<(RawFileNode Node, int Offset)> _scriptHistory = [];
    private readonly Dictionary<string, WaWScriptDocument[]> _scriptProviders = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<RawFileNode, WaWScriptDocument> _scripts = [];
    private RawFileNode? _activeScript;
    private int _scriptVersion;
    private int _completionOffset;
    private TextArea ScriptArea => textEditorControlEx1.ActiveTextAreaControl.TextArea;

    private void InitializeScriptTools()
    {
        var host = splitContainer1.Panel2;
        host.Controls.Add(_scriptBar);
        host.Controls.Add(_scriptPanel);
        var header = new Panel { Dock = DockStyle.Top, Height = 27, Padding = new Padding(5, 1, 1, 1) };
        var close = new Button { Text = "Close", Dock = DockStyle.Right, Width = 65 };
        close.Click += (_, _) => _scriptPanel.Visible = false;
        header.Controls.AddRange([_resultTitle, close]);
        _scriptPanel.Controls.AddRange([_scriptResults, header]);
        _scriptResults.Columns.Add("Kind", 100);
        _scriptResults.Columns.Add("Line", 72);
        _scriptResults.Columns.Add("Script", 240);
        _scriptResults.Columns.Add("Details", 600);
        _scriptResults.ItemActivate += (_, _) =>
        {
            if (_scriptResults.SelectedItems.Count == 1 && _scriptResults.SelectedItems[0].Tag is WaWScriptLocation target)
                GoToScript(target);
        };
        _scriptBar.Items.AddRange(new ToolStripItem[] { _scriptBack, _functions, new ToolStripSeparator() });
        _scriptBar.Padding = new Padding(4, 4, 4, 4);
        _scriptBack.SetGlyph("\uE72B");
        _scriptBack.DisplayStyle = ToolStripItemDisplayStyle.Image;
        _scriptBack.AccessibleName = "Previous location";
        _scriptBack.Click += (_, _) => ScriptBack();
        _functions.ComboBox.SelectionChangeCommitted += (_, _) =>
        {
            if (_activeScript != null && _scripts.TryGetValue(_activeScript, out var doc) &&
                _functions.SelectedIndex is > 0 and var index && index <= doc.Functions.Count)
            {
                var f = doc.Functions[index - 1];
                GoToScript(new(doc, f.Offset, f.Name.Length));
            }
        };
        var commands = new List<ToolStripButton>();
        AddButton("Definition", "Go to definition (F12)", ScriptCommand.Definition, "\uE8A7");
        AddButton("References", "Find references (Shift+F12)", ScriptCommand.References, "\uE71B");
        AddButton("Complete", "Suggest names here (Ctrl+Space)", ScriptCommand.Complete, "\uE943");
        AddButton("Check", "Check this script (F7)", ScriptCommand.Check, "\uE930");
        _scriptBar.SizeChanged += (_, _) =>
        {
            bool compact = _scriptBar.Width < LogicalToDeviceUnits(835);
            foreach (var command in commands)
                command.DisplayStyle = compact ? ToolStripItemDisplayStyle.Image : ToolStripItemDisplayStyle.ImageAndText;
            _functions.Width = Math.Clamp(_scriptBar.Width / 3, LogicalToDeviceUnits(110), LogicalToDeviceUnits(235));
        };
        _scriptBar.Items.Add(_sources);
        _sources.DropDownOpening += (_, _) => BuildScriptSourcesMenu();
        _scriptBar.Items.Add(new ToolStripSeparator());
        _scriptBar.Items.Add(_scriptStatus);
        _scriptStatus.Click += (_, _) => RunScriptCommand(ScriptCommand.Check);

        var area = ScriptArea;
        area.Controls.Add(_suggestions);
        _suggestions.FormattingEnabled = true;
        _suggestions.Format += (_, e) =>
        {
            if (e.ListItem is WaWScriptSuggestion item)
                e.Value = $"{item.Text}     {item.Detail}";
        };
        _suggestions.Click += (_, _) => AcceptSuggestion();
        area.DoProcessDialogKey += ScriptKey;
        area.Caret.PositionChanged += (_, _) =>
        {
            if (_activeScript == null) return;
            if (area.Caret.Offset != _completionOffset) _suggestions.Hide();
            UpdateCurrentFunction();
        };
        area.LostFocus += (_, _) =>
        {
            if (!IsHandleCreated || IsDisposed || !_suggestions.Visible) return;
            BeginInvoke(() => { if (!area.ContainsFocus) _suggestions.Hide(); });
        };
        area.MouseDown += (_, _) => _suggestions.Hide();
        textEditorControlEx1.ActiveTextAreaControl.VScrollBar.Scroll += (_, _) => _suggestions.Hide();
        _scriptDelay.Tick += (_, _) =>
        {
            _scriptDelay.Stop();
            RunScriptCommand(ScriptArea.Focused ? ScriptCommand.Suggest : ScriptCommand.Refresh);
        };
        Disposed += (_, _) => _scriptDelay.Dispose();

        void AddButton(string text, string hint, ScriptCommand command, string glyph)
        {
            var button = new ToolStripButton(text) { ToolTipText = hint, AccessibleName = text, Padding = new Padding(3, 1, 3, 1) };
            button.SetGlyph(glyph);
            commands.Add(button);
            button.Click += (_, _) => RunScriptCommand(command);
            _scriptBar.Items.Add(button);
        }
    }

    private void ResetScriptWorkspace()
    {
        HideScriptTools();
        _scripts = [];
        _scriptProviders.Clear();
        _sources.Text = "Sources";
        _scriptHistory.Clear();
        _scriptBack.Enabled = false;
    }

    private void HideScriptTools(bool keepAssistant = false)
    {
        if (!keepAssistant) CloseAssistant();
        _assistantScript = null;
        _scriptVersion++;
        _scriptDelay.Stop();
        _activeScript = null;
        _scriptBar.Visible = _scriptPanel.Visible = _suggestions.Visible = false;
        _scriptResults.Items.Clear();
        _functions.Items.Clear();
        ClearScriptMarks();
    }

    private void ShowScriptTools(RawFileNode node)
    {
        _activeScript = node;
        _scriptStatus.Text = "Checking…";
        _scriptBar.Visible = true;
        RunScriptCommand(ScriptCommand.Refresh);
    }

    private void ScriptChanged()
    {
        _scriptVersion++;
        _scriptDelay.Stop();
        _scriptDelay.Interval = _suggestions.Visible ? 35 : 220;
        _suggestions.Hide();
        _scriptPanel.Hide();
        _functions.Enabled = false;
        ClearScriptMarks();
        _scriptStatus.Text = "Checking…";
        _scriptDelay.Start();
    }

    private async void RunScriptCommand(ScriptCommand command)
    {
        if (_activeScript is not { } node) return;
        _scriptDelay.Stop();
        int version = ++_scriptVersion;
        int offset = ScriptArea.Caret.Offset;
        try
        {
            // Snapshot pending text on the UI thread. Reparse only changed scripts.
            var inputs = _rawFileNodes.Where(n => WaWScriptDocument.IsScript(n.FileName))
                .Select(n => (Node: n, Name: n.FileName, Text: n == node ? textEditorControlEx1.Text : n.RawFileContent ?? ""))
                .ToArray();
            var previous = _scripts;
            var providers = _scriptProviders.Values.SelectMany(p => p).ToArray();
            var result = await Task.Run(() =>
            {
                var scripts = new Dictionary<RawFileNode, WaWScriptDocument>();
                foreach (var input in inputs)
                {
                    if (previous.TryGetValue(input.Node, out var old) && old.Name == input.Name &&
                        input.Text.AsSpan().TrimEnd('\0').SequenceEqual(old.Text))
                        scripts[input.Node] = old;
                    else
                        scripts[input.Node] = new(input.Name, input.Text);
                }
                return (scripts, workspace: new WaWScriptWorkspace(scripts.Values.Concat(providers)));
            });
            if (IsDisposed || version != _scriptVersion || !result.scripts.TryGetValue(node, out var doc)) return;
            _scripts = result.scripts;
            var workspace = result.workspace;
            var issues = workspace.Check(doc);
            DisplayScriptInfo(doc, issues);
            if (command == ScriptCommand.Check)
            {
                ShowScriptResults($"Check · {doc.Name}   •   {_scriptStatus.Text}",
                    issues.OrderByDescending(i => i.Severity == WaWValidationSeverity.Error)
                        .Select(i => (IssueKind(i), new WaWScriptLocation(doc, i.ZoneOffset ?? 0, 0), i.ScriptReason ?? i.Message)));
                return;
            }
            if (command == ScriptCommand.Refresh || offset != ScriptArea.Caret.Offset) return;
            if (command is ScriptCommand.Complete or ScriptCommand.Suggest)
            {
                bool automatic = command == ScriptCommand.Suggest;
                if (!automatic || ScriptArea.Focused)
                    ShowSuggestions(workspace.Complete(doc, offset, automatic), offset, automatic);
                return;
            }
            if (workspace.Definition(doc, offset) is not { } definition)
            {
                _scriptStatus.Text = "No script definition here";
                _scriptStatus.ToolTipText = "Place the caret on a script function or include. Native and dynamic calls have no source definition.";
                return;
            }
            if (command == ScriptCommand.Definition)
                GoToScript(definition);
            else
            {
                var name = definition.Length == 0 ? definition.Document.Name :
                    definition.Document.Text.Substring(definition.Offset, definition.Length);
                var matches = workspace.References(definition).ToArray();
                if (matches.Length == 0) _scriptStatus.Text = "No references found";
                ShowScriptResults($"{matches.Length} references to {name}   •   {definition.Document.Name}",
                    matches.Select(m => ("Reference", m, m.Document.LineText(m.Offset))));
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed || version != _scriptVersion) return;
            _scriptStatus.Text = "Check failed";
            _scriptStatus.ToolTipText = ex.Message;
        }
    }

    private static string IssueKind(WaWValidationIssue issue) =>
        issue.Severity == WaWValidationSeverity.Incomplete ? "Unverified" : issue.Severity.ToString();

    private void ClearScriptMarks()
    {
        if (_scriptMarks.Count == 0) return;
        foreach (var mark in _scriptMarks) textEditorControlEx1.Document.MarkerStrategy.RemoveMarker(mark);
        _scriptMarks.Clear();
        ScriptArea.Invalidate();
    }

    private void DisplayScriptInfo(WaWScriptDocument doc, IReadOnlyList<WaWValidationIssue> issues)
    {
        _functions.ComboBox.BeginUpdate();
        _functions.Items.Clear();
        _functions.Items.Add($"Functions ({doc.Functions.Count})");
        foreach (var f in doc.Functions) _functions.Items.Add($"{f.Signature}   ·   line {doc.LineAt(f.Offset)}");
        _functions.SelectedIndex = 0;
        _functions.Enabled = doc.Functions.Count > 0;
        _functions.ComboBox.EndUpdate();
        UpdateCurrentFunction();
        ClearScriptMarks();
        int errors = issues.Count(i => i.Severity == WaWValidationSeverity.Error);
        int missing = issues.Count(i => i.Severity == WaWValidationSeverity.Incomplete);
        int warnings = issues.Count - errors - missing;
        _scriptStatus.Text = issues.Count == 0 ? "No issues found" : string.Join("  ·  ",
            new[] { errors > 0 ? errors == 1 ? "1 error" : $"{errors} errors" : null,
                warnings > 0 ? warnings == 1 ? "1 warning" : $"{warnings} warnings" : null,
                missing > 0 ? $"{missing} unverified" : null }.Where(s => s != null));
        _scriptStatus.ForeColor = errors > 0 ? ThemeManager.Error : issues.Count > 0 ? ThemeManager.Warning : ThemeManager.Success;
        _scriptStatus.ToolTipText = "Offline check of the current script. Select to see details. Dynamic calls require runtime verification.";
        foreach (var issue in issues.Take(300))
        {
            if (doc.Text.Length == 0) break;
            int start = Math.Clamp(issue.ZoneOffset ?? 0, 0, doc.Text.Length - 1);
            int end = start;
            while (end < doc.Text.Length && (char.IsAsciiLetterOrDigit(doc.Text[end]) || doc.Text[end] == '_')) end++;
            var marker = new TextMarker(start, Math.Max(1, end - start), TextMarkerType.WaveLine,
                issue.Severity == WaWValidationSeverity.Error ? ThemeManager.Error : ThemeManager.Warning)
                { ToolTip = issue.ScriptReason ?? issue.Message };
            textEditorControlEx1.Document.MarkerStrategy.AddMarker(marker);
            _scriptMarks.Add(marker);
        }
        ScriptArea.Invalidate();
    }

    private void UpdateCurrentFunction()
    {
        if (_activeScript == null || !_functions.Enabled || _functions.DroppedDown ||
            !_scripts.TryGetValue(_activeScript, out var doc)) return;
        int index = 0;
        int offset = ScriptArea.Caret.Offset;
        for (int i = 0; i < doc.Functions.Count && doc.Functions[i].Offset <= offset; i++)
            if (offset < doc.Functions[i].End) index = i + 1;
        if (_functions.Items.Count > index && _functions.SelectedIndex != index) _functions.SelectedIndex = index;
    }
}
