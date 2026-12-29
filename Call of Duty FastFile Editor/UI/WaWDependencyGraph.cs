using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWDependencyGraph : UserControl
{
    private readonly string _activePath;
    private readonly Platform _platform;
    private readonly IReadOnlyList<WaWAssetDependency> _references;
    private readonly Dictionary<string, Provider> _providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly GraphCanvas _canvas = new() { Dock = DockStyle.Fill };
    private readonly ListView _details = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false,
        ShowItemToolTips = true, AccessibleName = "References for the selected graph node"
    };
    private readonly TextBox _filter = new()
    {
        Dock = DockStyle.Fill, PlaceholderText = "Filter by name, type, source, #record or provider",
        AccessibleName = "Filter references in the selected node"
    };
    private readonly Label _visibleCount = new() { Dock = DockStyle.Right, AutoSize = true, Padding = new Padding(6, 4, 4, 0) };
    private GraphRow[] _rows = [];
    private GraphRow[] _selectedRows = [];
    private readonly Button _add = new() { Text = "Add FastFiles…", AutoSize = true };
    private readonly Button _scanFolder = new() { Text = "Scan Folder…", AutoSize = true };
    private readonly Button _cancelScan = new() { Text = "Cancel Scan", AutoSize = true, Visible = false };
    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(12, 8, 4, 0) };
    private readonly ToolTip _tooltips = new();
    private CancellationTokenSource? _scan;
    private string? _selectedGroup;
    private int _failed;
    private readonly string _coverage;

    private sealed record Provider(string Path, HashSet<WaWAssetKey> Definitions, bool Partial);
    private sealed record GraphRow(WaWAssetDependency Reference, Provider[] Matches);
    private sealed record Group(string Key, string Label, string Tooltip, GraphRow[] Rows);

    public WaWDependencyGraph(string activePath, Platform platform, IReadOnlyList<WaWAssetDependency> references, int verifiedAssets,
        uint declaredAssets, Action<int> showSource,
        IEnumerable<(string Path, WaWAssetDependencies Assets, bool Partial)> workspace)
    {
        Dock = DockStyle.Fill;
        AccessibleName = "FastFile dependency graph";
        _activePath = activePath;
        _platform = platform;
        _references = references;
        _coverage = verifiedAssets == declaredAssets ? "" :
            $"  •  Partial zone read ({verifiedAssets:N0}/{declaredAssets:N0})";

        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4) };
        tools.Controls.AddRange([_add, _scanFolder, _cancelScan, _status]);
        var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(1100, 550), SplitterDistance = 510 };
        split.Panel1.Controls.Add(_canvas);
        var search = new Panel { Dock = DockStyle.Top, Height = _filter.PreferredHeight + 6, Padding = new Padding(0, 1, 0, 4) };
        search.Controls.Add(_filter);
        search.Controls.Add(_visibleCount);
        _filter.TextChanged += (_, _) => FilterRows();
        _filter.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Escape) return;
            _filter.Clear();
            e.SuppressKeyPress = true;
        };
        split.Panel2.Controls.Add(_details);
        split.Panel2.Controls.Add(search);
        Controls.Add(split);
        Controls.Add(tools);

        _details.Columns.Add("Referenced asset", 210);
        _details.Columns.Add("Type", 80);
        _details.Columns.Add("Referenced by", 175);
        _details.Columns.Add("Provider", 140);
        _details.Resize += (_, _) =>
        {
            int width = Math.Max(424, _details.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2);
            _details.Columns[0].Width = width * 34 / 100;
            _details.Columns[1].Width = width * 14 / 100;
            _details.Columns[2].Width = width * 28 / 100;
            _details.Columns[3].Width = width * 24 / 100;
        };
        _cancelScan.Click += (_, _) => _scan?.Cancel();
        _details.ItemActivate += (_, _) =>
        {
            if (_details.SelectedItems.Count == 1 && _details.SelectedItems[0].Tag is WaWAssetDependency reference)
                showSource(reference.SourceAssetIndex);
        };

        _add.Click += async (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Title = $"Add WaW {platform} FastFiles to the dependency graph",
                Filter = "FastFiles (*.ff)|*.ff",
                Multiselect = true,
                InitialDirectory = Path.GetDirectoryName(_activePath)
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                await ScanAsync(_ => dialog.FileNames);
        };
        _scanFolder.Click += async (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = $"Search this folder and its subfolders for WaW {platform} providers.",
                SelectedPath = Path.GetDirectoryName(_activePath) ?? ""
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                await ScanAsync(token => WaWDependencyFiles.Find(_activePath, [], [dialog.SelectedPath], token, includeNearby: false));
        };

        var targets = references.Select(r => r.Target).Distinct().ToArray();
        foreach (var (path, assets, partial) in workspace)
            _providers[path] = new(path, targets.Where(assets.Defines).ToHashSet(), partial);
        RefreshGraph();
    }

    private async Task ScanAsync(Func<CancellationToken, string[]> findPaths)
    {
        if (_scan != null)
            return;
        using var scan = new CancellationTokenSource();
        _scan = scan;
        var cancellation = scan.Token;
        _add.Enabled = _scanFolder.Enabled = false;
        _cancelScan.Visible = true;
        _status.Text = $"Reading WaW {_platform} FastFiles…";
        var alreadyRead = _providers.Keys.Append(_activePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = _references.Select(reference => reference.Target).Distinct().ToArray();

        try
        {
            var result = await Task.Run(() =>
            {
                var providers = new List<Provider>();
                int failed = 0;
                foreach (string path in findPaths(cancellation).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (alreadyRead.Contains(path))
                        continue;

                    if (ReadProvider(path, targets) is { } provider)
                        providers.Add(provider);
                    else
                        failed++;
                }
                return (providers, failed);
            }, cancellation);

            if (IsDisposed)
                return;
            cancellation.ThrowIfCancellationRequested();
            foreach (var provider in result.providers)
                _providers.Add(provider.Path, provider);
            _failed = result.failed;
            RefreshGraph();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!IsDisposed)
                RefreshGraph();
        }
        finally
        {
            _scan = null;
            if (!IsDisposed)
            {
                _cancelScan.Visible = false;
                _add.Enabled = _scanFolder.Enabled = _references.Count != 0;
            }
        }
    }

    private Provider? ReadProvider(string path, WaWAssetKey[] targets)
    {
        var (data, _) = WaWDependencyFiles.TryReadZone(path, _platform);
        if (data == null)
            return null;

        try
        {
            var (definitions, verified, declared) = WaWAssetDependencies.ReadZone(data, _platform, collectReferences: false);
            return new Provider(path, targets.Where(definitions.Defines).ToHashSet(), verified != declared);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or OverflowException)
        {
            return null;
        }
    }

    private void RefreshGraph()
    {
        var rows = _references.Select(reference => new GraphRow(reference,
            _providers.Values.Where(provider => provider.Definitions.Contains(reference.Target))
                .OrderBy(provider => provider.Path, StringComparer.OrdinalIgnoreCase).ToArray())).ToArray();
        _rows = rows;
        var groups = rows.Where(row => row.Matches.Length > 0)
            .SelectMany(row => row.Matches.Select(provider => (provider.Path, Row: row)))
            .GroupBy(match => match.Path, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => Path.GetFileName(group.Key), StringComparer.OrdinalIgnoreCase)
            .Select(group => new Group(group.Key, Path.GetFileName(group.Key), group.Key, group.Select(match => match.Row).ToArray()))
            .Concat(rows.Where(row => row.Matches.Length == 0)
                .GroupBy(row => row.Reference.Target.Type)
                .OrderBy(group => group.Key.ToString(), StringComparer.Ordinal)
                .Select(group => new Group(group.Key.ToString(), $"Unresolved {group.Key}", "No matching definition in the FastFiles checked.",
                    group.ToArray())))
            .ToArray();

        int unresolved = rows.Count(row => row.Matches.Length == 0);
        int partial = _providers.Values.Count(provider => provider.Partial);
        string fileCount = _providers.Count == 1 ? "1 file checked" : $"{_providers.Count:N0} files checked";
        _status.Text = $"{_platform}  •  {rows.Length:N0} external references  •  {unresolved:N0} unresolved  •  {fileCount}" +
            (partial == 0 ? "" : $" ({partial:N0} partial)") + (_failed == 0 ? "" : $"  •  {_failed:N0} unreadable or incompatible files") + _coverage;
        _add.Enabled = _scanFolder.Enabled = rows.Length != 0;

        _tooltips.RemoveAll();
        _canvas.ClearNodes();
        var root = AddNode(Path.GetFileName(_activePath), rows, null, _activePath);
        root.Width = 185;
        foreach (var group in groups)
            AddNode(group.Label, group.Rows, group.Key, group.Tooltip);
        _canvas.ArrangeNodes();
        var selected = groups.FirstOrDefault(group => group.Key == _selectedGroup);
        ShowRows(selected?.Rows ?? rows, selected?.Key);

        Button AddNode(string label, GraphRow[] nodeRows, string? key, string tooltip)
        {
            string count = nodeRows.Length == 1 ? "1 reference" : $"{nodeRows.Length:N0} references";
            var node = new Button
            {
                Text = $"{label}\n{count}", Width = 210, Height = 47,
                TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true, AccessibleName = label, Tag = key
            };
            node.Click += (_, _) => ShowRows(nodeRows, key);
            _tooltips.SetToolTip(node, tooltip);
            _canvas.Controls.Add(node);
            return node;
        }
    }

    internal void ApplyNodeColors()
    {
        foreach (Button node in _canvas.Controls)
        {
            bool selected = Equals(node.Tag, _selectedGroup);
            node.BackColor = selected ? ThemeManager.Selection : ThemeManager.Surface;
            node.UseVisualStyleBackColor = !ThemeManager.IsDark && !selected;
            node.ForeColor = selected ? SystemColors.HighlightText : ThemeManager.Text;
            if (ThemeManager.IsDark)
                node.FlatAppearance.BorderColor = selected ? ThemeManager.Accent : Color.FromArgb(76, 93, 114);
        }
    }

    private void ShowRows(GraphRow[] rows, string? key)
    {
        _selectedGroup = key;
        _selectedRows = rows.OrderBy(row => row.Reference.Target.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Reference.SourceAssetIndex).ToArray();
        ApplyNodeColors();
        FilterRows();
    }

    internal void ShowSource(int index)
    {
        _filter.Text = $"#{index + 1}";
        if (_selectedGroup != null) ShowRows(_rows, null);
        _filter.Focus();
        _filter.SelectAll();
    }

    private void FilterRows()
    {
        string query = _filter.Text.Trim();
        int? source = query.StartsWith('#') && int.TryParse(query.AsSpan(1), out int number) && number > 0
            ? number - 1 : null;
        bool Matches(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        _details.BeginUpdate();
        try
        {
            _details.Items.Clear();
            foreach (var row in _selectedRows)
            {
                var reference = row.Reference;
                string provider = row.Matches.Length switch
                {
                    0 => "Unresolved",
                    1 => Path.GetFileName(row.Matches[0].Path),
                    _ => $"{row.Matches.Length} matching FastFiles"
                };
                if (source.HasValue && source != reference.SourceAssetIndex) continue;
                if (!source.HasValue && query.Length > 0 && !Matches(reference.Target.Name) && !Matches(reference.Target.Type.ToString()) &&
                    !Matches(reference.SourceName) && !Matches(provider) && !row.Matches.Any(m => Matches(Path.GetFileName(m.Path))))
                    continue;
                var item = new ListViewItem([reference.Target.Name, reference.Target.Type.ToString(), $"#{reference.SourceAssetIndex + 1}  {reference.SourceName}", provider])
                {
                    Tag = reference,
                    ToolTipText = $"{reference.Target.Name}\n{reference.SourceName} (#{reference.SourceAssetIndex + 1}) at 0x{reference.SourceOffset:X}" +
                        (row.Matches.Length == 0 ? "" : "\n" + string.Join("\n", row.Matches.Select(match => match.Path)))
                };
                _details.Items.Add(item);
            }
        }
        finally
        {
            _details.EndUpdate();
            _visibleCount.Text = $"{_details.Items.Count:N0} of {_selectedRows.Length:N0}";
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _scan?.Cancel();
            _tooltips.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class GraphCanvas : Panel
    {
        public GraphCanvas()
        {
            AutoScroll = true;
            DoubleBuffered = true;
            BackColor = SystemColors.Window;
        }

        public void ClearNodes()
        {
            while (Controls.Count > 0)
                Controls[0].Dispose();
            AutoScrollPosition = Point.Empty;
        }

        public void ArrangeNodes()
        {
            const int margin = 20;
            const int step = 64;
            int width = Math.Clamp((ClientSize.Width - 80) / 2, 140, 210);
            int destinationX = Math.Max(width + 60, ClientSize.Width - width - margin);
            for (int i = 0; i < Controls.Count; i++)
            {
                Controls[i].Width = i == 0 ? Math.Min(185, width) : width;
                var position = i == 0
                    ? new Point(margin, Math.Max(margin, (Math.Min(ClientSize.Height, Math.Max(120, (Controls.Count - 1) * step)) - 47) / 2))
                    : new Point(destinationX, margin + (i - 1) * step);
                Controls[i].Location = position + (Size)AutoScrollPosition;
            }
            AutoScrollMinSize = new Size(Controls.Count > 1 ? destinationX + width + 5 : 210,
                margin + Math.Max(1, Controls.Count - 1) * step);
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ArrangeNodes();
        }

        protected override void OnScroll(ScrollEventArgs se)
        {
            base.OnScroll(se);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Controls.Count < 2)
                return;

            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var arrow = new System.Drawing.Drawing2D.AdjustableArrowCap(4, 5);
            using var pen = new Pen(ThemeManager.Muted, 1.4f) { CustomEndCap = arrow };
            var root = Controls[0].Bounds;
            var start = new Point(root.Right, root.Top + root.Height / 2);
            for (int i = 1; i < Controls.Count; i++)
            {
                var node = Controls[i].Bounds;
                var end = new Point(node.Left - 2, node.Top + node.Height / 2);
                int middle = (start.X + end.X) / 2;
                e.Graphics.DrawBezier(pen, start, new Point(middle, start.Y), new Point(middle, end.Y), end);
            }
        }
    }
}
