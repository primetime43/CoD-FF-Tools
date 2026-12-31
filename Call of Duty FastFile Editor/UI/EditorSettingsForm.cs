using FastFileLib.AI;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class EditorSettingsForm : Form
{
    private readonly CheckBox _darkMode = new() { AutoSize = true, Text = "Dark Mode" };
    private readonly CheckBox _keepZone = new() { AutoSize = true, Text = "Keep Uncompressed Zone File" };
    private readonly CheckBox _enabled = new() { AutoSize = true, Text = "Enable AI assistant" };
    private readonly ComboBox _provider = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox _key = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill, MaxLength = 2048 };
    private readonly NumericUpDown _port = new() { Minimum = 1, Maximum = 65535, Width = 84, AccessibleName = "Local server port" };
    private readonly ComboBox _model = new() { Dock = DockStyle.Fill };
    private readonly Button _test = new() { Text = "Test key and list models", AutoSize = true };
    private readonly Label _status = new() { Dock = DockStyle.Fill };
    private CancellationTokenSource? _testing;
    public AssistantSettings Settings { get; private set; }

    public bool DarkMode => _darkMode.Checked;

    public EditorSettingsForm(AssistantSettings settings)
    {
        Settings = settings;
        Text = "Settings";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Padding = new Padding(16);
        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6, Padding = new Padding(0, 14, 0, 0) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var height in new[] { 36, 36, 38, 40, 46, 90 }) fields.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        var connection = new Panel { Dock = DockStyle.Fill };
        var local = new FlowLayoutPanel { Dock = DockStyle.Fill };
        local.Controls.AddRange([new Label { Text = "127.0.0.1  :", AutoSize = true, Margin = new Padding(0, 6, 0, 0) }, _port]);
        connection.Controls.AddRange([_key, local]);
        var connectionLabel = new Label { AutoSize = true };
        int row = 0;
        foreach (var (label, control) in new (Label, Control)[] { (new() { Text = "Provider" }, _provider),
            (connectionLabel, connection), (new() { Text = "Model ID" }, _model) })
        {
            label.AutoSize = true;
            label.Margin = new Padding(0, 7, 0, 0);
            fields.Controls.Add(label, 0, row);
            fields.Controls.Add(control, 1, row++);
        }
        fields.Controls.Add(_test, 1, row);
        fields.Controls.Add(_status, 0, ++row);
        fields.SetColumnSpan(_status, 2);
        var note = new Label { Dock = DockStyle.Fill };
        fields.Controls.Add(note, 0, ++row);
        fields.SetColumnSpan(note, 2);
        var save = new Button { Text = "Save", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var footer = EditorStyle.Actions(save, cancel);
        _darkMode.Checked = ThemeManager.Current == AppTheme.Dark;
        _keepZone.Checked = Properties.Settings.Default.KeepZoneFile;
        var options = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false
        };
        options.Controls.AddRange([_darkMode, _keepZone, _enabled]);
        Controls.AddRange([fields, options, footer]);
        AcceptButton = save;
        CancelButton = cancel;
        _provider.Items.AddRange(["OpenAI", "Anthropic (Claude)", "Ollama", "LM Studio"]);
        _port.ValueChanged += (_, _) =>
        {
            _model.Items.Clear();
            _model.Text = "";
            _status.Text = "Port changed. List models to check the local server.";
        };
        _provider.SelectedIndexChanged += (_, _) =>
        {
            bool isLocal = Provider.IsLocal();
            connectionLabel.Text = isLocal ? "Local server" : "API key";
            _key.Visible = !isLocal;
            local.Visible = isLocal;
            _test.Text = isLocal ? "List local models" : "Test key and list models";
            if (isLocal) _port.Value = settings.Provider == Provider && settings.LocalPort.HasValue
                ? settings.LocalPort.Value : Provider.DefaultPort();
            _key.Clear();
            _key.PlaceholderText = HasSavedKey ? "Saved • enter a new key to replace" : "Paste a provider API key";
            _model.Items.Clear();
            _model.Text = settings.Provider == Provider ? settings.Model : "";
            _status.Text = Provider switch
            {
                AssistantProvider.Ollama => "Start Ollama on this PC and download a model. Click List local models to connect.",
                AssistantProvider.LMStudio => "In LM Studio, load a model and start the server under Developer. Then list local models.",
                _ => "Enter a model ID that supports tools, or test your key to list models."
            };
            note.Text = isLocal
                ? "No API key needed. Choose a downloaded model that supports tools for script search and edits. Use a local-only server to keep data on this PC.\r\n\r\n" +
                  (settings.Enabled && !settings.Provider.IsLocal() ? "Saving this provider removes your saved cloud API key." :
                      "Windows protects saved chats. Use New chat to clear a conversation.")
                : "Send shares your prompt, selected scope and recent matching chat. API charges may apply. Testing only requests models.\r\n\r\n" +
                  "Windows protects your key and chats. Disabling removes the key. Use New chat to clear a saved conversation.";
        };
        _provider.SelectedIndex = (int)settings.Provider;
        _test.Click += async (_, _) =>
        {
            using var cancelTest = _testing = new CancellationTokenSource();
            fields.Enabled = save.Enabled = false;
            bool isLocal = Provider.IsLocal();
            _status.Text = isLocal ? "Connecting to the local server…" : "Checking key…";
            try
            {
                var client = isLocal ? new AssistantClient(Provider, localPort: (int)_port.Value) : new AssistantClient(Provider, GetKey());
                var models = await client.ListModelsAsync(cancelTest.Token);
                if (cancelTest.IsCancellationRequested) return;
                string previous = _model.Text;
                _model.Items.Clear();
                _model.Items.AddRange(models);
                _model.Text = previous;
                if (isLocal && models.Length == 1 && string.IsNullOrWhiteSpace(previous)) _model.SelectedIndex = 0;
                _status.Text = isLocal && models.Length == 0 ? "Connected. Download or load a local model, then list models again." :
                    $"{(isLocal ? "Connected" : "Key accepted")}. {models.Length} models listed. Choose one that supports tool calls.";
            }
            catch (Exception ex)
            {
                if (!cancelTest.IsCancellationRequested)
                    _status.Text = ex is InvalidOperationException or ArgumentException ? ex.Message : isLocal
                        ? "Could not list models. Check the server port and /v1/models support." : "Could not list models. Check your connection and key.";
            }
            finally
            {
                _testing = null;
                if (!IsDisposed) fields.Enabled = save.Enabled = true;
            }
        };
        save.Click += (_, _) =>
        {
            try
            {
                bool assistantChanged = _enabled.Checked != settings.Enabled || _enabled.Checked &&
                    (Provider != settings.Provider || _model.Text.Trim() != settings.Model ||
                     (Provider.IsLocal() ? (int)_port.Value != settings.LocalPort : _key.TextLength != 0));
                var next = !assistantChanged ? settings : !_enabled.Checked ? new AssistantSettings() :
                    Provider.IsLocal() ? AssistantSettings.CreateLocal(Provider, _model.Text, (int)_port.Value) :
                    AssistantSettings.Create(Provider, _model.Text.Trim(), GetKey());
                var preferences = Properties.Settings.Default;
                if (preferences.KeepZoneFile != _keepZone.Checked)
                {
                    bool original = preferences.KeepZoneFile;
                    preferences.KeepZoneFile = _keepZone.Checked;
                    try { preferences.Save(); }
                    catch { preferences.KeepZoneFile = original; throw; }
                }
                if (assistantChanged) next.Save();
                Settings = next;
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex is ArgumentException or InvalidOperationException ? ex.Message :
                    "Could not save settings. Check access to your local application data.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        _enabled.CheckedChanged += (_, _) => UpdateLayout();
        _enabled.Checked = settings.Enabled;
        UpdateLayout();
        FormClosed += (_, _) => _testing?.Cancel();
        ThemeManager.ApplyTheme(this);

        void UpdateLayout()
        {
            if (!_enabled.Checked) _testing?.Cancel();
            fields.Visible = _enabled.Checked;
            ClientSize = LogicalToDeviceUnits(new Size(540, _enabled.Checked ? 484 : 172));
        }
    }

    private AssistantProvider Provider => (AssistantProvider)_provider.SelectedIndex;
    private bool HasSavedKey => Settings.Enabled && Settings.Provider == Provider && !Provider.IsLocal();
    private string GetKey() => HasSavedKey && _key.TextLength == 0 ? Settings.GetKey() : _key.Text.Trim();
}
