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
    private readonly AssistantTranscript _answer = new();
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly AssistantChatStore _store;
    private readonly AssistantProvider _provider;
    private readonly Button _send = new() { Text = "Send", AutoSize = true };
    private readonly Button _stop = new() { Text = "Stop", AutoSize = true, Enabled = false };
    private CancellationTokenSource? _request;
    public AssistantMode Mode => _mode.SelectedItem is AssistantMode mode ? mode : AssistantMode.Ask;
    public AssistantScope Scope => (AssistantScope)_scope.SelectedIndex;
    public bool IncludeSources => Scope == AssistantScope.Workspace && _companions.Checked;
    public string Prompt => _prompt.Text.Trim();
    public bool Busy => _request != null;
    public IReadOnlyList<ChatTurn> History => _store.Chat.Turns.ToArray();

    public IProgress<string> StartReply(string script)
    {
        var current = _request;
        _answer.Start(script, Prompt, _provider);
        _status.Text = $"Waiting for {_provider.DisplayName()}…";
        return new Progress<string>(part =>
        {
            if (IsDisposed || current == null || current != _request || current.IsCancellationRequested) return;
            _status.Text = "Receiving reply…";
            _answer.Delta(part);
        });
    }

    public void FinishReply(ChatTurn turn)
    {
        _store.Add(turn);
        _answer.Render(_store, _provider);
        _status.Text = _store.Warning ?? "Chat saved on this PC";
        _prompt.Clear();
        _prompt.PlaceholderText = "Ask a follow-up…";
    }

    public void PrepareSelection(string action, string prompt)
    {
        if (Busy) return;
        _scope.SelectedIndex = (int)AssistantScope.Selection;
        _mode.SelectedItem = action == "Explain" ? AssistantMode.Ask : AssistantMode.Review;
        _prompt.Text = prompt;
        _prompt.SelectionStart = prompt.Length;
        _prompt.Focus();
        _status.Text = "Selection only  ·  Confirm with Send";
    }

    public AssistantPanel(AssistantSettings settings, AssistantAccess access, int scriptCount, int companionCount,
        AssistantChatStore store, Action<ScriptLink> navigate, Func<AssistantPanel, CancellationToken, Task> send, Action close)
    {
        _store = store;
        _provider = settings.Provider;
        Dock = DockStyle.Right;
        Width = 398;
        AutoScroll = true;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8),
            ColumnCount = 2, RowCount = 9, MinimumSize = new Size(320, 440) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        foreach (var height in new[] { 36, 21, 32, 26, 50, 0, 26, 80, 36 })
            layout.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        void Wide(Control control, int row)
        {
            layout.Controls.Add(control, 0, row);
            layout.SetColumnSpan(control, 2);
        }
        var header = new Panel { Dock = DockStyle.Fill };
        var reset = new Button { Text = "New chat", Dock = DockStyle.Right, Width = 88 };
        header.Controls.AddRange([new Label { Text = $"{settings.Provider.DisplayName()}  ·  {settings.Model}",
            Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft }, reset]);
        Wide(header, 0);
        reset.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Clear this provider's saved conversation for this FastFile?",
                "New chat", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            try
            {
                store.Clear();
                _answer.Render(store, _provider);
                _prompt.Clear();
                _status.Text = "New chat  ·  Ctrl+Enter to send";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _status.Text = "Could not clear the saved conversation.";
            }
        };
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
        Wide(_status, 6);
        Wide(_prompt, 7);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill };
        var hide = new Button { Text = "Close", AutoSize = true };
        buttons.Controls.AddRange([_send, _stop, hide]);
        Wide(buttons, 8);
        Controls.Add(layout);
        _mode.SelectedIndexChanged += (_, _) => Explain();
        _scope.SelectedIndexChanged += (_, _) => Explain();
        _mode.SelectedIndex = 0;
        _scope.SelectedIndex = 0;
        hide.Click += (_, _) => close();
        _stop.Click += (_, _) => _request?.Cancel();
        _answer.Navigate += link => { if (!Busy) navigate(link); };
        _prompt.KeyDown += (_, e) =>
        {
            if (e.KeyData != (Keys.Control | Keys.Enter)) return;
            e.SuppressKeyPress = true;
            _send.PerformClick();
        };
        Disposed += (_, _) => _request?.Cancel();
        _send.Click += async (_, _) =>
        {
            if (Prompt.Length == 0) { _prompt.Focus(); return; }
            using var request = _request = new CancellationTokenSource();
            reset.Enabled = _mode.Enabled = _scope.Enabled = _companions.Enabled = _send.Enabled = _prompt.Enabled = false;
            _stop.Enabled = true;
            try { await send(this, request.Token); }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                _answer.Render(store, _provider);
                _status.Text = request.IsCancellationRequested ? "Stopped." : "Request failed";
                _answer.Delta(request.IsCancellationRequested ? "Stopped. No changes applied.\n\n" : (ex switch
                {
                    OperationCanceledException => "Request timed out. Try a smaller task.",
                    HttpRequestException => "Could not reach the provider. Check your connection.",
                    InvalidDataException or InvalidOperationException or ArgumentException => ex.Message,
                    _ => "Could not process the reply. Check that the model supports tool calls."
                }) + "\n\n");
            }
            finally
            {
                _request = null;
                if (!IsDisposed)
                {
                    reset.Enabled = _mode.Enabled = _scope.Enabled = _send.Enabled = _prompt.Enabled = true;
                    _stop.Enabled = false;
                    Explain();
                }
            }
        };
        ThemeManager.ApplyTheme(this);
        Load += (_, _) => _answer.Render(store, _provider);
        _status.Text = "Chats saved on this PC  ·  Ctrl+Enter to send";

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
            string destination = _provider.IsLocal() ? $"127.0.0.1:{settings.LocalPort}" : _provider.DisplayName();
            note.Text = $"Send shares {scope} and recent chat in this scope with {destination}. " + (Mode switch
            {
                AssistantMode.Ask => "No edits allowed.",
                AssistantMode.Automatic => "Edits apply without saving. Warnings require review.",
                _ when access == AssistantAccess.CurrentScript => "Review edits to the current script only.",
                _ => "Review the diff before applying edits."
            });
        }
    }
}
