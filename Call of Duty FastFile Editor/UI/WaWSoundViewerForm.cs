using FastFileLib;
using Call_of_Duty_FastFile_Editor.Services;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWSoundViewerForm : Form
{
    public WaWSoundViewerForm(WaWAssetRange asset, WaWSoundPreviewSource preview, string? selectedAlias = null)
    {
        var sound = asset.Sound!;
        Text = $"Sound – {asset.Name?.TrimStart(',') ?? $"0x{asset.StartOffset:X}"}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1070, 500);
        MinimumSize = new Size(640, 300);

        string summary = sound.DeclaredCount == sound.Aliases.Count
            ? $"{sound.DeclaredCount:N0} {(sound.DeclaredCount == 1 ? "alias" : "aliases")}"
            : $"{sound.Aliases.Count:N0} of {sound.DeclaredCount:N0} aliases resolved • Array pointer 0x{sound.AliasArrayPointer:X8}";
        var header = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = $"{summary} • Zone offset 0x{asset.StartOffset:X}" };
        var aliases = new ListView
        {
            AccessibleName = "Sound aliases", Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = false, HideSelection = false, ShowItemToolTips = true, GridLines = true
        };
        foreach (var (column, width) in new (string, int)[]
        {
            ("#", 38), ("Alias", 172), ("Volume", 83), ("Pitch", 83), ("Source", 112),
            ("Audio file", 240), ("Zone bytes", 85), ("Flags", 86), ("Zone offset", 85)
        })
            aliases.Columns.Add(column, width);

        ListViewItem? selected = null;
        for (int i = 0; i < sound.Aliases.Count; i++)
        {
            var alias = sound.Aliases[i];
            var file = alias.File;
            bool namedReference = file?.Type == 1 && file.Name?.StartsWith(',') == true;
            string? audioPath = namedReference ? file!.Name![1..] : file?.Name;
            if (!string.IsNullOrEmpty(file?.Directory))
                audioPath = audioPath == null ? file.Directory : $"{file.Directory.TrimEnd('/', '\\')}/{audioPath.TrimStart('/', '\\')}";
            audioPath = audioPath?.Replace('\\', '/');
            var item = new ListViewItem([
                (i + 1).ToString(), alias.Name ?? "—", FormatRange(alias.VolumeMin, alias.VolumeMax),
                FormatRange(alias.PitchMin, alias.PitchMax),
                file?.Type switch
                {
                    1 => namedReference ? "Loaded reference" : "Loaded",
                    2 => "Streamed", 3 => "Primed", byte tag => $"Tag {tag}",
                    _ => alias.FilePointer == 0 ? "None" : "Unresolved"
                },
                audioPath ?? (alias.FilePointer != 0 && file == null ? $"Pointer 0x{alias.FilePointer:X8}" : "—"),
                file?.EmbeddedBytes?.ToString("N0") ?? "—", $"0x{alias.Flags:X8}", $"0x{alias.Offset:X}"
            ]) { ToolTipText = audioPath ?? "", Tag = (file, audioPath) };
            aliases.Items.Add(item);
            if (selected == null && selectedAlias != null && string.Equals(alias.Name, selectedAlias, StringComparison.OrdinalIgnoreCase))
                selected = item;
        }
        var player = new SoundPreviewPlayer();
        var play = new Button { Text = "Play", AutoSize = true, Enabled = false };
        var stop = new Button { Text = "Stop", AutoSize = true, Enabled = false };
        var export = new Button { Text = "Export MP3…", AutoSize = true, Enabled = false };
        var browse = new Button { Text = "Choose Sound Pack…", AutoSize = true, Enabled = false };
        var status = new Label { AutoSize = true, Margin = new Padding(6, 3, 6, 6) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        buttons.Controls.AddRange([play, stop, export, browse]);
        var playback = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 1, RowCount = 2 };
        playback.Controls.Add(buttons, 0, 0);
        playback.Controls.Add(status, 0, 1);
        var timer = new System.Windows.Forms.Timer { Interval = 150 };
        timer.Tick += (_, _) =>
        {
            if (!player.IsPlaying)
                StopPlayback();
        };
        FormClosing += (_, _) => StopPlayback();
        Disposed += (_, _) =>
        {
            timer.Dispose();
            player.Dispose();
        };
        aliases.SelectedIndexChanged += (_, _) =>
        {
            StopPlayback();
            var selection = SelectedAudio();
            var file = selection.File;
            browse.Enabled = file?.Type is 2 or 3;
            export.Enabled = play.Enabled = file?.EmbeddedBytes > 0 || browse.Enabled && selection.Path != null;
            status.Text = play.Enabled ? "" : "No audio available for this variant in the loaded zone.";
        };
        play.Click += (_, _) => PlaySelected();
        stop.Click += (_, _) => StopPlayback();
        export.Click += (_, _) => ExportSelected();
        aliases.DoubleClick += (_, _) => PlaySelected();
        aliases.KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Enter or Keys.Space && play.Enabled)
            {
                e.SuppressKeyPress = true;
                PlaySelected();
            }
        };
        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Title = "Choose a WaW Sound Pack", Filter = "Sound Packs (*.pak)|*.pak" };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                preview.SoundPackPath = dialog.FileName;
                PlaySelected();
            }
        };

        Controls.Add(aliases);
        Controls.Add(playback);
        Controls.Add(header);
        if ((selected ?? aliases.Items.Cast<ListViewItem>().FirstOrDefault()) is { } initial)
            Shown += (_, _) =>
            {
                initial.Selected = true;
                initial.Focused = true;
                initial.EnsureVisible();
            };

        (WaWSoundFile? File, string? Path) SelectedAudio() =>
            aliases.SelectedItems.Count == 1 && aliases.SelectedItems[0].Tag is ValueTuple<WaWSoundFile?, string?> selected
                ? selected : default;

        void PlaySelected()
        {
            var (file, audioPath) = SelectedAudio();
            if (!play.Enabled || file == null)
                return;
            StopPlayback();
            try
            {
                var (audio, source, _) = preview.ReadAudio(file, audioPath);
                status.Text = source;
                if (audio.IsEmpty)
                    return;
                player.Play(audio.Span);
                stop.Enabled = true;
                timer.Start();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
            {
                status.Text = ex.Message;
            }
        }

        void ExportSelected()
        {
            var (file, audioPath) = SelectedAudio();
            if (!export.Enabled || file == null)
                return;
            StopPlayback();
            try
            {
                var (audio, source, partial) = preview.ReadAudio(file, audioPath);
                status.Text = source;
                if (audio.IsEmpty)
                    return;

                string? aliasName = sound.Aliases[aliases.SelectedIndices[0]].Name ?? asset.Name;
                using var dialog = new SaveFileDialog
                {
                    Title = partial ? "Export Embedded MP3 Preview" : "Export Sound",
                    Filter = "MP3 audio (*.mp3)|*.mp3", DefaultExt = "mp3",
                    FileName = ExportFileName(audioPath ?? aliasName, partial)
                };
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                WriteMp3(dialog.FileName, audio.Span);
                status.Text = partial ? "Exported the embedded preview." : "Exported MP3.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                status.Text = ex.Message;
            }
        }

        void StopPlayback()
        {
            if (stop.Enabled)
                status.Text = "";
            timer.Stop();
            player.Stop();
            stop.Enabled = false;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ThemeManager.ApplyTheme(this);
    }

    private static string FormatRange(float min, float max) => min == max ? $"{min:G5}" : $"{min:G5}–{max:G5}";

    private static string ExportFileName(string? audioPath, bool partial)
    {
        string name = audioPath == null ? "sound" : audioPath[(audioPath.LastIndexOfAny(['/', '\\']) + 1)..];
        if (name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        foreach (char character in Path.GetInvalidFileNameChars())
            name = name.Replace(character, '_');
        name = name.Trim(',', ' ', '.');
        if (name.Length == 0)
            name = "sound";
        return partial ? $"{name}-preview.mp3" : $"{name}.mp3";
    }

    private static void WriteMp3(string path, ReadOnlySpan<byte> audio)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        bool ownsTemp = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                output.Write(audio);
            }
            File.Move(temp, path, overwrite: true);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp)
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
