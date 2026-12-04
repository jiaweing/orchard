using System.Drawing.Drawing2D;

namespace Orchard.UI;

/// <summary>The tray menu: the same items as always, drawn to match the settings window (zinc fills, no lines, light and dark).</summary>
internal static class TrayMenu
{
    public static ContextMenuStrip Create(
        Action showSettings,
        Action toggleFunctionKeys,
        Action togglePause,
        Action exit,
        bool functionKeys,
        bool paused,
        out ToolStripMenuItem fkeysItem,
        out ToolStripMenuItem pauseItem)
    {
        pauseItem = new ToolStripMenuItem("Pause Orchard", null, (_, _) => togglePause()) { Checked = paused };
        fkeysItem = new ToolStripMenuItem("Use F1, F2, etc. as standard function keys", null, (_, _) => toggleFunctionKeys()) { Checked = functionKeys };
        var menu = new ContextMenuStrip
        {
            Renderer = new Renderer(),
            Font = MenuFont(FontStyle.Regular),
            ShowImageMargin = false,
            ShowCheckMargin = true,
            Padding = new Padding(5, 6, 5, 6),
        };
        menu.Items.Add(new ToolStripMenuItem("Settings…", null, (_, _) => showSettings()) { Font = MenuFont(FontStyle.Bold) });
        menu.Items.Add(fkeysItem);
        menu.Items.Add(pauseItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => exit()));
        foreach (ToolStripItem item in menu.Items)
        {
            if (item is ToolStripMenuItem)
            {
                item.Padding = new Padding(4, 5, 10, 5);
            }
        }

        Theme.Watch();
        menu.Opening += (_, _) => ApplyColors(menu);
        menu.HandleCreated += (_, _) => Theme.ApplyFrame(menu.Handle, "Popup", caption: false);
        ApplyColors(menu);
        return menu;
    }

    private static void ApplyColors(ContextMenuStrip menu)
    {
        menu.BackColor = FromRgb(Theme.Rgb(Theme.IsDark ? "Card" : "Bg"));
        menu.ForeColor = FromRgb(Theme.Rgb("Fg"));
        if (menu.IsHandleCreated)
        {
            Theme.ApplyFrame(menu.Handle, "Popup", caption: false);
        }
    }

    private static Font MenuFont(FontStyle style)
    {
        var font = new Font("Segoe UI Variable Text", 9.75f, style);
        if (font.Name == "Segoe UI Variable Text")
        {
            return font;
        }

        font.Dispose();
        return new Font("Segoe UI", 9.75f, style);
    }

    private static Color FromRgb(int rgb) => Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);

    private sealed class Renderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(e.ToolStrip.BackColor);

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            // No frame.
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // No margin strip.
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            // Spacing only, no line.
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled)
            {
                return;
            }

            var bounds = new Rectangle(0, 0, e.Item.Width - 1, e.Item.Height - 1);
            int radius = Math.Min(bounds.Height / 2, (int)Math.Round(6 * e.Graphics.DpiX / 96f));
            using GraphicsPath path = Rounded(bounds, radius);
            using var brush = new SolidBrush(FromRgb(Theme.Rgb(Theme.IsDark ? "Control" : "Card")));
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.FillPath(brush, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.ToolStrip?.ForeColor ?? e.TextColor;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = e.ImageRectangle;
            float s = Math.Min(r.Width, r.Height) / 16f;
            float cx = r.Left + (r.Width / 2f);
            float cy = r.Top + (r.Height / 2f);
            using var pen = new Pen(e.ToolStrip?.ForeColor ?? Color.Black, 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(pen, [new PointF(cx - (4.5f * s), cy + (0.2f * s)), new PointF(cx - (1.3f * s), cy + (3.4f * s)), new PointF(cx + (4.8f * s), cy - (3.4f * s))]);
        }

        private static GraphicsPath Rounded(Rectangle r, int radius)
        {
            int d = Math.Max(2, radius * 2);
            var path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
