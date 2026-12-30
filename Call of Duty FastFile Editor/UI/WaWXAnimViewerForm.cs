using FastFileLib;
using Call_of_Duty_FastFile_Editor.IO;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed partial class WaWXAnimViewerForm : Form
{
    public WaWXAnimViewerForm(WaWAssetRange asset, WaWXAnimModelSource current, IReadOnlyList<WaWXAnimModelSource> previous,
        IReadOnlyList<string> recentPaths, Action<WaWXAnimModelSource> rememberSource, RecentFiles? dependencyFolders = null)
    {
        Text = $"XAnim – {asset.Name ?? $"0x{asset.StartOffset:X}"}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(900, 590);
        MinimumSize = new Size(650, 410);
        if (current.Iw4Models == null && asset.Name is { Length: > 1 } name && name[0] == ',')
            ResolveReference(asset, current, previous, recentPaths, rememberSource, dependencyFolders);
        else
            ShowClip(asset, current, previous, recentPaths, rememberSource, dependencyFolders);
    }

    private void ShowClip(WaWAssetRange asset, WaWXAnimModelSource current, IReadOnlyList<WaWXAnimModelSource> previous,
        IReadOnlyList<string> recentPaths, Action<WaWXAnimModelSource> rememberSource, RecentFiles? dependencyFolders)
    {
        var animation = asset.Animation!;
        var header = new Label
        {
            AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(8),
            Text = $"{animation.FrameCount:N0} frames • {FormatRate(animation)} • {FormatTime(animation.Duration)}" +
                $" • {(animation.Loops ? "Looping" : "One-shot")}" +
                $" • Zone offset 0x{asset.StartOffset:X}"
        };
        var markers = CreateList("Event markers", ("Notetrack", 175), ("Frame", 78), ("Time", 80), ("Script ID", 80));
        foreach (var marker in animation.Notifies)
        {
            double? frame = marker.Frame(animation.FrameCount);
            double? elapsed = animation.Duration is double duration && frame != null ? marker.NormalizedTime * duration : null;
            markers.Items.Add(new ListViewItem([marker.Name ?? "—", frame?.ToString("0.##") ?? "—",
                FormatTime(elapsed), marker.ScriptString.ToString()]) { Tag = marker });
        }

        var position = new Label { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(8, 3, 0, 0) };
        var slider = new TrackBar
        {
            Dock = DockStyle.Top, AccessibleName = "Animation frame", Maximum = Math.Max(1, (int)animation.FrameCount),
            TickStyle = TickStyle.None, SmallChange = 1, LargeChange = Math.Max(1, animation.FrameCount / 10),
            Enabled = animation.FrameCount > 0, AutoSize = false, Height = 30
        };
        var ticks = new Panel { Dock = DockStyle.Top, Height = 8 };
        ticks.Paint += (_, e) =>
        {
            if (animation.FrameCount == 0 || ticks.ClientSize.Width <= 24)
                return;
            using var pen = new Pen(SystemColors.Highlight, 2);
            foreach (var marker in animation.Notifies)
            {
                if (marker.Frame(animation.FrameCount) == null)
                    continue;
                float x = 12 + marker.NormalizedTime * (ticks.ClientSize.Width - 24);
                e.Graphics.DrawLine(pen, x, 0, x, ticks.ClientSize.Height);
            }
        };
        slider.ValueChanged += (_, _) => UpdatePosition();
        markers.DoubleClick += (_, _) => JumpToMarker();
        markers.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && JumpToMarker())
                e.SuppressKeyPress = true;
        };

        if (animation.IsEventOnly)
        {
            header.Text += " • Events only";
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            var play = new Button { Text = "Play", AutoSize = true };
            bar.Controls.Add(play);
            bar.Controls.Add(new Label { Text = "This clip has event markers and no bone or root movement.",
                Anchor = AnchorStyles.Left, AutoSize = true });
            var stop = WaWXAnimPlayback.AttachClock(this, slider, animation, play);
            markers.MouseDown += (_, _) => stop();
            markers.KeyDown += (_, _) => stop();
            slider.ValueChanged += (_, _) =>
            {
                foreach (ListViewItem row in markers.Items)
                    row.Selected = row.Tag is WaWXAnimNotify marker &&
                        Math.Round(marker.NormalizedTime * (double)animation.FrameCount, MidpointRounding.AwayFromZero) == slider.Value;
            };
            Controls.Add(markers);
            Controls.Add(bar);
        }
        else
        {
            Controls.Add(CreateTracks());
        }
        Controls.Add(ticks);
        Controls.Add(slider);
        Controls.Add(position);
        Controls.Add(header);
        UpdatePosition();

        TabControl CreateTracks()
        {
            var details = new SplitContainer
            {
                Dock = DockStyle.Fill, Width = 840, SplitterDistance = 340
            };
            details.Panel2.Controls.Add(markers);
            details.Panel2.Controls.Add(SectionTitle("Event markers", animation.Notifies.Count, animation.NotifyCount));
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var preview = new TabPage("Preview");
            var playback = new WaWXAnimPlayback(asset.Name ?? "", animation, current, previous, recentPaths, rememberSource, slider,
                dependencyFolders) { Dock = DockStyle.Fill };
            preview.Controls.Add(playback);
            if (animation.BoneCount == 0 && playback.Pose is { HasRootMotion: true } pose)
            {
                header.Text += " • Root motion only";
                var samples = CreateList("Root motion", ("Frame", 54), ("X", 65), ("Y", 65), ("Z", 65), ("Yaw", 65));
                samples.VirtualMode = true;
                samples.RetrieveVirtualItem += (_, e) =>
                {
                    var sample = pose.SampleRoot(e.ItemIndex);
                    var p = sample.Translation;
                    string yaw = sample.Rotation is { } q ? $"{Math.IEEERemainder(360 * Math.Atan2(q.Z, q.W) / Math.PI, 360):0.##}°" : "—";
                    e.Item = new ListViewItem([e.ItemIndex.ToString(), p?.X.ToString("0.###") ?? "—",
                        p?.Y.ToString("0.###") ?? "—", p?.Z.ToString("0.###") ?? "—", yaw]);
                };
                samples.VirtualListSize = animation.FrameCount + 1;
                samples.ItemActivate += (_, _) =>
                {
                    if (samples.SelectedIndices.Count != 1) return;
                    slider.Value = samples.SelectedIndices[0];
                    tabs.SelectedTab = preview;
                };
                details.Panel1.Controls.Add(samples);
                details.Panel1.Controls.Add(SectionTitle("Root samples", samples.VirtualListSize, samples.VirtualListSize));
            }
            else
            {
                var bones = CreateList("Bone tracks", ("Track", 55), ("Bone", 175), ("Script ID", 80));
                for (int i = 0; i < animation.Bones.Count; i++)
                {
                    var bone = animation.Bones[i];
                    bones.Items.Add(new ListViewItem([i.ToString(), bone.Name ?? "—", bone.ScriptString.ToString()]));
                }
                details.Panel1.Controls.Add(bones);
                details.Panel1.Controls.Add(SectionTitle("Bone tracks", animation.Bones.Count, animation.BoneCount));
            }
            var tracks = new TabPage("Tracks");
            tracks.Controls.Add(details);
            tabs.TabPages.Add(preview);
            tabs.TabPages.Add(tracks);
            tabs.Deselected += (_, e) =>
            {
                if (e.TabPage == preview)
                    playback.StopPlayback();
            };
            return tabs;
        }

        void UpdatePosition()
        {
            double? elapsed = animation.Duration != null ? slider.Value / (double)animation.FrameRate : null;
            position.Text = $"Frame {slider.Value:N0} / {animation.FrameCount:N0} • {FormatTime(elapsed)}";
        }

        bool JumpToMarker()
        {
            if (markers.SelectedItems.Count != 1 || markers.SelectedItems[0].Tag is not WaWXAnimNotify marker ||
                marker.Frame(animation.FrameCount) is not double frame)
                return false;
            slider.Value = (int)Math.Round(frame, MidpointRounding.AwayFromZero);
            return true;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ThemeManager.ApplyTheme(this);
    }

    private static string FormatRate(WaWXAnim animation) => animation.Duration != null ? $"{animation.FrameRate:0.##} fps" : "— fps";
    private static string FormatTime(double? time) => time is double seconds ? $"{seconds:0.000} s" : "—";

    private static Label SectionTitle(string name, int resolved, int declared) => new()
    {
        Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6),
        Text = resolved == declared ? $"{name} ({resolved:N0})" : $"{name} ({resolved:N0} of {declared:N0})"
    };

    private static ListView CreateList(string name, params (string Title, int Width)[] columns)
    {
        var list = new ListView
        {
            AccessibleName = name, Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = false, GridLines = true, HideSelection = false
        };
        foreach (var (title, width) in columns)
            list.Columns.Add(title, width);
        return list;
    }
}
