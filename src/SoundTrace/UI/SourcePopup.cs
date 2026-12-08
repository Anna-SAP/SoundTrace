using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SoundTrace.UI;

public sealed class SourcePopup : Form
{
    private readonly Font _headingFont, _rowFont, _captionFont;
    private readonly Label _title, _summary, _footer, _warning, _empty, _detailTitle, _detailCaption, _detailNote;
    private readonly Panel _mark, _list, _details;
    private readonly SourceTile _back, _close;
    private readonly Dictionary<string, SourceTile> _tiles = new(StringComparer.Ordinal);
    private readonly List<SourceTile> _operations = new();
    private readonly ToolTip _tips = new();
    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 125 };
    private IReadOnlyList<SourceRow> _rows = Array.Empty<SourceRow>();
    private SourceRow? _selected;
    private Point _anchor;
    private int _dpi = 96;
    private int _listHeightDip;
    private int _footerTop;
    private bool _interactive;
    private long _lastInside;
    private string _warningText = "";

    public event Action<string, SourceAction>? ActionRequested;

    public SourcePopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Palette.Surface;
        Text = "SoundTrace · 声音来源";
        AccessibleName = Text;
        var family = SystemFonts.MessageBoxFont?.FontFamily.Name ?? "Microsoft YaHei UI";
        _headingFont = new Font(family, 15f, FontStyle.Bold);
        _rowFont = new Font(family, 10f);
        _captionFont = new Font(family, 9f);
        _title = MakeLabel(_headingFont, Palette.Ink);
        _summary = MakeLabel(_captionFont, Palette.Muted);
        _footer = MakeLabel(_captionFont, Palette.Muted);
        _warning = MakeLabel(_captionFont, Palette.Danger);
        _empty = MakeLabel(_rowFont, Palette.Muted);
        _empty.TextAlign = ContentAlignment.MiddleCenter;
        _detailTitle = MakeLabel(_rowFont, Palette.Ink);
        _detailCaption = MakeLabel(_captionFont, Palette.Muted);
        _detailTitle.TextAlign = _detailCaption.TextAlign = ContentAlignment.MiddleLeft;
        _detailNote = MakeLabel(_captionFont, Palette.Muted);
        _detailNote.TextAlign = ContentAlignment.TopLeft;
        _detailNote.Visible = false;
        _list = CreatePane(1);
        _details = CreatePane(1);
        _list.Controls.Add(_empty);
        _details.Controls.AddRange(new Control[] { _detailTitle, _detailCaption, _detailNote });
        _mark = new Panel { BackColor = Palette.Surface, TabStop = false };
        _mark.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            TrayArt.PaintMark(e.Graphics, _mark.ClientRectangle, _rows.Any(r => r.State == SourceState.Playing));
        };
        _back = NavigationButton(Glyph.Back, "返回声音来源", 0, (_, _) => BackToList());
        _close = NavigationButton(Glyph.Cross, "收起面板", 2, (_, _) => Hide());
        Controls.AddRange(new Control[] { _mark, _back, _title, _summary, _close, _list, _details, _footer, _warning });
        _tips.InitialDelay = 550;
        _tips.AutomaticDelay = 550;
        _tips.AutoPopDelay = 12000;
        _tips.ShowAlways = true;
        _hoverTimer.Tick += (_, _) => TrackHover();
        UpdateSources(Array.Empty<SourceRow>(), 0);
    }

    private static Panel CreatePane(int tabIndex) => new()
    {
        AutoScroll = true, TabStop = false, TabIndex = tabIndex, BackColor = Palette.Surface
    };

    private static Label MakeLabel(Font font, Color foreground) => new()
    {
        Font = font, ForeColor = foreground, BackColor = Palette.Surface,
        UseMnemonic = false, AutoEllipsis = true, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft,
        TabStop = false, Margin = Padding.Empty
    };

    private SourceTile NavigationButton(Glyph glyph, string name, int tabIndex, EventHandler clicked)
    {
        var button = new SourceTile(_rowFont, _captionFont, navGlyph: glyph)
        {
            AccessibleName = name, TabIndex = tabIndex, BackColor = Palette.Surface
        };
        _tips.SetToolTip(button, name);
        button.Click += clicked;
        return button;
    }

    // Called on the UI thread. Row IDs identify an individual live session or browser tab.
    public void UpdateSources(IReadOnlyList<SourceRow> sources, int connectedBrowsers, string? warning = null)
    {
        var shapeChanged = !_rows.Select(r => r.Id).SequenceEqual(sources.Select(r => r.Id));
        var wasActive = _rows.Any(r => r.State == SourceState.Playing);
        _rows = sources.ToArray();
        var alive = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            alive.Add(row.Id);
            if (!_tiles.TryGetValue(row.Id, out var tile))
            {
                tile = new SourceTile(_rowFont, _captionFont, quick: true) { DrawingDpi = _dpi };
                tile.Click += (_, _) => { if (tile.Source is {} current) OpenDetails(current); };
                tile.Quick!.Click += (_, _) =>
                {
                    if (tile.Source is { Quick: { } action } current) ActionRequested?.Invoke(current.Id, action);
                };
                _tiles.Add(row.Id, tile);
                _list.Controls.Add(tile);
            }
            if (tile.Source is not { } shown || shown.Title != row.Title || shown.Caption != row.Caption ||
                shown.Content != row.Content || shown.TitlePending != row.TitlePending || shown.State != row.State ||
                shown.Quick != row.Quick)
            {
                _tips.SetToolTip(tile, row.ToolTip);
                _tips.SetToolTip(tile.Quick!, row.QuickHint);
            }
            tile.SetSource(row);
            tile.TabIndex = i;
        }
        foreach (var id in _tiles.Keys.Where(id => !alive.Contains(id)).ToArray())
        {
            var tile = _tiles[id];
            _tips.SetToolTip(tile, null);
            _tips.SetToolTip(tile.Quick!, null);
            _list.Controls.Remove(tile);
            tile.Dispose();
            _tiles.Remove(id);
        }
        string connection = connectedBrowsers == 0 ? "浏览器扩展未连接" : $"浏览器扩展已连接 · {connectedBrowsers}";
        if (_footer.Text != connection)
        {
            _footer.Text = connection;
            _tips.SetToolTip(_footer, connectedBrowsers == 0
                ? "启用浏览器扩展后，此处可显示正在播放声音的标签页。"
                : $"当前有 {connectedBrowsers} 个浏览器扩展连接。");
            Invalidate();
        }
        var nextWarning = warning?.Trim() ?? "";
        bool warningChanged = _warningText != nextWarning;
        _warningText = nextWarning;
        if (warningChanged)
        {
            _warning.Text = nextWarning;
            _tips.SetToolTip(_warning, nextWarning);
        }
        _empty.Text = _warningText.Length == 0 ? "当前没有发声来源" : "当前没有可显示的来源";
        _empty.Visible = _rows.Count == 0;
        if (wasActive != _rows.Any(r => r.State == SourceState.Playing)) _mark.Invalidate();
        bool detailsChanged = UpdateView();
        if (Visible && (shapeChanged || warningChanged || detailsChanged)) Arrange();
    }

    public void ShowAtTray(Point screenPoint, bool interactive)
    {
        if (IsDisposed) return;
        if (!Visible)
        {
            _selected = null;
            _interactive = interactive;
            _anchor = screenPoint;
            _dpi = MonitorDpi(screenPoint);
            _listHeightDip = 0;
            UpdateView();
            Arrange();
            _lastInside = Environment.TickCount64;
            Show();
            _hoverTimer.Start();
        }
        else if (interactive) _interactive = true;
        if (interactive)
        {
            Activate();
            if (!ContainsFocus) FocusFirst();
        }
    }

    private void FocusFirst()
    {
        if (_selected != null) _back.Focus();
        else if (_rows.Count > 0) _tiles[_rows[0].Id].Focus();
        else _close.Focus();
    }

    protected override bool ShowWithoutActivation => !_interactive;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; } // WS_EX_TOOLWINDOW
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    private void OpenDetails(SourceRow row)
    {
        _interactive = true;
        Activate();
        _selected = row;
        _details.AutoScrollPosition = Point.Empty;
        UpdateView();
        Arrange();
        _back.Focus();
    }

    private void BackToList()
    {
        var id = _selected?.Id;
        _selected = null;
        UpdateView();
        Arrange();
        if (id != null && _tiles.TryGetValue(id, out var tile)) tile.Focus();
        else FocusFirst();
    }

    private bool UpdateView()
    {
        bool isDetail = _selected != null;
        _mark.Visible = _list.Visible = !isDetail;
        _back.Visible = _details.Visible = isDetail;
        _title.Text = isDetail ? "来源操作" : "声音来源";
        if (!isDetail)
        {
            // Counts what makes sound, then what the user can resume or unmute.
            int playing = _rows.Count(r => r.State == SourceState.Playing);
            int tabs = _rows.Count(r => r.IsTab && r.State == SourceState.Playing);
            int paused = _rows.Count(r => r.State == SourceState.Paused), muted = _rows.Count(r => r.State == SourceState.Muted);
            string summary = $"{tabs} 个标签页 · {playing - tabs} 个音频会话";
            if (paused > 0) summary += $" · {paused} 个已暂停";
            if (muted > 0) summary += $" · {muted} 个已静音";
            SetSummary(summary);
            return false;
        }
        var row = _rows.FirstOrDefault(r => r.Id == _selected!.Id);
        if (row != null) _selected = row;
        SetSummary(_selected!.KindLabel);
        // Lead with what the source plays; the app name moves into the caption.
        var content = _selected.Content;
        string heading = content?.Full ?? _selected.Title;
        if (_detailTitle.Text != heading)
        {
            _detailTitle.Text = heading;
            _tips.SetToolTip(_detailTitle, heading);
        }
        var actions = row?.Actions ?? Array.Empty<SourceAction>();
        string detail = content != null && !_selected.IsTab ? $"{_selected.Title} · {_selected.Detail}" : _selected.Detail;
        if (_selected.StatusText is { } status) detail = $"{status} · {detail}";
        string caption = row == null ? "此来源已停止发声或已断开连接。" :
            actions.Count == 0 ? $"{detail}  ·  此来源没有可用操作" : detail;
        if (_detailCaption.Text != caption)
        {
            _detailCaption.Text = caption;
            _tips.SetToolTip(_detailCaption, caption);
        }
        string note = row == null ? "" : _selected.ContentNote;
        bool noteResized = (_detailNote.Text.Length == 0) != (note.Length == 0);
        if (_detailNote.Text != note)
        {
            _detailNote.Text = note;
            _tips.SetToolTip(_detailNote, note.Length == 0 ? null : note);
        }
        // Pause becomes Play and Mute becomes Unmute in place, so keyboard focus stays on the action.
        if (_operations.Count == actions.Count &&
            _operations.Select(o => Slot(o.Operation!.Value)).SequenceEqual(actions.Select(Slot)))
        {
            for (int i = 0; i < actions.Count; i++) _operations[i].SetOperation(actions[i], _selected.IsTab);
            return noteResized;
        }
        foreach (var old in _operations)
        {
            _details.Controls.Remove(old);
            old.Dispose();
        }
        _operations.Clear();
        foreach (var action in actions)
        {
            var tile = new SourceTile(_rowFont, _captionFont, operation: action)
                { TabIndex = _operations.Count, DrawingDpi = _dpi };
            tile.SetOperation(action, _selected.IsTab);
            tile.Click += (_, _) =>
            {
                var live = _rows.FirstOrDefault(s => s.Id == _selected?.Id);
                if (live != null && tile.Operation is { } current && live.Actions.Contains(current))
                    ActionRequested?.Invoke(live.Id, current);
            };
            _operations.Add(tile);
            _details.Controls.Add(tile);
        }
        return true;
    }

    // An action and the one that undoes it share a place in the list.
    private static SourceAction Slot(SourceAction action) => action switch
    {
        SourceAction.Play => SourceAction.Pause,
        SourceAction.UnmuteSession => SourceAction.MuteSession,
        SourceAction.UnmuteTab => SourceAction.MuteTab,
        _ => action
    };

    private void SetSummary(string text)
    {
        if (_summary.Text == text) return;
        _summary.Text = text;
        // The counts can be wider than the header.
        _tips.SetToolTip(_summary, _selected == null ? text : null);
    }

    private int D(int value) => (int)Math.Round(value * _dpi / 96.0);

    private void Arrange()
    {
        var work = Screen.FromPoint(_anchor).WorkingArea;
        int width = Math.Min(D(426), Math.Max(1, work.Width - D(12)));
        int header = D(76);
        int margin = D(14);
        int innerWidth = Math.Max(1, width - 2 * margin);
        int warningHeight = _warningText.Length == 0 ? 0 :
            Math.Min(D(80), TextRenderer.MeasureText(_warningText, _captionFont, new Size(innerWidth, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + D(10));
        int footer = D(42) + warningHeight;
        int desiredContent;
        if (_selected != null) desiredContent = D(89 + 46 * _operations.Count) + DetailNoteHeight;
        else
        {
            int needed = _rows.Count == 0 ? 90 : 66 * Math.Min(5, _rows.Count);
            // Keep targets under the pointer stable when a transient source stops.
            _listHeightDip = Math.Max(needed, _listHeightDip);
            desiredContent = D(_listHeightDip);
        }
        int height = Math.Max(1, Math.Min(header + desiredContent + footer, work.Height - D(12)));
        int content = Math.Max(1, height - header - footer);
        int gap = D(7);
        int x = Math.Clamp(_anchor.X - width + D(24), work.Left, Math.Max(work.Left, work.Right - width));
        int y = _anchor.Y >= work.Top + work.Height / 2
            ? Math.Min(work.Bottom - height - gap, _anchor.Y - height - gap)
            : Math.Max(work.Top + gap, _anchor.Y + gap);
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height));

        SuspendLayout();
        Bounds = new Rectangle(x, y, width, height);
        _back.SetBounds(D(14), D(18), D(38), D(38));
        _mark.SetBounds(D(17), D(19), D(36), D(36));
        _title.SetBounds(D(64), D(10), Math.Max(1, width - D(134)), D(32));
        _summary.SetBounds(D(65), D(42), Math.Max(1, width - D(134)), D(22));
        _close.SetBounds(width - margin - D(32), D(20), D(32), D(32));
        _list.SetBounds(margin, header, innerWidth, content);
        _details.Bounds = _list.Bounds;
        _footerTop = height - footer;
        _footer.SetBounds(D(28), _footerTop + D(5), Math.Max(1, width - D(47)), D(30));
        _warning.Visible = warningHeight > 0;
        _warning.SetBounds(margin, _footerTop + D(35), innerWidth, warningHeight);
        _back.DrawingDpi = _close.DrawingDpi = _dpi;
        ArrangeRows(content);
        if (_selected != null) ArrangeDetails();
        ResumeLayout(false);
        Invalidate();
    }

    private void ArrangeRows(int viewport)
    {
        _list.AutoScrollMinSize = new Size(0, _rows.Count * D(66));
        int top = _list.AutoScrollPosition.Y;
        int width = Math.Max(1, _list.ClientSize.Width);
        _empty.SetBounds(0, top, width, viewport);
        foreach (var row in _rows)
        {
            var tile = _tiles[row.Id];
            tile.DrawingDpi = _dpi;
            tile.SetBounds(0, top, width, D(60));
            top += D(66);
        }
    }

    // Two caption lines for where the title came from. Measured by text because a control on a
    // hidden form always reports Visible = false.
    private int DetailNoteHeight => _detailNote.Text.Length == 0 ? 0 : D(38);

    private void ArrangeDetails()
    {
        int note = DetailNoteHeight;
        _details.AutoScrollMinSize = new Size(0, D(89) + note + _operations.Count * D(46));
        int top = _details.AutoScrollPosition.Y, width = Math.Max(1, _details.ClientSize.Width);
        _detailTitle.SetBounds(D(4), top, width - D(8), D(40));
        _detailCaption.SetBounds(D(4), top + D(40), width - D(8), D(40));
        _detailNote.Visible = note > 0;
        _detailNote.SetBounds(D(4), top + D(82), width - D(8), Math.Max(1, note - D(4)));
        top += D(89) + note;
        foreach (var tile in _operations)
        {
            tile.DrawingDpi = _dpi;
            tile.SetBounds(0, top, width, D(40));
            top += D(46);
        }
    }

    private void TrackHover()
    {
        if (!Visible || _interactive) return;
        var cursor = Cursor.Position;
        var anchorArea = new Rectangle(_anchor.X - D(18), _anchor.Y - D(18), D(36), D(36));
        if (Bounds.Contains(cursor) || anchorArea.Contains(cursor)) _lastInside = Environment.TickCount64;
        else if (Environment.TickCount64 - _lastInside > 480) Hide();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) _hoverTimer?.Stop();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!_interactive || !Visible || !IsHandleCreated || Disposing) return;
        BeginInvoke((Action)(() =>
        {
            if (IsDisposed || !Visible || !_interactive || !IsWindowEnabled(Handle)) return;
            // MessageBox.Show(this, ...) enters a native modal loop. Keep the owner in place.
            var foreground = GetForegroundWindow();
            if (foreground == Handle || GetAncestor(foreground, 3) == Handle) return;
            Hide();
        }));
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21 && !_interactive) // WM_MOUSEACTIVATE
        {
            // The shell may forward an activation request while the pointer is still
            // over the tray. Only a real press within the panel should pin it open.
            if (!Bounds.Contains(Cursor.Position) || Control.MouseButtons == MouseButtons.None)
            {
                m.Result = (IntPtr)3; // MA_NOACTIVATE; still deliver the mouse message.
                return;
            }
            _interactive = true;
        }
        base.WndProc(ref m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            if (_selected == null) Hide(); else BackToList();
            return true;
        }
        if (keyData == Keys.Up || keyData == Keys.Down)
        {
            var tiles = _selected == null ? _rows.Select(r => _tiles[r.Id]).ToList() : _operations;
            if (tiles.Count > 0)
            {
                int index = tiles.FindIndex(t => t.ContainsFocus);
                int next = index < 0 ? 0 : Math.Clamp(index + (keyData == Keys.Up ? -1 : 1), 0, tiles.Count - 1);
                // From a row button, move to the next row's button.
                if (index >= 0 && tiles[index].Quick?.Focused == true && tiles[next] is { Quick: { } quick, Source.Quick: not null })
                    quick.Focus();
                else tiles[next].Focus();
                return true;
            }
        }
        if ((keyData == Keys.Left || keyData == Keys.Right) && _selected == null &&
            _rows.Select(r => _tiles[r.Id]).FirstOrDefault(t => t.ContainsFocus) is { Quick: { } button, Source.Quick: not null } row)
        {
            // Right moves from a row to its play, pause or mute button; Left moves back.
            if (keyData == Keys.Right && row.Focused) { button.Focus(); return true; }
            if (keyData == Keys.Left && button.Focused) { row.Focus(); return true; }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 2 || Height < 2) return;
        using var edge = new Pen(Palette.Line);
        e.Graphics.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
        e.Graphics.DrawLine(edge, D(14), _footerTop, Width - D(14), _footerTop);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var dot = new SolidBrush(_footer.Text.Contains("未连接", StringComparison.Ordinal) ? Palette.Muted : Palette.Accent);
        e.Graphics.FillEllipse(dot, D(16), _footerTop + D(17), D(6), D(6));
    }

    private static int MonitorDpi(Point point)
    {
        var monitor = MonitorFromPoint(point, 2);
        return monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out var x, out _) == 0 && x > 0
            ? (int)x : 96;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, uint attribute, ref int value, int size);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hoverTimer.Stop();
            _hoverTimer.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            _headingFont.Dispose();
            _rowFont.Dispose();
            _captionFont.Dispose();
        }
    }
}
