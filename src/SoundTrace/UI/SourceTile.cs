using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SoundTrace.UI;

internal static class Palette
{
    private static Color Choose(Color normal, Color contrast) => SystemInformation.HighContrast ? contrast : normal;
    internal static Color Surface => Choose(Color.FromArgb(246, 248, 249), SystemColors.Window);
    internal static Color Tile => SystemColors.Window;
    internal static Color Ink => Choose(Color.FromArgb(28, 42, 47), SystemColors.WindowText);
    internal static Color Muted => Choose(Color.FromArgb(78, 97, 104), SystemColors.WindowText);
    internal static Color Line => Choose(Color.FromArgb(217, 225, 227), SystemColors.WindowText);
    internal static Color Accent => Choose(Color.FromArgb(4, 109, 95), SystemColors.HotTrack);
    internal static Color Soft => Choose(Color.FromArgb(223, 241, 236), SystemColors.Window);
    internal static Color Hover => Choose(Color.FromArgb(234, 243, 241), SystemColors.Window);
    internal static Color Danger => Choose(Color.FromArgb(161, 45, 44), SystemColors.WindowText);
}

internal sealed class SourceTile : Button
{
    internal SourceRow? Source { get; private set; }
    internal SourceAction? Operation { get; }
    private readonly Glyph? _navigationGlyph;
    private readonly Font _titleFont;
    private readonly Font _captionFont;
    private bool _hovering;
    internal int DrawingDpi { get; set; } = 96;

    internal SourceTile(Font title, Font caption, SourceAction? operation = null, Glyph? navGlyph = null)
    {
        _titleFont = title;
        _captionFont = caption;
        Operation = operation;
        _navigationGlyph = navGlyph;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseMnemonic = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
        if (operation.HasValue) Text = AccessibleName = Describe(operation.Value).Label;
    }

    internal void SetSource(SourceRow next)
    {
        var previous = Source;
        Source = next;
        if (previous?.Title != next.Title || previous?.Caption != next.Caption || previous?.Content != next.Content)
        {
            Text = next.Title;
            AccessibleName = next.AccessibleText;
            Invalidate();
        }
        else if (Bars(previous?.Peak) != Bars(next.Peak)) Invalidate();
    }

    internal static (string Label, Glyph Symbol) Describe(SourceAction action) => action switch
    {
        SourceAction.FocusTab => ("转到标签页", Glyph.Focus),
        SourceAction.MuteTab => ("静音标签页", Glyph.Mute),
        SourceAction.CloseTab => ("关闭标签页", Glyph.WindowClose),
        SourceAction.CloseApp => ("请求关闭应用", Glyph.WindowClose),
        SourceAction.EndProcess => ("结束进程…", Glyph.Power),
        SourceAction.MuteSession => ("静音来源", Glyph.Mute),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    internal void SetBrowserScope(bool browser)
    {
        if (Operation != SourceAction.EndProcess) return;
        var label = browser ? "结束整个浏览器…" : "结束进程…";
        if (Text != label) { Text = AccessibleName = label; Invalidate(); }
    }

    private int D(int dip) => (int)Math.Round(dip * DrawingDpi / 96.0);
    private static int Bars(float? peak) =>
        peak is float value && float.IsFinite(value)
            ? (int)Math.Ceiling(Math.Sqrt(Math.Clamp(value, 0, 1)) * 8)
            : -1;
    private static TextFormatFlags TextFlags => TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
        TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovering = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovering = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 2 || Height < 2) return;
        var g = e.Graphics;
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool nav = _navigationGlyph.HasValue;
        var bounds = new RectangleF(1, 1, Width - 2, Height - 2);
        using (var path = Glyphs.Rounded(bounds, D(nav ? 7 : 9)))
        using (var brush = new SolidBrush(_hovering ? Palette.Hover : nav ? Palette.Surface : Palette.Tile))
        {
            g.FillPath(brush, path);
            if (!nav || Focused && ShowFocusCues || _hovering)
            {
                using var pen = new Pen(Focused && ShowFocusCues ? Palette.Accent : Palette.Line,
                    Focused && ShowFocusCues ? D(2) : 1);
                g.DrawPath(pen, path);
            }
        }
        if (nav)
        {
            int s = D(17);
            Glyphs.Draw(g, _navigationGlyph!.Value, new Rectangle((Width - s) / 2, (Height - s) / 2, s, s), Palette.Ink);
            return;
        }
        if (Operation.HasValue)
        {
            var (_, glyph) = Describe(Operation.Value);
            var color = Operation == SourceAction.EndProcess ? Palette.Danger : Palette.Ink;
            Glyphs.Draw(g, glyph, new Rectangle(D(14), (Height - D(18)) / 2, D(18), D(18)), color);
            TextRenderer.DrawText(g, Text, _titleFont, new Rectangle(D(44), 0, Math.Max(1, Width - D(54)), Height), color, TextFlags);
            return;
        }
        if (Source is not {} source) return;
        var origin = D(12);
        var size = D(36);
        var badge = new Rectangle(origin, (Height - size) / 2, size, size);
        var accent = source.IsTab ? Palette.Accent : Palette.Muted;
        using (var outline = Glyphs.Rounded(badge, D(8)))
        using (var fill = new SolidBrush(source.IsTab ? Palette.Soft : Palette.Surface))
            g.FillPath(fill, outline);
        var symbol = source.IsTab || source.KindLabel == "浏览器会话" ? Glyph.Tab :
            source.KindLabel.Contains("系统", StringComparison.Ordinal) ? Glyph.Speaker : Glyph.App;
        Glyphs.Draw(g, symbol, Rectangle.Inflate(badge, -D(7), -D(7)), accent);
        int x = badge.Right + D(10);
        int available = Math.Max(1, Width - x - D(30));
        var line = new Rectangle(x, D(6), available, Height / 2 - D(4));
        if (source.Subject is { Length: > 0 } subject && available > D(140))
        {
            // The app name keeps its natural width up to 40%; what it plays fills the rest of the line.
            int name = TextRenderer.MeasureText(g, source.Title, _titleFont, new Size(int.MaxValue, line.Height), TextFlags).Width;
            name = Math.Min(name, Math.Max(D(56), available * 2 / 5));
            TextRenderer.DrawText(g, source.Title, _titleFont, line with { Width = name }, Palette.Ink, TextFlags);
            int left = x + name + D(10);
            // A window caption can show a different page than the one making sound, so it is drawn quieter.
            var tone = source.Content?.Origin == TitleOrigin.Window ? Palette.Muted : Palette.Accent;
            TextRenderer.DrawText(g, subject, _titleFont,
                new Rectangle(left, line.Y, Math.Max(1, line.Right - left), line.Height), tone, TextFlags);
        }
        else TextRenderer.DrawText(g, source.Title, _titleFont, line, Palette.Ink, TextFlags);
        var bars = Bars(source.Peak);
        int captionRight = Width - D(30);
        if (bars >= 0 && available > D(145))
        {
            int left = captionRight - D(30);
            for (int i = 0; i < 8; i++)
            {
                int h = D(3 + i);
                using var brush = new SolidBrush(i < bars ? Palette.Accent : Palette.Line);
                g.FillRectangle(brush, left + D(i * 4), Height * 3 / 4 + D(4) - h, D(2), h);
            }
            captionRight = left - D(8);
        }
        TextRenderer.DrawText(g, source.Caption, _captionFont,
            new Rectangle(x, Height / 2, Math.Max(1, captionRight - x), Height / 2 - D(5)), Palette.Muted, TextFlags);
        Glyphs.Draw(g, Glyph.Next, new Rectangle(Width - D(24), (Height - D(14)) / 2, D(14), D(14)), Palette.Muted);
    }
}
