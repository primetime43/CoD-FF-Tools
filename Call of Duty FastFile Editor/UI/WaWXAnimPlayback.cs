using System.Diagnostics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWXAnimPlayback : UserControl
{
    private sealed record ModelChoice(WaWXAnimModelSource.Model Model, WaWXAnimRig Rig, int TrackCount,
        WaWXAnimModelSource Source, bool Suggested)
    {
        public override string ToString() => Rig.MatchedTrackCount == TrackCount ? Model.Name :
            $"{Model.Name} ({Rig.MatchedTrackCount}/{TrackCount} tracks)";
    }

    public WaWXAnimPlayback(string clipName, WaWXAnim animation, WaWXAnimModelSource current, WaWXAnimModelSource? previous,
        IReadOnlyList<string> recentPaths, Action<WaWXAnimModelSource> rememberSource, TrackBar slider)
    {
        var pose = animation.DecodePose(current.Zone, out string? error);
        if (pose == null)
        {
            Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = error });
            return;
        }

        var view = new WaWXAnimPreview(pose, animation.FrameCount) { Dock = DockStyle.Fill };
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        var play = new Button { Text = "Play", AutoSize = true, Enabled = false };
        var models = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = 218, AccessibleName = "Compatible XModel"
        };
        var browse = new Button { Text = "Add Model File…", AutoSize = true };
        var direction = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 104, AccessibleName = "Preview view" };
        direction.Items.AddRange(["Isometric", "Front (XZ)", "Side (YZ)", "Top (XY)"]);
        direction.SelectedIndex = 0;
        var root = new CheckBox { Text = "Root motion", AutoSize = true, Checked = pose.HasRootMotion, Enabled = pose.HasRootMotion,
            Anchor = AnchorStyles.Left };
        var follow = new CheckBox { Text = "Follow root", AutoSize = true, Checked = true, Enabled = false,
            Anchor = AnchorStyles.Left };
        var bones = new CheckBox { Text = "Bones", AutoSize = true, Enabled = false, Anchor = AnchorStyles.Left };
        var otherModels = new CheckBox { Text = "Other bone matches", AutoSize = true, Anchor = AnchorStyles.Left, Visible = false };
        var choices = new List<ModelChoice>();
        var status = new Label { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6) };
        toolbar.Controls.AddRange([play, models, browse, direction, root, follow, bones, otherModels]);
        Controls.Add(view);
        Controls.Add(toolbar);
        Controls.Add(status);

        var clock = new Stopwatch();
        var timer = new System.Windows.Forms.Timer { Interval = 16 };
        float startFrame = 0;
        Disposed += (_, _) => timer.Dispose();
        slider.ValueChanged += (_, _) => view.SetFrame(slider.Value);
        slider.MouseDown += (_, _) => StopPlayback();
        slider.KeyDown += (_, _) => StopPlayback();
        VisibleChanged += (_, _) =>
        {
            if (!Visible)
                StopPlayback();
        };
        timer.Tick += (_, _) =>
        {
            float frame = startFrame + (float)(clock.Elapsed.TotalSeconds * animation.FrameRate);
            if (frame >= slider.Maximum)
            {
                if (animation.Loops)
                    frame %= slider.Maximum;
                else
                {
                    slider.Value = slider.Maximum;
                    view.SetFrame(slider.Value);
                    StopPlayback();
                    return;
                }
            }
            slider.Value = (int)frame;
            view.SetFrame(frame);
        };
        play.Click += (_, _) =>
        {
            if (timer.Enabled)
            {
                StopPlayback();
                return;
            }
            startFrame = slider.Value == slider.Maximum ? 0 : slider.Value;
            clock.Restart();
            play.Text = "Pause";
            view.SetPlaying(true);
            timer.Start();
        };
        models.SelectedIndexChanged += (_, _) =>
        {
            var choice = models.SelectedItem as ModelChoice;
            var mesh = choice == null ? null : WaWXAnimMesh.Create(choice.Model.Asset, choice.Source.Zone);
            view.SetRig(choice?.Rig, mesh);
            bones.Enabled = mesh != null;
            UpdatePlaybackAvailability();
            status.Text = choice != null
                ? $"{(mesh == null ? "Animated skeleton" : $"{mesh.SurfaceCount}/{mesh.TotalSurfaces} surfaces • {mesh.TriangleCount:N0} triangles")}" +
                    $" • {choice.Rig.MatchedTrackCount} of {animation.BoneCount} bone tracks" +
                    $" • {Path.GetFileName(choice.Source.Path)}" :
                pose.HasRootMotion ? "Root motion preview. Add a map or other FastFile with a matching XModel." :
                "Add a map or other FastFile with a matching XModel.";
        };
        direction.SelectedIndexChanged += (_, _) => view.SetView(direction.SelectedIndex);
        root.CheckedChanged += (_, _) =>
        {
            view.SetRootMotion(root.Checked);
            UpdatePlaybackAvailability();
        };
        follow.CheckedChanged += (_, _) => view.SetFollowRoot(follow.Checked);
        bones.CheckedChanged += (_, _) => view.SetShowBones(bones.Checked);
        otherModels.CheckedChanged += (_, _) => RefreshChoices(models.SelectedItem as ModelChoice);
        browse.Click += async (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Add WaW PS3 Models", Filter = "WaW FastFiles and zones (*.ff;*.zone)|*.ff;*.zone",
                InitialDirectory = Path.GetDirectoryName(previous?.Path ?? current.Path)
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            StopPlayback();
            string path = dialog.FileName;
            browse.Enabled = false;
            status.Text = "Looking for compatible XModels…";
            try
            {
                var source = await Task.Run(() => WaWXAnimModelSource.Read(path));
                if (IsDisposed)
                    return;
                if (AddSource(source, select: true))
                    rememberSource(source);
                else if (choices.Any(choice => choice.Source == source))
                    status.Text = $"Only alternate rigs in {Path.GetFileName(path)}. Use Other bone matches to see them.";
                else
                    status.Text = $"No compatible XModels found in {Path.GetFileName(path)}.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                if (!IsDisposed)
                    status.Text = ex.Message;
            }
            finally
            {
                if (!IsDisposed)
                    browse.Enabled = true;
            }
        };
        bool searched = false;
        Load += async (_, _) =>
        {
            if (searched)
                return;
            searched = true;
            models.Items.Add(pose.HasRootMotion ? "Root motion" : "Select a compatible XModel");
            models.SelectedIndex = 0;
            AddSource(current, select: true);
            if (previous != null)
                AddSource(previous, select: models.SelectedIndex == 0);
            if (models.SelectedIndex > 0)
                return;
            browse.Enabled = false;
            status.Text = "Looking for models in recent and nearby FastFiles…";
            var candidates = recentPaths.Concat(NearbyFiles(current.Path))
                .Where(path => !string.Equals(path, current.Path, StringComparison.OrdinalIgnoreCase) &&
                               !string.Equals(path, previous?.Path, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists);
            try
            {
                foreach (string path in candidates)
                {
                    WaWXAnimModelSource source;
                    try
                    {
                        source = await Task.Run(() => WaWXAnimModelSource.Read(path));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
                    {
                        if (IsDisposed)
                            return;
                        continue;
                    }
                    if (IsDisposed)
                        return;
                    if (AddSource(source, select: true, keepAlternates: false))
                    {
                        rememberSource(source);
                        return;
                    }
                }
                status.Text = otherModels.Visible
                    ? "No suggested XModel found. Add a matching FastFile or check Other bone matches."
                    : "No matching XModel found. Add a map or other WaW PS3 FastFile.";
            }
            finally
            {
                if (!IsDisposed)
                    browse.Enabled = true;
            }
        };

        void StopPlayback()
        {
            timer.Stop();
            clock.Stop();
            view.SetPlaying(false);
            play.Text = "Play";
        }

        void UpdatePlaybackAvailability()
        {
            bool hasModel = models.SelectedItem is ModelChoice;
            follow.Enabled = hasModel && root.Checked;
            play.Enabled = slider.Enabled && animation.Duration > 0 && (hasModel || root.Checked);
            if (!play.Enabled)
                StopPlayback();
        }

        bool AddSource(WaWXAnimModelSource source, bool select, bool keepAlternates = true)
        {
            var matches = source.Models.Select(model =>
                {
                    var rig = WaWXAnimRig.Match(animation, model.Bones);
                    return rig == null ? null : new ModelChoice(model, rig, animation.BoneCount, source,
                        IsSuggested(clipName, model, rig.MatchedTrackCount, animation.BoneCount));
                }).OfType<ModelChoice>().OrderByDescending(choice => choice.Rig.MatchedTrackCount)
                .ThenBy(choice => choice.Rig.Bones.Count).ThenBy(choice => choice.Model.Name).ToArray();
            var best = matches.FirstOrDefault(choice => choice.Suggested);
            if (matches.Length == 0 || best == null && !keepAlternates)
                return false;
            choices.RemoveAll(choice => string.Equals(choice.Source.Path, source.Path, StringComparison.OrdinalIgnoreCase));
            choices.AddRange(matches);
            otherModels.Visible = choices.Any(choice => !choice.Suggested);
            RefreshChoices((select ? best : null) ?? models.SelectedItem as ModelChoice);
            return best != null;
        }

        void RefreshChoices(ModelChoice? selected)
        {
            // Preserve the current model when a source adds choices or the filter changes.
            var visible = choices.Where(choice => choice.Suggested || otherModels.Checked).ToArray();
            models.BeginUpdate();
            try
            {
                models.Items.Clear();
                models.Items.Add(pose.HasRootMotion ? "Root motion" : "Select a compatible XModel");
                models.Items.AddRange(visible);
                models.DropDownWidth = Math.Max(models.Width, visible.Select(choice =>
                    TextRenderer.MeasureText(choice.ToString(), models.Font).Width + SystemInformation.VerticalScrollBarWidth)
                    .DefaultIfEmpty().Max());
                int index = selected == null ? -1 : Array.IndexOf(visible, selected);
                models.SelectedIndex = (index >= 0 ? index : Array.FindIndex(visible, choice => choice.Suggested)) + 1;
            }
            finally
            {
                models.EndUpdate();
            }
        }
    }

    private static bool IsSuggested(string clipName, WaWXAnimModelSource.Model model, int matched, int trackCount)
    {
        if (clipName.StartsWith("p_", StringComparison.OrdinalIgnoreCase))
            return matched * 2 >= trackCount && model.Name.Contains("_player_body", StringComparison.OrdinalIgnoreCase);

        if (!clipName.StartsWith("viewmodel_", StringComparison.OrdinalIgnoreCase))
            return matched * 2 >= trackCount;

        if (!model.Name.StartsWith("viewmodel_", StringComparison.OrdinalIgnoreCase))
            return false;
        if (matched * 2 >= trackCount)
            return true;
        // Weapon meshes carry only a few tracks. Require a shared name component beyond the viewmodel prefix.
        var clipParts = clipName.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return model.Bones.Any(bone => bone.Parent == null && string.Equals(bone.Name, "j_gun", StringComparison.OrdinalIgnoreCase)) &&
            model.Name.Split('_', StringSplitOptions.RemoveEmptyEntries).Skip(1)
                .Any(part => clipParts.Skip(1).Contains(part, StringComparer.OrdinalIgnoreCase));
    }

    private static string[] NearbyFiles(string path)
    {
        if (Path.GetDirectoryName(path) is not { Length: > 0 } directory)
            return [];
        try
        {
            return Directory.GetFiles(directory, "*.ff");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
