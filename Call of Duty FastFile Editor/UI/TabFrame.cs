namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>
/// WinForms draws only the labels in owner-draw mode. Paint the native tab strip's
/// remaining margin and page frame without covering the page or scroll buttons.
/// </summary>
internal sealed class TabFrame : NativeWindow
{
    private const int Paint = 0x000F;
    private const int Print = 0x0317;
    private const int PrintClient = 0x0318;
    private readonly TabControl _tabs;

    public TabFrame(TabControl tabs)
    {
        _tabs = tabs;
        tabs.HandleCreated += (_, _) => AssignHandle(tabs.Handle);
        tabs.HandleDestroyed += (_, _) => ReleaseHandle();
        if (tabs.IsHandleCreated) AssignHandle(tabs.Handle);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg is not (Paint or Print or PrintClient) || !ThemeManager.IsDark ||
            !_tabs.IsHandleCreated || _tabs.IsDisposed || _tabs.Alignment != TabAlignment.Top) return;

        using var graphics = m.WParam == IntPtr.Zero ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(m.WParam);
        graphics.ExcludeClip(_tabs.DisplayRectangle);
        for (int i = 0; i < _tabs.TabCount; i++)
            graphics.ExcludeClip(_tabs.GetTabRect(i));
        if (_tabs.TabCount > 0 && !_tabs.Multiline &&
            (_tabs.GetTabRect(0).Left < 0 || _tabs.GetTabRect(_tabs.TabCount - 1).Right > _tabs.Width))
        {
            int width = 2 * SystemInformation.HorizontalScrollBarArrowWidth;
            graphics.ExcludeClip(new Rectangle(_tabs.Width - width, 0, width, _tabs.DisplayRectangle.Top));
        }
        using var background = new SolidBrush(ThemeManager.Surface);
        graphics.FillRectangle(background, _tabs.ClientRectangle);
    }
}
