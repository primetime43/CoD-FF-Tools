using Call_of_Duty_FastFile_Editor.IO;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed partial class WaWXAnimViewerForm
{
    private void ResolveReference(WaWAssetRange asset, WaWXAnimModelSource current, IReadOnlyList<WaWXAnimModelSource> previous,
        IReadOnlyList<string> recentPaths, Action<WaWXAnimModelSource> rememberSource, RecentFiles? dependencyFolders)
    {
        string reference = asset.Name!;
        string name = reference[1..];
        var loaded = previous.Prepend(current).Where(s => s.Target == current.Target).ToArray();
        var status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Text = $"Looking for {name} in {current.Target} FastFiles…" };
        var choose = new Button { Text = "Choose FastFile…", AutoSize = true };
        var folder = new Button { Text = "Search folder…", AutoSize = true };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        var stop = new Button { Text = "Stop search", AutoSize = true, Visible = false };
        bar.Controls.AddRange([choose, folder, stop]);
        Controls.Add(status);
        Controls.Add(bar);

        var lifetime = new CancellationTokenSource();
        CancellationTokenSource? search = null;
        stop.Click += (_, _) =>
        {
            search?.Cancel();
            stop.Enabled = false;
            status.Text = "Stopping search…";
        };
        Disposed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };
        Shown += async (_, _) =>
        {
            foreach (var source in loaded)
                if (UseDefinition(source)) return;
            await Search();
        };
        choose.Click += async (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = current.Filter, Title = $"Locate {name}",
                InitialDirectory = Path.GetDirectoryName(current.Path) };
            if (dialog.ShowDialog(this) == DialogResult.OK) await Search(file: dialog.FileName);
        };
        folder.Click += async (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = $"Search for {name}", UseDescriptionForTitle = true };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            dependencyFolders?.Record(dialog.SelectedPath);
            await Search(directory: dialog.SelectedPath);
        };

        bool UseDefinition(WaWXAnimModelSource source)
        {
            if (WaWXAnim.FindDefinition(reference, source.Ranges) is not { } definition) return false;
            bar.Dispose();
            status.Dispose();
            if (!loaded.Contains(source)) rememberSource(source);
            Text = $"XAnim – {name}  •  {Path.GetFileName(source.Path)}";
            ShowClip(definition, source, loaded.Where(s => s != source).ToArray(), recentPaths, rememberSource, dependencyFolders);
            Controls.Add(new TextBox { Dock = DockStyle.Top, ReadOnly = true, AccessibleName = "Animation source",
                Text = $"Reference in {Path.GetFileName(current.Path)} at 0x{asset.StartOffset:X}   →   {source.Path}" });
            ThemeManager.ApplyTheme(this);
            return true;
        }

        async Task Search(string? file = null, string? directory = null)
        {
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var token = operation.Token;
            search = operation;
            choose.Enabled = folder.Enabled = false;
            stop.Enabled = stop.Visible = true;
            status.Text = $"Looking for {name}…";
            try
            {
                string[] folders = directory != null ? [directory] : dependencyFolders?.Paths.ToArray() ?? [];
                string[] paths = file != null ? [file] : await Task.Run(() =>
                    WaWDependencyFiles.Find(current.Path, recentPaths, folders, token, includeNearby: directory == null)
                        .Where(path => !loaded.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)))
                        .OrderByDescending(path => WaWDependencyFiles.IsCompanionPatch(path, current.Path))
                        .ThenByDescending(WaWDependencyFiles.IsPatch)
                        .ThenByDescending(path => string.Equals(Path.GetFileName(path), "common.ff", StringComparison.OrdinalIgnoreCase))
                        .ToArray(), token);
                for (int i = 0; i < paths.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    string path = paths[i];
                    status.Text = $"Looking for {name} in {Path.GetFileName(path)}  ({i + 1} of {paths.Length})";
                    var (source, error) = await Task.Run(() => WaWXAnimModelSource.ReadSource(path, current.Target, reference), token);
                    token.ThrowIfCancellationRequested();
                    if (source != null && UseDefinition(source)) return;
                    if (file != null)
                    {
                        status.Text = error;
                        return;
                    }
                }
                token.ThrowIfCancellationRequested();
                status.Text = $"No matching definition for {name}. Choose a {current.Target} FastFile or search another folder.";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (!status.IsDisposed) status.Text = "Search stopped. Choose a FastFile or search another folder.";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                if (!token.IsCancellationRequested) status.Text = ex.Message;
            }
            finally
            {
                search = null;
                if (!bar.IsDisposed)
                {
                    choose.Enabled = folder.Enabled = true;
                    stop.Visible = false;
                }
            }
        }
    }
}
