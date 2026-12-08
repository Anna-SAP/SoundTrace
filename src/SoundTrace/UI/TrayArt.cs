using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SoundTrace.UI;

public static class TrayArt
{
    public static Icon CreateIcon(bool active)
    {
        // The shell chooses the physical size when the icon moves between displays.
        using var canvas = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(canvas))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PaintMark(g, new Rectangle(2, 2, 60, 60), active);
        }
        var handle = canvas.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    internal static void PaintMark(Graphics g, Rectangle bounds, bool active)
    {
        var state = g.Save();
        g.TranslateTransform(bounds.Left, bounds.Top);
        g.ScaleTransform(bounds.Width / 64f, bounds.Height / 64f);
        using var body = Glyphs.Rounded(new RectangleF(1, 1, 62, 62), 17);
        using var fill = new SolidBrush(active ? Color.FromArgb(6, 120, 105) : Color.FromArgb(66, 82, 90));
        g.FillPath(fill, body);
        using var edge = new Pen(Color.FromArgb(105, 255, 255, 255), 1.4f);
        g.DrawPath(edge, body);
        using var stem = new Pen(Color.White, 6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(stem, 15, 28, 15, 36);
        g.DrawLine(stem, 26, 17, 26, 47);
        g.DrawLine(stem, 37, 23, 37, 41);
        g.DrawLine(stem, 48, 28, 48, 36);
        g.Restore(state);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}

internal enum Glyph { App, Tab, Speaker, Back, Cross, Next, Focus, Mute, Power, WindowClose, Play, Pause }

internal static class Glyphs
{
    internal static GraphicsPath Rounded(RectangleF rect, float radius)
    {
        var p = new GraphicsPath();
        var d = Math.Max(1, Math.Min(radius * 2, Math.Min(rect.Width, rect.Height)));
        p.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        p.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        p.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        p.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    internal static void Draw(Graphics g, Glyph glyph, Rectangle r, Color ink)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(r.X, r.Y);
        g.ScaleTransform(r.Width / 24f, r.Height / 24f);
        using var p = new Pen(ink, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        switch (glyph)
        {
            case Glyph.Tab:
            case Glyph.WindowClose:
                using (var window = Rounded(new RectangleF(2.8f, 4.8f, 18.4f, 14.4f), 2.1f))
                    g.DrawPath(p, window);
                if (glyph == Glyph.Tab) g.DrawLine(p, 3.5f, 9.3f, 20.5f, 9.3f);
                else { g.DrawLine(p, 10, 10, 14, 14); g.DrawLine(p, 14, 10, 10, 14); }
                break;
            case Glyph.App:
                for (var i = 0; i < 4; i++)
                {
                    using var tile = Rounded(new RectangleF(3.5f + i % 2 * 10, 3.5f + i / 2 * 10, 7, 7), 1.5f);
                    g.DrawPath(p, tile);
                }
                break;
            case Glyph.Speaker:
            case Glyph.Mute:
                g.DrawPolygon(p, new Point[] { new(3, 9), new(7, 9), new(12, 5), new(12, 19), new(7, 15), new(3, 15) });
                if (glyph == Glyph.Mute) { g.DrawLine(p, 16, 10, 21, 15); g.DrawLine(p, 21, 10, 16, 15); }
                else { g.DrawArc(p, 9, 7, 8, 10, -55, 110); g.DrawArc(p, 7, 4, 14, 16, -50, 100); }
                break;
            case Glyph.Cross: g.DrawLine(p, 6, 6, 18, 18); g.DrawLine(p, 18, 6, 6, 18); break;
            case Glyph.Back:
                g.DrawLines(p, new Point[] { new(12, 6), new(6, 12), new(12, 18) });
                g.DrawLine(p, 7, 12, 20, 12);
                break;
            case Glyph.Next: g.DrawLines(p, new Point[] { new(9, 6), new(15, 12), new(9, 18) }); break;
            case Glyph.Focus:
                g.DrawLines(p, new Point[] { new(11, 5), new(5, 5), new(5, 19), new(19, 19), new(19, 13) });
                g.DrawLine(p, 11, 13, 19, 5);
                g.DrawLines(p, new Point[] { new(13, 5), new(19, 5), new(19, 11) });
                break;
            case Glyph.Power: g.DrawArc(p, 4, 4, 16, 16, -49, 278); g.DrawLine(p, 12, 3, 12, 12); break;
            case Glyph.Play:
            {
                // Filled like a media player's buttons; the pen rounds the corners.
                using var fill = new SolidBrush(ink);
                using var shape = new GraphicsPath();
                shape.AddPolygon(new PointF[] { new(8, 5.5f), new(18.5f, 12), new(8, 18.5f) });
                g.FillPath(fill, shape);
                g.DrawPath(p, shape);
                break;
            }
            case Glyph.Pause:
            {
                using var fill = new SolidBrush(ink);
                foreach (float left in new[] { 6.8f, 13.6f })
                {
                    using var bar = Rounded(new RectangleF(left, 5, 3.6f, 14), 1.2f);
                    g.FillPath(fill, bar);
                }
                break;
            }
        }
        g.Restore(state);
    }
}
