using FastFileLib;
using Call_of_Duty_FastFile_Editor.Services;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWSoundViewerForm : Form
{
    public WaWSoundViewerForm(WaWAssetRange asset, WaWSoundPreviewSource preview, string? selectedAlias = null,
        Func<WaWAssetRange, int, WaWSoundAlias, WaWAssetRange>? apply = null)
    {
        var sound = asset.Sound;
        bool wii = preview.Target == Platform.Wii;
        bool xbox = preview.Target == Platform.Xbox360;
        string extension = preview.Extension;
        string format = extension.ToUpperInvariant();
        string? listName = string.IsNullOrEmpty(asset.Name) ? null : asset.Name;
        Text = $"Sound – {listName?.TrimStart(',') ?? $"0x{asset.StartOffset:X}"}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1070, 500);
        MinimumSize = new Size(640, 300);

        string summary = sound == null ? "Loaded sound" : sound.DeclaredCount == sound.Aliases.Count
            ? $"{sound.DeclaredCount:N0} {(sound.DeclaredCount == 1 ? "alias" : "aliases")}"
            : $"{sound.Aliases.Count:N0} of {sound.DeclaredCount:N0} aliases resolved • Array pointer 0x{sound.AliasArrayPointer:X8}";
        var header = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = $"{summary} • Zone offset 0x{asset.StartOffset:X}" };
        var aliases = new ListView
        {
            AccessibleName = sound == null ? "Loaded sound" : "Sound aliases", Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = false, HideSelection = false, ShowItemToolTips = true, GridLines = true
        };
        (string Name, int Width)[] columns = sound == null
            ? [("Audio file", 340), ("Zone bytes", 110), ("Audio offset", 110), ("Table words", 100), ("Table offset", 110)]
            : wii
            ? [("#", 38), ("Alias / list name", 172), ("Volume", 112), ("Pitch", 112), ("Source", 112), ("Audio file", 240),
                ("Zone bytes", 85), ("Zone offset", 90), ("Distance", 120)]
            : [
                ("#", 38), ("Alias / list name", 172), ("Volume", 83), ("Pitch", 83), ("Source", 112),
                ("Audio file", 240), ("Zone bytes", 85), ("Flags", 86), ("Zone offset", 85),
                ("Distance", 120), ("Probability", 85), ("Reverb send", 90)
            ];
        if (preview.IsIw4 && sound != null) columns[^1] = ("Audio format", 190);
        foreach (var (column, width) in columns)
            aliases.Columns.Add(column, width);

        if (preview.IsIw4 && sound != null)
            foreach (var column in new[] { "Mixer group", "Min velocity", "Start delay", "Volume curve", "Speaker map", "Envelope", "LFE", "Center" })
                aliases.Columns.Add(column, 130);

        ListViewItem? selected = null;
        if (asset.LoadedSound is { } loaded)
        {
            var file = new WaWSoundFile(1, null, loaded.Name, loaded.EmbeddedBytes) { EmbeddedOffset = loaded.EmbeddedOffset, Loaded = loaded };
            string? path = WaWSoundPreviewSource.GetAudioPath(file);
            aliases.Items.Add(new ListViewItem([path ?? loaded.Name ?? "—", loaded.EmbeddedBytes?.ToString("N0") ?? "—",
                loaded.EmbeddedOffset is int data ? $"0x{data:X}" : "—", loaded.TableCount.ToString("N0"),
                loaded.TableOffset is int table ? $"0x{table:X}" : "—"]) { Tag = (file, path) });
        }
        for (int i = 0; sound != null && i < sound.Aliases.Count; i++)
        {
            var alias = sound.Aliases[i];
            var file = alias.File;
            bool namedReference = file?.Type == 1 && file.Name?.StartsWith(',') == true;
            string? audioPath = WaWSoundPreviewSource.GetAudioPath(file);
            string source = file?.Type switch
            {
                1 => namedReference ? "Loaded reference" : "Loaded",
                2 => "Streamed", 3 => "Primed", byte tag => $"Tag {tag}",
                _ => alias.FilePointer == 0 ? "None" : "Unresolved"
            };
            string path = file?.Iw4Stream is { } range ? $"Archive {range.Archive} • 0x{range.Offset:X} + {range.Length:N0} bytes (inferred)" :
                audioPath ?? (alias.FilePointer != 0 && file == null ? $"Pointer 0x{alias.FilePointer:X8}" : "—");
            string aliasName = alias.Name ?? listName ?? "—";
            string bytes = file?.EmbeddedBytes?.ToString("N0") ?? "—";
            string offset = $"0x{alias.Offset:X}";
            string distance = FormatRange(alias.DistanceMin, alias.DistanceMax);
            string[] cells = wii
                ? [(i + 1).ToString(), aliasName, FormatRange(alias.VolumeMin, alias.VolumeMax),
                    FormatRange(alias.PitchMin, alias.PitchMax), source, path, bytes, offset, distance]
                : [(i + 1).ToString(), aliasName, FormatRange(alias.VolumeMin, alias.VolumeMax),
                    FormatRange(alias.PitchMin, alias.PitchMax), source, path, bytes, $"0x{alias.Flags:X8}", offset,
                    distance, alias.Probability.ToString("R"), preview.IsIw4 ? FormatIw4(file) : alias.ReverbSend.ToString("R")];
            var item = new ListViewItem(cells) { ToolTipText = audioPath ?? "", Tag = (file, audioPath) };
            if (preview.IsIw4 && alias.Iw4Details is { } details)
            {
                static string Reference(string? name, int raw) => name ?? (raw == 0 ? "—" : $"0x{raw:X8}");
                item.SubItems.Add(Reference(details.MixerGroup.Result, details.MixerGroup.Raw));
                item.SubItems.Add(details.VelocityMin.ToString("R"));
                item.SubItems.Add(alias.StartDelay.ToString());
                item.SubItems.Add(Reference(details.Curve.Result?.GetDisplayName, details.Curve.Raw));
                item.SubItems.Add(Reference(details.Speakers.Result?.Name.Result, details.Speakers.Raw));
                item.SubItems.Add(FormatRange(alias.EnvelopeMin, alias.EnvelopeMax));
                item.SubItems.Add(alias.LfePercentage.ToString("R"));
                item.SubItems.Add(alias.CenterPercentage.ToString("R"));
            }
            aliases.Items.Add(item);
            if (selected == null && selectedAlias != null && string.Equals(alias.Name, selectedAlias, StringComparison.OrdinalIgnoreCase))
                selected = item;
        }
        static string FormatIw4(WaWSoundFile? file)
        {
            if (file?.Loaded?.Pcm is { } pcm)
                return $"{pcm.Rate} Hz • {pcm.Channels} ch • {pcm.Bits}-bit PCM";
            if (file?.Loaded?.HeaderWords is not [var timing, var rate] || file.EmbeddedBytes is not > 0) return "—";
            return $"{rate >> 16} Hz • {timing & 0xFFFF} ch • {timing >> 16} ms";
        }

        var player = new SoundPreviewPlayer();
        var timer = new System.Windows.Forms.Timer { Interval = 150 };
        var play = new Button { Text = "Play", AutoSize = true, Enabled = false };
        var stop = new Button { Text = "Stop", AutoSize = true, Enabled = false };
        var export = new Button { Text = $"Export {format}…", AutoSize = true, Enabled = false };
        var browse = new Button { Text = "Choose Sound Pack…", Visible = preview.SupportsPacks, AutoSize = true, Enabled = false };
        var status = new Label { AutoSize = true, Margin = new Padding(6, 3, 6, 6) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        if (apply != null && sound != null)
        {
            var edit = new Button { Text = "Edit variant…", AutoSize = true, Enabled = false };
            buttons.Controls.Add(edit);
            aliases.SelectedIndexChanged += (_, _) => edit.Enabled = aliases.SelectedIndices.Count == 1;
            edit.Click += (_, _) =>
            {
                StopPlayback();
                int index = aliases.SelectedIndices[0];
                var current = asset.Sound!.Aliases[index];
                (string Label, float Value)[] fields =
                [
                    ("Minimum volume (0–1)", current.VolumeMin), ("Maximum volume (0–1)", current.VolumeMax),
                    ("Minimum pitch", current.PitchMin), ("Maximum pitch", current.PitchMax),
                    ("Minimum distance", current.DistanceMin), ("Maximum distance", current.DistanceMax),
                    ("Probability (0–1)", current.Probability), ("Reverb send (0–1)", current.ReverbSend)
                ];
                string hint = wii
                    ? "Wii rounds volume down to 1/32768 and pitch down to 1/4096. Preview plays the original clip."
                    : "The game applies mix settings. Audio files stay unchanged.";
                using var dialog = new WaWValueEditDialog($"{Text} – Variant {index + 1}", hint,
                    wii ? fields[..6] : fields, v => asset = apply(asset, index, current with
                    {
                        VolumeMin = v[0], VolumeMax = v[1], PitchMin = v[2], PitchMax = v[3],
                        DistanceMin = v[4], DistanceMax = v[5],
                        Probability = wii ? current.Probability : v[6], ReverbSend = wii ? current.ReverbSend : v[7]
                    }));
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var updated = asset.Sound!.Aliases[index];
                var cells = aliases.Items[index].SubItems;
                cells[2].Text = FormatRange(updated.VolumeMin, updated.VolumeMax);
                cells[3].Text = FormatRange(updated.PitchMin, updated.PitchMax);
                cells[wii ? 8 : 9].Text = FormatRange(updated.DistanceMin, updated.DistanceMax);
                if (!wii)
                {
                    cells[10].Text = updated.Probability.ToString("R");
                    cells[11].Text = updated.ReverbSend.ToString("R");
                }
                status.Text = "Variant updated. Use File > Save to keep the changes.";
            };
        }
        buttons.Controls.AddRange([play, stop, export, browse]);
        var playback = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 1, RowCount = 2 };
        playback.Controls.Add(buttons, 0, 0);
        playback.Controls.Add(status, 0, 1);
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
            browse.Enabled = preview.SupportsPacks && file?.Type is 2 or 3;
            export.Enabled = file?.EmbeddedBytes > 0 || browse.Enabled && (selection.Path != null || file?.Iw4Stream != null);
            play.Enabled = !xbox && export.Enabled;
            status.Text = file?.Iw4Stream != null && preview.SoundPackPath == null ? "Select the matching MW2 PS3 sound archive to preview this inferred range." :
                !export.Enabled ? file?.Type is 2 or 3
                    ? "External audio stream. No embedded audio is available for this variant."
                    : "No audio available for this variant in the loaded zone."
                : xbox ? "Export the original XMA audio to play it in an XMA-compatible player."
                : !preview.SupportsPacks && file?.Type == 3 ? "Embedded preview only. The full stream is external." : "";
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
            using var dialog = preview.CreatePackDialog();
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
                player.Play(audio.Span, extension == "wav");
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

                string? aliasName = sound?.Aliases[aliases.SelectedIndices[0]].Name ?? asset.Name;
                using var dialog = new SaveFileDialog
                {
                    Title = partial ? "Export Embedded Preview" : "Export Sound",
                    Filter = $"{format} audio (*.{extension})|*.{extension}", DefaultExt = extension,
                    FileName = WaWSoundExporter.ExportFileName(audioPath ?? aliasName, partial, extension)
                };
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                WaWSoundExporter.WriteAudio(dialog.FileName, audio.Span, overwrite: true);
                status.Text = partial ? "Exported the embedded preview." : $"Exported {format}.";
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
}
