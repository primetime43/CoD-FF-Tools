using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Xml;
using Be.Windows.Forms;
using FastFileLib;
using Call_of_Duty_FastFile_Editor.Constants;
using ICSharpCode.TextEditor; // TextEditorControlEx lives here (in the TextEditorEx assembly)
using ICSharpCode.TextEditor.Document;

namespace Call_of_Duty_FastFile_Editor.UI
{
    public enum AppTheme
    {
        Light,
        Dark
    }

    /// <summary>
    /// Central light/dark theming for the whole application.
    ///
    /// Forms are themed automatically: <see cref="Initialize"/> hooks
    /// <see cref="Application.Idle"/> and themes any newly-opened form (including
    /// modal dialogs) the moment it appears, so individual forms don't need to opt
    /// in. Call <see cref="SetTheme"/> from the View &gt; Dark Mode toggle to switch
    /// at runtime; the choice is persisted under %APPDATA%.
    /// </summary>
    public static class ThemeManager
    {
        public static AppTheme Current { get; private set; } = AppTheme.Light;
        private static bool _highContrast = SystemInformation.HighContrast;
        public static bool IsDark => Current == AppTheme.Dark && !_highContrast;

        /// <summary>Raised after the active theme changes (forms already re-themed).</summary>
        public static event Action? ThemeChanged;

        private static readonly Color DarkWindow = Color.FromArgb(23, 27, 34);
        private static readonly Color DarkSurface = Color.FromArgb(35, 42, 53);
        private static readonly Color DarkControl = Color.FromArgb(29, 35, 44);
        private static readonly Color DarkAlternate = Color.FromArgb(32, 39, 49);
        private static readonly Color DarkBorder = Color.FromArgb(57, 69, 84);
        private static readonly Color DarkHover = Color.FromArgb(49, 63, 80);
        private static readonly Color DarkText = Color.FromArgb(232, 237, 244);
        private static readonly Color DarkTextDim = Color.FromArgb(169, 182, 199);
        private static readonly Color DarkSelection = Color.FromArgb(32, 83, 132);
        private static readonly Color DarkSelectionText = Color.White;
        internal static Color Text => IsDark ? DarkText : SystemColors.WindowText;
        internal static Color Muted => IsDark ? DarkTextDim : SystemColors.GrayText;
        internal static Color Surface => IsDark ? DarkSurface : SystemColors.Control;
        internal static Color Border => IsDark ? Color.FromArgb(66, 80, 98) : SystemColors.ControlDark;
        internal static Color Canvas => IsDark ? DarkControl : SystemColors.Window;
        internal static Color Accent => IsDark ? Color.FromArgb(115, 191, 255) : SystemColors.HotTrack;
        internal static Color Selection => IsDark ? DarkSelection : SystemColors.Highlight;
        internal static Color Success => IsDark ? Color.FromArgb(109, 216, 166) : Color.DarkGreen;
        internal static Color Warning => IsDark ? Color.FromArgb(255, 202, 113) : Color.DarkOrange;
        internal static Color Error => IsDark ? Color.FromArgb(255, 142, 148) : Color.Firebrick;
        internal static Color InfoBackground => IsDark ? Color.FromArgb(37, 59, 83) : Color.FromArgb(231, 239, 248);
        internal static Color WarningBackground => IsDark ? Color.FromArgb(75, 57, 30) : Color.FromArgb(255, 246, 216);
        internal static Color ErrorBackground => IsDark ? Color.FromArgb(80, 40, 49) : Color.MistyRose;
        internal static Color SuccessBackground => IsDark ? Color.FromArgb(27, 65, 51) : Color.Honeydew;

        // A tab can be detached and reattached or disposed without closing its form.
        // Keep its original light settings without holding the entire control tree alive.
        private sealed class ControlState
        {
            public string? Highlighting;
            public bool Script;
            public bool GridLines;
            public bool VisualHeaders;
            public Color GridBackground;
            public Color GridLinesColor;
            public Color Alternate;
            public BorderStyle Border;
            public FlatStyle FlatStyle;
            public DrawMode ComboDrawMode;
            public Color LabelColor;
        }
        private static readonly ConditionalWeakTable<Control, ControlState> States = new();

        private static bool _initialized;

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            Current = LoadPersistedTheme();
            RegisterDarkSyntaxMode();
            ApplyToolStripRenderer();
            Application.Idle += OnApplicationIdle;
        }

        /// <summary>Switches the active theme, re-themes every open form, and persists the choice.</summary>
        public static void SetTheme(AppTheme theme)
        {
            if (Current == theme) return;
            Current = theme;
            PersistTheme(theme);
            RefreshTheme();
        }

        private static void RefreshTheme()
        {
            ApplyToolStripRenderer();
            foreach (Form form in Application.OpenForms.Cast<Form>().ToArray())
            {
                ApplyTheme(form);
                form.Refresh();
            }

            ThemeChanged?.Invoke();
        }

        public static void Toggle() => SetTheme(Current == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark);

        private static void OnApplicationIdle(object? sender, EventArgs e)
        {
            if (_highContrast != SystemInformation.HighContrast)
            {
                _highContrast = SystemInformation.HighContrast;
                RefreshTheme();
                return;
            }
            foreach (Form form in Application.OpenForms.Cast<Form>().ToArray())
            {
                if (!States.TryGetValue(form, out _)) ApplyTheme(form);
            }
        }

        /// <summary>Applies the current theme to a control and all of its descendants.</summary>
        public static void ApplyTheme(Control root)
        {
            if (root == null || root.IsDisposed || root.Disposing) return;
            ApplyToControl(root);
        }

        private static void ApplyToControl(Control control)
        {
            bool dark = IsDark;
            var state = States.GetValue(control, WireControl);
            ApplyNativeTheme(control);
            if (control is not ToolStrip && control.ContextMenuStrip is { } context)
                ApplyTheme(context);

            switch (control)
            {
                case TextEditorControlEx editor:
                    ThemeTextEditor(editor, dark, state);
                    return; // don't recurse into the editor's internal child controls

                case HexBox hex:
                    hex.BackColor = dark ? DarkControl : SystemColors.Window;
                    hex.ForeColor = dark ? DarkText : SystemColors.WindowText;
                    return;

                case ToolStrip strip:
                    strip.BackColor = Surface;
                    strip.ForeColor = dark ? DarkText : SystemColors.ControlText;
                    foreach (ToolStripItem item in strip.Items) ThemeItem(item);
                    return;

                case ListView listView:
                    ThemeListView(listView, dark, state);
                    break;

                case TreeView tree:
                    tree.BackColor = dark ? DarkControl : SystemColors.Window;
                    tree.ForeColor = dark ? DarkText : SystemColors.WindowText;
                    tree.BorderStyle = dark ? BorderStyle.FixedSingle : state.Border;
                    tree.LineColor = dark ? DarkBorder : SystemColors.GrayText;
                    break;

                case TabControl tab:
                    ThemeTabControl(tab, dark);
                    break;

                case DataGridView grid:
                    ThemeDataGridView(grid, dark, state);
                    foreach (var bar in grid.Controls.OfType<ScrollBar>()) ApplyTheme(bar);
                    return;

                case Button button:
                    bool primary = !_highContrast && button.FindForm()?.AcceptButton == button &&
                        button.DialogResult != DialogResult.Cancel;
                    button.FlatStyle = dark || primary ? FlatStyle.Flat : state.FlatStyle;
                    button.FlatAppearance.BorderColor = primary ? Color.FromArgb(21, 100, 179) : Border;
                    button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(23, 117, 206) : dark ? DarkHover : Color.Empty;
                    button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(16, 80, 146) : dark ? DarkSelection : Color.Empty;
                    button.BackColor = primary ? Color.FromArgb(17, 101, 184) : Surface;
                    button.UseVisualStyleBackColor = !dark && !primary;
                    button.ForeColor = primary ? Color.White : dark ? DarkText : SystemColors.ControlText;
                    break;

                case LinkLabel link: // must precede Label (LinkLabel : Label)
                    link.BackColor = Color.Transparent;
                    link.LinkColor = Accent;
                    link.VisitedLinkColor = dark ? Color.Plum : Color.Purple;
                    link.ActiveLinkColor = dark ? Color.FromArgb(120, 180, 230) : SystemColors.HotTrack;
                    break;

                case Label:
                    control.BackColor = Color.Transparent;
                    control.ForeColor = dark ? ReadableText(state.LabelColor) : state.LabelColor;
                    break;

                case CheckBox:
                case RadioButton:
                    control.BackColor = Color.Transparent;
                    control.ForeColor = dark ? DarkText : SystemColors.ControlText;
                    break;

                case PropertyGrid properties:
                    properties.ViewBackColor = dark ? DarkControl : SystemColors.Window;
                    properties.ViewForeColor = Text;
                    properties.LineColor = dark ? DarkBorder : SystemColors.InactiveBorder;
                    properties.HelpBackColor = properties.CategorySplitterColor = Surface;
                    properties.HelpForeColor = properties.CategoryForeColor = Text;
                    properties.SelectedItemWithFocusBackColor = Selection;
                    properties.SelectedItemWithFocusForeColor = SystemColors.HighlightText;
                    properties.BackColor = Surface;
                    properties.ForeColor = Text;
                    return;

                case ComboBox combo:
                    combo.FlatStyle = dark ? FlatStyle.Flat : state.FlatStyle;
                    if (combo.DropDownStyle == ComboBoxStyle.DropDownList && state.ComboDrawMode == DrawMode.Normal)
                        combo.DrawMode = dark ? DrawMode.OwnerDrawFixed : DrawMode.Normal;
                    combo.BackColor = dark ? DarkControl : SystemColors.Window;
                    combo.ForeColor = Text;
                    break;

                case TextBoxBase input:
                    input.BorderStyle = dark && state.Border == BorderStyle.Fixed3D ? BorderStyle.FixedSingle : state.Border;
                    input.BackColor = Canvas;
                    input.ForeColor = Text;
                    break;
                case NumericUpDown:
                case ListBox:
                    control.BackColor = dark ? DarkControl : SystemColors.Window;
                    control.ForeColor = dark ? DarkText : SystemColors.WindowText;
                    break;

                case SplitContainer split:
                    split.BackColor = dark ? DarkWindow : SystemColors.Control;
                    split.Panel1.BackColor = dark ? DarkWindow : SystemColors.Control;
                    split.Panel2.BackColor = dark ? DarkWindow : SystemColors.Control;
                    break;

                case TabPage page:
                    page.UseVisualStyleBackColor = false;
                    page.BackColor = dark ? DarkWindow : SystemColors.Control;
                    page.ForeColor = dark ? DarkText : SystemColors.ControlText;
                    break;

                default:
                    control.BackColor = dark ? DarkWindow : SystemColors.Control;
                    control.ForeColor = dark ? DarkText : SystemColors.ControlText;
                    break;
            }

            foreach (Control child in control.Controls)
                ApplyToControl(child);

            if (control is StringTableViewer tableViewer)
                tableViewer.ApplyGridTheme(dark);
            if (control is WaWDependencyGraph graph)
                graph.ApplyNodeColors();
            if (control is ZoneByteView) control.Invalidate();
        }

        private static ControlState WireControl(Control control)
        {
            var state = new ControlState();
            if (control is Form or Panel or GroupBox or TabControl or UserControl or SplitContainer &&
                control is not TextEditorControlEx)
                control.ControlAdded += (_, e) =>
                {
                    if (e.Control != null) ApplyTheme(e.Control);
                };
            if (HasNativeTheme(control))
                control.HandleCreated += (_, _) => ApplyNativeTheme(control);
            switch (control)
            {
                case ToolStrip strip:
                    strip.ItemAdded += (_, e) => { if (e.Item != null) ThemeItem(e.Item); };
                    break;
                case Label label:
                    state.LabelColor = label.ForeColor == DarkText ? SystemColors.ControlText : label.ForeColor;
                    // Status labels change color after validation, loading or editing.
                    label.ForeColorChanged += (_, _) =>
                    {
                        if (label.ForeColor == (IsDark ? ReadableText(state.LabelColor) : state.LabelColor)) return;
                        state.LabelColor = label.ForeColor;
                        if (IsDark) label.ForeColor = ReadableText(state.LabelColor);
                    };
                    break;
                case ComboBox combo:
                    state.FlatStyle = combo.FlatStyle;
                    state.ComboDrawMode = combo.DrawMode;
                    if (combo.DrawMode == DrawMode.Normal) combo.DrawItem += Combo_DrawItem;
                    break;
                case Button button:
                    state.FlatStyle = button.FlatStyle;
                    button.Paint += PaintDisabledButton;
                    break;
                case TreeView tree:
                    state.Border = tree.BorderStyle;
                    break;
                case TextBoxBase input:
                    state.Border = input.BorderStyle;
                    break;
                case TabControl tab:
                    tab.DrawItem += TabControl_DrawItem;
                    _ = new TabFrame(tab);
                    break;
                case ListView list:
                    state.GridLines = list.GridLines;
                    state.Border = list.BorderStyle;
                    list.DrawColumnHeader += ListView_DrawColumnHeader;
                    list.DrawItem += (_, e) => e.DrawDefault =
                        list.View != View.Details || list.CheckBoxes || list.SmallImageList != null;
                    list.DrawSubItem += ListView_DrawSubItem;
                    break;
                case DataGridView grid:
                    state.GridBackground = grid.BackgroundColor;
                    state.GridLinesColor = grid.GridColor;
                    state.VisualHeaders = grid.EnableHeadersVisualStyles;
                    state.Alternate = grid.AlternatingRowsDefaultCellStyle.BackColor;
                    state.Border = grid.BorderStyle;
                    grid.EditingControlShowing += (_, e) => ApplyTheme(e.Control);
                    break;
            }
            return state;
        }

        private static void ThemeItem(ToolStripItem item)
        {
            EditorStyle.RefreshGlyph(item);
            if (item is ToolStripControlHost host)
                ApplyTheme(host.Control);
            if (item is ToolStripDropDownItem { HasDropDownItems: true } menu)
                ApplyTheme(menu.DropDown);
        }

        private static Color ReadableText(Color color)
        {
            if (color == Color.DarkGreen || color == Color.Green) return Success;
            if (color == Color.DarkRed || color == Color.Red || color == Color.Firebrick || color == Color.OrangeRed) return Error;
            if (color == Color.DarkOrange) return Warning;
            if (color == Color.Blue || color == Color.DarkBlue || color == SystemColors.HotTrack) return Accent;
            if (color == SystemColors.GrayText || color == Color.Gray || color == Color.DarkGray ||
                color == Color.DimGray) return DarkTextDim;
            return color.GetBrightness() > .6f ? color : DarkText;
        }

        private static void PaintDisabledButton(object? sender, PaintEventArgs e)
        {
            // The flat WinForms button draws disabled text in a fixed shadow color.
            if (_highContrast || sender is not Button { Enabled: false, Image: null, BackgroundImage: null,
                TextAlign: ContentAlignment.MiddleCenter } button || button.Text.Length == 0) return;
            if (!IsDark && button.FindForm()?.AcceptButton != button) return;
            int border = button.FlatAppearance.BorderSize;
            var bounds = Rectangle.Inflate(button.ClientRectangle, -border, -border);
            using var fill = new SolidBrush(IsDark ? DarkControl : SystemColors.Control);
            e.Graphics.FillRectangle(fill, bounds);
            TextRenderer.DrawText(e.Graphics, button.Text, button.Font, bounds, Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak |
                (button.UseMnemonic ? TextFormatFlags.HidePrefix : TextFormatFlags.NoPrefix));
        }

        private static void Combo_DrawItem(object? sender, DrawItemEventArgs e)
        {
            if (sender is not ComboBox combo) return;
            bool selected = e.State.HasFlag(DrawItemState.Selected);
            using var fill = new SolidBrush(selected ? Selection : combo.BackColor);
            e.Graphics.FillRectangle(fill, e.Bounds);
            if ((uint)e.Index < combo.Items.Count)
                TextRenderer.DrawText(e.Graphics, combo.GetItemText(combo.Items[e.Index]), e.Font, e.Bounds,
                    !combo.Enabled ? Muted : selected ? SystemColors.HighlightText : Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (e.State.HasFlag(DrawItemState.Focus)) e.DrawFocusRectangle();
        }

        #region ListView

        private static void ThemeListView(ListView listView, bool dark, ControlState state)
        {
            listView.BackColor = dark ? DarkControl : SystemColors.Window;
            listView.ForeColor = dark ? DarkText : SystemColors.WindowText;
            listView.BorderStyle = dark ? BorderStyle.FixedSingle : state.Border;
            listView.GridLines = !dark && state.GridLines;
            listView.OwnerDraw = dark;
        }

        private static TextFormatFlags ColumnFlags(ColumnHeader? column) =>
            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | (column?.TextAlign switch
            {
                HorizontalAlignment.Right => TextFormatFlags.Right,
                HorizontalAlignment.Center => TextFormatFlags.HorizontalCenter,
                _ => TextFormatFlags.Left
            });

        private static void ListView_DrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
        {
            if (sender is not ListView list || !IsDark ||
                e.Item is not { } item || e.SubItem == null)
            {
                e.DrawDefault = true;
                return;
            }
            bool selected = item.Selected && (list.Focused || !list.HideSelection) &&
                (list.FullRowSelect || e.ColumnIndex == 0);
            Color background = item.BackColor;
            if (selected) background = DarkSelection;
            else if (background == list.BackColor || background == SystemColors.Window)
                background = (e.ItemIndex & 1) == 0 ? DarkControl : DarkAlternate;
            else if (background.GetBrightness() > .5f)
            {
                // Preserve category tints in the hex and collision material lists.
                int min = Math.Min(background.R, Math.Min(background.G, background.B));
                background = Color.FromArgb(32 + (background.R - min) / 3,
                    38 + (background.G - min) / 3, 48 + (background.B - min) / 3);
            }
            using var fill = new SolidBrush(background);
            e.Graphics.FillRectangle(fill, e.Bounds);
            if (e.Bounds.Width <= 6) return;
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, item.Font, Rectangle.Inflate(e.Bounds, -3, 0),
                selected ? DarkSelectionText : ReadableText(item.ForeColor), ColumnFlags(e.Header));
        }

        private static void ListView_DrawColumnHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
        {
            using var back = new SolidBrush(e.State.HasFlag(ListViewItemStates.Hot) ? DarkHover : DarkSurface);
            e.Graphics.FillRectangle(back, e.Bounds);
            using (var pen = new Pen(DarkBorder))
                e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom);

            var textBounds = Rectangle.Inflate(e.Bounds, -4, 0);
            if (textBounds.Width > 0)
                TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? string.Empty, e.Font, textBounds, DarkText, ColumnFlags(e.Header));
        }

        #endregion

        #region TabControl (dark tab buttons via owner-draw)

        private static void ThemeTabControl(TabControl tab, bool dark)
        {
            tab.BackColor = dark ? DarkWindow : SystemColors.Control;

            tab.DrawMode = dark ? TabDrawMode.OwnerDrawFixed : TabDrawMode.Normal;
            tab.Invalidate();
        }

        private static void TabControl_DrawItem(object? sender, DrawItemEventArgs e)
        {
            var tab = (TabControl)sender!;
            if ((uint)e.Index >= tab.TabCount) return;
            var page = tab.TabPages[e.Index];
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;

            using (var back = new SolidBrush(selected ? DarkControl : DarkSurface))
                e.Graphics.FillRectangle(back, e.Bounds);

            if (selected)
            {
                using var accent = new SolidBrush(Accent);
                int line = tab.LogicalToDeviceUnits(2);
                e.Graphics.FillRectangle(accent, e.Bounds.Left, e.Bounds.Top, e.Bounds.Width, line);
            }
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(e.Graphics, page.Text, e.Font, e.Bounds,
                selected ? DarkText : DarkTextDim, flags);
        }

        #endregion

        #region DataGridView

        private static void ThemeDataGridView(DataGridView grid, bool dark, ControlState state)
        {
            grid.AlternatingRowsDefaultCellStyle.BackColor = dark ? DarkAlternate : state.Alternate;
            if (dark)
            {
                grid.EnableHeadersVisualStyles = false;
                grid.BackgroundColor = DarkWindow;
                grid.GridColor = DarkBorder;
                grid.BorderStyle = state.Border == BorderStyle.None ? BorderStyle.None : BorderStyle.FixedSingle;

                grid.DefaultCellStyle.BackColor = DarkControl;
                grid.DefaultCellStyle.ForeColor = DarkText;
                grid.DefaultCellStyle.SelectionBackColor = DarkSelection;
                grid.DefaultCellStyle.SelectionForeColor = DarkSelectionText;

                grid.ColumnHeadersDefaultCellStyle.BackColor = DarkSurface;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = DarkText;
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = DarkSurface;
                grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = DarkText;
                grid.RowHeadersDefaultCellStyle.BackColor = DarkSurface;
                grid.RowHeadersDefaultCellStyle.ForeColor = DarkText;
                grid.RowHeadersDefaultCellStyle.SelectionBackColor = DarkSelection;
            }
            else
            {
                grid.EnableHeadersVisualStyles = state.VisualHeaders;
                grid.BackgroundColor = state.GridBackground;
                grid.GridColor = state.GridLinesColor;
                grid.BorderStyle = state.Border;
                grid.DefaultCellStyle.BackColor = SystemColors.Window;
                grid.DefaultCellStyle.ForeColor = SystemColors.WindowText;
                grid.DefaultCellStyle.SelectionBackColor = SystemColors.Highlight;
                grid.DefaultCellStyle.SelectionForeColor = SystemColors.HighlightText;
                grid.ColumnHeadersDefaultCellStyle.BackColor = SystemColors.Control;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = SystemColors.ControlText;
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = SystemColors.Highlight;
                grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = SystemColors.HighlightText;
                grid.RowHeadersDefaultCellStyle.SelectionBackColor = SystemColors.Highlight;
                grid.RowHeadersDefaultCellStyle.BackColor = SystemColors.Control;
                grid.RowHeadersDefaultCellStyle.ForeColor = SystemColors.ControlText;
            }
        }

        #endregion

        #region ICSharpCode text editor

        private const string DarkHighlightingName = "C# Dark";

        private static bool _darkSyntaxRegistered;

        internal static void SetScriptMode(TextEditorControlEx editor, bool enabled)
        {
            var state = States.GetValue(editor, WireControl);
            if (state.Script == enabled) return;
            state.Script = enabled;
            RegisterDarkSyntaxMode();
            ThemeTextEditor(editor, IsDark, state);
        }

        private static void ThemeTextEditor(TextEditorControlEx editor, bool dark, ControlState state)
        {
            editor.BackColor = dark ? DarkControl : SystemColors.Window;
            // The text area owns its syntax colors. Its separate native scrollbars still need the window theme.
            if (editor.ActiveTextAreaControl is { } area)
            {
                ApplyTheme(area.VScrollBar);
                ApplyTheme(area.HScrollBar);
            }

            // Capture the editor's normal (light) highlighter the first time we see it.
            state.Highlighting ??= string.IsNullOrEmpty(editor.SyntaxHighlighting) ? "C#" : editor.SyntaxHighlighting;

            // The stock "C#" token colors were authored for a white background (dark-blue
            // keywords, etc.) and become unreadable on dark. Swap to the dark-recolored
            // "C# Dark" definition in dark mode, and back to the original in light mode.
            string targetHl = state.Script ? (dark ? "WaW Dark" : "WaW") : dark ? DarkHighlightingName : state.Highlighting;
            try
            {
                if (!string.Equals(editor.SyntaxHighlighting, targetHl, StringComparison.OrdinalIgnoreCase))
                    editor.SyntaxHighlighting = targetHl;
            }
            catch { /* unknown highlighter name — keep current */ }

            // The .xshd only defines token colors; the editor "environment" (page
            // background, default text, gutter, selection) still needs theming.
            if (editor.Document?.HighlightingStrategy is DefaultHighlightingStrategy hl)
            {
                void Set(string name, Color fore, Color back) =>
                    hl.SetColorFor(name, new HighlightColor(fore, back, false, false));

                if (dark)
                {
                    Set("Default", DarkText, DarkControl);
                    Set("LineNumbers", DarkTextDim, DarkSurface);
                    Set("CaretMarker", DarkHover, DarkHover);
                    Set("Selection", DarkSelectionText, DarkSelection);
                    Set("VRuler", DarkBorder, DarkControl);
                    Set("FoldLine", DarkTextDim, DarkSurface);
                    Set("FoldMarker", DarkText, DarkSurface);
                    Set("EOLMarkers", DarkBorder, DarkControl);
                    Set("SpaceMarkers", DarkBorder, DarkControl);
                    Set("TabMarkers", DarkBorder, DarkControl);
                }
                else
                {
                    Color win = SystemColors.Window;
                    Color gutter = Color.FromArgb(224, 224, 224);
                    Set("Default", SystemColors.WindowText, win);
                    Set("LineNumbers", Color.Gray, win);
                    Set("CaretMarker", Color.Yellow, Color.Yellow);
                    Set("Selection", Color.White, SystemColors.Highlight);
                    Set("VRuler", gutter, win);
                    Set("FoldLine", Color.FromArgb(128, 128, 128), Color.White);
                    Set("FoldMarker", Color.FromArgb(50, 50, 50), Color.White);
                    Set("EOLMarkers", gutter, win);
                    Set("SpaceMarkers", gutter, win);
                    Set("TabMarkers", gutter, win);
                }
            }

            editor.Refresh();
        }

        // Registers the embedded "C# Dark" .xshd with the editor's highlighting manager.
        private static void RegisterDarkSyntaxMode()
        {
            if (_darkSyntaxRegistered) return;
            try
            {
                var asm = typeof(ThemeManager).Assembly;
                string? resName = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("CSharp-Dark.xshd", StringComparison.OrdinalIgnoreCase));
                if (resName == null) return;

                using var stream = asm.GetManifestResourceStream(resName);
                if (stream == null) return;
                using var reader = new StreamReader(stream);
                string xshd = reader.ReadToEnd();

                HighlightingManager.Manager.AddSyntaxModeFileProvider(new EditorSyntaxModeProvider(xshd));
                _darkSyntaxRegistered = true;
            }
            catch { /* fall back to the light highlighter if registration fails */ }
        }

        private sealed class EditorSyntaxModeProvider(string darkCSharp) : ISyntaxModeFileProvider
        {
            public ICollection<SyntaxMode> SyntaxModes { get; } = [
                new("CSharp-Dark.xshd", DarkHighlightingName, ".csdark"),
                new("WaW.xshd", "WaW", ".gsc;.csc"),
                new("WaW-Dark.xshd", "WaW Dark", ".gscdark")
            ];

            public XmlTextReader GetSyntaxModeFile(SyntaxMode syntaxMode) =>
                new(new StringReader(syntaxMode.Name == DarkHighlightingName ? darkCSharp :
                    ScriptSyntax(syntaxMode.Name, syntaxMode.Name == "WaW Dark")));

            private static string ScriptSyntax(string name, bool dark)
            {
                static string Keys(IEnumerable<string> words) => string.Concat(words.Select(w => $"<Key word=\"{w}\"/>"));
                string comment = dark ? "#87B878" : "#21723C";
                return $"""
                    <SyntaxDefinition name="{name}" extensions=".gsc;.csc">
                      <Properties><Property name="LineComment" value="//"/></Properties>
                      <Digits name="Digits" bold="false" italic="false" color="{(dark ? "#B5CEA8" : "#755018")}"/>
                      <RuleSets><RuleSet ignorecase="true">
                        <Delimiters>&amp;&lt;&gt;~!%^*()-+=|\#/&#123;&#125;[]:;"' ,&#9;.?</Delimiters>
                        <Span name="Comment" color="{comment}" stopateol="true"><Begin>//</Begin></Span>
                        <Span name="Block" color="{comment}" stopateol="false"><Begin>/*</Begin><End>*/</End></Span>
                        <Span name="Developer" color="{comment}" stopateol="false"><Begin>/#</Begin><End>#/</End></Span>
                        <Span name="String" color="{(dark ? "#E6A789" : "#A31515")}" stopateol="true" escapecharacter="\">
                          <Begin>"</Begin><End>"</End>
                        </Span>
                        <MarkPrevious bold="false" italic="false" color="{(dark ? "#DCDCAA" : "#795E26")}">(</MarkPrevious>
                        <KeyWords name="Language" bold="true" italic="false" color="{(dark ? "#7CC6FF" : "#1649A8")}">
                          {Keys(WaWScriptWorkspace.Keywords)}
                        </KeyWords>
                        <KeyWords name="Events" bold="true" italic="false" color="{(dark ? "#DA98D2" : "#843C91")}">
                          <Key word="include"/><Key word="using_animtree"/>{Keys(WaWScriptWorkspace.Events)}
                        </KeyWords>
                      </RuleSet></RuleSets>
                    </SyntaxDefinition>
                    """;
            }

            public void UpdateSyntaxModeList() { }
        }

        #endregion

        #region ToolStrip / menu renderer

        private static void ApplyToolStripRenderer()
        {
            bool dark = IsDark;
            ToolStripManager.Renderer = new ThemedToolStripRenderer(
                dark ? new DarkColorTable() : new ProfessionalColorTable(), dark);
        }

        private sealed class ThemedToolStripRenderer(ProfessionalColorTable table, bool dark) : ToolStripProfessionalRenderer(table)
        {
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                if (e.ToolStrip is ToolStripDropDown || SystemInformation.HighContrast)
                {
                    base.OnRenderToolStripBorder(e);
                    return;
                }
                using var edge = new Pen(dark ? DarkBorder : Color.FromArgb(210, 216, 223));
                int y = e.ToolStrip.Dock == DockStyle.Bottom ? 0 : e.ToolStrip.Height - 1;
                e.Graphics.DrawLine(edge, 0, y, e.ToolStrip.Width, y);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                if (!e.Vertical || SystemInformation.HighContrast) { base.OnRenderSeparator(e); return; }
                using var pen = new Pen(Border);
                int x = e.Item.Width / 2, gap = e.Item.Height / 5;
                e.Graphics.DrawLine(pen, x, gap, x, e.Item.Height - gap);
            }

            private static readonly Color CheckedFill = Color.FromArgb(20, 90, 148);
            private static readonly Color CheckedHover = Color.FromArgb(26, 103, 165);
            private static readonly Color CheckedPressed = Color.FromArgb(15, 68, 113);

            protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
            {
                if (e.Item is not ToolStripButton { CheckState: not CheckState.Unchecked } button)
                {
                    if (SystemInformation.HighContrast) base.OnRenderButtonBackground(e);
                    else if (e.Item.Enabled && (e.Item.Selected || e.Item.Pressed))
                    {
                        using var hover = new SolidBrush(dark ? (e.Item.Pressed ? DarkSelection : DarkHover) :
                            e.Item.Pressed ? Color.FromArgb(195, 218, 242) : Color.FromArgb(218, 232, 247));
                        e.Graphics.FillRectangle(hover, new Rectangle(Point.Empty, e.Item.Size));
                    }
                    return;
                }

                bool highContrast = SystemInformation.HighContrast;
                Color fill = !button.Enabled ? (dark ? DarkControl : SystemColors.Control) :
                    highContrast ? SystemColors.Highlight :
                    button.Pressed ? CheckedPressed : button.Selected ? CheckedHover : CheckedFill;
                Color edge = !button.Enabled ? (dark ? DarkTextDim : SystemColors.GrayText) :
                    highContrast ? SystemColors.HighlightText : CheckedPressed;

                Rectangle bounds = new(Point.Empty, button.Size);
                using var brush = new SolidBrush(fill);
                using var pen = new Pen(edge) { DashStyle = button.CheckState == CheckState.Indeterminate
                    ? System.Drawing.Drawing2D.DashStyle.Dash : System.Drawing.Drawing2D.DashStyle.Solid };
                e.Graphics.FillRectangle(brush, bounds);
                e.Graphics.DrawRectangle(pen, 0, 0, bounds.Width - 1, bounds.Height - 1);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                if (e.Item is ToolStripButton { Enabled: true, CheckState: not CheckState.Unchecked })
                {
                    e.TextColor = SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White;
                    base.OnRenderItemText(e);
                    return;
                }

                if (dark)
                    e.TextColor = e.Item.Enabled ? ReadableText(e.Item.ForeColor) : DarkTextDim;

                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                if (dark)
                    e.ArrowColor = DarkText;
                base.OnRenderArrow(e);
            }
        }

        private sealed class DarkColorTable : ProfessionalColorTable
        {
            public override Color MenuStripGradientBegin => DarkSurface;
            public override Color MenuStripGradientEnd => DarkSurface;
            public override Color ToolStripGradientBegin => DarkSurface;
            public override Color ToolStripGradientMiddle => DarkSurface;
            public override Color ToolStripGradientEnd => DarkSurface;
            public override Color StatusStripGradientBegin => DarkSurface;
            public override Color StatusStripGradientEnd => DarkSurface;
            public override Color ToolStripDropDownBackground => DarkControl;
            public override Color ToolStripBorder => DarkBorder;
            public override Color CheckBackground => DarkSelection;
            public override Color CheckSelectedBackground => DarkHover;
            public override Color CheckPressedBackground => DarkSelection;
            public override Color GripDark => DarkBorder;
            public override Color GripLight => DarkSurface;
            public override Color ToolStripContentPanelGradientBegin => DarkWindow;
            public override Color ToolStripContentPanelGradientEnd => DarkWindow;
            public override Color ImageMarginGradientBegin => DarkControl;
            public override Color ImageMarginGradientMiddle => DarkControl;
            public override Color ImageMarginGradientEnd => DarkControl;
            public override Color MenuBorder => DarkBorder;
            public override Color MenuItemBorder => DarkSelection;
            public override Color MenuItemSelected => DarkSelection;
            public override Color MenuItemSelectedGradientBegin => DarkSelection;
            public override Color MenuItemSelectedGradientEnd => DarkSelection;
            public override Color MenuItemPressedGradientBegin => DarkControl;
            public override Color MenuItemPressedGradientMiddle => DarkControl;
            public override Color MenuItemPressedGradientEnd => DarkControl;
            public override Color SeparatorDark => DarkBorder;
            public override Color SeparatorLight => DarkBorder;
            public override Color ButtonSelectedGradientBegin => DarkSelection;
            public override Color ButtonSelectedGradientMiddle => DarkSelection;
            public override Color ButtonSelectedGradientEnd => DarkSelection;
            public override Color ButtonPressedGradientBegin => DarkControl;
            public override Color ButtonPressedGradientMiddle => DarkControl;
            public override Color ButtonPressedGradientEnd => DarkControl;
        }

        #endregion

        #region Native controls

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        private static bool HasNativeTheme(Control control) =>
            control is Form or ListView or TreeView or TextBoxBase or ListBox or ComboBox or DataGridView or ScrollBar
                or ScrollableControl { AutoScroll: true };

        private static void ApplyNativeTheme(Control control)
        {
            if (!control.IsHandleCreated || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
            if (control is Form form)
                UseImmersiveDarkTitleBar(form, IsDark);
            else if (HasNativeTheme(control))
            {
                // Native scrollbars, combo buttons and the empty end of a report header
                // are outside the regions painted by WinForms.
                SetWindowTheme(control.Handle, IsDark ? "DarkMode_Explorer" : null, null);
                if (control is ListView { View: View.Details })
                {
                    const int LvmGetHeader = 0x101F;
                    var header = SendMessage(control.Handle, LvmGetHeader, IntPtr.Zero, IntPtr.Zero);
                    if (header != IntPtr.Zero)
                        SetWindowTheme(header, IsDark ? "DarkMode_ItemsView" : null, null);
                }
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19; // Windows 10 1809–1903
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;     // Windows 10 2004+

        private static void UseImmersiveDarkTitleBar(Form form, bool dark)
        {
            int value = dark ? 1 : 0;
            if (DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int)) != 0)
                DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref value, sizeof(int));
        }

        #endregion

        #region Persistence

        private static string SettingsFilePath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    ApplicationConstants.ProgramName);
                return Path.Combine(dir, "theme.txt");
            }
        }

        private static AppTheme LoadPersistedTheme()
        {
            try
            {
                string path = SettingsFilePath;
                if (File.Exists(path) &&
                    string.Equals(File.ReadAllText(path).Trim(), "Dark", StringComparison.OrdinalIgnoreCase))
                    return AppTheme.Dark;
            }
            catch { /* fall back to light */ }
            return AppTheme.Light;
        }

        private static void PersistTheme(AppTheme theme)
        {
            try
            {
                string path = SettingsFilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, theme == AppTheme.Dark ? "Dark" : "Light");
            }
            catch { /* non-fatal */ }
        }

        #endregion
    }
}
