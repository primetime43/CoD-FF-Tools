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
    private Button? _menuPreviewBack;
    private Button? _menuPreviewReset;
    private CheckBox? _menuLayoutGuides;
    private ComboBox? _menuPreviewFont;
    private bool _menuDependenciesSearched;
    private readonly Stack<TreeNode> _menuPreviewHistory = new();
    private TreeNode? _menuPreviewTreeNode;
    private bool _navigatingMenuPreview;

    private void BuildMenuDependencyControls(Control container)
    {
        _menuDependencyToolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Visible = false
        };
        _menuDependencyBrowse = new Button { Text = "Search Folder…", AutoSize = true };
        _menuPreviewBack = new Button { Text = "Back", AccessibleName = "Back to previous menu", AutoSize = true, Visible = false };
        _menuPreviewBack.Click += (_, _) => ReturnToPreviewMenu();
        _menuPreviewReset = new Button { Text = "Reset preview", AutoSize = true, Enabled = false };
        _menuPreviewReset.Click += (_, _) => ResetMenuPreviewSettings();
        _menuLayoutGuides = new CheckBox { Text = "Layout guides", AutoSize = true, Anchor = AnchorStyles.Left };
        _menuPreviewFont = new ComboBox
        {
            AccessibleName = "Menu preview font", DropDownStyle = ComboBoxStyle.DropDownList, Width = 165, Visible = false
        };
        _menuPreviewFont.SelectedIndexChanged += (_, _) => _menuPreview?.Invalidate();
        _menuDependencyStatus = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
        _menuDependencyToolbar.Controls.AddRange([_menuPreviewBack, _menuDependencyBrowse, _menuLayoutGuides,
            _menuPreviewFont, _menuPreviewReset, _menuDependencyStatus]);
        container.Controls.Add(_menuDependencyToolbar);
        _menuPreview!.Localize = key => _menuDependencies?.FindText(key);
        _menuPreview.SampleWeapon = () => _weapons?.FirstOrDefault(w =>
            w.InventoryName == "primary" && w.ClipSize > 0 && !string.IsNullOrWhiteSpace(w.InternalName));
        _menuPreview.ResolveTexture = material => _menuDependencies?.FindTexture(material, _menuDefinitionSource);
        _menuPreview.ResolveNamedTexture = name => _menuDependencies?.FindNamedTexture(name);
        _menuPreview.ResolveButtonGlyph = code => IsMw2Ps3Open && code is '□' or '△' or '×' or '○'
            ? _menuDependencies?.FindPs3Button(code)
            : WaWFeatures.Ps3Layout ? _menuDependencies?.FindButtonGlyph(code) : null;
        _menuPreview.ResolvePreviewFont = () => _menuPreviewFont.SelectedIndex > 0 && _menuPreviewFont.SelectedItem is string name
            ? _menuDependencies?.FindFont(name)
            : null;
        _menuPreview.Navigate = ActivatePreviewMenuItem;
        _menuPreview.PreviewSettingsChanged += (_, _) => _menuPreviewReset.Enabled = _menuPreview.HasPreviewOverrides;
        _menuLayoutGuides.CheckedChanged += (_, _) =>
        {
            UpdateMenuDependencyVisibility();
            if (_menuPreview?.Menu is { } menu)
            {
                var selected = _menuPreview.SelectedItem;
                PopulateMenuItemSelector(menu);
                if (selected != null) _menuItemSelector!.SelectedIndex = menu.Items.IndexOf(selected) + 1;
            }
            UpdateMenuDependencyStatus();
        };

        mainTabControl.Selected += async (_, e) =>
        {
            if (e.TabPage == menuFilesTabPage)
                await SearchMenuDependencies();
        };
        _menuDependencyBrowse.Click += async (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = IsMw2Ps3Open ? "Choose a folder with MW2 PS3 FastFiles, named PNGs or expanded image streams"
                    : "Choose a folder containing WaW FastFiles for the same platform",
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

    private bool IsWaWMenuPreview => WaWFeatures.Target.HasValue;

    private void ResetMenuDependencies()
    {
        _menuDependencySearch?.Cancel();
        _menuDependencySearch = null;
        _menuDependencies?.Dispose();
        _menuDependencies = null;
        RefreshMenuFontChoices();
        _menuDefinitionSource = null;
        _menuDependenciesSearched = false;
        _menuPreviewTreeNode = null;
        _menuPreviewHistory.Clear();
        ResetMenuPreviewSettings();
        UpdateMenuPreviewBack();
        if (_menuDependencyBrowse != null)
            _menuDependencyBrowse.Enabled = true;
        UpdateMenuDependencyVisibility();
    }

    private void ResetMenuPreviewSettings()
    {
        _menuPreview?.ResetPreviewSettings();
    }

    private void TrackPreviewMenuSelection(TreeNode? node)
    {
        if (!_navigatingMenuPreview && !ReferenceEquals(_menuPreviewTreeNode, node))
            _menuPreviewHistory.Clear();
        _menuPreviewTreeNode = node;
        UpdateMenuPreviewBack();
    }

    private void UpdateMenuPreviewBack()
    {
        bool canGoBack = _menuPreviewHistory.Count != 0;
        if (_menuPreviewBack != null)
            _menuPreviewBack.Visible = canGoBack;
        if (_menuPreview != null)
            _menuPreview.GoBack = canGoBack ? ReturnToPreviewMenu : null;
    }

    private void ActivatePreviewMenuItem(ItemDef item)
    {
        if (!IsWaWMenuPreview && !IsMw2Ps3Open)
            return;
        if (item.WaWBackAction)
        {
            ReturnToPreviewMenu();
            return;
        }
        bool appliedSetting = _menuPreview?.ApplyPreviewSetting(item) == true;

        if (item.WaWOpenMenu is not { Length: > 0 } target)
        {
            if (appliedSetting && item.WaWClosesMenu)
                ReturnToPreviewMenu();
            return;
        }
        if (menuFilesTreeView.SelectedNode is not { } source)
            return;

        bool Matches(TreeNode node) => node.Tag is MenuDef menu &&
            string.Equals(menu.ReferenceTarget ?? menu.Name, target, StringComparison.OrdinalIgnoreCase);

        TreeNode? destination = source.Parent?.Nodes.Cast<TreeNode>().FirstOrDefault(Matches) ??
            menuFilesTreeView.Nodes.Cast<TreeNode>().SelectMany(root => root.Nodes.Cast<TreeNode>().Prepend(root)).FirstOrDefault(Matches);
        if (destination == null)
        {
            _menuDependencyStatus!.Text = $"Menu link unavailable: {target}";
            return;
        }
        if (ReferenceEquals(source, destination))
            return;

        if (!item.WaWClosesMenu)
            _menuPreviewHistory.Push(source);
        else if (_menuPreviewHistory.Contains(destination))
        {
            while (!ReferenceEquals(_menuPreviewHistory.Pop(), destination))
            {
                // The saved action closes the submenu and reopens this earlier destination.
            }
        }
        SelectPreviewMenu(destination);
    }

    private void ReturnToPreviewMenu()
    {
        while (_menuPreviewHistory.TryPop(out var previous))
        {
            if (previous.TreeView != menuFilesTreeView)
                continue;
            SelectPreviewMenu(previous);
            return;
        }
        UpdateMenuPreviewBack();
    }

    private void SelectPreviewMenu(TreeNode node)
    {
        _navigatingMenuPreview = true;
        try
        {
            menuFilesTreeView.SelectedNode = node;
            node.EnsureVisible();
        }
        finally
        {
            _navigatingMenuPreview = false;
            UpdateMenuPreviewBack();
        }
    }

    private void UpdateMenuDependencyVisibility()
    {
        if (_menuDependencyToolbar != null)
            _menuDependencyToolbar.Visible = IsWaWMenuPreview || IsMw2Ps3Open;
        if (_menuPreviewReset != null) _menuPreviewReset.Visible = IsWaWMenuPreview;
        if (_menuPreview != null)
            _menuPreview.ShowLayoutGuides = !(IsWaWMenuPreview || IsMw2Ps3Open) || _menuLayoutGuides?.Checked == true;
    }

    private async Task SearchMenuDependencies(string? folder = null)
    {
        bool iw4 = IsMw2Ps3Open;
        if ((iw4 ? Platform.PS3 : WaWFeatures.Target) is not { } target || _openedFastFile?.OpenedFastFileZone?.Data is not byte[] zone ||
            _menuDependencySearch != null || folder == null && _menuDependenciesSearched)
            return;
        string active = _openedFastFile.IsFromZoneFile ? _openedFastFile.ZoneFilePath : _openedFastFile.FfFilePath;
        var dependencies = _menuDependencies ??= new WaWMenuDependencies(active, zone);
        var edits = _localizedEntries?.ToArray();
        var records = _processResult;
        var recent = _recentFiles.Paths.ToArray();
        string[] folders = folder == null ? _waWDependencyFolders.Paths.ToArray() : [folder];
        using var search = new CancellationTokenSource();
        _menuDependencySearch = search;
        _menuDependenciesSearched = true;
        _menuDependencyBrowse!.Enabled = false;
        _menuDependencyStatus!.Text = "Looking for menu dependencies…";
        try
        {
            if (iw4 && (folder ?? Path.GetDirectoryName(active)) is { } directory)
                dependencies.LoadIw4Folder(directory);
            if (dependencies.ActiveSource == null)
                dependencies.Add(await Task.Run(() => new WaWMenuDependencies.Source(active, zone, edits, target, records, iw4), search.Token));

            foreach (var peer in ProjectPeers().ToArray())
            {
                string path = peer.File.FfFilePath;
                if (dependencies.LoadedPaths.Contains(path) || (iw4
                    ? !peer.File.IsMW2File || peer.File.IsPC || peer.File.IsXbox360
                    : WaWEditorCapabilities.For(peer.File).Target != target)) continue;
                var source = await Task.Run(() => ReadSource(path,
                    peer.File.OpenedFastFileZone.Data, peer.Records.LocalizedEntries, peer.Records), search.Token);
                search.Token.ThrowIfCancellationRequested();
                if (source != null) dependencies.Add(source);
            }

            var paths = await Task.Run(() => WaWDependencyFiles.Find(active, recent, folders, search.Token,
                includeNearby: folder == null), search.Token);
            foreach (string path in paths.OrderByDescending(path => IsMatchingUiFile(active, path))
                         .ThenByDescending(path => IsLikelyMenuSource(active, path)))
            {
                search.Token.ThrowIfCancellationRequested();
                if (folder == null && !IsLikelyMenuSource(active, path) || dependencies.LoadedPaths.Contains(path))
                    continue;
                var source = await Task.Run(() =>
                {
                    var (bytes, _) = WaWDependencyFiles.TryReadZone(path, target, iw4 ? GameVersion.MW2 : GameVersion.WaW);
                    return bytes == null ? null : ReadSource(path, bytes, null);
                }, search.Token);
                search.Token.ThrowIfCancellationRequested();
                if (source != null)
                    dependencies.Add(source);
            }

            WaWMenuDependencies.Source? ReadSource(string path, byte[] data, IReadOnlyList<LocalizedEntry>? localized,
                AssetRecordCollection? loaded = null)
            {
                try { return new WaWMenuDependencies.Source(path, data, localized, target, loaded, iw4); }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
                {
                    FastFileLib.Logging.LogService.Error("Menus", $"{Path.GetFileName(path)} — {ex.Message}");
                    return null;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            FastFileLib.Logging.LogService.Error("Menus", ex.Message);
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
                RefreshMenuFontChoices();
                ItemDef? selected = _menuPreview?.SelectedItem;
                if (menuFilesTreeView.SelectedNode is { } node)
                    MenuFilesTreeView_AfterSelect(menuFilesTreeView, new TreeViewEventArgs(node));
                if (selected != null && _menuPreview?.Menu?.Items.Contains(selected) == true)
                    _menuPreview.SelectItem(selected);
                UpdateMenuDependencyStatus();
            }
        }
    }

    private void RefreshMenuFontChoices()
    {
        if (_menuPreviewFont is not { } fonts)
            return;
        string? current = fonts.SelectedItem as string;
        fonts.BeginUpdate();
        fonts.Items.Clear();
        fonts.Items.Add("System preview font");
        if (_menuDependencies != null)
            fonts.Items.AddRange(_menuDependencies.FontNames.ToArray());
        int selected = current == null ? 0 : fonts.Items.IndexOf(current);
        fonts.SelectedIndex = Math.Max(0, selected);
        fonts.Visible = fonts.Items.Count > 1;
        fonts.EndUpdate();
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
                activeName.StartsWith("mp_", StringComparison.OrdinalIgnoreCase) ||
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
        if (!IsWaWMenuPreview)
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

    private string ActiveWaWPath => _openedFastFile.IsFromZoneFile ? _openedFastFile.ZoneFilePath : _openedFastFile.FfFilePath;

    private string[] SuggestedMenuFiles() => IsWaWMenuPreview && _menuDependencySearch == null
        ? WaWDependencyFiles.SuggestMenuFiles(ActiveWaWPath, _selectedMenuList?.Name, _menuDependencies?.LoadedPaths ?? [])
        : [];

    private static string MenuSourceLabel(int count) =>
        count == 1 ? "Possible source (unverified)" : "Possible sources (unverified)";

    private string MissingMenuMessage(string name)
    {
        if (!IsWaWMenuPreview) return $"Missing menu definition: {name}";
        if (_menuDependencySearch != null) return $"Looking for {name}…";
        var suggestions = SuggestedMenuFiles();
        string next = suggestions.Length > 0
            ? $"{MenuSourceLabel(suggestions.Length)}  •  {string.Join(", ", suggestions)}\n" +
              "Suggested from the menu path and game mode. Use Search Folder… to check for a match."
            : "Use Search Folder… to check another folder of WaW FastFiles for the same platform.";
        return $"Menu definition missing for {name}\n\n{next}\nThe reference stores the menu name only.";
    }

    private void UpdateMenuDependencyStatus()
    {
        if (_menuDependencyStatus == null || _menuDependencySearch != null)
            return;
        if (_menuDependencies == null || _menuPreview?.Menu is not { } menu)
        {
            _menuDependencyStatus.Text = _selectedMenuDef?.ReferenceTarget is { } target
                ? SuggestedMenuFiles().FirstOrDefault() is { } file ? $"Missing {target}  •  {file} (unverified)" : $"Missing {target}"
                : "";
            return;
        }
        var missing = menu.Items.Select(item => item.Text).OfType<string>()
            .Where(text => text.Length > 1 && text[0] == '@' && _menuDependencies.FindText(text[1..]) == null)
            .Concat(menu.Items.Where(i => i.UnresolvedText)
                .Select(i => $"text 0x{i.TextReference:X8}"))
            .Concat(menu.Items.Select(item => item.Window).Prepend(menu.Window)
                .Where(window => window is { WaWBackground.Pointer: not 0 } &&
                    _menuDependencies.FindTexture(window.WaWBackground, _menuDefinitionSource) == null)
                .Select(window => window!.WaWBackground.Name?.TrimStart(',') ?? $"0x{window.WaWBackground.Pointer:X8}"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string source = _selectedMenuDef?.ReferenceTarget != null && _menuDefinitionSource != null
            ? $"Defined in {Path.GetFileName(_menuDefinitionSource.Path)}" : "";
        if (IsMw2Ps3Open && missing.Contains("mw2_main_background", StringComparer.OrdinalIgnoreCase) &&
            !_menuPreview.ShowLayoutGuides)
            source = "Estimated backdrop • Missing mw2_main_background";
        if (menu.HasInferredName || menu.Items.Any(item => item.HasInferredContent))
            source = "Inferred menu references";
        if (IsMw2Ps3Open && missing.Any(name => name.StartsWith("@", StringComparison.Ordinal)))
            source = string.Join("  •  ", new[] { source, "Estimated labels" }.Where(s => s.Length > 0));
        if (!_menuPreview.ShowLayoutGuides && MenuPreviewControl.IsWeaponHud(menu))
            source = "Sample weapon HUD • Select a compass or warning item to preview it";
        string details = missing.Length == 0 ? "" :
            $"Missing: {string.Join(", ", missing.Take(2))}{(missing.Length > 2 ? $" and {missing.Length - 2} more" : "")}";
        _menuDependencyStatus.Text = string.Join("  •  ", new[] { source, details }.Where(s => s.Length > 0));
    }
}
