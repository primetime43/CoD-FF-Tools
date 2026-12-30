using System.Diagnostics;
using Call_of_Duty_FastFile_Editor.IO;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWXAnimPlayback : UserControl
{
    public WaWXAnimPose? Pose { get; }
    public Action StopPlayback { get; } = () => { };

    private sealed record ModelChoice(WaWXAnimModelSource.Model Model, WaWXAnimRig Rig, int TrackCount,
        WaWXAnimModelSource Source, bool Suggested)
    {
        public override string ToString() => Rig.MatchedTrackCount == TrackCount ? Model.Name :
            $"{Model.Name} ({Rig.MatchedTrackCount}/{TrackCount} tracks)";
    }

    internal static Action AttachClock(Control owner, TrackBar slider, WaWXAnim animation,
        Button play, WaWXAnimPreview? view = null)
    {
        var clock = new Stopwatch();
        var timer = new System.Windows.Forms.Timer { Interval = 16 };
        float startFrame = 0;
        void StopPlayback()
        {
            timer.Stop();
            clock.Stop();
            view?.SetPlaying(false);
            play.Text = "Play";
        }
        owner.Disposed += (_, _) => timer.Dispose();
        slider.ValueChanged += (_, _) => view?.SetFrame(slider.Value);
        slider.MouseDown += (_, _) => StopPlayback();
        slider.KeyDown += (_, _) => StopPlayback();
        owner.VisibleChanged += (_, _) =>
        {
            if (!owner.Visible)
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
                    view?.SetFrame(slider.Value);
                    StopPlayback();
                    return;
                }
            }
            slider.Value = (int)frame;
            view?.SetFrame(frame);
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
            view?.SetPlaying(true);
            timer.Start();
        };
        return StopPlayback;
    }

    public WaWXAnimPlayback(string clipName, WaWXAnim animation, WaWXAnimModelSource current, IReadOnlyList<WaWXAnimModelSource> previous,
        IReadOnlyList<string> recentPaths, Action<WaWXAnimModelSource> rememberSource, TrackBar slider,
        RecentFiles? dependencyFolders, WaWWeaponPreview? selectedWeapon = null)
    {
        var pose = animation.DecodePose(current.Zone, out string? error);
        Pose = pose;
        if (pose == null)
        {
            Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                Text = clipName.StartsWith(',') ? $"External animation reference. Open a {current.Target} FastFile containing {clipName[1..]}." : error });
            return;
        }

        var view = new WaWXAnimPreview(pose, animation.FrameCount) { Dock = DockStyle.Fill };
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        var play = new Button { Text = "Play", AutoSize = true, Enabled = false };
        var direction = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 104, AccessibleName = "Preview view" };
        direction.Items.AddRange(["Isometric", "Front (XZ)", "Side (YZ)", "Top (XY)"]);
        direction.SelectedIndex = 0;
        var status = new Label { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6) };
        Controls.Add(view);
        Controls.Add(toolbar);
        Controls.Add(status);

        var lifetime = new CancellationTokenSource();
        var cancellation = lifetime.Token;
        Disposed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };
        StopPlayback = AttachClock(this, slider, animation, play, view);
        direction.SelectedIndexChanged += (_, _) => view.SetView(direction.SelectedIndex);
        if (animation.BoneCount == 0)
        {
            // The delta is the entire animation. No model lookup or mesh export applies.
            toolbar.Controls.AddRange([play, direction]);
            direction.SelectedIndex = 1;
            play.Enabled = slider.Enabled && animation.Duration > 0;
            status.Text = "Root motion only  •  Gold marks the current frame. See Tracks for frame values.";
            return;
        }

        if (current.Iw4Models != null)
        {
            var matches = current.Iw4Models.Values
                .Select(m => (Model: m, Rig: WaWXAnimRig.Match(animation, m.Skeleton)))
                .Where(m => m.Rig != null).OrderByDescending(m => m.Rig!.MatchedTrackCount)
                .ThenBy(m => m.Model.Bones).ToArray();
            var picker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 310,
                AccessibleName = "MW2 PS3 model or local bone track" };
            toolbar.Controls.AddRange([play, picker]);
            play.Enabled = slider.Enabled && animation.Duration > 0;
            if (matches.Length == 0)
            {
                var values = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
                view.Controls.Add(values);
                foreach (var track in animation.Bones) picker.Items.Add(track.Name ?? $"Script ID {track.ScriptString}");
                void Sample()
                {
                    if (picker.SelectedIndex < 0) return;
                    var sample = pose.SampleBone(picker.SelectedIndex, slider.Value);
                    values.Text = $"Local rotation   {sample.Rotation?.ToString() ?? "—"}\n\nLocal translation   {sample.Translation?.ToString() ?? "—"}";
                }
                picker.SelectedIndexChanged += (_, _) => Sample();
                slider.ValueChanged += (_, _) => Sample();
                status.Text = "No compatible skeleton in this zone. Showing local track values.";
            }
            else
            {
                var overlay = new CheckBox { Text = "Bones", AutoSize = true, Anchor = AnchorStyles.Left };
                overlay.CheckedChanged += (_, _) => view.SetShowBones(overlay.Checked);
                toolbar.Controls.AddRange([direction, overlay]);
                foreach (var match in matches) picker.Items.Add(match.Model.DisplayName);
                picker.SelectedIndexChanged += (_, _) =>
                {
                    if (picker.SelectedIndex < 0) return;
                    var (model, rig) = matches[picker.SelectedIndex];
                    try
                    {
                        var mesh = WaWXAnimMesh.Create(model, current.Zone);
                        view.SetRig(rig, mesh);
                        string geometry = mesh == null ? "Skeleton only" : $"{mesh.TriangleCount:N0} triangles";
                        status.Text = $"Bone-name match • {rig!.MatchedTrackCount}/{animation.BoneCount} tracks • {geometry}";
                    }
                    catch (InvalidDataException ex)
                    {
                        view.SetRig(rig, null);
                        status.Text = ex.Message;
                    }
                };
            }
            picker.SelectedIndex = 0;
            return;
        }

        var models = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = 218, AccessibleName = "Compatible XModel"
        };
        var browse = new Button { Text = "Add Model File…", AutoSize = true };
        var chooseFolder = new Button { Text = "Search Folder…", AutoSize = true };
        var export = new Button { Text = "Export GLB…", AutoSize = true, Enabled = false };
        var exportTip = new ToolTip();
        exportTip.SetToolTip(export, "Export the assembled model and animation. Root motion follows the preview setting.");
        Disposed += (_, _) => exportTip.Dispose();
        WaWXAnimRig? exportRig = null;
        WaWXAnimMesh? exportMesh = null;
        bool exporting = false;
        var root = new CheckBox { Text = "Root motion", AutoSize = true, Checked = pose.HasRootMotion, Enabled = pose.HasRootMotion,
            Anchor = AnchorStyles.Left };
        var follow = new CheckBox { Text = "Follow root", AutoSize = true, Checked = true, Enabled = false,
            Anchor = AnchorStyles.Left };
        var bones = new CheckBox { Text = "Bones", AutoSize = true, Enabled = false, Anchor = AnchorStyles.Left };
        var otherModels = new CheckBox { Text = "Other bone matches", AutoSize = true, Anchor = AnchorStyles.Left, Visible = false };
        var choices = new List<ModelChoice>();
        var sources = new List<WaWXAnimModelSource>();
        var assembly = new WaWXAnimAssembly(clipName, animation, sources, selectedWeapon);
        var held = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = 165, DropDownWidth = 330,
            AccessibleName = "Held weapon", Visible = false
        };
        toolbar.Controls.AddRange([play, models, browse, chooseFolder, export, direction, root, follow, bones, held, otherModels]);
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
        root.CheckedChanged += (_, _) =>
        {
            view.SetRootMotion(root.Checked);
            UpdatePlaybackAvailability();
        };
        follow.CheckedChanged += (_, _) => view.SetFollowRoot(follow.Checked);
        bones.CheckedChanged += (_, _) => view.SetShowBones(bones.Checked);
        otherModels.CheckedChanged += (_, _) => RefreshChoices(models.SelectedItem as ModelChoice);
        chooseFolder.Click += async (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Choose a folder containing WaW FastFiles for the current platform",
                UseDescriptionForTitle = true,
                SelectedPath = dependencyFolders?.Paths.FirstOrDefault() ?? Path.GetDirectoryName(current.Path) ?? ""
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            dependencyFolders?.Record(dialog.SelectedPath);
            await SearchSources(dialog.SelectedPath);
        };
        browse.Click += async (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Add WaW Models", Filter = current.Filter,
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
                var (source, loadError) = await Task.Run(() => WaWXAnimModelSource.TryRead(path, current.Target));
                if (IsDisposed)
                    return;
                if (source == null)
                {
                    status.Text = loadError ?? $"Could not open {Path.GetFileName(path)}.";
                    return;
                }
                if (AddSource(source, select: models.SelectedItem is not ModelChoice))
                    rememberSource(source);
                else if (source.Models.Length != 0 && models.SelectedItem is ModelChoice)
                    rememberSource(source);
                else if (choices.Any(choice => choice.Source == source))
                    status.Text = $"Only alternate rigs in {Path.GetFileName(path)}. Use Other bone matches to see them.";
                else
                    status.Text = $"No compatible XModels found in {Path.GetFileName(path)}.";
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
            await SearchSources();
        };

        async Task SearchSources(string? selectedFolder = null)
        {
            browse.Enabled = false;
            chooseFolder.Enabled = false;
            status.Text = "Looking for model dependencies…";
            string[] folders = selectedFolder != null ? [selectedFolder] : dependencyFolders?.Paths.ToArray() ?? [];
            try
            {
                var candidates = await Task.Run(() => WaWDependencyFiles.Find(current.Path, recentPaths, folders, cancellation,
                    includeNearby: selectedFolder == null), cancellation);
                foreach (string path in candidates)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (sources.Any(source => string.Equals(path, source.Path, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    bool companionPatch = !WaWDependencyFiles.IsPatch(current.Path) &&
                        WaWDependencyFiles.IsCompanionPatch(path, current.Path);
                    if (!companionPatch && selectedFolder == null && assembly.MissingModels(SelectedModel()).Length == 0)
                        break;
                    var (source, _) = await Task.Run(() => WaWXAnimModelSource.TryRead(path, current.Target), cancellation);
                    if (IsDisposed)
                        return;
                    if (source == null)
                        continue;
                    bool added = AddSource(source, select: models.SelectedItem is not ModelChoice,
                        keepAlternates: companionPatch);
                    if (added)
                    {
                        rememberSource(source);
                        if (selectedFolder != null && !companionPatch &&
                            assembly.MissingModels(SelectedModel()).Length == 0)
                            break;
                    }
                }
                if (!IsDisposed)
                    UpdatePreview(updateWeapons: true);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // The preview was closed.
            }
            finally
            {
                if (!IsDisposed)
                {
                    browse.Enabled = true;
                    chooseFolder.Enabled = true;
                }
            }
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
                        selectedWeapon?.ViewModels.Contains(model.Name, StringComparer.OrdinalIgnoreCase) == true ||
                        IsSuggested(clipName, model, rig.MatchedTrackCount, animation.BoneCount));
                }).OfType<ModelChoice>().OrderByDescending(choice => choice.Rig.MatchedTrackCount)
                .ThenBy(choice => choice.Rig.Bones.Count).ThenBy(choice => choice.Model.Name).ToArray();
            var best = matches.FirstOrDefault(choice => choice.Suggested);
            var primary = SelectedModel();
            var missingBefore = assembly.MissingModels(primary);
            int weaponsBefore = primary == null ? 0 : assembly.HeldWeapons(primary).Length;
            sources.RemoveAll(existing => string.Equals(existing.Path, source.Path, StringComparison.OrdinalIgnoreCase));
            sources.Add(source);
            bool resolved = missingBefore.Except(assembly.MissingModels(primary), StringComparer.OrdinalIgnoreCase).Any();
            bool addedWeapons = primary != null && assembly.HeldWeapons(primary).Length > weaponsBefore;
            if (best == null && !resolved && !addedWeapons && !keepAlternates)
            {
                sources.Remove(source);
                return false;
            }
            choices.RemoveAll(choice => string.Equals(choice.Source.Path, source.Path, StringComparison.OrdinalIgnoreCase));
            choices.AddRange(matches);
            otherModels.Visible = choices.Any(choice => !choice.Suggested);
            RefreshChoices((select ? best : null) ?? models.SelectedItem as ModelChoice);
            return best != null || resolved || addedWeapons;
        }

        void RefreshChoices(ModelChoice? selected)
        {
            // Preserve the current model when a source adds choices or the filter changes.
            var visible = choices.Where(choice => choice.Suggested || otherModels.Checked)
                .GroupBy(choice => choice.Model.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(choice => choice.Model.Asset.Surfaces.Count > 0)
                    .ThenByDescending(choice => WaWDependencyFiles.IsPatch(choice.Source.Path)).First())
                .ToArray();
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
                int index = selected == null ? -1 : Array.FindIndex(visible,
                    choice => string.Equals(choice.Model.Name, selected.Model.Name, StringComparison.OrdinalIgnoreCase));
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
            var primary = SelectedModel();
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
                status.Text = pose.HasRootMotion ? "Root motion preview • No compatible XModel found." :
                    "No compatible XModel found. Add a model file or search a WaW folder.";
                return;
            }
            var mesh = result.Mesh;
            status.Text = $"{(mesh == null ? "Animated skeleton" : $"{mesh.SurfaceCount}/{mesh.TotalSurfaces} surfaces • {mesh.TriangleCount:N0} triangles")}" +
                $" • {result.Rig.MatchedTrackCount} of {animation.BoneCount} bone tracks • {Path.GetFileName(choice.Source.Path)}";
            if (mesh is { PartNames.Count: > 1 })
                status.Text += $" • {string.Join(" + ", mesh.PartNames)}";
            var missing = assembly.MissingModels(primary);
            if (missing.Length != 0)
                status.Text += $" • Missing: {string.Join(", ", missing)}";
        }

        WaWXAnimAssembly.Model? SelectedModel() => models.SelectedItem is ModelChoice choice
            ? new(choice.Source, choice.Model) : null;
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

}
