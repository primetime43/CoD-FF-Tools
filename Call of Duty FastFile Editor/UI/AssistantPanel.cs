using FastFileLib.AI;

namespace Call_of_Duty_FastFile_Editor.UI;

internal enum AssistantAccess { ReadOnly, CurrentScript, Workspace }

internal sealed class AssistantPanel : UserControl
{
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox _scope = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly CheckBox _companions = new() { AutoSize = true };
    private readonly TextBox _prompt = new() { Multiline = true, Dock = DockStyle.Fill, AcceptsReturn = true,
        PlaceholderText = "Ask a question or describe a change…", ScrollBars = ScrollBars.Vertical };
    private readonly TextBox _answer = new() { Multiline = true, Dock = DockStyle.Fill, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly Button _send = new() { Text = "Send", AutoSize = true };
    private readonly Button _stop = new() { Text = "Stop", AutoSize = true, Enabled = false };
    private CancellationTokenSource? _request;
    public AssistantMode Mode => _mode.SelectedItem is AssistantMode mode ? mode : AssistantMode.Ask;
    public AssistantScope Scope => (AssistantScope)_scope.SelectedIndex;
    public bool IncludeSources => Scope == AssistantScope.Workspace && _companions.Checked;
    public string Prompt => _prompt.Text.Trim();
    public string Answer { set => _answer.Text = value.ReplaceLineEndings(); }

    public AssistantPanel(AssistantSettings settings, AssistantAccess access, int scriptCount, int companionCount,
        Func<AssistantPanel, CancellationToken, Task> send, Action close)
    {
        Dock = DockStyle.Right;
        Width = 350;
        AutoScroll = true;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8),
            ColumnCount = 2, RowCount = 8, MinimumSize = new Size(320, 415) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        foreach (var height in new[] { 32, 24, 34, 27, 58, 0, 92, 36 })
            layout.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        void Wide(Control control, int row)
        {
            layout.Controls.Add(control, 0, row);
            layout.SetColumnSpan(control, 2);
        }
        Wide(new Label { Text = $"{settings.Provider}  ·  {settings.Model}", Dock = DockStyle.Fill, AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft }, 0);
        layout.Controls.Add(new Label { Text = "Mode", AutoSize = true }, 0, 1);
        layout.Controls.Add(new Label { Text = "Script access", AutoSize = true }, 1, 1);
        _mode.FormattingEnabled = true;
        _mode.Format += (_, e) => e.Value = e.ListItem switch
        {
            AssistantMode.Ask => "Ask only",
            AssistantMode.Review => "Review first",
            _ => "Automatic"
        };
        if (access != AssistantAccess.ReadOnly) _mode.Items.Add(AssistantMode.Review);
        _mode.Items.Add(AssistantMode.Ask);
        if (access == AssistantAccess.Workspace) _mode.Items.Add(AssistantMode.Automatic);
        _scope.Items.AddRange(["Current script", "Selection only", $"Workspace ({scriptCount})"]);
        layout.Controls.Add(_mode, 0, 2);
        layout.Controls.Add(_scope, 1, 2);
        _companions.Text = companionCount == 0 ? "Add read-only scripts via Sources" :
            $"Include {companionCount} read-only scripts from Sources";
        Wide(_companions, 3);
        var note = new Label { Dock = DockStyle.Fill };
        Wide(note, 4);
        Wide(_answer, 5);
        Wide(_prompt, 6);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill };
        var hide = new Button { Text = "Close", AutoSize = true };
        buttons.Controls.AddRange([_send, _stop, hide]);
        Wide(buttons, 7);
        Controls.Add(layout);
        _mode.SelectedIndexChanged += (_, _) => Explain();
        _scope.SelectedIndexChanged += (_, _) => Explain();
        _mode.SelectedIndex = 0;
        _scope.SelectedIndex = 0;
        hide.Click += (_, _) => close();
        _stop.Click += (_, _) => _request?.Cancel();
        Disposed += (_, _) => _request?.Cancel();
        _send.Click += async (_, _) =>
        {
            if (Prompt.Length == 0) { _prompt.Focus(); return; }
            using var request = _request = new CancellationTokenSource();
            _mode.Enabled = _scope.Enabled = _companions.Enabled = _send.Enabled = _prompt.Enabled = false;
            _stop.Enabled = true;
            Answer = $"Waiting for {settings.Provider}…";
            try { await send(this, request.Token); }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                Answer = request.IsCancellationRequested ? "Stopped." : ex switch
                {
                    OperationCanceledException => "Request timed out. Try a smaller task.",
                    HttpRequestException => "Could not reach the provider. Check your connection.",
                    InvalidDataException or InvalidOperationException or ArgumentException => ex.Message,
                    _ => "Could not process the reply. Check that the model supports tool calls."
                };
            }
            finally
            {
                _request = null;
                if (!IsDisposed)
                {
                    _mode.Enabled = _scope.Enabled = _send.Enabled = _prompt.Enabled = true;
                    _stop.Enabled = false;
                    Explain();
                }
            }
        };
        ThemeManager.ApplyTheme(this);

        void Explain()
        {
            _companions.Visible = access == AssistantAccess.Workspace && Scope == AssistantScope.Workspace;
            _companions.Enabled = companionCount > 0;
            if (!_companions.Visible) _companions.Checked = false;
            string scope = Scope switch
            {
                AssistantScope.Selection => "the selection",
                AssistantScope.Workspace => "all scripts in this FastFile",
                _ => "this script"
            };
            note.Text = $"{settings.Provider} can read {scope} when you send. " + (Mode switch
            {
                AssistantMode.Ask => "No edits allowed.",
                AssistantMode.Automatic => "Edits apply without saving. Warnings require review.",
                _ when access == AssistantAccess.CurrentScript => "Review edits to the current script only.",
                _ => "Review the diff before applying edits."
            });
        }
    }
}
