using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using Document = Call_of_Duty_FastFile_Editor.UI.WorkspaceDocuments.Document;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly Panel _workspace = new() { Dock = DockStyle.Fill };
    private readonly AssetExplorer _explorer = new();
    private readonly WorkspaceDocuments _documents = new();
    private readonly Panel _propertyHost = new() { Dock = DockStyle.Fill };
    private readonly Label _emptyWorkspace = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
    private WorkspacePane _leftPane = null!, _rightPane = null!;
    private bool _syncQueued;
    private readonly ToolStripButton _quickSave = new("Save"), _quickUndo = new("Undo"), _quickRedo = new("Redo");
    private readonly ToolStripButton _quickReview = new("Review changes") { Alignment = ToolStripItemAlignment.Right };

    private void InitializeWorkspace(ToolStripMenuItem validate)
    {
        SuspendLayout();
        MinimumSize = new Size(LogicalToDeviceUnits(940), LogicalToDeviceUnits(560));
        var center = new Panel { Dock = DockStyle.Fill };
        _workspace.Controls.Add(center);
        Controls.Add(_workspace);
        _workspace.BringToFront();
        viewToolStripMenuItem.DropDownItems.Add(new ToolStripSeparator());
        _leftPane = new WorkspacePane(this, _workspace, viewToolStripMenuItem, "Asset Explorer", DockStyle.Left, 213, _explorer);
        _rightPane = new WorkspacePane(this, _workspace, viewToolStripMenuItem, "Properties", DockStyle.Right, 278, _propertyHost);
        _workspace.Resize += (_, _) => _rightPane.AdjustForWidth(_workspace.Width < LogicalToDeviceUnits(1230));
        _propertyHost.Controls.Add(_propertyText);
        _explorer.Open += OpenWorkspacePage;
        _documents.Navigate += NavigateDocument;
        var viewport = PageViewport(mainTabControl);
        center.Controls.Add(viewport);
        center.Controls.Add(_documents);
        InitializeWorkspaceTools(center, validate);
        mainTabControl.TabPages.Remove(logsTabPage);
        logsTabPage.Dispose();

        viewport.Controls.Add(_emptyWorkspace);
        _emptyWorkspace.BringToFront();
        mainTabControl.VisibleChanged += (_, _) => QueueWorkspace();
        mainTabControl.SelectedIndexChanged += (_, _) => QueueWorkspace();
        mainTabControl.ControlAdded += (_, _) => QueueWorkspace();
        mainTabControl.ControlRemoved += (_, _) => QueueWorkspace();
        _mapSections.SelectedIndexChanged += (_, _) => QueueWorkspace();
        filesTreeView.AfterSelect += (_, _) => QueueWorkspace();
        menuFilesTreeView.AfterSelect += (_, _) => QueueWorkspace();
        Shown += (_, _) => QueueWorkspace();
        _emptyWorkspace.Text = "Open a FastFile or zone to begin";
        _emptyWorkspace.DoubleClick += (_, _) =>
        {
            if (mainTabControl.Visible) _leftPane.Reveal();
            else openFastFileToolStripMenuItem.PerformClick();
        };
        var open = new ToolStripButton("Open", null, (_, _) => openFastFileToolStripMenuItem.PerformClick());
        _quickSave.Click += (_, _) => saveFastFileToolStripMenuItem.PerformClick();
        _quickUndo.Click += (_, _) => MoveHistory(-1);
        _quickRedo.Click += (_, _) => MoveHistory(1);
        _quickReview.Click += (_, _) => ReviewChanges();
        menuStripTopToolbar.Items.Add(new ToolStripSeparator());
        menuStripTopToolbar.ShowItemToolTips = true;
        foreach (var (button, icon, hint) in new[] { (open, "\uE8E5", "Open FastFile (Ctrl+O)"),
            (_quickSave, "\uE74E", "Save (Ctrl+S)"), (_quickUndo, "\uE7A7", "Undo (Ctrl+Z)"),
            (_quickRedo, "\uE7A6", "Redo (Ctrl+Y)"), (_quickReview, "\uE8F4", "Review staged changes") })
        {
            button.Tag = icon;
            button.ToolTipText = hint;
            button.Padding = new Padding(6, 2, 6, 2);
            menuStripTopToolbar.Items.Add(button);
        }
        saveFastFileToolStripMenuItem.EnabledChanged += (_, _) => _quickSave.Enabled = saveFastFileToolStripMenuItem.Enabled;
        ThemeManager.ThemeChanged += StyleWorkspace;
        Disposed += (_, _) => ThemeManager.ThemeChanged -= StyleWorkspace;
        StyleWorkspace();
        ResumeLayout(true);
    }

    // Keep the native page activation events for lazy inspectors and programmatic links.
    // Clip the native headers because the document strip now owns navigation.
    private static Panel PageViewport(TabControl tabs)
    {
        var viewport = new Panel { Dock = DockStyle.Fill };
        tabs.Dock = DockStyle.None;
        viewport.Controls.Add(tabs);
        void FitPages(object? sender, EventArgs e)
        {
            if (!tabs.IsHandleCreated || tabs.TabCount == 0 || viewport.ClientSize.IsEmpty) return;
            var page = tabs.DisplayRectangle;
            var extra = tabs.ClientSize - page.Size;
            tabs.SetBounds(-page.X, -page.Y, viewport.Width + extra.Width, viewport.Height + extra.Height);
        }
        viewport.Resize += FitPages;
        tabs.HandleCreated += FitPages;
        tabs.VisibleChanged += FitPages;
        tabs.FontChanged += FitPages;
        tabs.ControlAdded += FitPages;
        return viewport;
    }

    private void StyleWorkspace()
    {
        using var font = new Font("Segoe MDL2 Assets", 13, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(ThemeManager.Text);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        foreach (var item in menuStripTopToolbar.Items.OfType<ToolStripButton>())
        {
            if (item.Tag is not string glyph) continue;
            var icon = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(icon))
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.DrawString(glyph, font, brush, new RectangleF(0, 0, 16, 16), format);
            }
            item.Image?.Dispose();
            item.Image = icon;
        }
        QueueWorkspace();
    }

    private void QueueWorkspace()
    {
        if (_syncQueued || !IsHandleCreated || Disposing || IsDisposed) return;
        _syncQueued = true;
        BeginInvoke(() =>
        {
            _syncQueued = false;
            if (IsDisposed || Disposing || _isLoading) return;
            SyncWorkspace();
        });
    }

    private void SyncWorkspace()
    {
        bool loaded = mainTabControl.Visible;
        var pages = loaded ? mainTabControl.TabPages.Cast<TabPage>().ToArray() : [];
        var entries = new List<AssetExplorer.Entry>();
        void AddView(TabPage page)
        {
            string group = page == collision_Map_AssetTabPage || page == zoneFileTabPage ||
                page == assetPoolTabPage || page == _dependencyGraphTab ? "INSPECT"
                : page == _renderedMapPage || page == _entitiesPage ||
                    page.Name is "com_map" or "gfx_map" or "game_map_sp" or "game_map_mp" or "lightdef" ? "WORLD" : "ASSETS";
            string title = page == _renderedMapPage ? "Map Editor" : page == _entitiesPage ? "Entities" : page.Text;
            entries.Add(new(group, title, page));
        }
        foreach (var page in pages)
        {
            if (page == _mapEditorPage)
                foreach (TabPage part in _mapSections.TabPages) AddView(part);
            else AddView(page);
        }
        _explorer.SetEntries(entries.OrderBy(e => e.Group switch { "WORLD" => 0, "ASSETS" => 1, _ => 2 }).ToArray());
        var active = loaded ? mainTabControl.SelectedTab : null;
        if (active == _mapEditorPage) active = _mapSections.SelectedTab;
        _explorer.Highlight(active);
        _documents.RemoveWhere(d => !entries.Any(e => e.Page == d.Page));
        var raw = active == rawFilesPage ? filesTreeView.SelectedNode?.Tag as RawFileNode : null;
        _documents.SelectDocument(active == null ? null : new Document(active, raw));
        _emptyWorkspace.Visible = active == null;
        _emptyWorkspace.Text = loaded ? "Choose a view in Asset Explorer" : "Open a FastFile or zone to begin";
        UpdateWorkspaceProperties(active, raw);
        UpdateWorkspaceTools();
    }

    private void OpenWorkspacePage(TabPage page)
    {
        if (!mainTabControl.Visible || _isLoading) return;
        if (_mapSections.TabPages.Contains(page)) OpenMapPage(page);
        else if (mainTabControl.TabPages.Contains(page)) mainTabControl.SelectedTab = page;
        QueueWorkspace();
    }

    private void NavigateDocument(Document? doc)
    {
        if (!mainTabControl.Visible || _isLoading) return;
        if (doc == null) mainTabControl.SelectedIndex = -1;
        else
        {
            if (doc.Raw is { } raw && filesTreeView.SelectedNode?.Tag != raw)
            {
                if (FindTreeNodeByTag(filesTreeView.Nodes, raw) == null) rawFilesSearchTextBox.Clear();
                if (FindTreeNodeByTag(filesTreeView.Nodes, raw) is not { } node) return;
                filesTreeView.SelectedNode = node;
                if (filesTreeView.SelectedNode != node) return;
                node.EnsureVisible();
            }
            OpenWorkspacePage(doc.Page);
        }
        SyncWorkspace();
    }
}
