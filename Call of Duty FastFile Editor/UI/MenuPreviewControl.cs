using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI
{
    /// <summary>
    /// Previews a parsed <see cref="MenuDef"/> and exposes item selection to its properties pane.
    /// </summary>
    public sealed partial class MenuPreviewControl : Panel
    {
        // MW2 UI virtual resolution. Menu/item rects are authored in this space.
        private const float VirtualW = 640f;
        private const float VirtualH = 480f;

        // Registered WaW PS3 multiplayer defaults for the controller settings shown in Options.
        private static readonly Dictionary<string, string> PreviewDefaults = new(StringComparer.OrdinalIgnoreCase)
        {
            ["input_invertpitch"] = "0",
            ["gpad_sticksconfig"] = "thumbstick_default",
            ["gpad_buttonsconfig"] = "buttons_default",
            ["input_viewsensitivity"] = "1",
            ["input_targetassist"] = "1",
            ["team_indicator"] = "0"
        };
        private readonly Dictionary<string, string> _previewOverrides = new(StringComparer.OrdinalIgnoreCase);

        private MenuDef? _menu;
        private ItemDef? _focusedItem;
        private ItemDef? _defaultFocusItem;
        // Observed IW4 window flags on popup headings and multiline warnings.
        private const int Iw4Decoration = 0x100000;
        private const int Iw4WrappedText = 0x800000;
        private ItemDef? PreviewFocus => _focusedItem ?? _defaultFocusItem;
        private string? _emptyMessage;
        private bool _showLayoutGuides = true;
        private readonly List<(ItemDef Item, RectangleF Bounds)> _hitBoxes = new();
        private readonly List<(ItemDef Item, RectangleF Bounds)> _navigationHitBoxes = new();
        private readonly List<SliderTrack> _sliderTracks = new();
        private SliderTrack? _sliderDrag;
        private readonly record struct SliderTrack(ItemDef Item, RectangleF Track, RectangleF HitArea);
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Func<string, string?>? Localize { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Func<FastFileLib.WaWModelMaterial, Bitmap?>? ResolveTexture { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Func<string, Bitmap?>? ResolveNamedTexture { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Func<char, Bitmap?>? ResolveButtonGlyph { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Func<WaWFontAtlas?>? ResolvePreviewFont { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool? WaWMultiplayer { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Action<ItemDef>? Navigate { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Action? GoBack { get; set; }
        internal bool HasPreviewOverrides => _previewOverrides.Count != 0;
        internal event EventHandler? PreviewSettingsChanged;

        [DefaultValue(true)]
        internal bool ShowLayoutGuides
        {
            get => _showLayoutGuides;
            set
            {
                if (_showLayoutGuides == value)
                    return;
                _showLayoutGuides = value;
                if (value)
                    EndSliderDrag();
                Invalidate();
            }
        }

        internal string DisplayText(string text) => EscapeControls(ResolveText(text));

        private string ResolveText(string text)
        {
            if (text.Length <= 1 || text[0] != '@') return text;
            if (Localize?.Invoke(text[1..]) is { } translated)
            {
                if (_menu?.Window?.IsIw4 != true || ShowLayoutGuides) return translated;
                if (translated.Length != 0)
                    return translated.Replace('\x01', '×').Replace('\x02', '○')
                        .Replace('\x03', '□').Replace('\x04', '△');
            }
            if (_menu?.Window?.IsIw4 != true || ShowLayoutGuides) return text;
            // Default PS3 controls from buttons_default.cfg and the AC-130 script.
            // Keep the actual localization key on the item for dependency lookup.
            string label = text[1..];
            switch (label)
            {
                case "PLATFORM_UI_AC130_TOGGLE_THERMAL": return "□  Toggle thermal";
                case "PLATFORM_UI_AC130_CHANGE_WEAPON": return "△  Change weapon";
                case "PLATFORM_UI_SELECTBUTTON": return "×";
                case "PLATFORM_BACK_CAPS": return "○  BACK";
                case "AC130_RELOADING": return "RELOADING";
                case "AC130_HUD_WEAPON_105MM": return "105 mm";
                case "AC130_HUD_WEAPON_40MM": return "40 mm";
                case "AC130_HUD_WEAPON_25MM": return "25 mm";
            }
            if (label.StartsWith("MENU_") || label.StartsWith("PLATFORM_") ||
                label.StartsWith("MPUI_") || label.StartsWith("XBOXLIVE_") || label.StartsWith("MP_"))
                label = label[(label.IndexOf('_') + 1)..];
            if (label.EndsWith("_CAPS")) label = label[..^5];
            else if (label.EndsWith("_CAP") || label.EndsWith("_PRE")) label = label[..^4];
            return label.Replace('_', ' ');
        }

        private static bool IsGlyphCode(char c) => char.IsControl(c) && c is not ('\t' or '\r' or '\n');

        private static bool HasGlyph(char c) => IsGlyphCode(c) || c is '□' or '△' or '×' or '○';

        private static string EscapeControls(string value) => value.Any(IsGlyphCode)
            ? string.Concat(value.Select(c => IsGlyphCode(c) ? $"\\x{(int)c:X2}" : c.ToString()))
            : value;

        /// <summary>Raised when the selected item changes (null = the menu itself / empty area).</summary>
        public event EventHandler? SelectionChanged;

        public MenuPreviewControl()
        {
            DoubleBuffered = true;
            BackColor = Color.FromArgb(32, 32, 36);
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = false;
        }

        public ItemDef? SelectedItem { get; private set; }

        public void SelectItem(ItemDef? item)
        {
            if (ReferenceEquals(item, SelectedItem))
                return;
            SelectedItem = item;
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public MenuDef? Menu
        {
            get => _menu;
            set => ShowMenu(value);
        }

        public void ShowMenu(MenuDef? menu, string? emptyMessage = null)
        {
            _menu = menu;
            _hitBoxes.Clear();
            EndSliderDrag();
            _sliderTracks.Clear();
            _navigationHitBoxes.Clear();
            Cursor = Cursors.Default;
            _focusedItem = null;
            UpdateDefaultFocus();
            _emptyMessage = emptyMessage;
            SelectedItem = null;
            Invalidate();
        }

        internal void ResetPreviewSettings()
        {
            _previewOverrides.Clear();
            _focusedItem = null;
            UpdateDefaultFocus();
            Invalidate();
            PreviewSettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        private string? PreviewSetting(string name) =>
            _previewOverrides.GetValueOrDefault(name) ?? PreviewDefaults.GetValueOrDefault(name);

        private static bool CanChangePreviewSetting(ItemDef item)
        {
            if (item.WaWSetting is not { } setting || !PreviewDefaults.ContainsKey(setting.Name))
                return false;
            return setting.Value != null ||
                setting.Name.Equals("input_invertpitch", StringComparison.OrdinalIgnoreCase) ||
                setting.Name.Equals("input_targetassist", StringComparison.OrdinalIgnoreCase);
        }

        internal bool ApplyPreviewSetting(ItemDef item)
        {
            if (!CanChangePreviewSetting(item) || item.WaWSetting is not { } setting)
                return false;

            string value = setting.Value ?? (PreviewSetting(setting.Name) == "0" ? "1" : "0");
            SetPreviewSetting(setting.Name, value, PreviewDefaults[setting.Name]);
            return true;
        }

        private void SetPreviewSetting(string name, string value, string defaultValue)
        {
            string previous = _previewOverrides.GetValueOrDefault(name) ?? defaultValue;
            if (string.Equals(previous, value, StringComparison.OrdinalIgnoreCase))
                return;
            if (string.Equals(defaultValue, value, StringComparison.OrdinalIgnoreCase))
                _previewOverrides.Remove(name);
            else
                _previewOverrides[name] = value;
            UpdateDefaultFocus();
            Invalidate();
            PreviewSettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        private void UpdateDefaultFocus()
        {
            if (_menu?.Window?.IsIw4 == true)
            {
                _defaultFocusItem = _menu.Items?.FirstOrDefault(CanReceiveFocus);
                return;
            }
            _defaultFocusItem = _menu?.Items?.FirstOrDefault(item => item.WaWFocusTargets != null &&
                item.WaWSetting is { } preset && preset.Value != null &&
                string.Equals(PreviewSetting(preset.Name), preset.Value, StringComparison.OrdinalIgnoreCase));
        }

        // Type → fill color, so the layout reads at a glance.
        private static Color TypeColor(int type) => (ItemType)type switch
        {
            ItemType.Text => Color.FromArgb(70, 130, 220),
            ItemType.Button => Color.FromArgb(80, 170, 90),
            ItemType.OwnerDraw => Color.FromArgb(120, 120, 130),
            ItemType.ListBox => Color.FromArgb(200, 150, 60),
            ItemType.EditField or ItemType.NumericField or ItemType.DecimalField or ItemType.EmailField or ItemType.PasswordField => Color.FromArgb(170, 110, 190),
            ItemType.Multi or ItemType.Enum or ItemType.YesNo => Color.FromArgb(60, 170, 175),
            ItemType.Model or ItemType.MenuModel => Color.FromArgb(180, 90, 90),
            _ => Color.FromArgb(95, 95, 105),
        };

        // Resolve a windowDef rect to virtual 640×480 screen coords using its horz/vert alignment.
        // CoD menu alignment (observed): 4 = FULLSCREEN (fill the screen), 2 = CENTER (offset from
        // the 320/240 center), 3 = RIGHT/BOTTOM (offset from the far edge), 0/1 = LEFT/TOP (raw).
        // This is an approximation of the engine's coordinate system, good enough to read the layout.
        private static RectangleF ResolveRect(RectDef r)
        {
            float x, y, w = r.W, h = r.H;
            switch (r.HorzAlign)
            {
                case 4: x = 0; w = VirtualW; break;
                case 2: x = VirtualW / 2f + r.X; break;
                case 3: x = VirtualW + r.X; break;
                default: x = r.X; break;
            }
            switch (r.VertAlign)
            {
                case 4: y = 0; h = VirtualH; break;
                case 2: y = VirtualH / 2f + r.Y; break;
                case 3: y = VirtualH + r.Y; break;
                default: y = r.Y; break;
            }
            // Normalize negative width/height (some overscan items store mirrored sizes).
            if (w < 0) { x += w; w = -w; }
            if (h < 0) { y += h; h = -h; }
            return new RectangleF(x, y, w, h);
        }

        private static RectangleF ResolveClientRect(RectDef client, WindowDef menu, WindowDef item, RectangleF gameWindow)
        {
            var menuRect = menu.Rect;
            float inset = (menu.Border == 0 ? 0 : menu.BorderSize) + (item.Border == 0 ? 0 : item.BorderSize);
            float x = client.X + menuRect.X + inset;
            float y = client.Y + menuRect.Y + inset;
            float width = client.W;
            float height = client.H;
            bool inheritAlignment = client.HorzAlign == 0 && client.VertAlign == 0;
            // IW4 uses 8/9/10 for safe-area near, center and far anchors.
            // Use the preview's virtual safe area in place of console overscan settings.
            int Anchor(int alignment) => item.IsIw4 && alignment is >= 8 and <= 10 ? alignment - 7 : alignment;
            switch (Anchor(inheritAlignment ? menuRect.HorzAlign : client.HorzAlign))
            {
                case 2: x += VirtualW / 2; break;
                case 3: x += VirtualW; break;
                case 4:
                    float scale = gameWindow.Width / VirtualW;
                    x = gameWindow.Left + x * scale;
                    width *= scale;
                    break;
            }
            switch (Anchor(inheritAlignment ? menuRect.VertAlign : client.VertAlign))
            {
                case 2: y += VirtualH / 2; break;
                case 3: y += VirtualH; break;
                case 4:
                    float scale = gameWindow.Height / VirtualH;
                    y = gameWindow.Top + y * scale;
                    height *= scale;
                    break;
            }
            if (width < 0) { x += width; width = -width; }
            if (height < 0) { y += height; height = -height; }
            return new RectangleF(x, y, width, height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            PaintPreview(e.Graphics, ShowLayoutGuides);
        }

        private void PaintPreview(Graphics g, bool guides)
        {
            bool paintedContent = false;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            _hitBoxes.Clear();
            _navigationHitBoxes.Clear();
            _sliderTracks.Clear();

            if (_menu == null)
            {
                TextRenderer.DrawText(g, _emptyMessage ?? "Select a menu to preview its layout.", Font, ClientRectangle,
                    Color.Silver, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }

            var items = _menu.Items ?? new List<ItemDef>();
            bool iw4 = _menu.Window?.IsIw4 == true && !guides;
            bool multiplayerMain = iw4 && items.Any(i => i.Window?.BackgroundMaterial?.TrimStart(',') == "mw2_main_mp_image");
            float gamma = float.TryParse(PreviewSetting("r_gamma"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out float previewGamma) && previewGamma > 0
                ? 1 / previewGamma : 1;

            // The "game window" is 16:9 widescreen (how MW2 actually renders) — wider than the 640×480
            // 4:3 authoring space. The 4:3 area is the centered safe area; backgrounds overscan to fill
            // the wider window. Items are authored in 640×480 coords, so the 4:3 area maps 1:1.
            float gameW = VirtualH * 16f / 9f;                 // ≈ 853.3
            float gameLeft = (VirtualW - gameW) / 2f;          // ≈ -106.7 (overscan extends each side)
            var gameWindow = new RectangleF(gameLeft, 0, gameW, VirtualH);
            float gameArea = gameW * VirtualH;

            // Resolve every item once; classify backdrop/overscan items (≈ full game window in a
            // dimension, or ≥ half its area) so they don't dominate the fit — they're drawn as faint
            // outlines, keeping the window frame and the normal interactive items (buttons) prominent.
            var resolved = new List<(ItemDef Item, RectangleF VR, bool Bg)>();
            foreach (var item in items)
            {
                if (item.Window?.Rect is not RectDef rect)
                    continue;
                var vr = (item.StartOffset.HasValue || item.Window.IsIw4) && item.Window.RectClient is { } client && _menu.Window?.Rect != null
                    ? ResolveClientRect(client, _menu.Window, item.Window, gameWindow)
                    : ResolveRect(rect);
                if (!float.IsFinite(vr.X) || !float.IsFinite(vr.Y) ||
                    !float.IsFinite(vr.Width) || !float.IsFinite(vr.Height))
                    continue;
                if (vr.Width <= 0.5f || vr.Height <= 0.5f)
                {
                    if (!item.Window.IsIw4 || vr.Width <= 0.5f) vr.Width = 18;
                    if (!item.Window.IsIw4 || vr.Height <= 0.5f) vr.Height = 12;
                }
                bool oversized = vr.Width >= gameW * 0.97f
                    || vr.Height >= VirtualH * 0.97f
                    || vr.Width * vr.Height > gameArea * 0.5f;
                resolved.Add((item, vr, oversized));
            }

            // Fit the view to the union of the game window and all NON-background item rects, so
            // nothing is clipped away and nothing bleeds into the panel.
            var bounds = gameWindow;
            if (guides)
                foreach (var (_, vr, bg) in resolved)
                    if (!bg) bounds = RectangleF.Union(bounds, vr);
            bounds.Inflate(bounds.Width * 0.02f, bounds.Height * 0.04f);

            const float margin = 12f;
            float availW = Math.Max(1, Width - margin * 2);
            float availH = Math.Max(1, Height - margin * 2);
            float scale = Math.Min(availW / bounds.Width, availH / bounds.Height);
            float offX = margin + (availW - bounds.Width * scale) / 2f - bounds.X * scale;
            float offY = margin + (availH - bounds.Height * scale) / 2f - bounds.Y * scale;
            RectangleF Map(RectangleF v) => new(offX + v.X * scale, offY + v.Y * scale, v.Width * scale, v.Height * scale);

            // 16:9 game window frame.
            var window = Map(gameWindow);
            using (var bg = new SolidBrush(Color.FromArgb(20, 20, 24)))
                g.FillRectangle(bg, window);
            if (_menu.Window is { Rect: { } menuRect } menuWindow &&
                ResolveTexture?.Invoke(menuWindow.WaWBackground) is { } background)
            {
                var rect = ResolveRect(menuRect);
                var destination = _menu.Fullscreen != 0 || rect.Width <= 0 || rect.Height <= 0 ? window : Map(rect);
                paintedContent = true;
                DrawTexture(background, destination, menuWindow);
            }
            using (var pen = new Pen(Color.FromArgb(120, 120, 132)))
                g.DrawRectangle(pen, window.X, window.Y, window.Width, window.Height);
            var screen = Map(new RectangleF(0, 0, VirtualW, VirtualH));

            using var labelFont = iw4
                ? new Font(Font.FontFamily, Math.Max(8, 13 * scale), FontStyle.Regular, GraphicsUnit.Pixel)
                : new Font(Font.FontFamily, 7.5f);
            using var labelBrush = new SolidBrush(Color.White);
            using var labelFormat = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
            using var glyphTextFormat = new StringFormat(StringFormat.GenericTypographic)
            {
                FormatFlags = StringFormat.GenericTypographic.FormatFlags | StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces,
                LineAlignment = StringAlignment.Center
            };

            // IW4 dialogs mask animated, oversized texture layers with a horizontal strip.
            // Use the strip's authored dimensions for a static composite.
            var dialog = iw4 && _menu.Window?.Rect is { HorzAlign: 2, VertAlign: 2, W: > 0 and < VirtualW,
                H: > 0 and < VirtualH } popup ? ResolveRect(popup) : RectangleF.Empty;
            var strip = dialog.IsEmpty || !resolved.Any(r => r.Bg && r.Item.Window?.Style == 3)
                ? RectangleF.Empty : resolved.FirstOrDefault(r =>
                r.Item.Window?.Style == 1 && r.VR.Width >= dialog.Width && Math.Abs(r.VR.Height - dialog.Height) < 1 &&
                Math.Abs(r.VR.Top - dialog.Top) < 1).VR;
            bool hasStrip = !strip.IsEmpty;
            if (hasStrip)
            {
                var band = RectangleF.Intersect(Map(strip), window);
                if (band.Width > 0 && band.Height > 0)
                {
                    using var shade = new LinearGradientBrush(band, Color.FromArgb(53, 54, 52), Color.FromArgb(27, 28, 28), 90f);
                    g.FillRectangle(shade, band);
                    if (ResolveNamedTexture?.Invoke("mw2_popup_bg_fogstencil") is { } fog && band.Height >= 1)
                    {
                        using var attributes = new ImageAttributes();
                        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = 0.32f });
                        g.DrawImage(fog, Rectangle.Round(band), 0, 0, fog.Width, fog.Height, GraphicsUnit.Pixel, attributes);
                    }
                    using var rule = new Pen(Color.FromArgb(110, 165, 165, 160));
                    g.DrawLine(rule, band.Left, band.Top, band.Right, band.Top);
                    g.DrawLine(rule, band.Left, band.Bottom, band.Right, band.Bottom);
                    paintedContent = true;
                }
            }

            if (iw4 && IsWeaponHud(_menu))
            {
                DrawWeaponHud(g, resolved, Map, window, scale, DrawTexture);
                return;
            }

            var previewFont = ResolvePreviewFont?.Invoke();
            var labels = new List<(string Text, RectangleF Bounds, bool Selected, WaWFontAtlas? Font)>();
            foreach (var (item, vr, isBackground) in resolved)
            {
                bool selected = ReferenceEquals(item, SelectedItem);
                var materialName = item.Window?.BackgroundMaterial?.TrimStart(',');
                // Static multiplayer view. The runtime switches these layers by game mode
                // and opens the sample text panel separately.
                if (multiplayerMain && !selected && (materialName is "mw2_main_sp_image" or "mw2_main_co_image" or "white" ||
                    item.Type == 21)) continue;
                bool shownOnFocus = item.WaWCanShowOnFocus && PreviewFocus?.WaWFocusTargets is { } targets &&
                    (targets.Contains(item.WaWGroup ?? "", StringComparer.OrdinalIgnoreCase) ||
                     targets.Contains(item.Window?.Name ?? "", StringComparer.OrdinalIgnoreCase));
                bool hidden = (item.WaWVisibility == WaWMenuVisibility.Hidden && !shownOnFocus) ||
                    IsVisibleInPreview(item) == false;
                if (hidden && !guides && !selected)
                    continue;

                if (hasStrip && string.IsNullOrEmpty(item.Text) && (isBackground || vr == strip))
                    continue;
                var box = Map(vr);
                bool followFocus = !dialog.IsEmpty && item.Text == "@PLATFORM_UI_SELECTBUTTON" &&
                    item.Window?.RectClient?.Y == 0;
                if (followFocus && PreviewFocus is { } focus)
                {
                    // The game positions this prompt with a runtime Y expression.
                    var row = resolved.FirstOrDefault(r => ReferenceEquals(r.Item, focus)).VR;
                    if (!row.IsEmpty)
                    {
                        var action = Map(row);
                        box = new RectangleF(action.Right - action.Height, action.Y, action.Height, action.Height);
                    }
                }
                if (box.Width < 5) box.Width = 5;
                if (box.Height < 4) box.Height = 4;

                var color = TypeColor(item.Type);
                bool button = iw4 && CanReceiveFocus(item);
                bool focused = button && ReferenceEquals(PreviewFocus, item);
                var bitmap = (!hidden || guides) && item.Window is { } itemWindow
                    ? ResolveTexture?.Invoke(itemWindow.WaWBackground)
                    : null;
                if (!dialog.IsEmpty && item.Type == (int)ItemType.Button && !button)
                    bitmap = null;
                if (button && item.Window?.Style == 1)
                {
                    if (!focused) bitmap = null;
                    else if (bitmap == null && multiplayerMain)
                        bitmap = ResolveNamedTexture?.Invoke("menu_button_selection_bar");
                }
                if (box.IntersectsWith(window) && (bitmap != null || focused || item.WaWSlider != null))
                    paintedContent = true;
                if (bitmap != null)
                    DrawTexture(bitmap, box, item.Window!);
                else if (iw4 && !hidden && materialName == "mw2_main_background")
                    DrawMissingBackdrop();
                else if (focused)
                {
                    using var highlight = new LinearGradientBrush(box, Color.FromArgb(15, 150, 176, 80),
                        Color.FromArgb(195, 135, 166, 76), 0f);
                    g.FillRectangle(highlight, box);
                }
                if (!hidden && item.WaWSlider != null)
                    DrawSlider(item, box);

                bool hasText = !string.IsNullOrEmpty(item.Text);
                if (guides || bitmap != null || !hidden && (hasText || CanReceiveFocus(item) || item.WaWSlider != null))
                    _hitBoxes.Add((item, guides ? box : RectangleF.Intersect(box, window)));
                bool navigable = !hidden && !guides && Navigate != null &&
                    (item.WaWOpenMenu != null || item.WaWBackAction && GoBack != null || CanChangePreviewSetting(item));
                if (navigable)
                    _navigationHitBoxes.Add((item, RectangleF.Intersect(box, window)));

                if (guides && isBackground && !selected && bitmap == null)
                {
                    using var pen = new Pen(Color.FromArgb(70, color)) { DashStyle = DashStyle.Dot };
                    g.DrawRectangle(pen, box.X, box.Y, box.Width, box.Height);
                    continue; // outline only — keeps the canvas readable
                }

                if (guides && bitmap == null)
                {
                    using var fill = new SolidBrush(Color.FromArgb(selected ? 165 : 110, color));
                    g.FillRectangle(fill, box);
                }
                if ((guides && bitmap == null) || selected)
                {
                    using var pen = new Pen(selected ? Color.White : Color.FromArgb(215, color), selected ? 2f : 1f);
                    g.DrawRectangle(pen, box.X, box.Y, box.Width, box.Height);
                }

                string? label = hasText && (!hidden || guides) ? ResolveText(item.Text!)
                    : (guides && bitmap == null) || selected
                        ? item.Window?.IsIw4 == true || !string.IsNullOrEmpty(item.Window?.Name) ||
                            !item.StartOffset.HasValue || selected ? item.PreviewLabel : null
                        : null;
                if (label == null)
                    continue;
                if (!dialog.IsEmpty && hasText && !hidden && (item.Window!.StaticFlags & Iw4WrappedText) != 0)
                {
                    // The stored height is one row. Wrapped warnings extend up to the next action.
                    float bottom = resolved.Where(r => r.VR.Top > vr.Top && CanReceiveFocus(r.Item))
                        .Select(r => r.VR.Top).DefaultIfEmpty(dialog.Bottom).Min();
                    var area = RectangleF.Intersect(Map(dialog), Map(new RectangleF(vr.X, vr.Y, vr.Width, bottom - vr.Y)));
                    area.Inflate(-3 * scale, -2 * scale);
                    if (area.Width > 0 && area.Height > 0)
                    {
                        _hitBoxes.Add((item, area));
                        DrawParagraph(g, label, area, labelFont, labelBrush);
                    }
                    continue;
                }
                if (hasText && !hidden && (item.WaWVisibility.HasValue || iw4))
                {
                    float lineHeight = iw4 ? labelFont.GetHeight(g) + 2 : 12f;
                    if (!dialog.IsEmpty)
                        lineHeight = Math.Min(lineHeight, Math.Max(1, box.Height - 0.5f));
                    float width = label.Any(HasGlyph)
                        ? MeasureGlyphLabel(label, lineHeight, previewFont)
                        : previewFont?.Covers(label) == true ? previewFont.Measure(label, lineHeight).Width
                            : g.MeasureString(label, labelFont).Width;
                    float height = lineHeight * (1 + label.Count(c => c == '\n'));
                    var rect = item.Window?.RectClient;
                    float anchorWidth = rect is { W: 0 } ? 0 : box.Width;
                    float anchorHeight = rect is { H: 0 } ? 0 : box.Height;
                    float x = box.X + (float.IsFinite(item.TextAlignX) ? item.TextAlignX * scale : 0);
                    float y = box.Y + (float.IsFinite(item.TextAlignY) ? item.TextAlignY * scale : 0);
                    x += (item.TextAlignMode & 3) switch
                    {
                        1 => (anchorWidth - width) / 2,
                        2 => anchorWidth - width,
                        _ => 0
                    };
                    y += (item.TextAlignMode & 12) switch
                    {
                        4 => 0,
                        12 => anchorHeight - height,
                        _ => (anchorHeight - height) / 2
                    };
                    if (!dialog.IsEmpty && button && (item.TextAlignMode & 3) == 2)
                        x = Math.Min(x, box.Right - box.Height - width - 6);
                    if (followFocus && PreviewFocus != null)
                        x = box.X + (box.Width - width) / 2;
                    var textRect = new RectangleF(x, y, width + (iw4 ? 4 : 0), height);
                    labels.Add((label, textRect, selected, previewFont));
                    if (navigable)
                        _navigationHitBoxes.Add((item, RectangleF.Intersect(textRect, window)));
                }
                else if (box.Height > 10 && (box.Width > 26 || label.Any(HasGlyph)))
                {
                    var textRect = new RectangleF(box.X + 2, box.Y + (box.Height - 11) / 2, box.Width - 4, 11);
                    labels.Add((label, textRect, selected, null));
                }
            }

            if (guides)
            {
                using var pen = new Pen(Color.FromArgb(80, 90, 110)) { DashStyle = DashStyle.Dash };
                g.DrawRectangle(pen, screen.X, screen.Y, screen.Width, screen.Height);
                TextRenderer.DrawText(g, "640 × 480 safe area", Font,
                    new Point((int)screen.X + 4, (int)screen.Y + 2), Color.FromArgb(150, 160, 180));
                TextRenderer.DrawText(g, ShowLayoutGuides ? "Static layout · 16:9" : "Layout preview · Artwork unavailable", Font,
                    new Point((int)window.X + 4, (int)(window.Bottom - 18)), Color.FromArgb(150, 160, 180));
            }

            var labelState = g.Save();
            if (!guides)
                g.SetClip(window, CombineMode.Intersect);
            var paintedLabels = new List<RectangleF>();
            foreach (var (text, textBounds, _, gameFont) in labels.AsEnumerable().Reverse().OrderByDescending(label => label.Selected))
            {
                if (paintedLabels.Any(rect => rect.IntersectsWith(textBounds)))
                    continue;
                DrawLabel(text, textBounds, gameFont);
                paintedLabels.Add(textBounds);
            }
            g.Restore(labelState);

            // Runtime HUD elements can have geometry without any static artwork or text.
            if (iw4 && !multiplayerMain && resolved.Count > 0 && !paintedContent &&
                !paintedLabels.Any(bounds => bounds.IntersectsWith(window)))
            {
                PaintPreview(g, guides: true);
                return;
            }

            if (resolved.Count == 0)
            {
                TextRenderer.DrawText(g, _menu.ItemCount == 0 ? "No items" : "No item layout available", Font, Rectangle.Round(screen),
                    Color.Gray, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            void DrawMissingBackdrop()
            {
                // A preview only. Never treat a substitute as a resolved dependency.
                using var shade = new LinearGradientBrush(window, Color.FromArgb(22, 27, 24),
                    Color.FromArgb(74, 84, 72), 24f);
                g.FillRectangle(shade, window);
                if (ResolveNamedTexture?.Invoke("mw2_popup_bg_fogstencil") is { } fog)
                {
                    using var attributes = new ImageAttributes();
                    attributes.SetColorMatrix(new ColorMatrix { Matrix33 = 0.32f });
                    g.DrawImage(fog, Rectangle.Round(window), 0, 0, fog.Width, fog.Height, GraphicsUnit.Pixel, attributes);
                }
                using var fade = new LinearGradientBrush(window, Color.FromArgb(25, 0, 0, 0),
                    Color.FromArgb(205, 4, 7, 6), 90f);
                g.FillRectangle(fade, window);
            }

            void DrawTexture(Bitmap bitmap, RectangleF destination, WindowDef definition)
            {
                var state = g.Save();
                g.SetClip(window, CombineMode.Intersect);
                const int shaderStyle = 3;
                bool tinted = definition.Style == shaderStyle && definition.ForeColor is { Length: 4 } color &&
                    color.Any(channel => channel != 1);
                if (tinted || gamma != 1)
                {
                    using var attributes = new ImageAttributes();
                    if (tinted)
                    {
                        var rgba = definition.ForeColor;
                        attributes.SetColorMatrix(new ColorMatrix
                        {
                            Matrix00 = Channel(rgba[0]), Matrix11 = Channel(rgba[1]),
                            Matrix22 = Channel(rgba[2]), Matrix33 = Channel(rgba[3])
                        });
                    }
                    if (gamma != 1)
                        attributes.SetGamma(gamma);
                    g.DrawImage(bitmap, Rectangle.Round(destination), 0, 0, bitmap.Width, bitmap.Height,
                        GraphicsUnit.Pixel, attributes);
                }
                else
                    g.DrawImage(bitmap, destination);
                g.Restore(state);

                static float Channel(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 1;
            }

            void DrawSlider(ItemDef item, RectangleF box)
            {
                if (item.WaWSlider is not { } slider || !float.IsFinite(item.TextAlignX))
                    return;
                float start = box.Left + item.TextAlignX * scale;
                float width = box.Right - start - 4 * scale;
                if (width < 8)
                    return;

                float centerY = box.Top + box.Height / 2;
                var track = new RectangleF(start, centerY - 6 * scale, width, 12 * scale);
                var hitArea = RectangleF.Intersect(new RectangleF(start - 5 * scale, box.Top,
                    width + 10 * scale, box.Height), window);
                if (!guides && !hitArea.IsEmpty)
                    _sliderTracks.Add(new SliderTrack(item, track, hitArea));

                float value = ReadSliderValue(slider);
                float thumbX = start + width * ((value - slider.Minimum) / (slider.Maximum - slider.Minimum));
                var thumb = new RectangleF(thumbX - 4 * scale, centerY - 8 * scale, 8 * scale, 16 * scale);
                var state = g.Save();
                g.SetClip(window, CombineMode.Intersect);
                if (ResolveNamedTexture?.Invoke("ui_slider2") is { } trackTexture)
                    g.DrawImage(trackTexture, track);
                else
                    g.DrawLine(Pens.DarkGray, start, centerY, track.Right, centerY);
                if (ResolveNamedTexture?.Invoke("ui_sliderbutt_1") is { } knob)
                    g.DrawImage(knob, thumb);
                else
                    g.FillRectangle(Brushes.Gainsboro, thumb);
                g.DrawString(value.ToString("0.##", CultureInfo.InvariantCulture), labelFont, labelBrush,
                    new RectangleF(track.Right + 8 * scale, centerY - 7, 48, 14), labelFormat);
                g.Restore(state);
            }

            float MeasureGlyphLabel(string text, float lineHeight, WaWFontAtlas? gameFont)
            {
                float width = 2;
                int start = 0;
                for (int i = 0; i < text.Length; i++)
                {
                    if (!HasGlyph(text[i]) || ResolveButtonGlyph?.Invoke(text[i]) is not { } icon)
                        continue;
                    MeasureRun(text[start..i]);
                    width += lineHeight * icon.Width / icon.Height;
                    start = i + 1;
                }
                MeasureRun(text[start..]);
                return width;

                void MeasureRun(string run)
                {
                    if (run.Length != 0)
                        width += gameFont?.Covers(run) == true ? gameFont.Measure(run, lineHeight).Width
                            : g.MeasureString(EscapeControls(run), labelFont, PointF.Empty, glyphTextFormat).Width;
                }
            }

            void DrawLabel(string text, RectangleF bounds, WaWFontAtlas? gameFont)
            {
                const float gameLineHeight = 12f;
                if (ResolveButtonGlyph == null || !text.Any(HasGlyph))
                {
                    if (gameFont?.Covers(text) == true)
                        gameFont.Draw(g, text, bounds.Location, gameLineHeight);
                    else
                        g.DrawString(EscapeControls(text), labelFont, labelBrush, bounds, labelFormat);
                    return;
                }

                var state = g.Save();
                g.SetClip(bounds, CombineMode.Intersect);
                float x = bounds.X;
                int start = 0;
                for (int i = 0; i < text.Length && x < bounds.Right; i++)
                {
                    if (!HasGlyph(text[i]) || ResolveButtonGlyph(text[i]) is not { } icon)
                        continue;
                    DrawTextRun(text[start..i]);
                    float width = bounds.Height * icon.Width / icon.Height;
                    g.DrawImage(icon, new RectangleF(x, bounds.Y, width, bounds.Height));
                    x += width;
                    start = i + 1;
                }
                DrawTextRun(text[start..]);
                g.Restore(state);

                void DrawTextRun(string run)
                {
                    if (run.Length == 0 || x >= bounds.Right)
                        return;
                    if (gameFont?.Covers(run) == true)
                    {
                        gameFont.Draw(g, run, new PointF(x, bounds.Y), gameLineHeight);
                        x += gameFont.Measure(run, gameLineHeight).Width;
                        return;
                    }
                    string escaped = EscapeControls(run);
                    g.DrawString(escaped, labelFont, labelBrush,
                        new RectangleF(x, bounds.Y, bounds.Right - x, bounds.Height), glyphTextFormat);
                    x += g.MeasureString(escaped, labelFont, PointF.Empty, glyphTextFormat).Width;
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && !ShowLayoutGuides &&
                FindSlider(e.Location) is { } slider)
            {
                Focus();
                _sliderDrag = slider;
                Capture = true;
                MoveSlider(slider, e.X);
                return;
            }
            if (e.Button == MouseButtons.Left && !ShowLayoutGuides && FindNavigationItem(e.Location) != null)
            {
                Focus();
                return;
            }
            // Topmost item wins (later items draw on top).
            ItemDef? hit = null;
            for (int i = _hitBoxes.Count - 1; i >= 0; i--)
            {
                if (_hitBoxes[i].Bounds.Contains(e.Location)) { hit = _hitBoxes[i].Item; break; }
            }
            SelectItem(hit);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left && !ShowLayoutGuides && _sliderDrag == null &&
                FindSlider(e.Location) == null && FindNavigationItem(e.Location) is { } item)
                Navigate?.Invoke(item);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _sliderDrag is { } slider)
            {
                MoveSlider(slider, e.X);
                EndSliderDrag();
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
                _sliderDrag = null;
        }

        private void EndSliderDrag()
        {
            if (_sliderDrag == null)
                return;
            _sliderDrag = null;
            Capture = false;
        }

        private SliderTrack? FindSlider(Point point)
        {
            int index = _sliderTracks.FindLastIndex(slider => slider.HitArea.Contains(point));
            return index >= 0 ? _sliderTracks[index] : null;
        }

        private float ReadSliderValue((string Name, float Minimum, float Maximum, float Default) slider) =>
            float.TryParse(_previewOverrides.GetValueOrDefault(slider.Name), NumberStyles.Float,
                CultureInfo.InvariantCulture, out float value)
                ? Math.Clamp(value, slider.Minimum, slider.Maximum) : slider.Default;

        private void MoveSlider(SliderTrack track, int x)
        {
            if (track.Item.WaWSlider is not { } slider)
                return;
            float fraction = Math.Clamp((x - track.Track.X) / track.Track.Width, 0, 1);
            float value = fraction == 1 ? slider.Maximum :
                Math.Clamp(MathF.Round(slider.Minimum + fraction * (slider.Maximum - slider.Minimum), 2),
                    slider.Minimum, slider.Maximum);
            SetPreviewSetting(slider.Name, value.ToString("R", CultureInfo.InvariantCulture),
                slider.Default.ToString("R", CultureInfo.InvariantCulture));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && !ShowLayoutGuides && GoBack is { } goBack)
            {
                goBack();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private ItemDef? FindNavigationItem(Point point) =>
            _navigationHitBoxes.FindLast(hit => hit.Bounds.Contains(point)).Item;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_sliderDrag is { } slider)
            {
                MoveSlider(slider, e.X);
                return;
            }
            Cursor = !ShowLayoutGuides && (FindSlider(e.Location) != null || FindNavigationItem(e.Location) != null)
                ? Cursors.Hand : Cursors.Default;
            var focused = _hitBoxes.FindLast(hit => CanReceiveFocus(hit.Item) && hit.Bounds.Contains(e.Location)).Item;
            if (!ReferenceEquals(_focusedItem, focused))
            {
                _focusedItem = focused;
                Invalidate();
            }
        }

        private static void DrawParagraph(Graphics graphics, string text, RectangleF area, Font font, Brush brush)
        {
            using var format = new StringFormat { Trimming = StringTrimming.EllipsisWord };
            float size = font.Size;
            while (true)
            {
                using var candidate = new Font(font.FontFamily, size, font.Style, GraphicsUnit.Pixel);
                var measured = graphics.MeasureString(text, candidate, new SizeF(area.Width, 10000), format);
                if (measured.Height <= area.Height || size <= 6)
                {
                    graphics.DrawString(text, candidate, brush, area, format);
                    return;
                }
                size = Math.Max(6, size * 0.94f);
            }
        }

        private static bool CanReceiveFocus(ItemDef item) =>
            item.Window?.IsIw4 == true && (item.Window.StaticFlags & Iw4Decoration) == 0 &&
                item.Type == (int)ItemType.Button && !string.IsNullOrEmpty(item.Text) ||
            item.WaWFocusTargets != null || item.WaWFocusVariables != null;

        private bool? IsVisibleInPreview(ItemDef item)
        {
            if (item.WaWVisibilityConditions is not { } conditions)
                return null;
            bool? visible = true;
            foreach (var condition in conditions)
            {
                string? value = condition.Variable switch
                {
                    WaWMenuVariable.LocalInt => PreviewFocus?.WaWFocusVariables?.GetValueOrDefault(condition.Name) ?? "0",
                    WaWMenuVariable.LocalString => PreviewFocus?.WaWFocusVariables?.GetValueOrDefault(condition.Name) ?? "",
                    WaWMenuVariable.DvarBool when condition.Name.Equals("ui_multiplayer", StringComparison.OrdinalIgnoreCase) =>
                        WaWMultiplayer is bool multiplayer ? (multiplayer ? "1" : "0") : null,
                    _ => PreviewSetting(condition.Name)
                };
                if (value == null)
                {
                    visible = null;
                    continue;
                }
                bool equal = condition.Number is float expected
                    ? float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float actual) &&
                      (condition.Variable == WaWMenuVariable.DvarBool ? actual != 0 : actual == expected)
                    : string.Equals(value, condition.Text, StringComparison.OrdinalIgnoreCase);
                if (equal != condition.Equal)
                    return false;
            }
            return visible;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Cursor = Cursors.Default;
            if (_focusedItem != null)
            {
                _focusedItem = null;
                Invalidate();
            }
        }
    }
}
