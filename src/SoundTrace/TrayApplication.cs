using System.Diagnostics;
using SoundTrace.Audio;
using SoundTrace.Browser;
using SoundTrace.Titles;
using SoundTrace.UI;
using Timer = System.Windows.Forms.Timer;

namespace SoundTrace;

internal sealed class TrayApplication : ApplicationContext
{
    private readonly EventWaitHandle _showSignal;
    private readonly AudioWorker _audio = new();
    private readonly BrowserHub _browsers = new();
    private readonly TitleWorker _titles = new();
    private readonly SourceCatalog _catalog = new();
    private readonly SourcePopup _popup = new();
    private readonly Icon _quiet = TrayArt.CreateIcon(false), _active = TrayArt.CreateIcon(true);
    private readonly ContextMenuStrip _menu = new();
    private readonly NotifyIcon _tray;
    private readonly Timer _refresh = new() { Interval = 180 };
    private readonly Timer _hover = new() { Interval = 240 };
    private Point _hoverPoint;
    private bool _hasSound, _busy, _disposed;
    private List<SourceItem> _items = [];

    public TrayApplication(EventWaitHandle showSignal)
    {
        _showSignal = showSignal;
        _menu.Items.Add("查看声音来源", null, (_, _) => ShowList(Cursor.Position, true));
        _menu.Items.Add("打开 Windows 音量合成器", null, (_, _) => Open("ms-settings:apps-volume"));
        string installRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        string guide = Path.Combine(installRoot, "README.md");
        if (File.Exists(guide))
            _menu.Items.Add("浏览器扩展与使用说明", null, (_, _) =>
            {
                try
                {
                    var info = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
                    info.ArgumentList.Add(guide);
                    Process.Start(info)?.Dispose();
                }
                catch (Exception ex) { Alert(ex.Message); }
            });
        string extensions = Path.Combine(installRoot, "extensions");
        if (Directory.Exists(extensions))
            _menu.Items.Add("打开浏览器扩展文件夹", null, (_, _) => Open(extensions));
        _menu.Items.Add(new ToolStripSeparator());
        var startup = new ToolStripMenuItem("登录 Windows 时启动");
        startup.Click += (_, _) =>
        {
            try { AutoStart.Set(!AutoStart.Enabled); }
            catch (Exception ex) { Alert(ex.Message); }
        };
        _menu.Items.Add(startup);
        _menu.Items.Add("退出 SoundTrace", null, (_, _) => ExitThread());
        _menu.Opening += (_, _) =>
        {
            _hover.Stop();
            _popup.Hide();
            try { startup.Checked = AutoStart.Enabled; startup.Enabled = true; }
            catch (System.Security.SecurityException) { startup.Enabled = false; }
        };

        _tray = new NotifyIcon
        {
            Icon = _quiet, Text = "SoundTrace · 声音来源", ContextMenuStrip = _menu, Visible = true
        };
        _tray.MouseMove += (_, _) =>
        {
            _hoverPoint = Cursor.Position;
            if (!_popup.Visible && !_busy && !_menu.Visible && !_hover.Enabled) _hover.Start();
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowList(Cursor.Position, true);
        };
        _hover.Tick += (_, _) =>
        {
            _hover.Stop();
            var point = Cursor.Position;
            // A tray icon doesn't receive MouseLeave. Discard a hover if the pointer
            // already left the last position that the notification area reported.
            if (!_busy && !_menu.Visible && !_popup.Visible &&
                Math.Abs(_hoverPoint.X - point.X) <= 3 && Math.Abs(_hoverPoint.Y - point.Y) <= 3)
                ShowList(point, false);
        };
        _popup.ActionRequested += HandleAction;
        _popup.VisibleChanged += (_, _) =>
            _tray.Text = _popup.Visible ? string.Empty : "SoundTrace · 声音来源";
        _refresh.Tick += (_, _) =>
        {
            if (!_busy && _showSignal.WaitOne(0)) ShowList(Cursor.Position, true);
            else RefreshSources();
        };
        _refresh.Start();
    }

    private void RefreshSources(bool populate = false)
    {
        var audio = _audio.Current;
        var peers = _browsers.GetPeers();
        _titles.Track(audio.Sources, _popup.Visible || populate);
        // Paused and muted sources stay listed, but only what is heard lights the tray icon.
        bool hasSound = audio.Sources.Any(s => s.State == AudioState.Audible) ||
            peers.Any(p => p.Tabs.Any(t => t.Audible && !t.Muted));
        if (hasSound != _hasSound)
        {
            _hasSound = hasSound;
            _tray.Icon = hasSound ? _active : _quiet;
        }
        if (_popup.Visible || populate)
        {
            _items = _catalog.Build(audio.Sources, peers, _titles.Current);
            _popup.UpdateSources(_items.Select(i => i.Row).ToArray(), peers.Count, audio.Warning);
        }
    }

    private void ShowList(Point position, bool interactive)
    {
        if (_busy) return;
        _hover.Stop();
        RefreshSources(true);
        _popup.ShowAtTray(position, interactive);
    }

    private static void Open(string destination)
    {
        try { Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true }); }
        catch (Exception ex) { Alert(ex.Message); }
    }

    private async void HandleAction(string id, SourceAction action)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            RefreshSources(true);
            var item = _items.FirstOrDefault(i => i.Row.Id == id && i.Row.Actions.Contains(action));
            if (item is null) { Alert("此来源已停止或发生变化。"); return; }
            string? error;
            switch (action)
            {
                case SourceAction.FocusTab:
                case SourceAction.MuteTab:
                case SourceAction.UnmuteTab:
                case SourceAction.CloseTab:
                    if (item.Tab is null || item.Peer is null) return;
                    string command = action switch
                    {
                        SourceAction.FocusTab => "focus",
                        SourceAction.MuteTab => "mute",
                        SourceAction.UnmuteTab => "unmute",
                        _ => "close"
                    };
                    if (action == SourceAction.FocusTab) _popup.Hide();
                    error = await _browsers.ExecuteAsync(item.Peer.ConnectionId, item.Tab.Id, item.Tab.Token, command,
                        item.Tab.Audible);
                    if (error is null) _catalog.Expect(id, action, null);
                    break;
                case SourceAction.MuteSession:
                case SourceAction.UnmuteSession:
                    if (item.SessionId is null) return;
                    bool mute = action == SourceAction.MuteSession;
                    error = await _audio.SetMuteAsync(item.SessionId, mute) ? null : "该会话已消失，或设备不支持会话静音。";
                    if (error is null) _catalog.Expect(id, action, null);
                    break;
                case SourceAction.Pause:
                case SourceAction.Play:
                    if (item.Media is not { } media) return;
                    bool play = action == SourceAction.Play;
                    // The app decides whether to follow the request; it reports its new state shortly after.
                    // Wait only so long: the panel ignores other requests meanwhile.
                    bool accepted;
                    try { accepted = await _titles.ControlAsync(media, play).WaitAsync(TimeSpan.FromSeconds(6)); }
                    catch (TimeoutException) { accepted = false; }
                    error = accepted ? null : play
                        ? "应用没有响应继续播放的请求，请在应用中操作。"
                        : "应用没有响应暂停请求，请在应用中操作。";
                    if (error is null) _catalog.Expect(id, action, media);
                    break;
                case SourceAction.EndProcess:
                case SourceAction.CloseApp:
                    if (item.Process is not { } process) return;
                    bool end = action == SourceAction.EndProcess;
                    if (end)
                    {
                        string scope = item.Peer is null ? "此进程中未保存的工作可能会丢失。" :
                            "这会结束浏览器主进程，可能关闭其所有窗口和标签页，并丢失未保存的工作。";
                        if (MessageBox.Show(_popup, $"结束 {process.Name}.exe（PID {process.Id}）？\n\n{scope}",
                            "结束进程", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                        RefreshSources(true);
                        if (!_items.Any(i => i.Row.Id == id && i.Process?.Id == process.Id &&
                            i.Process.StartTicks == process.StartTicks))
                        { Alert("此来源已停止或改变，操作已取消。"); return; }
                    }
                    error = process.Act(end);
                    break;
                default: return;
            }
            if (error != null && !_disposed) Alert(error);
        }
        catch (Exception ex) { if (!_disposed) Alert(ex.Message); }
        finally
        {
            _busy = false;
            if (!_disposed) RefreshSources(true);
        }
    }

    private static void Alert(string text) =>
        MessageBox.Show(text, "SoundTrace", MessageBoxButtons.OK, MessageBoxIcon.Information);

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _refresh.Stop();
            _hover.Stop();
            _tray.Visible = false;
            _popup.Dispose();
            _tray.Dispose();
            _menu.Dispose();
            _refresh.Dispose();
            _hover.Dispose();
            _browsers.Dispose();
            _titles.Dispose();
            _audio.Dispose();
            _quiet.Dispose();
            _active.Dispose();
        }
        base.Dispose(disposing);
    }
}
