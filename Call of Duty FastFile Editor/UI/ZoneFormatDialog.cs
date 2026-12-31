using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class ZoneFormatDialog : Form
{
    private static readonly GameVersion[] Games = [GameVersion.WaW, GameVersion.CoD4, GameVersion.MW2];
    private readonly ComboBox _game = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox _platform = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };

    public GameVersion Game => Games[_game.SelectedIndex];
    public Platform Platform => (Platform)_platform.SelectedItem!;

    public ZoneFormatDialog(string path, string action)
    {
        var detected = FastFileInfo.DetectZoneFormat(path);
        Text = $"{action} zone";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(12), Dock = DockStyle.Fill };
        Controls.Add(layout);
        var hint = new Label
        {
            AutoSize = true,
            Text = detected.Game == GameVersion.Unknown
                ? "Game unknown. Choose the original game and platform."
                : $"Suggested for this zone  ·  {detected.Game} / {detected.Platform}",
            Margin = new Padding(3, 3, 3, 10)
        };
        layout.Controls.Add(hint, 0, 0);
        layout.SetColumnSpan(hint, 2);
        layout.Controls.Add(new Label { Text = "Game", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(_game, 1, 1);
        layout.Controls.Add(new Label { Text = "Platform", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(_platform, 1, 2);
        _game.Width = 285;
        _game.Items.AddRange(["World at War (CoD5)", "Call of Duty 4 (Modern Warfare)", "Modern Warfare 2"]);
        _game.SelectedIndex = Array.IndexOf(Games, detected.Game);
        _platform.Items.AddRange(Enum.GetValues<Platform>().Cast<object>().ToArray());
        _platform.SelectedItem = detected.Platform;

        var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
        var ok = new Button { Text = action, AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([ok, cancel]);
        layout.Controls.Add(buttons, 1, 3);
        AcceptButton = ok;
        CancelButton = cancel;
        void ValidateChoice() => ok.Enabled = _game.SelectedIndex >= 0 && _platform.SelectedIndex >= 0 &&
            !(Game == GameVersion.MW2 && Platform == FastFileLib.Platform.Wii);
        _game.SelectedIndexChanged += (_, _) => ValidateChoice();
        _platform.SelectedIndexChanged += (_, _) => ValidateChoice();
        ValidateChoice();
        ThemeManager.ApplyTheme(this);
    }
}
