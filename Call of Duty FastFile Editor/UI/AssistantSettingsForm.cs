using FastFileLib.AI;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class AssistantSettingsForm : Form
{
    private readonly CheckBox _enabled = new() { AutoSize = true, Text = "Enable AI assistant" };
    private readonly ComboBox _provider = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox _key = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill, MaxLength = 2048 };
    private readonly ComboBox _model = new() { Dock = DockStyle.Fill };
    private readonly Button _test = new() { Text = "Test key and list models", AutoSize = true };
    private readonly Label _status = new() { Dock = DockStyle.Fill };
    private CancellationTokenSource? _testing;
    public AssistantSettings Settings { get; private set; }

    public AssistantSettingsForm(AssistantSettings settings)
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
        int row = 0;
        foreach (var (label, control) in new (string, Control)[] { ("Provider", _provider), ("API key", _key), ("Model ID", _model) })
        {
            fields.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 7, 0, 0) }, 0, row);
            fields.Controls.Add(control, 1, row++);
        }
        fields.Controls.Add(_test, 1, row);
        fields.Controls.Add(_status, 0, ++row);
        fields.SetColumnSpan(_status, 2);
        var note = new Label { Dock = DockStyle.Fill, Text =
            "Send shares your prompt and the script scope you choose with the provider. API charges may apply. " +
            "Testing only requests the model list.\r\n\r\nThe key is protected for your Windows account. Turning this off and saving removes the saved key." };
        fields.Controls.Add(note, 0, ++row);
        fields.SetColumnSpan(note, 2);
        var save = new Button { Text = "Save", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 35, FlowDirection = FlowDirection.RightToLeft };
        footer.Controls.AddRange([cancel, save]);
        _enabled.Dock = DockStyle.Top;
        Controls.AddRange([fields, _enabled, footer]);
        AcceptButton = save;
        CancelButton = cancel;
        _provider.Items.AddRange(["OpenAI", "Anthropic (Claude)"]);
        _provider.SelectedIndexChanged += (_, _) =>
        {
            _key.Clear();
            _key.PlaceholderText = HasSavedKey ? "Saved • enter a new key to replace" : "Paste a provider API key";
            _model.Items.Clear();
            _model.Text = HasSavedKey ? settings.Model : "";
            _status.Text = "Enter a model ID that supports tools, or test your key to list models.";
        };
        _provider.SelectedIndex = (int)settings.Provider;
        _test.Click += async (_, _) =>
        {
            using var cancelTest = _testing = new CancellationTokenSource();
            fields.Enabled = save.Enabled = false;
            _status.Text = "Checking key…";
            try
            {
                var models = await new AssistantClient(Provider, GetKey()).ListModelsAsync(cancelTest.Token);
                if (cancelTest.IsCancellationRequested) return;
                _model.Items.Clear();
                _model.Items.AddRange(models);
                _status.Text = $"Key accepted. {models.Length} models listed. Choose one that supports tool calls.";
            }
            catch (Exception ex)
            {
                if (!cancelTest.IsCancellationRequested)
                    _status.Text = ex is InvalidOperationException or ArgumentException ? ex.Message : "Could not list models. Check your connection and key.";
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
                var next = _enabled.Checked ? AssistantSettings.Create(Provider, _model.Text.Trim(), GetKey()) : new();
                next.Save();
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
            ClientSize = new Size(510, _enabled.Checked ? 406 : 108);
        }
    }

    private AssistantProvider Provider => (AssistantProvider)_provider.SelectedIndex;
    private bool HasSavedKey => Settings.Enabled && Settings.Provider == Provider;
    private string GetKey() => HasSavedKey && _key.TextLength == 0 ? Settings.GetKey() : _key.Text.Trim();
}
