namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>A single tool window. Floating moves the live controls, preserving edits and selection.</summary>
internal sealed class WorkspacePane : Panel
{
    private readonly Form _owner;
    private readonly Panel _content;
    private readonly ToolStripButton _pin;
    private readonly ToolStripMenuItem _toggle;
    private readonly Splitter _splitter;
    private readonly Button _restore;
    private Form? _window;
    private int _width;
    private bool _compact;

    public WorkspacePane(Form owner, Panel workspace, ToolStripMenuItem view, string title, DockStyle side,
        int width, Control body)
    {
        _owner = owner;
        Dock = side;
        AccessibleName = title;
        _width = Width = owner.LogicalToDeviceUnits(width);
        _splitter = new Splitter
        {
            Dock = side, Width = owner.LogicalToDeviceUnits(5),
            MinSize = owner.LogicalToDeviceUnits(side == DockStyle.Left ? 160 : 230),
            MinExtra = owner.LogicalToDeviceUnits(350)
        };
        _splitter.SplitterMoved += (_, _) => _width = Width;
        _content = new Panel { Dock = DockStyle.Fill };
        var heading = new ToolStripLabel(title) { Font = new Font(owner.Font, FontStyle.Bold), Margin = new Padding(7, 0, 0, 0) };
        var hide = new ToolStripButton(null, null, (_, _) => Collapse())
            { Alignment = ToolStripItemAlignment.Right, ToolTipText = $"Collapse {title}", AccessibleName = $"Collapse {title}" };
        hide.SetGlyph(side == DockStyle.Left ? "\uE76B" : "\uE76C");
        _pin = new ToolStripButton(null, null, (_, _) => ToggleFloat())
            { Alignment = ToolStripItemAlignment.Right, AccessibleName = $"Undock {title}", ToolTipText = $"Undock {title}" };
        _pin.SetGlyph("\uE8A7");
        var header = new ToolStrip(heading, hide, _pin)
        {
            GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top, Padding = new Padding(2, 6, 3, 6),
            Font = owner.Font
        };
        header.DoubleClick += (_, _) => ToggleFloat();
        _content.Controls.Add(body);
        _content.Controls.Add(header);
        Controls.Add(_content);

        _restore = new Button
        {
            Visible = false,
            Dock = DockStyle.Fill, Text = side == DockStyle.Left ? "»" : "«", AccessibleName = $"Show {title}",
            FlatStyle = FlatStyle.Flat, TabStop = true
        };
        _restore.FlatAppearance.BorderSize = 0;
        _restore.Click += (_, _) => Reveal();
        Controls.Add(_restore);
        _toggle = new ToolStripMenuItem(title) { Checked = true };
        _toggle.Click += (_, _) => { if (_toggle.Checked) Collapse(); else Reveal(); };
        view.DropDownItems.Add(_toggle);
        workspace.Controls.Add(_splitter);
        workspace.Controls.Add(this);
    }

    public void Reveal()
    {
        _compact = false;
        if (_window != null) return;
        _restore.Visible = false;
        Width = _width;
        _toggle.Checked = _splitter.Visible = _content.Visible = true;
        _content.BringToFront();
    }

    public void Collapse()
    {
        if (_window != null) DockWindow();
        _toggle.Checked = _splitter.Visible = _content.Visible = false;
        Width = LogicalToDeviceUnits(24);
        _restore.Visible = true;
    }

    public void AdjustForWidth(bool narrow)
    {
        if (narrow && _window == null && _toggle.Checked)
        {
            Collapse();
            _compact = true;
        }
        else if (!narrow && _compact) Reveal();
    }

    public void ToggleFloat()
    {
        if (_window != null) { DockWindow(); return; }
        var window = new Form
        {
            Text = AccessibleName, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.SizableToolWindow,
            StartPosition = FormStartPosition.Manual, Bounds = RectangleToScreen(ClientRectangle),
            MinimumSize = new Size(_splitter.MinSize, LogicalToDeviceUnits(240))
        };
        _window = window;
        _pin.SetGlyph("\uE718");
        _pin.ToolTipText = _pin.AccessibleName = $"Dock {AccessibleName}";
        window.Controls.Add(_content);
        _splitter.Visible = Visible = false;
        window.FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing && _window == window) ReturnContent();
        };
        ThemeManager.ApplyTheme(window);
        window.Show(_owner);
    }

    private void DockWindow()
    {
        var window = _window;
        ReturnContent();
        window?.Close();
    }

    private void ReturnContent()
    {
        _window = null;
        _pin.SetGlyph("\uE8A7");
        _pin.ToolTipText = _pin.AccessibleName = $"Undock {AccessibleName}";
        Controls.Add(_content);
        Visible = true;
        Reveal();
    }

    public void SetInteractive(bool enabled) => _content.Enabled = enabled;
}
