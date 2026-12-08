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
    internal SourceAction? Operation { get; private set; }
    /// <summary>The play, pause or mute button on a source row. Null on other tiles.</summary>
    internal QuickButton? Quick { get; }
    private readonly Glyph? _navigationGlyph;
    private readonly Font _titleFont;
    private readonly Font _captionFont;
    private bool _hovering;
    private int _dpi = 96;

    internal int DrawingDpi
    {
        get => _dpi;
        set
        {
            if (_dpi == value) return;
            _dpi = value;
            if (Quick != null) Quick.DrawingDpi = value;
            PlaceQuick();
            Invalidate();
        }
    }

    internal SourceTile(Font title, Font caption, SourceAction? operation = null, Glyph? navGlyph = null, bool quick = false)
    {
        _titleFont = title;
        _captionFont = caption;
        _navigationGlyph = navGlyph;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseMnemonic = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
        if (operation.HasValue) SetOperation(operation.Value, false);
        if (!quick) return;
        // A child control, so that keyboard and screen reader users reach it like any button.
        Quick = new QuickButton { Visible = false, Backdrop = Palette.Tile };
        // The tile reports leaving when the pointer moves onto its button. Keep the hover then.
        Quick.MouseEnter += (_, _) => SetHover(true);
        Quick.MouseLeave += (_, _) => SetHover(PointerInside);
        Controls.Add(Quick);
    }

    internal void SetSource(SourceRow next)
    {
        var previous = Source;
        Source = next;
        if (Quick != null)
        {
            if (next.Quick is { } action) Quick.SetAction(action, $"{next.QuickLabel}：{next.Title}");
            Quick.Visible = next.Quick.HasValue;
        }
        if (previous?.Title != next.Title || previous?.Caption != next.Caption || previous?.Content != next.Content ||
            previous?.State != next.State || previous?.Quick != next.Quick)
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
        SourceAction.UnmuteTab => ("取消标签页静音", Glyph.Speaker),
        SourceAction.CloseTab => ("关闭标签页", Glyph.WindowClose),
        SourceAction.CloseApp => ("请求关闭应用", Glyph.WindowClose),
        SourceAction.EndProcess => ("结束进程…", Glyph.Power),
        SourceAction.MuteSession => ("静音来源", Glyph.Mute),
        SourceAction.UnmuteSession => ("取消静音", Glyph.Speaker),
        SourceAction.Pause => ("暂停播放", Glyph.Pause),
        SourceAction.Play => ("继续播放", Glyph.Play),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    /// <summary>Actions that give back sound the user stopped. Drawn in the accent color.</summary>
    internal static bool Restores(SourceAction action) =>
        action is SourceAction.Play or SourceAction.UnmuteSession or SourceAction.UnmuteTab;

    /// <summary>Changes an action tile in place, so that keyboard focus stays on it.</summary>
    internal void SetOperation(SourceAction action, bool browser)
    {
        var label = action == SourceAction.EndProcess && browser ? "结束整个浏览器…" : Describe(action).Label;
        if (Operation == action && Text == label) return;
        Operation = action;
        Text = AccessibleName = label;
        Invalidate();
    }

    private int D(int dip) => (int)Math.Round(dip * _dpi / 96.0);
    private static int Bars(float? peak) =>
        peak is float value && float.IsFinite(value)
            ? (int)Math.Ceiling(Math.Sqrt(Math.Clamp(value, 0, 1)) * 8)
            : -1;
    private static TextFormatFlags TextFlags => TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
        TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;

    private bool PointerInside => IsHandleCreated && ClientRectangle.Contains(PointToClient(Cursor.Position));

    private void SetHover(bool hovering)
    {
        if (_hovering == hovering) return;
        _hovering = hovering;
        if (Quick != null) Quick.Backdrop = hovering ? Palette.Hover : Palette.Tile;
        Invalidate();
    }

    private void PlaceQuick()
    {
        int size = D(32);
        Quick?.SetBounds(Width - D(30) - size, (Height - size) / 2, size, size);
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PlaceQuick(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); SetHover(true); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(PointerInside); }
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
        if (Operation is { } operation)
        {
            var (_, glyph) = Describe(operation);
            var color = operation == SourceAction.EndProcess ? Palette.Danger : Restores(operation) ? Palette.Accent : Palette.Ink;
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
        // Text ends before the row button, which sits left of the chevron.
        int right = Width - D(30) - (source.Quick.HasValue ? D(42) : 0);
        int available = Math.Max(1, right - x);
        bool playing = source.State == SourceState.Playing;
        var ink = playing ? Palette.Ink : Palette.Muted;
        var line = new Rectangle(x, D(6), available, Height / 2 - D(4));
        if (source.Subject is { Length: > 0 } subject && available > D(140))
        {
            // The app name keeps its natural width up to 40%; what it plays fills the rest of the line.
            int name = TextRenderer.MeasureText(g, source.Title, _titleFont, new Size(int.MaxValue, line.Height), TextFlags).Width;
            name = Math.Min(name, Math.Max(D(56), available * 2 / 5));
            TextRenderer.DrawText(g, source.Title, _titleFont, line with { Width = name }, ink, TextFlags);
            int left = x + name + D(10);
            // A window caption can show a different page than the one making sound, so it is drawn quieter.
            var tone = playing && source.Content?.Origin != TitleOrigin.Window ? Palette.Accent : Palette.Muted;
            TextRenderer.DrawText(g, subject, _titleFont,
                new Rectangle(left, line.Y, Math.Max(1, line.Right - left), line.Height), tone, TextFlags);
        }
        else TextRenderer.DrawText(g, source.Title, _titleFont, line, ink, TextFlags);
        var bars = Bars(source.Peak);
        int captionRight = right;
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
        var caption = new Rectangle(x, Height / 2, Math.Max(1, captionRight - x), Height / 2 - D(5));
        if (source.StatusText is { } status)
        {
            // "已暂停" or "已静音" leads the caption in its own color, so a stopped row stands out.
            int width = Math.Min(caption.Width,
                TextRenderer.MeasureText(g, status, _captionFont, new Size(int.MaxValue, caption.Height), TextFlags).Width);
            TextRenderer.DrawText(g, status, _captionFont, caption with { Width = width },
                source.State == SourceState.Muted ? Palette.Danger : Palette.Ink, TextFlags);
            int left = caption.X + width + D(8);
            caption = new Rectangle(left, caption.Y, Math.Max(1, caption.Right - left), caption.Height);
        }
        TextRenderer.DrawText(g, source.Caption, _captionFont, caption, Palette.Muted, TextFlags);
        Glyphs.Draw(g, Glyph.Next, new Rectangle(Width - D(24), (Height - D(14)) / 2, D(14), D(14)), Palette.Muted);
    }
}

/// <summary>The round button on a source row: pause, play, mute or unmute.</summary>
internal sealed class QuickButton : Button
{
    private bool _hovering;
    private Color _backdrop = Palette.Tile;
    internal SourceAction? Action { get; private set; }
    internal int DrawingDpi { get; set; } = 96;

    /// <summary>The tile's fill behind the button, which changes while the tile is hovered.</summary>
    internal Color Backdrop
    {
        get => _backdrop;
        set { if (_backdrop != value) { _backdrop = value; Invalidate(); } }
    }

    internal QuickButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseMnemonic = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
    }

    internal void SetAction(SourceAction action, string name)
    {
        if (Action == action && Text == name) return;
        Action = action;
        Text = AccessibleName = name;
        Invalidate();
    }

    private int D(int dip) => (int)Math.Round(dip * DrawingDpi / 96.0);

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovering = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovering = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_backdrop);
        if (Action is not { } action || Width < 4 || Height < 4) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool restore = SourceTile.Restores(action), focus = Focused && ShowFocusCues;
        float stroke = focus ? D(2) : 1;
        var circle = new RectangleF(stroke / 2 + 0.5f, stroke / 2 + 0.5f, Width - stroke - 1, Height - stroke - 1);
        using (var fill = new SolidBrush(restore ? Palette.Soft : _hovering ? Palette.Surface : _backdrop))
            g.FillEllipse(fill, circle);
        using (var pen = new Pen(focus || _hovering ? Palette.Accent : Palette.Line, stroke))
            g.DrawEllipse(pen, circle);
        var glyph = action switch
        {
            SourceAction.Pause => Glyph.Pause,
            SourceAction.Play => Glyph.Play,
            SourceAction.UnmuteSession or SourceAction.UnmuteTab => Glyph.Speaker,
            _ => Glyph.Mute
        };
        int size = D(16);
        Glyphs.Draw(g, glyph, new Rectangle((Width - size) / 2, (Height - size) / 2, size, size),
            restore ? Palette.Accent : Palette.Ink);
    }
}
