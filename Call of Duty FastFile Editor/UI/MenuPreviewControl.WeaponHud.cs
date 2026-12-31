using System.ComponentModel;
using System.Drawing.Drawing2D;
using Call_of_Duty_FastFile_Editor.Models;

namespace Call_of_Duty_FastFile_Editor.UI;

public sealed partial class MenuPreviewControl
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<WeaponAsset?>? SampleWeapon { get; set; }

    private static string? MaterialName(ItemDef item) => item.Window?.BackgroundMaterial?.TrimStart(',');

    internal static bool IsWeaponHud(MenuDef menu) => menu.Window?.IsIw4 == true &&
        menu.Name is "weaponbar_hd" or "weaponbar_sd" &&
        menu.Items.Any(i => MaterialName(i) == "hud_weaponbar") &&
        menu.Items.Any(i => i.Window?.OwnerDraw == 117);

    // Static sample for the PS3 owner-draw controls. Draw one state per group,
    // keeping the underlying menu and all alternative passes available to inspect.
    private void DrawWeaponHud(Graphics g, List<(ItemDef Item, RectangleF VR, bool Bg)> layout,
        Func<RectangleF, RectangleF> map, RectangleF viewport, float scale,
        Action<Bitmap, RectangleF, WindowDef> drawTexture)
    {
        var bar = layout.FirstOrDefault(r => MaterialName(r.Item) == "hud_weaponbar");
        var clip = layout.FirstOrDefault(r => r.Item.Window?.OwnerDraw == 117);
        if (bar.Item == null || clip.Item == null) return;
        var bounds = map(bar.VR);
        var sample = SampleWeapon?.Invoke();
        bool warningActive = SelectedItem?.Window?.OwnerDraw == 120;
        var state = g.Save();
        g.SetClip(viewport, CombineMode.Intersect);
        using var edge = new Pen(Color.FromArgb(140, 192, 202, 175), Math.Max(1, scale));
        using var ink = new SolidBrush(Color.FromArgb(232, 235, 236, 218));
        using var font = new Font(Font.FontFamily, Math.Max(8, 14 * scale), FontStyle.Bold, GraphicsUnit.Pixel);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };

        if (!Artwork(bar.Item, bounds))
        {
            using var shade = new LinearGradientBrush(bounds, Color.Transparent, Color.FromArgb(210, 48, 54, 46), 0f);
            g.FillRectangle(shade, bounds);
            g.DrawLine(edge, bounds.Left + bounds.Width / 5, bounds.Top, bounds.Right, bounds.Top);
        }
        Register(bar.Item, bounds);

        var origin = map(clip.VR).Location;
        // Zero-sized clipGraphic supplies an anchor. Keep the sample inside the strip
        // even when the SD layout places that anchor at the lower edge.
        float ammoTop = Math.Min(origin.Y - 11 * scale, bounds.Bottom - 22 * scale);
        var ammo = new RectangleF(origin.X - 174 * scale, ammoTop, 170 * scale, 20 * scale);
        if (sample != null)
        {
            string name = sample.InternalName;
            if (name.EndsWith("_mp", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
            var caption = new RectangleF(ammo.Left, ammo.Top - 18 * scale, ammo.Width, 18 * scale);
            g.DrawString(name.Replace('_', ' ').ToUpperInvariant(), font, ink, caption, center);
            int loaded = warningActive ? 1 : sample.ClipSize;
            int rounds = Math.Min(sample.ClipSize, 30);
            float spacing = Math.Min(8 * scale, ammo.Width * .72f / rounds);
            for (int n = 0; n < rounds; n++)
                g.FillRectangle(n < loaded ? ink : Brushes.DimGray, ammo.Right - (40 * scale + (n + 1) * spacing), ammo.Top + 3 * scale,
                    spacing * .68f, 13 * scale);
            g.DrawString(loaded.ToString(), font, ink,
                new RectangleF(ammo.Right - 39 * scale, ammo.Top, 39 * scale, ammo.Height), center);
            Register(clip.Item, RectangleF.Union(ammo, caption));
        }

        foreach (int id in new[] { 103, 104 })
        {
            var icon = layout.FirstOrDefault(r => r.Item.Window?.OwnerDraw == id &&
                (SelectedItem?.Window?.OwnerDraw != id || r.Item == SelectedItem));
            if (icon.Item == null) continue;
            var box = map(icon.VR);
            box.Y = Math.Min(box.Y, bounds.Bottom - box.Height);
            float unit = box.Width / 16;
            if (id == 103) g.FillEllipse(ink, box.X + 3 * unit, box.Y + 5 * unit, 10 * unit, 10 * unit);
            else g.FillRectangle(ink, box.X + 4 * unit, box.Y + 4 * unit, 8 * unit, 11 * unit);
            g.FillRectangle(ink, box.X + 6 * unit, box.Y + unit, 8 * unit, 2 * unit);
            g.DrawLine(edge, box.X + 8 * unit, box.Y + unit, box.X + 8 * unit, box.Y + 6 * unit);
            Register(icon.Item, box);
        }

        bool compass = SelectedItem?.Window?.OwnerDraw == 166 || SelectedItem != null &&
            MaterialName(SelectedItem) == "hud_compass_alpha";
        var pad = layout.FirstOrDefault(r => compass ? r.Item == SelectedItem : MaterialName(r.Item) == "hud_dpad_ps3");
        if (pad.Item != null)
        {
            var box = map(pad.VR);
            if (!Artwork(pad.Item, box))
            {
                float cx = box.X + box.Width / 2, cy = box.Y + box.Height / 2;
                if (compass)
                {
                    float radius = Math.Min(box.Width / 2, viewport.Bottom - cy - scale);
                    if (radius > 0)
                    {
                        g.DrawEllipse(edge, cx - radius, cy - radius, radius * 2, radius * 2);
                        g.DrawString("N", font, ink, new RectangleF(cx - radius, cy - radius, 2 * radius, radius * .55f), center);
                    }
                    g.FillPolygon(ink, new PointF[] { new(cx, cy - radius * .42f), new(cx - 6 * scale, cy),
                        new(cx, cy - 3 * scale), new(cx + 6 * scale, cy) });
                }
                else
                {
                    float unit = box.Width / 20;
                    for (int direction = 0; direction < 4; direction++)
                    {
                        var transform = g.Save();
                        g.TranslateTransform(cx, cy);
                        g.RotateTransform(90 * direction);
                        g.ScaleTransform(unit, unit);
                        g.FillPolygon(ink, new PointF[] { new(-3, -9), new(3, -9), new(3, -5), new(0, -2), new(-3, -5) });
                        g.Restore(transform);
                    }
                }
            }
            Register(pad.Item, box);
        }
        if (warningActive && SelectedItem != null && layout.FirstOrDefault(r => r.Item == SelectedItem) is { Item: not null } lowAmmo)
        {
            var warning = map(lowAmmo.VR);
            g.DrawString("LOW AMMO", font, Brushes.Orange, warning, center);
            Register(SelectedItem, warning);
        }
        // Retain inspection of owner draws that have no known static equivalent.
        if (SelectedItem != null && !_hitBoxes.Any(hit => hit.Item == SelectedItem) &&
            layout.FirstOrDefault(r => r.Item == SelectedItem) is { Item: not null } selected)
            Register(SelectedItem, map(selected.VR));
        g.Restore(state);

        bool Artwork(ItemDef item, RectangleF box)
        {
            if (ResolveTexture?.Invoke(item.Window.WaWBackground) is not { } texture) return false;
            drawTexture(texture, box, item.Window);
            return true;
        }

        void Register(ItemDef item, RectangleF box)
        {
            _hitBoxes.Add((item, RectangleF.Intersect(viewport, box)));
            if (item == SelectedItem) g.DrawRectangle(edge, box.X, box.Y, box.Width, box.Height);
        }
    }
}
