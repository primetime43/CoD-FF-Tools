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

    public WaWXAnimPlayback(string clipName, WaWXAnim animation, WaWXAnimModelSource current, IReadOnlyList<WaWXAnimModelSource> previous,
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
        var export = new Button { Text = "Export GLB…", AutoSize = true, Enabled = false };
        var exportTip = new ToolTip();
        exportTip.SetToolTip(export, "Export the assembled model and animation. Root motion follows the preview setting.");
        Disposed += (_, _) => exportTip.Dispose();
        WaWXAnimRig? exportRig = null;
        WaWXAnimMesh? exportMesh = null;
        bool exporting = false;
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
        var sources = new List<WaWXAnimModelSource>();
        var assembly = new WaWXAnimAssembly(clipName, animation, sources);
        var held = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = 165, DropDownWidth = 330,
            AccessibleName = "Held weapon", Visible = false
        };
        var status = new Label { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6) };
        toolbar.Controls.AddRange([play, models, browse, export, direction, root, follow, bones, held, otherModels]);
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
        bool updatingChoices = false;
        models.SelectedIndexChanged += (_, _) =>
        {
            if (!updatingChoices)
                UpdatePreview(updateWeapons: true);
        };
        held.SelectedIndexChanged += (_, _) =>
        {
            if (!updatingChoices)
                UpdatePreview(updateWeapons: false);
        };
        export.Click += async (_, _) =>
        {
            if (exportMesh is not { } mesh || exportRig is not { } rig || exporting)
                return;
            using var dialog = new SaveFileDialog
            {
                Title = "Export Animated glTF", Filter = "Binary glTF (*.glb)|*.glb", DefaultExt = "glb",
                FileName = $"{string.Concat(clipName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c))}.glb"
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            StopPlayback();
            bool bakeRootMotion = root.Checked;
            string path = dialog.FileName;
            exporting = true;
            UpdatePlaybackAvailability();
            try
            {
                await Task.Run(() => mesh.ExportGlb(path, clipName, animation, pose, rig, bakeRootMotion));
                if (!IsDisposed)
                    status.Text = $"Exported {Path.GetFileName(path)}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                if (!IsDisposed)
                    MessageBox.Show(this, ex.Message, "GLB export failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                exporting = false;
                if (!IsDisposed)
                    UpdatePlaybackAvailability();
            }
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
                InitialDirectory = Path.GetDirectoryName(sources.LastOrDefault()?.Path ?? current.Path)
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
                if (AddSource(source, select: models.SelectedItem is not ModelChoice))
                    rememberSource(source);
                else if (source.Models.Length != 0 && models.SelectedItem is ModelChoice)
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
            foreach (var source in previous)
                if (!string.Equals(source.Path, current.Path, StringComparison.OrdinalIgnoreCase))
                    AddSource(source, select: models.SelectedIndex == 0);
            if (models.SelectedItem is ModelChoice chosen && !assembly.NeedsHands(new(chosen.Source, chosen.Model)))
                return;
            browse.Enabled = false;
            status.Text = "Looking for models in recent and nearby FastFiles…";
            var candidates = recentPaths.Concat(NearbyFiles(current.Path))
                .Where(path => !sources.Any(source => string.Equals(path, source.Path, StringComparison.OrdinalIgnoreCase)))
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
                    if (AddSource(source, select: models.SelectedItem is not ModelChoice, keepAlternates: false) &&
                        models.SelectedItem is ModelChoice result && !assembly.NeedsHands(new(result.Source, result.Model)))
                    {
                        rememberSource(source);
                        return;
                    }
                }
                if (models.SelectedItem is not ModelChoice)
                    status.Text = otherModels.Visible
                        ? "No suggested XModel found. Add a matching FastFile or check Other bone matches."
                        : "No matching XModel found. Add a map or other WaW PS3 FastFile.";
                else
                    UpdatePreview(updateWeapons: true);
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
            export.Enabled = !exporting && exportMesh != null && animation.Duration.HasValue;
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
            if (best == null && !keepAlternates)
                return false;
            sources.RemoveAll(existing => string.Equals(existing.Path, source.Path, StringComparison.OrdinalIgnoreCase));
            sources.Add(source);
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
            updatingChoices = true;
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
                updatingChoices = false;
            }
            UpdatePreview(updateWeapons: true);
        }

        void UpdatePreview(bool updateWeapons)
        {
            var choice = models.SelectedItem as ModelChoice;
            var primary = choice == null ? null : new WaWXAnimAssembly.Model(choice.Source, choice.Model);
            if (updateWeapons)
            {
                var selected = held.SelectedItem as WaWXAnimAssembly.Model;
                var weapons = primary == null ? [] : assembly.HeldWeapons(primary);
                held.Visible = weapons.Length != 0;
                updatingChoices = true;
                held.Items.Clear();
                held.Items.Add("No held weapon");
                held.Items.AddRange(weapons);
                int index = selected == null ? -1 : Array.FindIndex(weapons, weapon => weapon.Item.Name == selected.Item.Name);
                held.SelectedIndex = index + 1;
                updatingChoices = false;
            }

            var result = choice == null || primary == null
                ? (Rig: (WaWXAnimRig?)null, Mesh: (WaWXAnimMesh?)null)
                : assembly.Build(primary, choice.Rig, held.SelectedItem as WaWXAnimAssembly.Model);
            view.SetRig(result.Rig, result.Mesh);
            exportRig = result.Rig;
            exportMesh = result.Mesh;
            bones.Enabled = result.Mesh != null;
            UpdatePlaybackAvailability();
            if (choice == null || result.Rig == null)
            {
                status.Text = pose.HasRootMotion ? "Root motion preview. Add a map or other FastFile with a matching XModel." :
                    "Add a map or other FastFile with a matching XModel.";
                return;
            }
            var mesh = result.Mesh;
            status.Text = $"{(mesh == null ? "Animated skeleton" : $"{mesh.SurfaceCount}/{mesh.TotalSurfaces} surfaces • {mesh.TriangleCount:N0} triangles")}" +
                $" • {result.Rig.MatchedTrackCount} of {animation.BoneCount} bone tracks • {Path.GetFileName(choice.Source.Path)}";
            if (mesh is { PartNames.Count: > 1 })
                status.Text += $" • {string.Join(" + ", mesh.PartNames)}";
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
