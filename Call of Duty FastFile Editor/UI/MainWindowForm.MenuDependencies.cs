using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private WaWMenuDependencies? _menuDependencies;
    private WaWMenuDependencies.Source? _menuDefinitionSource;
    private CancellationTokenSource? _menuDependencySearch;
    private FlowLayoutPanel? _menuDependencyToolbar;
    private Label? _menuDependencyStatus;
    private Button? _menuDependencyBrowse;
    private CheckBox? _menuLayoutGuides;
    private bool _menuDependenciesSearched;

    private void BuildMenuDependencyControls(Control container)
    {
        _menuDependencyToolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Visible = false
        };
        _menuDependencyBrowse = new Button { Text = "Search Folder…", AutoSize = true };
        _menuLayoutGuides = new CheckBox { Text = "Layout guides", AutoSize = true, Anchor = AnchorStyles.Left };
        _menuDependencyStatus = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
        _menuDependencyToolbar.Controls.AddRange([_menuDependencyBrowse, _menuLayoutGuides, _menuDependencyStatus]);
        container.Controls.Add(_menuDependencyToolbar);
        _menuPreview!.Localize = key => _menuDependencies?.FindText(key);
        _menuPreview.ResolveTexture = material => _menuDependencies?.FindTexture(material, _menuDefinitionSource);
        _menuPreview.ResolveButtonGlyph = code => _menuDependencies?.FindButtonGlyph(code);
        _menuLayoutGuides.CheckedChanged += (_, _) => UpdateMenuDependencyVisibility();

        mainTabControl.Selected += async (_, e) =>
        {
            if (e.TabPage == menuFilesTabPage)
                await SearchMenuDependencies();
        };
        _menuDependencyBrowse.Click += async (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Choose a folder containing WaW PS3 FastFiles",
                UseDescriptionForTitle = true,
                SelectedPath = _waWDependencyFolders.Paths.FirstOrDefault() ??
                    Path.GetDirectoryName(_openedFastFile?.FfFilePath) ?? ""
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            _waWDependencyFolders.Record(dialog.SelectedPath);
            await SearchMenuDependencies(dialog.SelectedPath);
        };
        Disposed += (_, _) =>
        {
            _menuDependencySearch?.Cancel();
            _menuDependencies?.Dispose();
        };
    }

    private bool IsWaWPs3MenuPreview => _openedFastFile is { IsCod5File: true, Platform: "PS3" };

    private void ResetMenuDependencies()
    {
        _menuDependencySearch?.Cancel();
        _menuDependencySearch = null;
        _menuDependencies?.Dispose();
        _menuDependencies = null;
        _menuDefinitionSource = null;
        _menuDependenciesSearched = false;
        if (_menuDependencyBrowse != null)
            _menuDependencyBrowse.Enabled = true;
        UpdateMenuDependencyVisibility();
    }

    private void UpdateMenuDependencyVisibility()
    {
        if (_menuDependencyToolbar != null)
            _menuDependencyToolbar.Visible = IsWaWPs3MenuPreview;
        if (_menuPreview != null)
            _menuPreview.ShowLayoutGuides = !IsWaWPs3MenuPreview || _menuLayoutGuides?.Checked == true;
    }

    private async Task SearchMenuDependencies(string? folder = null)
    {
        if (!IsWaWPs3MenuPreview || _openedFastFile?.OpenedFastFileZone?.Data is not byte[] zone ||
            _menuDependencySearch != null || folder == null && _menuDependenciesSearched)
            return;
        string active = _openedFastFile.IsFromZoneFile ? _openedFastFile.ZoneFilePath : _openedFastFile.FfFilePath;
        var dependencies = _menuDependencies ??= new WaWMenuDependencies(active, zone);
        var edits = _localizedEntries?.ToArray();
        var recent = _recentFiles.Paths.ToArray();
        string[] folders = folder == null ? _waWDependencyFolders.Paths.ToArray() : [folder];
        using var search = new CancellationTokenSource();
        _menuDependencySearch = search;
        _menuDependenciesSearched = true;
        _menuDependencyBrowse!.Enabled = false;
        _menuDependencyStatus!.Text = "Looking for menu dependencies…";
        try
        {
            if (dependencies.ActiveSource == null)
                dependencies.Add(await Task.Run(() => new WaWMenuDependencies.Source(active, zone, edits), search.Token));

            var paths = await Task.Run(() => WaWDependencyFiles.Find(active, recent, folders, search.Token,
                includeNearby: folder == null), search.Token);
            foreach (string path in paths.OrderByDescending(path => IsMatchingUiFile(active, path))
                         .ThenByDescending(path => IsLikelyMenuSource(active, path)))
            {
                search.Token.ThrowIfCancellationRequested();
                if (folder == null && !IsLikelyMenuSource(active, path) || !dependencies.CheckedPaths.Add(path))
                    continue;
                var source = await Task.Run(() =>
                {
                    var (bytes, _) = WaWDependencyFiles.TryReadPs3Zone(path);
                    try
                    {
                        return bytes == null ? null : new WaWMenuDependencies.Source(path, bytes);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
                    {
                        return null;
                    }
                }, search.Token);
                if (source != null)
                    dependencies.Add(source);
            }
        }
        catch (OperationCanceledException) when (search.IsCancellationRequested)
        {
            // The user opened another file or closed the editor.
        }
        finally
        {
            if (!IsDisposed && ReferenceEquals(_menuDependencySearch, search))
            {
                _menuDependencySearch = null;
                _menuDependencyBrowse.Enabled = true;
                ItemDef? selected = _menuPreview?.SelectedItem;
                if (menuFilesTreeView.SelectedNode is { } node)
                    MenuFilesTreeView_AfterSelect(menuFilesTreeView, new TreeViewEventArgs(node));
                if (selected != null && _menuPreview?.Menu?.Items.Contains(selected) == true)
                    _menuPreview.SelectItem(selected);
                UpdateMenuDependencyStatus();
            }
        }
    }

    private static bool IsMatchingUiFile(string active, string candidate)
    {
        string activeName = MenuArchiveName(active);
        string name = MenuArchiveName(candidate);
        return string.Equals(name, activeName, StringComparison.OrdinalIgnoreCase) &&
            name.StartsWith("ui", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLikelyMenuSource(string active, string candidate)
    {
        string activeName = MenuArchiveName(active);
        string name = MenuArchiveName(candidate);
        if (name is "ui" or "ui_mp")
        {
            bool multiplayer = activeName.Equals("mp", StringComparison.OrdinalIgnoreCase) ||
                activeName.EndsWith("_mp", StringComparison.OrdinalIgnoreCase);
            return multiplayer ? name == "ui_mp" : name == "ui";
        }
        return name.StartsWith("code_post_gfx", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("common", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("localized", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("loc_", StringComparison.OrdinalIgnoreCase) ||
            WaWDependencyFiles.IsCompanionPatch(candidate, active);
    }

    private static string MenuArchiveName(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        int copy = name.LastIndexOf(" (", StringComparison.Ordinal);
        if (copy >= 0 && name.EndsWith(')') && int.TryParse(name.AsSpan(copy + 2, name.Length - copy - 3), out _))
            name = name[..copy];
        return name.StartsWith("patch_", StringComparison.Ordinal) ? name[6..] : name;
    }

    private bool? GetWaWMenuMode()
    {
        if (!IsWaWPs3MenuPreview)
            return null;
        var file = _openedFastFile!;
        string archive = MenuArchiveName(_menuDefinitionSource?.Path ??
            (file.IsFromZoneFile ? file.ZoneFilePath : file.FfFilePath));
        if (archive == "mp" || archive.EndsWith("_mp", StringComparison.Ordinal) ||
            archive.StartsWith("mp_", StringComparison.Ordinal) ||
            _selectedMenuList?.Name?.StartsWith("ui_mp/", StringComparison.OrdinalIgnoreCase) == true)
            return true;
        return archive == "ui" ? false : null;
    }

    private void AddMenuMaterialProperty(WindowDef? window)
    {
        if (_menuDependencies == null || window is not { WaWBackground.Pointer: not 0 })
            return;
        var material = window.WaWBackground;
        string name = material.Name?.TrimStart(',') ?? $"0x{material.Pointer:X8}";
        AddPropRow("Background material", _menuDependencies.FindTexture(material, _menuDefinitionSource) == null
            ? $"Missing {name}" : name);
    }

    private void UpdateMenuDependencyStatus()
    {
        if (_menuDependencyStatus == null || _menuDependencySearch != null)
            return;
        if (_menuDependencies == null || _menuPreview?.Menu is not { } menu)
        {
            _menuDependencyStatus.Text = _selectedMenuDef?.ReferenceTarget is { } target ? $"Missing menu: {target}" : "";
            return;
        }
        var missing = menu.Items.Select(item => item.Text).OfType<string>()
            .Where(text => text.Length > 1 && text[0] == '@' && _menuDependencies.FindText(text[1..]) == null)
            .Concat(menu.Items.Select(item => item.Window).Prepend(menu.Window)
                .Where(window => window is { WaWBackground.Pointer: not 0 } &&
                    _menuDependencies.FindTexture(window.WaWBackground, _menuDefinitionSource) == null)
                .Select(window => window!.WaWBackground.Name?.TrimStart(',') ?? $"0x{window.WaWBackground.Pointer:X8}"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _menuDependencyStatus.Text = missing.Length == 0 ? "" :
            $"Missing: {string.Join(", ", missing.Take(2))}{(missing.Length > 2 ? $" and {missing.Length - 2} more" : "")}";
    }
}
